using System.Net;
using System.Text;
using System.Text.Json;
using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.Providers;
using Microsoft.Extensions.DependencyInjection;

namespace HighTemplar.Tests;

public class DiagnosticsPrivacyTests
{
    const string Secret = "ZEBRA-SECRET-PHRASE-42";

    [Fact]
    public async Task Serialized_events_contain_no_transcript_text()
    {
        var rig = new Rig { };
        rig.Stt = new FakeStt(_ => Secret + " raw");
        var coordinator = new DictationCoordinator(rig.Audio, rig.Targets, rig.Stt, new FakeTransform((r, _) => Secret + " rewritten"),
            rig.Store, rig.Pipeline, rig.Clipboard, rig.Settings, rig.Clock, rig.Diagnostics);
        await coordinator.StartAsync(RecordingStyle.Tap);
        rig.Audio.Push(5, true);
        var result = await coordinator.StopAsync();
        Assert.Contains(Secret, result.Transcripts[0].RawText); // sanity: the text really flowed through

        var events = rig.Diagnostics.Events;
        Assert.NotEmpty(events);
        foreach (var e in events)
        {
            var json = DiagnosticsJson.Serialize(e);
            Assert.DoesNotContain(Secret, json);
            Assert.DoesNotContain("ZEBRA", json);
        }
    }

    [Fact]
    public void Event_types_have_no_free_text_properties()
    {
        var allowedStrings = new HashSet<string> { "ProcessName", "CapabilityClass", "ProfileId", "Provider", "Operation", "CommandId" };
        var types = typeof(DiagnosticEvent).Assembly.GetTypes().Where(t => typeof(DiagnosticEvent).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        Assert.True(types.Count >= 8);
        foreach (var t in types)
            foreach (var p in t.GetProperties())
            {
                Assert.DoesNotContain("Text", p.Name);
                Assert.DoesNotContain("Transcript", p.Name);
                Assert.DoesNotContain("Message", p.Name);
                if (p.PropertyType == typeof(string)) Assert.Contains(p.Name, allowedStrings);
                Assert.NotEqual(typeof(byte[]), p.PropertyType);
            }
    }

    [Fact]
    public void Events_serialize_with_discriminator_and_enum_names()
    {
        var json = DiagnosticsJson.Serialize(new InsertionResultEvent(Guid.NewGuid(), DateTimeOffset.UnixEpoch, InsertionStatus.Refused, InsertionStrategy.Refused, ReasonCode.ProtectedField));
        Assert.Contains("\"event\":\"insertion\"", json);
        Assert.Contains("ProtectedField", json);
    }

    [Fact]
    public void Jsonl_writer_appends_one_line_per_event()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ht2-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var w = new JsonLinesDiagnosticsWriter(dir, new FakeClock());
            w.Record(new TakeFailedEvent(Guid.NewGuid(), DateTimeOffset.UnixEpoch, ReasonCode.NoSpeechDetected, 12));
            w.Record(new TakeFailedEvent(Guid.NewGuid(), DateTimeOffset.UnixEpoch, ReasonCode.EmptyTake, 13));
            var lines = File.ReadAllLines(w.CurrentFile);
            Assert.Equal(2, lines.Length);
            Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}

public class PersistenceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "ht2-tests-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static Transcript T(string raw) => new(Guid.NewGuid(), DateTimeOffset.UtcNow, DictationMode.Clean, raw, "Clean " + raw, TranscriptStatus.Transformed);

    [Fact]
    public async Task Store_roundtrips_and_reloads_from_disk()
    {
        var paths = new HighTemplarPaths(_dir);
        var t = T("one");
        await new ProtectedTranscriptStore(paths, new NoProtector()).SaveAsync(t, default);
        var reloaded = new ProtectedTranscriptStore(paths, new NoProtector());
        var got = await reloaded.GetAsync(t.Id, default);
        Assert.Equal(t, got);
    }

    [Fact]
    public async Task Store_file_is_protected_not_plaintext()
    {
        var paths = new HighTemplarPaths(_dir);
        await new ProtectedTranscriptStore(paths, new DpapiProtector()).SaveAsync(T("plain-marker-text"), default);
        var bytes = File.ReadAllBytes(paths.Transcripts);
        Assert.DoesNotContain("plain-marker-text", Encoding.UTF8.GetString(bytes));
        var again = await new ProtectedTranscriptStore(paths, new DpapiProtector()).GetRecentAsync(3, default);
        Assert.Equal("plain-marker-text", Assert.Single(again).RawText);
    }

    [Fact]
    public async Task Store_caps_history_and_returns_newest_first()
    {
        var store = new ProtectedTranscriptStore(new HighTemplarPaths(_dir), new NoProtector(), maxItems: 4);
        for (int i = 0; i < 6; i++)
            await store.SaveAsync(T("t" + i) with { CreatedAt = DateTimeOffset.UnixEpoch.AddMinutes(i) }, default);
        var recent = await store.GetRecentAsync(10, default);
        Assert.Equal(4, recent.Count);
        Assert.Equal("t5", recent[0].RawText);
    }

    [Fact]
    public void Settings_roundtrip_and_convert_to_options()
    {
        var store = new ProtectedSettingsStore(new HighTemplarPaths(_dir), new NoProtector());
        Assert.Equal(1600, store.Load().PauseMs);
        store.Save(new AppSettings { PauseMs = 2000, Mode = DictationMode.Coding, ClipboardPolicy = ClipboardPolicy.PreservePreviousText });
        var loaded = store.Load();
        Assert.Equal(2000, loaded.PauseMs);
        Assert.Equal(DictationMode.Coding, loaded.ToOptions().Mode);
        Assert.Equal(2000, loaded.ToOptions().Segmentation.PauseMs);
    }

    [Fact]
    public void Default_path_is_under_local_app_data_HighTemplar2()
    {
        var p = HighTemplarPaths.ForUser();
        Assert.EndsWith("HighTemplar2", p.Root);
        Assert.NotEqual(HighTemplarPaths.PrototypeStatePath(), p.Settings);
    }

    string WritePrototypeState(IProtector protector)
    {
        Directory.CreateDirectory(_dir);
        string json = """
        {"PauseMs":2200,"HardEndMs":30000,"IdleStopMs":45000,"GuardMs":500,"Sensitivity":70,"InputDevice":"Mic 1","Last":5,"UseOffline":true,"Continuous":true,
         "Key":"gsk_fake_test_key",
         "History":[
           {"Id":"11111111-1111-1111-1111-111111111111","Captured":"2026-12-01T10:00:00+00:00","App":"notepad","Raw":"hello there","Versions":[{"Mode":1,"Text":"Hello there."}]},
           {"Id":"22222222-2222-2222-2222-222222222222","Captured":"2026-12-01T11:00:00+00:00","App":"code","Raw":"...","Versions":[]}
         ],
         "Preferences":[{"Id":"33333333-3333-3333-3333-333333333333","Kind":1,"Input":"teh","Value":"the","Scope":"","Count":3,"Pinned":false},
                        {"Id":"44444444-4444-4444-4444-444444444444","Kind":0,"Input":"","Value":"Kubernetes","Scope":"","Count":3,"Pinned":false}]}
        """;
        string path = Path.Combine(_dir, "state.dat");
        File.WriteAllBytes(path, protector.Protect(Encoding.UTF8.GetBytes(json)));
        return path;
    }

    [Fact]
    public void Migration_reads_prototype_state_and_never_modifies_it()
    {
        var protector = new DpapiProtector();
        string path = WritePrototypeState(protector);
        byte[] before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);

        var result = PrototypeMigrator.Read(path, protector);

        Assert.True(result.Found);
        Assert.Equal(2200, result.Settings.PauseMs);
        Assert.Equal(DictationMode.Coding, result.Settings.Mode);
        Assert.Equal(RecordingStyle.HandsFree, result.Settings.Style);
        Assert.Equal("", result.Settings.GroqApiKey); // secrets are opt-in
        var t = Assert.Single(result.Transcripts); // the "..." entry is dropped
        Assert.Equal("hello there", t.RawText);
        Assert.Equal("Hello there.", t.TransformedText);
        Assert.Equal(("teh", "the", ""), Assert.Single(result.Replacements));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Migration_can_include_api_key_when_asked()
    {
        var protector = new DpapiProtector();
        string path = WritePrototypeState(protector);
        Assert.Equal("gsk_fake_test_key", PrototypeMigrator.Read(path, protector, includeApiKey: true).Settings.GroqApiKey);
    }

    [Fact]
    public void Migration_with_missing_file_reports_not_found()
    {
        var r = PrototypeMigrator.Read(Path.Combine(_dir, "none.dat"), new NoProtector());
        Assert.False(r.Found);
    }
}

sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    { Calls++; return Task.FromResult(fn(request)); }
}

public class ProviderTests
{
    static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    static TranscriptionRequest Req => new(Wav.Encode(new byte[3200], 16000), ["Kubernetes"]);

    [Fact]
    public async Task Transcription_parses_text_and_sends_model_and_bearer_key()
    {
        string? model = null, auth = null;
        var h = new StubHandler(r =>
        {
            auth = r.Headers.Authorization?.ToString();
            model = r.Content!.ReadAsStringAsync().Result.Contains("whisper-large-v3-turbo") ? "ok" : "bad";
            return Json("""{"text":" hello "}""");
        });
        var p = new GroqTranscriptionProvider(new HttpClient(h), () => "test-key");
        Assert.Equal("hello", await p.TranscribeAsync(Req, default));
        Assert.Equal("ok", model);
        Assert.Equal("Bearer test-key", auth);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ReasonCode.ProviderAuthRejected, false)]
    [InlineData(HttpStatusCode.Forbidden, ReasonCode.ProviderAuthRejected, false)]
    [InlineData(HttpStatusCode.TooManyRequests, ReasonCode.ProviderRateLimited, true)]
    [InlineData(HttpStatusCode.InternalServerError, ReasonCode.ProviderUnavailable, true)]
    [InlineData(HttpStatusCode.BadGateway, ReasonCode.ProviderUnavailable, true)]
    [InlineData(HttpStatusCode.BadRequest, ReasonCode.ProviderBadResponse, false)]
    public async Task Http_errors_are_classified(HttpStatusCode code, ReasonCode reason, bool transient)
    {
        var p = new GroqTranscriptionProvider(new HttpClient(new StubHandler(_ => Json("{}", code))), () => "k");
        var ex = await Assert.ThrowsAsync<ProviderException>(() => p.TranscribeAsync(Req, default));
        Assert.Equal(reason, ex.Reason);
        Assert.Equal(transient, ex.IsTransient);
    }

    [Fact]
    public async Task Missing_key_is_permanent_and_makes_no_request()
    {
        var h = new StubHandler(_ => Json("{}"));
        var p = new GroqTranscriptionProvider(new HttpClient(h), () => "");
        var ex = await Assert.ThrowsAsync<ProviderException>(() => p.TranscribeAsync(Req, default));
        Assert.Equal(ReasonCode.ProviderMissingKey, ex.Reason);
        Assert.False(ex.IsTransient);
        Assert.Equal(0, h.Calls);
    }

    [Fact]
    public async Task Rate_limit_is_retried_through_retry_policy()
    {
        int n = 0;
        var h = new StubHandler(_ => ++n < 3 ? Json("{}", HttpStatusCode.TooManyRequests) : Json("""{"text":"done"}"""));
        var p = new GroqTranscriptionProvider(new HttpClient(h), () => "k");
        var r = await RetryPolicy.ExecuteAsync(c => p.TranscribeAsync(Req, c), new RetryOptions(3, 1, 1), new FakeClock(), default);
        Assert.True(r.Ok);
        Assert.Equal("done", r.Value);
        Assert.Equal(3, h.Calls);
    }

    [Fact]
    public async Task Transform_returns_rewrite_and_uses_gpt_oss_20b()
    {
        string body = "";
        var h = new StubHandler(r =>
        {
            body = r.Content!.ReadAsStringAsync().Result;
            return Json("""{"choices":[{"finish_reason":"stop","message":{"content":" Hello. "}}]}""");
        });
        var p = new GroqTransformProvider(new HttpClient(h), () => "k");
        Assert.Equal("Hello.", await p.TransformAsync(new("hello", DictationMode.Clean, []), default));
        Assert.Contains("openai/gpt-oss-20b", body);
    }

    [Fact]
    public async Task Transform_raw_mode_skips_the_network()
    {
        var h = new StubHandler(_ => Json("{}"));
        var p = new GroqTransformProvider(new HttpClient(h), () => "k");
        Assert.Equal("x", await p.TransformAsync(new("x", DictationMode.Raw, []), default));
        Assert.Equal(0, h.Calls);
    }

    [Fact]
    public async Task Incomplete_transform_is_rejected()
    {
        var h = new StubHandler(_ => Json("""{"choices":[{"finish_reason":"length","message":{"content":"cut"}}]}"""));
        var p = new GroqTransformProvider(new HttpClient(h), () => "k");
        var ex = await Assert.ThrowsAsync<ProviderException>(() => p.TransformAsync(new("x", DictationMode.Clean, []), default));
        Assert.Equal(ReasonCode.TransformIncomplete, ex.Reason);
    }

    [Fact]
    public async Task Offline_engine_missing_gives_clear_reason()
    {
        var p = new OfflineWhisperProvider(Path.Combine(Path.GetTempPath(), "ht2-missing-" + Guid.NewGuid().ToString("N")));
        Assert.False(p.Installed);
        var ex = await Assert.ThrowsAsync<ProviderException>(() => p.TranscribeAsync(Req, default));
        Assert.Equal(ReasonCode.OfflineEngineMissing, ex.Reason);
        Assert.False(ex.IsTransient);
    }

    [Fact]
    public void Resampler_converts_to_16k()
    {
        var pcm = new byte[48000 * 2]; // 1 s at 48 kHz
        var wav = Wav.Encode(pcm, 48000);
        var outWav = Wav16k.Resample(wav);
        Assert.Equal(16000, BitConverter.ToInt32(outWav, 24));
        Assert.Equal(44 + 16000 * 2, outWav.Length);
    }
}

public class ApplicationTests
{
    ServiceProvider Build(Rig rig)
    {
        var s = new ServiceCollection();
        s.AddSingleton<IAudioCapture>(rig.Audio);
        s.AddSingleton<ITargetTracker>(rig.Targets);
        s.AddSingleton<IInsertionService>(rig.Insertion);
        s.AddSingleton<IClipboardService>(rig.Clipboard);
        s.AddSingleton<ITranscriptionProvider>(rig.Stt);
        s.AddSingleton<ITransformProvider>(rig.Transform);
        s.AddSingleton<ITranscriptStore>(rig.Store);
        s.AddHighTemplarCore(new DictationOptions { Segmentation = new(StartupExclusionMs: 0), Retry = new(1, 1, 1) });
        return s.BuildServiceProvider();
    }

    [Fact]
    public async Task Di_resolves_all_use_cases_and_toggle_runs_a_take()
    {
        var rig = new Rig();
        using var sp = Build(rig);
        foreach (var t in new[] { typeof(StartStopUseCase), typeof(HoldStartUseCase), typeof(HoldStopUseCase), typeof(SelectRecentUseCase),
            typeof(ChangeModeUseCase), typeof(RetransformUseCase), typeof(CopyTranscriptUseCase), typeof(InsertTranscriptUseCase), typeof(IRecentTranscripts) })
            Assert.NotNull(sp.GetRequiredService(t));

        var toggle = sp.GetRequiredService<StartStopUseCase>();
        Assert.True((await toggle.ToggleAsync()).Ok);
        rig.Audio.Push(5, true);
        Assert.True((await toggle.ToggleAsync()).Ok);
        Assert.Single(await rig.Store.GetRecentAsync(3, default));
    }

    [Fact]
    public async Task Copy_select_and_insert_again_use_cases_work()
    {
        var rig = new Rig();
        var t = new Transcript(Guid.NewGuid(), DateTimeOffset.UtcNow, DictationMode.Clean, "raw", "rewrite", TranscriptStatus.Transformed);
        await rig.Store.SaveAsync(t, default);
        using var sp = Build(rig);

        Assert.Equal(t.Id, (await sp.GetRequiredService<SelectRecentUseCase>().BySlotAsync(1))!.Id);
        Assert.Null(await sp.GetRequiredService<SelectRecentUseCase>().BySlotAsync(2));

        Assert.True((await sp.GetRequiredService<CopyTranscriptUseCase>().ExecuteAsync(t.Id)).Ok);
        Assert.Equal("rewrite", rig.Clipboard.Writes[^1]);
        Assert.True((await sp.GetRequiredService<CopyTranscriptUseCase>().ExecuteAsync(t.Id, raw: true)).Ok);
        Assert.Equal("raw", rig.Clipboard.Writes[^1]);

        var outcome = await sp.GetRequiredService<InsertTranscriptUseCase>().ExecuteAsync(t.Id);
        Assert.Equal(InsertionStatus.Inserted, outcome.Status);
        Assert.Equal("rewrite", rig.Insertion.Requests[^1].Text);
        Assert.Equal(TranscriptStatus.Inserted, (await rig.Store.GetAsync(t.Id, default))!.Status);
    }

    [Fact]
    public async Task Change_mode_and_retransform_use_cases()
    {
        var rig = new Rig();
        var t = new Transcript(Guid.NewGuid(), DateTimeOffset.UtcNow, DictationMode.Clean, "raw", null, TranscriptStatus.Transcribed);
        await rig.Store.SaveAsync(t, default);
        using var sp = Build(rig);
        Assert.Equal(DictationMode.Formal, (await sp.GetRequiredService<ChangeModeUseCase>().ForTranscriptAsync(t.Id, DictationMode.Formal))!.Mode);
        var re = await sp.GetRequiredService<RetransformUseCase>().ExecuteAsync(t.Id);
        Assert.Equal("Clean: raw", re!.TransformedText);
    }

    [Fact]
    public async Task Hold_start_and_stop()
    {
        var rig = new Rig();
        using var sp = Build(rig);
        Assert.Equal(ReasonCode.NotActive, (await sp.GetRequiredService<HoldStopUseCase>().ExecuteAsync()).Reason);
        Assert.True((await sp.GetRequiredService<HoldStartUseCase>().ExecuteAsync()).Ok);
        rig.Audio.Push(5, true);
        Assert.True((await sp.GetRequiredService<HoldStopUseCase>().ExecuteAsync()).Ok);
    }
}
