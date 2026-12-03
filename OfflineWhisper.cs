using System.Diagnostics;
using System.IO;

namespace HighTemplar;

static class OfflineWhisper
{
    static string Folder => Path.Combine(AppContext.BaseDirectory, "Offline");
    static string Engine => Path.Combine(Folder, "whisper-cli.exe");
    static string Model => Path.Combine(Folder, "ggml-base.en.bin");
    public static bool Installed => File.Exists(Engine) && File.Exists(Model);

    public static async Task<string> Transcribe(byte[] wav)
    {
        if (!Installed) throw new InvalidOperationException("Offline files are missing. Extract the entire High Templar: Psionic Speech package.");
        string path = Path.Combine(Path.GetTempPath(), $"psionic-{Guid.NewGuid():N}.wav");
        try
        {
            byte[] input = At16Khz(wav);
            try { await File.WriteAllBytesAsync(path, input); }
            finally { if (!ReferenceEquals(input, wav)) Array.Clear(input); }
            var start = new ProcessStartInfo(Engine)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Folder,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            foreach (string arg in new[] { "-m", Model, "-f", path, "-nt", "-np", "-ng", "-l", "en" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start offline transcription.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await errors;
                string result = (await output).Trim();
                if (process.ExitCode != 0 || result.Length == 0)
                    throw new InvalidOperationException("Offline transcription returned no text. Check the microphone and offline engine files.");
                return result;
            }
            finally
            {
                if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); }
            }
        }
        finally { File.Delete(path); }
    }

    static byte[] At16Khz(byte[] wav)
    {
        int rate = BitConverter.ToInt32(wav,24);
        if (rate == 16000) return wav;
        int count = (wav.Length-44)/2;
        int length = (int)((long)count*16000/rate);
        byte[] result = new byte[44+length*2];
        Array.Copy(wav,result,44);
        BitConverter.TryWriteBytes(result.AsSpan(4),result.Length-8);
        BitConverter.TryWriteBytes(result.AsSpan(24),16000);
        BitConverter.TryWriteBytes(result.AsSpan(28),32000);
        BitConverter.TryWriteBytes(result.AsSpan(40),length*2);
        for (int i=0;i<length;i++)
        {
            int from=(int)((long)i*rate/16000), to=Math.Min(count,(int)((long)(i+1)*rate/16000));
            int total=0;
            for (int j=from;j<to;j++) total+=BitConverter.ToInt16(wav,44+2*j);
            BitConverter.TryWriteBytes(result.AsSpan(44+2*i),(short)(total/(to-from)));
        }
        return result;
    }
}
