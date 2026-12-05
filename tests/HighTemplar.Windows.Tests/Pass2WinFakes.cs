using HighTemplar.Windows;

namespace HighTemplar.Windows.Tests;

/// <summary>In-memory stand-in for the Win32 clipboard that records ownership of every allocation.</summary>
internal sealed class FakeClipboardNative : IClipboardNative
{
    readonly object gate = new();
    nint nextHandle = 1000;
    public bool OpenOk = true, EmptyOk = true, AllocOk = true, LockOk = true, WriteTextThrows;
    public HashSet<uint> FailingFormats = [];
    public int OpenCalls, CloseCalls, EmptyCalls, FormatCountValue;
    public bool HasUnicode = true;
    public HashSet<uint> AvailableFormats = [];
    public uint SequenceValue = 1;
    public string? Stored;
    public List<nint> Allocated = [], Freed = [];
    public Dictionary<uint, nint> SetFormats = [];
    public Dictionary<nint, uint> Dwords = [];
    public Dictionary<string, uint> Registered = [];
    public Dictionary<nint, string> Texts = [];
    readonly Dictionary<nint, nint> lockedToMem = [];

    public bool Open() { lock (gate) { OpenCalls++; return OpenOk; } }
    public void Close() { lock (gate) CloseCalls++; }
    public bool Empty() { lock (gate) { EmptyCalls++; return EmptyOk; } }
    public nint Alloc(nuint bytes) { lock (gate) { if (!AllocOk) return 0; var h = nextHandle++; Allocated.Add(h); return h; } }
    public nint Lock(nint mem) { lock (gate) { if (!LockOk) return 0; var p = mem + 1_000_000; lockedToMem[p] = mem; return p; } }
    public void Unlock(nint mem) { }
    public void Free(nint mem) { lock (gate) Freed.Add(mem); }
    public void WriteText(nint locked, string text) { if (WriteTextThrows) throw new InvalidOperationException("copy failed"); lock (gate) Texts[lockedToMem[locked]] = text; }
    public void WriteDword(nint locked, uint value) { lock (gate) Dwords[lockedToMem[locked]] = value; }
    public string? ReadText(nint locked) => Stored;
    public nint SetData(uint format, nint mem)
    {
        lock (gate)
        {
            if (FailingFormats.Contains(format)) return 0;
            SetFormats[format] = mem;
            if (format == 13 && Texts.TryGetValue(mem, out var t)) Stored = t;
            return mem;
        }
    }
    public nint GetData(uint format) => Stored is null ? 0 : 7;
    public uint RegisterFormat(string name) { lock (gate) { if (!Registered.TryGetValue(name, out var id)) Registered[name] = id = 0xC000u + (uint)Registered.Count; return id; } }
    public int FormatCount() => FormatCountValue;
    public bool FormatAvailable(uint format) => format == 13 ? HasUnicode : AvailableFormats.Contains(format);
    public uint Sequence() => SequenceValue;
    public uint EnumFormat(uint previous) => previous == 0 && Stored is not null ? 13u : 0u;
    public nuint Size(nint mem) => (nuint)((Stored ?? "").Length + 1) * 2;
    public void CopyOut(nint locked, byte[] destination) => System.Text.Encoding.Unicode.GetBytes((Stored ?? "") + "\0").CopyTo(destination, 0);
    public void CopyIn(nint locked, byte[] source) { lock (gate) Texts[lockedToMem[locked]] = System.Text.Encoding.Unicode.GetString(source).TrimEnd('\0'); }
}
