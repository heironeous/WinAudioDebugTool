using AudioDeviceDebugger.Interop;

namespace AudioDeviceDebugger.Services;

/// <summary>Battery percentage reported by Windows for a Bluetooth headset paired directly with the PC.</summary>
public sealed record BluetoothBatteryInfo(int Percent, string? SourceInstanceId)
{
    public string DisplayText => BluetoothBatteryFormat.FormatPercent(Percent);
    public string Glyph => BluetoothBatteryFormat.GlyphFor(Percent);
    public bool IsLow => BluetoothBatteryFormat.IsLow(Percent);
    public string ToolTip =>
        "Battery level reported by Windows Bluetooth PnP properties (DEVPKEY_Bluetooth_Battery). Only available for headsets paired directly with Windows, not behind USB dongles.";
}

/// <summary>Pure validation and formatting helpers for Bluetooth battery readings.</summary>
public static class BluetoothBatteryFormat
{
    public const int LowThresholdPercent = 20;

    /// <summary>Returns <paramref name="raw"/> when in 0–100%, or null for missing/invalid sentinel values (e.g. 255).</summary>
    public static int? ParsePercent(byte? raw) => raw is >= 0 and <= 100 ? raw.Value : null;

    public static bool IsLow(int percent) => percent <= LowThresholdPercent;

    public static string FormatPercent(int percent) => $"{Math.Clamp(percent, 0, 100)}%";

    public static string FormatInventoryValue(int percent) =>
        IsLow(percent) ? $"{FormatPercent(percent)} (Low)" : FormatPercent(percent);

    /// <summary>Segoe MDL2 Assets battery icon corresponding to 0–100% charge.</summary>
    public static string GlyphFor(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        int step = (int)Math.Round(clamped / 10.0); // 0..10 -> \uE850..\uE85A
        return char.ConvertFromUtf32(0xE850 + Math.Clamp(step, 0, 10));
    }
}

/// <summary>
/// Reads <c>DEVPKEY_Bluetooth_Battery</c> (<c>{104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2</c>) for Bluetooth audio
/// endpoints via cfgmgr32. Checks direct ancestors first, then present Bluetooth sibling nodes in the same
/// <c>DEVPKEY_Device_ContainerId</c> (since Windows often attaches the battery property to the HFP/LE GATT node
/// rather than the audio wave node). Never throws; returns null for non-Bluetooth devices or USB dongles.
/// </summary>
public static class BluetoothBatteryService
{
    private static readonly Guid ComputerContainerId = new("00000000-0000-0000-ffff-ffffffffffff");
    private static readonly string[] BluetoothEnumerators = { "BTHENUM", "BTHHFENUM", "BTHLE", "BTHLEDEVICE" };

    public static BluetoothBatteryInfo? TryReadBattery(string endpointId)
    {
        try
        {
            var endpoint = DeviceNode.Find(@"SWD\MMDEVAPI\" + endpointId);
            if (endpoint is null) return null;

            foreach (var node in endpoint.SelfAndAncestors())
            {
                if (BluetoothBatteryFormat.ParsePercent(node.GetByte(DeviceNode.Keys.BluetoothBattery)) is { } pct)
                {
                    return new BluetoothBatteryInfo(pct, node.InstanceId);
                }
            }

            // Look up sibling Bluetooth nodes sharing the headset's physical ContainerId (e.g. HFP Audio Gateway or LE Battery Service).
            var device = endpoint.Parent();
            var containerId = endpoint.GetGuid(DeviceNode.Keys.ContainerId)
                ?? device?.GetGuid(DeviceNode.Keys.ContainerId);
            if (containerId is not { } cid || cid == Guid.Empty || cid == ComputerContainerId)
                return null;

            bool isBt = device is not null && InventoryFormat.IsBluetooth(device.SelfAndAncestors().Select(n => n.InstanceId));
            if (!isBt) return null;

            foreach (string enumerator in BluetoothEnumerators)
            {
                foreach (string instanceId in DeviceNode.InstanceIdsForEnumerator(enumerator, presentOnly: true))
                {
                    var candidate = DeviceNode.Find(instanceId);
                    if (candidate is null) continue;
                    if (candidate.GetGuid(DeviceNode.Keys.ContainerId) != cid) continue;
                    if (BluetoothBatteryFormat.ParsePercent(candidate.GetByte(DeviceNode.Keys.BluetoothBattery)) is { } pct)
                    {
                        return new BluetoothBatteryInfo(pct, candidate.InstanceId);
                    }
                }
            }
        }
        catch
        {
            // Never fail device selection or inventory because a PnP node disappeared.
        }
        return null;
    }
}
