using SherpaOnnx;
using SonicScript.Core.Meetings;

namespace SonicScript.LocalWhisper;

/// <summary>
/// Lokale Sprecher-Erkennung mit sherpa-onnx (pyannote-Segmentierung + Stimm-Merkmale, Clustering).
/// Die Anzahl der Sprecher wird automatisch bestimmt.
/// </summary>
public sealed class SherpaSpeakerDiarizer(string segmentationModel, string embeddingModel, float threshold = 0.5f) : ISpeakerDiarizer
{
    public IReadOnlyList<SpeakerSpan> Diarize(short[] samples, CancellationToken ct)
    {
        var config = new OfflineSpeakerDiarizationConfig();
        config.Segmentation.Pyannote.Model = segmentationModel;
        config.Segmentation.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        config.Segmentation.Provider = "cpu";
        config.Embedding.Model = embeddingModel;
        config.Embedding.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        config.Embedding.Provider = "cpu";
        config.Clustering.NumClusters = -1;
        config.Clustering.Threshold = threshold;
        config.MinDurationOn = 0.3f;
        config.MinDurationOff = 0.5f;

        using var sd = new OfflineSpeakerDiarization(config);
        if (sd.SampleRate != 16000) throw new InvalidOperationException("diarization_rate_" + sd.SampleRate);
        ct.ThrowIfCancellationRequested();
        var floats = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++) floats[i] = samples[i] / 32768f;
        var segments = sd.Process(floats);
        return segments.Select(s => new SpeakerSpan(TimeSpan.FromSeconds(s.Start), TimeSpan.FromSeconds(s.End), s.Speaker)).ToList();
    }
}
