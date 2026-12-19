using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class UpgradeMatcherTests
{
    private static readonly QualityCriteria Min256 = new() { MinBitrateKbps = 256 };

    private static NavidromeSong Song(
        string id, string title = "Song", string artist = "Artist", string suffix = "mp3", int kbps = 128, int seconds = 200,
        string? album = null, IReadOnlyList<string>? artists = null, int bits = 0) =>
        new(id, Title: title, Artist: artist, Album: album, Path: $"/music/{id}.{suffix}", Suffix: suffix, BitRate: kbps,
            SamplingRate: 44100, BitDepth: bits, Duration: seconds, Artists: artists);

    private static async Task<BetterCopy?> Find(NavidromeSong song, params NavidromeSong[] library)
    {
        var client = new FakeNavidromeClient();
        client.Library.AddRange([song, .. library]);
        return await new UpgradeMatcher(client, Min256).FindAsync(song);
    }

    [Theory]
    [InlineData("Song (feat. Someone)", "Song")]
    [InlineData("Song [ft. Someone]", "Song")]
    [InlineData("Song feat. Someone", "Song")]
    [InlineData("Song (Featuring A & B) ", "Song")]
    [InlineData("Song (Live)", "Song (Live)")]
    [InlineData("Feather", "Feather")]
    public void BaseTitleDropsFeatCredits(string title, string expected) => Assert.Equal(expected, UpgradeMatcher.BaseTitle(title));

    [Theory]
    [InlineData("Artist feat. Other", "Artist")]
    [InlineData("Artist ft Other", "Artist")]
    [InlineData("Artist, Other", "Artist")]
    [InlineData("Artist; Other", "Artist")]
    [InlineData("Artist / Other", "Artist")]
    [InlineData("Artist \u2022 Other", "Artist")]
    [InlineData("Simon & Garfunkel", "Simon & Garfunkel")]
    public void MainArtistIsTheFirstNamed(string artist, string expected) =>
        Assert.Equal(expected, UpgradeMatcher.MainArtist(new NavidromeSong("1", Artist: artist)));

    [Fact]
    public void MainArtistPrefersTheServersArtistList() =>
        Assert.Equal("First", UpgradeMatcher.MainArtist(new NavidromeSong("1", Artist: "First & Second", Artists: ["First", "Second"])));

    [Fact]
    public void KeyIgnoresCasePunctuationAndAmpersands()
    {
        Assert.Equal(UpgradeMatcher.Key("Simon and Garfunkel"), UpgradeMatcher.Key("SIMON & GARFUNKEL"));
        Assert.Equal(UpgradeMatcher.Key("Don't Stop Believin'"), UpgradeMatcher.Key("Dont Stop Believin"));
        Assert.Equal("beyoncé", UpgradeMatcher.Key("Beyoncé!"));
    }

    [Fact]
    public async Task LosslessBeatsAHigherBitrateLossyCopy()
    {
        var better = await Find(Song("low"),
            Song("mp3", kbps: 320, album: "Hits"),
            Song("flac", suffix: "flac", kbps: 900, bits: 16, album: "Original"));

        Assert.NotNull(better);
        Assert.Equal("flac", better.SongId);
        Assert.Equal(2, better.Choices);
        Assert.Equal("FLAC 16-bit 44.1 kHz", better.Quality);
        Assert.Equal("FLAC 16-bit 44.1 kHz · Original · 1 more", better.Description);
        Assert.Equal("/music/flac.flac", better.Info.Path);
    }

    [Fact]
    public async Task TheHighestBitrateThenTheClosestLengthWins()
    {
        var better = await Find(Song("low", seconds: 200),
            Song("far", kbps: 320, seconds: 203),
            Song("near", kbps: 320, seconds: 201),
            Song("lower", kbps: 256, seconds: 200));

        Assert.Equal("near", better!.SongId);
        Assert.Equal("MP3 320 kbps · 2 more", better.Description);
    }

    [Fact]
    public async Task OnlyACopyThatPassesTheChecksCounts()
    {
        Assert.Null(await Find(Song("low"), Song("also-low", kbps: 192)));
        Assert.NotNull(await Find(Song("low"), Song("ok", kbps: 256)));

        // "Lossy at any bitrate" leaves only lossless copies.
        var client = new FakeNavidromeClient();
        client.Library.AddRange([Song("mp3", kbps: 320), Song("flac", suffix: "flac", kbps: 900)]);
        var better = await new UpgradeMatcher(client, new() { FlagAllLossy = true }).FindAsync(Song("low"));
        Assert.Equal("flac", better!.SongId);
    }

    [Theory]
    [InlineData("Song", "Other Artist", 200)]
    [InlineData("Another Song", "Artist", 200)]
    [InlineData("Song", "Artist", 204)] // more than 3 seconds longer: probably a different version
    public async Task ADifferentSongIsNotABetterCopy(string title, string artist, int seconds) =>
        Assert.Null(await Find(Song("low"), Song("other", title, artist, kbps: 320, seconds: seconds)));

    [Fact]
    public async Task FeatCreditsAndPunctuationStillMatch()
    {
        var better = await Find(Song("low", title: "Don't Stop (feat. Guest)", artist: "Band feat. Guest"),
            Song("good", title: "Dont Stop", artist: "BAND", kbps: 320));
        Assert.Equal("good", better!.SongId);
    }

    [Fact]
    public async Task UnknownLengthsAreNotHeldAgainstACopy() =>
        Assert.NotNull(await Find(Song("low", seconds: 200), Song("good", kbps: 320, seconds: 0)));

    [Fact]
    public async Task TheSongItselfIsNeverItsOwnBetterCopy()
    {
        var client = new FakeNavidromeClient();
        var song = Song("same", kbps: 320);
        client.Library.Add(song);
        Assert.Null(await new UpgradeMatcher(client, Min256).FindAsync(song));
    }

    [Fact]
    public async Task SongsWithTheSameTitleAndArtistShareOneSearch()
    {
        var client = new FakeNavidromeClient();
        client.Library.Add(Song("good", kbps: 320));
        var matcher = new UpgradeMatcher(client, Min256);

        await matcher.FindAsync(Song("a"));
        await matcher.FindAsync(Song("b", album: "Other"));

        Assert.Equal(["Song Artist"], client.Searches);
    }

    [Fact]
    public async Task AFailedSearchThrowsAndIsTriedAgainLater()
    {
        var client = new FakeNavidromeClient { FailSearchesFor = "Song" };
        client.Library.Add(Song("good", kbps: 320));
        var matcher = new UpgradeMatcher(client, Min256);

        await Assert.ThrowsAsync<HttpRequestException>(() => matcher.FindAsync(Song("a")));
        client.FailSearchesFor = null;

        Assert.NotNull(await matcher.FindAsync(Song("a")));
        Assert.Equal(2, client.Searches.Count);
    }
}

public class BetterCopyScanTests
{
    private static NavidromeSong Mp3(string id, string title, int kbps) =>
        new(id, Title: title, Artist: "Artist", Path: $"/music/{id}.mp3", Suffix: "mp3", BitRate: kbps, Duration: 200);

    [Fact]
    public async Task FlaggedSongsGetTheirBetterCopy()
    {
        var client = new FakeNavidromeClient().Add("p1", "Rock", 3, Mp3("a", "One", 128), Mp3("b", "Two", 128), Mp3("c", "Three", 320));
        client.Library.AddRange([Mp3("a2", "One", 320), Mp3("c2", "Three", 320)]);

        var summary = await new LibraryScanner(new NullProbe()).ScanNavidromeAsync(client, ["p1"], new() { MinBitrateKbps = 256 }, findBetterCopies: true);

        Assert.Equal(1, summary.BetterCopies);
        var one = summary.Flagged.Single(r => r.Info.Title == "One");
        Assert.Equal("a2", one.BetterCopy!.SongId);
        Assert.Equal("MP3 320 kbps", one.BetterCopyText);
        Assert.Null(summary.Flagged.Single(r => r.Info.Title == "Two").BetterCopy);
        Assert.DoesNotContain(client.Searches, q => q.StartsWith("Three", StringComparison.Ordinal)); // only flagged songs are looked up
    }

    [Fact]
    public async Task AFailedSearchIsCountedAndTheScanGoesOn()
    {
        var client = new FakeNavidromeClient { FailSearchesFor = "One" }.Add("p1", "Rock", 2, Mp3("a", "One", 128), Mp3("b", "Two", 128));
        client.Library.Add(Mp3("b2", "Two", 320));

        var summary = await new LibraryScanner(new NullProbe()).ScanNavidromeAsync(client, ["p1"], new() { MinBitrateKbps = 256 }, findBetterCopies: true);

        Assert.Equal(2, summary.Flagged.Count);
        Assert.Equal(1, summary.BetterCopySearchFailures);
        Assert.Equal(1, summary.BetterCopies);
    }

    [Fact]
    public async Task NothingIsSearchedUnlessAsked()
    {
        var client = new FakeNavidromeClient().Add("p1", "Rock", 1, Mp3("a", "One", 128));

        var summary = await new LibraryScanner(new NullProbe()).ScanNavidromeAsync(client, ["p1"], new() { MinBitrateKbps = 256 });

        Assert.Empty(client.Searches);
        Assert.Null(Assert.Single(summary.Flagged).BetterCopy);
    }

    [Fact]
    public void CsvWritesTheBetterCopyAndItsPath()
    {
        var info = TestSupport.Lossy(128, path: "/music/a.mp3");
        var better = new BetterCopy("a2", TestSupport.Lossless(16, path: "/music/a.flac") with { Album = "Album" }, 1);
        var writer = new StringWriter();

        CsvReportWriter.Write(writer, [new ScanResult(info, ["128 kbps < 256 kbps"], BetterCopy: better), new ScanResult(info, ["x"])],
            CsvColumns.FullPath | CsvColumns.BetterCopy);

        Assert.Equal(
            "Full Path,Better Copy,Better Copy Path\r\n/music/a.mp3,FLAC 16-bit 44.1 kHz · Album,/music/a.flac\r\n/music/a.mp3,,\r\n",
            writer.ToString());
    }

    private sealed class NullProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) => throw new InvalidOperationException("Navidrome scans never probe.");
    }
}
