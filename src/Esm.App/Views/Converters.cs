using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Esm.App.ViewModels;
using Esm.Core;

namespace Esm.App.Views;

/// <summary>true → Visible (or Collapsed with Invert=True).</summary>
public sealed class BoolToVisible : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var b = value switch { bool x => x, null => false, string s => s.Length > 0, int i => i != 0, _ => true };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class InvertBool : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is bool b ? !b : value;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is bool b ? !b : value;
}

/// <summary>int ⇄ double? for NumberBox.</summary>
public sealed class IntToDouble : IValueConverter
{
    public object? Convert(object value, Type t, object p, CultureInfo c) => value is int i ? (double?)i : null;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) =>
        value is double d && !double.IsNaN(d) ? (int)Math.Round(d) : Binding.DoNothing;
}

/// <summary>string equals the parameter (for radio buttons: presets, language).</summary>
public sealed class EqualsParam : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Equals(value?.ToString(), p?.ToString());
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is true ? p : Binding.DoNothing;
}

public sealed class EqualsToVisible : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        Equals(value?.ToString(), p?.ToString()) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>All bound values are equal (strings compared as text).</summary>
public sealed class SameMulti : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c) =>
        values.Length == 2 && Equals(values[0]?.ToString(), values[1]?.ToString());

    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Help text: a line that starts with "• ".</summary>
public sealed class IsBullet : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is string s && s.StartsWith("• ", StringComparison.Ordinal);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class StripBullet : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is string s && s.StartsWith("• ", StringComparison.Ordinal) ? s[2..] : value;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Log line colour by kind.</summary>
public sealed class LogKindToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var key = value switch
        {
            LogKind.Server => "SmokeMutedBrush",
            LogKind.Warning => "FlameBrush",
            LogKind.Error => "CoalRedTextBrush",
            LogKind.Backup => "ShroudTextBrush",
            _ => "SmokeBrush",
        };
        return Application.Current.FindResource(key);
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class SaveKindToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value switch
    {
        SaveKind.Error => "CoalRedTextBrush",
        SaveKind.Manual or SaveKind.Auto => "FlameBrush",
        _ => "SmokeMutedBrush",
    });

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Server state → the colour of its word (ash grey, ember, flame gold).</summary>
public sealed class StateToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value switch
    {
        ServerState.Online => "FlameBrush",
        ServerState.Starting or ServerState.Updating => "EmberHotBrush",
        ServerState.Stopping => "SmokeDimBrush",
        _ => "SmokeMutedBrush",
    });

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Byte count → "12.3 MB".</summary>
public sealed class FileSize : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        long b when b >= 1024L * 1024 * 1024 => $"{b / (1024d * 1024 * 1024):F1} GB",
        long b when b >= 1024L * 1024 => $"{b / (1024d * 1024):F1} MB",
        long b => $"{Math.Max(1, b / 1024)} KB",
        _ => "",
    };

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
