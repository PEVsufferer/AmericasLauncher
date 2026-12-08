// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Services;
using Microsoft.Win32;

namespace AmericasLauncher;

/// <summary>
/// UI hook for per-runner shader cache isolation and save snapshot backup/restore/import/export.
/// </summary>
public partial class MainWindow
{
    private string? ResolveSavesDirForRunner(string runnerId) => runnerId switch
    {
        "nvidia" or "darner" => FindSavesFolder(),
        "cnf-original" => FindSavesFolderIn(Path.Combine(CnfOriginalFolder, "data")),
        "cnf-community" => FindSavesFolderIn(Path.Combine(CnfCommunityFolder, "data")),
        "larp-amd" => FindSavesFolderIn(Path.Combine(CnfAmdFolder, "data")),
        _ => FindSavesFolderIn(Path.Combine(VictoryBasedHome(), "data"))
    };

    private async Task TryAutoSnapshotBeforeSwitchAsync(string runnerId)
    {
        if (!_config.EnableSaveSnapshots || !_config.AutoSnapshotSavesOnSwitch) return;
        var saves = ResolveSavesDirForRunner(runnerId);
        if (saves == null || !Directory.Exists(saves) || !HasFiles(saves)) return;
        try
        {
            await IsolationService.CreateSaveSnapshotAsync(runnerId, saves, "auto");
        }
        catch
        {
            // Auto-snapshot must never block launching.
        }
    }

    private void OpenSaveSnapshots_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableSaveSnapshots) return;

        var targets = new List<(string Id, string Label)>
        {
            ("darner", "Darner"),
            ("victory", "VIctory Based Runners"),
            ("cnf-original", "Original CNF"),
            ("cnf-community", "Larpcity (Community)"),
            ("larp-amd", "Larp-AMD")
        };
        foreach (var p in _launchProfiles)
        {
            if (targets.All(t => !string.Equals(t.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                targets.Add((p.Id, p.Name));
        }

        var comboStyle = TryFindResource("ModernComboBox") as Style;
        var runnerBox = new ComboBox { Width = 360, Margin = new Thickness(0, 0, 0, 8) };
        if (comboStyle != null) runnerBox.Style = comboStyle;
        foreach (var (id, label) in targets)
            runnerBox.Items.Add(new ComboBoxItem { Tag = id, Content = label });
        runnerBox.SelectedIndex = 0;

        var isoCheck = new CheckBox
        {
            Content = Localizer.T("Isolate shader/pipeline cache per runner (VICTORY_CACHE_DIR)"),
            IsChecked = _config.IsolateShaderCachePerRunner,
            Foreground = Hex("#CBD5E1"),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var autoSnapCheck = new CheckBox
        {
            Content = Localizer.T("Auto-snapshot saves before launch"),
            IsChecked = _config.AutoSnapshotSavesOnSwitch,
            Foreground = Hex("#CBD5E1"),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var snapList = new ListBox
        {
            Height = 200,
            Background = Hex("#0F131C"),
            BorderBrush = Hex("#273145"),
            Foreground = Hex("#E2E8F0"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var statusText = Txt("", 12, "#94A3B8");

        string ActiveRunnerId() => (runnerBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "victory";

        void RefreshList()
        {
            var id = ActiveRunnerId();
            var snaps = IsolationService.ListSnapshots(id);
            snapList.Items.Clear();
            foreach (var s in snaps)
            {
                snapList.Items.Add(new ListBoxItem
                {
                    Tag = s,
                    Content = $"{s.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  [{s.Label}]  ({RunnerService.FormatBytes(s.SizeBytes)})"
                });
            }
            var saves = ResolveSavesDirForRunner(id);
            statusText.Text = saves != null
                ? $"Saves folder: {saves}"
                : "No saves folder created for this runner yet.";
        }

        isoCheck.Checked += (_, _) => { _config.IsolateShaderCachePerRunner = true; _configService.Save(_config); };
        isoCheck.Unchecked += (_, _) => { _config.IsolateShaderCachePerRunner = false; _configService.Save(_config); };
        autoSnapCheck.Checked += (_, _) => { _config.AutoSnapshotSavesOnSwitch = true; _configService.Save(_config); };
        autoSnapCheck.Unchecked += (_, _) => { _config.AutoSnapshotSavesOnSwitch = false; _configService.Save(_config); };
        runnerBox.SelectionChanged += (_, _) => RefreshList();

        var backupBtn = new Button { Content = Localizer.T("Backup Now"), Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
        var restoreBtn = new Button { Content = Localizer.T("Restore"), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
        var importBtn = new Button { Content = Localizer.T("Import .zip..."), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
        var exportBtn = new Button { Content = Localizer.T("Export .zip..."), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
        var cacheBtn = new Button { Content = Localizer.T("Open Cache"), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 6) };

        backupBtn.Click += async (_, _) =>
        {
            var id = ActiveRunnerId();
            var saves = ResolveSavesDirForRunner(id);
            if (saves == null) { statusText.Text = "No saves folder found for this runner yet."; return; }
            try
            {
                var snap = await IsolationService.CreateSaveSnapshotAsync(id, saves, "manual");
                RefreshList();
                statusText.Text = $"Saved snapshot: {Path.GetFileName(snap.FilePath)}";
            }
            catch (Exception ex) { statusText.Text = "Backup failed: " + ex.Message; }
        };

        restoreBtn.Click += async (_, _) =>
        {
            if (snapList.SelectedItem is not ListBoxItem { Tag: SaveSnapshotInfo snap }) return;
            var saves = ResolveSavesDirForRunner(snap.RunnerId);
            if (saves == null) { statusText.Text = "Start the runner once so its saves folder exists before restoring."; return; }
            try
            {
                await IsolationService.RestoreSaveSnapshotAsync(snap.FilePath, saves);
                statusText.Text = $"Restored snapshot [{snap.Label}].";
            }
            catch (Exception ex) { statusText.Text = "Restore failed: " + ex.Message; }
        };

        importBtn.Click += async (_, _) =>
        {
            var id = ActiveRunnerId();
            var saves = ResolveSavesDirForRunner(id);
            if (saves == null) { statusText.Text = "Start the runner once so its saves folder exists before importing."; return; }
            var dlg = new OpenFileDialog { Title = Localizer.T("Import Save Zip"), Filter = "Zip files (*.zip)|*.zip" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                await IsolationService.ImportSaveZipAsync(dlg.FileName, saves);
                statusText.Text = "Imported save zip cleanly.";
            }
            catch (Exception ex) { statusText.Text = "Import failed: " + ex.Message; }
        };

        exportBtn.Click += async (_, _) =>
        {
            var id = ActiveRunnerId();
            var saves = ResolveSavesDirForRunner(id);
            if (saves == null) { statusText.Text = "No saves folder found to export."; return; }
            var dlg = new SaveFileDialog { Title = Localizer.T("Export Save Zip"), Filter = "Zip files (*.zip)|*.zip", FileName = $"{id}-saves.zip" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                await IsolationService.ExportSaveSnapshotAsync(saves, dlg.FileName);
                statusText.Text = "Exported to " + dlg.FileName;
            }
            catch (Exception ex) { statusText.Text = "Export failed: " + ex.Message; }
        };

        cacheBtn.Click += (_, _) =>
        {
            var dir = IsolationService.GetIsolatedCacheDir(ActiveRunnerId());
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        };

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        actions.Children.Add(backupBtn);
        actions.Children.Add(restoreBtn);
        actions.Children.Add(importBtn);
        actions.Children.Add(exportBtn);
        actions.Children.Add(cacheBtn);

        RefreshList();

        var win = NewDialog(Localizer.T("Save & Cache Snapshots"), 560, 520);
        var close = new Button { Content = Localizer.T("Close"), Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        win.Content = DialogLayout(new UIElement[]
        {
            Txt(Localizer.T("Runner:")), runnerBox,
            isoCheck,
            autoSnapCheck,
            actions,
            snapList,
            statusText
        }, close);
        win.ShowDialog();
    }
}
