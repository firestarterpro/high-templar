using HighTemplar.Engine;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HighTemplar.Speech;

/// <summary>
/// Silero VAD (v5 ONNX, MIT licensed by its authors) behind <see cref="IVoiceActivityDetector"/>. Written for this project from the
/// public model interface: 16 kHz mono, 512-sample windows with a 64-sample context, a recurrent state of shape [2,1,128].
/// The model file is not in the repository; point <see cref="SileroVadOptions.ModelPath"/> at a local copy.
/// </summary>
public sealed record SileroVadOptions(string ModelPath, float Threshold = 0.5f, int MinSpeechMs = 200, int MinSilenceMs = 300, int PadMs = 80);

public sealed class SileroVad : IVoiceActivityDetector, IDisposable
{
    const int Window = 512, Context = 64, Rate = 16_000;
    readonly InferenceSession session;
    readonly SileroVadOptions o;

    public SileroVad(SileroVadOptions options)
    {
        o = options;
        var so = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1 };
        session = new InferenceSession(options.ModelPath, so);
    }

    /// <summary>Speech probability per 32 ms window. Exposed so the owner's bounded comparison can inspect it.</summary>
    public float[] Probabilities(ReadOnlySpan<float> pcm16k)
    {
        int n = pcm16k.Length / Window;
        var probs = new float[n];
        var state = new float[2 * 1 * 128];
        var ctx = new float[Context];
        var input = new float[Context + Window];
        for (int w = 0; w < n; w++)
        {
            Array.Copy(ctx, input, Context);
            pcm16k.Slice(w * Window, Window).CopyTo(input.AsSpan(Context));
            using var results = session.Run(
            [
                NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(input.ToArray(), [1, Context + Window])),
                NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>(state.ToArray(), [2, 1, 128])),
                NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new[] { (long)Rate }, Array.Empty<int>()))
            ]);
            probs[w] = results.First(r => r.Name == "output").AsTensor<float>().First();
            results.First(r => r.Name == "stateN").AsTensor<float>().ToArray().CopyTo(state, 0);
            Array.Copy(input, input.Length - Context, ctx, 0, Context);
        }
        return probs;
    }

    public IReadOnlyList<SpeechSpan> Detect(ReadOnlyMemory<short> samples, int sampleRate)
    {
        if (samples.Length == 0) return [];
        var pcm = Resample16k(samples.Span, sampleRate);
        return VadSpans.FromProbabilities(Probabilities(pcm), Window * 1000 / Rate, o.Threshold, o.MinSpeechMs, o.MinSilenceMs, o.PadMs,
            (int)((long)samples.Length * 1000 / sampleRate));
    }

    /// <summary>Linear resampling to 16 kHz float. Exact for 16 kHz input; adequate for a detector at other rates.</summary>
    public static float[] Resample16k(ReadOnlySpan<short> s, int rate)
    {
        if (rate == Rate) { var f = new float[s.Length]; for (int i = 0; i < f.Length; i++) f[i] = s[i] / 32768f; return f; }
        int outLen = (int)((long)s.Length * Rate / rate);
        var o2 = new float[outLen];
        for (int i = 0; i < outLen; i++)
        {
            double src = (double)i * rate / Rate; int a = (int)src; int b = Math.Min(a + 1, s.Length - 1);
            double fr = src - a; o2[i] = (float)((s[a] * (1 - fr) + s[b] * fr) / 32768.0);
        }
        return o2;
    }

    public void Dispose() => session.Dispose();
}
