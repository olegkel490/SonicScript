using NAudio.MediaFoundation;
using NAudio.Wave;

namespace SonicScript.Platform.Windows;

/// <summary>Liest Audio- und Videodateien (MP3, M4A, MP4, WMA, WAV …) über Windows Media Foundation als 16 kHz / mono / 16 bit.</summary>
public static class AudioFileDecoder
{
    private static bool _started;

    public static short[] Decode16kMono(string path, CancellationToken ct = default)
    {
        if (!_started)
        {
            MediaFoundationApi.Startup();
            _started = true;
        }
        using var reader = new MediaFoundationReader(path);
        using var resampler = new MediaFoundationResampler(reader, new WaveFormat(16000, 16, 1)) { ResamplerQuality = 60 };
        var samples = new List<short>(16000 * 60);
        var buffer = new byte[16000 * 2];
        int read;
        while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i + 1 < read; i += 2) samples.Add(BitConverter.ToInt16(buffer, i));
        }
        return samples.ToArray();
    }
}
