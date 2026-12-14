using System.Windows;
using System.Windows.Controls;
using Esm.App.Services;
using Esm.App.ViewModels;
using Esm.Core;
using Microsoft.Win32;

namespace Esm.App.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage() => InitializeComponent();

    MainViewModel Vm => (MainViewModel)DataContext;

    static string? StartDir(string path)
    {
        try
        {
            var d = File.Exists(path) ? Path.GetDirectoryName(path) : path;
            return !string.IsNullOrWhiteSpace(d) && Directory.Exists(d) ? d : null;
        }
        catch { return null; }
    }

    void BrowseSteamCmd(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "steamcmd.exe|steamcmd.exe", FileName = "steamcmd.exe", InitialDirectory = StartDir(Vm.SteamCmdPath) };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) Vm.SteamCmdPath = dlg.FileName;
    }

    void BrowseInstallDir(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Server-Ordner wählen", "Choose the server folder"), InitialDirectory = StartDir(Vm.InstallDir) };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Vm.InstallDir = dlg.FolderName;
        var exe = Path.Combine(dlg.FolderName, GameData.ServerExeName);
        if (File.Exists(exe)) Vm.ServerExePath = exe;
    }

    void BrowseExe(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = $"{GameData.ServerExeName}|{GameData.ServerExeName}", FileName = GameData.ServerExeName, InitialDirectory = StartDir(Vm.ServerExePath) };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Vm.ServerExePath = dlg.FileName;
        if (string.IsNullOrWhiteSpace(Vm.InstallDir)) Vm.InstallDir = Path.GetDirectoryName(dlg.FileName)!;
    }
}
