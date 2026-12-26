using System.Windows;
using System.Windows.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SettingsRoot is null) return;
        var query = SettingsSearchBox.Text.Trim();
        foreach (var child in SettingsRoot.Children)
        {
            if (child is Border card && card.Tag is string tags)
            {
                card.Visibility = string.IsNullOrEmpty(query) ||
                                  tags.Contains(query, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }
}
