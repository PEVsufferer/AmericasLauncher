// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;
using System.IO;
using System.Text;

namespace AmericasLauncher.Services;

public enum PortWatchRtMode
{
    Off,
    On
}

public enum PortWatchRunMode
{
    RtOffOnly,
    RtOnOnly,
    PairedOffThenOn
}

public sealed record FrameViewMetrics(
    string CsvPath,
    double? AvgFps,
    double? OnePercentLowFps,
    double? PointOnePercentLowFps,
    int SampleRows);

public sealed record IniSnapshot(string FilePath, bool Existed, string? OriginalContent);

public sealed record PortWatchSubmissionResult(
    string OutputFolder,
    string SummaryPath,
    string SummaryMarkdown,
    FrameViewMetrics? Metrics);

/// <summary>
/// Manages non-destructive PortWatch RT Off / RT On benchmark presets, FrameView CSV parsing,
/// automatic restoration of user .ini files on exit, and PortWatch submission packaging.
/// </summary>
public static class PortWatchBenchmarkService
{
    public static string DefaultFrameViewDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FrameView");

    public static string DefaultSubmissionsRoot => Path.Combine(Paths.Root, "portwatch-submissions");

    public sealed class PortWatchBenchmarkSession : IDisposable
    {
        private readonly IReadOnlyList<IniSnapshot> _snapshots;
        private bool _restored;

        public string RunnerDir { get; }
        public string? TitleDataDir { get; }
        public PortWatchRtMode RtMode { get; }
        public DateTimeOffset StartedUtc { get; }
        public string FrameViewDir { get; }
        public string OptionsIniPath { get; }
        public string? SettingsIniPath { get; }

        internal PortWatchBenchmarkSession(
            string runnerDir,
            string? titleDataDir,
            PortWatchRtMode rtMode,
            DateTimeOffset startedUtc,
            string frameViewDir,
            string optionsIniPath,
            string? settingsIniPath,
            IReadOnlyList<IniSnapshot> snapshots)
        {
            RunnerDir = runnerDir;
            TitleDataDir = titleDataDir;
            RtMode = rtMode;
            StartedUtc = startedUtc;
            FrameViewDir = frameViewDir;
            OptionsIniPath = optionsIniPath;
            SettingsIniPath = settingsIniPath;
            _snapshots = snapshots;
        }

        public void RestoreOriginalIniFiles()
        {
            if (_restored) return;
            _restored = true;

            foreach (var snap in _snapshots)
            {
                try
                {
                    if (snap.Existed)
                    {
                        var dir = Path.GetDirectoryName(snap.FilePath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        var temp = $"{snap.FilePath}.{Guid.NewGuid():N}.restore.tmp";
                        File.WriteAllText(temp, snap.OriginalContent ?? string.Empty, new UTF8Encoding(false));
                        File.Move(temp, snap.FilePath, overwrite: true);
                    }
                    else if (File.Exists(snap.FilePath))
                    {
                        File.Delete(snap.FilePath);
                    }
                }
                catch
                {
                    // Best-effort restore.
                }
            }
        }

        public void Dispose() => RestoreOriginalIniFiles();
    }

    public static PortWatchBenchmarkSession BeginSession(
        string runnerDir,
        string? titleDataDir,
        PortWatchRtMode rtMode,
        string? frameViewDir = null)
    {
        if (string.IsNullOrWhiteSpace(runnerDir))
            throw new ArgumentException("Runner directory is required.", nameof(runnerDir));

        var fvDir = string.IsNullOrWhiteSpace(frameViewDir) ? DefaultFrameViewDir : frameViewDir;
        var startedUtc = DateTimeOffset.UtcNow;
        var snapshots = new List<IniSnapshot>();

        var optionsPath = Path.Combine(runnerDir, "options.ini");
        snapshots.Add(CaptureSnapshot(optionsPath));
        ApplyStandardOptionsPreset(optionsPath, rtMode);

        string? settingsPath = null;
        if (!string.IsNullOrWhiteSpace(titleDataDir))
        {
            settingsPath = Path.Combine(titleDataDir, "settings.ini");
            snapshots.Add(CaptureSnapshot(settingsPath));
            ApplyStandardSettingsPreset(settingsPath, rtMode);
        }

        return new PortWatchBenchmarkSession(
            runnerDir,
            titleDataDir,
            rtMode,
            startedUtc,
            fvDir,
            optionsPath,
            settingsPath,
            snapshots);
    }

    private static IniSnapshot CaptureSnapshot(string path) =>
        File.Exists(path)
            ? new IniSnapshot(path, Existed: true, File.ReadAllText(path))
            : new IniSnapshot(path, Existed: false, null);

    private static void ApplyStandardOptionsPreset(string optionsPath, PortWatchRtMode rtMode)
    {
        var rtValue = rtMode == PortWatchRtMode.On ? "hardware" : "off";
        var doc = IniDocument.Load(optionsPath);
        doc.Set("graphics", "ray_tracing", rtValue);
        doc.Set("console", "target", "series-x");
        doc.Set("benchmark", "portwatch_mode", "1");
        doc.Set("overlay", "enabled", "1");
        doc.SaveAtomic(optionsPath);

        var verify = IniDocument.Load(optionsPath);
        if (!string.Equals(verify.Get("graphics", "ray_tracing"), rtValue, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Failed to verify ray_tracing={rtValue} in {optionsPath}.");
    }

    private static void ApplyStandardSettingsPreset(string settingsPath, PortWatchRtMode rtMode)
    {
        var rtBool = rtMode == PortWatchRtMode.On ? "on" : "off";
        var doc = IniDocument.Load(settingsPath);
        doc.Set("picture", "frame_rate", "60");
        doc.Set("untested", "rt_lod_light_shadows", rtBool);
        doc.Set("untested", "rt_dynamic_shadows", rtBool);
        doc.SaveAtomic(settingsPath);
    }

    public static string? FindNewFrameViewCsv(string frameViewDir, DateTimeOffset sinceUtc)
    {
        if (string.IsNullOrWhiteSpace(frameViewDir) || !Directory.Exists(frameViewDir))
            return null;

        return Directory.EnumerateFiles(frameViewDir, "*.csv", SearchOption.AllDirectories)
            .Select(p => new FileInfo(p))
            .Where(fi => fi.LastWriteTimeUtc >= sinceUtc.UtcDateTime.AddSeconds(-1))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .Select(fi => fi.FullName)
            .FirstOrDefault();
    }

    public static FrameViewMetrics ParseFrameViewCsv(string csvPath)
    {
        if (!File.Exists(csvPath))
            throw new FileNotFoundException("FrameView CSV not found.", csvPath);

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2)
            return new FrameViewMetrics(csvPath, null, null, null, 0);

        var headers = SplitCsvLine(lines[0]);
        var msIdx = FindColumn(headers, "MsBetweenPresents", "MsBetweenDisplayChange", "FrameTime");
        var avgCol = FindColumn(headers, "Avg", "AverageFPS", "AvgFPS");
        var onePctCol = FindColumn(headers, "1% Low", "1%Low", "1%_Low_FPS");
        var zeroOnePctCol = FindColumn(headers, "0.1% Low", "0.1%Low", "0.1%_Low_FPS");

        if (msIdx >= 0)
        {
            var frameTimes = new List<double>(lines.Length - 1);
            for (var i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var cols = SplitCsvLine(lines[i]);
                if (msIdx >= cols.Length) continue;
                if (double.TryParse(cols[msIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0)
                    frameTimes.Add(ms);
            }

            if (frameTimes.Count > 0)
            {
                var meanMs = frameTimes.Average();
                frameTimes.Sort(); // Ascending frame times; slowest 1% / 0.1% are at the tail.
                var onePctMs = SlowestAverage(frameTimes, 0.01);
                var zeroOnePctMs = SlowestAverage(frameTimes, 0.001);
                return new FrameViewMetrics(
                    csvPath,
                    Math.Round(1000.0 / meanMs, 1),
                    Math.Round(1000.0 / onePctMs, 1),
                    Math.Round(1000.0 / zeroOnePctMs, 1),
                    frameTimes.Count);
            }
        }

        if (avgCol >= 0)
        {
            var cols = SplitCsvLine(lines[1]);
            double? TryCol(int idx) =>
                idx >= 0 && idx < cols.Length && double.TryParse(cols[idx], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                    ? Math.Round(v, 1)
                    : null;

            return new FrameViewMetrics(csvPath, TryCol(avgCol), TryCol(onePctCol), TryCol(zeroOnePctCol), lines.Length - 1);
        }

        return new FrameViewMetrics(csvPath, null, null, null, 0);
    }

    public static PortWatchSubmissionResult PackageSubmission(
        string outputParentDir,
        string runnerId,
        string runnerName,
        string runnerVersion,
        PortWatchRtMode rtMode,
        string? appliedOptionsIniPath,
        string? appliedSettingsIniPath,
        FrameViewMetrics? metrics)
    {
        var safeRunner = SanitizeSegment(runnerId);
        var safeTag = SanitizeSegment(string.IsNullOrWhiteSpace(runnerVersion) ? "unknown" : runnerVersion);
        var rtLabel = rtMode == PortWatchRtMode.On ? "RT-On" : "RT-Off";
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(outputParentDir, $"PortWatch_{safeRunner}_{safeTag}_{rtLabel}_{stamp}");
        Directory.CreateDirectory(folder);

        if (metrics != null && File.Exists(metrics.CsvPath))
            File.Copy(metrics.CsvPath, Path.Combine(folder, Path.GetFileName(metrics.CsvPath)), overwrite: true);

        if (!string.IsNullOrWhiteSpace(appliedOptionsIniPath) && File.Exists(appliedOptionsIniPath))
            File.Copy(appliedOptionsIniPath, Path.Combine(folder, "applied-options.ini"), overwrite: true);

        if (!string.IsNullOrWhiteSpace(appliedSettingsIniPath) && File.Exists(appliedSettingsIniPath))
            File.Copy(appliedSettingsIniPath, Path.Combine(folder, "applied-settings.ini"), overwrite: true);

        var sb = new StringBuilder();
        sb.AppendLine($"PortWatch Benchmark Submission ({rtLabel})");
        sb.AppendLine(new string('=', 44));
        sb.AppendLine($"Runner:       {runnerName} ({runnerId})");
        sb.AppendLine($"Version/Tag:  {(string.IsNullOrWhiteSpace(runnerVersion) ? "unknown" : runnerVersion)}");
        sb.AppendLine($"RT Mode:      {rtLabel}");
        sb.AppendLine($"Launcher:     AmericasLauncher v{LauncherUpdateService.CurrentVersionString}");
        sb.AppendLine($"Captured UTC: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}");
        if (metrics != null)
        {
            sb.AppendLine($"FrameView CSV:{Path.GetFileName(metrics.CsvPath)} ({metrics.SampleRows} samples)");
            sb.AppendLine($"Avg FPS:      {(metrics.AvgFps?.ToString("0.0", CultureInfo.InvariantCulture) ?? "N/A")}");
            sb.AppendLine($"1% Low FPS:   {(metrics.OnePercentLowFps?.ToString("0.0", CultureInfo.InvariantCulture) ?? "N/A")}");
            sb.AppendLine($"0.1% Low FPS: {(metrics.PointOnePercentLowFps?.ToString("0.0", CultureInfo.InvariantCulture) ?? "N/A")}");
        }
        else
        {
            sb.AppendLine("FrameView CSV:Not detected during session (attach manually if captured separately).");
        }

        var summaryText = sb.ToString();
        var summaryPath = Path.Combine(folder, "portwatch-summary.txt");
        File.WriteAllText(summaryPath, summaryText, new UTF8Encoding(false));

        return new PortWatchSubmissionResult(folder, summaryPath, summaryText, metrics);
    }

    private static string[] SplitCsvLine(string line) =>
        line.Split(',').Select(c => c.Trim().Trim('"')).ToArray();

    private static int FindColumn(string[] headers, params string[] candidates)
    {
        foreach (var cand in candidates)
        {
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i], cand, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    private static double SlowestAverage(List<double> sortedAsc, double fraction)
    {
        var take = Math.Min(sortedAsc.Count, Math.Max(1, (int)Math.Ceiling(sortedAsc.Count * fraction)));
        double sum = 0;
        for (var i = sortedAsc.Count - take; i < sortedAsc.Count; i++)
            sum += sortedAsc[i];
        return sum / take;
    }

    private static string SanitizeSegment(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.') sb.Append(c);
        }
        return sb.Length == 0 ? "item" : (sb.Length > 32 ? sb.ToString()[..32] : sb.ToString());
    }
}
