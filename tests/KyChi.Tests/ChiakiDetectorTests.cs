using KyChi.Services;
using Xunit;

namespace KyChi.Tests;

public sealed class ChiakiDetectorTests : IDisposable
{
    private readonly string _tempDir;

    public ChiakiDetectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"KyChiDetectTests_{Guid.NewGuid():N}");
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
            // Ignore cleanup race.
        }
    }

    [Fact]
    public void OfficialConstants_PointToUpstreamChiakiNgOnly()
    {
        Assert.Equal("https://github.com/chiaki-ng/chiaki-ng/releases", ChiakiDetector.OfficialReleasesUrl);
        Assert.Equal("StreetPea.chiaki-ng", ChiakiDetector.WingetPackageId);
    }

    [Fact]
    public void Detect_WithValidCustomOverrideFile_ResolvesOverrideImmediately()
    {
        var fakeChiaki = Path.Combine(_tempDir, "chiaki.exe");
        File.WriteAllBytes(fakeChiaki, [0x4D, 0x5A]);

        var detector = new ChiakiDetector();
        var result = detector.Detect(fakeChiaki);

        Assert.True(result.IsInstalled);
        Assert.Equal(Path.GetFullPath(fakeChiaki), result.ExecutablePath);
        Assert.Equal("Custom path override", result.DetectionSource);
        Assert.False(result.IsOverrideInvalid);
    }

    [Fact]
    public void Detect_WithValidCustomDirectoryOverride_FindsChiakiExeInsideFolder()
    {
        var fakeChiaki = Path.Combine(_tempDir, "chiaki.exe");
        File.WriteAllBytes(fakeChiaki, [0x4D, 0x5A]);

        var detector = new ChiakiDetector();
        var result = detector.Detect(_tempDir);

        Assert.True(result.IsInstalled);
        Assert.Equal(Path.GetFullPath(fakeChiaki), result.ExecutablePath);
        Assert.Equal("Custom directory override", result.DetectionSource);
    }

    [Fact]
    public void Detect_WithMissingOverridePath_FlagsInvalidOverride()
    {
        var missingPath = Path.Combine(_tempDir, "does-not-exist", "chiaki.exe");
        var detector = new ChiakiDetector();
        var result = detector.Detect(missingPath);

        Assert.True(result.IsOverrideInvalid);
        Assert.Equal(missingPath, result.ConfiguredOverridePath);
    }
}
