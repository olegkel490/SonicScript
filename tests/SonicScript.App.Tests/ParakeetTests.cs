using SonicScript.Core.Transcription;
using SonicScript.LocalWhisper;

namespace SonicScript.App.Tests;

/// <summary>Läuft nur, wenn PARAKEET_DIR auf ein entpacktes Parakeet-Modell zeigt (zu groß für die CI).</summary>
public class ParakeetTests
{
    [Fact]
    public async Task RecognizesGermanSample()
    {
        var dir = Environment.GetEnvironmentVariable("PARAKEET_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        using var t = new ParakeetTranscriber(dir);
        var r = await t.TranscribeAsync(new TranscriptionRequest(Path.Combine(dir, "test_wavs", "de.wav"), "de", null), default);
        Assert.False(string.IsNullOrWhiteSpace(r.Text));
        Console.WriteLine("Parakeet: " + r.Text);
    }
}
