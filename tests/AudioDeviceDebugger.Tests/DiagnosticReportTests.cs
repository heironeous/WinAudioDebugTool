using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class DiagnosticReportTests
{
    [Fact]
    public void Redactor_masks_usb_serials_bluetooth_addresses_paths_and_names_consistently()
    {
        var redactor = new DiagnosticRedactor(machineName: "WORK-LAPTOP-01", userName: "aralc");

        string usb1 = redactor.Redact(@"USB\VID_0B0E&PID_2E56\001122334455");
        string usb2 = redactor.Redact(@"USB\VID_0B0E&PID_2E56\001122334455");
        string usbOther = redactor.Redact(@"USB\VID_0B0E&PID_2E56\998877665544");

        Assert.Equal(@"USB\VID_0B0E&PID_2E56\<SERIAL-1>", usb1);
        Assert.Equal(usb1, usb2); // deterministic token for same serial
        Assert.Equal(@"USB\VID_0B0E&PID_2E56\<SERIAL-2>", usbOther);

        Assert.Equal(@"C:\Users\<USER>\AppData\Local\AudioDeviceDebugger",
            redactor.Redact(@"C:\Users\aralc\AppData\Local\AudioDeviceDebugger"));
        Assert.Equal("Host <MACHINE> BT DEV_<BT-1> and <BT-1>",
            redactor.Redact("Host WORK-LAPTOP-01 BT DEV_AABBCCDDEEFF and AA:BB:CC:DD:EE:FF"));
    }

    [Fact]
    public void ReportWriter_roundtrips_json_and_renders_markdown_with_all_sections()
    {
        var report = new DiagnosticReport(
            Header: new DiagnosticReportHeader("0.24.0", new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(1)),
                "Windows 11 Pro", "24H2", "26100.2033", ".NET 10.0.0", true, true,
                [new DiagnosticServiceStatus("Audiosrv", "Windows Audio", "Running")]),
            Defaults: new DiagnosticDefaults("Speakers", "Speakers", "Headset", "Mic Array", "Mic Array", "Headset Mic"),
            Devices:
            [
                new DiagnosticDeviceEntry(
                    "{0.0.0.00000000}.{1}", "Speakers (Realtek)", AudioDirection.Output, DeviceConnectionState.Active,
                    true, true, false, 70, false, "48 kHz · 32-bit · 2 ch", "48 kHz · 24-bit · 2 ch", true,
                    "24 bit, 48000 Hz", true, true, true, "Off", "Bandwidth: ≈ 22.0 kHz",
                    [new DiagnosticSessionEntry("Spotify", "Spotify", 1234, "Active", 100, false)],
                    [new DiagnosticInventorySection("Driver", [new DiagnosticKeyValue("Provider", "Realtek")])],
                    [new DiagnosticPropertyEntry("Friendly name", "Speakers (Realtek)", "{a45c254e},14")]),
            ],
            Events:
            [
                new DiagnosticEventEntry(new DateTimeOffset(2026, 12, 10, 14, 59, 0, TimeSpan.FromHours(1)),
                    "DefaultChanged", "Windows", "Speakers (Realtek)", "Became default output"),
            ]);

        string json = DiagnosticReportWriter.ToJson(report);
        Assert.Contains("\"Output\"", json);
        Assert.Contains("\"Active\"", json);
        var parsed = DiagnosticReportWriter.FromJson(json);
        Assert.NotNull(parsed);
        Assert.Single(parsed!.Devices);
        Assert.Equal("Speakers (Realtek)", parsed.Devices[0].FriendlyName);

        string md = DiagnosticReportWriter.ToMarkdown(report);
        Assert.Contains("# Audio Device Debugger — Diagnostic Report", md);
        Assert.Contains("## Default Devices", md);
        Assert.Contains("### Speakers (Realtek)", md);
        Assert.Contains("Spotify", md);
        Assert.Contains("Property store (1 keys)", md);
        Assert.Contains("## Recent Events (1)", md);
    }
}
