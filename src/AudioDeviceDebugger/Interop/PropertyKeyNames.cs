using System.Text.RegularExpressions;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Maps PROPERTYKEYs (fmtid + pid) to names. The bulk of the table — every documented PKEY_* / DEVPKEY_* in the
/// Windows SDK — lives in the generated <c>PropertyKeyNames.g.cs</c> (see tools/PropertyKeyNameGenerator); keys not
/// in the SDK can be added to <see cref="ManualNames"/> below.
/// </summary>
internal static partial class PropertyKeyNames
{
    /// <summary>
    /// Keys missing from the SDK metadata (e.g. undocumented MMDevAPI / driver keys). Only add an entry when its
    /// meaning is confirmed — an unknown key is shown by its raw {fmtid},pid, which is better than a wrong name.
    /// Entries here take precedence over the generated table. Use the PKEY_Area_PropertyName naming convention so
    /// <see cref="ToDisplayName"/> renders it like the SDK ones.
    /// </summary>
    private static readonly Dictionary<(Guid FormatId, int PropertyId), string> ManualNames = new()
    {
        // Undocumented MMDevAPI endpoint keys, as named by NAudio's PropertyKeys (values observed on real endpoints
        // match: "{1}.USB\VID_…" device instance path / "{2}.\\?\usb#…" device interface path).
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 2)] = "PKEY_Device_ControllerDeviceId",
        [(new Guid("233164c8-1b2c-4c7d-bc68-b671687a2567"), 1)] = "PKEY_Device_InterfaceKey",
        // Documented in Microsoft Learn INF audio engine properties, omitted from Win32 metadata winmd.
        [(new Guid("e4870e26-3cc5-4cd2-ba46-ca0a9a70ed04"), 6)] = "PKEY_AudioEngine_OEMPeriod",
    };

    /// <summary>
    /// Undocumented keys whose meaning was confirmed by comparing their values with what Windows itself reports
    /// (PnP device properties via Get-PnpDeviceProperty) across all 29 endpoints of the development machine
    /// (2026-11-11). They have no SDK symbol, so they get a display name plus a note on how it was confirmed — shown
    /// as the name's tooltip — instead of an invented PKEY_ symbol. Keys that couldn't be confirmed stay raw.
    /// </summary>
    private static readonly Dictionary<(Guid FormatId, int PropertyId), UndocumentedKey> Undocumented = new()
    {
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 6)] = new("Audio Device: Name",
            "Name of the audio device (adapter) this endpoint belongs to, as Device Manager shows it. Recorded when the "
            + "endpoint was last registered, so it can be out of date after a driver change."),
        [(new Guid("9c119480-ddc2-4954-a150-5bd240d454ad"), 1)] = new("Endpoint: Device Interface Path",
            @"The endpoint's device interface path: \\?\SWD#MMDEVAPI#<endpoint ID>#<audio render/capture interface class>."),
        [(new Guid("9c119480-ddc2-4954-a150-5bd240d454ad"), 9)] = new("Endpoint: Device Interface Path",
            @"The endpoint's device interface path (\\?\SWD#MMDEVAPI#<endpoint ID>#<interface class>) — the same "
            + "value as pid 1, kept under a second key."),
        [(new Guid("9c119480-ddc2-4954-a150-5bd240d454ad"), 2)] = new("Endpoint: Device Instance ID",
            @"The endpoint's own PnP device instance ID (SWD\MMDEVAPI\<endpoint ID>), as used by Device Manager."),
        [(new Guid("9c119480-ddc2-4954-a150-5bd240d454ad"), 10)] = new("Endpoint: Device Instance ID",
            @"The endpoint's own PnP device instance ID (SWD\MMDEVAPI\<endpoint ID>) — the same value as pid 2, kept "
            + "under a second key."),
        [(new Guid("80f111c3-b103-42e1-afb6-db7a6fa8be1f"), 0)] = new("Audio Device: Hardware ID",
            "The first hardware ID of the audio device (USB devices: vendor, product, revision and interface)."),
        [(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 3)] = new("Audio Device: Driver",
            "The audio device's driver: INF file, a hash, install section, driver version and the hardware ID it was "
            + "matched on. Recorded when the endpoint was last registered — an older version than the installed "
            + "driver means the endpoint predates the driver update."),
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 3)] = new("Endpoint: Allow Exclusive Mode",
            "Backing setting (VT_UI4: 1 allowed, 0 denied) for the Sound control panel Advanced tab checkbox 'Allow "
            + "applications to take exclusive control of this device'. Confirmed by toggling off and observing "
            + "AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED."),
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 4)] = new("Endpoint: Exclusive Mode Priority",
            "Backing setting (VT_UI4: 1 priority, 0 none) for the Sound control panel Advanced tab checkbox 'Give "
            + "exclusive mode applications priority'. Confirmed via EndpointSettingsService."),
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 11)] = new("Endpoint: Topology Filter Interface Path",
            @"The KS topology filter's device interface path ({2}.\\?\...#{6994ad04-...}\topo...), distinct from the "
            + "wave filter interface path in PKEY_Device_InterfaceKey. Verified across 10 HD Audio endpoints."),
        [(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 15)] = new("Endpoint: Last State Timestamp",
            "16-byte SYSTEMTIME recording when the endpoint's registration or state was last updated. Verified across "
            + "34 MMDevices endpoints."),
        [(new Guid("e4870e26-3cc5-4cd2-ba46-ca0a9a70ed04"), 0)] = new("Audio Engine: Shared Mix Format",
            "WAVEFORMATEXTENSIBLE blob holding the Windows audio engine's shared-mode mix format for this endpoint, "
            + "matching IAudioClient::GetMixFormat."),
        [(new Guid("e4870e26-3cc5-4cd2-ba46-ca0a9a70ed04"), 1)] = new("Audio Engine: Default Period",
            "64-bit integer in 100-ns units (e.g. 100,000 = 10.0 ms) storing the audio engine's default processing "
            + "period for this endpoint, matching IAudioClient::GetDevicePeriod."),
        [(new Guid("9dad2fed-3c19-4cde-b3c9-1bd56be25698"), 0)] = new("Audio Device: Hardware IDs",
            @"Multi-string list of PnP hardware IDs of the parent audio device. Verified against "
            + @"HKLM\SYSTEM\CurrentControlSet\Enum\...\HardwareID (18/26 exact match; remaining 8 reflect cached prior "
            + "firmware revisions)."),
        [(new Guid("9dad2fed-48d0-4651-84a3-00ffd31a81ae"), 0)] = new("Audio Device: Compatible IDs",
            @"Multi-string list of PnP compatible IDs of the parent audio device. Verified against "
            + @"HKLM\SYSTEM\CurrentControlSet\Enum\...\CompatibleIDs (22/22 exact match)."),
        [(new Guid("9dad2fed-2266-4b18-a759-47e7816c60bf"), 0)] = new("Endpoint: Topology Connector Path",
            "Multi-string listing the KS filter device interface path and Software_IO / Software_Fixed / Physical pin "
            + "chain connecting the endpoint to its hardware jack. Verified across 26 MMDevices endpoints."),
    };

    /// <summary>The display name and note for a confirmed undocumented key, or null.</summary>
    public static UndocumentedKey? TryGetUndocumented(Guid formatId, int propertyId) =>
        Undocumented.TryGetValue((formatId, propertyId), out var key) ? key : null;

    /// <summary>The SDK-style symbol for the key (e.g. "PKEY_Device_FriendlyName"), or null if unknown.</summary>
    public static string? TryGetSymbol(Guid formatId, int propertyId) =>
        ManualNames.TryGetValue((formatId, propertyId), out var manual) ? manual
        : SdkNames.TryGetValue((formatId, propertyId), out var sdk) ? sdk
        : null;

    /// <summary>The raw key as Windows prints it: "{fmtid},pid".</summary>
    public static string FormatRaw(Guid formatId, int propertyId) => $"{{{formatId}}},{propertyId}";

    private static readonly Regex WordBoundary = new(
        "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.Compiled);

    /// <summary>
    /// Turns an SDK symbol into a readable label: "PKEY_AudioEndpoint_FormFactor" → "Audio Endpoint: Form Factor",
    /// "DEVPKEY_Device_ContainerId" → "Device: Container ID".
    /// </summary>
    public static string ToDisplayName(string symbol)
    {
        string trimmed = symbol.StartsWith("DEVPKEY_", StringComparison.Ordinal) ? symbol["DEVPKEY_".Length..]
            : symbol.StartsWith("PKEY_", StringComparison.Ordinal) ? symbol["PKEY_".Length..]
            : symbol;

        var parts = trimmed.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(Humanize).ToArray();
        return parts.Length switch
        {
            0 => symbol,
            1 => parts[0],
            _ => $"{parts[0]}: {string.Join(" ", parts[1..])}",
        };

        static string Humanize(string part) => string.Join(" ",
            WordBoundary.Split(part).Select(word => word == "Id" ? "ID" : word));
    }
}

/// <summary>A readable name for an undocumented property key, and how its meaning was confirmed.</summary>
internal sealed record UndocumentedKey(string DisplayName, string Note);
