using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class QualityEvaluatorTests
{
    [Fact]
    public void BitrateBelowThresholdIsFlagged()
    {
        var reasons = QualityEvaluator.Evaluate(TestSupport.Lossy(128), new() { MinBitrateKbps = 256 });
        Assert.Equal(["128 kbps < 256 kbps"], reasons);
    }

    [Fact]
    public void BitrateAtThresholdPasses() =>
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossy(256), new() { MinBitrateKbps = 256 }));

    [Fact]
    public void BitrateRuleIgnoresLosslessFiles() =>
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossless(16) with { BitrateKbps = 100 }, new() { MinBitrateKbps = 256 }));

    [Fact]
    public void UnknownBitrateIsNotFlagged() =>
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossy(0) with { BitrateKbps = null }, new() { MinBitrateKbps = 256 }));

    [Fact]
    public void FlagAllLossyFlagsEvenHighBitrates()
    {
        var reasons = QualityEvaluator.Evaluate(TestSupport.Lossy(320, format: "AAC"), new() { FlagAllLossy = true });
        Assert.Equal(["Lossy (AAC)"], reasons);
    }

    [Fact]
    public void FlagAllLossyIgnoresLosslessFiles() =>
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossless(16), new() { FlagAllLossy = true }));

    [Fact]
    public void SampleRateAppliesToLossyAndLossless()
    {
        var criteria = new QualityCriteria { MinSampleRateHz = 44100 };
        Assert.Equal(["22.05 kHz < 44.1 kHz"], QualityEvaluator.Evaluate(TestSupport.Lossy(320, hz: 22050), criteria));
        Assert.Equal(["32 kHz < 44.1 kHz"], QualityEvaluator.Evaluate(TestSupport.Lossless(16, hz: 32000), criteria));
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossless(16, hz: 44100), criteria));
    }

    [Fact]
    public void BitDepthAppliesOnlyToLossless()
    {
        var criteria = new QualityCriteria { MinBitDepth = 16 };
        Assert.Equal(["8-bit < 16-bit"], QualityEvaluator.Evaluate(TestSupport.Lossless(8), criteria));
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossless(16), criteria));
        Assert.Empty(QualityEvaluator.Evaluate(TestSupport.Lossy(128) with { BitDepth = 8 }, criteria));
    }

    [Fact]
    public void EveryFailingRuleIsListed()
    {
        var criteria = new QualityCriteria { MinBitrateKbps = 256, FlagAllLossy = true, MinSampleRateHz = 44100 };
        var reasons = QualityEvaluator.Evaluate(TestSupport.Lossy(96, hz: 22050), criteria);
        Assert.Equal(["Lossy (MP3)", "96 kbps < 256 kbps", "22.05 kHz < 44.1 kHz"], reasons);
    }

    [Fact]
    public void UnreadableFilesAreListedOnlyWhenAsked()
    {
        var info = AudioInfo.Unreadable(@"C:\Music\bad.mp3", "Corrupt header");
        Assert.Equal(["Unreadable: Corrupt header"], QualityEvaluator.Evaluate(info, new() { IncludeUnreadable = true }));
        Assert.Empty(QualityEvaluator.Evaluate(info, new() { MinBitrateKbps = 256 }));
    }

    [Fact]
    public void MissingFilesAreListedOnlyWhenAskedAndNeverAsUnreadable()
    {
        var info = AudioInfo.NotFound(@"C:\Music\gone.mp3");
        Assert.Equal(["Not found"], QualityEvaluator.Evaluate(info, new() { IncludeMissing = true, IncludeUnreadable = true }));
        Assert.Empty(QualityEvaluator.Evaluate(info, new() { IncludeUnreadable = true, FlagAllLossy = true }));
    }

    [Fact]
    public void DamagedFilesAreListedOnlyWhenAskedAndStillChecked()
    {
        var info = TestSupport.Lossy(128) with { Damage = "MPEG frame sync lost" };
        Assert.Equal(["Possibly damaged: MPEG frame sync lost", "128 kbps < 256 kbps"],
            QualityEvaluator.Evaluate(info, new() { IncludeUnreadable = true, MinBitrateKbps = 256 }));
        Assert.Equal(["128 kbps < 256 kbps"], QualityEvaluator.Evaluate(info, new() { MinBitrateKbps = 256 }));
    }
}
