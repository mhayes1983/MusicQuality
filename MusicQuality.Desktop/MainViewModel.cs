using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScanFolderMode), nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool scanPlaylists;

    public bool ScanFolderMode
    {
        get => !ScanPlaylists;
        set => ScanPlaylists = !value;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool includeMissing;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvPlaylists;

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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool includeUnreadable;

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
        (CsvPlaylists ? CsvColumns.Playlists : 0);

    /// <summary>The columns a scan in the current mode writes: a folder scan has no playlists to name.</summary>
    private CsvColumns ColumnsToWrite => ScanPlaylists ? CsvColumns : CsvColumns & ~CsvColumns.Playlists;

    /// <summary>Why Scan is unavailable, or null when it's ready.</summary>
    public string? Problem
    {
        get
        {
            if (ScanPlaylists)
            {
                if (Playlists.Count == 0) return "Add at least one playlist.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(ScanFolder)) return "Choose a folder to scan.";
                if (!Directory.Exists(ScanFolder)) return "The folder to scan doesn't exist.";
            }
            if (!CheckBitrate && !FlagAllLossy && !CheckSampleRate && !CheckBitDepth && !IncludeUnreadable && !(ScanPlaylists && IncludeMissing))
                return "Choose at least one quality check.";
            if (!WriteCsv && !WriteM3u) return "Choose CSV, M3U or both.";
            if (WriteCsv && ColumnsToWrite == CsvColumns.None) return "Choose at least one CSV column.";
            if (string.IsNullOrWhiteSpace(OutputFolder)) return "Choose an output folder.";
            return null;
        }
    }

    public AppSettings ToSettings() => new()
    {
        ScanMode = ScanPlaylists ? ScanMode.Playlists : ScanMode.Folder,
        ScanFolder = ScanFolder,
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
        ScanPlaylists = s.ScanMode == ScanMode.Playlists;
        ScanFolder = s.ScanFolder;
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
        M3uFullPath = s.Output.M3uStyle == M3uEntryStyle.FullPath;
    }

    private static int Pick(IReadOnlyList<int> choices, int value, int fallback) => choices.Contains(value) ? value : fallback;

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
        Status = ScanPlaylists ? "Reading playlists…" : "Finding audio files…";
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
                var notFound = settings.ScanMode == ScanMode.Playlists ? $" · {p.Missing:N0} not found" : "";
                Status = p.ListingDone
                    ? $"Scanned {p.Scanned:N0} of {p.Found:N0} · {p.Flagged:N0} flagged · {p.Unreadable:N0} unreadable{notFound}"
                    : settings.ScanMode == ScanMode.Playlists
                        ? $"Reading playlists… {p.Found + p.Missing:N0} songs so far"
                        : $"Finding audio files… {p.Found:N0} so far";
            });

            var scanner = new LibraryScanner(new TagLibAudioProbe());
            var summary = settings.ScanMode == ScanMode.Playlists
                ? await scanner.ScanPlaylistsAsync(settings.Playlists, settings.ToCriteria(), progress, cancellationToken)
                : await scanner.ScanAsync(settings.ScanFolder, settings.ToCriteria(), progress, cancellationToken);
            Results = summary.Flagged;

            lastOutputs = await Task.Run(() => ReportExporter.Export(summary.Flagged, output, settings.OutputFolder, DateTime.Now));
            HasOutput = lastOutputs.Count > 0;

            var what = summary.Cancelled ? "Cancelled after" : "Done:";
            var saved = lastOutputs.Count == 0
                ? "Nothing flagged, so no files were saved."
                : $"Saved {string.Join(" and ", lastOutputs.Select(Path.GetFileName))}" + (summary.Cancelled ? " (partial list)." : ".");
            var notFound = settings.ScanMode == ScanMode.Playlists ? $" · {summary.Missing:N0} not found on disk" : "";
            Status = $"{what} {summary.Scanned:N0} files scanned in {CsvReportWriter.FormatDuration(summary.Elapsed)} · {summary.Flagged.Count:N0} flagged · " +
                     $"{summary.Unreadable:N0} unreadable{notFound}. {saved}" + SkippedText(summary.SkippedFolders) + SkippedPlaylistsText(summary.SkippedPlaylists);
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
