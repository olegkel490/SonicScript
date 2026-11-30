using SonicScript.App.Views;
using SonicScript.Core.Pipeline;
using SonicScript.Core.Transcription;
using SonicScript.Platform.Windows;

namespace SonicScript.App.Services;

/// <summary>Dateien (Audio/Video) transkribieren.</summary>
public sealed partial class AppController
{
    private FileTranscribeWindow? _filesWindow;

    public void OpenFileTranscription()
    {
        if (_filesWindow is null)
        {
            _filesWindow = new FileTranscribeWindow { Transcribe = TranscribeFileAsync };
            _filesWindow.Closed += (_, _) => _filesWindow = null;
            _filesWindow.Show();
        }
        _filesWindow.Activate();
    }

    /// <summary>Datei dekodieren, in Stücken erkennen, Textdatei daneben schreiben (sonst in Dokumente\SonicScript Transkripte).</summary>
    private async Task<string> TranscribeFileAsync(string path, IProgress<double> progress, CancellationToken ct)
    {
        var s = Settings;
        var transcriber = EnsureTranscriber() ?? throw new InvalidOperationException(Core.Localization.Strings.Get("toast.no_model"));
        var started = DateTime.UtcNow;
        var samples = await Task.Run(() => AudioFileDecoder.Decode16kMono(path, ct), ct);
        var lang = s.Transcription.Language == "auto" ? null : s.Transcription.Language;
        string text;
        try
        {
            text = await Task.Run(() => FileTranscription.TranscribeAsync(transcriber, samples, 16000, lang,
                DictationPipeline.BuildWhisperPrompt(s.Dictionary.Terms), AppPaths.Recordings, progress, ct), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && LocalFallbackTranscriber(s) is { } local)
        {
            Log.Error("File transcription (cloud), retry locally", ex);
            text = await Task.Run(() => FileTranscription.TranscribeAsync(local, samples, 16000, lang,
                DictationPipeline.BuildWhisperPrompt(s.Dictionary.Terms), AppPaths.Recordings, progress, ct), ct);
        }
        text = new Core.Text.DictionaryApplier(s.Dictionary).Apply(text);

        string output;
        try
        {
            output = FileTranscription.OutputPath(path);
            await File.WriteAllTextAsync(output, text, ct);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SonicScript Transkripte");
            Directory.CreateDirectory(folder);
            output = FileTranscription.OutputPath(path, folder);
            await File.WriteAllTextAsync(output, text, ct);
        }
        Log.Info($"File transcribed: {samples.Length / 16000.0 / 60:0.0} min audio in {(DateTime.UtcNow - started).TotalSeconds:0} s");
        return output;
    }
}
