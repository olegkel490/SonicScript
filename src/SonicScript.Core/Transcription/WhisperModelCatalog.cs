namespace SonicScript.Core.Transcription;

public enum ModelEngine { Whisper, Parakeet }

/// <param name="FileName">Whisper: Dateiname; Parakeet: Ordnername (Archiv wird entpackt).</param>
public sealed record WhisperModelInfo(string Id, string FileName, long ApproxBytes, string Description, int QualityRank,
    ModelEngine Engine = ModelEngine.Whisper, string? DownloadUrl = null)
{
    public string Url => DownloadUrl ?? "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + FileName;
    public double ApproxMegabytes => ApproxBytes / 1024d / 1024d;
}

/// <summary>GGML-Modelle für whisper.cpp / Whisper.net.</summary>
public static class WhisperModelCatalog
{
    public static readonly IReadOnlyList<WhisperModelInfo> All =
    [
        new("base", "ggml-base.bin", 147_951_465, "Base – sehr schnell, einfache Qualität", 1),
        new("small-q5_1", "ggml-small-q5_1.bin", 190_085_487, "Small (q5) – schnell, gut für schwache Rechner", 2),
        new("small", "ggml-small.bin", 487_601_967, "Small – schnell, solide", 3),
        new("medium-q5_0", "ggml-medium-q5_0.bin", 539_212_467, "Medium (q5) – gut, langsamer", 4),
        new("large-v3-turbo-q5_0", "ggml-large-v3-turbo-q5_0.bin", 574_041_195, "Large v3 Turbo (q5) – empfohlen", 5),
        new("large-v3-turbo", "ggml-large-v3-turbo.bin", 1_624_555_275, "Large v3 Turbo – beste Qualität, groß", 6),
        // NVIDIA Parakeet TDT 0.6B v3 (sherpa-onnx, int8): sehr schnell auf der CPU, 25 europäische Sprachen.
        new("parakeet-tdt-v3", "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8", 487_211_443,
            "Parakeet v3 – sehr schnell, 25 europäische Sprachen (CPU)", 5, ModelEngine.Parakeet,
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2"),
    ];

    public static WhisperModelInfo? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    public static WhisperModelInfo Default => Find("large-v3-turbo-q5_0")!;

    /// <summary>GGML-Dateien beginnen mit der Magic-Zahl 0x67676d6c ("lmgg" little-endian).</summary>
    public static bool HasGgmlMagic(ReadOnlySpan<byte> head) =>
        head.Length >= 4 && BitConverter.ToUInt32(head[..4]) == 0x67676d6c;
}
