using SonicScript.Core.Audio;
using SonicScript.Core.Transcription;

namespace SonicScript.Core.Tests;

public class FileTranscriptionTests
{
    private const int Rate = 16000;

    private static short[] Audio(params (double Seconds, bool Loud)[] parts)
    {
        var rnd = new Random(3);
        var list = new List<short>();
        foreach (var (sec, loud) in parts)
            for (var i = 0; i < (int)(sec * Rate); i++)
                list.Add(loud ? (short)(Math.Sin(2 * Math.PI * 250 * i / Rate) * 6000) : (short)rnd.Next(-20, 20));
        return list.ToArray();
    }

    private sealed class CountingTranscriber : ITranscriber
    {
        public int Calls;
        public Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
        {
            Calls++;
            var d = WavFile.GetDuration(request.AudioPath)!.Value;
            return Task.FromResult(new TranscriptionResult($"Teil {Calls} ({Math.Round(d.TotalSeconds)} s).", "de"));
        }
    }

    [Fact]
    public void SplitsLongAudioAtPauses()
    {
        // 3 × (25 s Sprache + 1 s Pause) + 10 s
        var a = Audio((25, true), (1, false), (25, true), (1, false), (25, true), (1, false), (10, true));
        var chunks = AudioChunker.Split(a, Rate);
        Assert.Equal(a.Length, chunks.Sum(c => c.Length));
        Assert.All(chunks, c => Assert.InRange(c.Length / (double)Rate, 1, 35.01));
        Assert.True(chunks.Count >= 3);
    }

    [Fact]
    public async Task TranscribesInChunksWithProgress()
    {
        using var dir = new TempDir();
        var a = Audio((25, true), (1, false), (25, true), (1, false), (8, true), (3, false));
        var t = new CountingTranscriber();
        var reports = new List<double>();
        var text = await FileTranscription.TranscribeAsync(t, a, Rate, "de", null, dir.Path, new SyncProgress(reports.Add), default);
        Assert.Equal(t.Calls, text.Split(Environment.NewLine + Environment.NewLine).Length);
        Assert.Equal(1.0, reports[^1]);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void OutputPathDoesNotOverwrite()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "Meeting.m4a");
        File.WriteAllText(Path.Combine(dir.Path, "Meeting.txt"), "alt");
        Assert.Equal(Path.Combine(dir.Path, "Meeting (2).txt"), FileTranscription.OutputPath(src));
        Assert.True(FileTranscription.IsSupported("x.MP4"));
        Assert.False(FileTranscription.IsSupported("x.pdf"));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public class LocalModelTests
{
    [Fact]
    public void PicksVulkanOrCpuPackage()
    {
        var assets = new[]
        {
            ("llama-b6000-bin-macos-arm64.zip", "u1"),
            ("llama-b6000-bin-win-cuda-12.4-x64.zip", "u2"),
            ("llama-b6000-bin-win-vulkan-x64.zip", "u3"),
            ("llama-b6000-bin-win-cpu-x64.zip", "u4"),
            ("llama-b6000-bin-win-cpu-arm64.zip", "u5"),
        };
        Assert.Equal("u3", LanguageModel.LlamaServerRelease.Pick(assets, preferGpu: true)!.Value.Url);
        Assert.Equal("u4", LanguageModel.LlamaServerRelease.Pick(assets, preferGpu: false)!.Value.Url);
        Assert.Null(LanguageModel.LlamaServerRelease.Pick([("llama-bin-win-cuda-x64.zip", "x")], true));
    }

    [Fact]
    public void ParsesReleaseAssets()
    {
        var json = """{"tag_name":"b6000","assets":[{"name":"a.zip","browser_download_url":"https://x/a.zip"}]}""";
        Assert.Equal([("a.zip", "https://x/a.zip")], LanguageModel.LlamaServerRelease.ParseAssets(json));
    }

    [Fact]
    public void GgufMagic()
    {
        Assert.True(LanguageModel.LocalLlmCatalog.HasGgufMagic("GGUF\u0003"u8));
        Assert.False(LanguageModel.LocalLlmCatalog.HasGgufMagic("<htm"u8));
        Assert.Equal("qwen2.5-3b", LanguageModel.LocalLlmCatalog.Find("unknown").Id);
    }

    [Fact]
    public void ExtractsParakeetArchiveFlat()
    {
        using var dir = new TempDir();
        var archive = Path.Combine(dir.Path, "m.tar.bz2");
        using (var fs = File.Create(archive))
        using (var bz = new ICSharpCode.SharpZipLib.BZip2.BZip2OutputStream(fs))
        using (var tar = new System.Formats.Tar.TarWriter(bz))
        {
            foreach (var name in ModelDownloader.ParakeetFiles.Append("README.md").Append("test_wavs/de.wav"))
            {
                var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "sherpa-model/" + name)
                {
                    DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("x " + name)),
                };
                tar.WriteEntry(entry);
            }
        }
        var target = Path.Combine(dir.Path, "parakeet");
        ModelDownloader.ExtractParakeet(archive, target, default);
        Assert.Equal(ModelDownloader.ParakeetFiles.OrderBy(x => x), Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(x => x));

        var dl = new ModelDownloader(new HttpClient(), dir.Path);
        var model = WhisperModelCatalog.Find("parakeet-tdt-v3")!;
        Assert.Equal(ModelEngine.Parakeet, model.Engine);
        Assert.False(dl.IsInstalled(model));
        Directory.Move(target, dl.PathFor(model));
        Assert.True(dl.IsInstalled(model));
    }
}
