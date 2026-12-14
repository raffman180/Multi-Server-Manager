using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Esm.App.Services;
using Esm.App.ViewModels;
using Esm.Core;
using Microsoft.Win32;

namespace Esm.App.Views;

public partial class ProfilePage : UserControl
{
    public ProfilePage() => InitializeComponent();

    ProfileViewModel Vm => (ProfileViewModel)DataContext;

    void LoadSecret(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is PasswordBox box) box.Password = (args.NewValue as GameFieldView)?.Value ?? "";
    }

    void UpdateSecret(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox { DataContext: GameFieldView field } box) field.Value = box.Password;
    }

    void BrowseExecutable(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "Windows (*.exe)|*.exe", InitialDirectory = Vm.Draft.Folder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Vm.Draft = Vm.Draft with { Executable = dialog.FileName };
    }

    void BrowseJava(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "Java (java.exe)|java.exe", FileName = "java.exe" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Vm.Draft = Vm.Draft with { Java = dialog.FileName };
    }

    async void AddModFiles(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog
        {
            Filter = Vm.IsConan ? "Conan Exiles (*.pak)|*.pak" : "Minecraft (*.jar)|*.jar",
            Multiselect = true,
            Title = Loc.T("Mod-Dateien hinzufügen", "Add mod files"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Vm.AddModFiles(dialog.FileNames);
    }

    void WorkshopKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        if (sender is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (Vm.AddWorkshopCommand.CanExecute(null)) Vm.AddWorkshopCommand.Execute(null);
    }

    void ModSearchKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        if (sender is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (Vm.SearchModsCommand.CanExecute(null)) Vm.SearchModsCommand.Execute(null);
    }

    void BrowseJar(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "Minecraft (*.jar;*.txt)|*.jar;*.txt", InitialDirectory = Vm.Draft.Folder };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var relative = Path.GetRelativePath(Vm.Draft.Folder, dialog.FileName);
            _ = GameProfiles.LocalPath(Vm.Draft.Folder, relative);
            Vm.Draft = Vm.Draft with { Jar = relative, UseJavaArgsFile = Path.GetExtension(relative).Equals(".txt", StringComparison.OrdinalIgnoreCase) };
        }
        catch (Exception ex) { Vm.ReportError(ex); }
    }

    async void ImportWorld(object sender, RoutedEventArgs args)
    {
        var client = ProfileViewModel.ClientSaveFolder;
        var dialog = new OpenFileDialog
        {
            Filter = "Dragonwilds (*.sav)|*.sav",
            InitialDirectory = Directory.Exists(client) ? client : Vm.Draft.Folder,
            Title = Loc.T("Welt importieren", "Import world"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Vm.ImportWorld(dialog.FileName);
    }

    void ConsoleKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        SendCommand(sender, args);
    }

    void SendCommand(object sender, RoutedEventArgs args)
    {
        if (!Vm.CanStop) return;
        Vm.SendCommand.Execute(ConsoleInput.Text);
        ConsoleInput.Clear();
    }

    void ScrollLog(object sender, TextChangedEventArgs args) => ((TextBox)sender).ScrollToEnd();
}
