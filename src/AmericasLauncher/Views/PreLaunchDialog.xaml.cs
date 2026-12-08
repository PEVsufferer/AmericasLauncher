// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using AmericasLauncher.Services;

namespace AmericasLauncher.Views;

public partial class PreLaunchDialog : Window
{
    public sealed record CheckRow(string Title, string Detail, string BadgeColor);

    private readonly string? _gameFolder;

    public bool ShouldLaunch { get; private set; }

    public PreLaunchDialog(string runnerName, HealthCheckReport report, string? gameFolder)
    {
        InitializeComponent();
        _gameFolder = gameFolder;

        HeaderText.Text = $"{runnerName} — {Localizer.T("Pre-Launch Integrity Check")}";
        SubHeaderText.Text = report.HasErrors
            ? Localizer.T("Blocking errors were found. Fix the red items below before launching.")
            : Localizer.T("Warnings were found. You can fix them or launch anyway.");

        ChecksList.ItemsSource = report.Items.Select(i => new CheckRow(
            i.Title,
            i.Detail,
            i.Severity switch
            {
                HealthCheckSeverity.Pass => "#22C55E",
                HealthCheckSeverity.Warning => "#EAB308",
                _ => "#EF4444"
            })).ToList();

        LaunchAnywayButton.IsEnabled = !report.HasErrors;
        OpenGameFolderButton.Visibility = !string.IsNullOrWhiteSpace(_gameFolder) && Directory.Exists(_gameFolder)
            ? Visibility.Visible
            : Visibility.Collapsed;

        Loaded += (_, _) => Localizer.Apply(this);
    }

    private void LaunchAnyway_Click(object sender, RoutedEventArgs e)
    {
        ShouldLaunch = true;
        Close();
    }

    private void OpenGameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_gameFolder) || !Directory.Exists(_gameFolder)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_gameFolder}\"") { UseShellExecute = true }); }
        catch { /* ignore */ }
    }
}
