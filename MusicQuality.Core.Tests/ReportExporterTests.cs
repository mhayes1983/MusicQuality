using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class ReportExporterTests
{
    [Fact]
    public void WritesEachChosenFormatNamedByTime()
    {
        using var folder = new TempFolder();
        var outFolder = Path.Combine(folder.Path, "new");
        var paths = ReportExporter.Export(
            [new ScanResult(TestSupport.Lossy(128), ["x"])],
            new OutputOptions { WriteCsv = true, WriteM3u = true },
            outFolder,
            new DateTime(2026, 12, 18, 9, 5, 7));

        Assert.Equal(
            [Path.Combine(outFolder, "MusicQuality-20261218-090507.csv"), Path.Combine(outFolder, "MusicQuality-20261218-090507.m3u8")],
            paths);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void ExportsInTheSameSecondNeverOverwrite()
    {
        using var folder = new TempFolder();
        var now = new DateTime(2026, 12, 18, 9, 5, 7);
        var options = new OutputOptions { WriteCsv = true, WriteM3u = true };

        var first = ReportExporter.Export([new ScanResult(TestSupport.Lossy(128) with { Title = "First" }, ["x"])], options, folder.Path, now);
        var second = ReportExporter.Export([new ScanResult(TestSupport.Lossy(128) with { Title = "Second" }, ["x"])], options, folder.Path, now);
        var third = ReportExporter.Export([new ScanResult(TestSupport.Lossy(128), ["x"])], options, folder.Path, now);

        Assert.Equal(
            [Path.Combine(folder.Path, "MusicQuality-20261218-090507-2.csv"), Path.Combine(folder.Path, "MusicQuality-20261218-090507-2.m3u8")],
            second);
        Assert.Equal(Path.Combine(folder.Path, "MusicQuality-20261218-090507-3.csv"), third[0]);
        Assert.All(first, p => Assert.Contains("First", File.ReadAllText(p)));
        Assert.All(second, p => Assert.Contains("Second", File.ReadAllText(p)));
    }

    [Fact]
    public void AnExistingFileOfEitherFormatIsNeverReplaced()
    {
        using var folder = new TempFolder();
        var taken = folder.File("MusicQuality-20261218-090507.m3u8", "keep me");

        var paths = ReportExporter.Export(
            [new ScanResult(TestSupport.Lossy(128), ["x"])],
            new OutputOptions { WriteCsv = true, WriteM3u = true }, folder.Path, new DateTime(2026, 12, 18, 9, 5, 7));

        Assert.Equal("keep me", File.ReadAllText(taken));
        Assert.Equal(Path.Combine(folder.Path, "MusicQuality-20261218-090507-2.csv"), paths[0]);
        Assert.False(File.Exists(Path.Combine(folder.Path, "MusicQuality-20261218-090507.csv")));
    }

    [Fact]
    public void NothingFlaggedWritesNoFiles()
    {
        using var folder = new TempFolder();
        var outFolder = Path.Combine(folder.Path, "out");

        var paths = ReportExporter.Export([], new OutputOptions { WriteCsv = true, WriteM3u = true }, outFolder, new DateTime(2026, 12, 18, 9, 5, 7));

        Assert.Empty(paths);
        Assert.False(Directory.Exists(outFolder));
    }

    [Fact]
    public void NoFormatIsRefused()
    {
        using var folder = new TempFolder();
        Assert.Throws<ArgumentException>(() =>
            ReportExporter.Export([], new OutputOptions { WriteCsv = false, WriteM3u = false }, folder.Path, DateTime.Now));
    }
}
