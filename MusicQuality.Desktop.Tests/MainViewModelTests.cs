using System.IO;
using MusicQuality.Core;

namespace MusicQuality.Desktop.Tests;

/// <summary>Drives the window's state without a window. Pickers are delegates, so tests answer them directly.</summary>
public sealed class MainViewModelTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicQualityDesktopTests", Guid.NewGuid().ToString("N"));

    public MainViewModelTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private string File(string relative, string contents = "")
    {
        var full = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, contents);
        return full;
    }

    private SettingsStore Store() => new(Path.Combine(root, "settings.json"));

    /// <summary>A view model in playlist mode, saving its reports under <c>out</c>.</summary>
    private MainViewModel PlaylistModel()
    {
        var vm = new MainViewModel(Store()) { ScanPlaylists = true, OutputFolder = Path.Combine(root, "out") };
        return vm;
    }

    [Fact]
    public void AddPlaylistsSkipsOnesAlreadyListed()
    {
        var vm = PlaylistModel();
        var rock = File(@"Lists\Rock.m3u");
        var mix = File(@"Lists\Mix.m3u8");
        vm.PickPlaylists = _ => [rock, mix];
        vm.AddPlaylistsCommand.Execute(null);
        vm.PickPlaylists = _ => [rock.ToUpperInvariant()];
        vm.AddPlaylistsCommand.Execute(null);

        Assert.Equal([rock, mix], vm.Playlists);
    }

    [Fact]
    public void AddFolderAddsOnlyItsM3uPlaylistsInOrder()
    {
        var vm = PlaylistModel();
        var b = File(@"Lists\b.m3u");
        var a = File(@"Lists\A.M3U8");
        File(@"Lists\c.mbp");
        File(@"Lists\d.zpl");
        File(@"Lists\Sub\e.m3u");
        vm.PickFolder = _ => Path.Combine(root, "Lists");

        vm.AddPlaylistFolderCommand.Execute(null);
        vm.AddPlaylistFolderCommand.Execute(null);

        Assert.Equal([a, b], vm.Playlists);
        Assert.Contains("Added 0 playlists", vm.Status);
        Assert.Contains("2 already listed", vm.Status);
    }

    [Fact]
    public void AddFolderWithNoPlaylistsSaysSo()
    {
        var vm = PlaylistModel();
        Directory.CreateDirectory(Path.Combine(root, "Empty"));
        vm.PickFolder = _ => Path.Combine(root, "Empty");

        vm.AddPlaylistFolderCommand.Execute(null);

        Assert.Empty(vm.Playlists);
        Assert.StartsWith("No .m3u or .m3u8 playlists", vm.Status);
    }

    [Fact]
    public void RemoveTakesOutTheSelectedAndClearEmptiesTheList()
    {
        var vm = PlaylistModel();
        string[] lists = [File("a.m3u"), File("b.m3u"), File("c.m3u")];
        vm.PickPlaylists = _ => lists;
        vm.AddPlaylistsCommand.Execute(null);

        vm.RemovePlaylistsCommand.Execute(new List<string> { lists[0], lists[2] });
        Assert.Equal([lists[1]], vm.Playlists);

        Assert.True(vm.ClearPlaylistsCommand.CanExecute(null));
        vm.ClearPlaylistsCommand.Execute(null);
        Assert.Empty(vm.Playlists);
        Assert.False(vm.ClearPlaylistsCommand.CanExecute(null));
    }

    [Fact]
    public void ScanNeedsAPlaylistInPlaylistMode()
    {
        var vm = PlaylistModel();
        Assert.Equal("Add at least one playlist.", vm.Problem);
        Assert.False(vm.ScanCommand.CanExecute(null));

        vm.PickPlaylists = _ => [File("a.m3u")];
        vm.AddPlaylistsCommand.Execute(null);

        Assert.Null(vm.Problem);
        Assert.True(vm.ScanCommand.CanExecute(null));
    }

    [Fact]
    public void MissingSongsCountAsACheckOnlyInPlaylistMode()
    {
        var vm = PlaylistModel();
        vm.PickPlaylists = _ => [File("a.m3u")];
        vm.AddPlaylistsCommand.Execute(null);
        vm.CheckBitrate = vm.FlagAllLossy = vm.CheckSampleRate = vm.CheckBitDepth = vm.IncludeUnreadable = false;
        vm.IncludeMissing = true;
        Assert.Null(vm.Problem);

        vm.ScanFolderMode = true;
        vm.ScanFolder = root;
        Assert.Equal("Choose at least one quality check.", vm.Problem);
    }

    [Fact]
    public void PlaylistsColumnAloneIsNoCsvColumnForAFolderScan()
    {
        var vm = PlaylistModel();
        vm.PickPlaylists = _ => [File("a.m3u")];
        vm.AddPlaylistsCommand.Execute(null);
        vm.WriteCsv = true;
        vm.CsvArtist = vm.CsvSong = vm.CsvAlbum = vm.CsvFullPath = vm.CsvAudioDetails = vm.CsvReasons = false;
        vm.CsvPlaylists = true;
        Assert.Null(vm.Problem);

        vm.ScanFolderMode = true;
        vm.ScanFolder = root;
        Assert.Equal("Choose at least one CSV column.", vm.Problem);
    }

    [Fact]
    public void ModeAndPlaylistsAreSavedAndRestored()
    {
        var vm = PlaylistModel();
        string[] lists = [File("a.m3u"), File("b.m3u8")];
        vm.PickPlaylists = _ => lists;
        vm.AddPlaylistsCommand.Execute(null);
        vm.IncludeMissing = false;
        vm.SaveSettings();

        var restored = new MainViewModel(Store());

        Assert.True(restored.ScanPlaylists);
        Assert.Equal(lists, restored.Playlists);
        Assert.False(restored.IncludeMissing);
    }

    [Fact]
    public async Task PlaylistScanWritesNotFoundSongsWithTheirPlaylists()
    {
        var vm = PlaylistModel();
        var list = File(@"Music\PlayLists\Rock.m3u", "/music/A/gone.mp3\n");
        vm.PickPlaylists = _ => [list];
        vm.AddPlaylistsCommand.Execute(null);
        vm.WriteCsv = true;
        vm.TickCsvColumns(CsvColumns.FullPath | CsvColumns.Reasons | CsvColumns.Playlists);

        await vm.ScanCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Results);
        Assert.Equal(["Not found"], row.Reasons);
        Assert.Contains("1 not found on disk", vm.Status);
        var csv = Directory.GetFiles(Path.Combine(root, "out"), "*.csv").Single();
        Assert.Equal(["Full Path,Reasons,Playlists", $"{row.Info.Path},Not found,Rock"], System.IO.File.ReadAllLines(csv));
    }

    [Fact]
    public async Task FolderScanLeavesThePlaylistsColumnOut()
    {
        var vm = new MainViewModel(Store()) { ScanFolder = Path.Combine(root, "Music"), OutputFolder = Path.Combine(root, "out") };
        File(@"Music\bad.mp3", "not audio");
        vm.WriteCsv = true;
        vm.CheckBitrate = false;
        vm.IncludeUnreadable = true;
        vm.TickCsvColumns(CsvColumns.FullPath | CsvColumns.Playlists);

        await vm.ScanCommand.ExecuteAsync(null);

        var csv = Directory.GetFiles(Path.Combine(root, "out"), "*.csv").Single();
        Assert.Equal("Full Path", System.IO.File.ReadLines(csv).First());
    }
}

internal static class MainViewModelTestExtensions
{
    /// <summary>Ticks exactly the given CSV column boxes, as a user would.</summary>
    public static void TickCsvColumns(this MainViewModel vm, CsvColumns columns)
    {
        vm.CsvArtist = columns.HasFlag(CsvColumns.Artist);
        vm.CsvSong = columns.HasFlag(CsvColumns.Song);
        vm.CsvAlbum = columns.HasFlag(CsvColumns.Album);
        vm.CsvFullPath = columns.HasFlag(CsvColumns.FullPath);
        vm.CsvAudioDetails = columns.HasFlag(CsvColumns.AudioDetails);
        vm.CsvReasons = columns.HasFlag(CsvColumns.Reasons);
        vm.CsvPlaylists = columns.HasFlag(CsvColumns.Playlists);
        vm.CsvBetterCopy = columns.HasFlag(CsvColumns.BetterCopy);
    }
}
