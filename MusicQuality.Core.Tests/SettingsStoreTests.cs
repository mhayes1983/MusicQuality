using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void RoundTrips()
    {
        using var folder = new TempFolder();
        var store = new SettingsStore(Path.Combine(folder.Path, "sub", "settings.json"));
        var settings = new AppSettings
        {
            ScanFolder = @"D:\Music",
            BitrateKbps = 192,
            CheckBitDepth = true,
            Output = new() { WriteM3u = true, CsvColumns = CsvColumns.Artist | CsvColumns.Song, M3uStyle = M3uEntryStyle.ArtistSong },
        };

        store.Save(settings);

        Assert.Equal(settings, store.Load());
        Assert.Contains("\"ArtistSong\"", File.ReadAllText(store.Path));
    }

    [Fact]
    public void MissingOrDamagedFileGivesDefaults()
    {
        using var folder = new TempFolder();
        Assert.Equal(new AppSettings(), new SettingsStore(Path.Combine(folder.Path, "none.json")).Load());
        Assert.Equal(new AppSettings(), new SettingsStore(folder.File("bad.json", "{ not json")).Load());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Output\": null}")]
    [InlineData("{\"ScanFolder\": null, \"OutputFolder\": null, \"Output\": null}")]
    public void NullValuesGiveDefaults(string json)
    {
        using var folder = new TempFolder();
        var settings = new SettingsStore(folder.File("settings.json", json)).Load();
        Assert.Equal(new AppSettings(), settings);
    }

    [Fact]
    public void NullOutputKeepsTheOtherChoices()
    {
        using var folder = new TempFolder();
        var settings = new SettingsStore(folder.File("settings.json", "{\"BitrateKbps\": 192, \"Output\": null}")).Load();
        Assert.Equal(192, settings.BitrateKbps);
        Assert.Equal(new OutputOptions(), settings.Output);
    }

    [Fact]
    public void UncheckedThresholdsAreKeptButNotApplied()
    {
        var criteria = new AppSettings { CheckBitrate = false, BitrateKbps = 192, CheckSampleRate = true }.ToCriteria();
        Assert.Null(criteria.MinBitrateKbps);
        Assert.Equal(44100, criteria.MinSampleRateHz);
    }
}
