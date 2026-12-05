using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HighTemplar.Engine;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

/// <summary>
/// Live insertion through the real services (WinTargetService, WinInsertionService, ClipboardAccess, SendInput) into a real Win32
/// edit control. These press real keys, so they run only when HT_LIVE=1. The service's own destination check is the safety:
/// if the test window is not in front, the take is Held and nothing is pasted anywhere. The user's clipboard text is restored.
/// </summary>
public class LiveInsertionTests
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);

    static bool Live => Environment.GetEnvironmentVariable("HT_LIVE") == "1";

    static async Task<(InsertionResult Result, string Text)> PasteIntoEditAsync(string text)
    {
        var tcs = new TaskCompletionSource<(InsertionResult, string)>();
        var t = new Thread(() =>
        {
            try
            {
                using var form = new Form { Text = "HT live insertion test", Width = 400, Height = 200, TopMost = true, StartPosition = FormStartPosition.CenterScreen };
                var box = new TextBox { Multiline = true, Dock = DockStyle.Fill };
                form.Controls.Add(box);
                form.Show();
                keybd_event(0x12, 0, 0, 0); keybd_event(0x12, 0, 2, 0); // Alt tap lifts the foreground lock for this process
                SetForegroundWindow(form.Handle); form.Activate(); box.Focus();
                for (int i = 0; i < 30; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(20); }
                var targets = new WinTargetService(Environment.ProcessId, profiles: [new("testhost", TargetClass.PlainEditor)]);
                var svc = new WinInsertionService(targets, new ClipboardAccess(), [new("testhost", TargetClass.PlainEditor)]);
                var target = targets.CaptureAsync(default).GetAwaiter().GetResult();
                var insertTask = svc.InsertAsync(new InsertionRequest(target, text, ClipboardPolicy.KeepDictatedText, Guid.NewGuid()), default);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000 && (!insertTask.IsCompleted || box.Text.Length == 0)) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(20); }
                for (int i = 0; i < 10; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(20); }
                tcs.SetResult((insertTask.GetAwaiter().GetResult(), box.Text));
            }
            catch (Exception e) { tcs.SetException(e); }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start();
        return await tcs.Task;
    }

    [Fact]
    public async Task Paste_into_a_real_edit_control_lands_and_reports_unconfirmed()
    {
        if (!Live) return;
        var clip = new ClipboardAccess(); string? before = clip.TryRead();
        try
        {
            var (res, text) = await PasteIntoEditAsync("High Templar live insertion check 123");
            Assert.True(res.Outcome is InsertionOutcome.Unconfirmed or InsertionOutcome.Confirmed, $"outcome {res.Outcome} {res.Reason} {res.Message}");
            Assert.Equal("High Templar live insertion check 123", text);
        }
        finally { if (before is not null) clip.TryWrite(before); }
    }

    [Fact]
    public async Task Text_with_unicode_and_a_newline_survives_the_paste()
    {
        if (!Live) return;
        var clip = new ClipboardAccess(); string? before = clip.TryRead();
        try
        {
            var (res, text) = await PasteIntoEditAsync("Café — naïve\r\nsecond line");
            Assert.True(res.Outcome is InsertionOutcome.Unconfirmed or InsertionOutcome.Confirmed, $"outcome {res.Outcome} {res.Reason} {res.Message}");
            Assert.Equal("Café — naïve\r\nsecond line", text);
        }
        finally { if (before is not null) clip.TryWrite(before); }
    }
}
