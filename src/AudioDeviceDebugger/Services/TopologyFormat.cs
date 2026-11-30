using System.Globalization;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>Turns an endpoint's device topology into the Driver tab's rows and the Settings tab's hardware controls.
/// Pure (no COM), so it is unit-tested.</summary>
public static class TopologyFormat
{
    private static readonly Dictionary<Guid, string> InterfaceNames = new()
    {
        [new Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC")] = "IAudioVolumeLevel",
        [new Guid("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E")] = "IAudioMute",
        [new Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C")] = "IAudioAutoGainControl",
        [new Guid("7D8B1437-DD53-4350-9C1B-1EE2890BD938")] = "IAudioLoudness",
        [new Guid("DD79923C-0599-45E0-B8B6-C8DF7DB6E796")] = "IAudioPeakMeter",
        [new Guid("4F03DC02-5E6E-4653-8F72-A030C123D598")] = "IAudioInputSelector",
        [new Guid("BB515F69-94A7-429E-8B9C-271B3F11A3AB")] = "IAudioOutputSelector",
        [new Guid("BB11C46F-EC28-493C-B88A-5DB88062CE98")] = "IAudioChannelConfig",
        [new Guid("4509F757-2D46-4637-8E62-CE7DB944F57B")] = "IKsJackDescription",
        [new Guid("478F3A9B-E0C9-4827-9228-6F5505FFE76A")] = "IKsJackDescription2",
        [new Guid("C99AF463-D629-4EC4-8C00-E54D68154248")] = "IKsJackContainerId",
        [new Guid("D9BD72ED-290F-4581-9FF3-61027A8FE532")] = "IKsJackSinkInformation",
        [new Guid("3CB4A69D-BB6F-4D2B-95B7-452D2C155DB5")] = "IKsFormatSupport",
    };

    /// <summary>"Jack", "Stream pin", … for a connector type.</summary>
    public static string ConnectorLabel(int connectorType) => connectorType switch
    {
        1 or 2 => "Jack",
        3 => "Stream pin",
        4 => "Filter link",
        5 => "Network",
        _ => "Connector",
    };

    /// <summary>The filter's own name: the last part of its device ID (e.g. "rearlineouttoposst_a2d1").</summary>
    public static string FilterName(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return "unknown filter";
        int slash = deviceId.LastIndexOf('\\');
        return slash >= 0 && slash < deviceId.Length - 1 ? deviceId[(slash + 1)..] : deviceId;
    }

    /// <summary>The node type in words: "Volume", "Mute", "DAC", "Microphone array", …</summary>
    public static string TypeName(Guid subType) => KnownGuidNames.Describe(subType) ?? "Node";

    /// <summary>A part's name, else its type (many drivers leave software pins and nodes unnamed).</summary>
    public static string DisplayName(TopologyPart part) =>
        !string.IsNullOrWhiteSpace(part.Name) ? part.Name.Trim()
        : part.IsConnector ? "unnamed"
        : TypeName(part.SubType);

    public static string Db(float value) =>
        (value > 0 ? "+" : value < 0 ? "−" : "") + Math.Abs(value).ToString("0.0#", CultureInfo.InvariantCulture) + " dB";

    /// <summary>The Driver tab's "Device topology" section: one row per part, with a muted "Filter" row where the walk
    /// enters another filter.</summary>
    public static IReadOnlyList<InventoryRow> Rows(IReadOnlyList<TopologyPart> parts)
    {
        var rows = new List<InventoryRow>();
        string? filter = null;
        foreach (var part in parts)
        {
            if (!string.Equals(part.DeviceId, filter, StringComparison.OrdinalIgnoreCase))
            {
                filter = part.DeviceId;
                rows.Add(new InventoryRow("Filter", FilterName(filter), filter) { IsMuted = true });
            }

            string label = part.IsConnector ? ConnectorLabel(part.ConnectorType) : TypeName(part.SubType);
            string value = DisplayName(part);
            if (part.IsConnector && part.ConnectorType is 1 or 2)
            {
                value += $" ({TypeName(part.SubType).ToLowerInvariant()}, {(part.ConnectorType == 1 ? "internal" : "external")})";
            }
            else if (!part.IsConnector && value == label)
            {
                value = "";
            }
            string state = string.Join(", ", part.Controls.Select(StateText).Where(t => t.Length > 0));
            if (state.Length > 0) value = value.Length > 0 ? $"{value}: {state}" : state;
            rows.Add(new InventoryRow(label, value.Length > 0 ? value : "—", ToolTip(part)));
        }
        return rows;
    }

    private static string StateText(TopologyControl control) => control.Kind switch
    {
        TopologyControlKind.Volume when control.Levels is { Length: > 0 } levels =>
            (levels.Distinct().Count() == 1 ? Db(levels[0]) : string.Join(" / ", levels.Select(Db)))
            + (control.Range is { } r ? $" (range {Db(r.Min)} to {Db(r.Max)})" : ""),
        TopologyControlKind.Mute when control.Enabled is { } muted => muted ? "muted" : "not muted",
        TopologyControlKind.AutoGainControl when control.Enabled is { } on => on ? "AGC on" : "AGC off",
        TopologyControlKind.Loudness when control.Enabled is { } on => on ? "loudness on" : "loudness off",
        _ => "",
    };

    private static string ToolTip(TopologyPart part)
    {
        var lines = new List<string>
        {
            $"Part {part.LocalId}: {KnownGuidNames.TryGetSymbol(part.SubType) ?? part.SubType.ToString("B")}",
        };
        if (part.Controls.Count > 0)
        {
            lines.Add("Controls: " + string.Join(", ", part.Controls.Select(c =>
                InterfaceNames.TryGetValue(c.Iid, out var name) ? name : c.Iid.ToString("B"))));
        }
        if (part.DeviceId is not null) lines.Add("Filter: " + part.DeviceId);
        return string.Join("\n", lines);
    }

    /// <summary>The adjustable controls: each volume node (level slider) and each mute, AGC and loudness node (switch).
    /// Unnamed volume nodes are told apart by their filter.</summary>
    public static IReadOnlyList<HardwareControl> Controls(IReadOnlyList<TopologyPart> parts)
    {
        var controls = new List<HardwareControl>();
        foreach (var part in parts)
        {
            foreach (var control in part.Controls)
            {
                string name = !string.IsNullOrWhiteSpace(part.Name) ? part.Name.Trim()
                    : $"{TypeName(part.SubType)} ({FilterName(part.DeviceId)})";
                switch (control.Kind)
                {
                    case TopologyControlKind.Volume when control.Levels is { Length: > 0 } levels && control.Range is { } r && r.Max > r.Min:
                        controls.Add(new HardwareControl(part.GlobalId, control.Kind, name, levels.Max(), r.Min, r.Max,
                            r.Step > 0 ? r.Step : 0.5f, false));
                        break;
                    case TopologyControlKind.Mute or TopologyControlKind.AutoGainControl or TopologyControlKind.Loudness
                        when control.Enabled is { } on:
                        controls.Add(new HardwareControl(part.GlobalId, control.Kind, name, 0, 0, 0, 0, on));
                        break;
                }
            }
        }
        return controls;
    }
}
