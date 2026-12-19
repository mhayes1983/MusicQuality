using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class LibraryScannerTests
{
    private sealed class FakeProbe(Func<string, AudioInfo> probe) : IAudioProbe
    {
        public int Calls;
        public AudioInfo Probe(string path)
        {
            Interlocked.Increment(ref Calls);
            return probe(path);
        }
    }

    private static AudioInfo ByName(string path) => Path.GetFileNameWithoutExtension(path) switch
    {
        "low" => TestSupport.Lossy(128, path: path),
        "high" => TestSupport.Lossy(320, path: path),
        "bad" => AudioInfo.Unreadable(path, "Corrupt"),
        "throws" => throw new InvalidOperationException("Probe blew up"),
        _ => TestSupport.Lossless(16, path: path),
    };

    /// <summary>Makes a directory junction, which needs no admin rights (unlike a symbolic link).</summary>
    private static void CreateJunction(string link, string target)
    {
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        Assert.True(Directory.Exists(link), "Couldn't create the junction.");
    }

    [Fact]
    public async Task JunctionLoopsAreListedOnce()
    {
        using var folder = new TempFolder();
        folder.File(@"A\low.mp3");
        var outside = new TempFolder();
        using (outside)
        {
            outside.File("high.mp3");
            CreateJunction(Path.Combine(folder.Path, @"A\back"), folder.Path);   // loop to the root
            CreateJunction(Path.Combine(folder.Path, "again"), Path.Combine(folder.Path, "A")); // second way in
            CreateJunction(Path.Combine(folder.Path, "linked"), outside.Path);  // a real folder elsewhere
            var probe = new FakeProbe(ByName);

            var summary = await new LibraryScanner(probe).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 });

            Assert.Equal(2, probe.Calls);
            Assert.Equal(2, summary.Scanned);
            Assert.Single(summary.Flagged);
        }
    }

    [Fact]
    public async Task FlagsLowQualityFilesInSubfolders()
    {
        using var folder = new TempFolder();
        var low = folder.File(@"A\low.mp3");
        folder.File(@"A\high.mp3");
        folder.File(@"B\C\good.flac");
        folder.File(@"B\cover.jpg");
        var probe = new FakeProbe(ByName);

        var summary = await new LibraryScanner(probe).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 });

        Assert.Equal(3, probe.Calls);
        Assert.Equal(3, summary.Scanned);
        Assert.False(summary.Cancelled);
        var result = Assert.Single(summary.Flagged);
        Assert.Equal(low, result.Info.Path);
    }

    [Fact]
    public async Task BadFilesAreCountedAndNeverStopTheScan()
    {
        using var folder = new TempFolder();
        folder.File("bad.mp3");
        folder.File("throws.mp3");
        folder.File("low.mp3");

        var summary = await new LibraryScanner(new FakeProbe(ByName)).ScanAsync(
            folder.Path, new() { MinBitrateKbps = 256, IncludeUnreadable = true });

        Assert.Equal(3, summary.Scanned);
        Assert.Equal(2, summary.Unreadable);
        Assert.Equal(["bad.mp3", "low.mp3", "throws.mp3"], summary.Flagged.Select(r => Path.GetFileName(r.Info.Path)));
        Assert.Contains("Probe blew up", summary.Flagged[2].ReasonText);
    }

    [Fact]
    public async Task UnreadableFilesAreLeftOutUnlessAsked()
    {
        using var folder = new TempFolder();
        folder.File("bad.mp3");

        var summary = await new LibraryScanner(new FakeProbe(ByName)).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 });

        Assert.Empty(summary.Flagged);
        Assert.Equal(1, summary.Unreadable);
    }

    [Fact]
    public async Task CancellingReturnsWhatWasFoundSoFar()
    {
        using var folder = new TempFolder();
        for (var i = 0; i < 50; i++) folder.File($"low{i}.mp3");
        using var cts = new CancellationTokenSource();
        var probe = new FakeProbe(path =>
        {
            cts.Cancel();
            return TestSupport.Lossy(128, path: path);
        });

        var summary = await new LibraryScanner(probe, maxParallelism: 1).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 }, null, cts.Token);

        Assert.True(summary.Cancelled);
        Assert.True(summary.Scanned < 50);
    }

    [Fact]
    public async Task ReportsFinalProgress()
    {
        using var folder = new TempFolder();
        folder.File("low.mp3");
        folder.File("good.flac");
        var reports = new List<ScanProgress>();

        await new LibraryScanner(new FakeProbe(ByName)).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 }, new SyncProgress(reports.Add));

        Assert.Equal(new ScanProgress(2, 2, 1, 0, true), reports[^1]);
    }

    [Fact]
    public async Task FolderThatCantBeOpenedIsSkippedAndNamed()
    {
        using var folder = new TempFolder();
        folder.File(@"A\low.mp3");
        folder.File(@"Z\high.mp3");
        // A trailing dot is listed but can't be opened by its normal path, like a NAS folder with a name Windows can't use.
        var unopenable = @"\\?\" + Path.Combine(folder.Path, "Bad.");
        Directory.CreateDirectory(unopenable);
        File.WriteAllText(Path.Combine(unopenable, "low.mp3"), "");
        try
        {
            var probe = new FakeProbe(ByName);

            var summary = await new LibraryScanner(probe).ScanAsync(folder.Path, new() { MinBitrateKbps = 256 });

            Assert.Equal(2, summary.Scanned);
            Assert.Single(summary.Flagged);
            var skipped = Assert.Single(summary.SkippedFolders);
            Assert.Equal(Path.Combine(folder.Path, "Bad."), skipped);
        }
        finally
        {
            Directory.Delete(unopenable, recursive: true);
        }
    }

    /// <summary>A library at <c>Music</c> with playlists in <c>Music\PlayLists</c> naming songs by server paths, as a music server writes them.</summary>
    private static string WritePlaylist(TempFolder folder, string name, params string[] entries) =>
        folder.File(@"Music\PlayLists\" + name, "#EXTM3U\n" + string.Join("\n", entries) + "\n");

    [Fact]
    public async Task PlaylistSongsAreCheckedOnceAndNameEveryPlaylist()
    {
        using var folder = new TempFolder();
        var low = folder.File(@"Music\A\low.mp3");
        folder.File(@"Music\A\high.mp3");
        folder.File(@"Music\A\unlisted.mp3");
        var rock = WritePlaylist(folder, "Rock.m3u", "/music/A/low.mp3", "/music/A/high.mp3", "/music/A/low.mp3");
        var mix = WritePlaylist(folder, "Mix.m3u8", "/music/A/low.mp3", "/music/A/cover.jpg");
        var probe = new FakeProbe(ByName);

        var summary = await new LibraryScanner(probe).ScanPlaylistsAsync([rock, mix], new() { MinBitrateKbps = 256 });

        Assert.Equal(2, probe.Calls);
        Assert.Equal(2, summary.Scanned);
        var result = Assert.Single(summary.Flagged);
        Assert.Equal(low, result.Info.Path);
        Assert.Equal(["Rock", "Mix"], result.Playlists);
        Assert.Equal(0, summary.Missing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingSongsAreCountedAndListedOnlyWhenAsked(bool includeMissing)
    {
        using var folder = new TempFolder();
        folder.File(@"Music\A\high.mp3");
        var playlist = WritePlaylist(folder, "Rock.m3u", "/music/A/high.mp3", "/music/A/gone.mp3");
        var probe = new FakeProbe(ByName);

        var summary = await new LibraryScanner(probe).ScanPlaylistsAsync(
            [playlist], new() { MinBitrateKbps = 256, IncludeUnreadable = true, IncludeMissing = includeMissing });

        Assert.Equal(1, probe.Calls);
        Assert.Equal(1, summary.Missing);
        Assert.Equal(0, summary.Unreadable);
        if (includeMissing)
        {
            var result = Assert.Single(summary.Flagged);
            Assert.Equal(Path.Combine(folder.Path, @"Music\A\gone.mp3"), result.Info.Path);
            Assert.Equal(["Not found"], result.Reasons);
        }
        else
        {
            Assert.Empty(summary.Flagged);
        }
    }

    [Fact]
    public async Task MissingSongBeforeTheFirstFoundOneGetsItsPathHereAndIsListedOnce()
    {
        using var folder = new TempFolder();
        folder.File(@"Music\A\high.mp3");
        // gone.mp3 comes first, before the resolver has learned where /music is.
        var first = WritePlaylist(folder, "First.m3u", "/music/A/gone.mp3", "/music/A/high.mp3");
        var second = WritePlaylist(folder, "Second.m3u", "/music/A/gone.mp3");

        var summary = await new LibraryScanner(new FakeProbe(ByName)).ScanPlaylistsAsync(
            [first, second], new() { MinBitrateKbps = 256, IncludeMissing = true });

        Assert.Equal(1, summary.Missing);
        var result = Assert.Single(summary.Flagged);
        Assert.Equal(Path.Combine(folder.Path, @"Music\A\gone.mp3"), result.Info.Path);
        Assert.Equal(["First", "Second"], result.Playlists);
    }

    [Fact]
    public async Task PlaylistScanReportsFoundAndMissingInItsProgress()
    {
        using var folder = new TempFolder();
        folder.File(@"Music\A\low.mp3");
        folder.File(@"Music\A\good.flac");
        var playlist = WritePlaylist(folder, "Mix.m3u", "/music/A/low.mp3", "/music/A/good.flac", "/music/A/gone.mp3", "/music/A/low.mp3");
        var reports = new List<ScanProgress>();

        await new LibraryScanner(new FakeProbe(ByName)).ScanPlaylistsAsync(
            [playlist], new() { MinBitrateKbps = 256, IncludeMissing = true }, new SyncProgress(reports.Add));

        Assert.Equal(new ScanProgress(Found: 2, Scanned: 2, Flagged: 2, Unreadable: 0, ListingDone: true, Missing: 1), reports[^1]);
    }

    [Fact]
    public async Task EntryWindowsCantUseIsNotFoundAndTheScanGoesOn()
    {
        using var folder = new TempFolder();
        var low = folder.File(@"Music\A\low.mp3");
        var bad = "C:\\Music\\bad\0name.mp3"; // a NUL can't be in a Windows path; Path.GetFullPath throws on it
        var playlist = WritePlaylist(folder, "Mix.m3u", bad, "/music/A/low.mp3");

        var summary = await new LibraryScanner(new FakeProbe(ByName)).ScanPlaylistsAsync(
            [playlist], new() { MinBitrateKbps = 256, IncludeMissing = true });

        Assert.Equal(1, summary.Missing);
        Assert.Equal([bad, low], summary.Flagged.Select(r => r.Info.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["Not found"], summary.Flagged.Single(r => r.Info.Path == bad).Reasons);
    }

    [Fact]
    public async Task PlaylistThatCantBeReadIsSkippedAndNamed()
    {
        using var folder = new TempFolder();
        folder.File(@"Music\A\low.mp3");
        var good = WritePlaylist(folder, "Good.m3u", "/music/A/low.mp3");
        var gone = Path.Combine(folder.Path, @"Music\PlayLists\Gone.m3u");

        var summary = await new LibraryScanner(new FakeProbe(ByName)).ScanPlaylistsAsync([gone, good], new() { MinBitrateKbps = 256 });

        Assert.Single(summary.Flagged);
        Assert.Equal([gone], summary.SkippedPlaylists);
    }

    [Fact]
    public async Task CancellingAPlaylistScanReturnsWhatWasFoundSoFar()
    {
        using var folder = new TempFolder();
        var entries = Enumerable.Range(0, 50).Select(i => $"/music/A/low{i}.mp3").ToArray();
        foreach (var entry in entries) folder.File(@"Music\A\" + Path.GetFileName(entry));
        var playlist = WritePlaylist(folder, "Big.m3u", entries);
        using var cts = new CancellationTokenSource();
        var probe = new FakeProbe(path =>
        {
            cts.Cancel();
            return TestSupport.Lossy(128, path: path);
        });

        var summary = await new LibraryScanner(probe, maxParallelism: 1).ScanPlaylistsAsync([playlist], new() { MinBitrateKbps = 256 }, null, cts.Token);

        Assert.True(summary.Cancelled);
        Assert.True(summary.Scanned < 50);
        Assert.NotEmpty(summary.Flagged);
    }

    [Fact]
    public async Task MissingFolderThrows() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            new LibraryScanner(new FakeProbe(ByName)).ScanAsync(@"Z:\does\not\exist", new()));

    private sealed class SyncProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) { lock (this) report(value); }
    }
}
