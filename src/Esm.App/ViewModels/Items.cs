using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Esm.App.Services;
using Esm.Core;

namespace Esm.App.ViewModels;

public sealed record ConsoleLine(DateTime Time, LogKind Kind, string Text)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public bool IsServer => Kind == LogKind.Server;
}

/// <summary>One server tag (toggle).</summary>
public sealed partial class TagItem(string name, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty] private bool _isOn;

    partial void OnIsOnChanged(bool value) => changed();
}

/// <summary>One game rule from gameSettings, edited as text (numbers/minutes), bool or choice.</summary>
public sealed partial class RuleItem : ObservableObject
{
    readonly JsonObject _settings;
    readonly Action<RuleItem> _changed;
    bool _loading;

    public RuleItem(string key, JsonObject settings, Action<RuleItem> changed)
    {
        Key = key;
        _settings = settings;
        _changed = changed;
        Kind = GameRules.KindOf(key, settings[key]);
        Choices = GameData.EnumChoices.TryGetValue(key, out var c) ? c : [];
        Section = GameData.SettingLabels.TryGetValue(key, out var info) ? info.Section : "other";
        Reload();
    }

    public string Key { get; }
    public string Section { get; }
    public GameRules.Kind Kind { get; }
    public string[] Choices { get; }
    public bool IsBool => Kind == GameRules.Kind.Bool;
    public bool IsChoice => Kind == GameRules.Kind.Choice;
    public bool IsNumber => Kind is GameRules.Kind.Number or GameRules.Kind.Duration;

    public string Label => GameData.SettingLabels.TryGetValue(Key, out var i) ? i.Label.Get(Loc.I.German) : Key;

    public string RangeText =>
        GameData.Ranges.TryGetValue(Key, out var r) ? $"{GameRules.FormatNumber(r.Min)} – {GameRules.FormatNumber(r.Max)}" : "";

    public string DefaultText => GameRules.ToDisplay(Key, GameData.DefaultGameSettings()[Key]);

    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _boolValue;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string _deviation = "";
    [ObservableProperty] private bool _isChanged;

    public void Reload()
    {
        _loading = true;
        var v = _settings[Key];
        Text = GameRules.ToDisplay(Key, v);
        BoolValue = v is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;
        HasError = false;
        UpdateDeviation();
        _loading = false;
    }

    public void RefreshLanguage() => OnPropertyChanged(nameof(Label));

    public bool Matches(string filter) =>
        filter.Length == 0 || Label.Contains(filter, StringComparison.OrdinalIgnoreCase) || Key.Contains(filter, StringComparison.OrdinalIgnoreCase);

    void UpdateDeviation()
    {
        Deviation = GameRules.DeviationFromDefault(Key, _settings[Key]);
        var def = GameData.DefaultGameSettings()[Key];
        IsChanged = !JsonNode.DeepEquals(Normalize(_settings[Key]), Normalize(def));
    }

    static JsonNode? Normalize(JsonNode? n) =>
        JsonFiles.GetNumber(n) is { } d ? JsonValue.Create(d) : n?.DeepClone();

    partial void OnTextChanged(string value)
    {
        if (_loading || Kind == GameRules.Kind.Bool) return;
        if (GameRules.TryParse(Key, value, Kind, out var node))
        {
            HasError = false;
            _settings[Key] = node;
            UpdateDeviation();
            _changed(this);
        }
        else HasError = true;
    }

    partial void OnBoolValueChanged(bool value)
    {
        if (_loading || Kind != GameRules.Kind.Bool) return;
        _settings[Key] = value;
        UpdateDeviation();
        _changed(this);
    }

    /// <summary>Shows the clamped value after leaving the field (e.g. 500 → 60).</summary>
    public void Normalize()
    {
        if (!HasError && IsNumber) Reload();
    }
}

public sealed partial class RuleSection(string id, string title, IEnumerable<RuleItem> rules) : ObservableObject
{
    public string Id { get; } = id;
    [ObservableProperty] private string _title = title;
    [ObservableProperty] private bool _isVisible = true;
    public ObservableCollection<RuleItem> Rules { get; } = new(rules);
}

/// <summary>One user group (password + permissions), editing its JSON object in place.</summary>
public sealed partial class GroupItem : ObservableObject
{
    readonly Action _changed;

    public GroupItem(JsonObject json, Action changed)
    {
        Json = json;
        _changed = changed;
    }

    public JsonObject Json { get; }

    string GetS(string k) => JsonFiles.GetString(Json, k, "");
    bool GetB(string k) => JsonFiles.GetBool(Json, k, false);

    void SetS(string k, string v, [System.Runtime.CompilerServices.CallerMemberName] string? p = null)
    {
        if (GetS(k) == v) return;
        Json[k] = v;
        OnPropertyChanged(p);
        _changed();
    }

    void SetB(string k, bool v, [System.Runtime.CompilerServices.CallerMemberName] string? p = null)
    {
        if (GetB(k) == v) return;
        Json[k] = v;
        OnPropertyChanged(p);
        OnPropertyChanged(nameof(PermissionCount));
        _changed();
    }

    public string Name { get => GetS("name"); set => SetS("name", value.Trim()); }

    public string Password
    {
        get => GetS("password");
        set { SetS("password", value); OnPropertyChanged(nameof(HasPassword)); }
    }

    public bool HasPassword => Password.Length > 0;

    public bool CanKickBan { get => GetB("canKickBan"); set => SetB("canKickBan", value); }
    public bool CanAccessInventories { get => GetB("canAccessInventories"); set => SetB("canAccessInventories", value); }
    public bool CanEditWorld { get => GetB("canEditWorld"); set => SetB("canEditWorld", value); }
    public bool CanEditBase { get => GetB("canEditBase"); set => SetB("canEditBase", value); }
    public bool CanExtendBase { get => GetB("canExtendBase"); set => SetB("canExtendBase", value); }

    public int PermissionCount =>
        new[] { CanKickBan, CanAccessInventories, CanEditWorld, CanEditBase, CanExtendBase }.Count(b => b);

    public int ReservedSlots
    {
        get => JsonFiles.GetInt(Json, "reservedSlots", 0);
        set
        {
            value = Math.Clamp(value, 0, GameData.MaxSlots);
            if (ReservedSlots == value) return;
            Json["reservedSlots"] = value;
            OnPropertyChanged();
            _changed();
        }
    }

    [ObservableProperty] private bool _showPassword;
}

public sealed record BackupItem(string Path, DateTime Time, long Bytes, bool IsSafety)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string TimeText => Time.ToString(Loc.I.German ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm");
    public string SizeText => Bytes >= 1 << 20 ? $"{Bytes / 1048576.0:0.0} MB" : $"{Bytes / 1024.0:0} KB";
    public string Reason
    {
        get
        {
            var n = System.IO.Path.GetFileNameWithoutExtension(Path).Split('_');
            var r = n.Length >= 4 ? n[3] : "";
            return r switch
            {
                "auto" => Loc.T("automatisch", "automatic"),
                "manual" => Loc.T("von Hand", "manual"),
                "prerestore" => Loc.T("vor Wiederherstellen", "before restore"),
                _ => r,
            };
        }
    }
}

public sealed record PlayerItem(string Name, DateTime Since)
{
    public string DisplayName => Name.Length > 0 ? Name : Loc.T("Unbekannter Spieler", "Unknown player");
    public bool IsUnknown => Name.Length == 0;
    public string OnlineText => MainViewModel.FormatDuration(DateTime.Now - Since);
}

/// <summary>One access key for one person (server PC, Settings → Remote access).</summary>
public sealed partial class AccessItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    readonly Action _changed;
    readonly Action<AccessItem> _remove;
    readonly Action<string> _copy;
    readonly bool _ready;

    public AccessItem(Esm.Core.Remote.RemoteAccess a, Action changed, Action<AccessItem> remove, Action<string> copy)
    {
        _changed = changed;
        _remove = remove;
        _copy = copy;
        Id = a.Id;
        Key = a.Key;
        Name = a.Name;
        RoleIndex = a.Role == Esm.Core.Remote.RemoteRole.Operator ? 1 : 0;
        _ready = true;
    }

    public string Id { get; }
    public string Key { get; }

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _name = "";

    /// <summary>0 = full access, 1 = start &amp; stop only.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private int _roleIndex;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(KeyShown))]
    private bool _showKey;

    public string KeyShown => ShowKey ? Esm.Core.Remote.AccessKey.Format(Key) : "••••-••••-••••-••••";

    partial void OnNameChanged(string value)
    {
        if (_ready) _changed();
    }

    partial void OnRoleIndexChanged(int value)
    {
        if (_ready) _changed();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleKey() => ShowKey = !ShowKey;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Copy() => _copy(Key);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Remove() => _remove(this);

    public Esm.Core.Remote.RemoteAccess ToAccess() => new(Id, Name.Trim() is { Length: > 0 } n ? n : "?", Key,
        RoleIndex == 1 ? Esm.Core.Remote.RemoteRole.Operator : Esm.Core.Remote.RemoteRole.Full);
}
