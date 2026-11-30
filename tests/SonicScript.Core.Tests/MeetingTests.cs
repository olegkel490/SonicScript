using System.Text;
using SonicScript.Core.Audio;
using SonicScript.Core.Export;
using SonicScript.Core.Meetings;
using SonicScript.Core.Transcription;

namespace SonicScript.Core.Tests;

public class MeetingTests
{
    private const int Rate = 16000;

    private static short[] Audio(params (double Seconds, bool Loud)[] parts)
    {
        var rnd = new Random(4);
        var list = new List<short>();
        foreach (var (sec, loud) in parts)
            for (var i = 0; i < (int)(sec * Rate); i++)
                list.Add(loud ? (short)(Math.Sin(2 * Math.PI * 300 * i / Rate) * 6000) : (short)rnd.Next(-20, 20));
        return list.ToArray();
    }

    private sealed class LabelTranscriber(int failFirst = 0) : ITranscriber
    {
        private int _calls;
        public Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) <= failFirst) throw new InvalidOperationException("busy");
            var d = WavFile.GetDuration(request.AudioPath)!.Value;
            return Task.FromResult(new TranscriptionResult($"{Math.Round(d.TotalSeconds)}s gesprochen.", "de"));
        }
    }

    [Fact]
    public async Task TwoTracksBecomeOrderedSegments()
    {
        using var dir = new TempDir();
        using var mt = new MeetingTranscriber(new LabelTranscriber(), Rate, dir.Path, "de", null,
            TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromMilliseconds(10));
        var seen = 0;
        mt.SegmentReady += _ => Interlocked.Increment(ref seen);
        mt.Append(0, Audio((4, true), (1, false), (2, false)));   // ich: 0–4 s
        mt.Append(1, Audio((3, false), (4, true), (1, false)));   // Teilnehmer: 3–7 s
        await mt.FinishAsync(default);
        var segs = mt.Segments;
        Assert.True(segs.Count >= 2);
        Assert.Equal(segs.OrderBy(s => s.Start), segs);
        Assert.Contains(segs, s => s.Source == 0);
        Assert.Contains(segs, s => s.Source == 1);
        Assert.Equal(segs.Count, seen);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task FailedChunkIsRetriedThenMarked()
    {
        using var dir = new TempDir();
        using var ok = new MeetingTranscriber(new LabelTranscriber(failFirst: 1), Rate, dir.Path, "de", null);
        ok.Append(0, Audio((2, true)));
        await ok.FinishAsync(default);
        Assert.Equal(0, ok.Failures);
        Assert.DoesNotContain("[…]", ok.Segments[0].Text);

        using var bad = new MeetingTranscriber(new LabelTranscriber(failFirst: 99), Rate, dir.Path, "de", null);
        bad.Append(0, Audio((2, true)));
        await bad.FinishAsync(default);
        Assert.Equal(1, bad.Failures);
        Assert.Equal("[…]", bad.Segments[0].Text);
    }

    [Fact]
    public void TurnsMergeSameSpeakerAndUseNames()
    {
        var segs = new[]
        {
            new MeetingSegment(0, TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(10), "Hallo zusammen."),
            new MeetingSegment(0, TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(20), "Kurzer Stand."),
            new MeetingSegment(1, TimeSpan.FromSeconds(21), TimeSpan.FromSeconds(30), "Danke, passt."),
        };
        var turns = MeetingDocument.Turns(segs, ["Oleg", "Team"]);
        Assert.Equal(2, turns.Count);
        Assert.Equal("Hallo zusammen. Kurzer Stand.", turns[0].Text);
        Assert.Equal("Team", turns[1].Speaker);
        var md = MeetingDocument.ToMarkdown("Weekly", new DateTime(2026, 11, 30, 9, 0, 0), TimeSpan.FromMinutes(31), turns, "## Zusammenfassung\nAlles gut.");
        Assert.Contains("**Oleg** [00:00]: Hallo zusammen.", md);
        Assert.Contains("## Mitschrift", md);
    }

    [Fact]
    public void PdfIsWellFormedAndPaginates()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "m.pdf");
        var paragraphs = Enumerable.Range(0, 120).Select(i => $"**Oleg** [{i:00}:00]: Absatz {i} mit Umlauten äöüß und (Klammern) und Backslash \\ – Euro €.").ToList();
        SimplePdf.Write(path, "Meeting äöü", paragraphs);
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Count ", text);
        var count = int.Parse(System.Text.RegularExpressions.Regex.Match(text, @"/Count (\d+)").Groups[1].Value);
        Assert.True(count > 1);
        // Startadresse der xref-Tabelle stimmt
        var startxref = long.Parse(System.Text.RegularExpressions.Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value);
        Assert.StartsWith("xref", text[(int)startxref..]);
    }
}
