using HighTemplar.Engine;
using SherpaOnnx;

namespace HighTemplar.Speech;

/// <summary>Files of a NeMo transducer export (for example Parakeet TDT v3 int8) in one folder. Nothing is downloaded by the app.</summary>
public sealed record ParakeetModelFiles(string Folder, string Encoder = "encoder.int8.onnx", string Decoder = "decoder.int8.onnx",
    string Joiner = "joiner.int8.onnx", string Tokens = "tokens.txt")
{
    public bool Exists => new[] { Encoder, Decoder, Joiner, Tokens }.All(f => File.Exists(Path.Combine(Folder, f)));
}

/// <summary>
/// Experimental local provider (sherpa-onnx offline recognizer running a Parakeet transducer). It is a candidate, not the default:
/// a bounded hardware comparison against offline Whisper decides that. Vocabulary hints are ignored (the model has no hint input).
/// </summary>
public sealed class ParakeetProvider : IOfflineTranscriber, IProviderCapabilitySource, IDisposable
{
    readonly ParakeetModelFiles files;
    readonly int threads;
    OfflineRecognizer? recognizer;
    readonly object gate = new();

    public ParakeetProvider(ParakeetModelFiles files, int threads = 4) { this.files = files; this.threads = threads; }

    public ProviderId Id => ProviderId.Parakeet;
    public bool IsAvailable => files.Exists;
    public ProviderCapabilities Capabilities => new(IsLocal: true, NeedsNetwork: false, SupportsVocabulary: false, SupportsLivePreview: false,
        SupportsLanguageDetection: true, IsExperimental: true, IsMetered: false);

    OfflineRecognizer Load()
    {
        lock (gate)
        {
            if (recognizer is not null) return recognizer;
            var cfg = new OfflineRecognizerConfig();
            cfg.ModelConfig.Transducer.Encoder = Path.Combine(files.Folder, files.Encoder);
            cfg.ModelConfig.Transducer.Decoder = Path.Combine(files.Folder, files.Decoder);
            cfg.ModelConfig.Transducer.Joiner = Path.Combine(files.Folder, files.Joiner);
            cfg.ModelConfig.Tokens = Path.Combine(files.Folder, files.Tokens);
            cfg.ModelConfig.ModelType = "nemo_transducer";
            cfg.ModelConfig.NumThreads = threads;
            cfg.ModelConfig.Provider = "cpu";
            cfg.DecodingMethod = "greedy_search";
            return recognizer = new OfflineRecognizer(cfg);
        }
    }

    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        if (!IsAvailable) throw new ProviderException(ReasonCode.OfflineEngineMissing, "Parakeet model files are not installed.", transient: false);
        return Task.Run(() =>
        {
            try
            {
                var (samples, rate) = Wav.ReadPcm16(request.Wav);
                var f = new float[samples.Length];
                for (int i = 0; i < f.Length; i++) f[i] = samples[i] / 32768f;
                var rec = Load();
                using var stream = rec.CreateStream();
                stream.AcceptWaveform(rate, f);
                rec.Decode(stream);
                return stream.Result.Text.Trim();
            }
            catch (ProviderException) { throw; }
            catch (Exception e) { throw new ProviderException(ReasonCode.OfflineEngineFailed, "Parakeet failed: " + e.GetType().Name, transient: false, inner: e); }
        }, ct);
    }

    public void Dispose() => recognizer?.Dispose();
}
