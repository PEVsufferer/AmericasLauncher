// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text;

namespace AmericasLauncher.Services;

public sealed record SaveSnapshotInfo(
    string RunnerId,
    string FilePath,
    string Label,
    DateTimeOffset CreatedUtc,
    long SizeBytes);

/// <summary>
/// Per-runner shader/pipeline cache isolation and atomic save snapshot backup/restore/import/export.
/// </summary>
public static class IsolationService
{
    public static string IsolationRoot(string? rootOverride = null) =>
        Path.Combine(string.IsNullOrWhiteSpace(rootOverride) ? Paths.Root : rootOverride, "isolation");

    public static string SnapshotsRoot(string? rootOverride = null) =>
        Path.Combine(string.IsNullOrWhiteSpace(rootOverride) ? Paths.Root : rootOverride, "snapshots");

    public static string GetIsolatedCacheDir(string runnerId, string? rootOverride = null)
    {
        var safeId = ValidateId(runnerId);
        return Path.Combine(IsolationRoot(rootOverride), safeId, "cache");
    }

    public static string GetSnapshotsDir(string runnerId, string? rootOverride = null)
    {
        var safeId = ValidateId(runnerId);
        return Path.Combine(SnapshotsRoot(rootOverride), safeId);
    }

    public static IReadOnlyList<SaveSnapshotInfo> ListSnapshots(string runnerId, string? rootOverride = null)
    {
        var dir = GetSnapshotsDir(runnerId, rootOverride);
        if (!Directory.Exists(dir)) return Array.Empty<SaveSnapshotInfo>();

        var list = new List<SaveSnapshotInfo>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var stem = Path.GetFileNameWithoutExtension(file);
            var label = stem;
            var sep = stem.IndexOf('_');
            if (sep > 0 && sep + 1 < stem.Length)
                label = stem[(sep + 1)..];
            list.Add(new SaveSnapshotInfo(runnerId, file, label, info.CreationTimeUtc, info.Length));
        }

        return list.OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<SaveSnapshotInfo> CreateSaveSnapshotAsync(
        string runnerId,
        string savesDir,
        string label = "manual",
        string? rootOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(savesDir) || !Directory.Exists(savesDir))
            throw new DirectoryNotFoundException($"Saves directory not found: {savesDir}");

        var safeId = ValidateId(runnerId);
        var safeLabel = SanitizeLabel(label);
        var snapDir = GetSnapshotsDir(safeId, rootOverride);
        Directory.CreateDirectory(snapDir);

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var finalPath = Path.Combine(snapDir, $"{stamp}_{safeLabel}.zip");
        var tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create);
                foreach (var file in Directory.EnumerateFiles(savesDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(savesDir, file).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, "saves/" + rel, CompressionLevel.Optimal);
                }
            }, ct);

            File.Move(tempPath, finalPath, overwrite: true);
            var fi = new FileInfo(finalPath);
            return new SaveSnapshotInfo(safeId, finalPath, safeLabel, fi.CreationTimeUtc, fi.Length);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
        }
    }

    public static async Task RestoreSaveSnapshotAsync(
        string snapshotZipPath,
        string targetSavesDir,
        CancellationToken ct = default)
    {
        if (!File.Exists(snapshotZipPath))
            throw new FileNotFoundException("Snapshot zip not found.", snapshotZipPath);

        await ImportSaveZipAsync(snapshotZipPath, targetSavesDir, ct);
    }

    public static async Task ImportSaveZipAsync(
        string sourceZipPath,
        string targetSavesDir,
        CancellationToken ct = default)
    {
        if (!File.Exists(sourceZipPath))
            throw new FileNotFoundException("Save zip not found.", sourceZipPath);
        if (string.IsNullOrWhiteSpace(targetSavesDir))
            throw new ArgumentException("Target saves directory is required.", nameof(targetSavesDir));

        var hasSavesPrefix = await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(sourceZipPath);
            return zip.Entries.Any(e => e.FullName.Replace('\\', '/').TrimStart('/').StartsWith("saves/", StringComparison.OrdinalIgnoreCase));
        }, ct);

        var staging = $"{targetSavesDir.TrimEnd('\\', '/')}.staging-{Guid.NewGuid():N}";
        var rollback = $"{targetSavesDir.TrimEnd('\\', '/')}.rollback-{Guid.NewGuid():N}";

        try
        {
            var extracted = await ProcessLaunchHelper.ExtractZipSafeAsync(
                sourceZipPath,
                staging,
                stripPrefix: hasSavesPrefix ? "saves/" : null,
                ct: ct);

            if (extracted == 0)
                throw new InvalidDataException("The archive does not contain any save files.");

            var parent = Path.GetDirectoryName(Path.GetFullPath(targetSavesDir));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            if (Directory.Exists(targetSavesDir))
                Directory.Move(targetSavesDir, rollback);

            try
            {
                Directory.Move(staging, targetSavesDir);
            }
            catch
            {
                if (Directory.Exists(rollback) && !Directory.Exists(targetSavesDir))
                    Directory.Move(rollback, targetSavesDir);
                throw;
            }

            if (Directory.Exists(rollback))
                RunnerService.DeleteDirectorySafe(rollback);
        }
        finally
        {
            try { if (Directory.Exists(staging)) RunnerService.DeleteDirectorySafe(staging); } catch { /* best effort */ }
        }
    }

    public static async Task ExportSaveSnapshotAsync(string savesDir, string destinationZipPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(savesDir) || !Directory.Exists(savesDir))
            throw new DirectoryNotFoundException($"Saves directory not found: {savesDir}");

        var dir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tempPath = $"{destinationZipPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create);
                foreach (var file in Directory.EnumerateFiles(savesDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(savesDir, file).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, "saves/" + rel, CompressionLevel.Optimal);
                }
            }, ct);
            File.Move(tempPath, destinationZipPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
        }
    }

    private static string ValidateId(string runnerId)
    {
        if (!RunnerRegistryService.ValidateRunnerId(runnerId))
            throw new ArgumentException($"Invalid runner id '{runnerId}'.", nameof(runnerId));
        return runnerId;
    }

    private static string SanitizeLabel(string label)
    {
        var sb = new StringBuilder();
        foreach (var c in (label ?? "manual").Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            else if (c == ' ') sb.Append('-');
        }
        var clean = sb.ToString().Trim('-');
        return clean.Length == 0 ? "manual" : (clean.Length > 32 ? clean[..32] : clean);
    }
}
