// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using AmericasLauncher.Views;

namespace AmericasLauncher;

public partial class MainWindow
{
    private void UpdatePortWatchBenchButtonState()
    {
        if (PortWatchBenchButton == null) return;
        PortWatchBenchButton.Visibility = _config.EnablePortWatchBenchmark ? Visibility.Visible : Visibility.Collapsed;
        PortWatchBenchButton.IsEnabled = _config.EnablePortWatchBenchmark && Selected != null && _launchCts == null;
    }

    private void OpenPortWatchBenchmark_Click(object sender, RoutedEventArgs e)
    {
        if (!_config.EnablePortWatchBenchmark || Selected is not { } profile) return;
        if (!RunnerInstalled(profile))
        {
            LocBox.Show($"Install {profile.Name} first before running a PortWatch benchmark.", "PortWatch Benchmark", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_config.GameFolder) || string.IsNullOrWhiteSpace(_config.GameExe))
        {
            LocBox.Show("Select Game Folder and Game Exe in Settings first.", "PortWatch Benchmark", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new PortWatchBenchmarkDialog(profile.Name, mode => RunPortWatchPassAsync(profile, mode)) { Owner = this };
        dlg.ShowDialog();
    }

    private async Task<PortWatchSubmissionResult> RunPortWatchPassAsync(RunnerProfile profile, PortWatchRtMode rtMode)
    {
        var runnerDir = RunnerService.SourceDir(profile);
        var titleDir = FindSavesFolderIn(Path.Combine(runnerDir, "data")) is { } s ? Path.GetDirectoryName(s) : null;
        var version = BuiltVersion(profile) ?? _config.InstalledVersions.GetValueOrDefault(profile.Id) ?? "unknown";

        using var session = PortWatchBenchmarkService.BeginSession(runnerDir, titleDir, rtMode);
        Log($"[PortWatch] Started {profile.Name} ({rtMode}) benchmark pass.");

        var exitedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = _launchStore.Get(profile.Id);
        var cts = new CancellationTokenSource();
        _launchCts = cts;
        _launchProfile = profile;
        SetLaunchUi(true);

        try
        {
            var process = await _launcher.Launch(
                profile, _config.GameFolder, _config.GameExe, Log,
                onExited: () =>
                {
                    exitedTcs.TrySetResult(true);
                    try { Dispatcher.Invoke(() => EndLaunch(cts)); } catch { }
                },
                ct: cts.Token,
                options: options,
                consoleMode: "x",
                gpu: SelectedGpu,
                useRecommended: _config.UseRecommended,
                launchProfile: null,
                syncProfileIni: false,
                isolateShaderCache: _config.IsolateShaderCachePerRunner);

            _runningProcess = process;
            await exitedTcs.Task;
        }
        catch
        {
            EndLaunch(cts);
            throw;
        }

        var csvPath = PortWatchBenchmarkService.FindNewFrameViewCsv(session.FrameViewDir, session.StartedUtc);
        var metrics = csvPath != null ? PortWatchBenchmarkService.ParseFrameViewCsv(csvPath) : null;
        var result = PortWatchBenchmarkService.PackageSubmission(
            PortWatchBenchmarkService.DefaultSubmissionsRoot,
            profile.Id,
            profile.Name,
            version,
            rtMode,
            session.OptionsIniPath,
            session.SettingsIniPath,
            metrics);

        session.RestoreOriginalIniFiles();
        Log($"[PortWatch] Packaged submission in {result.OutputFolder} and restored original INI files.");
        return result;
    }
}
