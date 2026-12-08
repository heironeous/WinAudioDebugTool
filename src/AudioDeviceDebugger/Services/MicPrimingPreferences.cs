using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>Which mics this app "primes" when they connect (see <see cref="IAudioTestService.PrimeMicAsync"/>).</summary>
public interface IMicPrimingPreferences
{
    bool IsEnabled(string endpointId);
    void SetEnabled(string endpointId, bool enabled);
}

/// <summary>
/// Keeps the "Prime mic on connect" choice per endpoint across restarts: one DWORD (1) per endpoint ID under
/// <c>HKCU\Software\AudioDeviceDebugger\PrimeMicOnConnect</c>; no value means off. Per user, no admin rights needed.
/// </summary>
public sealed class MicPrimingPreferences(string keyPath = MicPrimingPreferences.DefaultKeyPath) : IMicPrimingPreferences
{
    internal const string DefaultKeyPath = @"Software\AudioDeviceDebugger\PrimeMicOnConnect";

    public bool IsEnabled(string endpointId)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(endpointId) is int value && value != 0;
    }

    public void SetEnabled(string endpointId, bool enabled)
    {
        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
            key.SetValue(endpointId, 1, RegistryValueKind.DWord);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            key?.DeleteValue(endpointId, throwOnMissingValue: false);
        }
    }
}
