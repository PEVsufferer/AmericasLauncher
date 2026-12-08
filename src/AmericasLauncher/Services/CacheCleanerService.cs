// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public enum CleanTargetKind
{
    IsolatedRunnerCache,
    SharedVictoryCache,
    RunnerLocalCache,
    LauncherTempFiles,
    StalePrevBuild
}

public sealed record CleanTarget(
    string Id,
    string Label,
    string Path,
    CleanTargetKind Kind,
    long SizeBytes,
    int FileCount);

public sealed record CleanResult(
    int DeletedFiles,
    long ReclaimedBytes,
    IReadOnlyList<string> Errors);

/// <summary>
/// Scans and safely wipes per-port shader caches, launcher %TEMP% leftovers, and stale *_prev build folders
/// while strictly excluding saves/ and data/ directories.
/// </summary>
public static class CacheCleanerService
{
    public static IReadOnlyList<CleanTarget> ScanTargets(
        IEnumerable<RunnerProfile> profiles,
        string? isolationRoot = null,
        string? sharedVictoryCache = null,
        string? tempDir = null,
        IEnumerable<(string Name, string Folder)>? extraRunnerFolders = null)
    {
        var results = new List<CleanTarget>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDirTarget(string id, string label, string dir, CleanTargetKind kind)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            var full = Path.GetFullPath(dir);
            if (!seenPaths.Add(full) || !IsSafeToClean(full)) return;
            var (bytes, count) = MeasureDirectory(full);
            results.Add(new CleanTarget(id, label, full, kind, bytes, count));
        }

        var shared = string.IsNullOrWhiteSpace(sharedVictoryCache)
            ? RunnerService.PipelineCacheDir
            : sharedVictoryCache;
        TryAddDirTarget("shared-victory-cache", "Shared Pipeline / Shader Cache", shared, CleanTargetKind.SharedVictoryCache);

        var isoBase = string.IsNullOrWhiteSpace(isolationRoot)
            ? IsolationService.IsolationRoot()
            : isolationRoot;

        foreach (var p in profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Id)) continue;
            if (RunnerRegistryService.ValidateRunnerId(p.Id))
            {
                var isoCache = Path.Combine(isoBase, p.Id, "cache");
                TryAddDirTarget($"iso:{p.Id}", $"{p.Name} — Isolated Shader Cache", isoCache, CleanTargetKind.IsolatedRunnerCache);
            }

            var sourceDir = RunnerService.SourceDir(p);
            if (Directory.Exists(sourceDir))
            {
                TryAddDirTarget($"local:{p.Id}", $"{p.Name} — Local Cache", Path.Combine(sourceDir, "cache"), CleanTargetKind.RunnerLocalCache);
                try
                {
                    foreach (var prev in Directory.EnumerateDirectories(sourceDir, "*_prev", SearchOption.TopDirectoryOnly))
                        TryAddDirTarget($"prev:{p.Id}:{Path.GetFileName(prev)}", $"{p.Name} — Stale Build ({Path.GetFileName(prev)})", prev, CleanTargetKind.StalePrevBuild);
                }
                catch { /* ignore */ }
            }
        }

        if (extraRunnerFolders != null)
        {
            foreach (var (name, folder) in extraRunnerFolders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                TryAddDirTarget($"extra:{name}", $"{name} — Cache", Path.Combine(folder, "cache"), CleanTargetKind.RunnerLocalCache);
            }
        }

        var tmp = string.IsNullOrWhiteSpace(tempDir) ? Path.GetTempPath() : tempDir;
        if (Directory.Exists(tmp))
        {
            var (tmpBytes, tmpCount) = MeasureTempEntries(tmp);
            if (tmpCount > 0)
                results.Add(new CleanTarget("launcher-temp", "Launcher Temp Files (AmericasLauncher-*)", Path.GetFullPath(tmp), CleanTargetKind.LauncherTempFiles, tmpBytes, tmpCount));
        }

        return results;
    }

    public static bool IsSafeToClean(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;

        string full;
        try { full = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return false; }

        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return false;

        var leaf = Path.GetFileName(full);
        if (string.Equals(leaf, "saves", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leaf, "data", StringComparison.OrdinalIgnoreCase))
            return false;

        if (Directory.Exists(full))
        {
            try
            {
                if (Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(d =>
                    {
                        var name = Path.GetFileName(d);
                        return string.Equals(name, "saves", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(name, "data", StringComparison.OrdinalIgnoreCase);
                    }))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<CleanResult> CleanTargetAsync(CleanTarget target, CancellationToken ct = default)
    {
        if (target.Kind == CleanTargetKind.LauncherTempFiles)
            return await CleanTempFilesAsync(target.Path, ct);

        if (!IsSafeToClean(target.Path))
            throw new InvalidOperationException($"Refusing to clean protected path (may contain saves/data): {target.Path}");

        return await Task.Run(() =>
        {
            if (!Directory.Exists(target.Path))
                return new CleanResult(0, 0, Array.Empty<string>());

            var deleted = 0;
            long reclaimed = 0;
            var errors = new List<string>();

            foreach (var file in Directory.EnumerateFiles(target.Path, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var len = new FileInfo(file).Length;
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    deleted++;
                    reclaimed += len;
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }

            foreach (var dir in Directory.EnumerateDirectories(target.Path, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch { /* best effort */ }
            }

            if (target.Kind == CleanTargetKind.StalePrevBuild && errors.Count == 0)
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(target.Path).Any())
                        Directory.Delete(target.Path);
                }
                catch { /* best effort */ }
            }

            return new CleanResult(deleted, reclaimed, errors);
        }, ct);
    }

    public static Task<CleanResult> CleanTempFilesAsync(string? tempDir = null, CancellationToken ct = default)
    {
        var dir = string.IsNullOrWhiteSpace(tempDir) ? Path.GetTempPath() : tempDir;
        return Task.Run(() =>
        {
            if (!Directory.Exists(dir))
                return new CleanResult(0, 0, Array.Empty<string>());

            var deleted = 0;
            long reclaimed = 0;
            var errors = new List<string>();

            foreach (var entry in Directory.EnumerateFileSystemEntries(dir, "AmericasLauncher-*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (Directory.Exists(entry))
                    {
                        if (!IsSafeToClean(entry)) continue;
                        var (b, c) = MeasureDirectory(entry);
                        RunnerService.DeleteDirectorySafe(entry);
                        deleted += c;
                        reclaimed += b;
                    }
                    else if (File.Exists(entry))
                    {
                        var len = new FileInfo(entry).Length;
                        File.SetAttributes(entry, FileAttributes.Normal);
                        File.Delete(entry);
                        deleted++;
                        reclaimed += len;
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(entry)}: {ex.Message}");
                }
            }

            return new CleanResult(deleted, reclaimed, errors);
        }, ct);
    }

    private static (long Bytes, int Count) MeasureDirectory(string dir)
    {
        long bytes = 0;
        var count = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                count++;
                try { bytes += new FileInfo(file).Length; } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
        return (bytes, count);
    }

    private static (long Bytes, int Count) MeasureTempEntries(string tempDir)
    {
        long bytes = 0;
        var count = 0;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(tempDir, "AmericasLauncher-*", SearchOption.TopDirectoryOnly))
            {
                if (Directory.Exists(entry))
                {
                    var (b, c) = MeasureDirectory(entry);
                    bytes += b;
                    count += c;
                }
                else if (File.Exists(entry))
                {
                    count++;
                    try { bytes += new FileInfo(entry).Length; } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }
        return (bytes, count);
    }
}
