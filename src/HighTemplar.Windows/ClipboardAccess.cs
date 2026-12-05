using System.Runtime.InteropServices;

namespace HighTemplar.Windows;

/// <summary>Clipboard text access with bounded retries (another app may hold the clipboard briefly). No fixed restore delay is used anywhere.</summary>
public sealed class ClipboardAccess
{
    public sealed record Snapshot(string? Text, bool HadNonTextContent, uint Sequence);

    public Snapshot Capture()
    {
        uint seq = Native.GetClipboardSequenceNumber();
        string? text = TryRead();
        bool hasText = Native.IsClipboardFormatAvailable(Native.CfUnicodeText);
        bool nonText = Native.CountClipboardFormats() > 0 && (!hasText || Native.CountClipboardFormats() > 4);
        return new(text, nonText, seq);
    }

    public string? TryRead()
    {
        if (!Open()) return null;
        try
        {
            nint h = Native.GetClipboardData(Native.CfUnicodeText);
            if (h == 0) return null;
            nint p = Native.GlobalLock(h);
            if (p == 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Native.GlobalUnlock(h); }
        }
        finally { Native.CloseClipboard(); }
    }

    public bool TryWrite(string text)
    {
        if (!Open()) return false;
        try
        {
            Native.EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            nint mem = Native.GlobalAlloc(Native.GmemMoveable, (nuint)bytes);
            if (mem == 0) return false;
            nint p = Native.GlobalLock(mem);
            Marshal.Copy((text + "\0").ToCharArray(), 0, p, text.Length + 1);
            Native.GlobalUnlock(mem);
            return Native.SetClipboardData(Native.CfUnicodeText, mem) != 0;
        }
        finally { Native.CloseClipboard(); }
    }

    static bool Open()
    {
        for (int i = 0; i < 10; i++)
        {
            if (Native.OpenClipboard(0)) return true;
            Thread.Sleep(15 * (i + 1));
        }
        return false;
    }
}
