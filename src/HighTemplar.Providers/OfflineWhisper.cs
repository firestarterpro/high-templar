using System.Diagnostics;
using HighTemplar.Engine;

namespace HighTemplar.Providers;

/// <summary>
/// Offline whisper.cpp provider ported from the prototype. If whisper-cli.exe or the model are missing it
/// reports ReasonCode.OfflineEngineMissing (permanent, not retried). The process path is not covered by tests
/// (needs the engine binaries); the resampler and the missing-files path are.
/// </summary>
public sealed class OfflineWhisperProvider(string folder) : ITranscriptionProvider
{
    string Engine => Path.Combine(folder, "whisper-cli.exe");
    string Model => Path.Combine(folder, "ggml-base.en.bin");
    public string Name => "offline-whisper-base-en";
    public bool Installed => File.Exists(Engine) && File.Exists(Model);

    public async Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        if (!Installed) throw new ProviderException(ReasonCode.OfflineEngineMissing, false);
        string path = Path.Combine(Path.GetTempPath(), $"psionic-{Guid.NewGuid():N}.wav");
        try
        {
            byte[] input = Wav16k.Resample(request.Wav);
            await File.WriteAllBytesAsync(path, input, ct);
            var start = new ProcessStartInfo(Engine)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = folder,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            foreach (string arg in new[] { "-m", Model, "-f", path, "-nt", "-np", "-ng", "-l", "en" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new ProviderException(ReasonCode.OfflineEngineMissing, false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var errors = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                await errors;
                string text = (await output).Trim();
                if (process.ExitCode != 0 || text.Length == 0) throw new ProviderException(ReasonCode.TranscriptionFailed, false);
                return text;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ProviderException(ReasonCode.ProviderTimeout, false);
            }
            finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); } }
        }
        finally { try { File.Delete(path); } catch { } }
    }
}

public static class Wav16k
{
    /// <summary>Box-filter resample of a 44-byte-header PCM16 mono WAV to 16 kHz (ported from the prototype).</summary>
    public static byte[] Resample(byte[] wav)
    {
        int rate = BitConverter.ToInt32(wav, 24);
        if (rate == 16000) return wav;
        int count = (wav.Length - 44) / 2;
        int length = (int)((long)count * 16000 / rate);
        byte[] result = new byte[44 + length * 2];
        Array.Copy(wav, result, 44);
        BitConverter.TryWriteBytes(result.AsSpan(4), result.Length - 8);
        BitConverter.TryWriteBytes(result.AsSpan(24), 16000);
        BitConverter.TryWriteBytes(result.AsSpan(28), 32000);
        BitConverter.TryWriteBytes(result.AsSpan(40), length * 2);
        for (int i = 0; i < length; i++)
        {
            int from = (int)((long)i * rate / 16000), to = Math.Min(count, (int)((long)(i + 1) * rate / 16000));
            if (to <= from) continue;
            int total = 0;
            for (int j = from; j < to; j++) total += BitConverter.ToInt16(wav, 44 + 2 * j);
            BitConverter.TryWriteBytes(result.AsSpan(44 + 2 * i), (short)(total / (to - from)));
        }
        return result;
    }
}
