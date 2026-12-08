// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    private void UpdateCacheCleanerButtonState()
    {
        if (CacheCleanerButton == null) return;
        CacheCleanerButton.Visibility = _config.EnableCacheCleaner ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenCacheCleaner_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableCacheCleaner) return;

        var listPanel = new StackPanel();
        var statusText = Txt(Localizer.T("Scanning cache and temp folders..."), 12, "#94A3B8");
        var totalReclaimed = 0L;

        async Task ReloadTargetsAsync()
        {
            listPanel.Children.Clear();
            statusText.Text = Localizer.T("Scanning...");
            var extras = new (string Name, string Folder)[]
            {
                ("Darner", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "darner")),
                ("Original CNF", CnfOriginalFolder),
                ("Larpcity (Community)", CnfCommunityFolder),
                ("Larp-AMD", CnfAmdFolder)
            };

            var targets = await Task.Run(() => CacheCleanerService.ScanTargets(_profiles, extraRunnerFolders: extras));
            if (targets.Count == 0)
            {
                listPanel.Children.Add(Txt(Localizer.T("No cleanable cache or temp folders found.")));
                statusText.Text = totalReclaimed > 0 ? $"Total reclaimed this session: {RunnerService.FormatBytes(totalReclaimed)}" : "";
                return;
            }

            foreach (var target in targets)
            {
                var row = new Border
                {
                    Background = Hex("#131823"),
                    BorderBrush = Hex("#2E3A52"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var dock = new DockPanel();
                var cleanBtn = new Button
                {
                    Content = Localizer.T("Clean"),
                    Style = (Style)FindResource("SecondaryButton"),
                    Padding = new Thickness(12, 5, 12, 5),
                    Margin = new Thickness(10, 0, 0, 0),
                    IsEnabled = target.FileCount > 0 || target.SizeBytes > 0
                };
                DockPanel.SetDock(cleanBtn, Dock.Right);
                cleanBtn.Click += async (_, _) =>
                {
                    cleanBtn.IsEnabled = false;
                    try
                    {
                        var res = await CacheCleanerService.CleanTargetAsync(target);
                        totalReclaimed += res.ReclaimedBytes;
                        statusText.Text = $"Cleaned {target.Label}: {res.DeletedFiles} file(s), reclaimed {RunnerService.FormatBytes(res.ReclaimedBytes)}.";
                        await ReloadTargetsAsync();
                        await RefreshStorageAsync();
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = "Clean failed: " + ex.Message;
                    }
                };
                dock.Children.Add(cleanBtn);

                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = $"{target.Label}  ({RunnerService.FormatBytes(target.SizeBytes)}, {target.FileCount} file(s))",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Hex("#F8FAFC")
                });
                info.Children.Add(new TextBlock
                {
                    Text = target.Path,
                    FontSize = 11,
                    Foreground = Hex("#94A3B8"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                dock.Children.Add(info);
                row.Child = dock;
                listPanel.Children.Add(row);
            }

            statusText.Text = totalReclaimed > 0
                ? $"Session reclaimed: {RunnerService.FormatBytes(totalReclaimed)}"
                : "Saves and data/ folders are strictly excluded.";
        }

        var win = NewDialog(Localizer.T("Cache & Temp Cleaner"), 640, 480);
        var cleanTempBtn = new Button { Content = Localizer.T("Clean All Temp Files"), Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = Localizer.T("Close"), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };

        cleanTempBtn.Click += async (_, _) =>
        {
            var res = await CacheCleanerService.CleanTempFilesAsync();
            totalReclaimed += res.ReclaimedBytes;
            statusText.Text = $"Cleaned temp files: {res.DeletedFiles} file(s), reclaimed {RunnerService.FormatBytes(res.ReclaimedBytes)}.";
            await ReloadTargetsAsync();
            await RefreshStorageAsync();
        };

        win.Content = DialogLayout(new UIElement[]
        {
            new ScrollViewer { Content = listPanel, Height = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            statusText
        }, cleanTempBtn, close);

        win.Loaded += async (_, _) => await ReloadTargetsAsync();
        win.ShowDialog();
    }
}
