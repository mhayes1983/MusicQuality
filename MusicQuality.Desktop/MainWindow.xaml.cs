using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using MusicQuality.Core;

namespace MusicQuality.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel = new(new SettingsStore(SettingsStore.DefaultPath));

    public MainWindow()
    {
        InitializeComponent();
        viewModel.PickFolder = PickFolder;
        DataContext = viewModel;
    }

    private string? PickFolder(string start)
    {
        var dialog = new OpenFolderDialog();
        if (Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private bool closingAfterScan;

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (viewModel.IsScanning)
        {
            // Keep the window open until the cancelled scan has written its partial list, then close for real.
            e.Cancel = true;
            if (closingAfterScan) return;
            closingAfterScan = true;
            try { await viewModel.StopScanAsync(); }
            catch (Exception) { /* The scan shows its own errors; closing must still happen. */ }
            Close();
            return;
        }

        viewModel.SaveSettings();
        base.OnClosing(e);
    }
}
