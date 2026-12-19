using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicQuality.Core;

namespace MusicQuality.Desktop;

/// <summary>The window's state. All scanning and writing is done by Core; this only gathers choices and shows progress.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly SettingsStore store;
    private IReadOnlyList<string> lastOutputs = [];

    public MainViewModel(SettingsStore store)
    {
        this.store = store;
        Playlists.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Problem));
            ScanCommand.NotifyCanExecuteChanged();
            ClearPlaylistsCommand.NotifyCanExecuteChanged();
        };
        Apply(store.Load());
    }

    /// <summary>Shows a folder picker starting at the given folder; set by the window.</summary>
    public Func<string, string?> PickFolder { get; set; } = _ => null;

    /// <summary>Shows a multi-select .m3u/.m3u8 picker starting at the given folder; set by the window.</summary>
    public Func<string, IReadOnlyList<string>?> PickPlaylists { get; set; } = _ => null;

    /// <summary>The playlists to scan, in the order they were added.</summary>
    public ObservableCollection<string> Playlists { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanFolderMode), nameof(ScanPlaylists), nameof(ScanNavidrome), nameof(UnreadableApplies), nameof(NamesPlaylists), nameof(Problem))]
    [NotifyPropertyChangedFor(nameof(IncludeUnreadableShown), nameof(IncludeMissingShown), nameof(CsvPlaylistsShown), nameof(CsvBetterCopyShown), nameof(BetterCopiesApply))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(UpdatePlaylistsCommand))]
    private ScanMode scanMode;

    // One bool per radio button. Only a tick changes the mode: WPF unticks the old button too, in either order.
    public bool ScanFolderMode
    {
        get => ScanMode == ScanMode.Folder;
        set { if (value) ScanMode = ScanMode.Folder; }
    }

    public bool ScanPlaylists
    {
        get => ScanMode == ScanMode.Playlists;
        set
        {
            if (value) ScanMode = ScanMode.Playlists;
            else if (ScanMode == ScanMode.Playlists) ScanMode = ScanMode.Folder;
        }
    }

    public bool ScanNavidrome
    {
        get => ScanMode == ScanMode.Navidrome;
        set
        {
            if (value) ScanMode = ScanMode.Navidrome;
            else if (ScanMode == ScanMode.Navidrome) ScanMode = ScanMode.Folder;
        }
    }

    /// <summary>A Navidrome scan opens no files, so the unreadable and damaged check doesn't apply.</summary>
    public bool UnreadableApplies => ScanMode != ScanMode.Navidrome;

    /// <summary>Playlist and Navidrome scans name the playlists each song is in; a folder scan has none.</summary>
    public bool NamesPlaylists => ScanMode != ScanMode.Folder;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(IncludeMissingShown)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool includeMissing;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(CsvPlaylistsShown)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvPlaylists;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(CsvBetterCopyShown)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvBetterCopy;

    public static IReadOnlyList<int> BitrateChoices { get; } = [96, 128, 160, 192, 224, 256, 320];
    public static IReadOnlyList<int> SampleRateChoices { get; } = [22050, 32000, 44100, 48000, 96000];
    public static IReadOnlyList<int> BitDepthChoices { get; } = [16, 24];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string scanFolder = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string outputFolder = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkBitrate;

    [ObservableProperty]
    private int bitrateKbps;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool flagAllLossy;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkSampleRate;

    [ObservableProperty]
    private int sampleRateHz;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkBitDepth;

    [ObservableProperty]
    private int bitDepth;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(IncludeUnreadableShown)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool includeUnreadable;

    // What the check boxes show. A check that doesn't apply to the chosen source is greyed out and shown unticked,
    // while the saved choice underneath is kept for the sources it does apply to.

    public bool IncludeUnreadableShown
    {
        get => UnreadableApplies && IncludeUnreadable;
        set { if (UnreadableApplies) IncludeUnreadable = value; }
    }

    public bool IncludeMissingShown
    {
        get => ScanPlaylists && IncludeMissing;
        set { if (ScanPlaylists) IncludeMissing = value; }
    }

    public bool CsvPlaylistsShown
    {
        get => NamesPlaylists && CsvPlaylists;
        set { if (NamesPlaylists) CsvPlaylists = value; }
    }

    public bool CsvBetterCopyShown
    {
        get => BetterCopiesApply && CsvBetterCopy;
        set { if (BetterCopiesApply) CsvBetterCopy = value; }
    }

    /// <summary>Looks in the Navidrome library for a better copy of each flagged song.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BetterCopiesApply), nameof(CsvBetterCopyShown), nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool findBetterCopies = true;

    /// <summary>Only a Navidrome scan that looks for better copies can fill the Better copy column.</summary>
    public bool BetterCopiesApply => ScanNavidrome && FindBetterCopies;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool writeCsv;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool writeM3u;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvArtist;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvSong;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvAlbum;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvFullPath;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvAudioDetails;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvReasons;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(M3uArtistSong))]
    private bool m3uFullPath = true;

    public bool M3uArtistSong
    {
        get => !M3uFullPath;
        set => M3uFullPath = !value;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle)), NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(OpenOutputFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand), nameof(LoadNavidromePlaylistsCommand), nameof(UpdatePlaylistsCommand))]
    private bool isScanning;

    public bool IsIdle => !IsScanning;

    [ObservableProperty]
    private bool isListing;

    [ObservableProperty]
    private int found;

    [ObservableProperty]
    private int scanned;

    [ObservableProperty]
    private string status = "Choose a folder and press Scan.";

    [ObservableProperty]
    private IReadOnlyList<ScanResult> results = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenOutputFolderCommand))]
    private bool hasOutput;

    private CsvColumns CsvColumns =>
        (CsvArtist ? CsvColumns.Artist : 0) | (CsvSong ? CsvColumns.Song : 0) | (CsvAlbum ? CsvColumns.Album : 0) |
        (CsvFullPath ? CsvColumns.FullPath : 0) | (CsvAudioDetails ? CsvColumns.AudioDetails : 0) | (CsvReasons ? CsvColumns.Reasons : 0) |
        (CsvPlaylists ? CsvColumns.Playlists : 0) | (CsvBetterCopy ? CsvColumns.BetterCopy : 0);

    /// <summary>
    /// The columns a scan in the current mode writes: a folder scan has no playlists to name, and only a Navidrome
    /// scan looking for better copies has any to show.
    /// </summary>
    private CsvColumns ColumnsToWrite
    {
        get
        {
            var columns = CsvColumns;
            if (!NamesPlaylists) columns &= ~CsvColumns.Playlists;
            if (!BetterCopiesApply) columns &= ~CsvColumns.BetterCopy;
            return columns;
        }
    }

    /// <summary>Why Scan is unavailable, or null when it's ready.</summary>
    public string? Problem
    {
        get
        {
            switch (ScanMode)
            {
                case ScanMode.Playlists:
                    if (Playlists.Count == 0) return "Add at least one playlist.";
                    break;
                case ScanMode.Navidrome:
                    if (ConnectionProblem is { } connection) return connection;
                    if (SelectedNavidromeIds.Count == 0)
                        return NavidromePlaylistsLoaded ? "Tick at least one Navidrome playlist." : "Load the Navidrome playlists and tick at least one.";
                    break;
                default:
                    if (string.IsNullOrWhiteSpace(ScanFolder)) return "Choose a folder to scan.";
                    if (!Directory.Exists(ScanFolder)) return "The folder to scan doesn't exist.";
                    break;
            }
            if (!CheckBitrate && !FlagAllLossy && !CheckSampleRate && !CheckBitDepth && !(UnreadableApplies && IncludeUnreadable)
                && !(ScanPlaylists && IncludeMissing))
            {
                return "Choose at least one quality check.";
            }
            if (!WriteCsv && !WriteM3u) return "Choose CSV, M3U or both.";
            if (WriteCsv && ColumnsToWrite == CsvColumns.None) return "Choose at least one CSV column.";
            if (string.IsNullOrWhiteSpace(OutputFolder)) return "Choose an output folder.";
            return null;
        }
    }

    public AppSettings ToSettings() => new()
    {
        ScanMode = ScanMode,
        ScanFolder = ScanFolder,
        Navidrome = new()
        {
            ServerUrl = NavidromeUrl.Trim(),
            Username = NavidromeUsername.Trim(),
            PlaylistIds = [.. SelectedNavidromeIds],
            RememberPassword = RememberPassword,
            FindBetterCopies = FindBetterCopies,
            ProtectedPassword = RememberPassword ? ProtectPassword(NavidromePassword) : null,
        },
        Playlists = [.. Playlists],
        IncludeMissing = IncludeMissing,
        OutputFolder = OutputFolder,
        CheckBitrate = CheckBitrate,
        BitrateKbps = BitrateKbps,
        FlagAllLossy = FlagAllLossy,
        CheckSampleRate = CheckSampleRate,
        SampleRateHz = SampleRateHz,
        CheckBitDepth = CheckBitDepth,
        BitDepth = BitDepth,
        IncludeUnreadable = IncludeUnreadable,
        Output = new()
        {
            WriteCsv = WriteCsv,
            WriteM3u = WriteM3u,
            CsvColumns = CsvColumns,
            M3uStyle = M3uFullPath ? M3uEntryStyle.FullPath : M3uEntryStyle.ArtistSong,
        },
    };

    public void SaveSettings()
    {
        try { store.Save(ToSettings()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Settings are a convenience; never block closing. */ }
    }

    private void Apply(AppSettings s)
    {
        ScanMode = Enum.IsDefined(s.ScanMode) ? s.ScanMode : ScanMode.Folder;
        ScanFolder = s.ScanFolder;
        NavidromeUrl = s.Navidrome.ServerUrl;
        NavidromeUsername = s.Navidrome.Username;
        RememberPassword = s.Navidrome.RememberPassword;
        FindBetterCopies = s.Navidrome.FindBetterCopies;
        NavidromePassword = s.Navidrome.RememberPassword ? PasswordProtector.Unprotect(s.Navidrome.ProtectedPassword) ?? "" : "";
        savedPlaylistIds = s.Navidrome.PlaylistIds;
        AddPlaylistPaths(s.Playlists);
        IncludeMissing = s.IncludeMissing;
        OutputFolder = string.IsNullOrWhiteSpace(s.OutputFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : s.OutputFolder;
        CheckBitrate = s.CheckBitrate;
        BitrateKbps = Pick(BitrateChoices, s.BitrateKbps, 256);
        FlagAllLossy = s.FlagAllLossy;
        CheckSampleRate = s.CheckSampleRate;
        SampleRateHz = Pick(SampleRateChoices, s.SampleRateHz, 44100);
        CheckBitDepth = s.CheckBitDepth;
        BitDepth = Pick(BitDepthChoices, s.BitDepth, 16);
        IncludeUnreadable = s.IncludeUnreadable;
        WriteCsv = s.Output.WriteCsv;
        WriteM3u = s.Output.WriteM3u;
        var columns = s.Output.CsvColumns == CsvColumns.None ? CsvColumns.Default : s.Output.CsvColumns;
        CsvArtist = columns.HasFlag(CsvColumns.Artist);
        CsvSong = columns.HasFlag(CsvColumns.Song);
        CsvAlbum = columns.HasFlag(CsvColumns.Album);
        CsvFullPath = columns.HasFlag(CsvColumns.FullPath);
        CsvAudioDetails = columns.HasFlag(CsvColumns.AudioDetails);
        CsvReasons = columns.HasFlag(CsvColumns.Reasons);
        CsvPlaylists = columns.HasFlag(CsvColumns.Playlists);
        CsvBetterCopy = columns.HasFlag(CsvColumns.BetterCopy);
        M3uFullPath = s.Output.M3uStyle == M3uEntryStyle.FullPath;
    }

    private static int Pick(IReadOnlyList<int> choices, int value, int fallback) => choices.Contains(value) ? value : fallback;

    /// <summary>The password encrypted for this Windows user, or null when there's none or DPAPI refuses (it's then just not remembered).</summary>
    private static string? ProtectPassword(string password)
    {
        if (password.Length == 0) return null;
        try { return PasswordProtector.Protect(password); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or PlatformNotSupportedException) { return null; }
    }

    // ---- Navidrome ----

    private static readonly HttpClient NavidromeHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Makes the client for a server; tests swap in a fake.</summary>
    public Func<NavidromeConnection, INavidromeClient> CreateNavidromeClient { get; set; } = c => new NavidromeClient(NavidromeHttp, c);

    /// <summary>The playlist IDs saved last time, used until the playlists are loaded and ticked here.</summary>
    private IReadOnlyList<string> savedPlaylistIds = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(NavidromeWarning), nameof(HasNavidromeWarning))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(TestConnectionCommand), nameof(LoadNavidromePlaylistsCommand), nameof(UpdatePlaylistsCommand))]
    private string navidromeUrl = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(TestConnectionCommand), nameof(LoadNavidromePlaylistsCommand), nameof(UpdatePlaylistsCommand))]
    private string navidromeUsername = "";

    /// <summary>Set by the window's password box, which can't be bound.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(TestConnectionCommand), nameof(LoadNavidromePlaylistsCommand), nameof(UpdatePlaylistsCommand))]
    private string navidromePassword = "";

    [ObservableProperty]
    private bool rememberPassword = true;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TestConnectionCommand), nameof(LoadNavidromePlaylistsCommand), nameof(UpdatePlaylistsCommand))]
    private bool isConnecting;

    /// <summary>The server's playlists, once loaded, with a tick for each one to scan.</summary>
    public ObservableCollection<NavidromePlaylistChoice> NavidromePlaylists { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem), nameof(NavidromeSelectionText))]
    private bool navidromePlaylistsLoaded;

    /// <summary>The IDs of the playlists to scan: those ticked once loaded, otherwise the ones saved last time.</summary>
    public IReadOnlyList<string> SelectedNavidromeIds => NavidromePlaylistsLoaded
        ? [.. NavidromePlaylists.Where(p => p.IsSelected).Select(p => p.Playlist.Id)]
        : savedPlaylistIds;

    /// <summary>Ticked when every playlist is, unticked when none is, and in between otherwise. Setting it ticks or unticks them all.</summary>
    public bool? AllNavidromePlaylistsSelected
    {
        get
        {
            var ticked = NavidromePlaylists.Count(p => p.IsSelected);
            return ticked == 0 ? false : ticked == NavidromePlaylists.Count ? true : null;
        }
        set
        {
            var tick = value ?? false;
            foreach (var playlist in NavidromePlaylists) playlist.IsSelected = tick;
        }
    }

    public string NavidromeSelectionText
    {
        get
        {
            if (!NavidromePlaylistsLoaded)
            {
                return savedPlaylistIds.Count == 0
                    ? "Press Load playlists to choose which to scan."
                    : $"{Plural(savedPlaylistIds.Count, "playlist")} chosen last time. Press Load playlists to see or change them.";
            }
            return $"{NavidromePlaylists.Count(p => p.IsSelected):N0} of {Plural(NavidromePlaylists.Count, "playlist")} ticked.";
        }
    }

    /// <summary>Why the server can't be reached with what's typed, or null when it can be tried.</summary>
    private string? ConnectionProblem
    {
        get
        {
            if (NavidromeAddress.Parse(NavidromeUrl, out var problem) is null) return problem;
            if (string.IsNullOrWhiteSpace(NavidromeUsername)) return "Enter your Navidrome username.";
            if (NavidromePassword.Length == 0) return "Enter your Navidrome password.";
            return null;
        }
    }

    /// <summary>A warning when the sign-in would cross the internet unencrypted; plain http on the local network is allowed.</summary>
    public string? NavidromeWarning => NavidromeAddress.Parse(NavidromeUrl, out _) is { } uri ? NavidromeAddress.Warning(uri) : null;

    public bool HasNavidromeWarning => NavidromeWarning is not null;

    private NavidromeConnection Connection() =>
        new(NavidromeAddress.Parse(NavidromeUrl, out var problem) ?? throw new InvalidOperationException(problem),
            NavidromeUsername.Trim(), NavidromePassword);

    private bool CanConnect() => !IsScanning && !IsConnecting && ConnectionProblem is null;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task TestConnectionAsync()
    {
        IsConnecting = true;
        Status = "Connecting to Navidrome…";
        try
        {
            var connection = Connection();
            await CreateNavidromeClient(connection).PingAsync();
            Status = $"Connected to {connection.ServerUrl} as {connection.Username}.";
        }
        catch (Exception ex)
        {
            Status = "Couldn't connect to Navidrome: " + ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task LoadNavidromePlaylistsAsync()
    {
        IsConnecting = true;
        Status = "Loading Navidrome playlists…";
        try
        {
            var connection = Connection();
            var keep = SelectedNavidromeIds.ToHashSet(StringComparer.Ordinal);
            var playlists = await CreateNavidromeClient(connection).GetPlaylistsAsync();

            foreach (var old in NavidromePlaylists) old.PropertyChanged -= OnNavidromeChoiceChanged;
            NavidromePlaylists.Clear();
            foreach (var playlist in playlists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var choice = new NavidromePlaylistChoice(playlist, connection.Username) { IsSelected = keep.Contains(playlist.Id) };
                choice.PropertyChanged += OnNavidromeChoiceChanged;
                NavidromePlaylists.Add(choice);
            }
            NavidromePlaylistsLoaded = true;
            OnNavidromeSelectionChanged();

            var gone = keep.Count(id => !playlists.Any(p => p.Id == id));
            Status = playlists.Count == 0
                ? "Navidrome has no playlists you can see."
                : $"Loaded {Plural(playlists.Count, "playlist")}." + (gone > 0 ? $" {Plural(gone, "playlist")} chosen before {(gone == 1 ? "is" : "are")} no longer on the server." : "");
        }
        catch (Exception ex)
        {
            Status = "Couldn't load the Navidrome playlists: " + ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private void OnNavidromeChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NavidromePlaylistChoice.IsSelected)) OnNavidromeSelectionChanged();
    }

    private void OnNavidromeSelectionChanged()
    {
        OnPropertyChanged(nameof(AllNavidromePlaylistsSelected));
        OnPropertyChanged(nameof(NavidromeSelectionText));
        OnPropertyChanged(nameof(Problem));
        ScanCommand.NotifyCanExecuteChanged();
    }

    private static string Plural(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";

    /// <summary>Where playlist backups go; tests point it at a temp folder.</summary>
    public string BackupFolder { get; set; } = PlaylistUpdater.DefaultBackupFolder;

    /// <summary>Shows the Update playlists window for the given state; set by the window.</summary>
    public Action<UpdatePlaylistsViewModel> ShowUpdatePlaylists { get; set; } = _ => { };

    /// <summary>The swaps the last scan's better copies make possible.</summary>
    public IReadOnlyList<PlaylistSwap> Swaps => PlaylistUpdater.PlanSwaps(Results);

    private bool CanUpdatePlaylists() => ScanNavidrome && CanConnect();

    /// <summary>Opens the Update playlists window with the last scan's swaps, and Restore from backup.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdatePlaylists))]
    private void UpdatePlaylists()
    {
        var connection = Connection();
        var server = connection.ServerUrl.ToString();
        var updater = new PlaylistUpdater(CreateNavidromeClient(connection), connection.Username, server);
        ShowUpdatePlaylists(new UpdatePlaylistsViewModel(updater, Swaps, BackupFolder, server));
    }

    [RelayCommand]
    private void BrowseScanFolder()
    {
        if (PickFolder(ScanFolder) is { } folder) ScanFolder = folder;
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        if (PickFolder(OutputFolder) is { } folder) OutputFolder = folder;
    }

    /// <summary>Where the pickers start: the folder of the last playlist added.</summary>
    private string PlaylistStartFolder => Playlists.Count > 0 ? Path.GetDirectoryName(Playlists[^1]) ?? "" : "";

    [RelayCommand]
    private void AddPlaylists()
    {
        if (PickPlaylists(PlaylistStartFolder) is { } files) AddPlaylistPaths(files);
    }

    [RelayCommand]
    private void AddPlaylistFolder()
    {
        if (PickFolder(PlaylistStartFolder) is not { } folder) return;
        try
        {
            var files = Directory.EnumerateFiles(folder)
                .Where(PlaylistReader.IsPlaylistFile)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var added = AddPlaylistPaths(files);
            Status = files.Count == 0
                ? $"No .m3u or .m3u8 playlists in {folder}."
                : $"Added {added:N0} playlist{(added == 1 ? "" : "s")} from {folder}" + (added < files.Count ? $" ({files.Count - added:N0} already listed)." : ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Couldn't open {folder}: {ex.Message}";
        }
    }

    /// <summary>Removes the playlists selected in the list; the window passes the list's selected items.</summary>
    [RelayCommand]
    private void RemovePlaylists(System.Collections.IList? selected)
    {
        if (selected is null) return;
        foreach (var path in selected.Cast<string>().ToList())
            Playlists.Remove(path);
    }

    private bool CanClearPlaylists() => Playlists.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearPlaylists))]
    private void ClearPlaylists() => Playlists.Clear();

    /// <summary>Adds the paths not already listed, and returns how many were added.</summary>
    private int AddPlaylistPaths(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || Playlists.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            Playlists.Add(path);
            added++;
        }
        return added;
    }

    private bool CanScan() => !IsScanning && Problem is null;

    [RelayCommand(CanExecute = nameof(CanScan), IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        IsScanning = true;
        HasOutput = false;
        Results = [];
        Found = Scanned = 0;
        IsListing = true;
        Status = ScanMode switch
        {
            ScanMode.Playlists => "Reading playlists…",
            ScanMode.Navidrome => "Reading Navidrome playlists…",
            _ => "Finding audio files…",
        };
        SaveSettings();
        var settings = ToSettings();
        var output = settings.Output with { CsvColumns = ColumnsToWrite };

        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                Found = p.Found;
                Scanned = p.Scanned;
                IsListing = !p.ListingDone;
                Status = settings.ScanMode switch
                {
                    ScanMode.Navidrome => p.ListingDone
                        ? $"Checked {p.Scanned:N0} of {p.Found:N0} songs" + (settings.Navidrome.FindBetterCopies ? ", looking for better copies" : "") +
                          $" · {p.Flagged:N0} flagged · {p.Missing:N0} the server can't find"
                        : $"Reading Navidrome playlists… {p.Found:N0} songs so far",
                    ScanMode.Playlists => p.ListingDone
                        ? $"Scanned {p.Scanned:N0} of {p.Found:N0} · {p.Flagged:N0} flagged · {p.Unreadable:N0} unreadable · {p.Missing:N0} not found"
                        : $"Reading playlists… {p.Found + p.Missing:N0} songs so far",
                    _ => p.ListingDone
                        ? $"Scanned {p.Scanned:N0} of {p.Found:N0} · {p.Flagged:N0} flagged · {p.Unreadable:N0} unreadable"
                        : $"Finding audio files… {p.Found:N0} so far",
                };
            });

            var scanner = new LibraryScanner(new TagLibAudioProbe());
            var summary = settings.ScanMode switch
            {
                ScanMode.Navidrome => await scanner.ScanNavidromeAsync(
                    CreateNavidromeClient(Connection()), settings.Navidrome.PlaylistIds, settings.ToCriteria(),
                    settings.Navidrome.FindBetterCopies, progress, cancellationToken),
                ScanMode.Playlists => await scanner.ScanPlaylistsAsync(settings.Playlists, settings.ToCriteria(), progress, cancellationToken),
                _ => await scanner.ScanAsync(settings.ScanFolder, settings.ToCriteria(), progress, cancellationToken),
            };
            Results = summary.Flagged;

            lastOutputs = await Task.Run(() => ReportExporter.Export(summary.Flagged, output, settings.OutputFolder, DateTime.Now));
            HasOutput = lastOutputs.Count > 0;

            var what = summary.Cancelled ? "Cancelled after" : "Done:";
            var saved = lastOutputs.Count == 0
                ? "Nothing flagged, so no files were saved."
                : $"Saved {string.Join(" and ", lastOutputs.Select(Path.GetFileName))}" + (summary.Cancelled ? " (partial list)." : ".");
            var elapsed = CsvReportWriter.FormatDuration(summary.Elapsed);
            var skipped = SkippedText(summary.SkippedFolders) + SkippedPlaylistsText(summary.SkippedPlaylists);
            Status = settings.ScanMode switch
            {
                ScanMode.Navidrome =>
                    $"{what} {summary.Scanned:N0} songs checked in {elapsed} · {summary.Flagged.Count:N0} flagged{BetterCopyText(summary, settings)}{ServerMissingText(summary)}. {saved}{skipped}",
                ScanMode.Playlists =>
                    $"{what} {summary.Scanned:N0} files scanned in {elapsed} · {summary.Flagged.Count:N0} flagged · " +
                    $"{summary.Unreadable:N0} unreadable · {summary.Missing:N0} not found on disk. {saved}{skipped}",
                _ =>
                    $"{what} {summary.Scanned:N0} files scanned in {elapsed} · {summary.Flagged.Count:N0} flagged · " +
                    $"{summary.Unreadable:N0} unreadable. {saved}{skipped}",
            };
        }
        catch (Exception ex)
        {
            Status = "Scan failed: " + ex.Message;
        }
        finally
        {
            IsListing = false;
            IsScanning = false;
        }
    }

    /// <summary>Names the folders the scan couldn't open, so their files aren't silently missing.</summary>
    private static string SkippedText(IReadOnlyList<string> skipped) => skipped.Count switch
    {
        0 => "",
        1 => $" Couldn't open 1 folder, so it was skipped: {skipped[0]}",
        _ => $" Couldn't open {skipped.Count:N0} folders, so they were skipped, including {skipped[0]}",
    };

    /// <summary>How many flagged songs have a better copy in the library, and how many searches failed.</summary>
    private static string BetterCopyText(ScanSummary summary, AppSettings settings)
    {
        if (!settings.Navidrome.FindBetterCopies || summary.Flagged.Count == 0) return "";
        var failed = summary.BetterCopySearchFailures > 0
            ? $" ({summary.BetterCopySearchFailures:N0} search{(summary.BetterCopySearchFailures == 1 ? "" : "es")} failed)"
            : "";
        return $" · {summary.BetterCopies:N0} with a better copy on the server{failed}";
    }

    /// <summary>
    /// Counts the songs Navidrome's playlists hold but the server can't find a file for. It leaves them out of what it
    /// returns, so they can't be listed, only counted, and the playlists with the most are named.
    /// </summary>
    private static string ServerMissingText(ScanSummary summary)
    {
        if (summary.Missing == 0) return "";
        var worst = summary.MissingByPlaylist.OrderByDescending(m => m.Missing).Take(3).Select(m => $"{m.Playlist} {m.Missing:N0}");
        var more = summary.MissingByPlaylist.Count > 3 ? ", …" : "";
        return $" · {Plural(summary.Missing, "song")} the server can't find ({string.Join(", ", worst)}{more})";
    }

    /// <summary>Names the playlists the scan couldn't read, so their songs aren't silently missing.</summary>
    private static string SkippedPlaylistsText(IReadOnlyList<string> skipped) => skipped.Count switch
    {
        0 => "",
        1 => $" Couldn't read 1 playlist, so it was skipped: {skipped[0]}",
        _ => $" Couldn't read {skipped.Count:N0} playlists, so they were skipped, including {skipped[0]}",
    };

    /// <summary>
    /// Cancels a running scan and completes once it has finished, including writing what it found.
    /// Never throws: the scan reports its own failures in <see cref="Status"/>.
    /// </summary>
    public Task StopScanAsync()
    {
        if (!IsScanning) return Task.CompletedTask;
        ScanCancelCommand.Execute(null);
        Status = "Cancelling and saving what was found…";
        return ScanCommand.ExecutionTask ?? Task.CompletedTask;
    }

    private bool CanOpenOutputFolder() => HasOutput && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanOpenOutputFolder))]
    private void OpenOutputFolder()
    {
        if (lastOutputs.Count == 0) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{lastOutputs[0]}\"") { UseShellExecute = true });
    }
}
