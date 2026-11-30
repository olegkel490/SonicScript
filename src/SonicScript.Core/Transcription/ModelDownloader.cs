using System.Formats.Tar;
using ICSharpCode.SharpZipLib.BZip2;

namespace SonicScript.Core.Transcription;

public sealed class ModelDownloader(HttpClient http, string modelsDirectory)
{
    public string PathFor(WhisperModelInfo model) => Path.Combine(modelsDirectory, model.FileName);

    /// <summary>Für Parakeet nötige Dateien im Modellordner.</summary>
    public static readonly string[] ParakeetFiles = ["encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt"];

    public bool IsInstalled(WhisperModelInfo model)
    {
        var p = PathFor(model);
        if (model.Engine == ModelEngine.Parakeet)
            return Directory.Exists(p) && ParakeetFiles.All(f => File.Exists(Path.Combine(p, f)));
        return File.Exists(p) && new FileInfo(p).Length > model.ApproxBytes / 2;
    }

    /// <summary>Lädt nach "*.part"; Whisper: GGML-Magic prüfen; Parakeet: tar.bz2 entpacken. progress: 0..1</summary>
    public async Task<string> DownloadAsync(WhisperModelInfo model, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(modelsDirectory);
        var target = PathFor(model);
        var part = target + ".part";

        using (var resp = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? model.ApproxBytes;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buf = new byte[1 << 16];
            long done = 0;
            int n;
            var share = model.Engine == ModelEngine.Parakeet ? 0.9 : 1.0; // Rest: Entpacken
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                progress?.Report(Math.Min(share, share * done / total));
            }
        }

        if (model.Engine == ModelEngine.Parakeet)
        {
            try
            {
                await Task.Run(() => ExtractParakeet(part, target, ct), ct).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(part);
            }
            if (!IsInstalled(model)) throw new InvalidDataException("incomplete_model");
            progress?.Report(1);
            return target;
        }

        var head = new byte[4];
        await using (var fs = File.OpenRead(part))
            _ = await fs.ReadAsync(head, ct).ConfigureAwait(false);
        if (!WhisperModelCatalog.HasGgmlMagic(head))
        {
            File.Delete(part);
            throw new InvalidDataException("not_a_ggml_model");
        }
        File.Move(part, target, overwrite: true);
        return target;
    }

    /// <summary>Nur die benötigten Dateien aus dem Archiv übernehmen (flach in den Zielordner).</summary>
    internal static void ExtractParakeet(string archive, string targetDir, CancellationToken ct)
    {
        var tmp = targetDir + ".tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        using (var fs = File.OpenRead(archive))
        using (var bz = new BZip2InputStream(fs))
        using (var tar = new TarReader(bz))
        {
            while (tar.GetNextEntry() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                var name = Path.GetFileName(entry.Name);
                if (!ParakeetFiles.Contains(name)) continue;
                entry.ExtractToFile(Path.Combine(tmp, name), overwrite: true);
            }
        }
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        Directory.Move(tmp, targetDir);
    }
}
