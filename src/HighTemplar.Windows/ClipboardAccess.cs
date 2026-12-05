using System.Runtime.InteropServices;

namespace HighTemplar.Windows;

/// <summary>The Win32 clipboard surface <see cref="ClipboardAccess"/> needs, so ownership and failure paths can be tested without a real clipboard.</summary>
internal interface IClipboardNative
{
    bool Open();
    void Close();
    bool Empty();
    nint Alloc(nuint bytes);
    nint Lock(nint mem);
    void Unlock(nint mem);
    void Free(nint mem);
    /// <summary>Copies the text plus a terminating NUL into locked memory. May throw; the caller frees on failure.</summary>
    void WriteText(nint locked, string text);
    void WriteDword(nint locked, uint value);
    string? ReadText(nint locked);
    nint SetData(uint format, nint mem);
    nint GetData(uint format);
    uint RegisterFormat(string name);
    int FormatCount();
    bool FormatAvailable(uint format);
    uint Sequence();
    /// <summary>Next format on the open clipboard after <paramref name="previous"/> (0 starts, 0 ends).</summary>
    uint EnumFormat(uint previous);
    nuint Size(nint mem);
    void CopyOut(nint locked, byte[] destination);
    void CopyIn(nint locked, byte[] source);
}

sealed class Win32ClipboardNative : IClipboardNative
{
    public bool Open() => Native.OpenClipboard(0);
    public void Close() => Native.CloseClipboard();
    public bool Empty() => Native.EmptyClipboard();
    public nint Alloc(nuint bytes) => Native.GlobalAlloc(Native.GmemMoveable, bytes);
    public nint Lock(nint mem) => Native.GlobalLock(mem);
    public void Unlock(nint mem) => Native.GlobalUnlock(mem);
    public void Free(nint mem) => Native.GlobalFree(mem);
    public void WriteText(nint locked, string text) => Marshal.Copy((text + "\0").ToCharArray(), 0, locked, text.Length + 1);
    public void WriteDword(nint locked, uint value) => Marshal.WriteInt32(locked, unchecked((int)value));
    public string? ReadText(nint locked) => Marshal.PtrToStringUni(locked);
    public nint SetData(uint format, nint mem) => Native.SetClipboardData(format, mem);
    public nint GetData(uint format) => Native.GetClipboardData(format);
    public uint RegisterFormat(string name) => Native.RegisterClipboardFormat(name);
    public int FormatCount() => Native.CountClipboardFormats();
    public bool FormatAvailable(uint format) => Native.IsClipboardFormatAvailable(format);
    public uint Sequence() => Native.GetClipboardSequenceNumber();
    public uint EnumFormat(uint previous) => Native.EnumClipboardFormats(previous);
    public nuint Size(nint mem) => Native.GlobalSize(mem);
    public void CopyOut(nint locked, byte[] destination) => Marshal.Copy(locked, destination, 0, destination.Length);
    public void CopyIn(nint locked, byte[] source) => Marshal.Copy(source, 0, locked, source.Length);
}

/// <summary>
/// Clipboard text access with bounded retries (another app may hold the clipboard briefly). No fixed restore delay is used anywhere.
/// The Async members wait between retries without blocking the caller (use them from any thread that must stay responsive); the
/// synchronous members sleep between retries and belong on a worker thread. Text written here is excluded from Windows clipboard
/// history (Win+V) and the cloud clipboard by default, because it is dictated speech.
/// </summary>
public sealed class ClipboardAccess
{
    /// <summary>A copy of every memory-backed format on the clipboard (text, HTML, images as DIB, file lists...), enough to put it back after a paste.</summary>
    public sealed record Preserved(IReadOnlyList<(uint Format, byte[] Data)> Items);
    const long PreserveLimitBytes = 32L * 1024 * 1024;

    public sealed record Snapshot(string? Text, bool HadNonTextContent, uint Sequence);

    /// <summary>Registered clipboard format names that tell Windows not to keep or sync a copy (Win+V history, cloud clipboard, monitors).</summary>
    public const string ExcludeFromMonitorFormat = "ExcludeClipboardContentFromMonitorProcessing";
    public const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";
    public const string CanUploadToCloudFormat = "CanUploadToCloudClipboard";

    /// <summary>Formats a plain text write leaves behind: CF_UNICODETEXT plus the three Windows synthesizes (CF_TEXT, CF_OEMTEXT, CF_LOCALE).</summary>
    internal const int SynthesizedTextFormats = 4;
    const int Attempts = 10;

    readonly IClipboardNative native;
    readonly Func<TimeSpan, CancellationToken, Task> delay;
    uint excludeId, historyId, cloudId;

    public ClipboardAccess() : this(new Win32ClipboardNative(), null) { }

    internal ClipboardAccess(IClipboardNative native, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        this.native = native;
        this.delay = delay ?? Task.Delay;
    }

    /// <summary>Waits 15, 30, 45 ... ms between attempts; there is no sleep after the last failed attempt.</summary>
    internal static TimeSpan RetryDelay(int failedAttempt) => TimeSpan.FromMilliseconds(15 * (failedAttempt + 1));

    /// <summary>Counts formats that are not the plain-text baseline. The three exclusion markers we write ourselves (or a password manager writes) are not content.</summary>
    internal static bool HasNonText(int formatCount, bool hasUnicodeText, int exclusionMarkersPresent)
    {
        int content = Math.Max(0, formatCount - exclusionMarkersPresent);
        return content > 0 && (!hasUnicodeText || content > SynthesizedTextFormats);
    }

    public uint Sequence => native.Sequence();

    /// <summary>
    /// True when the clipboard holds something other than plain text (images, files, rich content). Reads format metadata only: the
    /// clipboard is not opened and no text is copied, so it never waits on another app.
    /// </summary>
    public bool HasNonTextContent()
    {
        EnsureFormats();
        int markers = 0;
        foreach (uint id in new[] { excludeId, historyId, cloudId }) if (id != 0 && native.FormatAvailable(id)) markers++;
        return HasNonText(native.FormatCount(), native.FormatAvailable(Native.CfUnicodeText), markers);
    }

    /// <summary>Synchronous snapshot (reads the text too). Blocks while retrying: not for UI threads.</summary>
    public Snapshot Capture()
    {
        uint seq = native.Sequence();
        string? text = TryRead();
        return new(text, HasNonTextContent(), seq);
    }

    public string? TryRead()
    {
        for (int i = 0; i < Attempts; i++)
        {
            if (native.Open()) return ReadOpened();
            if (i < Attempts - 1) Thread.Sleep(RetryDelay(i));
        }
        return null;
    }

    public async Task<string?> TryReadAsync(CancellationToken ct = default)
    {
        for (int i = 0; i < Attempts; i++)
        {
            if (native.Open()) return ReadOpened(); // no await between Open and Close: the clipboard is bound to this thread
            if (i < Attempts - 1) await delay(RetryDelay(i), ct).ConfigureAwait(false);
        }
        return null;
    }

    string? ReadOpened()
    {
        try
        {
            nint h = native.GetData(Native.CfUnicodeText);
            if (h == 0) return null;
            nint p = native.Lock(h);
            if (p == 0) return null;
            try { return native.ReadText(p); } finally { native.Unlock(h); }
        }
        finally { native.Close(); }
    }

    /// <summary>
    /// Replaces the clipboard text. The memory is prepared before the previous clipboard is touched, so an allocation failure leaves
    /// it intact, and every failure path frees what it allocated. Blocks while retrying: not for UI threads (use <see cref="TryWriteAsync"/>).
    /// </summary>
    public bool TryWrite(string text, bool excludeFromHistory = true)
    {
        nint mem = PrepareText(text);
        if (mem == 0) return false;
        for (int i = 0; i < Attempts; i++)
        {
            if (native.Open()) return WriteOpened(mem, excludeFromHistory);
            if (i < Attempts - 1) Thread.Sleep(RetryDelay(i));
        }
        native.Free(mem);
        return false;
    }

    public async Task<bool> TryWriteAsync(string text, bool excludeFromHistory = true, CancellationToken ct = default)
    {
        nint mem = PrepareText(text);
        if (mem == 0) return false;
        try
        {
            for (int i = 0; i < Attempts; i++)
            {
                if (native.Open()) { var handedOver = mem; mem = 0; return WriteOpened(handedOver, excludeFromHistory); }
                if (i < Attempts - 1) await delay(RetryDelay(i), ct).ConfigureAwait(false);
            }
            return false;
        }
        finally { if (mem != 0) native.Free(mem); } // never opened, or cancelled while waiting
    }

    /// <summary>
    /// Copies the clipboard so it can be restored. Returns null when it cannot be done faithfully (busy, a format that would not render,
    /// GDI-only content, or more than 32 MB), in which case the caller keeps the dictated text instead of risking the user's clipboard.
    /// </summary>
    public async Task<Preserved?> TryPreserveAsync(CancellationToken ct = default)
    {
        for (int i = 0; i < Attempts; i++)
        {
            if (native.Open()) return PreserveOpened();
            if (i < Attempts - 1) await delay(RetryDelay(i), ct).ConfigureAwait(false);
        }
        return null;
    }

    static bool IsGdiOrOwnerFormat(uint f) => f is 2 or 3 or 9 or 14 || (f >= 0x80 && f <= 0x8E) || (f >= 0x300 && f <= 0x3FF);

    Preserved? PreserveOpened()
    {
        try
        {
            var items = new List<(uint, byte[])>();
            long total = 0; bool skippedGdi = false, haveDib = false;
            for (uint f = native.EnumFormat(0); f != 0; f = native.EnumFormat(f))
            {
                if (IsGdiOrOwnerFormat(f)) { skippedGdi = true; continue; }
                nint h = native.GetData(f);
                if (h == 0) return null;
                long size = (long)native.Size(h);
                total += size;
                if (size <= 0 || total > PreserveLimitBytes) return null;
                nint p = native.Lock(h);
                if (p == 0) return null;
                var bytes = new byte[size];
                try { native.CopyOut(p, bytes); } finally { native.Unlock(h); }
                items.Add((f, bytes));
                if (f is 8 or 17) haveDib = true;
            }
            if (skippedGdi && !haveDib && items.Count == 0) return null;
            return new Preserved(items);
        }
        catch (Exception) { return null; }
        finally { native.Close(); }
    }

    /// <summary>Puts a preserved clipboard back (an empty one empties the clipboard). All memory is prepared before the clipboard is touched.</summary>
    public async Task<bool> TryRestoreAsync(Preserved saved, CancellationToken ct = default)
    {
        if (saved.Items.Count == 0) return await TryClearAsync(ct).ConfigureAwait(false);
        var blocks = new List<(uint Format, nint Mem)>();
        try
        {
            foreach (var (format, data) in saved.Items)
            {
                nint mem = native.Alloc((nuint)data.Length);
                if (mem == 0) return false;
                nint p = native.Lock(mem);
                if (p == 0) { native.Free(mem); return false; }
                try { native.CopyIn(p, data); }
                catch (Exception) { native.Unlock(mem); native.Free(mem); return false; }
                native.Unlock(mem);
                blocks.Add((format, mem));
            }
            for (int i = 0; i < Attempts; i++)
            {
                if (native.Open())
                {
                    try
                    {
                        if (!native.Empty()) return false;
                        for (int b = 0; b < blocks.Count; b++)
                        {
                            if (native.SetData(blocks[b].Format, blocks[b].Mem) != 0) blocks[b] = (blocks[b].Format, 0); // ownership passed to the system
                        }
                        return true;
                    }
                    finally { native.Close(); }
                }
                if (i < Attempts - 1) await delay(RetryDelay(i), ct).ConfigureAwait(false);
            }
            return false;
        }
        finally { foreach (var (_, mem) in blocks) if (mem != 0) native.Free(mem); }
    }

    /// <summary>Empties the clipboard (used to put back a clipboard that was empty before a paste).</summary>
    public async Task<bool> TryClearAsync(CancellationToken ct = default)
    {
        for (int i = 0; i < Attempts; i++)
        {
            if (native.Open()) { try { return native.Empty(); } finally { native.Close(); } }
            if (i < Attempts - 1) await delay(RetryDelay(i), ct).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>Allocates and fills the text block. Returns 0 (with nothing leaked) when allocation, locking or the copy fails.</summary>
    nint PrepareText(string text)
    {
        nint mem = native.Alloc((nuint)((text.Length + 1) * 2));
        if (mem == 0) return 0;
        nint p = native.Lock(mem);
        if (p == 0) { native.Free(mem); return 0; }
        try { native.WriteText(p, text); }
        catch (Exception) { native.Unlock(mem); native.Free(mem); return 0; }
        native.Unlock(mem);
        return mem;
    }

    /// <summary>The clipboard is open on this thread. Ownership of <paramref name="mem"/> passes to the system on success and is released here on failure.</summary>
    bool WriteOpened(nint mem, bool exclude)
    {
        try
        {
            if (!native.Empty()) { native.Free(mem); return false; }
            if (native.SetData(Native.CfUnicodeText, mem) == 0) { native.Free(mem); return false; }
            if (exclude) SetExclusionMarkers();
            return true;
        }
        finally { native.Close(); }
    }

    void EnsureFormats()
    {
        if (excludeId != 0) return;
        historyId = native.RegisterFormat(CanIncludeInHistoryFormat);
        cloudId = native.RegisterFormat(CanUploadToCloudFormat);
        excludeId = native.RegisterFormat(ExcludeFromMonitorFormat);
        if (excludeId == 0) excludeId = uint.MaxValue; // registration failed: do not retry on every call (uint.MaxValue is never available)
    }

    /// <summary>Best effort: the text is already on the clipboard, a missing marker only means Win+V may keep a copy. Each marker is a 4-byte DWORD.</summary>
    void SetExclusionMarkers()
    {
        EnsureFormats();
        SetMarker(historyId, 0);
        SetMarker(cloudId, 0);
        SetMarker(excludeId, 1);
    }

    void SetMarker(uint format, uint value)
    {
        if (format == 0 || format == uint.MaxValue) return;
        nint mem = native.Alloc(4);
        if (mem == 0) return;
        nint p = native.Lock(mem);
        if (p == 0) { native.Free(mem); return; }
        try { native.WriteDword(p, value); }
        catch (Exception) { native.Unlock(mem); native.Free(mem); return; }
        native.Unlock(mem);
        if (native.SetData(format, mem) == 0) native.Free(mem);
    }
}
