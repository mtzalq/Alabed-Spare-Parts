using System.IO;
using System.Media;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Views;

/// <summary>Plays the in-memory tones. Never throws: a machine with no sound device just stays quiet. COMPILES ONLY.</summary>
public static class SoundService
{
    private static readonly Dictionary<SoundKind, byte[]> Cache = new();

    public static void Play(SoundKind kind)
    {
        try
        {
            if (!Cache.TryGetValue(kind, out var wav)) Cache[kind] = wav = Tones.Wav(kind);
            var player = new SoundPlayer(new MemoryStream(wav));
            player.Play();   // async: does not block typing
        }
        catch (Exception) { }
    }
}
