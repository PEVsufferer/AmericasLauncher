// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using AmericasLauncher.Services;

namespace AmericasLauncher.Views;

public partial class PortWatchBenchmarkDialog : Window
{
    private readonly Func<PortWatchRtMode, Task<PortWatchSubmissionResult>> _runPass;
    private string? _lastFolder;
    private bool _busy;

    public PortWatchBenchmarkDialog(string runnerName, Func<PortWatchRtMode, Task<PortWatchSubmissionResult>> runPass)
    {
        InitializeComponent();
        _runPass = runPass;
        TitleText.Text = $"{runnerName} — {Localizer.T("PortWatch Benchmark Mode")}";
        SummaryBox.Text = "Ready. Choose a benchmark pass above. FrameView CSVs in Documents\\FrameView will be picked up automatically.";
        Loaded += (_, _) => Localizer.Apply(this);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RunRtOffButton.IsEnabled = !busy;
        RunRtOnButton.IsEnabled = !busy;
        RunPairedButton.IsEnabled = !busy;
    }

    private async void RunRtOff_Click(object sender, RoutedEventArgs e) => await ExecuteSingleAsync(PortWatchRtMode.Off);

    private async void RunRtOn_Click(object sender, RoutedEventArgs e) => await ExecuteSingleAsync(PortWatchRtMode.On);

    private async void RunPaired_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            SummaryBox.Text = "Running Pass 1/2: RT Off... Exit the game when finished capturing FrameView.";
            var offResult = await _runPass(PortWatchRtMode.Off);
            _lastFolder = offResult.OutputFolder;
            SummaryBox.Text = offResult.SummaryMarkdown;
            CopySummaryButton.IsEnabled = true;
            OpenFolderButton.IsEnabled = true;

            var proceed = LocBox.Show(
                this,
                "RT Off pass finished and original .ini settings were restored.\n\nLaunch Pass 2/2 (RT On) now?",
                "PortWatch Paired Benchmark",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (proceed != MessageBoxResult.Yes) return;

            SummaryBox.Text += "\n\nRunning Pass 2/2: RT On...";
            var onResult = await _runPass(PortWatchRtMode.On);
            _lastFolder = onResult.OutputFolder;
            SummaryBox.Text = offResult.SummaryMarkdown + "\n\n" + onResult.SummaryMarkdown;
        }
        catch (Exception ex)
        {
            SummaryBox.Text = "Benchmark error: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ExecuteSingleAsync(PortWatchRtMode mode)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            SummaryBox.Text = $"Running PortWatch {(mode == PortWatchRtMode.On ? "RT On" : "RT Off")} pass...";
            var result = await _runPass(mode);
            _lastFolder = result.OutputFolder;
            SummaryBox.Text = result.SummaryMarkdown;
            CopySummaryButton.IsEnabled = true;
            OpenFolderButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            SummaryBox.Text = "Benchmark error: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SummaryBox.Text)) return;
        try { Clipboard.SetText(SummaryBox.Text); } catch { /* ignore */ }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastFolder) || !Directory.Exists(_lastFolder)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastFolder}\"") { UseShellExecute = true }); }
        catch { /* ignore */ }
    }
}
