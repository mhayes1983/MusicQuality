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

    protected override void OnClosing(CancelEventArgs e)
    {
        viewModel.ScanCancelCommand.Execute(null);
        viewModel.SaveSettings();
        base.OnClosing(e);
    }
}
