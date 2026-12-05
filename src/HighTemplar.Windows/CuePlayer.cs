using System.Runtime.InteropServices;

namespace HighTemplar.Windows;

/// <summary>Start and stop cue sounds. Never throws: a missing file or audio device just means silence.</summary>
public sealed class CuePlayer(string directory)
{
    const uint SndAsync = 1, SndNoDefault = 2, SndFilename = 0x20000;
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string name, nint module, uint flags);

    public void PlayStart() => Play("start.wav");
    public void PlayStop() => Play("stop.wav");

    void Play(string file)
    {
        try
        {
            string path = Path.Combine(directory, file);
            if (File.Exists(path)) PlaySound(path, 0, SndFilename | SndAsync | SndNoDefault);
        }
        catch { }
    }
}
