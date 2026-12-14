using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Esm.App.Services;
using Esm.App.ViewModels;

namespace Esm.App.Views;

public partial class HelpPage : UserControl
{
    public HelpPage()
    {
        InitializeComponent();
        Fill();
        Loc.I.Changed += Fill;
    }

    void Fill() => SectionList.ItemsSource = HelpText.Sections(Loc.I.German);

    MainViewModel Vm => (MainViewModel)DataContext;

    void OpenConfigFolder(object sender, RoutedEventArgs e) =>
        Open("explorer.exe", $"/select,\"{Vm.ConfigPath}\"");

    void OpenServerLog(object sender, RoutedEventArgs e)
    {
        var log = Vm.S.LogFilePath;
        if (File.Exists(log)) Open(log, null);
        else Vm.AddConsole(Esm.Core.LogKind.Warning, Loc.T("Noch kein Server-Log vorhanden.", "No server log yet."));
    }

    static void Open(string file, string? args)
    {
        try { Process.Start(new ProcessStartInfo(file, args ?? "") { UseShellExecute = true }); }
        catch { /* nothing to open */ }
    }
}
