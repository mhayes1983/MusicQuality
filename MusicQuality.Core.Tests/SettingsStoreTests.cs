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

        Assert.Equivalent(settings, store.Load(), strict: true);
        Assert.Contains("\"ArtistSong\"", File.ReadAllText(store.Path));
    }

    [Fact]
    public void MissingOrDamagedFileGivesDefaults()
    {
        using var folder = new TempFolder();
        Assert.Equivalent(new AppSettings(), new SettingsStore(Path.Combine(folder.Path, "none.json")).Load(), strict: true);
        Assert.Equivalent(new AppSettings(), new SettingsStore(folder.File("bad.json", "{ not json")).Load(), strict: true);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Output\": null}")]
    [InlineData("{\"ScanFolder\": null, \"OutputFolder\": null, \"Output\": null}")]
    public void NullValuesGiveDefaults(string json)
    {
        using var folder = new TempFolder();
        var settings = new SettingsStore(folder.File("settings.json", json)).Load();
        Assert.Equivalent(new AppSettings(), settings, strict: true);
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
    public void PlaylistChoicesRoundTrip()
    {
        using var folder = new TempFolder();
        var store = new SettingsStore(Path.Combine(folder.Path, "settings.json"));

        store.Save(new AppSettings { ScanMode = ScanMode.Playlists, Playlists = [@"Z:\Lists\Rock.m3u", @"Z:\Lists\Mix.m3u8"], IncludeMissing = false });
        var loaded = store.Load();

        Assert.Equal(ScanMode.Playlists, loaded.ScanMode);
        Assert.Equal([@"Z:\Lists\Rock.m3u", @"Z:\Lists\Mix.m3u8"], loaded.Playlists);
        Assert.False(loaded.IncludeMissing);
    }

    [Fact]
    public void SettingsSavedBeforePlaylistsLoadWithPlaylistDefaults()
    {
        using var folder = new TempFolder();
        var settings = new SettingsStore(folder.File("settings.json", "{\"ScanFolder\": \"D:\\\\Music\", \"Playlists\": null}")).Load();

        Assert.Equal(@"D:\Music", settings.ScanFolder);
        Assert.Equal(ScanMode.Folder, settings.ScanMode);
        Assert.Empty(settings.Playlists);
        Assert.True(settings.IncludeMissing);
    }

    [Fact]
    public void AllColumnsSavedByAnOlderVersionDontGainPlaylists()
    {
        using var folder = new TempFolder();
        var settings = new SettingsStore(folder.File("settings.json", "{\"Output\": {\"CsvColumns\": \"All\"}}")).Load();

        Assert.Equal(CsvColumns.Artist | CsvColumns.Song | CsvColumns.Album | CsvColumns.FullPath | CsvColumns.AudioDetails | CsvColumns.Reasons,
            settings.Output.CsvColumns);
        Assert.True(new OutputOptions().CsvColumns.HasFlag(CsvColumns.Playlists)); // new installs start with every column
    }

    [Fact]
    public void MissingCheckAppliesOnlyToPlaylistScans()
    {
        Assert.False(new AppSettings { ScanMode = ScanMode.Folder, IncludeMissing = true }.ToCriteria().IncludeMissing);
        Assert.True(new AppSettings { ScanMode = ScanMode.Playlists, IncludeMissing = true }.ToCriteria().IncludeMissing);
    }

    [Fact]
    public void UncheckedThresholdsAreKeptButNotApplied()
    {
        var criteria = new AppSettings { CheckBitrate = false, BitrateKbps = 192, CheckSampleRate = true }.ToCriteria();
        Assert.Null(criteria.MinBitrateKbps);
        Assert.Equal(44100, criteria.MinSampleRateHz);
    }
}
