using System.Windows;
using System.Windows.Input;
using Esm.App.Services;
using Esm.App.ViewModels;
using Wpf.Ui.Controls;

namespace Esm.App.Views;

public partial class MainWindow : FluentWindow, IDialogs
{
    readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        vm.Dialogs = this;
        InitializeComponent();
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply((System.Windows.Media.Color)FindResource("EmberColor"), Wpf.Ui.Appearance.ApplicationTheme.Dark);
        LoadProfiles();
        InputBindings.Add(new KeyBinding(new CommunityToolkit.Mvvm.Input.RelayCommand(SaveSelected), Key.S, ModifierKeys.Control));
    }

    readonly List<ContentDialog> _open = [];

    ContentDialog NewDialog(string title, object content)
    {
        var d = new ContentDialog(DialogHost)
        {
            Title = title,
            Content = content is string text ? new System.Windows.Controls.TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 440, LineHeight = 21 } : content,
            DialogMaxWidth = 520,
        };
        _open.Add(d);
        d.Closed += (_, _) => _open.Remove(d);
        return d;
    }

    /// <summary>Closes open dialogs (check mode).</summary>
    internal void CloseDialogs()
    {
        foreach (var d in _open.ToList()) d.Hide();
    }

    public async Task<bool> ConfirmAsync(string title, string text, string yes, string no, bool danger = false)
    {
        var d = NewDialog(title, text);
        d.PrimaryButtonText = yes;
        d.CloseButtonText = no;
        d.PrimaryButtonAppearance = danger ? ControlAppearance.Danger : ControlAppearance.Primary;
        d.DefaultButton = danger ? ContentDialogButton.Close : ContentDialogButton.Primary;
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task InfoAsync(string title, string text)
    {
        var d = NewDialog(title, text);
        d.CloseButtonText = "OK";
        await d.ShowAsync();
    }

    public async Task<ExitChoice> AskExitAsync()
    {
        var d = NewDialog(Loc.T("Manager beenden", "Exit manager"),
            Loc.T("Der Server läuft noch. Ohne den Manager gibt es keinen Absturz-Neustart, keine Backups und keinen täglichen Neustart.\n\nBeim nächsten Öffnen übernimmt der Manager den laufenden Server wieder.",
                  "The server is still running. Without the manager there is no crash restart, no backups and no daily restart.\n\nWhen opened again, the manager takes the running server over."));
        d.PrimaryButtonText = Loc.T("Server stoppen und beenden", "Stop server and exit");
        d.SecondaryButtonText = Loc.T("Server weiterlaufen lassen", "Keep server running");
        d.CloseButtonText = Loc.T("Abbrechen", "Cancel");
        d.DefaultButton = ContentDialogButton.Close;
        return await d.ShowAsync() switch
        {
            ContentDialogResult.Primary => ExitChoice.StopServer,
            ContentDialogResult.Secondary => ExitChoice.KeepServer,
            _ => ExitChoice.Cancel,
        };
    }

    public void ShowBusy(string text)
    {
        BusyText.Text = text;
        BusyVeil.Visibility = Visibility.Visible;
    }
}
