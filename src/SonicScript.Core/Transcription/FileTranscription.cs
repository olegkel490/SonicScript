using SonicScript.Core.Audio;
using SonicScript.Core.Text;

namespace SonicScript.Core.Transcription;

/// <summary>Teilt lange Aufnahmen an Sprechpausen in Stücke (20–35 s), damit Erkenner und Upload-Limits mitspielen.</summary>
public static class AudioChunker
{
    private const int FrameMs = 20;

    /// <summary>Schnittstelle im Stück: Mitte der längsten Pause ab 60 % des Ziels; ab der Maximallänge die leiseste Stelle. null = noch zu kurz.</summary>
    public static int? FindCut(short[] tail, int rate, TimeSpan target, TimeSpan max, TimeSpan minPause)
    {
        var frameLen = rate * FrameMs / 1000;
        var frames = tail.Length / frameLen;
        if (frames == 0) return null;
        var energy = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            for (var i = 0; i < frameLen; i++)
            {
                var v = tail[f * frameLen + i] / 32768.0;
                sum += v * v;
            }
            energy[f] = Math.Sqrt(sum / frameLen);
        }
        var speech = SilenceTrimmer.DetectSpeech(energy);
        var from = (int)(target.TotalMilliseconds * 0.6 / FrameMs);
        var maxFrames = (int)(max.TotalMilliseconds / FrameMs);
        var to = Math.Min(frames, maxFrames);
        var minPauseFrames = (int)(minPause.TotalMilliseconds / FrameMs);

        int bestStart = -1, bestLen = 0;
        for (var f = from; f < to;)
        {
            if (speech[f]) { f++; continue; }
            var s = f;
            while (f < to && !speech[f]) f++;
            if (f - s > bestLen) { bestLen = f - s; bestStart = s; }
        }
        if (bestLen >= minPauseFrames) return (bestStart + bestLen / 2) * frameLen;
        if (frames < maxFrames) return null;

        var quietest = from;
        for (var f = from; f < maxFrames; f++) if (energy[f] < energy[quietest]) quietest = f;
        return quietest * frameLen;
    }

    /// <summary>Ganze Aufnahme in Stücke teilen.</summary>
    public static IReadOnlyList<(int Start, int Length)> Split(short[] samples, int rate, TimeSpan? target = null, TimeSpan? max = null)
    {
        var t = target ?? TimeSpan.FromSeconds(20);
        var m = max ?? TimeSpan.FromSeconds(35);
        var result = new List<(int, int)>();
        var start = 0;
        while (start < samples.Length)
        {
            var rest = samples.Length - start;
            if (rest <= (int)(m.TotalSeconds * rate))
            {
                result.Add((start, rest));
                break;
            }
            var window = samples.AsSpan(start, Math.Min(rest, (int)(m.TotalSeconds * rate))).ToArray();
            var cut = FindCut(window, rate, t, m, TimeSpan.FromMilliseconds(300)) ?? window.Length;
            if (cut <= 0) cut = window.Length;
            result.Add((start, cut));
            start += cut;
        }
        return result;
    }
}

/// <summary>Audio-/Videodatei (bereits als 16-kHz-Mono-Samples) in Text umwandeln, Stück für Stück mit Fortschritt.</summary>
public static class FileTranscription
{
    public static async Task<string> TranscribeAsync(ITranscriber transcriber, short[] samples, int rate, string? language, string? prompt,
        string workDirectory, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(workDirectory);
        var chunks = AudioChunker.Split(samples, rate);
        var parts = new List<string>();
        for (var i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (start, length) = chunks[i];
            var path = Path.Combine(workDirectory, $"file-{Guid.NewGuid():N}.wav");
            PcmWav.Write(path, samples.AsSpan(start, length).ToArray(), rate);
            TrimResult? trim = null;
            try
            {
                trim = SilenceTrimmer.Trim(path);
                if (trim.HasSpeech)
                {
                    var r = await transcriber.TranscribeAsync(new TranscriptionRequest(trim.Path, language, prompt), ct).ConfigureAwait(false);
                    var text = HallucinationFilter.Clean(r.Text).Trim();
                    if (text.Length > 0) parts.Add(text);
                }
            }
            finally
            {
                TryDelete(path);
                if (trim is not null && trim.Path != path) TryDelete(trim.Path);
            }
            progress?.Report((i + 1) / (double)chunks.Count);
        }
        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>Unterstützte Endungen (Windows Media Foundation).</summary>
    public static readonly string[] Extensions = [".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".ogg", ".opus", ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".3gp", ".amr"];

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Zieldatei: "<Name>.txt" neben der Quelle; gibt es die schon, "<Name> (2).txt" usw.</summary>
    public static string OutputPath(string source, string? folder = null)
    {
        var dir = folder ?? Path.GetDirectoryName(source)!;
        var name = Path.GetFileNameWithoutExtension(source);
        var path = Path.Combine(dir, name + ".txt");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{name} ({n}).txt");
        return path;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
