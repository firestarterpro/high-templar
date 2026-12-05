using HighTemplar.Engine;
using HighTemplar.Speech;

namespace HighTemplar.Speech.Tests;

public class ParakeetProviderTests
{
    [Fact]
    public async Task Missing_model_files_report_unavailable_with_a_clear_reason()
    {
        using var p = new ParakeetProvider(new(Path.Combine(Path.GetTempPath(), "no-such-parakeet-" + Guid.NewGuid().ToString("N"))));
        Assert.False(p.IsAvailable);
        Assert.Equal(ProviderId.Parakeet, p.Id);
        var ex = await Assert.ThrowsAsync<ProviderException>(() => p.TranscribeAsync(new(Wav.Encode(new short[1600], 16000), []), default));
        Assert.Equal(ReasonCode.OfflineEngineMissing, ex.Reason);
        Assert.False(ex.Transient);
    }

    [Fact]
    public void Capabilities_mark_it_local_experimental_and_hint_free()
    {
        using var p = new ParakeetProvider(new("x"));
        var c = p.Capabilities;
        Assert.True(c.IsLocal && c.IsExperimental);
        Assert.False(c.NeedsNetwork || c.SupportsVocabulary || c.IsMetered);
    }
}

public class SileroVadTests
{
    static string? Model => Environment.GetEnvironmentVariable("HT_SILERO_MODEL") is { Length: > 0 } m && File.Exists(m) ? m : null;

    [Fact]
    public void Resampling_is_exact_at_16k_and_scales_length_otherwise()
    {
        short[] s = [0, 16384, -16384, 32767];
        Assert.Equal([0f, 0.5f, -0.5f], SileroVad.Resample16k(s, 16000)[..3]);
        Assert.Equal(1600, SileroVad.Resample16k(new short[4800], 48000).Length);
    }

    // Runs only where the owner (or CI) supplies the model: set HT_SILERO_MODEL to a local silero_vad.onnx.
    [Fact]
    public void With_the_model_present_silence_has_no_speech_and_probabilities_cover_the_audio()
    {
        if (Model is null) return;
        using var vad = new SileroVad(new(Model));
        var silence = new short[16000 * 2];
        var probs = vad.Probabilities(silence.Select(x => x / 32768f).ToArray());
        Assert.Equal(16000 * 2 / 512, probs.Length);
        Assert.All(probs, p => Assert.InRange(p, 0f, 1f));
        Assert.Empty(vad.Detect(silence, 16000));
    }

    [Fact]
    public void With_the_model_present_noise_bursts_do_not_crash_and_stay_in_range()
    {
        if (Model is null) return;
        using var vad = new SileroVad(new(Model));
        var rng = new Random(1);
        var noise = Enumerable.Range(0, 16000).Select(_ => (short)rng.Next(-8000, 8000)).ToArray();
        var spans = vad.Detect(noise, 16000);
        Assert.All(spans, s => Assert.InRange(s.EndMs, s.StartMs + 1, 1100));
    }
}
