using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace Esm.App.Services;

/// <summary>UI language (German/English), switchable live. XAML: {s:Tr Key}; code: Loc.T("de", "en").</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();

    bool _german = true;

    public bool German
    {
        get => _german;
        set
        {
            if (_german == value) return;
            _german = value;
            Esm.Core.Text.German = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(German)));
            Changed?.Invoke();
        }
    }

    public string this[string key] =>
        Strings.Table.TryGetValue(key, out var v) ? (German ? v.De : v.En) : $"‹{key}›";

    public static string T(string de, string en) => I.German ? de : en;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed (for texts built in code).</summary>
    public event Action? Changed;
}

/// <summary>{s:Tr Key} – a live-updating translated text.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.I, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
