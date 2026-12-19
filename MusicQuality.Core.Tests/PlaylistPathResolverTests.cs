using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

public class PlaylistPathResolverTests
{
    [Fact]
    public void ServerPathsAreFoundUnderAFolderAboveThePlaylist()
    {
        using var folder = new TempFolder();
        var song = folder.File(@"Music\A\B\x.mp3");
        var playlists = Path.Combine(folder.Path, @"Music\PlayLists");
        Directory.CreateDirectory(playlists);
        var resolver = new PlaylistPathResolver();

        Assert.Equal(song, resolver.Resolve("/music/A/B/x.mp3", playlists, out var exists));
        Assert.True(exists);
        var mapping = Assert.Single(resolver.Mappings);
        Assert.Equal((@"\music", Path.Combine(folder.Path, "Music")), mapping);
    }

    [Fact]
    public void LearnedMappingIsUsedForMissingSongs()
    {
        using var folder = new TempFolder();
        folder.File(@"Music\A\B\x.mp3");
        var playlists = Path.Combine(folder.Path, @"Music\PlayLists");
        Directory.CreateDirectory(playlists);
        var resolver = new PlaylistPathResolver();
        resolver.Resolve("/music/A/B/x.mp3", playlists, out _);

        var path = resolver.Resolve("/MUSIC/A/gone.mp3", playlists, out var exists);

        Assert.False(exists);
        Assert.Equal(Path.Combine(folder.Path, @"Music\A\gone.mp3"), path);
    }

    [Fact]
    public void MixedSeparatorsResolve()
    {
        using var folder = new TempFolder();
        var song = folder.File(@"Music\Hardy\COUNTRY!\02 - Favorite Country Song.mp3");
        var playlists = Path.Combine(folder.Path, @"Music\PlayLists");
        Directory.CreateDirectory(playlists);

        var path = new PlaylistPathResolver().Resolve(@"/music/Hardy/COUNTRY!\02 - Favorite Country Song.mp3", playlists, out var exists);

        Assert.True(exists);
        Assert.Equal(song, path);
    }

    [Fact]
    public void RelativeAndWindowsPathsResolve()
    {
        using var folder = new TempFolder();
        var song = folder.File(@"Music\A\x.flac");
        var playlists = Path.Combine(folder.Path, @"Music\PlayLists");
        Directory.CreateDirectory(playlists);
        var resolver = new PlaylistPathResolver();

        Assert.Equal(song, resolver.Resolve("../A/x.flac", playlists, out var relativeExists));
        Assert.True(relativeExists);
        Assert.Equal(song, resolver.Resolve(song, playlists, out var absoluteExists));
        Assert.True(absoluteExists);
        Assert.Empty(resolver.Mappings);
    }

    [Fact]
    public void UnknownServerPathComesBackAsWritten()
    {
        using var folder = new TempFolder();
        var resolver = new PlaylistPathResolver();

        Assert.Equal("/nowhere/A/x.mp3", resolver.Resolve("/nowhere/A/x.mp3", folder.Path, out var exists));
        Assert.False(exists);
        Assert.Empty(resolver.Mappings);
    }
}
