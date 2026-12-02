using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HighTemplar;

static class Verification
{
    public static int Run()
    {
        var checks = new (string Name, Action Run)[]
        {
            ("Fresh first launch creates protected settings", CheckFreshLaunch),
            ("Auto mode, learning levels, scope, and retention", CheckState),
            ("DPAPI encryption and persisted settings", CheckStorage),
            ("WAV framing", CheckWave),
            ("Embedded recording cues and alternate provider routing", () => CheckAlternate().GetAwaiter().GetResult()),
            ("Speech pause and manual stop-key policy", CheckDictation),
            ("Groq request shape, mode prompts, original text, and error mapping", () => CheckProvider().GetAwaiter().GetResult())
        };
        bool success = true;
        foreach (var check in checks)
        {
            try { check.Run(); Console.WriteLine($"PASS {check.Name}"); }
            catch (Exception error) { success = false; Console.WriteLine($"FAIL {check.Name}: {error.Message}"); }
        }
        return success ? 0 : 1;
    }

    static void CheckFreshLaunch()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Require(Path.IsPathFullyQualified(local), "absolute Windows Local AppData");
        Require(StateStore.ForUser().PathToState == Path.Combine(local, "High Templar", "state.dat"), "production settings path");
        string folder = Path.Combine(local, "HighTemplarFirstLaunchTest-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "state.dat");
        var store = new StateStore(path);
        Require(!Directory.Exists(folder), "fresh profile directory");
        try
        {
            ApplicationConfiguration.Initialize();
            var defaults = store.Load();
            Require(File.Exists(path), "first launch created state file");
            Require(defaults.Key == "" && defaults.Last == Mode.Clean && defaults.Shortcut == Keys.F9 &&
                defaults.Auto && defaults.Learning == Level.High && defaults.Sensitivity == 88, "first launch defaults");
            Require(store.Load().Last == defaults.Last, "current-user DPAPI readback");
            Require(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("\"Learning\""), "no plaintext settings");
        }
        finally
        {
            if (Directory.Exists(folder))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    static void CheckState()
    {
        var s = new State();
        Require(s.Select("Draft a prompt for my app", "editor") == Mode.PromptBuilder, "prompt cue");
        Require(s.Select("Hello there", "editor") == Mode.Clean, "fallback");
        s.Auto = false;
        Require(s.Select("in plain English", "editor") == Mode.Clean, "manual pin");
        s.Auto = true;
        s.Learning = Level.Off;
        s.Observe(Kind.Vocabulary, "", "CodexWidget", "editor", true);
        Require(s.Preferences.Count == 0, "off");
        s.Learning = Level.Low;
        s.ObserveCorrection("Open the widget", "Open the CodexWidget", "editor");
        Require(s.Preferences.Count == 0, "low correction");
        s.Observe(Kind.Vocabulary, "", "CodexWidget", "editor", true);
        Require(s.Relevant("editor", Kind.Vocabulary).Single().Pinned, "explicit teaching");
        Require(!s.Relevant("browser", Kind.Vocabulary).Any(), "app scoping");
        s.Learning = Level.Medium;
        s.ObserveCorrection("Open the widget", "Open the CodexWidget", "editor");
        Require(!s.Relevant("editor", Kind.Replacement).Any(), "medium first observation");
        s.ObserveCorrection("Open the widget", "Open the CodexWidget", "editor");
        Require(s.Relevant("editor", Kind.Replacement).Single().Value == "CodexWidget", "medium repeated correction");
        s.Learning = Level.High;
        s.ObserveCorrection("Build the component", "Build the CodeWidget", "editor");
        Require(s.Relevant("editor", Kind.Replacement).Count() == 2, "high correction");
        s.ObserveSpeech("Use CodeWidget", "editor");
        s.ObserveSpeech("Use CodeWidget", "editor");
        Require(s.Relevant("editor", Kind.Vocabulary).Any(p => p.Value == "CodeWidget" && !p.Pinned), "provisional term");
        s.Observe(Kind.AppMode, "", Mode.Formal.ToString(), "editor", true);
        Require(s.Select("Hello there", "editor") == Mode.Formal, "app mode");
        s.Preferences.RemoveAll(p => p.Kind == Kind.AppMode);
        Require(s.Select("Hello there", "editor") == Mode.Clean, "undo");
        var now = DateTimeOffset.UtcNow;
        s.History.Add(new(Guid.NewGuid(), now.AddHours(-48), "editor", "expired", []));
        s.History.Add(new(Guid.NewGuid(), now.AddHours(-47), "editor", "retained", []));
        Require(s.Purge(now) && s.History.Single().Raw == "retained", "48 hour boundary");
        s.History.Clear();
        Require(s.Preferences.Count > 0, "separate retention");
        s.Preferences.Clear();
        Require(!s.Relevant("editor", Kind.Vocabulary).Any(), "separate clear");
    }

    static void CheckStorage()
    {
        string folder = Path.Combine(Path.GetTempPath(), "HighTemplarTests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "state.dat");
        var store = new StateStore(path);
        var state = new State { Key = "synthetic-test-value", Last = Mode.Coding, Auto = false, Learning = Level.Medium };
        state.History.Add(new(Guid.NewGuid(), DateTimeOffset.UtcNow, "editor", "synthetic transcript text", []));
        try
        {
            store.Save(state);
            string encrypted = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            Require(!encrypted.Contains(state.Key) && !encrypted.Contains(state.History[0].Raw), "encrypted bytes");
            var restored = store.Load();
            Require(restored.Key == state.Key && restored.Last == Mode.Coding && !restored.Auto &&
                restored.Learning == Level.Medium && restored.History.Single().Raw == state.History[0].Raw, "restart");
        }
        finally
        {
            if (Directory.Exists(folder))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    static void CheckDictation()
    {
        var activity = new SpeechActivity();
        activity.Observe(600);
        activity.Observe(0);
        Require(!activity.Heard, "ignore isolated noise");
        activity.Observe(600);
        activity.Observe(800);
        for (int i = 0; i < 19; i++) activity.Observe(0);
        Require(activity.Heard && activity.QuietMs == 1900, "pause below default");
        activity.Observe(0);
        Require(activity.QuietMs == 2000, "default silence threshold");
        activity.Observe(600);
        Require(activity.QuietMs == 0, "speech resets pause");
        Require(StopKeys.Intercept(32,true,false,true) && StopKeys.Intercept(13,true,false,true), "manual stop");
        Require(StopKeys.Intercept(13,false,true,true) && !StopKeys.Intercept(32,false,true,true), "protect Enter only");
        Require(!StopKeys.Intercept(13,false,false,true) && !StopKeys.Intercept(13,true,true,false), "release after guard or focus switch");
    }

    static void CheckWave()
    {
        var pcm = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(pcm, 0x04030201);
            byte[] wave = Microphone.Wave(4, 16000, pcm);
            Require(wave.Length == 48 && wave.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                BitConverter.ToInt32(wave, 24) == 16000 && BitConverter.ToInt32(wave, 40) == 4 &&
                wave.AsSpan(44).SequenceEqual(new byte[] { 1, 2, 3, 4 }), "valid PCM WAV");
        }
        finally { Marshal.FreeHGlobal(pcm); }
    }

    static async Task CheckAlternate()
    {
        Require(Cues.Start.IsLoadCompleted && Cues.Stop.IsLoadCompleted, "embedded sound cues");
        var state = new State { Key = "groq-fixture", OpenAIKey = "alternate-fixture", UseOpenAI = true };
        using var http = new HttpClient(new Fixture(async req =>
        {
            Require(req.RequestUri!.Host == "api.openai.com" && req.Headers.Authorization?.Parameter == "alternate-fixture", "isolated key and host");
            string body = await req.Content!.ReadAsStringAsync();
            if (req.RequestUri.AbsolutePath.EndsWith("/audio/transcriptions"))
            {
                Require(body.Contains("gpt-transcribe"), "alternate speech model");
                return Reply("{\"text\":\"example\"}");
            }
            Require(body.Contains("gpt-5.5"), "alternate text model");
            return Reply("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"Example.\"}}]}");
        }));
        var provider = new Groq(http, true);
        string raw = await provider.Transcribe("RIFF"u8.ToArray(), state.ActiveKey, []);
        Require(await provider.Transform(raw, Mode.Clean, state.ActiveKey, []) == "Example.", "alternate transformation");
        state.UseOpenAI = false;
        Require(state.ActiveKey == "groq-fixture", "restore original provider key");
    }

    static async Task CheckProvider()
    {
        var prompts = new HashSet<string>();
        var handler = new Fixture(async request =>
        {
            Require(request.Headers.Authorization?.Parameter == "fixture", "authorization");
            string body = await request.Content!.ReadAsStringAsync();
            if (request.RequestUri!.AbsolutePath.EndsWith("/audio/transcriptions"))
            {
                Require(body.Contains("whisper-large-v3-turbo") && body.Contains("CodexWidget"), "transcription request");
                return Reply("{\"text\":\"original text\"}");
            }
            using var doc = JsonDocument.Parse(body);
            var messages = doc.RootElement.GetProperty("messages");
            prompts.Add(messages[0].GetProperty("content").GetString()!);
            using var input = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            Require(input.RootElement.GetProperty("transcript").GetString() == "original text", "conversion input");
            return Reply("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"transformed text\"}}]}");
        });
        using var http = new HttpClient(handler);
        var provider = new Groq(http);
        string raw = await provider.Transcribe("RIFF"u8.ToArray(), "fixture", ["CodexWidget"]);
        Require(await provider.Transform(raw, Mode.Raw, "", []) == raw, "raw mode");
        foreach (var mode in Enum.GetValues<Mode>().Where(m => m != Mode.Raw))
            Require(await provider.Transform(raw, mode, "fixture", []) == "transformed text", "mode result");
        Require(prompts.Count == 7, "distinct prompts");
        using var limited = new HttpClient(new Fixture(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        try { await new Groq(limited).Transform(raw, Mode.Clean, "fixture", []); }
        catch (InvalidOperationException e) when (e.Message.Contains("rate limit")) { return; }
        throw new InvalidOperationException("rate limit mapping");
    }

    static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    static void Require(bool valid, string check) { if (!valid) throw new InvalidOperationException(check); }
    sealed class Fixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request);
    }
}
