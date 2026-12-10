using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class BluetoothBatteryTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData((byte)0, 0)]
    [InlineData((byte)55, 55)]
    [InlineData((byte)100, 100)]
    [InlineData((byte)101, null)]
    [InlineData((byte)255, null)]
    public void ParsePercent_AcceptsOnlyZeroThroughHundred(byte? raw, int? expected) =>
        Assert.Equal(expected, BluetoothBatteryFormat.ParsePercent(raw));

    [Theory]
    [InlineData(0, true, "0% (Low)", "\uE850")]
    [InlineData(20, true, "20% (Low)", "\uE852")]
    [InlineData(21, false, "21%", "\uE852")]
    [InlineData(85, false, "85%", "\uE858")]
    [InlineData(100, false, "100%", "\uE85A")]
    public void Formatting_AndGlyph_ReflectChargeLevel(int pct, bool expectedLow, string expectedInventory, string expectedGlyph)
    {
        Assert.Equal(expectedLow, BluetoothBatteryFormat.IsLow(pct));
        Assert.Equal(expectedInventory, BluetoothBatteryFormat.FormatInventoryValue(pct));
        Assert.Equal(expectedGlyph, BluetoothBatteryFormat.GlyphFor(pct));
    }
}
