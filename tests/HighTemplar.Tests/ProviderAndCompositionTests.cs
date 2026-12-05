using System.Net;
using System.Net.Http;
using HighTemplar.Application;
using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HighTemplar.Tests;

sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> Bodies { get; } = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        return respond(request);
    }
}

sealed class Settings(string key = "gsk_test", bool offline = false) : IProviderSettings
{
    public string GroqApiKey { get; set; } = key;
    public bool UseOffline { get; set; } = offline;
}

static class Http
{
    public static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
}

public class GroqProviderTests
{
    static TranscriptionRequest Req() => new(Wav.Encode(new short[1600], 16000), ["GitHub"]);

    [Fact]
    public async Task Transcription_posts_the_documented_model_with_a_bearer_key_and_returns_text()
    {
        var h = new StubHandler(_ => Http.Json("""{"text":" hello there "}"""));
        var text = await new GroqTranscriptionProvider(new HttpClient(h), new Settings()).TranscribeAsync(Req(), default);
        Assert.Equal("hello there", text);
        Assert.Equal("Bearer gsk_test", h.Requests.Single().Headers.Authorization!.ToString());
        Assert.Equal("https://api.groq.com/openai/v1/audio/transcriptions", h.Requests.Single().RequestUri!.ToString());
        Assert.Contains("whisper-large-v3-turbo", h.Bodies.Single());
        Assert.Contains("GitHub", h.Bodies.Single());
    }

    [Theory]
    [InlineData(401, ReasonCode.ProviderAuth, false)]
    [InlineData(429, ReasonCode.ProviderRateLimited, true)]
    [InlineData(503, ReasonCode.ProviderUnavailable, true)]
    public async Task Http_errors_are_classified_for_the_retry_policy(int status, ReasonCode reason, bool transient)
    {
        var h = new StubHandler(_ => Http.Json("{}", (HttpStatusCode)status));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GroqTranscriptionProvider(new HttpClient(h), new Settings()).TranscribeAsync(Req(), default));
        Assert.Equal((reason, transient), (e.Reason, e.Transient));
    }

    [Fact]
    public async Task Retry_after_header_is_surfaced()
    {
        var h = new StubHandler(_ => { var r = Http.Json("{}", HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = new(TimeSpan.FromSeconds(3)); return r; });
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GroqTranscriptionProvider(new HttpClient(h), new Settings()).TranscribeAsync(Req(), default));
        Assert.Equal(TimeSpan.FromSeconds(3), e.RetryAfter);
    }

    [Fact]
    public async Task Missing_key_is_not_configured_and_makes_no_request()
    {
        var h = new StubHandler(_ => Http.Json("{}"));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GroqTranscriptionProvider(new HttpClient(h), new Settings("")).TranscribeAsync(Req(), default));
        Assert.Equal(ReasonCode.ProviderNotConfigured, e.Reason);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Network_failure_is_transient_and_garbage_is_not()
    {
        var down = new StubHandler(_ => throw new HttpRequestException("offline"));
        var e1 = await Assert.ThrowsAsync<ProviderException>(() => new GroqTranscriptionProvider(new HttpClient(down), new Settings()).TranscribeAsync(Req(), default));
        Assert.Equal((ReasonCode.ProviderNetwork, true), (e1.Reason, e1.Transient));
        var junk = new StubHandler(_ => Http.Json("not json"));
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => new GroqTranscriptionProvider(new HttpClient(junk), new Settings()).TranscribeAsync(Req(), default));
        Assert.Equal((ReasonCode.ProviderBadResponse, false), (e2.Reason, e2.Transient));
    }

    [Fact]
    public async Task Rewrite_uses_the_text_model_and_rejects_incomplete_output()
    {
        var ok = new StubHandler(_ => Http.Json("""{"choices":[{"finish_reason":"stop","message":{"content":" Fixed. "}}]}"""));
        Assert.Equal("Fixed.", await new GroqTransformProvider(new HttpClient(ok), new Settings()).TransformAsync("fixed", DictationMode.Clean, [], null, default));
        Assert.Contains("openai/gpt-oss-20b", ok.Bodies.Single());

        var cut = new StubHandler(_ => Http.Json("""{"choices":[{"finish_reason":"length","message":{"content":"Fix"}}]}"""));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GroqTransformProvider(new HttpClient(cut), new Settings()).TransformAsync("x", DictationMode.Clean, [], null, default));
        Assert.Equal(ReasonCode.ProviderBadResponse, e.Reason);
    }

    [Fact]
    public async Task Raw_mode_returns_the_input_without_a_request()
    {
        var h = new StubHandler(_ => Http.Json("{}"));
        Assert.Equal("as is", await new GroqTransformProvider(new HttpClient(h), new Settings()).TransformAsync("as is", DictationMode.Raw, [], null, default));
        Assert.Empty(h.Requests);
    }
}

public class OfflineAndRoutingTests
{
    sealed class FakeRunner(int exit = 0, string output = "offline text") : IProcessRunner
    {
        public List<string> Args { get; } = [];
        public string? WavPath { get; private set; }
        public bool WavExistedDuringRun { get; private set; }
        public Task<ProcessOutput> RunAsync(string exe, IReadOnlyList<string> args, string wd, TimeSpan timeout, CancellationToken ct)
        {
            Args.AddRange(args);
            WavPath = args[args.ToList().IndexOf("-f") + 1];
            WavExistedDuringRun = File.Exists(WavPath);
            return Task.FromResult(new ProcessOutput(exit, output));
        }
    }

    static TempDir Installed()
    {
        var dir = new TempDir();
        File.WriteAllText(dir.File("whisper-cli.exe"), "x");
        File.WriteAllText(dir.File("ggml-base.en.bin"), "x");
        return dir;
    }

    static TranscriptionRequest Req() => new(Wav.Encode(new short[4800], 48000), []);

    [Fact]
    public async Task Missing_offline_files_report_a_clear_reason_code()
    {
        using var dir = new TempDir();
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OfflineWhisperProvider(dir.Path, new FakeRunner()).TranscribeAsync(Req(), default));
        Assert.Equal((ReasonCode.OfflineEngineMissing, false), (e.Reason, e.Transient));
    }

    [Fact]
    public async Task Offline_engine_gets_a_16k_wav_and_the_temp_file_is_removed()
    {
        using var dir = Installed();
        var runner = new FakeRunner();
        var text = await new OfflineWhisperProvider(dir.Path, runner).TranscribeAsync(Req(), default);
        Assert.Equal("offline text", text);
        Assert.True(runner.WavExistedDuringRun);
        Assert.False(File.Exists(runner.WavPath));
        Assert.Contains("-nt", runner.Args);
        Assert.Contains("en", runner.Args);
    }

    [Fact]
    public async Task Offline_failure_is_not_transient()
    {
        using var dir = Installed();
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OfflineWhisperProvider(dir.Path, new FakeRunner(exit: 3)).TranscribeAsync(Req(), default));
        Assert.Equal((ReasonCode.OfflineEngineFailed, false), (e.Reason, e.Transient));
    }

    [Fact]
    public async Task Routing_follows_the_offline_setting()
    {
        using var dir = Installed();
        var cloudHandler = new StubHandler(_ => Http.Json("""{"text":"cloud text"}"""));
        var cfg = new Settings("gsk", offline: false);
        var router = new RoutingTranscriptionProvider(cfg,
            new GroqTranscriptionProvider(new HttpClient(cloudHandler), cfg), new OfflineWhisperProvider(dir.Path, new FakeRunner()));
        Assert.Equal((ProviderId.Groq, "cloud text"), (router.Id, await router.TranscribeAsync(Req(), default)));
        cfg = null!;
        var offlineCfg = new Settings("gsk", offline: true);
        var router2 = new RoutingTranscriptionProvider(offlineCfg,
            new GroqTranscriptionProvider(new HttpClient(cloudHandler), offlineCfg), new OfflineWhisperProvider(dir.Path, new FakeRunner()));
        Assert.Equal((ProviderId.OfflineWhisper, "offline text"), (router2.Id, await router2.TranscribeAsync(Req(), default)));
    }
}

public class CompositionTests
{
    [Fact]
    public async Task The_container_resolves_the_application_with_fakes_for_the_windows_services()
    {
        using var dir = new TempDir();
        var rig = new Rig(Rig.OneUtterance());
        var services = new ServiceCollection();
        services.AddSingleton<IAudioSource>(rig.Mic);
        services.AddSingleton<ITargetService>(rig.Targets);
        services.AddSingleton<IInsertionService>(rig.Insertion);
        services.AddHighTemplarPersistence(dir.Path, new XorProtector());
        services.AddHighTemplarApplication(dir.File("Offline"));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        var dictation = provider.GetRequiredService<DictationService>();
        Assert.Equal(DictationState.Idle, dictation.State);
        Assert.Equal(11, dictation.ListModes().Count); // 6 console modes + 5 spoken-prefix modes
        Assert.Equal([1, 2, 3, 4, 5, 6], dictation.ListModes().Where(m => m.Tier == ModeTier.Core).Select(m => m.Slot));
        dictation.SelectMode(DictationMode.Tight);
        Assert.Contains(dictation.ListModes(), m => m.IsCurrent && m.Mode == DictationMode.Tight);
        Assert.NotNull(provider.GetRequiredService<TranscriptUseCases>());
        Assert.Empty(await provider.GetRequiredService<TranscriptUseCases>().ListAsync());
        Assert.IsType<RoutingTranscriptionProvider>(provider.GetRequiredService<ITranscriptionProvider>());
        Assert.Same(provider.GetRequiredService<ProtectedSettingsStore>(), provider.GetRequiredService<IProviderSettings>());
    }
}

public class VadTests
{
    static short[] Tone(int ms, int amp = 6000, int rate = 16000) =>
        Enumerable.Range(0, rate * ms / 1000).Select(i => (short)(amp * Math.Sin(2 * Math.PI * 220 * i / rate))).ToArray();
    static short[] Hush(int ms, int rate = 16000) { var r = new Random(3); return Enumerable.Range(0, rate * ms / 1000).Select(_ => (short)r.Next(-40, 40)).ToArray(); }

    [Fact]
    public void Energy_vad_finds_the_burst_between_quiet_stretches_with_padding()
    {
        var audio = Hush(1000).Concat(Tone(800)).Concat(Hush(1000)).ToArray();
        var spans = new EnergyVad().Detect(audio, 16000);
        var s = Assert.Single(spans);
        Assert.InRange(s.StartMs, 850, 1000);
        Assert.InRange(s.EndMs, 1800, 1950);
    }

    [Fact]
    public void Two_bursts_separated_by_a_long_pause_stay_two_spans_and_a_short_gap_merges()
    {
        var far = Hush(500).Concat(Tone(500)).Concat(Hush(1200)).Concat(Tone(500)).Concat(Hush(500)).ToArray();
        Assert.Equal(2, new EnergyVad().Detect(far, 16000).Count);
        var near = Hush(500).Concat(Tone(500)).Concat(Hush(150)).Concat(Tone(500)).Concat(Hush(500)).ToArray();
        Assert.Single(new EnergyVad().Detect(near, 16000));
    }

    [Fact]
    public void Silence_and_empty_audio_have_no_speech_and_pass_through_vad_covers_everything()
    {
        Assert.Empty(new EnergyVad().Detect(Hush(2000), 16000));
        Assert.Empty(new EnergyVad().Detect(Array.Empty<short>(), 16000));
        Assert.Equal(1000, Assert.Single(new PassThroughVad().Detect(new short[16000], 16000)).EndMs);
    }

    [Fact]
    public void The_vad_stage_cuts_silence_but_returns_the_original_when_nothing_is_detected()
    {
        var audio = Hush(1000).Concat(Tone(500)).Concat(Hush(1000)).ToArray();
        var wav = Wav.Encode(audio, 16000);
        var cut = VadStage.Apply(new EnergyVad(), wav);
        Assert.True(cut.Length < wav.Length / 2);
        var quiet = Wav.Encode(Hush(1000), 16000);
        Assert.Same(quiet, VadStage.Apply(new EnergyVad(), quiet));
    }

    [Fact]
    public void Probability_spans_respect_minimum_speech_and_merge_across_short_dips()
    {
        float[] p = [0, 0, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0];
        var spans = VadSpans.FromProbabilities(p, 100, 0.5f, 200, 300, 0, 1600);
        Assert.Single(spans);                       // the lone 100 ms blip is too short; the dip of one window merges
        Assert.Equal((200, 700), (spans[0].StartMs, spans[0].EndMs));
    }

    [Fact]
    public void Wav_round_trips()
    {
        short[] s = [1, -2, 300];
        var (back, rate) = Wav.ReadPcm16(Wav.Encode(s, 16000));
        Assert.Equal(s, back);
        Assert.Equal(16000, rate);
    }
}
