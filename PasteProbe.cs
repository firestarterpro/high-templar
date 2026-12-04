using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;

namespace HighTemplar;

// `HighTemplar.exe --paste-test` opens Notepad, runs the real Desktop.Paste against it
// and prints what Notepad received and where focus went. It needs a live desktop,
// so it is separate from --self-test.
static class PasteProbe
{
    const string Sample = "Paste probe 12345. Second sentence, with commas, and a question?";

    public static int Run()
    {
        using var owner = new Form();
        nint handle = owner.Handle;
        using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = true })) { }

        Target? target = null;
        for (int i = 0; i < 100 && target?.App != "notepad"; i++) { Wait(100); target = Target.Capture(); }
        if (target?.App != "notepad") { Console.WriteLine("FAIL Notepad did not take focus. Foreground: " + Foreground()); return 1; }
        Wait(1500);
        target = Target.Capture();
        Console.WriteLine($"target: {Describe(target)}");
        Console.WriteLine($"focus before: {Focused()}");
        if (target == null) return 1;
        string before = Text(target.Window);

        var paste = Desktop.Paste(target, Sample, handle);
        while (!paste.IsCompleted) Wait(5);
        Console.WriteLine($"Paste returned {paste.Result}. Reason='{Desktop.Reason}' Note='{Desktop.Note}'");
        foreach (int delay in new[] { 0, 300, 1500 })
        {
            Wait(delay);
            Console.WriteLine($"+{delay} ms foreground: {Foreground()} | focus: {Focused()}");
        }
        string after = Text(target.Window);
        bool arrived = after.Contains(Sample) && !before.Contains(Sample);
        Console.WriteLine($"Notepad text length {before.Length} -> {after.Length}");
        Console.WriteLine(arrived ? "PASS Notepad received the full text" : $"FAIL Notepad text: '{(after.Length > 200 ? after[..200] : after)}'");
        return arrived ? 0 : 1;
    }

    static void Wait(int milliseconds)
    {
        long until = Environment.TickCount64 + milliseconds;
        do { Application.DoEvents(); Thread.Sleep(5); } while (Environment.TickCount64 < until);
    }

    static string Describe(Target? target) => target == null ? "none"
        : $"{target.App} window=0x{target.Window:X} process={target.Process} element={(target.Element == null ? "untracked" : string.Join('.', target.Element))}";

    static string Foreground()
    {
        nint window = Desktop.GetForegroundWindow();
        Desktop.GetWindowThreadProcessId(window, out int process);
        var name = new System.Text.StringBuilder(200);
        var title = new System.Text.StringBuilder(200);
        GetClassName(window, name, name.Capacity);
        GetWindowText(window, title, title.Capacity);
        string app = "?";
        try { using var owner = System.Diagnostics.Process.GetProcessById(process); app = owner.ProcessName; }
        catch (ArgumentException) { }
        return $"0x{window:X} {app} class='{name}' title='{title}'";
    }

    static string Focused()
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            return element == null ? "none"
                : $"{element.Current.ControlType.ProgrammaticName} name='{element.Current.Name}' class='{element.Current.ClassName}' pid={element.Current.ProcessId}";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { return "unavailable: " + error.GetType().Name; }
    }

    static string Text(nint window)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            var document = root.FindFirst(TreeScope.Descendants, new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
            if (document == null) return "<no text element>";
            if (document.TryGetCurrentPattern(TextPattern.Pattern, out var text)) return ((TextPattern)text).DocumentRange.GetText(4000);
            if (document.TryGetCurrentPattern(ValuePattern.Pattern, out var value)) return ((ValuePattern)value).Current.Value;
            return "<text element has no readable pattern>";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { return "<unavailable: " + error.GetType().Name + ">"; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, System.Text.StringBuilder title, int capacity);
}
