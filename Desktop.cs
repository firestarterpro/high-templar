using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace HighTemplar;

sealed record Target(nint Window, int Process, int[]? Element, string App)
{
    public static Target? Capture()
    {
        nint window = Desktop.GetForegroundWindow();
        if (window == 0) return null;
        Desktop.GetWindowThreadProcessId(window, out int process);
        if (process == Environment.ProcessId || process <= 0) return null;
        string name;
        try { using var owner = System.Diagnostics.Process.GetProcessById(process); name = owner.ProcessName.ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        int[]? id = null;
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused != null && focused.Current.HasKeyboardFocus && focused.Current.ProcessId == process &&
                (focused.Current.ControlType == ControlType.Edit ||
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out _) ||
                focused.TryGetCurrentPattern(TextPattern.Pattern, out _) &&
                focused.Current.ControlType != ControlType.Document))
                id = focused.GetRuntimeId();
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException) { }
        return Desktop.GetForegroundWindow() == window ? new(window, process, id, name) : null;
    }

    public bool Matches()
    {
        var current = Capture();
        return Element is { Length: > 0 } && current?.Window == Window && current.Process == Process &&
            current.Element is { Length: > 0 } other && Element.SequenceEqual(other);
    }
}

static class Desktop
{
    public static async Task<bool> Paste(Target? target, string text, uint originalSequence, nint owner)
    {
        if (target?.Element == null || ClipboardSequence() != originalSequence) return false;
        for (int i = 0; i < 30 && ModifiersHeld(); i++) await Task.Delay(25);
        if (ModifiersHeld() || !target.Matches() || !OpenClipboard(owner)) return false;
        uint pasted;
        string? previous;
        try
        {
            if (ClipboardSequence() != originalSequence || !ReadPlainClipboard(out previous)) return false;
            if (!WriteClipboard(text)) return false;
            pasted = ClipboardSequence();
        }
        finally { CloseClipboard(); }

        bool sent = false;
        try
        {
            if (!ModifiersHeld() && target.Matches() && ClipboardSequence() == pasted)
            {
                var keys = new[] { Key(0xA2), Key(0x56), Key(0x56, true), Key(0xA2, true) };
                uint count = SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>());
                if (count is > 0 and < 4)
                {
                    var release = count == 2 ? new[] { Key(0x56, true), Key(0xA2, true) } : new[] { Key(0xA2, true) };
                    SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
                }
                sent = count == keys.Length;
                if (count >= 2) await Task.Delay(700);
            }
            return sent;
        }
        finally
        {
            for (int retry = 0; retry < 8 && ClipboardSequence() == pasted; retry++)
            {
                if (OpenClipboard(owner))
                {
                    try { if (ClipboardSequence() == pasted) WriteClipboard(previous); }
                    finally { CloseClipboard(); }
                    break;
                }
                await Task.Delay(30);
            }
        }
    }

    static bool ReadPlainClipboard(out string? previous)
    {
        previous = null;
        for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            if (f is not (1 or 7 or 13 or 16)) return false;
        if (CountClipboardFormats() == 0) return true;
        var memory = GetClipboardData(13);
        if (memory == 0) return false;
        var data = GlobalLock(memory);
        if (data == 0) return false;
        try { previous = Marshal.PtrToStringUni(data); return previous != null; }
        finally { GlobalUnlock(memory); }
    }

    static bool WriteClipboard(string? text)
    {
        if (text == null) return EmptyClipboard();
        var data = GlobalAlloc(2, (nuint)((text.Length + 1) * 2));
        if (data == 0) return false;
        try
        {
            var pointer = GlobalLock(data);
            if (pointer == 0) return false;
            try { Marshal.Copy((text + "\0").ToCharArray(), 0, pointer, text.Length + 1); }
            finally { GlobalUnlock(data); }
            if (!EmptyClipboard() || SetClipboardData(13, data) == 0) return false;
            data = 0;
            return true;
        }
        finally { if (data != 0) GlobalFree(data); }
    }

    static bool ModifiersHeld() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0);
    static Input Key(ushort code, bool release = false) => new() { Type = 1, Data = new() { Keyboard = new() { Code = code, Flags = release ? 2u : 0u } } };

    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInput { public ushort Code, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")] public static extern uint ClipboardSequence();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern int CountClipboardFormats();
    [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint data);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
}
