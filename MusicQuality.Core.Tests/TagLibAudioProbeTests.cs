using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class TagLibAudioProbeTests
{
    [Fact]
    public void ReadsLowQualityWav()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "Old Rip.wav");
        TestSupport.WriteWav(path, 22050, 8, 1, 2);

        var info = new TagLibAudioProbe().Probe(path);

        Assert.True(info.IsReadable, info.Error);
        Assert.Equal("WAV", info.Format);
        Assert.True(info.IsLossless);
        Assert.Equal(22050, info.SampleRateHz);
        Assert.Equal(8, info.BitDepth);
        Assert.Equal(1, info.Channels);
        Assert.Equal(2, info.Duration.TotalSeconds, 0.1);
        Assert.Equal("Old Rip", info.DisplaySong);
        Assert.Equal(["22.05 kHz < 44.1 kHz", "8-bit < 16-bit"],
            QualityEvaluator.Evaluate(info, new() { MinSampleRateHz = 44100, MinBitDepth = 16 }));
    }

    [Fact]
    public void ReadsCdQualityWav()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "cd.wav");
        TestSupport.WriteWav(path, 44100, 16, 2, 1);

        var info = new TagLibAudioProbe().Probe(path);

        Assert.Equal((44100, 16, 2), (info.SampleRateHz, info.BitDepth, info.Channels));
        Assert.Empty(QualityEvaluator.Evaluate(info, new() { MinSampleRateHz = 44100, MinBitDepth = 16, MinBitrateKbps = 320 }));
    }

    [Fact]
    public void Mp3InsideWavIsLossy()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "disguised.wav");
        TestSupport.WriteMp3InWav(path);

        var info = new TagLibAudioProbe().Probe(path);

        Assert.True(info.IsReadable, info.Error);
        Assert.False(info.IsLossless);
        Assert.Null(info.BitDepth);
        Assert.Equal(["Lossy (WAV)", "128 kbps < 256 kbps"],
            QualityEvaluator.Evaluate(info, new() { FlagAllLossy = true, MinBitrateKbps = 256 }));
    }

    [Fact]
    public void DsdIsNotFlaggedForItsOneBitDepth()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "sacd.dsf");
        TestSupport.WriteDsf(path);

        var info = new TagLibAudioProbe().Probe(path);

        Assert.True(info.IsReadable, info.Error);
        Assert.Equal("DSD", info.Format);
        Assert.True(info.IsLossless);
        Assert.Equal(2_822_400, info.SampleRateHz);
        Assert.Null(info.BitDepth);
        Assert.Empty(QualityEvaluator.Evaluate(info, new() { MinBitDepth = 24, MinSampleRateHz = 44100 }));
    }

    [Fact]
    public void GarbageFileIsUnreadableNotAnException()
    {
        using var folder = new TempFolder();
        var path = folder.File("broken.flac", "this is not audio");

        var info = new TagLibAudioProbe().Probe(path);

        Assert.False(info.IsReadable);
        Assert.Equal("FLAC", info.Format);
        Assert.Equal(17, info.SizeBytes);
    }

    [Fact]
    public void ProbingNeverChangesTheFile()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "cd.wav");
        TestSupport.WriteWav(path, 44100, 16, 2, 1);
        var before = File.ReadAllBytes(path);
        var written = File.GetLastWriteTimeUtc(path);

        new TagLibAudioProbe().Probe(path);

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }
}
