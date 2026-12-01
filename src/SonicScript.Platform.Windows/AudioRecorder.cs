using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SonicScript.Platform.Windows;

public sealed record MicrophoneInfo(int Index, string Name);

/// <summary>
/// Aufnahme 16 kHz / mono / 16 bit als WAV (das Format, das die Erkennung erwartet).
/// Über WASAPI (wie Teams/Zoom), nur notfalls über das alte WinMM: Dessen Treiber für manche Bluetooth-/Funk-Headsets
/// (z. B. Jabra Link) blockieren beim Öffnen und Schließen minutenlang. Alles, was am Gerät blockieren kann, läuft
/// deshalb auf einem eigenen Thread – Start und Stopp kehren sofort zurück.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private Recording? _current;

    /// <summary>Pegel 0..1 (RMS, für den Indikator). Kommt auf einem Hintergrund-Thread.</summary>
    public event Action<float>? Level;

    /// <summary>Rohdaten (16 kHz, mono) für die Live-Erkennung. Kommt auf einem Hintergrund-Thread.</summary>
    public event Action<short[]>? Samples;

    public bool IsRecording => _current is not null;

    /// <summary>Aktive Aufnahmegeräte (WASAPI). Der Index gilt für <see cref="Start"/>.</summary>
    public static IReadOnlyList<MicrophoneInfo> Microphones()
    {
        using var enumerator = new MMDeviceEnumerator();
        var list = new List<MicrophoneInfo>();
        var i = 0;
        foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            string name;
            try { name = d.FriendlyName; }
            catch (Exception) { name = "?"; }
            list.Add(new MicrophoneInfo(i++, name));
            d.Dispose();
        }
        return list;
    }

    /// <summary>
    /// Gleiches Gerät? Ältere Versionen speicherten den WinMM-Namen, der nach 31 Zeichen abgeschnitten ist
    /// ("Kopfhörermikrofon (Jabra Link 3" statt "… Link 380)").
    /// </summary>
    public static bool SameDevice(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        var (shorter, longer) = a.Length < b.Length ? (a, b) : (b, a);
        return shorter.Length >= 28 && longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gerätenummer zum gespeicherten Namen suchen (Nummern verschieben sich beim An-/Abstecken).
    /// Nicht gefunden → Windows-Standardgerät (-1).
    /// </summary>
    public static int Resolve(int index, string? name)
    {
        try
        {
            var mics = Microphones();
            if (!string.IsNullOrWhiteSpace(name))
                return mics.FirstOrDefault(m => SameDevice(m.Name, name))?.Index ?? -1;
            return index >= 0 && index < mics.Count ? index : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>Fehler, mit dem die letzte Aufnahme abbrach (z. B. Mikrofon abgezogen); das Aufgenommene bleibt.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>Wie oft eine hängende Aufnahme hart beendet werden musste (fürs Log).</summary>
    public int ForcedResets { get; private set; }

    /// <summary>
    /// Startet die Aufnahme. Kehrt sofort zurück; das Gerät wird im Hintergrund geöffnet (Ausweichen auf das
    /// Standardgerät bzw. WinMM geschieht dort). Ein Fehler zeigt sich in <see cref="StopAsync"/>/<see cref="LastError"/>.
    /// </summary>
    public void Start(string path, int deviceIndex)
    {
        // Alte Aufnahme hängt (Treiber antwortet nicht) → aufgeben statt zu blockieren.
        if (_current is { } old)
        {
            ForcedResets++;
            old.Abandon();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        LastError = null;
        var rec = new Recording(this, path, deviceIndex);
        _current = rec;
        rec.Begin();
    }

    /// <summary>Stoppt und liefert den Pfad der fertigen WAV-Datei (null = nichts Brauchbares).</summary>
    public Task<string?> StopAsync() => StopAsync(discard: false);

    /// <summary>Stoppt und verwirft die Aufnahme.</summary>
    public async Task CancelAsync() => await StopAsync(discard: true).ConfigureAwait(false);

    private async Task<string?> StopAsync(bool discard)
    {
        if (_current is not { } rec) return null;
        _current = null;
        rec.RequestStop(discard);
        // Manche Treiber melden das Ende nie (z. B. Headset gerade abgezogen) → nach 3 s selbst abschließen.
        if (await Task.WhenAny(rec.Finished, Task.Delay(3000)).ConfigureAwait(false) != rec.Finished)
        {
            ForcedResets++;
            LastError ??= new TimeoutException("recorder_stop_timeout");
            rec.Abandon();
        }
        LastError = rec.Error ?? LastError;
        return discard ? null : await rec.Finished.ConfigureAwait(false);
    }

    public void Dispose()
    {
        _current?.RequestStop(discard: true);
        _current = null;
    }

    private void RaiseSamples(short[] samples)
    {
        if (Samples is { } handler) handler(samples);
        if (Level is not { } level || samples.Length == 0) return;
        double sum = 0;
        foreach (var s in samples) sum += (s / 32768.0) * (s / 32768.0);
        level((float)Math.Min(1, Math.Sqrt(sum / samples.Length) * 4));
    }

    /// <summary>Eine Aufnahme mit eigenem Gerät, eigener Datei und eigenem Thread.</summary>
    private sealed class Recording(AudioRecorder owner, string path, int deviceIndex)
    {
        private const int Rate = 16000;
        private readonly object _gate = new();
        private readonly TaskCompletionSource<string?> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WaveFileWriter? _writer;
        private IWaveIn? _capture;
        private PcmTo16kMono? _convert;
        private volatile bool _stopRequested;
        private volatile bool _discard;
        private volatile bool _abandoned;

        public Task<string?> Finished => _finished.Task;
        public Exception? Error { get; private set; }

        public void Begin()
        {
            var t = new Thread(Open) { IsBackground = true, Name = "SonicScript microphone" };
            t.Start();
        }

        private void Open()
        {
            try
            {
                lock (_gate) _writer = new WaveFileWriter(path, new WaveFormat(Rate, 16, 1));
                var capture = CreateCapture();
                lock (_gate)
                {
                    if (_abandoned)
                    {
                        Release(capture);
                        return;
                    }
                    _capture = capture;
                }
                if (_stopRequested) capture.StopRecording();
            }
            catch (Exception ex)
            {
                Error = ex;
                Complete(ex);
            }
        }

        /// <summary>WASAPI mit dem gewählten Gerät → WASAPI-Standardgerät → WinMM-Standardgerät.</summary>
        private IWaveIn CreateCapture()
        {
            Exception? first = null;
            foreach (var index in deviceIndex >= 0 ? new[] { deviceIndex, -1 } : [-1])
            {
                try { return StartWasapi(index); }
                catch (Exception ex) { first ??= ex; }
            }
            try
            {
                var waveIn = new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 };
                Hook(waveIn);
                waveIn.StartRecording();
                return waveIn;
            }
            catch (Exception)
            {
                throw first ?? new InvalidOperationException("no_microphone");
            }
        }

        private WasapiCapture StartWasapi(int index)
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice device;
            if (index < 0)
            {
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            }
            else
            {
                var all = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                if (index >= all.Count) throw new InvalidOperationException("device_gone");
                device = all[index];
            }
            var capture = new WasapiCapture(device, false, 50);
            try
            {
                Hook(capture);
                capture.StartRecording();
                return capture;
            }
            catch
            {
                capture.Dispose();
                throw;
            }
        }

        private void Hook(IWaveIn capture)
        {
            _convert = new PcmTo16kMono(capture.WaveFormat);
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            if (_abandoned || _convert is null || e.BytesRecorded <= 0) return;
            var samples = _convert.Convert(e.Buffer, e.BytesRecorded);
            if (samples.Length == 0) return;
            lock (_gate)
            {
                if (_writer is null) return;
                var bytes = new byte[samples.Length * 2];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                _writer.Write(bytes, 0, bytes.Length);
            }
            if (!_discard) owner.RaiseSamples(samples);
        }

        private void OnStopped(object? sender, StoppedEventArgs e)
        {
            if (e.Exception is not null) Error = e.Exception;
            Complete(e.Exception);
            if (sender is IWaveIn c) Release(c);
        }

        public void RequestStop(bool discard)
        {
            _discard |= discard;
            _stopRequested = true;
            IWaveIn? c;
            lock (_gate) c = _capture;
            if (c is not null)
                Task.Run(() =>
                {
                    try { c.StopRecording(); }
                    catch (Exception ex) { Error ??= ex; Complete(ex); Release(c); }
                });
        }

        /// <summary>Treiber antwortet nicht: Datei abschließen, Gerät im Hintergrund freigeben, nicht mehr warten.</summary>
        public void Abandon()
        {
            IWaveIn? c;
            lock (_gate)
            {
                _abandoned = true;
                c = _capture;
                _capture = null;
            }
            Complete(Error);
            if (c is not null) Release(c);
        }

        private void Complete(Exception? error)
        {
            lock (_gate)
            {
                if (_writer is null && _finished.Task.IsCompleted) return;
                try { _writer?.Dispose(); } catch (Exception) { }
                _writer = null;
            }
            var hasAudio = File.Exists(path) && new FileInfo(path).Length > 44 + Rate; // > 0,5 s
            if (_discard || !hasAudio)
            {
                TryDelete(path);
                // Gerät weg ohne Aufnahme: Fehler weitergeben; sonst nur "nichts aufgenommen".
                if (error is not null && !_discard) _finished.TrySetException(error);
                else _finished.TrySetResult(null);
                return;
            }
            // Gerät weg (abgezogen, Treiber neu gestartet): bis dahin Aufgenommenes trotzdem verarbeiten.
            _finished.TrySetResult(path);
        }

        private static void Release(IWaveIn capture)
        {
            // Dispose kann bei hängenden Treibern blockieren – nie auf dem Aufrufer-Thread.
            Task.Run(() =>
            {
                try { capture.Dispose(); } catch (Exception) { }
            });
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Wandelt beliebiges PCM/Float (WASAPI liefert meist 48 kHz Stereo Float) in 16 kHz mono 16 bit.
/// Mittelwert über die Eingangs-Samples je Ausgangs-Sample (einfacher Tiefpass gegen Aliasing).
/// </summary>
public sealed class PcmTo16kMono
{
    private const int Rate = 16000;
    private readonly WaveFormat _fmt;
    private readonly bool _float;
    private readonly int _bytesPerSample;
    private readonly double _step;
    private double _pos;
    private double _acc;
    private int _accN;

    public PcmTo16kMono(WaveFormat fmt)
    {
        _fmt = fmt;
        _float = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                 (fmt.Encoding == WaveFormatEncoding.Extensible && fmt.BitsPerSample == 32 && IsFloatExtensible(fmt));
        _bytesPerSample = fmt.BitsPerSample / 8;
        _step = fmt.SampleRate / (double)Rate;
    }

    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    private static bool IsFloatExtensible(WaveFormat fmt) => fmt is not WaveFormatExtensible ext || ext.SubFormat == IeeeFloatSubtype;

    public short[] Convert(byte[] buffer, int bytes)
    {
        var channels = Math.Max(1, _fmt.Channels);
        var frameBytes = _bytesPerSample * channels;
        if (frameBytes <= 0) return [];
        var frames = bytes / frameBytes;
        if (_fmt.SampleRate == Rate && channels == 1 && _bytesPerSample == 2 && !_float)
        {
            var direct = new short[frames];
            Buffer.BlockCopy(buffer, 0, direct, 0, frames * 2);
            return direct;
        }
        var output = new List<short>((int)(frames / _step) + 2);
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var o = f * frameBytes + c * _bytesPerSample;
                sum += _bytesPerSample switch
                {
                    4 when _float => BitConverter.ToSingle(buffer, o),
                    4 => BitConverter.ToInt32(buffer, o) / 2147483648.0,
                    3 => ((buffer[o] << 8 | buffer[o + 1] << 16 | buffer[o + 2] << 24) >> 8) / 8388608.0,
                    2 => BitConverter.ToInt16(buffer, o) / 32768.0,
                    _ => (buffer[o] - 128) / 128.0,
                };
            }
            _acc += sum / channels;
            _accN++;
            _pos += 1;
            if (_pos >= _step)
            {
                _pos -= _step;
                output.Add((short)Math.Clamp(_acc / _accN * 32767, short.MinValue, short.MaxValue));
                _acc = 0;
                _accN = 0;
            }
        }
        return output.ToArray();
    }
}
