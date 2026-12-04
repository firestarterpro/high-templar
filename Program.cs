using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HighTemplar;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--offline-test")
        {
            Console.WriteLine(OfflineWhisper.Transcribe(File.ReadAllBytes(args[1])).GetAwaiter().GetResult());
            return 0;
        }
        if (args.Contains("--self-test")) return Verification.Run();
        if (args.Contains("--paste-test")) return PasteProbe.Run();
        using var singleton = new Mutex(true, @"Local\HighTemplar-Toolbar", out bool first);
        if (!first) return RevealRunningToolbar() ? 0 : 1;
        string operation = "Initialize Windows Forms";
        try
        {
            ApplicationConfiguration.Initialize();
            operation = "Resolve Windows Local AppData";
            var store = StateStore.ForUser();
            operation = "Load or initialize local settings";
            var state = store.Load();
            operation = "Create the Psionic Storm shell";
            using var window = new MainWindow(store, state);
            operation = "Run the Psionic Storm shell";
            Application.Run(window);
        }
        catch (Exception error)
        {
            var diagnostic = error is StateAccessException storage ? storage.Message
                : $"{operation}. {StartupFailure.Code(error)}";
            MessageBox.Show($"High Templar: Psionic Storm could not start.\n\n{diagnostic}", "High Templar");
            return 1;
        }
        return 0;
    }

    static bool RevealRunningToolbar()
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        var owners = new HashSet<int>();
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                try { if (process.Id != current.Id && process.SessionId == current.SessionId) owners.Add(process.Id); }
                catch (InvalidOperationException) { }
            }
        }
        for (int attempt = 0; attempt < 20; attempt++)
        {
            nint toolbar = 0;
            EnumWindows((window, _) =>
            {
                Desktop.GetWindowThreadProcessId(window, out int owner);
                if (!owners.Contains(owner)) return true;
                var title = new System.Text.StringBuilder(80);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString() is not ("High Templar: Psionic Storm")) return true;
                toolbar = window;
                return false;
            }, 0);
            if (toolbar != 0)
            {
                ShowWindowAsync(toolbar, 9);
                SetForegroundWindow(toolbar);
                return true;
            }
            Thread.Sleep(100);
        }
        MessageBox.Show("High Templar: Psionic Storm is already running. Open its tray icon and choose Show toolbar.", "High Templar");
        return false;
    }

    delegate bool WindowVisitor(nint window, nint parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, System.Text.StringBuilder title, int capacity);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
}
