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
            if (focused != null && focused.Current.HasKeyboardFocus && !focused.Current.IsPassword &&
                (focused.Current.ProcessId == process || BelongsToWindow(focused, window)) &&
                (focused.Current.ControlType == ControlType.Edit ||
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && !((ValuePattern)value).Current.IsReadOnly ||
                focused.TryGetCurrentPattern(TextPattern.Pattern, out _) &&
                (focused.Current.ControlType != ControlType.Document ||
                 focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) && IsEditable((TextPattern)pattern))))
                id = focused.GetRuntimeId();
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException) { }
        return Desktop.GetForegroundWindow() == window ? new(window, process, id, name) : null;
    }

    static bool BelongsToWindow(AutomationElement element, nint window)
    {
        var walker = TreeWalker.RawViewWalker;
        for (int depth = 0; element != null && depth < 32; depth++)
        {
            if ((nint)element.Current.NativeWindowHandle == window) return true;
            element = walker.GetParent(element);
        }
        return false;
    }

    static bool IsEditable(TextPattern pattern) => pattern.GetSelection().FirstOrDefault()?.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;

    public bool Matches()
    {
        var current = Capture();
        if (current == null || current.Window != Window || current.Process != Process) return false;
        // If the exact editable element is still tracked, require it to match.
        if (Element is { Length: > 0 } && current.Element is { Length: > 0 } other && !Element.SequenceEqual(other))
            return false;
        // Otherwise the same foreground window is enough: focus may have moved
        // between fields inside the target app while dictating.
        return true;
    }
}

static class Desktop
{
    public static long LastInsertion { get; private set; }
    public static string Reason { get; private set; } = "";
    static bool Skip(string reason) { Reason = reason; return false; }

    public static async Task<bool> Paste(Target? target, string text, uint originalSequence, nint owner)
    {
        LastInsertion = 0;
        Reason = "Clipboard or focus changed before insertion";
        if (target == null) return Skip("Could not identify the destination window");
        for (int i = 0; i < 30 && ModifiersHeld(); i++) await Task.Delay(25);
        if (ModifiersHeld()) return Skip("A modifier key is still held");
        if (!target.Matches()) return Skip("Focus moved to another field");
        if (!OpenClipboard(owner)) return Skip("Clipboard is busy");
        uint pasted;
        Dictionary<uint, byte[]>? previous;
        try
        {
            if (ClipboardSequence() != originalSequence || !ReadClipboard(out previous))
            {
                previous = null;
                pasted = 0;
            }
            else
            {
                if (!WriteClipboard(text)) return Skip("Windows could not prepare the clipboard");
                pasted = ClipboardSequence();
            }
        }
        finally { CloseClipboard(); }

        if (previous == null) return TypeUnicode(target, text);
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
                if (sent) LastInsertion = Environment.TickCount64;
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
                    try { if (ClipboardSequence() == pasted) RestoreClipboard(previous); }
                    finally { CloseClipboard(); }
                    break;
                }
                await Task.Delay(30);
            }
        }
    }

    static bool TypeUnicode(Target target, string text)
    {
        // VK_PACKET inserts text without touching rich clipboard formats or synthesizing Enter.
        if (text.Any(char.IsControl)) return Skip("Multiline or control text requires a restorable clipboard");
        if (text.Length > 8192 || !target.Matches() || ModifiersHeld()) return Skip("Could not verify direct text insertion");
        var keys = new Input[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
        {
            keys[2*i] = Key(0);
            keys[2*i].Data.Keyboard.Scan = text[i];
            keys[2*i].Data.Keyboard.Flags = 4;
            keys[2*i+1] = keys[2*i];
            keys[2*i+1].Data.Keyboard.Flags = 6;
        }
        if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length) return Skip("Windows did not accept the full insertion");
        LastInsertion = Environment.TickCount64;
        return true;
    }

    static bool ReadClipboard(out Dictionary<uint,byte[]> previous)
    {
        previous = new();
        int budget = 4 * 1024 * 1024;
        for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
        {
            if (f is not (1 or 7 or 13 or 16))
            {
                var name = new System.Text.StringBuilder(100);
                GetClipboardFormatName(f, name, name.Capacity);
                if (name.ToString() is not ("HTML Format" or "Rich Text Format" or "text/html" or "text/plain")) return false;
            }
            var handle = GetClipboardData(f);
            nuint length = GlobalSize(handle);
            if (length == 0 || length > (nuint)budget) return false;
            var pointer = GlobalLock(handle);
            if (pointer == 0) return false;
            try
            {
                byte[] bytes = new byte[(int)length];
                Marshal.Copy(pointer, bytes, 0, bytes.Length);
                previous.Add(f, bytes);
                budget -= bytes.Length;
            }
            finally { GlobalUnlock(handle); }
        }
        return previous.Count == CountClipboardFormats();
    }

    static void RestoreClipboard(Dictionary<uint,byte[]> previous)
    {
        var blocks = new Dictionary<uint,nint>();
        try
        {
            foreach (var (format, bytes) in previous)
            {
                nint handle = GlobalAlloc(2, (nuint)bytes.Length);
                if (handle == 0) return;
                blocks.Add(format, handle);
                nint pointer = GlobalLock(handle);
                if (pointer == 0) return;
                try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
                finally { GlobalUnlock(handle); }
            }
            if (!EmptyClipboard()) return;
            foreach (uint format in previous.Keys)
                if (SetClipboardData(format, blocks[format]) != 0) blocks[format] = 0;
        }
        finally { foreach (nint handle in blocks.Values) if (handle != 0) GlobalFree(handle); }
    }
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClipboardFormatName(uint format, System.Text.StringBuilder name, int capacity);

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
