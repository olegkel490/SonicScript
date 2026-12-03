using System.Diagnostics;
using SonicScript.Core.Audio;
using SonicScript.Core.Transcription;

namespace SonicScript.LocalWhisper;

/// <summary>Lokale Erkenner (Whisper oder Parakeet) mit gemeinsamer Schnittstelle für Vorladen und Benchmark.</summary>
public interface ILocalTranscriber : ITranscriber, IDisposable
{
    void Preload();

    /// <summary>Modell aus dem Speicher entfernen (wird beim nächsten Gebrauch neu geladen). false = gerade in Benutzung.</summary>
    bool Unload();

    bool IsLoaded { get; }
}

public static class LocalTranscribers
{
    public static ILocalTranscriber Create(WhisperModelInfo model, string path, bool useGpu) => model.Engine switch
    {
        ModelEngine.Parakeet => new ParakeetTranscriber(path),
        _ => new LocalWhisperTranscriber(path, useGpu),
    };

    /// <summary>Echtzeitfaktor: Rechenzeit / Audiolänge für 10 s Testsignal (kleiner = schneller).</summary>
    public static async Task<double> BenchmarkAsync(ILocalTranscriber t, string tempDirectory, CancellationToken ct)
    {
        Directory.CreateDirectory(tempDirectory);
        var wav = Path.Combine(tempDirectory, $"bench-{Guid.NewGuid():N}.wav");
        var duration = TimeSpan.FromSeconds(10);
        WavFile.WriteNoise(wav, duration);
        try
        {
            await Task.Run(t.Preload, ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            await t.TranscribeAsync(new TranscriptionRequest(wav, "de", null), ct).ConfigureAwait(false);
            return sw.Elapsed.TotalSeconds / duration.TotalSeconds;
        }
        finally
        {
            File.Delete(wav);
        }
    }

    /// <summary>Für Anzeige/Log: "Vulkan", "CPU" (Whisper) bzw. "Parakeet (CPU)".</summary>
    public static string RuntimeName(ILocalTranscriber t) =>
        t is ParakeetTranscriber ? "Parakeet (CPU)" : LocalWhisperTranscriber.LoadedRuntime ?? "?";
}
