using SonicScript.Core.Audio;
using SonicScript.Core.Text;
using SonicScript.Core.Transcription;

namespace SonicScript.Core.Meetings;

/// <summary>
/// Ein erkannter Abschnitt. Source 0 = eigenes Mikrofon, 1 = PC-Ton (andere Teilnehmer); nach der Sprecher-Erkennung
/// 1, 2, 3 … = einzelne Teilnehmer.
/// </summary>
public sealed record MeetingSegment(int Source, TimeSpan Start, TimeSpan End, string Text);

/// <summary>
/// Live-Mitschrift für Meetings: getrennte Spuren für Mikrofon und PC-Ton, an Sprechpausen in Stücke geteilt und
/// nacheinander erkannt. Die Spur bestimmt den Sprecher ("Ich" / "Teilnehmer"). Fehlgeschlagene Stücke werden
/// einmal wiederholt und sonst markiert – die Aufnahme läuft weiter.
/// </summary>
public sealed class MeetingTranscriber : IDisposable
{
    private sealed class Track
    {
        public readonly List<short> Samples = [];
        public int CommittedUpTo;
    }

    private readonly ITranscriber _transcriber;
    private readonly int _rate;
    private readonly string _workDir;
    private readonly string? _language;
    private readonly string? _prompt;
    private readonly TimeSpan _target;
    private readonly TimeSpan _max;
    private readonly Track[] _tracks = [new(), new()];
    private readonly List<MeetingSegment> _segments = [];
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly TimeSpan _tick;

    public event Action<MeetingSegment>? SegmentReady;
    public int Failures { get; private set; }

    public MeetingTranscriber(ITranscriber transcriber, int rate, string workDirectory, string? language, string? prompt,
        TimeSpan? chunkTarget = null, TimeSpan? chunkMax = null, TimeSpan? tick = null)
    {
        _transcriber = transcriber;
        _rate = rate;
        _workDir = workDirectory;
        _language = language;
        _prompt = prompt;
        _target = chunkTarget ?? TimeSpan.FromSeconds(15);
        _max = chunkMax ?? TimeSpan.FromSeconds(30);
        _tick = tick ?? TimeSpan.FromMilliseconds(500);
        Directory.CreateDirectory(workDirectory);
        _worker = Task.Run(WorkAsync);
    }

    public void Append(int source, ReadOnlySpan<short> samples)
    {
        lock (_gate)
        {
            var t = _tracks[source];
            foreach (var s in samples) t.Samples.Add(s);
        }
    }

    /// <summary>Bisherige Länge einer Spur (für den Zeitabgleich).</summary>
    public TimeSpan Length(int source)
    {
        lock (_gate) return TimeSpan.FromSeconds(_tracks[source].Samples.Count / (double)_rate);
    }

    public IReadOnlyList<MeetingSegment> Segments
    {
        get { lock (_gate) return _segments.OrderBy(s => s.Start).ToList(); }
    }

    private async Task WorkAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await Task.Delay(_tick, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            for (var source = 0; source < _tracks.Length && !_stop.IsCancellationRequested; source++)
            {
                short[] tail;
                int start;
                lock (_gate)
                {
                    var t = _tracks[source];
                    start = t.CommittedUpTo;
                    tail = t.Samples.GetRange(start, t.Samples.Count - start).ToArray();
                }
                if (tail.Length < (int)(_target.TotalSeconds * _rate)) continue;
                if (AudioChunker.FindCut(tail, _rate, _target, _max, TimeSpan.FromMilliseconds(300)) is not { } cut) continue;
                await CommitAsync(source, start, tail.AsSpan(0, cut).ToArray(), _stop.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task CommitAsync(int source, int start, short[] chunk, CancellationToken ct)
    {
        var text = await TranscribeWithRetryAsync(chunk, ct).ConfigureAwait(false);
        MeetingSegment? seg = null;
        lock (_gate)
        {
            _tracks[source].CommittedUpTo = start + chunk.Length;
            if (text.Length > 0)
            {
                seg = new MeetingSegment(source, TimeSpan.FromSeconds(start / (double)_rate),
                    TimeSpan.FromSeconds((start + chunk.Length) / (double)_rate), text);
                _segments.Add(seg);
            }
        }
        if (seg is not null) SegmentReady?.Invoke(seg);
    }

    private async Task<string> TranscribeWithRetryAsync(short[] chunk, CancellationToken ct)
    {
        var path = Path.Combine(_workDir, $"meeting-{Guid.NewGuid():N}.wav");
        PcmWav.Write(path, chunk, _rate);
        var trim = SilenceTrimmer.Trim(path);
        try
        {
            if (!trim.HasSpeech) return "";
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var r = await _transcriber.TranscribeAsync(new TranscriptionRequest(trim.Path, _language, _prompt), ct).ConfigureAwait(false);
                    return HallucinationFilter.Clean(r.Text).Trim();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception) when (attempt < 2)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    Failures++;
                    return "[…]";
                }
            }
        }
        finally
        {
            TryDelete(path);
            if (trim.Path != path) TryDelete(trim.Path);
        }
    }

    /// <summary>Aufnahme beendet: restliche Stücke beider Spuren erkennen.</summary>
    public async Task FinishAsync(CancellationToken ct)
    {
        _stop.Cancel();
        try { await _worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
        for (var source = 0; source < _tracks.Length; source++)
        {
            while (true)
            {
                short[] tail;
                int start;
                lock (_gate)
                {
                    var t = _tracks[source];
                    start = t.CommittedUpTo;
                    tail = t.Samples.GetRange(start, t.Samples.Count - start).ToArray();
                }
                if (tail.Length < _rate / 5) break;
                var cut = tail.Length > (int)(_max.TotalSeconds * _rate)
                    ? AudioChunker.FindCut(tail, _rate, _target, _max, TimeSpan.FromMilliseconds(300)) ?? tail.Length
                    : tail.Length;
                await CommitAsync(source, start, tail.AsSpan(0, cut).ToArray(), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Nach der Aufnahme: eine Spur (z. B. PC-Ton) nach Sprechern aufteilen und je Sprecherabschnitt neu erkennen.
    /// Die Abschnitte bekommen Source = source + Sprechernummer (1, 2, 3 … für den PC-Ton). Liefert die Anzahl der
    /// Sprecher; bei höchstens einem bleibt die Mitschrift unverändert.
    /// </summary>
    public async Task<int> SplitBySpeakerAsync(ISpeakerDiarizer diarizer, int source, IProgress<double>? progress, CancellationToken ct)
    {
        short[] all;
        lock (_gate) all = _tracks[source].Samples.ToArray();
        if (all.Length < _rate * 5) return 0;
        var spans = await Task.Run(() => diarizer.Diarize(all, ct), ct).ConfigureAwait(false);
        var turns = SpeakerTurns.Merge(spans, TimeSpan.FromSeconds(1.5), _max);
        var speakers = SpeakerTurns.CountSpeakers(turns);
        if (speakers <= 1) return speakers;

        var replaced = new List<MeetingSegment>();
        for (var i = 0; i < turns.Count; i++)
        {
            var t = turns[i];
            var from = Math.Clamp((int)(t.Start.TotalSeconds * _rate), 0, all.Length);
            var to = Math.Clamp((int)(t.End.TotalSeconds * _rate), from, all.Length);
            if (to - from < _rate / 4) continue;
            var text = await TranscribeWithRetryAsync(all[from..to], ct).ConfigureAwait(false);
            if (text.Length > 0) replaced.Add(new MeetingSegment(source + t.Speaker, t.Start, t.End, text));
            progress?.Report((i + 1) / (double)turns.Count);
        }
        if (replaced.Count == 0) return 0;
        lock (_gate)
        {
            _segments.RemoveAll(s => s.Source == source);
            _segments.AddRange(replaced);
        }
        return speakers;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _stop.Cancel();
}
