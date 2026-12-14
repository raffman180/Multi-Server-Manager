using CommunityToolkit.Mvvm.ComponentModel;
using Esm.App.Services;
using Esm.Core;

namespace Esm.App.ViewModels;

/// <summary>Who plays on this profile's server: from the Unreal log (Dragonwilds, Conan) or by asking the server (Soulmask, Minecraft).</summary>
public sealed partial class ProfileViewModel
{
    static readonly TimeSpan PlayerQueryInterval = TimeSpan.FromSeconds(10);

    readonly UnrealPlayerLog _playerLog = new();
    readonly Dictionary<string, DateTime> _firstSeen = new(StringComparer.Ordinal);
    PlayerSnapshot? _players;
    DateTime _nextPlayerQuery;
    bool _queryingPlayers;
    int _playerGeneration;

    [ObservableProperty] string _playersText = "—";
    [ObservableProperty] string _playerNames = "";

    PlayerSource PlayerSource => ProfilePlayers.SourceFor(Profile.Game);

    public bool ShowsPlayers => PlayerSource != PlayerSource.None;

    /// <summary>Null while the server is off or has not answered yet.</summary>
    internal PlayerSnapshot? Players => Running ? _players : null;

    void FeedPlayerLog(string line)
    {
        if (PlayerSource == PlayerSource.UnrealLog) _playerLog.Feed(line);
    }

    /// <summary>Forget everyone: a new server process starts with nobody on it.</summary>
    void ResetPlayers()
    {
        _playerGeneration++;
        _playerLog.Reset();
        _firstSeen.Clear();
        _players = null;
        _nextPlayerQuery = DateTime.MinValue;
        ShowPlayers();
    }

    /// <summary>After taking over a running server: read its whole log once to learn who is already on it.</summary>
    void RebuildPlayersAfterAdopt()
    {
        ResetPlayers();
        if (PlayerSource == PlayerSource.UnrealLog && Profile.Definition.LogPath is { } log)
            _playerLog.Rebuild(GameProfiles.LocalPath(Profile.Folder, log));
    }

    void UpdatePlayers(DateTime now)
    {
        if (!Running)
        {
            if (_players is not null || PlayersText != "—") ResetPlayers();
            return;
        }
        switch (PlayerSource)
        {
            case PlayerSource.UnrealLog:
                _players = _playerLog.Snapshot(ProfilePlayers.ConfiguredMax(Profile));
                break;
            case PlayerSource.SteamQuery or PlayerSource.MinecraftPing when !_queryingPlayers && now >= _nextPlayerQuery:
                _ = QueryPlayersAsync(now);
                break;
        }
        ShowPlayers();
    }

    async Task QueryPlayersAsync(DateTime now)
    {
        _queryingPlayers = true;
        _nextPlayerQuery = now + PlayerQueryInterval;
        var generation = _playerGeneration;
        var profile = Profile;
        var seen = new Dictionary<string, DateTime>(_firstSeen, StringComparer.Ordinal);
        try
        {
            var snapshot = await Task.Run(() => ProfilePlayers.Query(profile, name => seen.TryGetValue(name, out var t) ? t : DateTime.Now));
            if (generation != _playerGeneration || !Running) return;
            if (snapshot is null) return;   // still starting, or no answer this time: keep the last known state
            _firstSeen.Clear();
            foreach (var p in snapshot.Known) _firstSeen[p.Name] = p.Since;
            _players = snapshot;
            ShowPlayers();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { _queryingPlayers = false; }
    }

    void ShowPlayers()
    {
        if (!Running || !ShowsPlayers)
        {
            PlayersText = "—";
            PlayerNames = "";
            return;
        }
        if (_players is not { } p)
        {
            PlayersText = Loc.T("wird ermittelt …", "checking …");
            PlayerNames = "";
            return;
        }
        PlayersText = p.Max is { } max ? $"{p.Count} / {max}" : p.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var names = p.Known.Select(k => string.IsNullOrWhiteSpace(k.Name) ? Loc.T("Unbekannt", "Unknown") : k.Name).ToList();
        var hidden = p.Count - names.Count;
        if (hidden > 0) names.Add(Loc.T($"+{hidden} weitere", $"+{hidden} more"));
        PlayerNames = string.Join(", ", names);
    }
}
