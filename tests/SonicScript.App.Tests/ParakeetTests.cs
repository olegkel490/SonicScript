using SonicScript.Core.Transcription;
using SonicScript.LocalWhisper;

namespace SonicScript.App.Tests;

/// <summary>Läuft nur, wenn PARAKEET_DIR auf ein entpacktes Parakeet-Modell zeigt (zu groß für die CI).</summary>
public class ParakeetTests
{
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int MallocTrim(nuint pad);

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

    [Fact]
    public async Task UnloadFreesMemoryAndReloadsOnDemand()
    {
        var dir = Environment.GetEnvironmentVariable("PARAKEET_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        using var t = new ParakeetTranscriber(dir);
        long Rss() { var p = System.Diagnostics.Process.GetCurrentProcess(); p.Refresh(); return p.WorkingSet64 / (1024 * 1024); }
        var before = Rss();
        t.Preload();
        Assert.True(t.IsLoaded);
        var loaded = Rss();
        Assert.True(t.Unload());
        Assert.False(t.IsLoaded);
        GC.Collect();
        // Linux/glibc gibt freigegebenen Heap erst mit malloc_trim zurück (Windows: große Blöcke sofort).
        if (OperatingSystem.IsLinux()) MallocTrim(0);
        var after = Rss();
        Console.WriteLine($"RSS MB: before {before}, loaded {loaded}, unloaded {after}");
        Assert.True(loaded - after > 200, $"expected to free >200 MB, freed {loaded - after}");
        var wav = Path.Combine(dir, "test_wavs", "de.wav");
        var r = await t.TranscribeAsync(new TranscriptionRequest(wav, "de", null), default);
        Assert.True(t.IsLoaded);
        Assert.False(string.IsNullOrWhiteSpace(r.Text));
    }
}
