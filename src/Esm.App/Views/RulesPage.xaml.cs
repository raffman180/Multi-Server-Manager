using System.Windows;
using System.Windows.Controls;
using Esm.App.ViewModels;

namespace Esm.App.Views;

public partial class RulesPage : UserControl
{
    public RulesPage() => InitializeComponent();

    /// <summary>Show the value as stored (clamped to the official range) after leaving the field.</summary>
    void NumberLostFocus(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RuleItem r) r.Normalize();
    }
}
