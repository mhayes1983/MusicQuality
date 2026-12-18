using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class AudioFormatsTests
{
    [Theory]
    [InlineData(".mp3", null, "MP3", false)]
    [InlineData(".MP3", null, "MP3", false)]
    [InlineData(".flac", "Flac Audio", "FLAC", true)]
    [InlineData(".m4a", "MPEG-4 Audio (mp4a)", "AAC", false)]
    [InlineData(".m4a", "MPEG-4 Audio (alac)", "ALAC", true)]
    [InlineData(".wma", "Windows Media Audio 9.2", "WMA", false)]
    [InlineData(".wma", "Windows Media Audio 9.2 Lossless", "WMA Lossless", true)]
    [InlineData(".opus", null, "Opus", false)]
    [InlineData(".wav", "PCM Audio", "WAV", true)]
    [InlineData(".wav", "PCM Audio in IEEE floating-point format", "WAV", true)]
    [InlineData(".wav", "Unknown Audio (65534)", "WAV", true)]
    [InlineData(".wav", "", "WAV", true)]
    [InlineData(".wav", null, "WAV", true)]
    [InlineData(".wav", "ISO/MPEG Layer 3 Audio", "WAV", false)]
    [InlineData(".wav", "Microsoft Adaptive PCM Audio", "WAV", false)]
    [InlineData(".wav", "Intel ADPCM Audio", "WAV", false)]
    [InlineData(".xyz", null, "XYZ", false)]
    public void ClassifiesByExtensionAndCodec(string extension, string? codec, string format, bool lossless) =>
        Assert.Equal((format, lossless), AudioFormats.Classify(extension, codec));

    [Theory]
    [InlineData(@"C:\Music\a.mp3", true)]
    [InlineData(@"C:\Music\a.FLAC", true)]
    [InlineData(@"C:\Music\cover.jpg", false)]
    [InlineData(@"C:\Music\playlist.m3u", false)]
    public void RecognisesAudioFiles(string path, bool expected) =>
        Assert.Equal(expected, AudioFormats.IsAudioFile(path));
}
