// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class IsolationServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-iso-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void GetIsolatedCacheDir_Separates_Runners_And_Rejects_Traversal()
    {
        var a = IsolationService.GetIsolatedCacheDir("sandbar", _tempDir);
        var b = IsolationService.GetIsolatedCacheDir("revictory", _tempDir);
        Assert.NotEqual(a, b);
        Assert.Contains("sandbar", a);
        Assert.Throws<ArgumentException>(() => IsolationService.GetIsolatedCacheDir("../evil", _tempDir));
    }

    [Fact]
    public async Task Snapshot_Backup_And_Restore_Preserves_Exact_Save_Tree()
    {
        var saves = Path.Combine(_tempDir, "game", "saves");
        Directory.CreateDirectory(Path.Combine(saves, "slot1"));
        File.WriteAllText(Path.Combine(saves, "slot1", "SGTA60001"), "original-save-data");

        var snap = await IsolationService.CreateSaveSnapshotAsync("sandbar", saves, "pre-test", _tempDir);
        Assert.True(File.Exists(snap.FilePath));

        var list = IsolationService.ListSnapshots("sandbar", _tempDir);
        Assert.Single(list);
        Assert.Equal("pre-test", list[0].Label);

        // Mutate saves and ensure restore puts original tree back.
        File.WriteAllText(Path.Combine(saves, "slot1", "SGTA60001"), "corrupted");
        File.WriteAllText(Path.Combine(saves, "extra.bin"), "junk");

        await IsolationService.RestoreSaveSnapshotAsync(snap.FilePath, saves);
        Assert.Equal("original-save-data", File.ReadAllText(Path.Combine(saves, "slot1", "SGTA60001")));
        Assert.False(File.Exists(Path.Combine(saves, "extra.bin")));
    }

    [Fact]
    public async Task ImportSaveZipAsync_Blocks_ZipSlip_Without_Touching_Existing_Saves()
    {
        var saves = Path.Combine(_tempDir, "saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, "keep.dat"), "safe");

        var evilZip = Path.Combine(_tempDir, "evil.zip");
        using (var arc = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = arc.CreateEntry("saves/../../escape.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("bad");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => IsolationService.ImportSaveZipAsync(evilZip, saves));
        Assert.Equal("safe", File.ReadAllText(Path.Combine(saves, "keep.dat")));
    }
}
