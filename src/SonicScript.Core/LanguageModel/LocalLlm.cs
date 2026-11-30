using System.Text.Json;
using System.Text.RegularExpressions;

namespace SonicScript.Core.LanguageModel;

public sealed record LocalLlmModel(string Id, string Name, string Url, string FileName, long ApproxBytes, string Description);

/// <summary>Modelle für die eingebaute Offline-Glättung (GGUF, läuft über llama.cpp auf diesem PC).</summary>
public static class LocalLlmCatalog
{
    public static readonly IReadOnlyList<LocalLlmModel> All =
    [
        new("qwen2.5-3b", "Qwen 2.5 3B", "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf",
            "qwen2.5-3b-instruct-q4_k_m.gguf", 2_100_000_000, "Empfohlen – gutes Deutsch, ~2 GB, 8 GB RAM"),
        new("gemma-3-4b", "Gemma 3 4B", "https://huggingface.co/bartowski/google_gemma-3-4b-it-GGUF/resolve/main/google_gemma-3-4b-it-Q4_K_M.gguf",
            "google_gemma-3-4b-it-Q4_K_M.gguf", 2_500_000_000, "Etwas besser formuliert, ~2,5 GB, 8 GB RAM"),
        new("qwen2.5-1.5b", "Qwen 2.5 1.5B", "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf", 1_100_000_000, "Für schwächere PCs – schnell, einfachere Qualität"),
    ];

    public static LocalLlmModel Default => All[0];
    public static LocalLlmModel Find(string? id) => All.FirstOrDefault(m => m.Id == id) ?? Default;

    /// <summary>GGUF-Dateien beginnen mit "GGUF".</summary>
    public static bool HasGgufMagic(ReadOnlySpan<byte> head) => head.Length >= 4 && head[..4].SequenceEqual("GGUF"u8);
}

/// <summary>Auswahl des passenden llama.cpp-Pakets aus einem GitHub-Release (Windows x64, Vulkan oder CPU).</summary>
public static partial class LlamaServerRelease
{
    public const string LatestUrl = "https://api.github.com/repos/ggml-org/llama.cpp/releases/latest";

    [GeneratedRegex(@"bin-win-(?<kind>vulkan|cpu|avx2|avx)-x64\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex Asset();

    public static IReadOnlyList<(string Name, string Url)> ParseAssets(string releaseJson)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        if (!doc.RootElement.TryGetProperty("assets", out var assets)) return [];
        return assets.EnumerateArray()
            .Select(a => (a.GetProperty("name").GetString() ?? "", a.GetProperty("browser_download_url").GetString() ?? ""))
            .ToList();
    }

    /// <summary>Vulkan (Grafikkarte, fällt selbst auf CPU zurück) bevorzugt, sonst CPU; nie CUDA/HIP/SYCL.</summary>
    public static (string Name, string Url)? Pick(IEnumerable<(string Name, string Url)> assets, bool preferGpu)
    {
        var candidates = assets.Select(a => (a, m: Asset().Match(a.Name))).Where(x => x.m.Success).ToList();
        string[] order = preferGpu ? ["vulkan", "cpu", "avx2", "avx"] : ["cpu", "avx2", "avx", "vulkan"];
        foreach (var kind in order)
        {
            var hit = candidates.FirstOrDefault(x => x.m.Groups["kind"].Value.Equals(kind, StringComparison.OrdinalIgnoreCase));
            if (hit.a.Name is not null) return hit.a;
        }
        return null;
    }
}
