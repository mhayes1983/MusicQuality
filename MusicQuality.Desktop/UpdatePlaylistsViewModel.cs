using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicQuality.Core;

namespace MusicQuality.Desktop;

/// <summary>One swap in the Update playlists window: tick it to have it made.</summary>
public sealed partial class SwapRow(PlaylistSwap swap) : ObservableObject
{
    public PlaylistSwap Swap { get; } = swap;

    public string Playlist => Swap.PlaylistName;
    public string Artist => Swap.Old.DisplayArtist;
    public string Song => Swap.Old.DisplaySong;
    public string Now => Core.BetterCopy.DescribeQuality(Swap.Old);
    public string BetterCopy => Swap.New.Description;
    public string BetterCopyPath => Swap.New.Info.Path;

    [ObservableProperty]
    private bool isSelected;

    /// <summary>False until the playlist is checked, and for good once it's blocked or already swapped.</summary>
    [ObservableProperty]
    private bool canChange;

    /// <summary>Why the row can't be changed, or what happened to it.</summary>
    [ObservableProperty]
    private string note = "Checking…";
}

/// <summary>
/// The Update playlists window: the swaps a Navidrome scan found, which playlists can take them, and Update and
/// Restore. Nothing changes on the server until the user confirms; every change is backed up first.
/// </summary>
public sealed partial class UpdatePlaylistsViewModel : ObservableObject
{
    private readonly PlaylistUpdater updater;
    private readonly string server;

    public UpdatePlaylistsViewModel(PlaylistUpdater updater, IReadOnlyList<PlaylistSwap> swaps, string backupFolder, string server)
    {
        this.updater = updater;
        this.server = server;
        BackupFolder = backupFolder;
        foreach (var swap in swaps)
        {
            var row = new SwapRow(swap);
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SwapRow.IsSelected)) OnSelectionChanged();
            };
            Rows.Add(row);
        }
        status = swaps.Count == 0
            ? "The last scan found no better copies to swap in. You can still restore playlists from a backup."
            : "Checking which playlists can be changed…";
    }

    /// <summary>Asks the user to confirm; the window shows a Yes/No box. Tests answer directly.</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>Shows a picker for a backup file, starting in the given folder.</summary>
    public Func<string, string?> PickBackup { get; set; } = _ => null;

    public string BackupFolder { get; }

    public ObservableCollection<SwapRow> Rows { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand), nameof(RestoreCommand), nameof(CheckCommand))]
    private bool isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private string status;

    public int SelectedCount => Rows.Count(r => r.IsSelected && r.CanChange);

    public string UpdateText => SelectedCount == 0 ? "Update playlists" : $"Swap {SelectedCount:N0} song{(SelectedCount == 1 ? "" : "s")}";

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(UpdateText));
        UpdateCommand.NotifyCanExecuteChanged();
    }

    private bool CanCheck() => !IsBusy && Rows.Count > 0;

    /// <summary>Asks the server which playlists can be changed, and ticks every swap in those.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsBusy = true;
        try
        {
            var checks = (await updater.CheckAsync(Rows.Select(r => r.Swap))).ToDictionary(c => c.PlaylistId);
            foreach (var row in Rows)
            {
                var check = checks[row.Swap.PlaylistId];
                row.CanChange = check.CanChange;
                row.IsSelected = check.CanChange;
                row.Note = check.Blocked ?? "Ready";
            }
            var blocked = checks.Values.Where(c => !c.CanChange).ToList();
            var ready = Rows.Count(r => r.CanChange);
            Status = $"{Plural(ready, "swap")} ready in {Plural(checks.Count - blocked.Count, "playlist")}."
                     + (blocked.Count == 0 ? "" : $" {Plural(blocked.Count, "playlist")} can't be changed; see the Note column.");
        }
        catch (Exception ex)
        {
            foreach (var row in Rows) row.Note = "Not checked";
            Status = "Couldn't check the playlists: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            OnSelectionChanged();
        }
    }

    private bool CanUpdate() => !IsBusy && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        var chosen = Rows.Where(r => r.IsSelected && r.CanChange).ToList();
        var playlists = chosen.Select(r => r.Swap.PlaylistId).Distinct().Count();
        if (!Confirm($"Swap {Plural(chosen.Count, "song")} in {Plural(playlists, "playlist")} on the Navidrome server?\n\n"
                     + $"Each playlist is backed up first, to {BackupFolder}, and can be put back with Restore from backup."))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var report = await updater.ApplyAsync(chosen.Select(r => r.Swap), BackupFolder, DateTime.Now);
            var outcomes = report.Playlists.ToDictionary(p => p.PlaylistId);
            foreach (var row in chosen)
            {
                if (!outcomes.TryGetValue(row.Swap.PlaylistId, out var outcome)) continue;
                row.Note = outcome.Changed ? "Swapped" : outcome.Problem!;
                row.IsSelected = false;
                row.CanChange = false; // done, or blocked: either way, check again with a new scan
            }

            var changed = report.Changed.ToList();
            var swapped = changed.Sum(p => p.Swapped);
            var failed = report.NotChanged.ToList();
            Status = (changed.Count == 0
                         ? "No playlist was changed."
                         : $"Swapped {Plural(swapped, "song")} in {Plural(changed.Count, "playlist")}.")
                     + (failed.Count == 0 ? "" : $" {Plural(failed.Count, "playlist")} not changed; see the Note column.")
                     + (report.BackupPath is null ? "" : $" Backup: {report.BackupPath}")
                     + (changed.Count == 0 ? "" : " Scan again to see the new state.");
        }
        catch (Exception ex)
        {
            Status = "Couldn't update the playlists: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            OnSelectionChanged();
        }
    }

    private bool CanRestore() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (PickBackup(BackupFolder) is not { } path) return;

        PlaylistBackup backup;
        try { backup = PlaylistBackup.Load(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = "Couldn't read the backup: " + ex.Message;
            return;
        }

        var names = string.Join(", ", backup.Playlists.Select(p => p.Name).Take(5)) + (backup.Playlists.Count > 5 ? ", …" : "");
        var otherServer = string.Equals(backup.Server, server, StringComparison.OrdinalIgnoreCase)
            ? ""
            : $"\n\nThis backup was made on {backup.Server}, not {server}.";
        if (!Confirm($"Put {Plural(backup.Playlists.Count, "playlist")} back as they were on {backup.Created:g}? ({names})\n\n"
                     + "Anything added to or removed from them since then will be undone." + otherServer))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var report = await updater.RestoreAsync(backup);
            var restored = report.Changed.ToList();
            var failed = report.NotChanged.ToList();
            Status = $"Restored {Plural(restored.Count, "playlist")} from {Path.GetFileName(path)}."
                     + string.Concat(failed.Select(f => $" {f.PlaylistName}: {f.Problem}"));
        }
        catch (Exception ex)
        {
            Status = "Couldn't restore the playlists: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Plural(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";
}
