using System.Windows;
using System.Windows.Media;
using SleepOS.Core;
using Brush = System.Windows.Media.Brush;

namespace SleepOS.App.Controls;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(
        string title,
        string message,
        string? details,
        string confirmLabel,
        string cancelLabel,
        OptimizationRiskLevel riskLevel,
        bool isDestructive)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmLabel;
        CancelButton.Content = cancelLabel;

        if (!string.IsNullOrWhiteSpace(details))
        {
            DetailsText.Text = details;
            DetailsBox.Visibility = Visibility.Visible;
        }

        if (isDestructive || riskLevel == OptimizationRiskLevel.High)
        {
            RiskBadgeText.Text = isDestructive ? "CAUTION  •  REVIEW BEFORE CONTINUING" : "HIGH RISK ACTION";
            RiskBadgeText.Foreground = (Brush)FindResource("DangerBrush");
            IconText.Foreground = (Brush)FindResource("DangerBrush");
            IconBadge.Background = (Brush)FindResource("DangerSurfaceBrush");
            IconBadge.BorderBrush = (Brush)FindResource("DangerBorderBrush");
            ConfirmButton.Style = (Style)FindResource("DangerButton");
        }
        else if (riskLevel == OptimizationRiskLevel.Medium)
        {
            RiskBadgeText.Text = "MEDIUM IMPACT  •  CONFIRM TO APPLY";
        }
        else
        {
            RiskBadgeText.Text = "LOW RISK  •  SAFE ACTION";
            RiskBadgeText.Foreground = (Brush)FindResource("InfoBrush");
            IconText.Text = "\uE946";
            IconText.Foreground = (Brush)FindResource("InfoBrush");
            IconBadge.Background = (Brush)FindResource("InfoSurfaceBrush");
            IconBadge.BorderBrush = (Brush)FindResource("InfoBorderBrush");
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
