using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class M3uWriterTests
{
    private static readonly ScanResult[] Results =
    [
        new(TestSupport.Lossy(128), ["x"]),
        new(TestSupport.Lossy(96) with { Artist = null, Title = null, Path = @"C:\Music\02 Untagged.mp3", Duration = TimeSpan.FromSeconds(61.6) }, ["x"]),
        new(AudioInfo.Unreadable(@"C:\Music\bad.mp3", "Corrupt"), ["Unreadable: Corrupt"]),
    ];

    private static string Write(M3uEntryStyle style)
    {
        var writer = new StringWriter { NewLine = "\n" };
        M3uWriter.Write(writer, Results, style);
        return writer.ToString();
    }

    [Fact]
    public void FullPathStyleIsAPlayablePlaylist() =>
        Assert.Equal(
            "#EXTM3U\n#EXTINF:200,Artist - Song\nC:\\Music\\a.mp3\n#EXTINF:62,Unknown Artist - 02 Untagged\nC:\\Music\\02 Untagged.mp3\n",
            Write(M3uEntryStyle.FullPath));

    [Fact]
    public void ArtistSongStyleListsNamesOnly() =>
        Assert.Equal("Artist - Song\nUnknown Artist - 02 Untagged\n", Write(M3uEntryStyle.ArtistSong));
}
