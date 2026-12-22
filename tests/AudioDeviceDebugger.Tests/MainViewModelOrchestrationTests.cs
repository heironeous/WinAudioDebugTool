using System.Windows.Threading;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

/// <summary>Hardware-free orchestration tests for <see cref="MainViewModel"/>, <see cref="MicPrimingController"/>,
/// <see cref="AudioTestCoordinator"/>, <see cref="PropertiesPanelViewModel"/>, and <see cref="RelayCommand"/>.</summary>
public sealed class MainViewModelOrchestrationTests
{
    private static DeviceInfo MakeDevice(
        string id,
        string name,
        AudioDirection direction = AudioDirection.Output,
        DeviceConnectionState state = DeviceConnectionState.Active,
        bool isDefault = false,
        bool isBluetooth = false) => new()
    {
        Id = id,
        FriendlyName = name,
        Direction = direction,
        State = state,
        IsDefaultDevice = isDefault,
        IsDefaultConsoleDevice = isDefault,
        IsDefaultMultimediaDevice = isDefault,
        IsBluetooth = isBluetooth,
    };

    private sealed class TestHarness : IDisposable
    {
        public ImmediateUiDispatcher Dispatcher { get; } = new();
        public FakeTimerFactory Timers { get; } = new();
        public FakeEnumerationService Enumeration { get; } = new();
        public FakeDefaultDeviceService Defaults { get; } = new();
        public FakeDetailsService Details { get; } = new();
        public FakeTestService Tests { get; } = new();
        public FakeLevelMeterService Levels { get; } = new();
        public FakeVolumeService Volumes { get; } = new();
        public FakeSessionService Sessions { get; } = new();
        public FakeInventoryService Inventory { get; } = new();
        public FakeBluetoothService Bluetooth { get; } = new();
        public FakeSettingsService Settings { get; } = new();
        public FakeDuckingService Ducking { get; } = new();
        public FakeTopologyService Topology { get; } = new();
        public FakePrimingPrefs PrimingPrefs { get; } = new();
        public FakeBackgroundPrefs BackgroundPrefs { get; } = new();

        public MainViewModel ViewModel { get; }

        public TestHarness(params DeviceInfo[] initialDevices)
        {
            Enumeration.Devices = initialDevices.ToList();
            ViewModel = new MainViewModel(
                Enumeration, Defaults, Details, Tests, Levels, Volumes, Sessions,
                Inventory, Bluetooth, Settings, Ducking, Topology, PrimingPrefs,
                logFile: null,
                audioServiceControl: new FakeAudioServiceControl(),
                ghostEndpointService: new FakeGhostService(),
                multiOutputService: new FakeMultiOutputService(),
                micMonitorService: new FakeMicMonitorService(),
                liveSpectrumService: new FakeLiveSpectrumService(),
                backgroundPreferences: BackgroundPrefs,
                glitchMonitor: new FakeGlitchMonitor(),
                systemLogService: new FakeSystemLogService(),
                uiDispatcher: Dispatcher,
                timerFactory: Timers);
        }

        public FakeUiTimer RefreshDebounceTimer => Timers.Created[0];

        public void Dispose() => ViewModel.Dispose();
    }

    [Fact]
    public void Debounced_refresh_coalesces_multiple_device_change_notifications_into_one_enumeration()
    {
        var out1 = MakeDevice("{0.0.0}.{1}", "Speakers", isDefault: true);
        using var h = new TestHarness(out1);
        Assert.Equal(1, h.Enumeration.GetDevicesCallCount);

        // Fire three rapid DevicesChanged bursts.
        h.Enumeration.RaiseDevicesChanged();
        h.Enumeration.RaiseDevicesChanged();
        h.Enumeration.RaiseDevicesChanged();

        // Still not enumerated again until the debounce timer ticks.
        Assert.Equal(1, h.Enumeration.GetDevicesCallCount);
        Assert.True(h.RefreshDebounceTimer.IsEnabled);

        h.RefreshDebounceTimer.FireTick();

        Assert.Equal(2, h.Enumeration.GetDevicesCallCount);
        Assert.False(h.RefreshDebounceTimer.IsEnabled);
    }

    [Fact]
    public void Refresh_updates_devices_in_place_and_preserves_row_identity_and_selection()
    {
        var out1 = MakeDevice("{0.0.0}.{1}", "Speakers", isDefault: true);
        var mic1 = MakeDevice("{0.0.1}.{1}", "Desk Mic", AudioDirection.Input);
        using var h = new TestHarness(out1, mic1);

        var originalMicRow = h.ViewModel.Devices.Single(d => d.Device.Id == mic1.Id);
        h.ViewModel.SelectedDevice = originalMicRow;

        // Add a new device and mark the mic as default — Refresh must reuse the same row object and keep it selected.
        var out2 = MakeDevice("{0.0.0}.{2}", "Headphones");
        var mic1Updated = MakeDevice("{0.0.1}.{1}", "Desk Mic", AudioDirection.Input, isDefault: true);
        h.Enumeration.Devices = [out1, out2, mic1Updated];
        h.ViewModel.Refresh();

        Assert.Equal(3, h.ViewModel.Devices.Count);
        Assert.Same(originalMicRow, h.ViewModel.SelectedDevice);
        Assert.True(originalMicRow.Device.IsDefaultDevice);

        // Remove the selected mic — selection falls back cleanly to the first shown device.
        h.Enumeration.Devices = [out1, out2];
        h.ViewModel.Refresh();

        Assert.Equal(2, h.ViewModel.Devices.Count);
        Assert.NotNull(h.ViewModel.SelectedDevice);
        Assert.NotSame(originalMicRow, h.ViewModel.SelectedDevice);
    }

    [Fact]
    public void Batched_LevelsUpdated_updates_all_rows_and_emits_selected_device_level()
    {
        var out1 = MakeDevice("{0.0.0}.{1}", "Speakers", isDefault: true);
        var mic1 = MakeDevice("{0.0.1}.{1}", "Desk Mic", AudioDirection.Input);
        using var h = new TestHarness(out1, mic1);

        var outRow = h.ViewModel.Devices.Single(d => d.Device.Id == out1.Id);
        var micRow = h.ViewModel.Devices.Single(d => d.Device.Id == mic1.Id);
        h.ViewModel.SelectedDevice = outRow;

        var selectedSamples = new List<LevelSample>();
        h.ViewModel.SelectedDeviceLevelChanged += (_, s) => selectedSamples.Add(s);

        h.Levels.RaiseBatch(new Dictionary<string, LevelSample>
        {
            [out1.Id] = new() { Timestamp = DateTime.UtcNow, MasterPeak = 0.75f, ChannelPeaks = [0.75f, 0.50f] },
            [mic1.Id] = new() { Timestamp = DateTime.UtcNow, MasterPeak = 0.25f, ChannelPeaks = [0.25f] },
        });

        Assert.Equal(0.75, outRow.CurrentPeak, 3);
        Assert.Equal(0.25, micRow.CurrentPeak, 3);
        Assert.Single(selectedSamples);
        Assert.Equal(2, h.ViewModel.SelectedDeviceChannelPeaks.Count);
    }

    [Fact]
    public void Session_event_diffing_baselines_initial_streams_and_raises_mic_access_alert_on_new_capture()
    {
        var mic = MakeDevice("{0.0.1}.{1}", "Intel Mic Array", AudioDirection.Input);
        using var h = new TestHarness(mic);
        h.ViewModel.NotifyOnMicAccess = true;

        var alerts = new List<AudioAnomalyAlert>();
        h.ViewModel.AnomalyAlertRaised += (_, a) => alerts.Add(a);

        var t0 = new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.Zero);

        // Initial baseline snapshot: already-streaming app logs once, does NOT trigger a live mic-open alert.
        h.Sessions.RaiseSnapshot(new AudioSessionSnapshot(t0, new Dictionary<string, IReadOnlyList<AudioSessionInfo>>
        {
            [mic.Id] = [new AudioSessionInfo { Key = "s1", DeviceId = mic.Id, ProcessId = 100, AppName = "AlreadyOpen", State = AudioSessionActivity.Active }],
        }));
        Assert.Empty(alerts);
        Assert.Contains(h.ViewModel.EventLog.Events, e => e.Kind == AudioEventKind.SessionStarted && e.Detail.Contains("was already streaming"));

        // Second snapshot: Webex starts capturing (and this app opens its own meter stream, which must be ignored).
        h.Sessions.RaiseSnapshot(new AudioSessionSnapshot(t0.AddSeconds(2), new Dictionary<string, IReadOnlyList<AudioSessionInfo>>
        {
            [mic.Id] =
            [
                new AudioSessionInfo { Key = "s1", DeviceId = mic.Id, ProcessId = 100, AppName = "AlreadyOpen", State = AudioSessionActivity.Active },
                new AudioSessionInfo { Key = "s2", DeviceId = mic.Id, ProcessId = 200, AppName = "Webex", State = AudioSessionActivity.Active },
                new AudioSessionInfo { Key = "self", DeviceId = mic.Id, ProcessId = 300, AppName = "Audio Device Debugger", State = AudioSessionActivity.Active, IsThisApp = true },
            ],
        }));

        Assert.Single(alerts);
        Assert.Contains("Webex", alerts[0].Title);
        Assert.Contains("Intel Mic Array", alerts[0].Message);

        // Third snapshot: Webex stops streaming -> logged as SessionStopped.
        h.Sessions.RaiseSnapshot(new AudioSessionSnapshot(t0.AddSeconds(5), new Dictionary<string, IReadOnlyList<AudioSessionInfo>>
        {
            [mic.Id] = [new AudioSessionInfo { Key = "s1", DeviceId = mic.Id, ProcessId = 100, AppName = "AlreadyOpen", State = AudioSessionActivity.Active }],
        }));
        Assert.Contains(h.ViewModel.EventLog.Events, e => e.Kind == AudioEventKind.SessionStopped && e.Detail.Contains("Webex"));
    }

    [Fact]
    public async Task Test_lifecycle_tracks_active_session_logs_events_and_handles_failure_as_error()
    {
        var out1 = MakeDevice("{0.0.0}.{1}", "Speakers", isDefault: true);
        using var h = new TestHarness(out1);
        // EventLog.Events is backed by a WPF CollectionView; synchronize it for xUnit's thread-pool continuations.
        object syncLock = new();
        System.Windows.Data.BindingOperations.EnableCollectionSynchronization(h.ViewModel.EventLog.Events, syncLock);
        var row = h.ViewModel.Devices.Single();

        // Successful test run.
        h.Tests.NextOutcome = TestOutcome.Ok("Played 1 kHz sine cleanly.");
        await h.ViewModel.ToggleTestAsync(row);

        Assert.False(row.IsTesting);
        Assert.Contains(h.ViewModel.EventLog.Events, e => e.Kind == AudioEventKind.TestStarted);
        Assert.Contains(h.ViewModel.EventLog.Events, e => e.Kind == AudioEventKind.TestFinished && e.Detail.Contains("1 kHz sine"));

        // Failing test run logs an Error event.
        h.Tests.NextOutcome = TestOutcome.Fail("Device invalidated.");
        await h.ViewModel.ToggleTestAsync(row);

        Assert.Contains(h.ViewModel.EventLog.Events, e => e.Kind == AudioEventKind.Error && e.Detail.Contains("Device invalidated"));
    }

    [Fact]
    public async Task MicPrimingController_skips_when_disabled_or_disconnected_and_primes_with_holder_warning()
    {
        var mic = MakeDevice("{0.0.1}.{9}", "Jabra Mic", AudioDirection.Input, isBluetooth: true);
        var prefs = new FakePrimingPrefs();
        var tests = new FakeTestService { NextOutcome = TestOutcome.Ok("Primed the mic.") };
        var events = new List<(AudioEventKind Kind, string Detail)>();
        int captureSyncs = 0;
        bool isTesting = false;
        DeviceInfo? currentDevice = mic;
        IReadOnlyList<AudioSessionInfo> currentSessions =
        [
            new AudioSessionInfo { Key = "k1", DeviceId = mic.Id, ProcessId = 55, AppName = "Teams", State = AudioSessionActivity.Active },
        ];

        var controller = new MicPrimingController(
            prefs,
            tests,
            _ => currentDevice,
            _ => isTesting,
            _ => currentSessions,
            () => captureSyncs++,
            (_, kind, _, detail) => events.Add((kind, detail)),
            _ => { },
            settleDelay: TimeSpan.Zero,
            primeDuration: TimeSpan.FromMilliseconds(10),
            releaseDelay: TimeSpan.Zero);

        // Disabled -> no-op.
        await controller.PrimeAfterConnectAsync(mic.Id, CancellationToken.None);
        Assert.Empty(events);

        // Enabled while a test is active -> skips and logs why.
        prefs.SetEnabled(mic.Id, true);
        isTesting = true;
        await controller.PrimeAfterConnectAsync(mic.Id, CancellationToken.None);
        Assert.Contains(events, e => e.Detail.Contains("a test is using it"));

        // Enabled and idle -> primes, toggles capture stream around priming, and appends Teams holder warning.
        events.Clear();
        isTesting = false;
        await controller.PrimeAfterConnectAsync(mic.Id, CancellationToken.None);
        Assert.True(captureSyncs >= 2);
        Assert.Contains(events, e => e.Kind == AudioEventKind.MicPrimed && e.Detail.Contains("Teams had it open too"));
        Assert.False(controller.IsPriming(mic.Id));
    }

    [Fact]
    public void AudioTestCoordinator_evicts_oldest_takes_beyond_capacity_while_protecting_selected_device()
    {
        var coord = new AudioTestCoordinator();
        RecordedTake MakeTake() => new(new float[100], channels: 1, sampleRate: 48_000, CaptureMode.Standard);

        for (int i = 1; i <= AudioTestCoordinator.MaxTakeDevices + 2; i++)
        {
            coord.StoreTake($"mic-{i}", MakeTake(), selectedDeviceId: "mic-1");
        }

        // mic-1 was protected as selectedDeviceId; mic-2 and mic-3 should have been evicted.
        Assert.True(coord.HasTakes("mic-1"));
        Assert.False(coord.HasTakes("mic-2"));
        Assert.False(coord.HasTakes("mic-3"));
        Assert.True(coord.HasTakes($"mic-{AudioTestCoordinator.MaxTakeDevices + 2}"));
    }

    [Fact]
    public void RelayCommand_and_AsyncRelayCommand_respect_CanExecute_and_route_errors()
    {
        int calls = 0;
        bool allowed = false;
        var cmd = new RelayCommand(() => calls++, () => allowed);
        Assert.False(cmd.CanExecute(null));
        allowed = true;
        Assert.True(cmd.CanExecute(null));
        cmd.Execute(null);
        Assert.Equal(1, calls);

        Exception? captured = null;
        var asyncCmd = new AsyncRelayCommand(
            () => Task.FromException(new InvalidOperationException("boom")),
            onError: ex => captured = ex);
        asyncCmd.Execute(null);
        Assert.IsType<InvalidOperationException>(captured);
    }

    // ---- Lightweight fakes -------------------------------------------------------------------------------------------

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void BeginInvoke(Action action) => action();
        public void BeginInvoke(DispatcherPriority priority, Action action) => action();
    }

    private sealed class FakeUiTimer(TimeSpan interval) : IUiTimer
    {
        public bool IsEnabled { get; private set; }
        public TimeSpan Interval { get; set; } = interval;
        public event EventHandler? Tick;
        public void Start() => IsEnabled = true;
        public void Stop() => IsEnabled = false;
        public void FireTick() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeTimerFactory : ITimerFactory
    {
        public List<FakeUiTimer> Created { get; } = new();
        public IUiTimer Create(TimeSpan interval, DispatcherPriority priority)
        {
            var t = new FakeUiTimer(interval);
            Created.Add(t);
            return t;
        }
    }

    private sealed class FakeEnumerationService : IDeviceEnumerationService
    {
        public List<DeviceInfo> Devices { get; set; } = new();
        public int GetDevicesCallCount { get; private set; }
        public event EventHandler? DevicesChanged;
        public event EventHandler<EndpointNotification>? EndpointNotified;

        public IReadOnlyList<DeviceInfo> GetDevices()
        {
            GetDevicesCallCount++;
            return Devices.ToList();
        }

        public string? TryGetFriendlyName(string deviceId) =>
            Devices.FirstOrDefault(d => d.Id == deviceId)?.FriendlyName;

        public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);
        public void RaiseNotified(EndpointNotification n) => EndpointNotified?.Invoke(this, n);
        public void Dispose() { }
    }

    private sealed class FakeDefaultDeviceService : IDefaultDeviceService
    {
        public void SetDefaultDevice(string deviceId) { }
        public void SetDefaultCommunicationsDevice(string deviceId) { }
        public void SetEndpointEnabled(string deviceId, bool enabled) { }
    }

    private sealed class FakeDetailsService : IDeviceDetailsService
    {
        public DeviceDetails GetDetails(string deviceId) => new()
        {
            Id = deviceId,
            FriendlyName = deviceId,
            Direction = AudioDirection.Output,
            State = DeviceConnectionState.Active,
        };
        public IReadOnlyList<PropertyEntry> GetProperties(string deviceId) => Array.Empty<PropertyEntry>();
    }

    private sealed class FakeTestService : IAudioTestService
    {
        public TestOutcome NextOutcome { get; set; } = TestOutcome.Ok("OK");
        private AudioTestSession ImmediateSession(AudioTestPhase phase) => new(phase, _ => NextOutcome);

        public AudioTestSession StartTestSound(string outputDeviceId, OutputTestSignal signal = OutputTestSignal.Music) => ImmediateSession(AudioTestPhase.PlayingTestSound);
        public AudioTestSession StartExclusiveTestSound(string outputDeviceId, EndpointFormat format) => ImmediateSession(AudioTestPhase.PlayingTestSound);
        public AudioTestSession StartRawTestSound(string outputDeviceId) => ImmediateSession(AudioTestPhase.PlayingTestSound);
        public AudioTestSession StartRecordAndPlayback(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false) => ImmediateSession(AudioTestPhase.Recording);
        public AudioTestSession StartChannelTestSound(string outputDeviceId, IReadOnlyList<int> channels, OutputTestSignal signal = OutputTestSignal.Music) => ImmediateSession(AudioTestPhase.PlayingTestSound);
        public AudioTestSession StartChannelPlayback(RecordedTake take, string inputName, IReadOnlyList<int> channels, string? outputDeviceId) => ImmediateSession(AudioTestPhase.PlayingBack);
        public AudioTestSession StartModeComparison(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false) => ImmediateSession(AudioTestPhase.Recording);
        public AudioTestSession StartOutputLoopbackCapture(string outputDeviceId, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false) => ImmediateSession(AudioTestPhase.Recording);
        public AudioTestSession StartAppLoopbackCapture(int processId, string appName, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false) => ImmediateSession(AudioTestPhase.Recording);
        public AudioTestSession StartTakePlayback(IReadOnlyList<RecordedTake> takes, string inputName, string? outputDeviceId) => ImmediateSession(AudioTestPhase.PlayingBack);
        public AudioTestSession StartHeadsetModeComparison(string outputDeviceId, string pairedMicDeviceId, string pairedMicName) => ImmediateSession(AudioTestPhase.PlayingTestSound);
        public Task<TestOutcome> PrimeMicAsync(string inputDeviceId, TimeSpan duration) => Task.FromResult(NextOutcome);
    }

    private sealed class FakeLevelMeterService : ILevelMeterService
    {
        public event EventHandler<DeviceLevelChangedEventArgs>? LevelChanged;
        public event EventHandler<LevelsUpdatedEventArgs>? LevelsUpdated;
        public event EventHandler<CaptureStreamStatusEventArgs>? CaptureStreamStatusChanged;
        public string? CaptureDeviceId { get; private set; }

        public void StartMonitoring(string deviceId, TimeSpan interval) { }
        public void StopMonitoring(string deviceId) { }
        public void SetCaptureStreamDevice(string? deviceId) => CaptureDeviceId = deviceId;
        public void RaiseBatch(IReadOnlyDictionary<string, LevelSample> samples) =>
            LevelsUpdated?.Invoke(this, new LevelsUpdatedEventArgs(new LevelSnapshot(samples)));
        public void RaiseStatus(string deviceId, string? error) =>
            CaptureStreamStatusChanged?.Invoke(this, new CaptureStreamStatusEventArgs(deviceId, error));
        public void RaiseSingle(string deviceId, LevelSample sample) =>
            LevelChanged?.Invoke(this, new DeviceLevelChangedEventArgs(deviceId, sample));
        public void Dispose() { }
    }

    private sealed class FakeVolumeService : IEndpointVolumeService
    {
        private readonly HashSet<string> _monitored = new();
        public event EventHandler<EndpointVolumeChangedEventArgs>? VolumeChanged;
        public IReadOnlyCollection<string> MonitoredDeviceIds => _monitored;
        public EndpointVolumeState? StartMonitoring(string deviceId)
        {
            _monitored.Add(deviceId);
            return new EndpointVolumeState(0.5f, false);
        }
        public void StopMonitoring(string deviceId) => _monitored.Remove(deviceId);
        public void SetVolume(string deviceId, float scalar) { }
        public void SetMute(string deviceId, bool muted) { }
        public IReadOnlyList<float>? GetChannelVolumes(string deviceId) => [0.5f, 0.5f];
        public void SetChannelVolume(string deviceId, int channelIndex, float scalar) { }
        public void BalanceChannels(string deviceId) { }
        public void RaiseExternal(string deviceId, EndpointVolumeState state) =>
            VolumeChanged?.Invoke(this, new EndpointVolumeChangedEventArgs(deviceId, state));
        public void Dispose() { }
    }

    private sealed class FakeSessionService : IAudioSessionService
    {
        public event EventHandler<AudioSessionSnapshot>? SessionsUpdated;
        public event EventHandler<AudioSessionPeaks>? PeaksUpdated;
        public void SetDevices(IReadOnlyCollection<string> deviceIds) { }
        public void SetPeakDevice(string? deviceId) { }
        public Task<string?> SetSessionVolumeAsync(string deviceId, string sessionKey, float? volume, bool? mute) =>
            Task.FromResult<string?>(null);
        public void RaiseSnapshot(AudioSessionSnapshot snapshot) => SessionsUpdated?.Invoke(this, snapshot);
        public void RaisePeaks(AudioSessionPeaks peaks) => PeaksUpdated?.Invoke(this, peaks);
        public void Dispose() { }
    }

    private sealed class FakeInventoryService : IDeviceInventoryService
    {
        public DeviceInventory GetInventory(string endpointId, string endpointName) =>
            new(endpointName, Array.Empty<InventorySection>());
    }

    private sealed class FakeBluetoothService : IBluetoothConnectionService
    {
        public Task<int> SetConnectedAsync(IReadOnlyCollection<string> endpointIds, bool connect) => Task.FromResult(1);
    }

    private sealed class FakeSettingsService : IEndpointSettingsService
    {
        public Task<EndpointSettings> ReadAsync(string deviceId) => Task.FromResult(new EndpointSettings(
            deviceId, null, null, Array.Empty<EndpointFormat>(), true, true, true, false));
        public Task SetFormatAsync(string deviceId, EndpointFormat format) => Task.CompletedTask;
        public Task SetExclusiveAllowedAsync(string deviceId, bool allowed) => Task.CompletedTask;
        public Task SetExclusivePriorityAsync(string deviceId, bool priority) => Task.CompletedTask;
        public Task SetEnhancementsEnabledAsync(string deviceId, bool enabled) => Task.CompletedTask;
    }

    private sealed class FakeDuckingService : ICommunicationsDuckingService
    {
        public DuckingPreference Current { get; set; } = DuckingPreference.ReduceBy80;
        public DuckingPreference Get() => Current;
        public void Set(DuckingPreference preference) => Current = preference;
    }

    private sealed class FakeTopologyService : IDeviceTopologyService
    {
        public Task<IReadOnlyList<TopologyPart>> ReadAsync(string endpointId, bool isOutput) =>
            Task.FromResult<IReadOnlyList<TopologyPart>>(Array.Empty<TopologyPart>());
        public Task ApplyAsync(string endpointId, bool isOutput, HardwareControl control) => Task.CompletedTask;
    }

    private sealed class FakePrimingPrefs : IMicPrimingPreferences
    {
        private readonly HashSet<string> _enabled = new(StringComparer.OrdinalIgnoreCase);
        public bool IsEnabled(string endpointId) => _enabled.Contains(endpointId);
        public void SetEnabled(string endpointId, bool enabled)
        {
            if (enabled) _enabled.Add(endpointId); else _enabled.Remove(endpointId);
        }
    }

    private sealed class FakeBackgroundPrefs : IBackgroundPreferences
    {
        public bool MinimizeToTray { get; set; }
        public bool CloseToTray { get; set; }
        public bool StartWithWindows { get; set; }
        public bool NotifyOnAnomalies { get; set; }
        public bool NotifyOnMicAccess { get; set; }
    }

    private sealed class FakeAudioServiceControl : IWindowsAudioServiceControl
    {
        public Task<IReadOnlyList<AudioServiceStatus>> QueryStatusAsync() =>
            Task.FromResult<IReadOnlyList<AudioServiceStatus>>(Array.Empty<AudioServiceStatus>());
        public Task RestartServicesAsync() => Task.CompletedTask;
    }

    private sealed class FakeGhostService : IGhostEndpointService
    {
        public Task RemoveEndpointAsync(string endpointId) => Task.CompletedTask;
    }

    private sealed class FakeMultiOutputService : IMultiOutputService
    {
        public MultiOutputSessionInfo? ActiveSession => null;
        public int DelayMs { get; set; }
        public event EventHandler<MultiOutputSessionInfo?>? SessionChanged { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public void StartDeviceMirror(string sourceDeviceId, string sourceDeviceName, string targetDeviceId, string targetDeviceName, int delayMs = 0, bool hasActiveCallApp = false) { }
        public void StartAppMirror(int processId, string appName, string? processName, string targetDeviceId, string targetDeviceName, int delayMs = 0) { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakeMicMonitorService : IMicMonitorService
    {
        public MicMonitorSessionInfo? ActiveSession => null;
        public float Gain { get; set; } = 1f;
        public event EventHandler<MicMonitorSessionInfo?>? SessionChanged { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public void Start(string micDeviceId, string micDeviceName, string outputDeviceId, string outputDeviceName, int outputFormFactor = 0, float gain = 1f) { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakeLiveSpectrumService : ILiveSpectrumService
    {
        public bool IsRunning => false;
        public string? DeviceId => null;
        public event EventHandler<BandwidthResult>? SpectrumUpdated { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public void Start(string deviceId, bool isOutput) { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakeGlitchMonitor : IAudioGlitchMonitor
    {
        public bool IsRunning => false;
        public int TotalGlitches => 0;
        public IReadOnlyDictionary<string, int> CountsByTarget { get; } = new Dictionary<string, int>();
        public event EventHandler<AudioGlitchEvent>? GlitchDetected { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void ResetCounts() { }
        public void Dispose() { }
    }

    private sealed class FakeSystemLogService : IWindowsSystemLogService
    {
        public Task<IReadOnlyList<SystemLogEntry>> QueryRecentAsync(TimeSpan lookback, int maxEvents = 200) =>
            Task.FromResult<IReadOnlyList<SystemLogEntry>>(Array.Empty<SystemLogEntry>());
    }
}
