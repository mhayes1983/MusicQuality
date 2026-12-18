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
    public async Task MissingFolderThrows() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            new LibraryScanner(new FakeProbe(ByName)).ScanAsync(@"Z:\does\not\exist", new()));

    private sealed class SyncProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) { lock (this) report(value); }
    }
}
