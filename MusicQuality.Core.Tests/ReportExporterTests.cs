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
    public void NoFormatIsRefused()
    {
        using var folder = new TempFolder();
        Assert.Throws<ArgumentException>(() =>
            ReportExporter.Export([], new OutputOptions { WriteCsv = false, WriteM3u = false }, folder.Path, DateTime.Now));
    }
}
