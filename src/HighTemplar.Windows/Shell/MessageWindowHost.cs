using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using HighTemplar.Windows.Native;

namespace HighTemplar.Windows.Shell;

/// <summary>
/// One dedicated thread with a message-only window and a message loop. Hotkeys, the low-level hook and the clipboard owner all live here,
/// so none of them depend on the host UI thread (the WinUI host can be busy or even hung without losing a hotkey).
/// </summary>
public sealed class MessageWindowHost : IDisposable
{
    const uint WM_INVOKE = Win32.WM_APP + 1;
    readonly ConcurrentQueue<Action> queue = new();
    readonly Thread thread;
    readonly Win32.WndProc proc;
    readonly TaskCompletionSource<nint> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    uint threadId;
    nint hwnd;
    volatile bool disposed;

    public MessageWindowHost()
    {
        proc = WindowProc;
        thread = new Thread(Run) { IsBackground = true, Name = "HighTemplar.Windows message window" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Task.Wait(TimeSpan.FromSeconds(5))) throw new InvalidOperationException("The message window did not start.");
        hwnd = ready.Task.Result;
    }

    public nint Handle => hwnd;

    /// <summary>Raised on the host thread with the hotkey id. Handlers must be quick.</summary>
    public event Action<int>? HotKey;

    /// <summary>Run work on the host thread (needed for RegisterHotKey and hooks, which are thread-affine).</summary>
    public Task<T> InvokeAsync<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (disposed) { tcs.SetException(new ObjectDisposedException(nameof(MessageWindowHost))); return tcs.Task; }
        queue.Enqueue(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        if (!Win32.PostMessage(hwnd, WM_INVOKE, 0, 0)) tcs.TrySetException(new InvalidOperationException("Could not reach the message window."));
        return tcs.Task;
    }

    void Run()
    {
        threadId = Win32.GetCurrentThreadId();
        string cls = "HighTemplar.Windows.Msg." + Guid.NewGuid().ToString("N");
        var wc = new Win32.WndClass
        {
            Size = (uint)Marshal.SizeOf<Win32.WndClass>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(proc),
            Instance = Win32.GetModuleHandle(null),
            ClassName = cls
        };
        if (Win32.RegisterClassEx(ref wc) == 0) { ready.TrySetException(new InvalidOperationException("RegisterClassEx failed.")); return; }
        nint h = Win32.CreateWindowEx(0, cls, null, 0, 0, 0, 0, 0, Win32.HWND_MESSAGE, 0, wc.Instance, 0);
        if (h == 0) { ready.TrySetException(new InvalidOperationException("CreateWindowEx failed.")); return; }
        ready.TrySetResult(h);
        while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
        {
            Win32.TranslateMessage(ref msg);
            Win32.DispatchMessage(ref msg);
        }
        Win32.DestroyWindow(h);
    }

    nint WindowProc(nint h, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            try { HotKey?.Invoke((int)wParam); } catch { /* a handler must not kill the loop */ }
            return 0;
        }
        if (msg == WM_INVOKE)
        {
            while (queue.TryDequeue(out var work)) work();
            return 0;
        }
        return Win32.DefWindowProc(h, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Win32.PostThreadMessage(threadId, Win32.WM_QUIT, 0, 0);
        thread.Join(1000);
    }
}
