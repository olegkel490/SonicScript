using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using SonicScript.Core.LanguageModel;

namespace SonicScript.App.Services;

/// <summary>
/// Eingebaute Offline-Glättung: lädt einmalig den llama.cpp-Server (offizielles Windows-Paket) und ein GGUF-Modell,
/// startet den Server bei Bedarf unsichtbar auf 127.0.0.1 und beendet ihn nach 15 Minuten ohne Nutzung.
/// SonicScript spricht ihn wie jeden OpenAI-kompatiblen Anbieter an.
/// </summary>
public sealed class LocalLlmServer(HttpClient http, string root) : IDisposable
{
    public static readonly TimeSpan IdleStop = TimeSpan.FromMinutes(15);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private string? _baseUrl;
    private string? _runningModel;
    private DateTime _lastUse = DateTime.UtcNow;
    private Timer? _idleTimer;

    private string ServerDir => Path.Combine(root, "server");
    private string ModelsDir => Path.Combine(root, "models");
    public string ModelPath(LocalLlmModel m) => Path.Combine(ModelsDir, m.FileName);

    public string? ServerExe => Directory.Exists(ServerDir)
        ? Directory.EnumerateFiles(ServerDir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault()
        : null;

    public bool IsInstalled(LocalLlmModel m) => ServerExe is not null && File.Exists(ModelPath(m));
    public bool IsRunning => _process is { HasExited: false } && _baseUrl is not null;

    /// <summary>Server-Paket und Modell herunterladen (fehlende Teile). progress 0..1</summary>
    public async Task InstallAsync(LocalLlmModel model, bool preferGpu, IProgress<double>? progress, CancellationToken ct)
    {
        if (ServerExe is null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LlamaServerRelease.LatestUrl);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("SonicScript", AppController.CurrentVersion.ToString(3)));
            using var resp = await http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var asset = LlamaServerRelease.Pick(LlamaServerRelease.ParseAssets(await resp.Content.ReadAsStringAsync(ct)), preferGpu)
                        ?? throw new InvalidOperationException("no_llama_package");
            var zip = Path.Combine(root, asset.Name + ".part");
            Directory.CreateDirectory(root);
            await DownloadAsync(asset.Url, zip, new Progress<double>(p => progress?.Report(p * 0.1)), ct);
            if (Directory.Exists(ServerDir)) Directory.Delete(ServerDir, true);
            ZipFile.ExtractToDirectory(zip, ServerDir);
            File.Delete(zip);
            Log.Info($"Local LLM server installed: {asset.Name}");
        }
        var target = ModelPath(model);
        if (!File.Exists(target))
        {
            Directory.CreateDirectory(ModelsDir);
            var part = target + ".part";
            await DownloadAsync(model.Url, part, new Progress<double>(p => progress?.Report(0.1 + p * 0.9)), ct);
            var head = new byte[4];
            await using (var fs = File.OpenRead(part)) _ = await fs.ReadAsync(head, ct);
            if (!LocalLlmCatalog.HasGgufMagic(head))
            {
                File.Delete(part);
                throw new InvalidDataException("not_a_gguf_model");
            }
            File.Move(part, target, overwrite: true);
            Log.Info($"Local LLM model installed: {model.Id}");
        }
        progress?.Report(1);
    }

    private async Task DownloadAsync(string url, string path, IProgress<double> progress, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        var buf = new byte[1 << 16];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0) progress.Report((double)done / total);
        }
    }

    /// <summary>Server starten (falls nötig) und Basisadresse liefern. Wirft, wenn nicht installiert oder Start scheitert.</summary>
    public async Task<string> EnsureStartedAsync(LocalLlmModel model, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _lastUse = DateTime.UtcNow;
            if (IsRunning && _runningModel == model.Id) return _baseUrl!;
            StopCore();
            var exe = ServerExe ?? throw new InvalidOperationException("builtin_not_installed");
            var modelPath = ModelPath(model);
            if (!File.Exists(modelPath)) throw new InvalidOperationException("builtin_not_installed");

            var port = FreePort();
            var gpu = exe.Contains("vulkan", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "ggml-vulkan.dll"));
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            foreach (var a in new[] { "-m", modelPath, "--host", "127.0.0.1", "--port", port.ToString(), "-c", "4096",
                                      "-t", Math.Clamp(Environment.ProcessorCount / 2, 2, 8).ToString(), "--no-webui" })
                psi.ArgumentList.Add(a);
            if (gpu) { psi.ArgumentList.Add("-ngl"); psi.ArgumentList.Add("99"); }
            var p = Process.Start(psi) ?? throw new InvalidOperationException("builtin_start_failed");
            p.OutputDataReceived += (_, _) => { };
            p.ErrorDataReceived += (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            var url = $"http://127.0.0.1:{port}";

            // Laden des Modells dauert je nach PC einige Sekunden.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (p.HasExited) throw new InvalidOperationException("builtin_start_failed (exit " + p.ExitCode + ")");
                try
                {
                    using var health = await http.GetAsync(url + "/health", ct);
                    if (health.StatusCode == HttpStatusCode.OK) break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(500, ct);
            }
            if (DateTime.UtcNow >= deadline) { StopCore(); throw new TimeoutException("builtin_start_timeout"); }

            _baseUrl = url + "/v1";
            _runningModel = model.Id;
            _idleTimer ??= new Timer(_ => { if (DateTime.UtcNow - _lastUse > IdleStop) Stop(); }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            Log.Info($"Local LLM server started ({model.Id}, {(gpu ? "GPU" : "CPU")})");
            return _baseUrl;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Touch() => _lastUse = DateTime.UtcNow;

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Stop()
    {
        _gate.Wait();
        try { StopCore(); }
        finally { _gate.Release(); }
    }

    private void StopCore()
    {
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); }
        catch (Exception) { }
        _process?.Dispose();
        _process = null;
        _baseUrl = null;
        _runningModel = null;
    }

    public void Dispose()
    {
        _idleTimer?.Dispose();
        StopCore();
    }
}

/// <summary>Chat-Client für den eingebauten Server: startet ihn beim ersten Aufruf und reicht dann weiter.</summary>
public sealed class BuiltInChatClient(LocalLlmServer server, LocalLlmModel model, HttpClient http) : IChatClient
{
    public async Task<string> CompleteAsync(string systemPrompt, string userMessage, double temperature, CancellationToken ct)
    {
        var url = await server.EnsureStartedAsync(model, ct);
        server.Touch();
        var client = new OpenAiCompatibleChatClient(http, url, model.Id, null) { Timeout = TimeSpan.FromSeconds(120) };
        return await client.CompleteAsync(systemPrompt, userMessage, temperature, ct);
    }
}
