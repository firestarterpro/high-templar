using System.Media;

namespace HighTemplar;

/// <summary>Embedded start/stop recording cues (formerly part of the WinForms toolbar skin).</summary>
static class Cues
{
    internal static readonly SoundPlayer Start = Load("start");
    internal static readonly SoundPlayer Stop = Load("stop");

    static SoundPlayer Load(string name)
    {
        using var stream = typeof(Cues).Assembly.GetManifestResourceStream($"HighTemplar.Assets.{name}.wav")
            ?? throw new InvalidOperationException($"Missing audio cue: {name}.wav");
        var player = new SoundPlayer(stream);
        player.Load();
        return player;
    }
}
