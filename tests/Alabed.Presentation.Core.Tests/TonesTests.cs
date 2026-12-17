using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class TonesTests
{
    [Fact] public void Both_sounds_are_valid_wav_files_and_clearly_different()   // T-SAL-22a (the sound itself is checked by ear on Windows)
    {
        var ok = Tones.Wav(SoundKind.Success); var bad = Tones.Wav(SoundKind.Error);
        foreach (var w in new[] { ok, bad })
        {
            System.Text.Encoding.ASCII.GetString(w, 0, 4).ShouldBe("RIFF"); System.Text.Encoding.ASCII.GetString(w, 8, 4).ShouldBe("WAVE");
            BitConverter.ToInt32(w, 4).ShouldBe(w.Length - 8); BitConverter.ToInt32(w, 40).ShouldBe(w.Length - 44);
        }
        bad.Length.ShouldBeGreaterThan(ok.Length * 3);
        Tones.Pattern(SoundKind.Success).Count(t => t.Hz > 0).ShouldBe(1);
        Tones.Pattern(SoundKind.Error).Count(t => t.Hz > 0).ShouldBe(2);
        Tones.Pattern(SoundKind.Error).Where(t => t.Hz > 0).Max(t => t.Hz).ShouldBeLessThan(Tones.Pattern(SoundKind.Success)[0].Hz);
    }
}
