using System.Reflection;
using HighTemplar.Windows.Native;

namespace HighTemplar.Windows.Audio;

public interface IStartCue
{
    /// <summary>Duration actually played; always within the engine's 400 ms startup exclusion window.</summary>
    int PlayedDurationMs { get; }
    bool Enabled { get; set; }
    /// <summary>Plays asynchronously and returns immediately.</summary>
    void Play();
}

/// <summary>
/// The prototype's start.wav lasts about 584 ms, longer than the 400 ms window where the segmenter ignores audio. The cue is trimmed
/// to <see cref="WavCue.ExclusionWindowMs"/> minus a safety margin with a short fade, played from memory by winmm.
/// </summary>
public sealed class StartCue : IStartCue, IDisposable
{
    public const int MaxCueMs = 340;
    readonly byte[] wav;
    nint pinned;

    public StartCue() : this(LoadEmbedded()) { }

    public StartCue(byte[] sourceWav)
    {
        wav = WavCue.TrimWithFade(sourceWav, MaxCueMs);
        PlayedDurationMs = Math.Min(WavCue.DurationMs(wav), MaxCueMs);
        // Unmanaged copy so PlaySound can read it for the whole async play without a GC move.
        pinned = System.Runtime.InteropServices.Marshal.AllocHGlobal(wav.Length);
        System.Runtime.InteropServices.Marshal.Copy(wav, 0, pinned, wav.Length);
    }

    public int PlayedDurationMs { get; }
    public bool Enabled { get; set; } = true;

    public void Play()
    {
        if (!Enabled || pinned == 0) return;
        Win32.PlaySound(pinned, 0, Win32.SND_MEMORY | Win32.SND_ASYNC | Win32.SND_NODEFAULT);
    }

    static byte[] LoadEmbedded()
    {
        using var s = typeof(StartCue).Assembly.GetManifestResourceStream("HighTemplar.Windows.start.wav")
                      ?? throw new InvalidOperationException("Start cue resource is missing.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (pinned == 0) return;
        Win32.PlaySound(0, 0, 0); // stop any playing cue before freeing its memory
        System.Runtime.InteropServices.Marshal.FreeHGlobal(pinned);
        pinned = 0;
    }
}
