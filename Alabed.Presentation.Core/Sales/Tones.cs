namespace Alabed.Presentation.Core.Sales;

/// <summary>Success and error sounds (SAL-16/T-SAL-22a) made in memory: no sound files to ship. Success is one short high beep; error is two low, longer beeps, so the two are never confused.</summary>
public static class Tones
{
    private const int Rate = 22050;

    public static IReadOnlyList<(int Hz, int Ms)> Pattern(SoundKind kind)
        => kind == SoundKind.Success ? [(1175, 90)] : [(240, 170), (0, 60), (240, 220)];

    /// <summary>16-bit mono PCM WAV with a short fade on each tone so it does not click.</summary>
    public static byte[] Wav(SoundKind kind)
    {
        var samples = new List<short>();
        foreach (var (hz, ms) in Pattern(kind))
        {
            var n = Rate * ms / 1000;
            for (var i = 0; i < n; i++)
            {
                var fade = Math.Min(1.0, Math.Min(i, n - 1 - i) / (Rate * 0.006));
                samples.Add(hz == 0 ? (short)0 : (short)(Math.Sin(2 * Math.PI * hz * i / Rate) * 0.45 * 32767 * fade));
            }
        }
        using var ms2 = new MemoryStream(); using var w = new BinaryWriter(ms2);
        var dataLen = samples.Count * 2;
        w.Write("RIFF"u8); w.Write(36 + dataLen); w.Write("WAVE"u8); w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(dataLen);
        foreach (var s in samples) w.Write(s);
        return ms2.ToArray();
    }
}
