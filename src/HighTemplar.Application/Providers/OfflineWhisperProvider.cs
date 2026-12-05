using System.Diagnostics;
using HighTemplar.Engine;

namespace HighTemplar.Application.Providers;

public sealed record ProcessOutput(int ExitCode, string StandardOutput);

/// <summary>Seam for running the offline engine so the provider is testable without a process.</summary>
public interface IProcessRunner
{
    Task<ProcessOutput> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct);
}

public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<ProcessOutput> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = workingDirectory, StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new ProviderException(ReasonCode.OfflineEngineFailed, "Could not start offline transcription.", false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            await errors;
            return new(process.ExitCode, await output);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ProviderException(ReasonCode.OfflineEngineFailed, "Offline transcription timed out.", false); }
        finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); } }
    }
}

/// <summary>Port of the prototype's offline whisper.cpp path (whisper-cli.exe plus ggml-base.en.bin in an Offline folder).</summary>
public sealed class OfflineWhisperProvider(string offlineFolder, IProcessRunner runner) : IOfflineTranscriber
{
    string Engine => Path.Combine(offlineFolder, "whisper-cli.exe");
    string Model => Path.Combine(offlineFolder, "ggml-base.en.bin");
    public bool IsAvailable => Installed;
    public bool Installed => File.Exists(Engine) && File.Exists(Model);
    public ProviderId Id => ProviderId.OfflineWhisper;

    public async Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        if (!Installed)
            throw new ProviderException(ReasonCode.OfflineEngineMissing, "Offline files are missing. Extract the entire High Templar: Psionic Storm package.", false);
        string path = Path.Combine(Path.GetTempPath(), $"psionic-{Guid.NewGuid():N}.wav");
        byte[] input = Wav.At16Khz(request.Wav);
        try
        {
            await File.WriteAllBytesAsync(path, input, ct);
            var args = new[] { "-m", Model, "-f", path, "-nt", "-np", "-ng", "-l", "en" };
            var output = await runner.RunAsync(Engine, args, offlineFolder, TimeSpan.FromMinutes(2), ct);
            string text = output.StandardOutput.Trim();
            if (output.ExitCode != 0)
                throw new ProviderException(ReasonCode.OfflineEngineFailed, "Offline transcription failed. Check the offline engine files.", false);
            return text; // empty means silence; text hygiene decides
        }
        finally
        {
            if (!ReferenceEquals(input, request.Wav)) Array.Clear(input);
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}

/// <summary>Chooses cloud or offline per the current setting.</summary>
public sealed class RoutingTranscriptionProvider(IProviderSettings settings, GroqTranscriptionProvider cloud, OfflineWhisperProvider offline) : ITranscriptionProvider
{
    ITranscriptionProvider Active => settings.UseOffline ? offline : cloud;
    public ProviderId Id => Active.Id;
    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct) => Active.TranscribeAsync(request, ct);
}
