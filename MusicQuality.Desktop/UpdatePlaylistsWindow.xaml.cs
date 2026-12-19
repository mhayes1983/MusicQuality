using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace MusicQuality.Desktop;

/// <summary>Shows <see cref="UpdatePlaylistsViewModel"/>: answers its confirmations and backup picker, and checks the playlists on opening.</summary>
public partial class UpdatePlaylistsWindow : Window
{
    private readonly UpdatePlaylistsViewModel viewModel;

    public UpdatePlaylistsWindow(UpdatePlaylistsViewModel viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        viewModel.Confirm = message =>
            MessageBox.Show(this, message, "Update playlists", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        viewModel.PickBackup = PickBackup;
        DataContext = viewModel;
        Loaded += async (_, _) =>
        {
            if (viewModel.CheckCommand.CanExecute(null)) await viewModel.CheckCommand.ExecuteAsync(null);
        };
    }

    private string? PickBackup(string start)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore playlists from a backup",
            Filter = "MusicQuality playlist backups (playlists-*.json)|playlists-*.json|JSON files (*.json)|*.json",
        };
        if (Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnOpenBackups(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(viewModel.BackupFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{viewModel.BackupFolder}\"") { UseShellExecute = true });
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>Stays open while playlists are being changed, so the result is always seen.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (viewModel.IsBusy) e.Cancel = true;
        base.OnClosing(e);
    }
}
