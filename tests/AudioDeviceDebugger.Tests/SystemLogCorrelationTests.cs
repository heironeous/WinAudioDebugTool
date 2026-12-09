using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public sealed class SystemLogCorrelationTests
{
    [Fact]
    public void ParseEventXml_decodes_kernel_power_and_usb_events()
    {
        const string powerXml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System>
                <Provider Name="Microsoft-Windows-Kernel-Power"/>
                <EventID>107</EventID>
                <TimeCreated SystemTime="2026-12-09T14:00:00.000Z"/>
              </System>
            </Event>
            """;

        var parsed = WindowsSystemLogService.ParseEventXml(powerXml);
        Assert.NotNull(parsed);
        Assert.Equal("Power", parsed.Category);
        Assert.Equal("System resumed from sleep", parsed.Summary);

        const string usbXml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System>
                <Provider Name="Microsoft-Windows-USB-USBHUB3"/>
                <EventID>201</EventID>
                <TimeCreated SystemTime="2026-12-09T14:03:00.000Z"/>
              </System>
              <EventData>
                <Data>SelectiveSuspend</Data>
              </EventData>
            </Event>
            """;

        var usb = WindowsSystemLogService.ParseEventXml(usbXml);
        Assert.NotNull(usb);
        Assert.Equal("USB", usb.Category);
        Assert.Contains("SelectiveSuspend", usb.Summary);
    }

    [Fact]
    public void Classify_filters_out_unrelated_service_control_manager_events()
    {
        Assert.Null(WindowsSystemLogService.Classify("Service Control Manager", 7036, "Print Spooler entered the running state."));
        var audioSvc = WindowsSystemLogService.Classify("Service Control Manager", 7036, "Windows Audio (Audiosrv) entered the stopped state.");
        Assert.NotNull(audioSvc);
        Assert.Equal("Audio service", audioSvc.Value.Category);
    }

    [Fact]
    public void CorrelateToTimelineEvents_annotates_nearby_headset_drop()
    {
        var t0 = new DateTimeOffset(2026, 12, 9, 14, 3, 0, TimeSpan.Zero);
        var sysEvents = new[]
        {
            new SystemLogEntry(t0, "Microsoft-Windows-USB-USBHUB3", 201, "USB", "USB hub reset"),
            new SystemLogEntry(t0.AddMinutes(-30), "Microsoft-Windows-Kernel-Power", 107, "Power", "System resumed from sleep"),
        };
        var audioEvents = new[]
        {
            new AudioEvent
            {
                Timestamp = t0.AddSeconds(3),
                LastTimestamp = t0.AddSeconds(3),
                Kind = AudioEventKind.StateChanged,
                Source = AudioEventSource.Windows,
                DeviceId = "{0.0.1}.{1}",
                DeviceName = "Jabra Link 390",
                Detail = "Active → Unplugged",
            },
        };

        var correlated = WindowsSystemLogService.CorrelateToTimelineEvents(sysEvents, audioEvents);
        Assert.Equal(2, correlated.Count);
        Assert.Contains("3.0 s before Jabra Link 390", correlated[0].Detail);
        Assert.DoesNotContain("Jabra Link 390", correlated[1].Detail);
    }

    [Fact]
    public void EventLogViewModel_MergeExternalEvents_sorts_chronologically_and_deduplicates()
    {
        var vm = new EventLogViewModel();
        var t0 = new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);
        vm.Add(new AudioEvent { Timestamp = t0.AddSeconds(10), Kind = AudioEventKind.StateChanged, Source = AudioEventSource.Windows, Detail = "Drop" });

        var sys = new AudioEvent { Timestamp = t0.AddSeconds(7), LastTimestamp = t0.AddSeconds(7), Kind = AudioEventKind.SystemEvent, Source = AudioEventSource.Windows, Detail = "USB reset" };
        Assert.Equal(1, vm.MergeExternalEvents([sys]));
        Assert.Equal(0, vm.MergeExternalEvents([sys])); // duplicate ignored

        Assert.Equal(2, vm.Events.Count);
        Assert.Equal("Drop", vm.Events[0].Detail);
        Assert.Equal("USB reset", vm.Events[1].Detail);
    }
}
