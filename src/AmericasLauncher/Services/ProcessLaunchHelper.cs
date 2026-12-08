// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// Helpers for safe process argument formatting, collision-free temp files,
/// CNF script pause detection, and off-UI-thread zip extraction with path-traversal guards.
/// </summary>
public static partial class ProcessLaunchHelper
{
    [GeneratedRegex(@"^exit\s+-?\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExitCodeLineRegex();

    public static string FormatLaunchArguments(string template, string gameFolder, string gameExe, string? extraArgs = null)
    {
        var baseArgs = (template ?? "")
            .Replace("{gameFolder}", (gameFolder ?? "").TrimEnd('\\', '/'))
            .Replace("{gameExe}", gameExe ?? "");

        var extra = (extraArgs ?? "").Trim();
        if (extra.Length == 0) return baseArgs;
        return string.IsNullOrWhiteSpace(baseArgs) ? extra : baseArgs.TrimEnd() + " " + extra;
    }

    public static string CreateTempFilePath(string prefix, string extension)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        return Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}{ext}");
    }

    public static string BuildSafeCmdInvocation(string scriptPath) =>
        $"/d /c \"\"{scriptPath}\"\"";

    /// <summary>
    /// Detects the end-of-run sentinel lines emitted by CNF batch scripts ("exit 0" or Windows pause prompt
    /// "Press any key to continue...") without matching arbitrary game log lines that mention "press any key".
    /// </summary>
    public static bool IsCnfScriptPauseLine(string plainLine)
    {
        var t = (plainLine ?? "").Trim();
        if (t.Length == 0) return false;
        if (ExitCodeLineRegex().IsMatch(t)) return true;
        return t.StartsWith("Press any key to continue", StringComparison.OrdinalIgnoreCase);
    }

    public static Task<int> ExtractZipSafeAsync(
        string zipPath,
        string destinationDir,
        Func<string, bool>? skipIfExists = null,
        string? stripPrefix = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDir);
            var root = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            var normalizedPrefix = (stripPrefix ?? "").Replace('\\', '/').TrimStart('/');
            var count = 0;

            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (normalizedPrefix.Length > 0)
                {
                    if (!rel.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    rel = rel[normalizedPrefix.Length..];
                }
                if (rel.Length == 0) continue;

                var target = Path.GetFullPath(Path.Combine(destinationDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("unsafe path in the zip: " + entry.FullName);

                if (rel.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                if (skipIfExists != null && skipIfExists(rel) && File.Exists(target))
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                count++;
            }

            return count;
        }, ct);
    }
}
