using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("0.10.0", "0.11.0", -1)]
    [InlineData("v0.11.0", "0.11.0", 0)]
    [InlineData("1.0.0", "0.99.9", 1)]
    [InlineData("0.11.0-beta.1", "0.11.0", -1)]
    [InlineData("0.11.0", "0.11.0-rc.1", 1)]
    public void CompareVersions_orders_semver_correctly(string current, string latest, int expectedSign)
    {
        int cmp = UpdateCheckService.CompareVersions(current, latest);
        Assert.Equal(expectedSign, Math.Sign(cmp));
    }

    [Fact]
    public void ParseLatestReleaseJson_detects_available_update()
    {
        const string json = """
        {
          "tag_name": "v0.15.0",
          "html_url": "https://github.com/heironeous/WinAudioDebugTool/releases/tag/v0.15.0"
        }
        """;

        var result = UpdateCheckService.ParseLatestReleaseJson(json, "0.14.2");

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.15.0", result.LatestVersion);
        Assert.Equal("https://github.com/heironeous/WinAudioDebugTool/releases/tag/v0.15.0", result.ReleaseUrl);
        Assert.Contains("v0.15.0", result.Message);
    }

    [Fact]
    public void ParseLatestReleaseJson_reports_up_to_date_when_equal_or_newer()
    {
        const string json = """{ "tag_name": "v0.14.0", "html_url": "https://example.invalid/release" }""";

        var same = UpdateCheckService.ParseLatestReleaseJson(json, "0.14.0");
        var newer = UpdateCheckService.ParseLatestReleaseJson(json, "0.15.0");

        Assert.Equal(UpdateCheckStatus.UpToDate, same.Status);
        Assert.Equal(UpdateCheckStatus.UpToDate, newer.Status);
    }

    [Fact]
    public void ParseLatestReleaseJson_handles_malformed_or_missing_tag()
    {
        Assert.Equal(UpdateCheckStatus.Error, UpdateCheckService.ParseLatestReleaseJson("{}", "0.14.0").Status);
        Assert.Equal(UpdateCheckStatus.Error, UpdateCheckService.ParseLatestReleaseJson("not json", "0.14.0").Status);
    }
}
