using AudioDeviceDebugger.Services;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Tests;

/// <summary>Uses a scratch key under HKCU (deleted afterwards), never the app's real one.</summary>
public sealed class MicPrimingPreferencesTests : IDisposable
{
    private readonly string _keyPath = $@"Software\AudioDeviceDebugger.Tests\{Guid.NewGuid():N}";
    private const string Mic = "{0.0.1.00000000}.{c2eb659b-0283-481e-93a1-2b51c8eae488}";
    private const string OtherMic = "{0.0.1.00000000}.{5eeda2c3-c638-4ee1-9f08-12d1217f3228}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);

    [Fact]
    public void Off_unless_turned_on() =>
        Assert.False(new MicPrimingPreferences(_keyPath).IsEnabled(Mic));

    [Fact]
    public void Kept_per_mic_and_across_instances()
    {
        new MicPrimingPreferences(_keyPath).SetEnabled(Mic, true);

        var reread = new MicPrimingPreferences(_keyPath);
        Assert.True(reread.IsEnabled(Mic));
        Assert.False(reread.IsEnabled(OtherMic));
    }

    [Fact]
    public void Turning_off_removes_it()
    {
        var preferences = new MicPrimingPreferences(_keyPath);
        preferences.SetEnabled(Mic, true);
        preferences.SetEnabled(Mic, false);
        preferences.SetEnabled(OtherMic, false); // never set: no error

        Assert.False(preferences.IsEnabled(Mic));
    }
}
