using System.Runtime.InteropServices;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

/// <summary>What the Settings tab shows for one endpoint: the settings the Windows Sound control panel keeps on its
/// Advanced and Enhancements tabs.</summary>
public sealed record EndpointSettings(
    string DeviceId,
    EndpointFormat? Format,
    EndpointFormat? DriverDefaultFormat,
    IReadOnlyList<EndpointFormat> Formats,
    bool ExclusiveAllowed,
    bool ExclusivePriority,
    bool EnhancementsEnabled,
    bool HasEffects,
    SpatialAudioState? SpatialAudio = null);

public interface IEndpointSettingsService
{
    /// <summary>Reads the endpoint's settings, including which formats its driver accepts. Runs off the UI thread.</summary>
    Task<EndpointSettings> ReadAsync(string deviceId);

    /// <summary>Sets the shared-mode format. Windows restarts the endpoint's streams.</summary>
    Task SetFormatAsync(string deviceId, EndpointFormat format);

    /// <summary>"Allow applications to take exclusive control of this device".</summary>
    Task SetExclusiveAllowedAsync(string deviceId, bool allowed);

    /// <summary>"Give exclusive mode applications priority".</summary>
    Task SetExclusivePriorityAsync(string deviceId, bool priority);

    /// <summary>"Audio enhancements" (the driver's effects, APOs) on or off.</summary>
    Task SetEnhancementsEnabledAsync(string deviceId, bool enabled);
}

/// <summary>
/// Reads and writes endpoint settings through the undocumented <c>IPolicyConfig</c> (as the Windows Sound control
/// panel does): the audio service writes them, so no administrator rights are needed. Every call runs on a pool (MTA)
/// thread with its own COM objects (lesson 3).
/// </summary>
public sealed class EndpointSettingsService : IEndpointSettingsService
{
    // Undocumented endpoint keys behind the Advanced tab's exclusive-mode checkboxes: a VT_UI4 (the control panel
    // stores 0 / 1); not set means allowed / priority. Confirmed by switching ,3 off and seeing an exclusive-mode open
    // fail with AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED (see docs/design-notes.md).
    internal static readonly PropertyKey ExclusiveAllowedKey = new(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 3);
    internal static readonly PropertyKey ExclusivePriorityKey = new(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 4);

    // PKEY_AudioEndpoint_Disable_SysFx, in the FX store: 1 = enhancements off.
    internal static readonly PropertyKey DisableSysFxKey = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 5);

    // PKEY_AudioEngine_OEMFormat: the driver's default format (what "Restore Defaults" goes back to).
    private static readonly PropertyKey OemFormatKey = new(new Guid("e4870e26-3cc5-4cd2-ba46-ca0a9a70ed04"), 3);

    private const string MmDevicesKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\";

    public Task<EndpointSettings> ReadAsync(string deviceId) => Task.Run(() =>
    {
        var format = EndpointFormat.Parse(PolicyConfigClient.GetDeviceFormat(deviceId, defaultFormat: false));
        EndpointFormat? driverDefault;
        using (var reader = new EndpointPropertyReader())
        {
            driverDefault = reader.TryGetBlob(deviceId, OemFormatKey) is { } oem ? EndpointFormat.Parse(oem) : null;
        }

        var formats = new List<EndpointFormat>();
        if (format is not null)
        {
            formats.AddRange(SupportedFormats(deviceId, format));
            if (!formats.Any(f => f.SameChoiceAs(format))) formats.Add(format);
        }

        bool isOutput = deviceId.StartsWith("{0.0.0.", StringComparison.OrdinalIgnoreCase);
        return new EndpointSettings(
            deviceId,
            format,
            driverDefault,
            EndpointFormat.Distinct(formats, format),
            ExclusiveAllowed: AsFlag(PolicyConfigClient.GetPropertyValue(deviceId, false, ExclusiveAllowedKey)) ?? true,
            ExclusivePriority: AsFlag(PolicyConfigClient.GetPropertyValue(deviceId, false, ExclusivePriorityKey)) ?? true,
            EnhancementsEnabled: AsFlag(PolicyConfigClient.GetPropertyValue(deviceId, true, DisableSysFxKey)) != true,
            HasEffects: HasEffects(deviceId),
            SpatialAudio: isOutput ? SpatialAudioConfig.TryRead(deviceId) : null);
    });

    public Task SetFormatAsync(string deviceId, EndpointFormat format) =>
        Task.Run(() => PolicyConfigClient.SetDeviceFormat(deviceId, format.ToBytes(), format.ToMixFormat().ToBytes()));

    public Task SetExclusiveAllowedAsync(string deviceId, bool allowed) =>
        Task.Run(() => PolicyConfigClient.SetPropertyValue(deviceId, false, ExclusiveAllowedKey, allowed ? 1u : 0u));

    public Task SetExclusivePriorityAsync(string deviceId, bool priority) =>
        Task.Run(() => PolicyConfigClient.SetPropertyValue(deviceId, false, ExclusivePriorityKey, priority ? 1u : 0u));

    public Task SetEnhancementsEnabledAsync(string deviceId, bool enabled) =>
        Task.Run(() => PolicyConfigClient.SetPropertyValue(deviceId, true, DisableSysFxKey, enabled ? 0u : 1u));

    /// <summary>A stored flag: VT_UI4 or VT_BOOL; null when not set.</summary>
    internal static bool? AsFlag(object? value) => value switch
    {
        bool b => b,
        uint u => u != 0,
        int i => i != 0,
        _ => null,
    };

    /// <summary>The rates and depths the driver accepts in exclusive mode, at the current channel count and layout.
    /// Windows asks the same question when it lists formats; a driver or its effects can still refuse one of them as
    /// the shared-mode format (the Realtek speakers on the laptop only take 48 kHz there).</summary>
    private static List<EndpointFormat> SupportedFormats(string deviceId, EndpointFormat current)
    {
        var supported = new List<EndpointFormat>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(deviceId);
            if (device.State != DeviceState.Active) return supported;
            var client = device.AudioClient;
            try
            {
                foreach (int rate in EndpointFormat.CandidateRates)
                {
                    foreach (var (container, valid) in EndpointFormat.CandidateDepths)
                    {
                        var candidate = current.With(rate, container, valid);
                        if (IsSupported(client, candidate)) supported.Add(candidate);
                    }
                }
            }
            finally
            {
                client.Dispose();
            }
        }
        catch
        {
            // Not active, or in use exclusively by another app: only the current format is offered.
        }
        return supported;
    }

    private static bool IsSupported(AudioClient client, EndpointFormat format)
    {
        var bytes = GCHandle.Alloc(format.ToBytes(), GCHandleType.Pinned);
        try
        {
            return client.IsFormatSupported(AudioClientShareMode.Exclusive, WaveFormat.MarshalFromPtr(bytes.AddrOfPinnedObject()));
        }
        catch
        {
            return false;
        }
        finally
        {
            bytes.Free();
        }
    }

    /// <summary>Enhancements only exist where effects (APOs) are registered in the endpoint's FxProperties key.</summary>
    private static bool HasEffects(string deviceId)
    {
        if (InventoryFormat.EndpointRegistryKey(deviceId) is not { } key) return false;
        try
        {
            using var fx = Registry.LocalMachine.OpenSubKey(MmDevicesKey + key + @"\FxProperties");
            return fx is not null && InventoryFormat.HasEffects(fx.GetValueNames());
        }
        catch
        {
            return false;
        }
    }
}
