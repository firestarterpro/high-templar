using System.Diagnostics;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using HighTemplar.Speech;

// One bounded comparison: Parakeet TDT v3 int8 vs the shipped offline Whisper (whisper.cpp base.en); Silero VAD vs the energy VAD.
// Audio is Windows SAPI synthetic speech (reproducible, no microphone, nothing private). Real-voice accuracy is a separate owner check.
string models = args[0], whisperDir = args[1];
var clips = new (string Name, string Text)[]
{
    ("short", "Open the Storage Index."),
    ("names", "Ask Logi Cool J to check the Spawning Pool, then run High Templar Psionic Storm from the Forge folder."),
    ("long", "This morning I reviewed the handoff for the WinUI rebuild. The tray icon works, the settings page saves the daily caps, and the recovery screen lists every take that did not paste. Next I want the Gemini verification pass, and after that the final design pass before we merge to main.")
};
var terms = new[] { "storage index", "logi cool j", "spawning pool", "high templar", "psionic storm", "forge", "winui", "gemini", "recovery", "main" };

static short[] Synth(string text, string? voice)
{
    using var s = new SpeechSynthesizer();
    if (voice != null) s.SelectVoice(voice);
    using var ms = new MemoryStream();
    s.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
    s.Speak(text);
    s.SetOutputToNull();
    var b = ms.ToArray(); var o = new short[b.Length / 2]; Buffer.BlockCopy(b, 0, o, 0, b.Length); return o;
}
static string Norm(string t) => Regex.Replace(t.ToLowerInvariant().Replace("-", " "), @"[^a-z0-9 ]", " ").Trim();
static double Wer(string r, string h)
{
    var a = Norm(r).Split(' ', StringSplitOptions.RemoveEmptyEntries); var b = Norm(h).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var d = new int[a.Length + 1, b.Length + 1];
    for (int i = 0; i <= a.Length; i++) d[i, 0] = i; for (int j = 0; j <= b.Length; j++) d[0, j] = j;
    for (int i = 1; i <= a.Length; i++) for (int j = 1; j <= b.Length; j++)
        d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
    return a.Length == 0 ? 0 : (double)d[a.Length, b.Length] / a.Length;
}

var voices = new SpeechSynthesizer().GetInstalledVoices().Select(v => v.VoiceInfo.Name).ToList();
Console.WriteLine("SAPI voices: " + string.Join(", ", voices));
string voice = voices.FirstOrDefault(v => v.Contains("David")) ?? voices.First();

var whisper = new OfflineWhisperProvider(whisperDir, new SystemProcessRunner());
var parakeetFiles = new ParakeetModelFiles(Path.Combine(models, "parakeet"));
using var parakeet = new ParakeetProvider(parakeetFiles, threads: 4);
Console.WriteLine($"whisper available={whisper.IsAvailable} parakeet available={parakeet.IsAvailable} voice={voice}");

var proc = Process.GetCurrentProcess();
foreach (var (name, text) in clips)
{
    var samples = Synth(text, voice);
    double secs = samples.Length / 16000.0;
    var wav = Wav.Encode(samples, 16000);
    foreach (var (label, engine) in new (string, IOfflineTranscriber)[] { ("whisper-base.en(exe)", whisper), ("parakeet-v3-int8", parakeet) })
    {
        if (!engine.IsAvailable) { Console.WriteLine($"{name,-6} {label}: unavailable"); continue; }
        var sw = Stopwatch.StartNew();
        string cold = await engine.TranscribeAsync(new(wav, []), default); long coldMs = sw.ElapsedMilliseconds;
        sw.Restart(); string warm = await engine.TranscribeAsync(new(wav, []), default); long warmMs = sw.ElapsedMilliseconds;
        int hit = terms.Count(t => Norm(text).Contains(t) && Norm(warm).Contains(t)); int need = terms.Count(t => Norm(text).Contains(t));
        proc.Refresh();
        Console.WriteLine($"{name,-6} {secs,5:F1}s audio | {label,-20} first {coldMs,5} ms, repeat {warmMs,5} ms, WER {Wer(text, warm):P0}, terms {hit}/{need}, ws {proc.WorkingSet64 / 1048576} MB");
        Console.WriteLine($"         -> {warm}");
    }
}

// VAD: 1.5 s silence + speech + 2 s noise-floor-ish gap + speech + 1 s silence. Compare spans.
var rng = new Random(7);
short[] Gap(int ms, int amp) => Enumerable.Range(0, 16 * ms).Select(_ => (short)rng.Next(-amp, amp)).ToArray();
var s1 = Synth("Check the recovery screen.", voice); var s2 = Synth("Then open the palette and pick clean mode.", voice);
var mix = Gap(1500, 40).Concat(s1).Concat(Gap(2000, 300)).Concat(s2).Concat(Gap(1000, 40)).ToArray();
long t0 = 1500 + s1.Length / 16; Console.WriteLine($"VAD test audio: {mix.Length / 16000.0:F1}s, speech truly at ~1500-{t0} ms and ~{t0 + 2000}-{t0 + 2000 + s2.Length / 16} ms");
var sw2 = Stopwatch.StartNew();
Console.WriteLine("energy VAD : " + string.Join(", ", new EnergyVad().Detect(mix, 16000).Select(x => $"{x.StartMs}-{x.EndMs}")) + $"  ({sw2.ElapsedMilliseconds} ms)");
var silero = Path.Combine(models, "silero", "silero_vad.onnx");
if (File.Exists(silero))
{
    using var sv = new SileroVad(new(silero)); sw2.Restart();
    var sp = sv.Detect(mix, 16000);
    Console.WriteLine("silero VAD : " + string.Join(", ", sp.Select(x => $"{x.StartMs}-{x.EndMs}")) + $"  ({sw2.ElapsedMilliseconds} ms)");
}
