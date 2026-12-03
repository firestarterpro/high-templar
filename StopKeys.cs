using System.Runtime.InteropServices;

namespace HighTemplar;

sealed class StopKeys : IDisposable
{
    readonly Hook callback;
    readonly HashSet<int> held = [];
    readonly Action stop;
    readonly object gate = new();
    readonly Thread listener;
    nint hook;
    uint threadId;
    nint window;
    bool recording;
    long protectUntil;

    public StopKeys(Action stop)
    {
        this.stop = stop;
        callback = Filter;
        using var ready = new ManualResetEventSlim();
        listener = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            // Create the thread queue before publishing readiness, including on immediate exit.
            PeekMessage(out _, 0, 0, 0, 0);
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            ready.Set();
            if (hook == 0) return;
            try { Application.Run(); }
            finally { UnhookWindowsHookEx(hook); }
        }) { IsBackground = true, Name = "High Templar: Psionic Speech stop keys" };
        listener.SetApartmentState(ApartmentState.STA);
        listener.Start();
        ready.Wait();
        if (hook == 0) throw new InvalidOperationException("Windows could not enable protected stop keys.");
    }

    public void Arm(nint target) { lock (gate) { window = target; recording = true; protectUntil = 0; } }
    public void Processing() { lock (gate) { recording = false; protectUntil = long.MaxValue; } }
    public void Complete(int milliseconds) { lock (gate) { recording = false; protectUntil = Environment.TickCount64 + milliseconds; } }
    public bool CanRetire
    {
        get { lock (gate) return !recording && held.Count == 0 && Environment.TickCount64 >= protectUntil; }
    }

    internal static bool Intercept(int key, bool recording, bool protecting, bool originalWindow) =>
        originalWindow && (key is 13 or 32) && (recording || key == 13 && protecting);

    nint Filter(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            int key = Marshal.ReadInt32(data);
            if (key is 13 or 32)
            lock (gate)
            {
                bool up = message == 0x101 || message == 0x105;
                if (held.Contains(key))
                {
                    if (up) held.Remove(key);
                    return 1;
                }
                if (!up && Intercept(key, recording, Environment.TickCount64 < protectUntil, Desktop.GetForegroundWindow() == window))
                {
                    held.Add(key);
                    if (recording) { Processing(); stop(); }
                    return 1;
                }
            }
        }
        return CallNextHookEx(0, code, message, data);
    }
    public void Dispose()
    {
        PostThreadMessage(threadId, 0x12, 0, 0);
        listener.Join(1000);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeMessage { public nint Window; public uint Message; public nuint WParam; public nint LParam; public uint Time; public System.Drawing.Point Point; public uint Private; }
    [DllImport("user32.dll")] static extern bool PeekMessage(out NativeMessage msg, nint window, uint min, uint max, uint remove);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
    delegate nint Hook(int code, nint message, nint data);
    [DllImport("user32.dll")] static extern nint SetWindowsHookEx(int id, Hook hook, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint handle);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
}