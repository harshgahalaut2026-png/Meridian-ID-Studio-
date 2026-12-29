using Meridian.Core.Configuration;
using Meridian.Core.Models;
using Xunit;

namespace Meridian.Tests;

public class SettingsFileCompatibilityTests
{
    private static JsonSettingsService Load(TempDir dir, string json)
    {
        var paths = new AppPaths(dir.Path);
        File.WriteAllText(paths.SettingsFile, json);
        return new JsonSettingsService(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance);
    }

    [Theory]
    [InlineData("{ \"Theme\": \"Dark\" }")]
    [InlineData("{ \"theme\": \"Dark\" }")]
    [InlineData("{ \"THEME\": \"Dark\" }")]
    public void Property_names_are_matched_regardless_of_case(string json)
    {
        using var dir = new TempDir();
        Assert.Equal(AppTheme.Dark, Load(dir, json).Current.Theme);
    }

    [Fact]
    public void Saved_settings_use_the_same_names_they_are_read_with()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance;
        new JsonSettingsService(paths, log).Save(new AppSettings { Theme = AppTheme.Light });
        Assert.Equal(AppTheme.Light, new JsonSettingsService(paths, log).Current.Theme);
    }

    [Fact]
    public void A_corrupt_settings_file_falls_back_to_defaults_and_is_kept_as_bad()
    {
        using var dir = new TempDir();
        var service = Load(dir, "{ not json");
        Assert.Equal(AppTheme.System, service.Current.Theme);
        Assert.True(File.Exists(new AppPaths(dir.Path).SettingsFile + ".bad"));
    }
}
