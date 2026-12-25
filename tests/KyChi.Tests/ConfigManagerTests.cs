using KyChi.Models;
using KyChi.Services;
using Xunit;

namespace KyChi.Tests;

public sealed class ConfigManagerTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"KyChiTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup race.
        }
    }

    [Fact]
    public void UpsertAndReloadProfile_PersistsCleanJsonToDisk()
    {
        var manager = new ConfigManager(_tempDir);

        var created = manager.UpsertProfile(new ConsoleProfile
        {
            Nickname = "  Living Room PS5  ",
            ChiakiProfileName = "LivingRoom",
            ConsoleModel = "ps5 pro",
            AccentTheme = "VIOLET",
            FullscreenOverride = true,
            Notes = "Wired LAN • HDR"
        });

        Assert.False(string.IsNullOrWhiteSpace(created.Id));
        Assert.Equal("Living Room PS5", created.Nickname);
        Assert.Equal("LivingRoom", created.ChiakiProfileName);
        Assert.Equal("PS5 Pro", created.ConsoleModel);
        Assert.Equal("violet", created.AccentTheme);

        // Reload in a brand-new ConfigManager instance to confirm disk persistence
        var reloaded = new ConfigManager(_tempDir).GetSnapshot();
        var stored = Assert.Single(reloaded.Profiles);
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal("Living Room PS5", stored.Nickname);
        Assert.Equal("LivingRoom", stored.ChiakiProfileName);
        Assert.True(stored.FullscreenOverride);
    }

    [Fact]
    public void RecordProfileLaunched_UpdatesTimestampAndPlayCount()
    {
        var manager = new ConfigManager(_tempDir);
        var created = manager.UpsertProfile(new ConsoleProfile
        {
            Nickname = "Office PS5",
            ChiakiProfileName = "Office"
        });

        var launchTime = new DateTimeOffset(2026, 12, 24, 22, 30, 0, TimeSpan.Zero);
        var updated = manager.RecordProfileLaunched(created.Id, launchTime);

        Assert.NotNull(updated);
        Assert.Equal(1, updated!.PlayCount);
        Assert.Equal(launchTime, updated.LastPlayedAt);
    }

    [Fact]
    public void ImportAndDeleteCoverImage_CopiesAndCleansUpCoverFile()
    {
        var manager = new ConfigManager(_tempDir);
        var profile = manager.UpsertProfile(new ConsoleProfile { Nickname = "Bedroom PS4" });

        var sourceImage = Path.Combine(_tempDir, "sample-banner.png");
        File.WriteAllBytes(sourceImage, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var coverFileName = manager.ImportCoverImage(sourceImage, profile.Id);
        var storedCoverPath = Path.Combine(manager.CoversDirectory, coverFileName);

        Assert.True(File.Exists(storedCoverPath));
        Assert.Equal(coverFileName, manager.GetSnapshot().Profiles[0].CoverFileName);

        Assert.True(manager.DeleteProfile(profile.Id));
        Assert.Empty(manager.GetSnapshot().Profiles);
        Assert.False(File.Exists(storedCoverPath));
    }

    [Fact]
    public void CorruptConfigJson_CreatesBackupAndRecoversGracefully()
    {
        var configPath = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(configPath, "{ invalid json :::");

        var manager = new ConfigManager(_tempDir);
        var snapshot = manager.GetSnapshot();

        Assert.NotNull(snapshot);
        Assert.Empty(snapshot.Profiles);
        Assert.Contains(Directory.GetFiles(_tempDir), f => f.Contains(".corrupt-", StringComparison.OrdinalIgnoreCase));
    }
}
