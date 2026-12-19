using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class CsvReportWriterTests
{
    private static string Write(CsvColumns columns, params ScanResult[] results)
    {
        var writer = new StringWriter();
        CsvReportWriter.Write(writer, results, columns);
        return writer.ToString();
    }

    [Fact]
    public void WritesOnlyChosenColumnsInFixedOrder()
    {
        var result = new ScanResult(TestSupport.Lossy(128), ["128 kbps < 256 kbps"]);
        var csv = Write(CsvColumns.FullPath | CsvColumns.Artist | CsvColumns.Song, result);
        Assert.Equal("Artist,Song,Full Path\r\nArtist,Song,C:\\Music\\a.mp3\r\n", csv);
    }

    [Fact]
    public void AudioDetailsAddEveryDetailColumn()
    {
        var result = new ScanResult(TestSupport.Lossy(128), ["128 kbps < 256 kbps"]);
        var lines = Write(CsvColumns.AudioDetails | CsvColumns.Reasons, result).Split("\r\n");
        Assert.Equal("Format,Codec,Lossless,Bitrate (kbps),Sample Rate (Hz),Bit Depth,Channels,Duration,Size (MB),Reasons", lines[0]);
        Assert.Equal("MP3,MP3,No,128,44100,,2,3:20,4.77,128 kbps < 256 kbps", lines[1]);
    }

    [Fact]
    public void QuotesCommasQuotesAndNewlines()
    {
        var info = TestSupport.Lossy(128) with { Artist = "Crosby, Stills & Nash", Title = "Say \"Hi\"\nAgain", Path = @"C:\Música\é.mp3" };
        var csv = Write(CsvColumns.Artist | CsvColumns.Song | CsvColumns.FullPath, new ScanResult(info, ["x"]));
        Assert.Equal("Artist,Song,Full Path\r\n\"Crosby, Stills & Nash\",\"Say \"\"Hi\"\"\nAgain\",C:\\Música\\é.mp3\r\n", csv);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://example.invalid\",\"x\")", "\"'=HYPERLINK(\"\"http://example.invalid\"\",\"\"x\"\")\"")]
    [InlineData("+1", "'+1")]
    [InlineData("-Band-", "'-Band-")]
    [InlineData("@Handle", "'@Handle")]
    [InlineData("A=B", "A=B")]
    public void TagsThatLookLikeFormulasAreWrittenAsText(string artist, string expectedCell)
    {
        var info = TestSupport.Lossy(128) with { Artist = artist };
        Assert.Equal($"Artist\r\n{expectedCell}\r\n", Write(CsvColumns.Artist, new ScanResult(info, ["x"])));
    }

    [Fact]
    public void UntaggedFilesUseFileName()
    {
        var info = TestSupport.Lossy(128) with { Artist = null, Title = " ", Path = @"C:\Music\01 Track.mp3" };
        Assert.Equal("Artist,Song\r\nUnknown Artist,01 Track\r\n", Write(CsvColumns.Artist | CsvColumns.Song, new ScanResult(info, ["x"])));
    }

    [Fact]
    public void NoColumnsIsRefused() =>
        Assert.Throws<ArgumentException>(() => Write(CsvColumns.None));

    [Fact]
    public void PlaylistsComeLastAndAreDefused()
    {
        var result = new ScanResult(TestSupport.Lossy(128), ["x"], ["Rock", "-Mix"]);
        Assert.Equal("Reasons,Playlists\r\nx,Rock; -Mix\r\n", Write(CsvColumns.Playlists | CsvColumns.Reasons, result));
        Assert.Equal("Playlists\r\n'-Mix\r\n", Write(CsvColumns.Playlists, result with { Playlists = ["-Mix"] }));
        Assert.Equal("Playlists\r\n\r\n", Write(CsvColumns.Playlists, new ScanResult(TestSupport.Lossy(128), ["x"])));
    }

    [Fact]
    public void FileHasByteOrderMark()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "out.csv");
        CsvReportWriter.WriteFile(path, [new ScanResult(TestSupport.Lossy(128), ["x"])], CsvColumns.All);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]);
    }

    [Theory]
    [InlineData(59, "0:59")]
    [InlineData(200, "3:20")]
    [InlineData(3725, "1:02:05")]
    [InlineData(90061, "25:01:01")]
    public void FormatsDurations(int seconds, string expected) =>
        Assert.Equal(expected, CsvReportWriter.FormatDuration(TimeSpan.FromSeconds(seconds)));
}
