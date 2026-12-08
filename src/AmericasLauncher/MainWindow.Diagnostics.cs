// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    private void UpdateDiagnosticsButtonState()
    {
        if (DiagnosticsBundleButton == null) return;
        DiagnosticsBundleButton.Visibility = _config.EnableDiagnosticsBundle ? Visibility.Visible : Visibility.Collapsed;
    }

    private DiagnosticsRequest BuildCurrentDiagnosticsRequest()
    {
        var profile = Selected;
        var runnerId = profile?.Id ?? "unknown";
        var runnerName = profile?.Name ?? "Unknown";
        var runnerDir = profile != null ? RunnerService.SourceDir(profile) : null;
        var version = profile != null ? BuiltVersion(profile) ?? _config.InstalledVersions.GetValueOrDefault(profile.Id) : null;
        var titleDir = runnerDir != null ? FindSavesFolderIn(Path.Combine(runnerDir, "data")) is { } s ? Path.GetDirectoryName(s) : null : null;

        return new DiagnosticsRequest(
            RunnerId: runnerId,
            RunnerName: runnerName,
            RunnerRepoUrl: profile?.GitUrl,
            RunnerVersion: version,
            ConsoleTarget: SelectedConsoleMode,
            RunnerDir: runnerDir,
            GameFolder: _config.GameFolder,
            TitleDataDir: titleDir,
            LaunchOptionsPath: LaunchOptionsStore.FilePath,
            GameLogPath: LaunchService.GameLogPath,
            CrashLogPath: Path.Combine(Paths.Root, "crash.log"),
            UpdateLogPath: Path.Combine(Paths.Root, "update.log"),
            DarnerSettingsPath: NvSettingsPath());
    }

    private void DiagnosticsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableDiagnosticsBundle) return;
        if (DiagnosticsBundleButton?.ContextMenu != null)
        {
            DiagnosticsBundleButton.ContextMenu.PlacementTarget = DiagnosticsBundleButton;
            DiagnosticsBundleButton.ContextMenu.IsOpen = true;
        }
    }

    private void CopyDiagnosticsSummary_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableDiagnosticsBundle) return;
        try
        {
            var summary = DiagnosticsBundleService.BuildMarkdownSummary(BuildCurrentDiagnosticsRequest());
            Clipboard.SetText(summary);
            Log("[ok] Copied PortWatch / GitHub diagnostics summary to clipboard.");
        }
        catch (Exception ex)
        {
            Log("[!!] Could not copy diagnostics summary: " + ex.Message);
        }
    }

    private async void ExportDiagnosticsBundle_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnableDiagnosticsBundle) return;
        try
        {
            var outDir = Path.Combine(Paths.Root, "diagnostics");
            var zipName = $"AmericasLauncher-diag-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";
            var zipPath = await DiagnosticsBundleService.ExportBundleZipAsync(
                BuildCurrentDiagnosticsRequest(),
                Path.Combine(outDir, zipName));
            Log($"[ok] Diagnostics bundle saved: {zipPath}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zipPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("[!!] Could not export diagnostics bundle: " + ex.Message);
        }
    }
}
