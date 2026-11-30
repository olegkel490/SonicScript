using Avalonia.Threading;
using SonicScript.App.Views;
using SonicScript.Core.Localization;
using SonicScript.Core.Meetings;
using SonicScript.Core.Pipeline;
using SonicScript.Platform.Windows;

namespace SonicScript.App.Services;

/// <summary>Meeting-Mitschrift: Mikrofon + PC-Ton, Live-Erkennung, Zusammenfassung mit Aufgaben.</summary>
public sealed partial class AppController
{
    private MeetingWindow? _meetingWindow;
    private MeetingAudioCapture? _meetingCapture;
    private MeetingTranscriber? _meetingTranscriber;

    public void OpenMeeting()
    {
        if (_meetingWindow is null)
        {
            var w = new MeetingWindow(Strings.Get("meeting.me"));
            w.StartRequested = StartMeetingAsync;
            w.StopRequested = StopMeetingAsync;
            w.SummarizeRequested = SummarizeMeetingAsync;
            w.SaveAsNoteRequested = SaveMeetingNoteAsync;
            w.Closing += (_, e) =>
            {
                if (w.IsRecording)
                {
                    e.Cancel = true;
                    Toast.Show(Strings.Get("meeting.stop_first"), isError: true);
                }
            };
            w.Closed += (_, _) => _meetingWindow = null;
            _meetingWindow = w;
            w.Show();
        }
        _meetingWindow.Activate();
    }

    private Task<bool> StartMeetingAsync(bool mic, bool system)
    {
        var s = Settings;
        var transcriber = EnsureTranscriber();
        if (transcriber is null)
        {
            Toast.Show(Strings.Get("toast.no_model"), isError: true);
            return Task.FromResult(false);
        }
        try
        {
            var lang = s.Transcription.Language == "auto" ? null : s.Transcription.Language;
            var mt = new MeetingTranscriber(transcriber, MeetingAudioCapture.Rate, AppPaths.Recordings, lang,
                DictationPipeline.BuildWhisperPrompt(s.Dictionary.Terms));
            mt.SegmentReady += seg => Dispatcher.UIThread.Post(() => _meetingWindow?.AddSegment(seg, mt.Segments));
            var cap = new MeetingAudioCapture();
            cap.Samples += (track, samples) => mt.Append(track, samples);
            cap.Level += (track, level) => Dispatcher.UIThread.Post(() => _meetingWindow?.SetLevel(track, level));
            cap.Failed += ex => Dispatcher.UIThread.Post(() =>
            {
                Log.Error("Meeting capture", ex);
                Toast.Show(Strings.Format("toast.mic_failed", Short(ex.Message)), isError: true);
            });
            cap.Start(mic, AudioRecorder.Resolve(s.Transcription.MicrophoneDevice, s.Transcription.MicrophoneName), system);
            _meetingCapture = cap;
            _meetingTranscriber = mt;
            SetTrayState("rec");
            Log.Info($"Meeting recording started (mic {mic}, system {system})");
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            Log.Error("Meeting start", ex);
            Toast.Show(Strings.Format("toast.mic_failed", Short(ex.Message)), isError: true);
            _meetingCapture?.Dispose();
            _meetingCapture = null;
            return Task.FromResult(false);
        }
    }

    private async Task<IReadOnlyList<MeetingSegment>> StopMeetingAsync()
    {
        var cap = _meetingCapture;
        var mt = _meetingTranscriber;
        _meetingCapture = null;
        _meetingTranscriber = null;
        if (cap is null || mt is null) return [];
        cap.Stop();
        var duration = cap.Elapsed;
        cap.Dispose();
        SetTrayState("busy");
        try
        {
            await Task.Run(() => mt.FinishAsync(CancellationToken.None));
            Log.Info($"Meeting recording finished: {duration.TotalMinutes:0.0} min, {mt.Segments.Count} segments, {mt.Failures} failed chunks");
            if (mt.Failures > 0) Toast.Show(Strings.Format("meeting.failures", mt.Failures), isError: true);
            return mt.Segments;
        }
        finally
        {
            mt.Dispose();
            SetTrayState("idle");
        }
    }

    private async Task<string?> SummarizeMeetingAsync(string transcript)
    {
        var s = Settings;
        var pipeline = new DictationPipeline(EnsureTranscriber() ?? new NoTranscriber(), CreateChatClient(s), CreateChatClient(s, fallback: true));
        var (summary, error) = await Task.Run(() => pipeline.SummarizeMeetingAsync(transcript, Strings.Language == "de", CancellationToken.None));
        if (summary is null)
            Toast.Show(error == "not_configured" ? Strings.Get("toast.mode_not_configured") : Strings.Format("toast.mode_failed", Short(error)), isError: true);
        return summary;
    }

    /// <summary>Mitschrift mit Zusammenfassung im Notizordner unter "Meetings" ablegen.</summary>
    private async Task<string?> SaveMeetingNoteAsync(string title, string markdown)
    {
        var folder = Settings.Notes.Folder;
        if (string.IsNullOrWhiteSpace(folder)) return null;
        var dir = Path.Combine(folder, "Meetings");
        Directory.CreateDirectory(dir);
        var safe = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim();
        var path = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd HHmm} {safe}.md");
        await File.WriteAllTextAsync(path, markdown);
        return path;
    }
}
