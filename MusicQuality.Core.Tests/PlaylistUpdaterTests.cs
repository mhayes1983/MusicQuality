using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public sealed class PlaylistUpdaterTests : IDisposable
{
    private readonly string backups = Path.Combine(Path.GetTempPath(), "MusicQualityTests", Guid.NewGuid().ToString("N"));
    private readonly FakeNavidromeClient server = new();
    private static readonly DateTime Now = new(2026, 12, 19, 10, 30, 0);

    public void Dispose()
    {
        try { Directory.Delete(backups, recursive: true); } catch (IOException) { }
    }

    private static NavidromeSong Mp3(string id) => new(id, Title: id, Artist: "A", Path: $"/music/{id}.mp3", Suffix: "mp3", BitRate: 128);
    private static NavidromeSong Flac(string id) => new(id, Title: id, Artist: "A", Path: $"/music/{id}.flac", Suffix: "flac", BitRate: 900);

    private PlaylistUpdater Updater() => new(server, "me", "http://nas:4533/");

    private static PlaylistSwap Swap(string playlistId, string oldId, string newId) =>
        new(playlistId, playlistId, oldId, Mp3(oldId).ToAudioInfo(), new BetterCopy(newId, Flac(newId).ToAudioInfo(), 1));

    private IEnumerable<string> SongsIn(string playlistId) => server.Playlists.Single(p => p.Playlist.Id == playlistId).Entries.Select(s => s.Id);

    [Fact]
    public void PlanMakesASwapForEachPlaylistTheSongIsIn()
    {
        var copy = new BetterCopy("x-flac", Flac("x-flac").ToAudioInfo(), 2);
        var results = new[]
        {
            new ScanResult(Mp3("x").ToAudioInfo(), ["low"], [], new NavidromeSource("x", [new("p2", "Rock"), new("p1", "Car")]), copy),
            new ScanResult(Mp3("y").ToAudioInfo(), ["low"], [], new NavidromeSource("y", [new("p1", "Car")])), // no better copy
        };

        var swaps = PlaylistUpdater.PlanSwaps(results);

        Assert.Equal([("p1", "x", "x-flac"), ("p2", "x", "x-flac")], swaps.Select(s => (s.PlaylistId, s.OldSongId, s.New.SongId)));
    }

    [Theory]
    [InlineData(new[] { "a", "old", "b" }, new[] { "a", "new", "b" }, 1)]
    // The better copy is already in the playlist: the old song is just dropped.
    [InlineData(new[] { "new", "a", "old" }, new[] { "new", "a" }, 1)]
    // The old song twice: both swapped, but the copy is listed once.
    [InlineData(new[] { "old", "a", "old" }, new[] { "new", "a" }, 2)]
    [InlineData(new[] { "a", "b" }, new[] { "a", "b" }, 0)]
    public void ReplaceKeepsThePlaceAndNeverListsACopyTwice(string[] before, string[] after, int swapped)
    {
        var (result, count) = PlaylistUpdater.Replace(before, new Dictionary<string, string> { ["old"] = "new" });

        Assert.Equal(after, result);
        Assert.Equal(swapped, count);
    }

    [Fact]
    public async Task ApplySwapsInPlaceBacksUpFirstAndChecksTheResult()
    {
        server.Add("p1", "Car", 3, Mp3("a"), Mp3("old"), Mp3("b"));
        server.Library.Add(Flac("new"));

        var report = await Updater().ApplyAsync([Swap("p1", "old", "new")], backups, Now);

        Assert.Equal(["a", "new", "b"], SongsIn("p1"));
        var outcome = Assert.Single(report.Playlists);
        Assert.True(outcome.Changed);
        Assert.Equal(1, outcome.Swapped);

        Assert.Equal(Path.Combine(backups, "playlists-20261219-103000-Car.json"), report.BackupPath);
        var backup = PlaylistBackup.Load(report.BackupPath!);
        Assert.Equal("http://nas:4533/", backup.Server);
        Assert.Equal("me", backup.Username);
        var saved = Assert.Single(backup.Playlists);
        Assert.Equal(("p1", "Car"), (saved.Id, saved.Name));
        Assert.Equal(["a", "old", "b"], saved.SongIds);
    }

    [Fact]
    public async Task OnlyTheUsersOwnPlainCompletePlaylistsAreChanged()
    {
        server.Add("mine", "Mine", 1, Mp3("old"));
        server.Playlists.Add(new(new("bobs", "Bob's", 1, Owner: "bob"), [Mp3("old")]));
        server.Playlists.Add(new(new("smart", "Smart", 1, Owner: "me", IsSmart: true), [Mp3("old")]));
        server.Playlists.Add(new(new("synced", "Synced", 1, Owner: "me", IsReadOnly: true), [Mp3("old")]));
        server.Add("holes", "Holes", 3, Mp3("old")); // 2 songs the server can't find
        server.Library.Add(Flac("new"));
        string[] ids = ["mine", "bobs", "smart", "synced", "holes", "gone"];

        var checks = await Updater().CheckAsync(ids.Select(id => Swap(id, "old", "new")));
        var report = await Updater().ApplyAsync(ids.Select(id => Swap(id, "old", "new")), backups, Now);

        Assert.Equal(["mine"], checks.Where(c => c.CanChange).Select(c => c.PlaylistId));
        Assert.Contains("belongs to bob", checks.Single(c => c.PlaylistId == "bobs").Blocked);
        Assert.Contains("smart playlist", checks.Single(c => c.PlaylistId == "smart").Blocked);
        Assert.Contains("read-only", checks.Single(c => c.PlaylistId == "synced").Blocked);
        Assert.Contains("2 songs the server can't find", checks.Single(c => c.PlaylistId == "holes").Blocked);
        Assert.Contains("no longer on the server", checks.Single(c => c.PlaylistId == "gone").Blocked);

        Assert.Equal(["mine"], server.Updates.Select(u => u.PlaylistId));
        Assert.Equal(["mine"], report.Changed.Select(p => p.PlaylistId));
        Assert.Equal(5, report.NotChanged.Count());
        Assert.Equal(["mine"], PlaylistBackup.Load(report.BackupPath!).Playlists.Select(p => p.Id));
    }

    [Fact]
    public async Task NothingToChangeWritesNoBackup()
    {
        server.Add("p1", "Car", 1, Mp3("a"));

        var report = await Updater().ApplyAsync([Swap("p1", "old", "new")], backups, Now);

        Assert.Null(report.BackupPath);
        Assert.Empty(server.Updates);
        Assert.Contains("None of these songs is in it any more", report.Playlists.Single().Problem, StringComparison.Ordinal);
        Assert.False(Directory.Exists(backups));
    }

    [Fact]
    public async Task OneFailingPlaylistDoesntStopTheOthers()
    {
        server.Add("p1", "One", 1, Mp3("old"));
        server.Add("p2", "Two", 1, Mp3("old"));
        server.Add("p3", "Three", 2, Mp3("old"), Mp3("a"));
        server.Library.Add(Flac("new"));
        server.FailUpdates.Add("p1");
        server.MangleUpdates.Add("p3");

        var report = await Updater().ApplyAsync([Swap("p1", "old", "new"), Swap("p2", "old", "new"), Swap("p3", "old", "new")], backups, Now);

        Assert.Equal(["p2"], report.Changed.Select(p => p.PlaylistId));
        Assert.Contains("Not authorized", report.Playlists.Single(p => p.PlaylistId == "p1").Problem);
        Assert.Contains("doesn't read back as sent", report.Playlists.Single(p => p.PlaylistId == "p3").Problem);
        // All three were backed up before any change.
        Assert.Equal(["p1", "p2", "p3"], PlaylistBackup.Load(report.BackupPath!).Playlists.Select(p => p.Id));
    }

    [Fact]
    public async Task RestorePutsBackThePlaylistsButNeverSomeoneElses()
    {
        server.Add("p1", "Car", 3, Mp3("a"), Mp3("old"), Mp3("b"));
        server.Playlists.Add(new(new("bobs", "Bob's", 1, Owner: "bob"), [Mp3("x")]));
        server.Library.Add(Flac("new"));
        var updater = Updater();
        var applied = await updater.ApplyAsync([Swap("p1", "old", "new")], backups, Now);
        Assert.Equal(["a", "new", "b"], SongsIn("p1"));

        var backup = PlaylistBackup.Load(applied.BackupPath!);
        backup = backup with { Playlists = [.. backup.Playlists, new("bobs", "Bob's", ["old"]), new("gone", "Gone", ["a"])] };
        var report = await updater.RestoreAsync(backup);

        Assert.Equal(["a", "old", "b"], SongsIn("p1"));
        Assert.Equal(["x"], SongsIn("bobs"));
        Assert.Equal(["p1"], report.Changed.Select(p => p.PlaylistId));
        Assert.Contains("belongs to bob", report.Playlists.Single(p => p.PlaylistId == "bobs").Problem);
        Assert.Contains("no longer on the server", report.Playlists.Single(p => p.PlaylistId == "gone").Problem);
    }

    [Theory]
    [InlineData(new[] { "Car Songs" }, "Car Songs")]
    [InlineData(new[] { "Car", "Rock", "Mix" }, "Car + 2 more")]
    [InlineData(new[] { "AC/DC: Best? <Live>" }, "AC_DC_ Best_ _Live_")]
    [InlineData(new[] { "Ends with dots..." }, "Ends with dots")]
    [InlineData(new[] { "???" }, "___")]
    [InlineData(new[] { "  " }, "playlist")]
    public void BackupFileNamesSayWhichPlaylists(string[] names, string expected)
    {
        Assert.Equal(expected, PlaylistBackup.NamesForFile([.. names.Select(n => new PlaylistBackupEntry("id", n, ["a"]))]));
    }

    [Fact]
    public void ALongPlaylistNameIsCut()
    {
        var name = PlaylistBackup.NamesForFile([new("id", new string('x', 200), ["a"])]);
        Assert.Equal(60, name.Length);
    }

    [Fact]
    public void BackupsNeverOverwriteEachOther()
    {
        var backup = new PlaylistBackup("s", "me", Now, [new("p1", "Car", ["a"])]);

        var first = backup.Save(backups);
        var second = backup.Save(backups);

        Assert.EndsWith("playlists-20261219-103000-Car.json", first);
        Assert.EndsWith("playlists-20261219-103000-Car-2.json", second);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"Server":"s","Username":"me","Created":"2026-12-19T10:30:00","Playlists":[{"Id":"p1","Name":"Car","SongIds":[]}]}""")]
    public void ABackupThatIsntOneIsRefused(string text)
    {
        Directory.CreateDirectory(backups);
        var path = Path.Combine(backups, "x.json");
        File.WriteAllText(path, text);

        Assert.Throws<InvalidDataException>(() => PlaylistBackup.Load(path));
    }
}
