using System.IO;
using MusicQuality.Core;

namespace MusicQuality.Desktop.Tests;

/// <summary>The Navidrome source in the window's state, against an in-memory server. No real server is called.</summary>
public sealed class NavidromeViewModelTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicQualityDesktopTests", Guid.NewGuid().ToString("N"));
    private readonly FakeServer server = new();

    public NavidromeViewModelTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private SettingsStore Store() => new(Path.Combine(root, "settings.json"));

    private sealed class FakeServer : INavidromeClient
    {
        public List<(NavidromePlaylist Playlist, NavidromeSong[] Songs)> Playlists { get; } = [];
        public NavidromeConnection? LastConnection;
        public Exception? Refuse;

        public Task PingAsync(CancellationToken cancellationToken = default) =>
            Refuse is null ? Task.CompletedTask : Task.FromException(Refuse);

        public Task<IReadOnlyList<NavidromePlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken = default) =>
            Refuse is null
                ? Task.FromResult<IReadOnlyList<NavidromePlaylist>>([.. Playlists.Select(p => p.Playlist)])
                : Task.FromException<IReadOnlyList<NavidromePlaylist>>(Refuse);

        public Task<NavidromePlaylistDetail> GetPlaylistAsync(string id, CancellationToken cancellationToken = default)
        {
            var (playlist, songs) = Playlists.Single(p => p.Playlist.Id == id);
            return Task.FromResult(new NavidromePlaylistDetail(playlist, songs));
        }

        public List<NavidromeSong> Library { get; } = [];
        public int Searches;

        public Task<IReadOnlyList<NavidromeSong>> Search3Async(string query, int songCount = 20, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Searches);
            return Task.FromResult<IReadOnlyList<NavidromeSong>>([.. Library]);
        }
    }

    private static NavidromeSong Mp3(string id, int kbps) =>
        new(id, Title: id, Artist: "Artist", Path: $"/music/{id}.mp3", Suffix: "mp3", BitRate: kbps);

    /// <summary>A view model in Navidrome mode, signed in, with a Rock playlist (2 of 4 songs found) and someone else's smart Mix.</summary>
    private MainViewModel Model()
    {
        server.Playlists.Add((new("p1", "Rock", 4, Owner: "me"), [Mp3("low", 128), Mp3("high", 320)]));
        server.Playlists.Add((new("p2", "Mix", 1, Owner: "bob", IsReadOnly: true, IsSmart: true), [Mp3("low", 128)]));
        var vm = new MainViewModel(Store())
        {
            ScanNavidrome = true,
            OutputFolder = Path.Combine(root, "out"),
            CreateNavidromeClient = c => { server.LastConnection = c; return server; },
        };
        return vm;
    }

    private static void SignIn(MainViewModel vm)
    {
        vm.NavidromeUrl = "http://192.168.1.195:30043";
        vm.NavidromeUsername = "me";
        vm.NavidromePassword = "sesame";
    }

    [Fact]
    public async Task ProblemSaysWhatIsMissingUntilScanIsReady()
    {
        var vm = Model();
        Assert.Equal("Enter the Navidrome server address.", vm.Problem);
        Assert.False(vm.TestConnectionCommand.CanExecute(null));

        vm.NavidromeUrl = "ftp://nope";
        Assert.StartsWith("The Navidrome address should look like", vm.Problem);

        vm.NavidromeUrl = "192.168.1.195:30043";
        Assert.Equal("Enter your Navidrome username.", vm.Problem);

        vm.NavidromeUsername = "me";
        Assert.Equal("Enter your Navidrome password.", vm.Problem);

        vm.NavidromePassword = "sesame";
        Assert.Equal("Load the Navidrome playlists and tick at least one.", vm.Problem);
        Assert.True(vm.LoadNavidromePlaylistsCommand.CanExecute(null));

        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        Assert.Equal("Tick at least one Navidrome playlist.", vm.Problem);
        Assert.False(vm.ScanCommand.CanExecute(null));

        vm.NavidromePlaylists[0].IsSelected = true;
        Assert.Null(vm.Problem);
        Assert.True(vm.ScanCommand.CanExecute(null));
    }

    [Fact]
    public void ChecksThatDontApplyShowUntickedButKeepTheirChoice()
    {
        var vm = Model();
        vm.IncludeUnreadable = vm.IncludeMissing = vm.CsvPlaylists = true;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(vm.IncludeUnreadableShown);
        Assert.False(vm.IncludeMissingShown);
        Assert.True(vm.CsvPlaylistsShown);
        vm.IncludeUnreadableShown = false; // a greyed-out box can't change the saved choice
        Assert.True(vm.IncludeUnreadable);

        vm.ScanPlaylists = true;
        Assert.Contains(nameof(MainViewModel.IncludeUnreadableShown), changed);
        Assert.True(vm.IncludeUnreadableShown);
        Assert.True(vm.IncludeMissingShown);

        vm.ScanFolderMode = true;
        Assert.True(vm.IncludeUnreadableShown);
        Assert.False(vm.IncludeMissingShown);
        Assert.False(vm.CsvPlaylistsShown);
        Assert.True(vm.CsvPlaylists);

        vm.IncludeUnreadableShown = false;
        Assert.False(vm.IncludeUnreadable);
    }

    [Fact]
    public async Task UnreadableAloneIsNoCheckForNavidrome()
    {
        var vm = Model();
        SignIn(vm);
        vm.CheckBitrate = vm.FlagAllLossy = vm.CheckSampleRate = vm.CheckBitDepth = false;
        vm.IncludeUnreadable = vm.IncludeMissing = true;

        Assert.False(vm.UnreadableApplies);
        Assert.Equal("Load the Navidrome playlists and tick at least one.", vm.Problem);
        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        vm.AllNavidromePlaylistsSelected = true;
        Assert.Equal("Choose at least one quality check.", vm.Problem);

        vm.ScanFolderMode = true;
        vm.ScanFolder = root;
        Assert.True(vm.UnreadableApplies);
        Assert.Null(vm.Problem);
    }

    [Fact]
    public async Task TestConnectionReportsSuccessAndFailure()
    {
        var vm = Model();
        SignIn(vm);

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Connected to http://192.168.1.195:30043/ as me.", vm.Status);
        Assert.Equal("sesame", server.LastConnection!.Password);

        server.Refuse = new NavidromeException("Navidrome refused ping: Wrong username or password (error 40)", 40);
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Couldn't connect to Navidrome: Navidrome refused ping: Wrong username or password (error 40)", vm.Status);
    }

    [Fact]
    public async Task LoadedPlaylistsShowTheirKindAndSelectAllTicksThem()
    {
        var vm = Model();
        SignIn(vm);

        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);

        Assert.Equal(["Mix", "Rock"], vm.NavidromePlaylists.Select(p => p.Name));
        Assert.Equal("1 song · smart · read-only · owned by bob", vm.NavidromePlaylists[0].Details);
        Assert.Equal("4 songs", vm.NavidromePlaylists[1].Details);
        Assert.Equal("Loaded 2 playlists.", vm.Status);
        Assert.False(vm.AllNavidromePlaylistsSelected);

        vm.NavidromePlaylists[0].IsSelected = true;
        Assert.Null(vm.AllNavidromePlaylistsSelected);
        Assert.Equal("1 of 2 playlists ticked.", vm.NavidromeSelectionText);

        vm.AllNavidromePlaylistsSelected = true;
        Assert.All(vm.NavidromePlaylists, p => Assert.True(p.IsSelected));
        Assert.True(vm.AllNavidromePlaylistsSelected);
    }

    [Fact]
    public async Task ScanFlagsSongsCountsMissingOnesAndNamesPlaylists()
    {
        var vm = Model();
        SignIn(vm);
        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        vm.AllNavidromePlaylistsSelected = true;
        vm.FindBetterCopies = false;
        vm.WriteCsv = true;
        vm.TickCsvColumns(CsvColumns.FullPath | CsvColumns.Reasons | CsvColumns.Playlists | CsvColumns.BetterCopy);

        await vm.ScanCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Results);
        Assert.Equal("/music/low.mp3", row.Info.Path);
        Assert.Equal("low", row.Navidrome!.SongId);
        Assert.StartsWith("Done: 2 songs checked in ", vm.Status);
        Assert.Contains("· 1 flagged · 2 songs the server can't find (Rock 2).", vm.Status);
        Assert.DoesNotContain("unreadable", vm.Status);
        Assert.Equal(0, server.Searches);
        var csv = Directory.GetFiles(Path.Combine(root, "out"), "*.csv").Single();
        // No better-copy search, so no Better Copy columns.
        Assert.Equal(["Full Path,Reasons,Playlists", "/music/low.mp3,128 kbps < 256 kbps,Mix; Rock"], File.ReadAllLines(csv));
    }

    [Fact]
    public async Task ScanFindsBetterCopiesInTheLibrary()
    {
        var vm = Model();
        server.Library.Add(new("low-flac", Title: "low", Artist: "Artist", Album: "Deluxe", Path: "/music/low.flac", Suffix: "flac",
            BitRate: 900, SamplingRate: 44100, BitDepth: 16));
        SignIn(vm);
        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        vm.AllNavidromePlaylistsSelected = true;
        vm.WriteCsv = true;
        vm.TickCsvColumns(CsvColumns.FullPath | CsvColumns.BetterCopy);

        Assert.True(vm.FindBetterCopies); // on by default
        await vm.ScanCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Results);
        Assert.Equal("low-flac", row.BetterCopy!.SongId);
        Assert.Equal("FLAC 16-bit 44.1 kHz · Deluxe", row.BetterCopyText);
        Assert.Contains("· 1 flagged · 1 with a better copy on the server · 2 songs", vm.Status);
        var csv = Directory.GetFiles(Path.Combine(root, "out"), "*.csv").Single();
        Assert.Equal(["Full Path,Better Copy,Better Copy Path", "/music/low.mp3,FLAC 16-bit 44.1 kHz · Deluxe,/music/low.flac"],
            File.ReadAllLines(csv));
    }

    [Fact]
    public void BetterCopyColumnAppliesOnlyToNavidromeScansThatLook()
    {
        var vm = Model();
        vm.CsvBetterCopy = true;
        Assert.True(vm.CsvBetterCopyShown);

        vm.FindBetterCopies = false;
        Assert.False(vm.BetterCopiesApply);
        Assert.False(vm.CsvBetterCopyShown);
        Assert.True(vm.CsvBetterCopy);

        vm.FindBetterCopies = true;
        vm.ScanFolderMode = true;
        Assert.False(vm.CsvBetterCopyShown);

        vm.ScanFolder = root;
        vm.WriteCsv = true;
        vm.TickCsvColumns(CsvColumns.BetterCopy);
        Assert.Equal("Choose at least one CSV column.", vm.Problem);
    }

    [Fact]
    public async Task AWrongPasswordFailsTheScanWithTheServersReason()
    {
        var vm = Model();
        SignIn(vm);
        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        vm.AllNavidromePlaylistsSelected = true;
        server.Refuse = new NavidromeException("Navidrome refused getPlaylists: Wrong username or password (error 40)", 40);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("Scan failed: Navidrome refused getPlaylists: Wrong username or password (error 40)", vm.Status);
    }

    [Fact]
    public async Task ChoicesAndTheEncryptedPasswordAreSavedAndRestored()
    {
        var vm = Model();
        SignIn(vm);
        await vm.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        vm.NavidromePlaylists.Single(p => p.Name == "Rock").IsSelected = true;
        vm.SaveSettings();

        Assert.DoesNotContain("sesame", File.ReadAllText(Store().Path));
        var restored = new MainViewModel(Store());

        Assert.True(restored.ScanNavidrome);
        Assert.Equal("http://192.168.1.195:30043", restored.NavidromeUrl);
        Assert.Equal("me", restored.NavidromeUsername);
        Assert.Equal("sesame", restored.NavidromePassword);
        Assert.True(restored.RememberPassword);
        Assert.Equal(["p1"], restored.SelectedNavidromeIds);
        // The saved choice is enough to scan, before the playlists are loaded again.
        Assert.Null(restored.Problem);
        Assert.Equal("1 playlist chosen last time. Press Load playlists to see or change them.", restored.NavidromeSelectionText);

        // Loading again keeps the tick.
        restored.CreateNavidromeClient = _ => server;
        await restored.LoadNavidromePlaylistsCommand.ExecuteAsync(null);
        Assert.Equal(["p1"], restored.SelectedNavidromeIds);
    }

    [Fact]
    public void APasswordNotRememberedIsNotSaved()
    {
        var vm = Model();
        SignIn(vm);
        vm.RememberPassword = false;
        vm.SaveSettings();

        var restored = new MainViewModel(Store());

        Assert.Equal("", restored.NavidromePassword);
        Assert.False(restored.RememberPassword);
        Assert.Null(restored.ToSettings().Navidrome.ProtectedPassword);
    }

    [Theory]
    [InlineData("http://192.168.1.195:30043", false)]
    [InlineData("https://music.example.com", false)]
    [InlineData("http://music.example.com", true)]
    public void PlainHttpOffTheLanIsWarned(string url, bool warned)
    {
        var vm = Model();
        vm.NavidromeUrl = url;
        Assert.Equal(warned, vm.HasNavidromeWarning);
    }
}
