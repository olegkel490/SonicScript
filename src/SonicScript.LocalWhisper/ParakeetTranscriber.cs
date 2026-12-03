using SherpaOnnx;
using SonicScript.Core.Audio;
using SonicScript.Core.Transcription;

namespace SonicScript.LocalWhisper;

/// <summary>
/// NVIDIA Parakeet TDT v3 über sherpa-onnx: sehr schnell auf der CPU, 25 europäische Sprachen (erkennt die Sprache
/// selbst). Erwartet den entpackten Modellordner (encoder/decoder/joiner.int8.onnx, tokens.txt).
/// </summary>
public sealed class ParakeetTranscriber : ILocalTranscriber
{
    private readonly string _modelDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private OfflineRecognizer? _recognizer;

    public ParakeetTranscriber(string modelDir) => _modelDir = modelDir;

    public void Preload()
    {
        if (_recognizer is not null) return;
        _gate.Wait();
        try { Ensure(); }
        finally { _gate.Release(); }
    }

    public bool IsLoaded => _recognizer is not null;

    public bool Unload()
    {
        if (!_gate.Wait(0)) return false;
        try
        {
            _recognizer?.Dispose();
            _recognizer = null;
            return true;
        }
        finally { _gate.Release(); }
    }

    private OfflineRecognizer Ensure()
    {
        if (_recognizer is not null) return _recognizer;
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Path.Combine(_modelDir, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(_modelDir, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(_modelDir, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine(_modelDir, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        config.ModelConfig.Provider = "cpu";
        config.DecodingMethod = "greedy_search";
        _recognizer = new OfflineRecognizer(config);
        return _recognizer;
    }

    public async Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var wav = PcmWav.Read(request.AudioPath) ?? throw new InvalidDataException("unsupported_wav");
                var (samples, rate) = wav;
                var floats = new float[samples.Length];
                for (var i = 0; i < samples.Length; i++) floats[i] = samples[i] / 32768f;
                var recognizer = Ensure();
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(rate, floats);
                recognizer.Decode(stream);
                return new TranscriptionResult(stream.Result.Text.Trim(), null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _recognizer?.Dispose();
        _recognizer = null;
    }
}
