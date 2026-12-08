// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Tests;

public sealed class CacheCleanerServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "al-clean-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task ScanTargets_And_CleanTargetAsync_Reclaims_Cache_And_Temp_Bytes()
    {
        var isoRoot = Path.Combine(_tempDir, "isolation");
        var sandbarCache = Path.Combine(isoRoot, "sandbar", "cache");
        Directory.CreateDirectory(sandbarCache);
        File.WriteAllBytes(Path.Combine(sandbarCache, "shader.dxil"), new byte[1024]);

        var sharedCache = Path.Combine(_tempDir, "shared-cache");
        Directory.CreateDirectory(sharedCache);
        File.WriteAllBytes(Path.Combine(sharedCache, "pipe.bin"), new byte[512]);

        var fakeTemp = Path.Combine(_tempDir, "tmp");
        Directory.CreateDirectory(fakeTemp);
        File.WriteAllBytes(Path.Combine(fakeTemp, "AmericasLauncher-test.zip"), new byte[256]);
        File.WriteAllBytes(Path.Combine(fakeTemp, "unrelated-app.tmp"), new byte[256]);

        var profiles = new[] { new RunnerProfile { Id = "sandbar", Name = "SandBar" } };
        var targets = CacheCleanerService.ScanTargets(profiles, isoRoot, sharedCache, fakeTemp);

        var isoTarget = Assert.Single(targets, t => t.Kind == CleanTargetKind.IsolatedRunnerCache);
        Assert.Equal(1024, isoTarget.SizeBytes);

        var cleanIso = await CacheCleanerService.CleanTargetAsync(isoTarget);
        Assert.Equal(1, cleanIso.DeletedFiles);
        Assert.Equal(1024, cleanIso.ReclaimedBytes);
        Assert.Empty(Directory.GetFiles(sandbarCache));

        var tmpTarget = Assert.Single(targets, t => t.Kind == CleanTargetKind.LauncherTempFiles);
        var cleanTmp = await CacheCleanerService.CleanTargetAsync(tmpTarget);
        Assert.Equal(1, cleanTmp.DeletedFiles);
        Assert.False(File.Exists(Path.Combine(fakeTemp, "AmericasLauncher-test.zip")));
        Assert.True(File.Exists(Path.Combine(fakeTemp, "unrelated-app.tmp")));
    }

    [Fact]
    public async Task IsSafeToClean_And_CleanTargetAsync_Strictly_Exclude_Saves_And_Data_Folders()
    {
        var savesDir = Path.Combine(_tempDir, "saves");
        var dataDir = Path.Combine(_tempDir, "data");
        var parentWithSaves = Path.Combine(_tempDir, "runner");
        Directory.CreateDirectory(savesDir);
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(parentWithSaves, "saves"));
        File.WriteAllText(Path.Combine(savesDir, "slot.sav"), "precious");

        Assert.False(CacheCleanerService.IsSafeToClean(savesDir));
        Assert.False(CacheCleanerService.IsSafeToClean(dataDir));
        Assert.False(CacheCleanerService.IsSafeToClean(parentWithSaves));
        Assert.False(CacheCleanerService.IsSafeToClean(Path.GetPathRoot(_tempDir)));

        var unsafeTarget = new CleanTarget("bad", "Bad", savesDir, CleanTargetKind.RunnerLocalCache, 10, 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CacheCleanerService.CleanTargetAsync(unsafeTarget));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(savesDir, "slot.sav")));
    }
}
