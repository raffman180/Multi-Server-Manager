using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Esm.App.Services;
using Esm.App.ViewModels;
using Esm.Core;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace Esm.App.Views;

public partial class MainWindow
{
    readonly ObservableCollection<ProfileEntry> _profiles = [];
    string _profilesFolder = "";
    DispatcherTimer? _profileTimer;
    Exception? _profileLoadError;
    bool _profilesReady;

    ProfileViewModel? ActiveProfile => (ProfileSelector.SelectedItem as ProfileEntry)?.ViewModel;
    internal bool ProfilesBusy => _profiles.Any(p => p.ViewModel?.Busy == true);
    internal bool ProfilesRunning => _profiles.Any(p => p.ViewModel?.HasRunningProcess == true);

    void LoadProfiles()
    {
        _profilesFolder = Path.GetDirectoryName(_vm.ConfigPath)!;
        _profiles.Add(new ProfileEntry(null));
        try
        {
            foreach (var profile in GameProfiles.Load(_profilesFolder))
                _profiles.Add(new ProfileEntry(CreateProfile(profile)));
        }
        catch (Exception ex) { _profileLoadError = ex; }

        ProfileSelector.ItemsSource = _profiles;
        _vm.ProfileSource = () => SelectableProfiles;
        _profilesReady = true;
        ProfileSelector.SelectedIndex = 0;
        _profileTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _profileTimer.Tick += (_, _) =>
        {
            var active = ActiveProfile;
            foreach (var item in _profiles)
                item.ViewModel?.Tick(ReferenceEquals(item.ViewModel, active));
        };
        _profileTimer.Start();
        Loc.I.Changed += UpdateProfileLanguage;
        Closed += (_, _) =>
        {
            Loc.I.Changed -= UpdateProfileLanguage;
            _profileTimer.Stop();
            foreach (var item in _profiles) item.ViewModel?.Dispose();
        };
    }

    ProfileViewModel CreateProfile(GameProfile profile) =>
        new(profile, _profilesFolder, CommitProfile, () => _vm.SteamCmdPath, this);

    void CommitProfile(GameProfile profile) => GameProfiles.Save(_profilesFolder,
        _profiles.Where(e => e.ViewModel is not null).Select(e => e.ViewModel!.Profile).Select(p => p.Id == profile.Id ? profile : p));

    void UpdateProfileLanguage()
    {
        foreach (var item in _profiles) item.ViewModel?.UpdateLanguage();
    }

    void ProfileSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_profilesReady) return;
        var active = ActiveProfile;
        LegacyPages.Visibility = LegacySaveBar.Visibility = Rail.Visibility = active is null ? Visibility.Visible : Visibility.Collapsed;
        ProfileRail.Visibility = ProfileSurface.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        ProfileRail.DataContext = ProfileSurface.DataContext = active;
        active?.Tick(showMetrics: true);
    }

    internal IReadOnlyList<ProfileViewModel> SelectableProfiles => _profiles.Select(e => e.ViewModel).OfType<ProfileViewModel>().ToArray();

    internal void ShowProfile(ProfileViewModel profile) =>
        ProfileSelector.SelectedItem = _profiles.First(e => e.ViewModel == profile);

    internal void SelectLegacyProfile() => ProfileSelector.SelectedIndex = 0;

    void SaveSelected()
    {
        if (ActiveProfile is { } active) active.SaveCurrent();
        else _vm.SaveCommand.Execute(null);
    }

    async void AddProfile(object sender, RoutedEventArgs args)
    {
        if (_profileLoadError is { } error)
        {
            await InfoAsync(Loc.T("Profile konnten nicht gelesen werden", "Could not read profiles"), error.Message);
            return;
        }
        var games = new GameChoice[]
        {
            new(ProfileGame.Dragonwilds, GameProfiles.Definition(ProfileGame.Dragonwilds).Name),
            new(ProfileGame.ConanExiles, "Conan Exiles (Enhanced)", "Enhanced"),
            new(ProfileGame.ConanExiles, "Conan Exiles (Legacy)", "Legacy"),
            new(ProfileGame.MinecraftJava, "Minecraft Java (Vanilla)", MinecraftType: "Vanilla"),
            new(ProfileGame.MinecraftJava, Loc.T("Minecraft Java (Paper · Plugins)", "Minecraft Java (Paper · plugins)"), MinecraftType: "Paper"),
            new(ProfileGame.MinecraftJava, "Minecraft Java (Fabric · Mods)", MinecraftType: "Fabric"),
            new(ProfileGame.MinecraftJava, "Minecraft Java (NeoForge · Mods)", MinecraftType: "NeoForge"),
            new(ProfileGame.MinecraftJava, "Minecraft Java (Forge · Mods)", MinecraftType: "Forge"),
            new(ProfileGame.Soulmask, GameProfiles.Definition(ProfileGame.Soulmask).Name),
            new(ProfileGame.Custom, Loc.T("Eigener Server", "Custom server")),
        };
        var choices = new System.Windows.Controls.ComboBox { ItemsSource = games, SelectedIndex = 0, DisplayMemberPath = "Label", MinWidth = 340 };
        System.Windows.Automation.AutomationProperties.SetName(choices, Loc.T("Spiel", "Game"));
        var content = new StackPanel();
        content.Children.Add(choices);
        content.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = Loc.T(@"Der Manager legt neue Server im Unterordner „servers“ an.", @"The manager creates new servers in the “servers” subfolder."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
        });
        var dialog = NewDialog(Loc.T("Serverprofil hinzufügen", "Add server profile"), content);
        dialog.PrimaryButtonText = Loc.T("Neu installieren", "Install new server");
        dialog.SecondaryButtonText = Loc.T("Vorhandenen Ordner wählen", "Use existing folder");
        dialog.CloseButtonText = Loc.T("Abbrechen", "Cancel");
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None || choices.SelectedItem is not GameChoice selected) return;
        try
        {
            var name = selected.Game switch
            {
                ProfileGame.Dragonwilds => "Dragonwilds",
                ProfileGame.MinecraftJava => selected.MinecraftType is null or "Vanilla" ? "Minecraft" : $"Minecraft {selected.MinecraftType}",
                _ => selected.Label,
            };
            var existing = SelectableProfiles.Select(p => p.Profile.Folder).Append(_vm.InstallDir).ToArray();
            GameProfile profile;
            if (result == ContentDialogResult.Primary)
            {
                profile = ProfileProvisioning.Create(_profilesFolder, selected.Game, name, existing);
            }
            else
            {
                var folderDialog = new OpenFolderDialog { Title = Loc.T("Ordner für dieses Serverprofil wählen", "Choose the folder for this server profile") };
                if (folderDialog.ShowDialog(this) != true) return;
                var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderDialog.FolderName));
                if (existing.Any(path => !string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), folder, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(Loc.T("Der Ordner gehört bereits zu einem Serverprofil.",
                        "The folder already belongs to a server profile."));

                profile = GameProfiles.WithDetectedMinecraftLauncher(new GameProfile { Game = selected.Game, Name = name, Folder = folder });
            }

            if (selected.ConanEdition is { } edition) profile.Startup["Edition"] = edition;
            if (selected.MinecraftType is { } type && (result == ContentDialogResult.Primary || type != "Vanilla")) profile.ServerType = type;
            GameProfiles.Save(_profilesFolder, SelectableProfiles.Select(p => p.Profile).Append(profile));
            var vm = CreateProfile(profile);
            vm.Page = "settings";
            var entry = new ProfileEntry(vm);
            _profiles.Add(entry);
            ProfileSelector.SelectedItem = entry;
            if (profile.InstallPending) await vm.InstallCommand.ExecuteAsync(null);
        }
        catch (Exception ex) { await InfoAsync(Loc.T("Profil konnte nicht hinzugefügt werden", "Could not add profile"), ex.Message); }
    }

    async void RemoveProfile(object sender, RoutedEventArgs args)
    {
        if (ActiveProfile is not { CanEdit: true } profile) return;
        if (!await ConfirmAsync(Loc.T("Profil entfernen", "Remove profile"),
            Loc.T($"„{profile.Name}“ aus der Serverauswahl entfernen? Spielstände und Dateien bleiben auf der Festplatte.",
                $"Remove “{profile.Name}” from the server list? Its saves and files stay on disk."),
            Loc.T("Entfernen", "Remove"), Loc.T("Abbrechen", "Cancel"), danger: true)) return;
        if (!profile.CanEdit || profile.HasRunningProcess) return;
        try
        {
            GameProfiles.Save(_profilesFolder, SelectableProfiles.Where(vm => vm != profile).Select(vm => vm.Profile));
            var entry = _profiles.First(e => e.ViewModel == profile);
            ProfileSelector.SelectedIndex = 0;
            _profiles.Remove(entry);
            profile.Dispose();
        }
        catch (Exception ex) { profile.ReportError(ex); }
    }

    internal async Task<bool> StopAdditionalOnExit()
    {
        if (ProfilesBusy)
        {
            await InfoAsync(Loc.T("Serverprofil beschäftigt", "Server profile busy"),
                Loc.T("Warte, bis die laufende Aktion abgeschlossen ist.", "Wait for the current action to finish."));
            return false;
        }
        if (!ProfilesRunning) return true;
        if (!await ConfirmAsync(Loc.T("Manager beenden", "Exit manager"),
            Loc.T("Die zusätzlich gestarteten Server werden vor dem Beenden gestoppt.",
                "Additional servers started in this manager are stopped before exiting."),
            Loc.T("Server stoppen", "Stop servers"), Loc.T("Abbrechen", "Cancel"))) return false;
        foreach (var profile in SelectableProfiles.Where(p => p.HasRunningProcess))
        {
            ShowProfile(profile);   // the stop may wait for a save; show its progress and the skip button
            await profile.StopOnExitAsync();
            if (profile.HasRunningProcess)
            {
                ShowProfile(profile);
                return false;
            }
        }
        return true;
    }

    sealed record GameChoice(ProfileGame Game, string Label, string? ConanEdition = null, string? MinecraftType = null);

    sealed class ProfileEntry : System.ComponentModel.INotifyPropertyChanged
    {
        internal ProfileEntry(ProfileViewModel? vm)
        {
            ViewModel = vm;
            if (vm is not null) vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ProfileViewModel.Name) or nameof(ProfileViewModel.Running) or nameof(ProfileViewModel.Installing))
                    PropertyChanged?.Invoke(this, new(nameof(Label)));
            };
        }
        public string Label => ViewModel is { } vm ? (vm.Installing ? "↓ " + vm.Name : vm.Running ? "● " + vm.Name : vm.Name) : "Enshrouded";
        public ProfileViewModel? ViewModel { get; }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }
}
