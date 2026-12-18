using System.Text;
using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

internal static class TestSupport
{
    public static AudioInfo Lossy(int kbps, int hz = 44100, string format = "MP3", string path = @"C:\Music\a.mp3") => new()
    {
        Path = path, Format = format, Codec = format, IsLossless = false,
        BitrateKbps = kbps, SampleRateHz = hz, Channels = 2, Duration = TimeSpan.FromSeconds(200), SizeBytes = 5_000_000,
        Artist = "Artist", Album = "Album", Title = "Song",
    };

    public static AudioInfo Lossless(int bits, int hz = 44100, string path = @"C:\Music\a.flac") => new()
    {
        Path = path, Format = "FLAC", Codec = "Flac Audio", IsLossless = true,
        BitrateKbps = 900, SampleRateHz = hz, BitDepth = bits, Channels = 2, Duration = TimeSpan.FromSeconds(200), SizeBytes = 25_000_000,
        Artist = "Artist", Album = "Album", Title = "Song",
    };

    /// <summary>Writes a short silent PCM WAV, so the real probe can be tested without music files.</summary>
    public static void WriteWav(string path, int sampleRate, short bitsPerSample, short channels, double seconds)
    {
        var blockAlign = (short)(channels * bitsPerSample / 8);
        var dataBytes = (int)(sampleRate * seconds) * blockAlign;
        using var writer = new BinaryWriter(File.Create(path), Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }
}

/// <summary>A temporary folder deleted after the test.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MusicQualityTests", Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string File(string relative, string contents = "")
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, contents);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}
