using SonicScript.Core.Audio;
using SonicScript.Core.Meetings;
using SonicScript.LocalWhisper;

namespace SonicScript.App.Tests;

/// <summary>Läuft nur, wenn DIARIZATION_DIR segmentation.onnx, embedding.onnx und four.wav (4 Sprecher) enthält.</summary>
public class DiarizationTests
{
    [Fact]
    public void FindsFourSpeakers()
    {
        var dir = Environment.GetEnvironmentVariable("DIARIZATION_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        var wav = PcmWav.Read(Path.Combine(dir, "four.wav"))!.Value;
        var d = new SherpaSpeakerDiarizer(Path.Combine(dir, "segmentation.onnx"), Path.Combine(dir, Environment.GetEnvironmentVariable("DIARIZATION_EMB") ?? "embedding.onnx"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var spans = d.Diarize(wav.Samples, default);
        Console.WriteLine($"{spans.Count} spans, {SpeakerTurns.CountSpeakers(spans)} speakers in {sw.Elapsed.TotalSeconds:0.0} s");
        foreach (var s in spans) Console.WriteLine($"  {s.Start.TotalSeconds:0.00}-{s.End.TotalSeconds:0.00} spk{s.Speaker}");
        Assert.Equal(4, SpeakerTurns.CountSpeakers(spans));
    }
}
