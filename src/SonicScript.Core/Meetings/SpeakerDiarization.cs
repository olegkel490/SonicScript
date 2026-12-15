using System.Formats.Tar;
using ICSharpCode.SharpZipLib.BZip2;

namespace SonicScript.Core.Meetings;

/// <summary>Ein Sprecherabschnitt aus der Sprecher-Erkennung. Speaker: 0, 1, 2 … (Reihenfolge des ersten Auftretens).</summary>
public sealed record SpeakerSpan(TimeSpan Start, TimeSpan End, int Speaker);

/// <summary>Wer spricht wann (16 kHz mono)?</summary>
public interface ISpeakerDiarizer
{
    IReadOnlyList<SpeakerSpan> Diarize(short[] samples, CancellationToken ct);
}

public static class SpeakerTurns
{
    /// <summary>
    /// Abschnitte desselben Sprechers mit kurzer Pause verbinden und zu lange teilen – so entstehen Stücke, die sich
    /// gut einzeln erkennen lassen. Sprecher werden nach erstem Auftreten neu nummeriert.
    /// </summary>
    public static List<SpeakerSpan> Merge(IEnumerable<SpeakerSpan> spans, TimeSpan maxGap, TimeSpan maxLength)
    {
        var order = new Dictionary<int, int>();
        var merged = new List<SpeakerSpan>();
        foreach (var s in spans.Where(s => s.End > s.Start).OrderBy(s => s.Start))
        {
            if (!order.TryGetValue(s.Speaker, out var id)) order[s.Speaker] = id = order.Count;
            var span = s with { Speaker = id };
            if (merged.Count > 0 && merged[^1].Speaker == id && span.Start - merged[^1].End <= maxGap &&
                span.End - merged[^1].Start <= maxLength)
                merged[^1] = merged[^1] with { End = span.End };
            else
                merged.Add(span);
        }
        // Zu lange Einzelabschnitte gleichmäßig teilen.
        var result = new List<SpeakerSpan>();
        foreach (var s in merged)
        {
            var parts = Math.Max(1, (int)Math.Ceiling((s.End - s.Start) / maxLength));
            var len = (s.End - s.Start) / parts;
            for (var i = 0; i < parts; i++) result.Add(new SpeakerSpan(s.Start + len * i, i == parts - 1 ? s.End : s.Start + len * (i + 1), s.Speaker));
        }
        return result;
    }

    public static int CountSpeakers(IEnumerable<SpeakerSpan> spans) => spans.Select(s => s.Speaker).Distinct().Count();
}

/// <summary>Modelle für die Sprecher-Erkennung (sherpa-onnx): pyannote-Segmentierung + Stimm-Merkmale 3D-Speaker ERes2Net (zusammen ~47 MB; im Test mit 4 Sprechern das treffsicherste Modell).</summary>
public sealed class DiarizationModels(HttpClient http, string modelsDirectory)
{
    public const string SegmentationUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2";
    public const string EmbeddingUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_eres2net_base_sv_zh-cn_3dspeaker_16k.onnx";

    public string Directory => Path.Combine(modelsDirectory, "diarization");
    public string SegmentationPath => Path.Combine(Directory, "segmentation.onnx");
    public string EmbeddingPath => Path.Combine(Directory, "embedding.onnx");

    public bool IsInstalled => File.Exists(SegmentationPath) && File.Exists(EmbeddingPath) &&
                               new FileInfo(SegmentationPath).Length > 1_000_000 && new FileInfo(EmbeddingPath).Length > 10_000_000;

    public async Task EnsureAsync(CancellationToken ct)
    {
        if (IsInstalled) return;
        System.IO.Directory.CreateDirectory(Directory);
        if (!File.Exists(SegmentationPath))
        {
            var archive = SegmentationPath + ".tar.bz2.part";
            await DownloadAsync(SegmentationUrl, archive, ct).ConfigureAwait(false);
            try { await Task.Run(() => ExtractSegmentation(archive, SegmentationPath, ct), ct).ConfigureAwait(false); }
            finally { File.Delete(archive); }
        }
        if (!File.Exists(EmbeddingPath))
        {
            var part = EmbeddingPath + ".part";
            await DownloadAsync(EmbeddingUrl, part, ct).ConfigureAwait(false);
            File.Move(part, EmbeddingPath, overwrite: true);
        }
        if (!IsInstalled) throw new InvalidDataException("incomplete_model");
    }

    private async Task DownloadAsync(string url, string target, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    internal static void ExtractSegmentation(string archive, string target, CancellationToken ct)
    {
        using var fs = File.OpenRead(archive);
        using var bz = new BZip2InputStream(fs);
        using var tar = new TarReader(bz);
        while (tar.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetFileName(entry.Name) != "model.onnx") continue;
            entry.ExtractToFile(target, overwrite: true);
            return;
        }
        throw new InvalidDataException("segmentation_model_missing");
    }
}
