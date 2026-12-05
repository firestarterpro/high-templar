using HighTemplar.Engine;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;
using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HighTemplar.WinUI;

/// <summary>Settings page. Validation and saving are in <see cref="SettingsViewModel"/> (unit tested). The Groq key box writes straight to the DPAPI store and never reads the key back.</summary>
public sealed partial class SettingsWindow : Window
{
    readonly SettingsViewModel vm;
    bool loading;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        StyleBox.ItemsSource = Enum.GetValues<RecordingStyle>();
        ClipboardBoxPolicy.ItemsSource = Enum.GetValues<ClipboardPolicy>();
        Reload();
    }

    public void Reload()
    {
        loading = true;
        vm.Load();
        TokensBox.Value = vm.TextTokensPerDay; RequestsBox.Value = vm.TextRequestsPerDay; AudioBox.Value = vm.AudioSecondsPerDay;
        ClipboardBox.Value = vm.ClipboardTokenCap; WarnBox.Value = vm.WarnPercent;
        ShortcutBox.Text = vm.Shortcut;
        StyleBox.SelectedItem = vm.Style; ClipboardBoxPolicy.SelectedItem = vm.ClipboardPolicy;
        AutoModeSwitch.IsOn = vm.AutoMode; OfflineSwitch.IsOn = vm.UseOffline; SoundsSwitch.IsOn = vm.Sounds;
        MessageText.Text = ""; ErrorText.Text = "";
        ShowKeyState();
        loading = false;
    }

    static ProtectedSettingsStore Store => App.Services.GetRequiredService<ProtectedSettingsStore>();

    void ShowKeyState() => KeyState.Text = Store.HasGroqKey ? "A key is saved. Paste a new one to replace it." : "No key is saved. Dictation cannot transcribe until you add one (or turn on offline transcription).";

    void OnSaveKey(object s, RoutedEventArgs e)
    {
        bool saved = Store.SetGroqKey(KeyBox.Password);
        KeyBox.Password = "";
        ShowKeyState();
        MessageText.Text = saved ? "Key saved." : "Paste a key first.";
    }

    static int Int(double v) => double.IsNaN(v) ? -1 : (int)Math.Round(v); // NaN (empty box) fails validation instead of saving 0

    void OnSave(object s, RoutedEventArgs e)
    {
        vm.TextTokensPerDay = Int(TokensBox.Value); vm.TextRequestsPerDay = Int(RequestsBox.Value); vm.AudioSecondsPerDay = Int(AudioBox.Value);
        vm.ClipboardTokenCap = Int(ClipboardBox.Value); vm.WarnPercent = Int(WarnBox.Value);
        vm.Shortcut = ShortcutBox.Text;
        vm.Save();
        MessageText.Text = vm.Message;
        ErrorText.Text = string.Join("\n", vm.Errors);
    }

    void OnResetCaps(object s, RoutedEventArgs e)
    {
        vm.ResetCapsToDefaults();
        TokensBox.Value = vm.TextTokensPerDay; RequestsBox.Value = vm.TextRequestsPerDay; AudioBox.Value = vm.AudioSecondsPerDay;
        ClipboardBox.Value = vm.ClipboardTokenCap; WarnBox.Value = vm.WarnPercent;
    }

    void OnStyleChanged(object s, SelectionChangedEventArgs e) { if (!loading && StyleBox.SelectedItem is RecordingStyle v) vm.Style = v; }
    void OnPolicyChanged(object s, SelectionChangedEventArgs e) { if (!loading && ClipboardBoxPolicy.SelectedItem is ClipboardPolicy v) vm.ClipboardPolicy = v; }
    void OnToggled(object s, RoutedEventArgs e) { if (!loading) { vm.AutoMode = AutoModeSwitch.IsOn; vm.UseOffline = OfflineSwitch.IsOn; vm.Sounds = SoundsSwitch.IsOn; } }
}
