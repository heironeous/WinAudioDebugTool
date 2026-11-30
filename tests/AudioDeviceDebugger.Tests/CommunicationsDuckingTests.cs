using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class CommunicationsDuckingTests
{
    [Theory]
    [InlineData(0, DuckingPreference.MuteOthers)]
    [InlineData(1, DuckingPreference.ReduceBy80)]
    [InlineData(2, DuckingPreference.ReduceBy50)]
    [InlineData(3, DuckingPreference.DoNothing)]
    public void Registry_values_are_the_communications_tab_choices(int value, DuckingPreference expected) =>
        Assert.Equal(expected, CommunicationsDuckingService.FromRegistry(value));

    [Theory]
    [InlineData(null)]
    [InlineData(4)]
    [InlineData(-1)]
    [InlineData("2")]
    public void Missing_or_unknown_values_mean_windows_default(object? value) =>
        Assert.Equal(DuckingPreference.ReduceBy80, CommunicationsDuckingService.FromRegistry(value));

    [Fact]
    public void Choices_keep_the_control_panel_order_and_wording()
    {
        Assert.Equal(
            ["Mute all other sounds", "Reduce the volume of other sounds by 80%", "Reduce the volume of other sounds by 50%", "Do nothing"],
            CommunicationsDuckingService.All.Select(CommunicationsDuckingService.Label));
    }
}
