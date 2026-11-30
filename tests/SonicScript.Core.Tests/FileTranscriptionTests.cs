using SonicScript.Core.Audio;
using SonicScript.Core.Transcription;

namespace SonicScript.Core.Tests;

public class FileTranscriptionTests
{
    private const int Rate = 16000;

    private static short[] Audio(params (double Seconds, bool Loud)[] parts)
    {
        var rnd = new Random(3);
        var list = new List<short>();
        foreach (var (sec, loud) in parts)
            for (var i = 0; i < (int)(sec * Rate); i++)
                list.Add(loud ? (short)(Math.Sin(2 * Math.PI * 250 * i / Rate) * 6000) : (short)rnd.Next(-20, 20));
        return list.ToArray();
    }

    private sealed class CountingTranscriber : ITranscriber
    {
        public int Calls;
        public Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
        {
            Calls++;
            var d = WavFile.GetDuration(request.AudioPath)!.Value;
            return Task.FromResult(new TranscriptionResult($"Teil {Calls} ({Math.Round(d.TotalSeconds)} s).", "de"));
        }
    }

    [Fact]
    public void SplitsLongAudioAtPauses()
    {
        // 3 × (25 s Sprache + 1 s Pause) + 10 s
        var a = Audio((25, true), (1, false), (25, true), (1, false), (25, true), (1, false), (10, true));
        var chunks = AudioChunker.Split(a, Rate);
        Assert.Equal(a.Length, chunks.Sum(c => c.Length));
        Assert.All(chunks, c => Assert.InRange(c.Length / (double)Rate, 1, 35.01));
        Assert.True(chunks.Count >= 3);
    }

    [Fact]
    public async Task TranscribesInChunksWithProgress()
    {
        using var dir = new TempDir();
        var a = Audio((25, true), (1, false), (25, true), (1, false), (8, true), (3, false));
        var t = new CountingTranscriber();
        var reports = new List<double>();
        var text = await FileTranscription.TranscribeAsync(t, a, Rate, "de", null, dir.Path, new SyncProgress(reports.Add), default);
        Assert.Equal(t.Calls, text.Split(Environment.NewLine + Environment.NewLine).Length);
        Assert.Equal(1.0, reports[^1]);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void OutputPathDoesNotOverwrite()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "Meeting.m4a");
        File.WriteAllText(Path.Combine(dir.Path, "Meeting.txt"), "alt");
        Assert.Equal(Path.Combine(dir.Path, "Meeting (2).txt"), FileTranscription.OutputPath(src));
        Assert.True(FileTranscription.IsSupported("x.MP4"));
        Assert.False(FileTranscription.IsSupported("x.pdf"));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
