using NAudio.Wave;
using SonicScript.Platform.Windows;
using Xunit;

namespace SonicScript.App.Tests;

public class PcmConverterTests
{
    [Fact]
    public void Converts48kStereoFloatTo16kMono()
    {
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var conv = new PcmTo16kMono(fmt);
        var frames = 4800; // 100 ms
        var buf = new byte[frames * 8];
        for (var i = 0; i < frames; i++)
        {
            var v = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 48000.0));
            BitConverter.GetBytes(v).CopyTo(buf, i * 8);
            BitConverter.GetBytes(v).CopyTo(buf, i * 8 + 4);
        }
        // In zwei Stücken: der Zustand muss über Puffergrenzen hinweg stimmen.
        var a = conv.Convert(buf[..(2401 * 8)], 2401 * 8);
        var b = conv.Convert(buf[(2401 * 8)..], (frames - 2401) * 8);
        var all = a.Concat(b).ToArray();
        Assert.Equal(1600, all.Length);
        var peak = all.Max(s => Math.Abs((int)s)) / 32768.0;
        Assert.InRange(peak, 0.4, 0.55);
    }

    [Fact]
    public void PassesThrough16kMonoPcm()
    {
        var conv = new PcmTo16kMono(new WaveFormat(16000, 16, 1));
        var src = new short[] { 1, -2, 300, -32768, 32767 };
        var bytes = new byte[src.Length * 2];
        Buffer.BlockCopy(src, 0, bytes, 0, bytes.Length);
        Assert.Equal(src, conv.Convert(bytes, bytes.Length));
    }

    [Theory]
    [InlineData("Kopfhörermikrofon (Jabra Link 3", "Kopfhörermikrofon (Jabra Link 380)", true)]
    [InlineData("Mikrofon (Realtek(R) Audio)", "mikrofon (realtek(r) audio)", true)]
    [InlineData("Mikrofon", "Mikrofon (Jabra Link 380)", false)]
    [InlineData("", "Mikrofon", false)]
    public void MatchesTruncatedDeviceNames(string a, string b, bool same) => Assert.Equal(same, AudioRecorder.SameDevice(a, b));
}
