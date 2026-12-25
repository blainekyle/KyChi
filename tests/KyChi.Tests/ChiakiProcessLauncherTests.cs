using KyChi.Models;
using KyChi.Services;
using Xunit;

namespace KyChi.Tests;

public sealed class ChiakiProcessLauncherTests
{
    [Fact]
    public void BuildArguments_NamedProfileWithFullscreenAndStreamExit_BuildsExpectedFlags()
    {
        var profile = new ConsoleProfile
        {
            Nickname = "Main PS5",
            ChiakiProfileName = "PS5-Main"
        };
        var prefs = new LauncherPreferences
        {
            Fullscreen = true,
            ExitChiakiOnStreamEnd = true
        };

        var args = ChiakiProcessLauncher.BuildArguments(profile, prefs);

        Assert.Equal(["--profile", "PS5-Main", "--fullscreen", "--exit-app-on-stream-exit"], args);
    }

    [Fact]
    public void BuildArguments_DefaultEmptyProfile_OmitsProfileFlag()
    {
        var profile = new ConsoleProfile
        {
            Nickname = "Default Console",
            ChiakiProfileName = ""
        };
        var prefs = new LauncherPreferences
        {
            Fullscreen = false,
            ExitChiakiOnStreamEnd = true
        };

        var args = ChiakiProcessLauncher.BuildArguments(profile, prefs);

        Assert.Equal(["--exit-app-on-stream-exit"], args);
    }

    [Fact]
    public void BuildArguments_PerProfileFullscreenOverride_OverridesGlobalPreference()
    {
        var profile = new ConsoleProfile
        {
            Nickname = "Windowed PS4",
            ChiakiProfileName = "PS4",
            FullscreenOverride = false
        };
        var prefs = new LauncherPreferences
        {
            Fullscreen = true,
            ExitChiakiOnStreamEnd = false
        };

        var args = ChiakiProcessLauncher.BuildArguments(profile, prefs);

        Assert.Equal(["--profile", "PS4"], args);
    }

    [Fact]
    public void FormatCommandPreview_QuotesArgumentsWithSpaces()
    {
        var preview = ChiakiProcessLauncher.FormatCommandPreview(
            @"C:\Program Files\chiaki-ng\chiaki.exe",
            ["--profile", "Living Room PS5", "--fullscreen"]);

        Assert.Equal("chiaki.exe --profile \"Living Room PS5\" --fullscreen", preview);
    }
}
