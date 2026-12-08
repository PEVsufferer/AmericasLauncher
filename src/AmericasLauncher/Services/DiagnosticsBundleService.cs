// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

public sealed record DiagnosticsRequest(
    string RunnerId,
    string RunnerName,
    string? RunnerRepoUrl,
    string? RunnerVersion,
    string? ConsoleTarget,
    string? RunnerDir,
    string? GameFolder,
    string? TitleDataDir,
    string? LaunchOptionsPath,
    string? GameLogPath,
    string? CrashLogPath,
    string? UpdateLogPath,
    string? DarnerSettingsPath,
    string? CustomUserProfilePath = null);

/// <summary>
/// Collects sanitized runner/game configuration and logs (play.log, game.log, options.ini,
/// settings.ini, runner commit/tag) into a PortWatch/GitHub Markdown summary or zip bundle.
/// </summary>
public static partial class DiagnosticsBundleService
{
    [GeneratedRegex(@"ghp_[A-Za-z0-9_]+|github_pat_[A-Za-z0-9_]+", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"(Authorization:\s*Bearer\s+)[^\r\n\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerHeaderRegex();

    [GeneratedRegex(@"([A-Za-z]:\\Users\\)([^\\/\r\n\""']+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserDirRegex();

    public static string BuildMarkdownSummary(DiagnosticsRequest req)
    {
        var sb = new StringBuilder();
        sb.AppendLine("### Americas Launcher Diagnostics Summary");
        sb.AppendLine();
        sb.AppendLine($"- **Launcher:** v{LauncherUpdateService.CurrentVersionString}");
        sb.AppendLine($"- **OS:** {Environment.OSVersion} (Build {Environment.OSVersion.Version.Build}, AgilityNeeded={AgilityService.Needed})");
        sb.AppendLine($"- **Runner:** `{req.RunnerName}` (`{req.RunnerId}`)");
        if (!string.IsNullOrWhiteSpace(req.RunnerRepoUrl))
            sb.AppendLine($"- **Repo:** {req.RunnerRepoUrl}");
        if (!string.IsNullOrWhiteSpace(req.RunnerVersion))
            sb.AppendLine($"- **Version / Commit:** `{req.RunnerVersion}`");
        if (!string.IsNullOrWhiteSpace(req.ConsoleTarget))
            sb.AppendLine($"- **Console Target:** `{req.ConsoleTarget}`");
        sb.AppendLine($"- **Generated (UTC):** {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();

        AppendIniSection(sb, "options.ini", ResolveOptionsIniPath(req), req.CustomUserProfilePath);
        AppendIniSection(sb, "settings.ini", ResolveSettingsIniPath(req), req.CustomUserProfilePath);
        if (!string.IsNullOrWhiteSpace(req.DarnerSettingsPath) && File.Exists(req.DarnerSettingsPath))
            AppendIniSection(sb, "darner-settings.txt", req.DarnerSettingsPath, req.CustomUserProfilePath);

        var playLog = FindPlayLog(req);
        AppendLogTail(sb, "play.log (last 150 lines)", playLog, 150, req.CustomUserProfilePath);
        AppendLogTail(sb, "game.log (last 150 lines)", req.GameLogPath, 150, req.CustomUserProfilePath);

        return RedactSensitiveText(sb.ToString(), req.CustomUserProfilePath);
    }

    public static async Task<string> ExportBundleZipAsync(
        DiagnosticsRequest req,
        string outputZipPath,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = $"{outputZipPath}.{Guid.NewGuid():N}.tmp";

        var summary = BuildMarkdownSummary(req);

        try
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(temp, ZipArchiveMode.Create);
                WriteTextEntry(archive, "summary.md", summary);

                TryAddRedactedFile(archive, "configs/options.ini", ResolveOptionsIniPath(req), req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "configs/settings.ini", ResolveSettingsIniPath(req), req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "configs/darner-settings.txt", req.DarnerSettingsPath, req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "configs/launch-options.json", req.LaunchOptionsPath, req.CustomUserProfilePath);

                TryAddRedactedFile(archive, "logs/play.log", FindPlayLog(req), req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "logs/game.log", req.GameLogPath, req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "logs/crash.log", req.CrashLogPath, req.CustomUserProfilePath);
                TryAddRedactedFile(archive, "logs/update.log", req.UpdateLogPath, req.CustomUserProfilePath);
            }, ct);

            File.Move(temp, outputZipPath, overwrite: true);
            return outputZipPath;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
        }
    }

    public static string RedactSensitiveText(string text, string? customUserProfilePath = null)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var result = text;
        var profile = string.IsNullOrWhiteSpace(customUserProfilePath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : customUserProfilePath;

        if (!string.IsNullOrWhiteSpace(profile))
            result = result.Replace(profile.TrimEnd('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

        result = WindowsUserDirRegex().Replace(result, @"$1<user>");
        result = GitHubTokenRegex().Replace(result, "<redacted-github-token>");
        result = BearerHeaderRegex().Replace(result, "$1<redacted>");
        return result;
    }

    public static string? FindPlayLog(DiagnosticsRequest req)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(req.RunnerDir))
        {
            candidates.Add(Path.Combine(req.RunnerDir, "play.log"));
            candidates.Add(Path.Combine(req.RunnerDir, "logs", "play.log"));
        }
        if (!string.IsNullOrWhiteSpace(req.GameFolder))
            candidates.Add(Path.Combine(req.GameFolder, "play.log"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory", "play.log"));

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? ResolveOptionsIniPath(DiagnosticsRequest req)
    {
        if (!string.IsNullOrWhiteSpace(req.RunnerDir))
        {
            var runnerOpt = Path.Combine(req.RunnerDir, "options.ini");
            if (File.Exists(runnerOpt)) return runnerOpt;
        }
        if (!string.IsNullOrWhiteSpace(req.TitleDataDir))
        {
            var dataOpt = Path.Combine(req.TitleDataDir, "options.ini");
            if (File.Exists(dataOpt)) return dataOpt;
        }
        return null;
    }

    private static string? ResolveSettingsIniPath(DiagnosticsRequest req) =>
        string.IsNullOrWhiteSpace(req.TitleDataDir) ? null : Path.Combine(req.TitleDataDir, "settings.ini");

    private static void AppendIniSection(StringBuilder sb, string label, string? path, string? userProfilePath)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var text = ReadSharedText(path);
        if (string.IsNullOrWhiteSpace(text)) return;

        sb.AppendLine($"#### {label}");
        sb.AppendLine("```ini");
        sb.AppendLine(RedactSensitiveText(text.TrimEnd(), userProfilePath));
        sb.AppendLine("```");
        sb.AppendLine();
    }

    private static void AppendLogTail(StringBuilder sb, string label, string? path, int maxLines, string? userProfilePath)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var text = ReadSharedText(path);
        if (string.IsNullOrWhiteSpace(text)) return;

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var tail = lines.Skip(Math.Max(0, lines.Length - maxLines));
        sb.AppendLine($"#### {label}");
        sb.AppendLine("```text");
        sb.AppendLine(RedactSensitiveText(string.Join(Environment.NewLine, tail).TrimEnd(), userProfilePath));
        sb.AppendLine("```");
        sb.AppendLine();
    }

    private static void TryAddRedactedFile(ZipArchive archive, string entryName, string? path, string? userProfilePath)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var text = ReadSharedText(path);
        if (text == null) return;
        WriteTextEntry(archive, entryName, RedactSensitiveText(text, userProfilePath));
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string? ReadSharedText(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }
}
