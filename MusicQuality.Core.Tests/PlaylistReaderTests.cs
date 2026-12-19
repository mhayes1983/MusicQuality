using System.Text;
using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class PlaylistReaderTests
{
    [Fact]
    public void SkipsCommentsBlankLinesAndWebAddresses()
    {
        var text = "#EXTM3U\r\n#EXTINF:200,Artist - Song\r\n/music/A/one.mp3\r\n\r\n  \r\n  two.flac  \r\nhttp://radio.example/stream\r\n";
        Assert.Equal(["/music/A/one.mp3", "two.flac"], PlaylistReader.ParseEntries(text));
    }

    [Fact]
    public void FileUrisBecomePaths()
    {
        Assert.Equal([@"C:\Music\A B\x.mp3"], PlaylistReader.ParseEntries("file:///C:/Music/A%20B/x.mp3"));
    }

    [Fact]
    public void ReadsUtf8WithAndWithoutBom()
    {
        using var folder = new TempFolder();
        var line = "/music/Lynyrd Skynyrd/(Pronounced 'Leh-'Nérd 'Skin-'Nérd)/08 - Free Bird.mp3";
        var plain = Path.Combine(folder.Path, "plain.m3u");
        var bom = Path.Combine(folder.Path, "bom.m3u8");
        File.WriteAllText(plain, line + "\n", new UTF8Encoding(false));
        File.WriteAllText(bom, line + "\n", new UTF8Encoding(true));

        Assert.Equal([line], PlaylistReader.ReadEntries(plain));
        Assert.Equal([line], PlaylistReader.ReadEntries(bom));
    }

    [Fact]
    public void FallsBackToWindows1252WhenNotUtf8()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "old.m3u");
        // 0x92 is ’ and 0x96 is – in Windows-1252, but invisible control characters in Latin-1.
        File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes(@"C:\M"), 0xFA, .. "sica\\Don"u8, 0x92, .. "t Stop "u8, 0x96, .. " Live.mp3"u8]);

        Assert.Equal([@"C:\Música\Don’t Stop – Live.mp3"], PlaylistReader.ReadEntries(path));
    }

    [Theory]
    [InlineData("a.m3u", true)]
    [InlineData("a.M3U8", true)]
    [InlineData("a.mbp", false)]
    [InlineData("a.zpl", false)]
    public void RecognisesPlaylistFiles(string name, bool expected) => Assert.Equal(expected, PlaylistReader.IsPlaylistFile(name));
}
