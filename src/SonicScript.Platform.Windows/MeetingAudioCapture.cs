using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SonicScript.Platform.Windows;

/// <summary>
/// Nimmt für Meetings zwei Spuren auf, beide als 16 kHz / mono: 0 = Mikrofon, 1 = PC-Ton (WASAPI-Loopback des
/// Standard-Ausgabegeräts, also auch Teams-/Zoom-Teilnehmer). Lücken im PC-Ton (nichts spielt) werden mit Stille
/// aufgefüllt, damit beide Spuren zeitlich zusammenpassen.
/// </summary>
public sealed class MeetingAudioCapture : IDisposable
{
    public const int Rate = 16000;
    private IWaveIn? _mic;
    private WasapiLoopbackCapture? _loop;
    private readonly Stopwatch _clock = new();
    private long _loopSamples;
    private double _resamplePos;

    /// <summary>(Spur, Samples) – kommt auf Hintergrund-Threads.</summary>
    public event Action<int, short[]>? Samples;
    public event Action<int, float>? Level;
    public event Action<Exception>? Failed;

    public void Start(bool microphone, int micDevice, bool systemAudio)
    {
        _clock.Restart();
        if (microphone)
        {
            _mic = OpenMicrophone(micDevice);
            var convert = new PcmTo16kMono(_mic.WaveFormat);
            _mic.DataAvailable += (_, e) => Emit(0, convert.Convert(e.Buffer, e.BytesRecorded));
            _mic.RecordingStopped += (_, e) => { if (e.Exception is not null) Failed?.Invoke(e.Exception); };
            _mic.StartRecording();
        }
        if (systemAudio)
        {
            _loop = new WasapiLoopbackCapture();
            var fmt = _loop.WaveFormat;
            _loop.DataAvailable += (_, e) => OnLoopback(e.Buffer, e.BytesRecorded, fmt);
            _loop.RecordingStopped += (_, e) => { if (e.Exception is not null) Failed?.Invoke(e.Exception); };
            _loop.StartRecording();
        }
    }

    /// <summary>WASAPI (gewähltes Gerät, sonst Standard); WinMM nur als letzter Ausweg (hängt bei manchen Headsets).</summary>
    private static IWaveIn OpenMicrophone(int index)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var all = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            var device = index >= 0 && index < all.Count ? all[index] : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            return new WasapiCapture(device, false, 100);
        }
        catch (Exception)
        {
            return new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 100 };
        }
    }

    private void OnLoopback(byte[] buffer, int bytes, WaveFormat fmt)
    {
        // Nichts gespielt → Loopback liefert keine Daten: Stille auffüllen, damit die Zeitachse stimmt.
        var expected = (long)(_clock.Elapsed.TotalSeconds * Rate);
        var gap = expected - _loopSamples - Rate / 2;
        if (gap > 0)
        {
            Emit(1, new short[gap]);
            _loopSamples += gap;
        }

        var channels = fmt.Channels;
        var isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat || (fmt.Encoding == WaveFormatEncoding.Extensible && fmt.BitsPerSample == 32);
        var bytesPerSample = fmt.BitsPerSample / 8;
        var frames = bytes / (bytesPerSample * channels);
        var step = fmt.SampleRate / (double)Rate;
        var output = new List<short>((int)(frames / step) + 2);
        for (; _resamplePos < frames; _resamplePos += step)
        {
            var f = (int)_resamplePos;
            double sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var o = (f * channels + c) * bytesPerSample;
                sum += isFloat ? BitConverter.ToSingle(buffer, o) : BitConverter.ToInt16(buffer, o) / 32768.0;
            }
            output.Add((short)Math.Clamp(sum / channels * 32767, short.MinValue, short.MaxValue));
        }
        _resamplePos -= frames;
        _loopSamples += output.Count;
        Emit(1, output.ToArray());
    }

    private void Emit(int track, short[] samples)
    {
        if (samples.Length == 0) return;
        Samples?.Invoke(track, samples);
        if (Level is null) return;
        double sum = 0;
        foreach (var s in samples) sum += (s / 32768.0) * (s / 32768.0);
        Level(track, (float)Math.Min(1, Math.Sqrt(sum / samples.Length) * 4));
    }

    public TimeSpan Elapsed => _clock.Elapsed;

    public void Stop()
    {
        try { _mic?.StopRecording(); } catch (Exception) { }
        try { _loop?.StopRecording(); } catch (Exception) { }
        _clock.Stop();
    }

    public void Dispose()
    {
        Stop();
        _mic?.Dispose();
        _loop?.Dispose();
        _mic = null;
        _loop = null;
    }
}
