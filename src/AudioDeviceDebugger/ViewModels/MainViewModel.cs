using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using ICommand = System.Windows.Input.ICommand;
using System.Windows.Threading;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>The panels that share the right-hand column of the details area.</summary>
public enum SidePanel
{
    None,
    Properties,
    Events,
    Processes,
    Recordings,
    Driver,
    Settings,
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IDeviceEnumerationService _enumerationService;
    private readonly IDefaultDeviceService _defaultDeviceService;
    private readonly IDeviceDetailsService _detailsService;
    private readonly IAudioTestService _testService;
    private readonly ILevelMeterService _levelMeterService;
    private readonly IEndpointVolumeService _volumeService;
    private readonly IAudioSessionService _sessionService;
    private readonly IDeviceInventoryService _inventoryService;
    private readonly IBluetoothConnectionService _bluetoothService;
    private readonly IEndpointSettingsService _settingsService;
    private readonly ICommunicationsDuckingService _duckingService;
    private readonly IDeviceTopologyService _topologyService;
    private readonly IMicPrimingPreferences _primingPreferences;
    private readonly IWindowsAudioServiceControl _audioServiceControl;
    private readonly IGhostEndpointService _ghostEndpointService;
    private readonly IMultiOutputService _multiOutputService;
    private readonly IMicMonitorService _micMonitorService;
    private readonly ILiveSpectrumService _liveSpectrumService;
    private readonly IBackgroundPreferences _backgroundPreferences;
    private readonly IAudioGlitchMonitor _glitchMonitor;
    private readonly IWindowsSystemLogService _systemLogService;
    private readonly AudioAnomalyDetector _anomalyDetector = new();
    private readonly MicPrimingController _micPrimingController;
    private readonly AudioTestCoordinator _testCoordinator = new();
    private readonly IUiDispatcher _dispatcher;
    private readonly IUiTimer _refreshDebounce;
    private readonly EventLogFile? _logFile;
    private readonly IUiTimer _logFlush;
    private readonly IUiTimer _settingsReread;
    private readonly CancellationTokenSource _shutdown = new();
    private bool _disposed;

    // Merge windows are at most 1 s; an entry whose last merge is older than this can't change any more.
    private static readonly TimeSpan LogSettleTime = TimeSpan.FromSeconds(3);

    public MainViewModel(
        IDeviceEnumerationService enumerationService,
        IDefaultDeviceService defaultDeviceService,
        IDeviceDetailsService detailsService,
        IAudioTestService testService,
        ILevelMeterService levelMeterService,
        IEndpointVolumeService volumeService,
        IAudioSessionService sessionService,
        IDeviceInventoryService inventoryService,
        IBluetoothConnectionService bluetoothService,
        IEndpointSettingsService settingsService,
        ICommunicationsDuckingService duckingService,
        IDeviceTopologyService topologyService,
        IMicPrimingPreferences primingPreferences,
        EventLogFile? logFile = null,
        IWindowsAudioServiceControl? audioServiceControl = null,
        IGhostEndpointService? ghostEndpointService = null,
        IMultiOutputService? multiOutputService = null,
        IMicMonitorService? micMonitorService = null,
        ILiveSpectrumService? liveSpectrumService = null,
        IBackgroundPreferences? backgroundPreferences = null,
        IAudioGlitchMonitor? glitchMonitor = null,
        IWindowsSystemLogService? systemLogService = null,
        IUiDispatcher? uiDispatcher = null,
        ITimerFactory? timerFactory = null)
    {
        _enumerationService = enumerationService;
        _defaultDeviceService = defaultDeviceService;
        _detailsService = detailsService;
        _testService = testService;
        _levelMeterService = levelMeterService;
        _volumeService = volumeService;
        _sessionService = sessionService;
        _inventoryService = inventoryService;
        _bluetoothService = bluetoothService;
        _settingsService = settingsService;
        _duckingService = duckingService;
        _topologyService = topologyService;
        _primingPreferences = primingPreferences;
        _audioServiceControl = audioServiceControl ?? new WindowsAudioServiceControl();
        _ghostEndpointService = ghostEndpointService ?? new GhostEndpointService();
        _multiOutputService = multiOutputService ?? new MultiOutputService();
        _micMonitorService = micMonitorService ?? new MicMonitorService();
        _liveSpectrumService = liveSpectrumService ?? new LiveSpectrumService();
        _backgroundPreferences = backgroundPreferences ?? new BackgroundPreferences();
        _glitchMonitor = glitchMonitor ?? new AudioGlitchMonitor();
        _systemLogService = systemLogService ?? new WindowsSystemLogService();
        _dispatcher = uiDispatcher ?? new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
        var timers = timerFactory ?? new WpfTimerFactory(Dispatcher.CurrentDispatcher);
        _logFile = logFile;

        // A single default-device change fires several IMMNotificationClient callbacks (one per role/flow);
        // collapse each burst into one Refresh instead of rebuilding the list for every callback.
        _refreshDebounce = timers.Create(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background);
        _refreshDebounce.Tick += (_, _) =>
        {
            _refreshDebounce.Stop();
            Refresh();
        };

        // Hands settled event-log entries to the file every 2 s (see EventLogFile).
        _logFlush = timers.Create(TimeSpan.FromSeconds(2), DispatcherPriority.Background);
        _logFlush.Tick += (_, _) => _logFile?.Append(EventLog.TakeUnsaved(DateTimeOffset.Now - LogSettleTime));
        if (_logFile is not null) _logFlush.Start();

        _settingsReread = timers.Create(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background);
        _settingsReread.Tick += (_, _) =>
        {
            _settingsReread.Stop();
            LoadSelectedEndpointSettings(SelectedDevice);
        };

        _volumeCoalescer = new VolumeWriteCoalescer(TimeSpan.FromMilliseconds(35), CommitCoalescedVolume);
        _volumeFlushTimer = timers.Create(TimeSpan.FromMilliseconds(35), DispatcherPriority.Normal);
        _volumeFlushTimer.Tick += (_, _) =>
        {
            _volumeCoalescer.FlushPending();
            if (!_volumeCoalescer.HasPending) _volumeFlushTimer.Stop();
        };

        _micPrimingController = new MicPrimingController(
            _primingPreferences,
            _testService,
            id => _knownDevices.TryGetValue(id, out var d) ? d : null,
            id => _activeTests.ContainsKey(id),
            SessionsOf,
            UpdateCaptureStream,
            (id, kind, source, detail) => LogForDevice(id, kind, source, detail),
            msg => SetStatus(msg),
            settleDelay: PrimeSettleDelay,
            primeDuration: PrimeDuration,
            releaseDelay: PrimeReleaseDelay);

        PropertiesPanel = new PropertiesPanelViewModel();
        DriverPanel = new DriverPanelViewModel();
        ProcessesPanel = new ProcessesPanelViewModel();
        RecordingsPanel = new RecordingsPanelViewModel();

        // Bindable ICommands replacing boilerplate code-behind *_Click and async void handlers.
        RefreshCommand = new RelayCommand(Refresh);
        SetDefaultCommand = new RelayCommand(() => SetSelectedAsDefault(DefaultRoles.Default));
        SetCommsCommand = new RelayCommand(() => SetSelectedAsDefault(DefaultRoles.Communications));
        SetBothCommand = new RelayCommand(() => SetSelectedAsDefault(DefaultRoles.Both));
        ToggleBluetoothCommand = new AsyncRelayCommand(ToggleBluetoothConnectionAsync, onError: ex => SetStatus($"Bluetooth error: {ex.Message}"));
        ToggleEndpointEnabledCommand = new RelayCommand(ToggleSelectedEndpointEnabled);
        ToggleAutoMonitorMicCommand = new RelayCommand(() => AutoMonitorSelectedMic = !AutoMonitorSelectedMic);
        ToggleTestCommand = new AsyncRelayCommand<DeviceRowViewModel>(
            row => row is not null ? ToggleTestAsync(row) : Task.CompletedTask,
            onError: ex => SetStatus($"Test error: {ex.Message}"));
        ToggleChannelTestCommand = new AsyncRelayCommand<ChannelPeakViewModel>(
            ch => ToggleChannelTestAsync(ch),
            onError: ex => SetStatus($"Channel test error: {ex.Message}"));
        CycleChannelsCommand = new AsyncRelayCommand(
            () => ToggleChannelTestAsync(null),
            onError: ex => SetStatus($"Channel test error: {ex.Message}"));
        ToggleRecordAbCommand = new AsyncRelayCommand(ToggleRecordAbAsync, onError: ex => SetStatus($"Recording error: {ex.Message}"));
        ClearTakesCommand = new RelayCommand(ClearSelectedTakes);
        LatencyTestCommand = new AsyncRelayCommand(MeasureAcousticLatencyAsync, onError: ex => SetStatus($"Latency test error: {ex.Message}"));
        HeadsetModeAbCommand = new AsyncRelayCommand(ToggleHeadsetModeAbAsync, onError: ex => SetStatus($"Headset A/B error: {ex.Message}"));
        ToggleTakePlaybackCommand = new AsyncRelayCommand<TakeRowViewModel>(
            line => line is not null ? ToggleTakePlaybackAsync(line) : Task.CompletedTask,
            onError: ex => SetStatus($"Playback error: {ex.Message}"));
        ToggleGlitchMonitorCommand = new RelayCommand(ToggleGlitchMonitor);
        ExitEventHistoryCommand = new RelayCommand(() => EventLog.ExitHistoryMode());
        OpenLogFolderCommand = new RelayCommand(OpenEventLogFolder);
        ClearEventsCommand = new RelayCommand(() => EventLog.Clear());
        StopMirrorCommand = new RelayCommand(StopMirroringAudio);
        ToggleMicMonitorCommand = new RelayCommand(ToggleSelectedMicMonitor);
        StopMicMonitorCommand = new RelayCommand(StopMicMonitor);
        RestoreDefaultFormatCommand = new RelayCommand(RestoreDefaultFormat);
        TestRawPlaybackCommand = new AsyncRelayCommand(TestRawPlaybackAsync, onError: ex => SetStatus($"Raw playback error: {ex.Message}"));
        CenterBalanceCommand = new RelayCommand(CenterSelectedChannelBalance);
        OpenSpatialSoundSettingsCommand = new RelayCommand(() => OpenWindowsSetting(WindowsSettingTarget.SoundSettings));

        _enumerationService.DevicesChanged += OnDevicesChanged;
        _enumerationService.EndpointNotified += OnEndpointNotified;
        _levelMeterService.LevelsUpdated += OnLevelsUpdated;
        _levelMeterService.CaptureStreamStatusChanged += OnCaptureStreamStatusChanged;
        _volumeService.VolumeChanged += OnExternalVolumeChanged;
        _sessionService.SessionsUpdated += OnSessionsUpdated;
        _sessionService.PeaksUpdated += OnSessionPeaks;
        _multiOutputService.SessionChanged += OnMultiOutputSessionChanged;
        _multiOutputService.ErrorOccurred += OnMultiOutputError;
        _micMonitorService.SessionChanged += OnMicMonitorSessionChanged;
        _micMonitorService.ErrorOccurred += OnMicMonitorError;
        _liveSpectrumService.SpectrumUpdated += OnLiveSpectrumUpdated;
        _liveSpectrumService.ErrorOccurred += OnLiveSpectrumError;
        _glitchMonitor.GlitchDetected += OnGlitchDetected;
        _glitchMonitor.ErrorOccurred += OnGlitchMonitorError;

        // The DataGrid binds to Devices, which WPF shows through this default view — filtering it hides rows
        // without removing them, so metering / volume / running tests are unaffected.
        _devicesView = CollectionViewSource.GetDefaultView(Devices);
        _devicesView.Filter = item => item is DeviceRowViewModel row && IsShown(row);
        ApplyGrouping();

        Refresh();
        LogStarted();
    }

    /// <summary>The event timeline (device, default, volume and test events), shown in the EVENTS panel.</summary>
    public EventLogViewModel EventLog { get; } = new();

    public PropertiesPanelViewModel PropertiesPanel { get; }
    public DriverPanelViewModel DriverPanel { get; }
    public ProcessesPanelViewModel ProcessesPanel { get; }
    public RecordingsPanelViewModel RecordingsPanel { get; }
    internal AudioTestCoordinator TestCoordinator => _testCoordinator;
    internal MicPrimingController MicPriming => _micPrimingController;

    public ICommand RefreshCommand { get; }
    public ICommand SetDefaultCommand { get; }
    public ICommand SetCommsCommand { get; }
    public ICommand SetBothCommand { get; }
    public ICommand ToggleBluetoothCommand { get; }
    public ICommand ToggleEndpointEnabledCommand { get; }
    public ICommand ToggleAutoMonitorMicCommand { get; }
    public ICommand ToggleTestCommand { get; }
    public ICommand ToggleChannelTestCommand { get; }
    public ICommand CycleChannelsCommand { get; }
    public ICommand ToggleRecordAbCommand { get; }
    public ICommand ClearTakesCommand { get; }
    public ICommand LatencyTestCommand { get; }
    public ICommand HeadsetModeAbCommand { get; }
    public ICommand ToggleTakePlaybackCommand { get; }
    public ICommand ToggleGlitchMonitorCommand { get; }
    public ICommand ExitEventHistoryCommand { get; }
    public ICommand OpenLogFolderCommand { get; }
    public ICommand ClearEventsCommand { get; }
    public ICommand StopMirrorCommand { get; }
    public ICommand ToggleMicMonitorCommand { get; }
    public ICommand StopMicMonitorCommand { get; }
    public ICommand RestoreDefaultFormatCommand { get; }
    public ICommand TestRawPlaybackCommand { get; }
    public ICommand CenterBalanceCommand { get; }
    public ICommand OpenSpatialSoundSettingsCommand { get; }

    // Every endpoint ever seen (never pruned), so events for a removed device can still be named, and a state
    // change can show the state it changed *from* (the notification is logged before the debounced Refresh).
    private readonly Dictionary<string, DeviceInfo> _knownDevices = new(StringComparer.OrdinalIgnoreCase);

    // Last known volume (whole %) and mute per endpoint, so a change can be logged as "from -> to".
    private readonly Dictionary<string, (int Percent, bool Muted)> _lastVolume = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<DeviceRowViewModel> Devices { get; } = new();

    // One group object per key, kept across refreshes (they carry the collapsed state).
    private readonly Dictionary<string, DeviceListGroup> _groups = new();

    private bool _groupByDevice;

    /// <summary>Groups the device list by physical device (container ID) instead of OUTPUTS / INPUTS.</summary>
    public bool GroupByDevice
    {
        get => _groupByDevice;
        set
        {
            if (!SetField(ref _groupByDevice, value)) return;
            foreach (var row in Devices) row.ShowDirection = value;
            ApplyGrouping();
        }
    }

    private void ApplyGrouping()
    {
        using (_devicesView.DeferRefresh())
        {
            _devicesView.GroupDescriptions.Clear();
            _devicesView.GroupDescriptions.Add(new PropertyGroupDescription(
                _groupByDevice ? nameof(DeviceRowViewModel.DeviceGroup) : nameof(DeviceRowViewModel.SectionGroup))
            {
                CustomSort = DeviceListGroup.Comparer,
            });
        }
    }

    private DeviceListGroup GroupFor(DeviceGroupInfo info)
    {
        if (!_groups.TryGetValue(info.Key, out var group))
        {
            _groups[info.Key] = group = new DeviceListGroup(info);
        }
        group.Update(info);
        return group;
    }

    private readonly ICollectionView _devicesView;

    // Visibility filters per non-active state. Active devices are always shown. Defaults: Disabled and NotPresent
    // (mostly stale endpoints from devices used once) hidden; Unplugged (real jacks with nothing plugged in) shown.
    private bool _showDisabledDevices;
    private bool _showNotPresentDevices;
    private bool _showUnpluggedDevices = true;

    public bool ShowDisabledDevices
    {
        get => _showDisabledDevices;
        set { if (SetField(ref _showDisabledDevices, value)) ApplyDeviceFilter(); }
    }

    public bool ShowNotPresentDevices
    {
        get => _showNotPresentDevices;
        set { if (SetField(ref _showNotPresentDevices, value)) ApplyDeviceFilter(); }
    }

    public bool ShowUnpluggedDevices
    {
        get => _showUnpluggedDevices;
        set { if (SetField(ref _showUnpluggedDevices, value)) ApplyDeviceFilter(); }
    }

    /// <summary>Number of devices in each state, shown next to its checkbox whether or not it's ticked.</summary>
    public int DisabledDeviceCount => CountInState(DeviceConnectionState.Disabled);
    public int NotPresentDeviceCount => CountInState(DeviceConnectionState.NotPresent);
    public int UnpluggedDeviceCount => CountInState(DeviceConnectionState.Unplugged);

    private int CountInState(DeviceConnectionState state) => Devices.Count(row => row.Device.State == state);

    private void ApplyDeviceFilter()
    {
        _devicesView.Refresh();
        if (SelectedDevice is null || !IsShown(SelectedDevice))
        {
            SelectedDevice = FirstShownDevice();
        }
    }

    // The endpoint the user just disabled here: it stays in the list (and selected) even while Disabled rows are
    // hidden, until another device is selected, so Enable is one click away.
    private string? _keepShownId;

    // Fast O(1) lookup of DeviceRowViewModel by endpoint ID, kept in sync with Devices.
    private readonly Dictionary<string, DeviceRowViewModel> _rowsById = new(StringComparer.OrdinalIgnoreCase);

    private string _deviceSearchText = "";
    public string DeviceSearchText
    {
        get => _deviceSearchText;
        set
        {
            string next = value ?? "";
            if (SetField(ref _deviceSearchText, next)) ApplyDeviceFilter();
        }
    }

    private bool IsShown(DeviceRowViewModel row)
    {
        bool stateOk = row.Device.Id == _keepShownId || row.Device.State switch
        {
            DeviceConnectionState.Disabled => _showDisabledDevices,
            DeviceConnectionState.NotPresent => _showNotPresentDevices,
            DeviceConnectionState.Unplugged => _showUnpluggedDevices,
            _ => true,
        };
        if (!stateOk) return false;
        if (string.IsNullOrWhiteSpace(_deviceSearchText)) return true;
        string q = _deviceSearchText.Trim();
        return row.Device.FriendlyName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.StateText.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.Device.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.UsageSuffix.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Selects a device by endpoint ID (e.g. from double-clicking an Event row), unhiding its state filter
    /// chip if needed so the row becomes visible.</summary>
    public bool SelectDeviceById(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        if (!_rowsById.TryGetValue(deviceId, out var row)) return false;
        if (!IsShown(row))
        {
            if (row.Device.State == DeviceConnectionState.Unplugged) ShowUnpluggedDevices = true;
            else if (row.Device.State == DeviceConnectionState.Disabled) ShowDisabledDevices = true;
            else if (row.Device.State == DeviceConnectionState.NotPresent) ShowNotPresentDevices = true;
            if (!string.IsNullOrWhiteSpace(_deviceSearchText)) DeviceSearchText = "";
        }
        SelectedDevice = row;
        return true;
    }

    private DeviceRowViewModel? FirstShownDevice() => Devices.FirstOrDefault(IsShown);

    /// <summary>Per-channel peaks for the currently selected device, for endpoints that report more than
    /// stereo (e.g. 5.1 surround). Resized in place as samples for the selection arrive.</summary>
    public ObservableCollection<ChannelPeakViewModel> SelectedDeviceChannelPeaks { get; } = new();

    private bool _hasChannels;
    /// <summary>Whether the channel strip has anything to show (the selected device is active and its format known).</summary>
    public bool HasChannels
    {
        get => _hasChannels;
        private set => SetField(ref _hasChannels, value);
    }

    private bool _canCycleChannels;
    public bool CanCycleChannels
    {
        get => _canCycleChannels;
        private set => SetField(ref _canCycleChannels, value);
    }

    private string _cycleChannelsToolTip = "";
    public string CycleChannelsToolTip
    {
        get => _cycleChannelsToolTip;
        private set => SetField(ref _cycleChannelsToolTip, value);
    }

    private bool _isSelectedDeviceTesting;
    /// <summary>A test (whole-device or per-channel) is running on the selected device — the strip's buttons stop it.</summary>
    public bool IsSelectedDeviceTesting
    {
        get => _isSelectedDeviceTesting;
        private set => SetField(ref _isSelectedDeviceTesting, value);
    }

    /// <summary>Names the strip's channels from the device's mix format (speaker positions for outputs).</summary>
    private void ApplyChannelLayout(IReadOnlyList<SpeakerChannel> layout)
    {
        while (SelectedDeviceChannelPeaks.Count > layout.Count)
        {
            SelectedDeviceChannelPeaks.RemoveAt(SelectedDeviceChannelPeaks.Count - 1);
        }
        for (int i = 0; i < layout.Count; i++)
        {
            if (i >= SelectedDeviceChannelPeaks.Count)
            {
                SelectedDeviceChannelPeaks.Add(new ChannelPeakViewModel(i));
            }
            SelectedDeviceChannelPeaks[i].ShortName = layout[i].ShortName;
            SelectedDeviceChannelPeaks[i].LongName = layout[i].LongName;
        }
        RefreshChannelControls();
    }

    private AudioTestSession? ActiveTestForDevice(string id)
    {
        if (_activeTests.TryGetValue(id, out var running)) return running;
        if (SelectedDevice is { } row
            && string.Equals(row.Device.Id, id, StringComparison.OrdinalIgnoreCase)
            && SelectedHeadsetPair is { } pair
            && string.Equals(pair.Input.Id, id, StringComparison.OrdinalIgnoreCase)
            && _activeTests.TryGetValue(pair.Output.Id, out var pairedRunning))
        {
            return pairedRunning;
        }
        return null;
    }

    /// <summary>Recomputes which channel-strip buttons are usable, their tooltips, and the playing highlight.</summary>
    private void RefreshChannelControls()
    {
        var row = SelectedDevice;
        string id = row?.Device.Id ?? "";
        bool isActive = row?.IsActive == true;
        bool isOutput = row?.IsOutput == true;
        var running = ActiveTestForDevice(id);
        var take = StripTake(id);
        bool canStart = isActive && (isOutput || take is not null);

        foreach (var vm in SelectedDeviceChannelPeaks)
        {
            vm.IsPlaying = running?.Channel == vm.Index;
            vm.CanPlay = running is not null || (canStart && (isOutput || vm.Index < take!.Channels));
            vm.PlayToolTip =
                running is not null ? "Stop the running test"
                : !isActive ? "The device isn't active"
                : isOutput ? $"Play the test music on {vm.LongName} ({vm.ShortName}) only"
                : take is not null ? $"Listen to {vm.LongName} of the {CaptureModeText.Name(take.Mode)} recording ({take.Duration.TotalSeconds:0.0} s) on the default output"
                : "Record first (Test on the device row, or Record A/B in Raw recording) — then listen to each channel here";
        }

        HasChannels = SelectedDeviceChannelPeaks.Count > 0;
        IsSelectedDeviceTesting = running is not null;
        CanCycleChannels = HasChannels && (running is not null || canStart);
        CycleChannelsToolTip =
            running is not null ? "Stop the running test"
            : !isActive ? "The device isn't active"
            : isOutput ? "Play a short excerpt on each channel in turn"
            : take is not null ? $"Listen to each channel of the {CaptureModeText.Name(take.Mode)} recording in turn"
            : "Record first (Test on the device row, or Record A/B in Raw recording) — then listen to each channel here";

        SyncTakeRows();
        OnPropertyChanged(nameof(SelectedHeadsetPair));
        OnPropertyChanged(nameof(HasSelectedHeadsetPair));
        OnPropertyChanged(nameof(HeadsetModeAbToolTip));
    }

    private DeviceRowViewModel? _selectedDevice;
    public DeviceRowViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetField(ref _selectedDevice, value)) return;
            if (_keepShownId is not null && value?.Device.Id != _keepShownId)
            {
                // Another device was picked: the disabled row follows the Disabled filter again. Deferred, so the
                // list isn't refiltered in the middle of its own selection change.
                _keepShownId = null;
                _dispatcher.BeginInvoke(DispatcherPriority.Background, () => _devicesView.Refresh());
            }
            OnPropertyChanged(nameof(CanSetDefaults));
            OnPropertyChanged(nameof(SessionsRouteHeader));
            OnPropertyChanged(nameof(IsSelectedNotPresent));
            OnPropertyChanged(nameof(CanRemoveGhostEndpoint));
            OnBluetoothButtonChanged();
            OnEnableButtonChanged();
            OnPrimingOptionChanged();
            OnPropertyChanged(nameof(CanOpenRecordingsPanel));
            OnPropertyChanged(nameof(CanMirrorSelectedOutput));
            OnPropertyChanged(nameof(IsSelectedOutput));
            OnPropertyChanged(nameof(IsSelectedActiveInput));
            OnPropertyChanged(nameof(CanMonitorSelectedMic));
            OnPropertyChanged(nameof(IsMonitoringSelectedMic));
            OnPropertyChanged(nameof(MicMonitorButtonText));
            OnPropertyChanged(nameof(SelectedMicCaptureError));
            OnPropertyChanged(nameof(IsSelectedMicMeterOpen));
            OnPropertyChanged(nameof(IsSelectedMicMeterPaused));
            NotifySelectedBandwidthChanged();
            SyncLiveSpectrumToSelection();
            if (!CanOpenRecordingsPanel && OpenSidePanel == SidePanel.Recordings)
            {
                OpenSidePanel = SidePanel.None;
            }
            EventLog.SelectedDeviceId = value?.Device.Id;
            UpdateCaptureStream();
            _sessionService.SetPeakDevice(PeakTargetDeviceId());
            SyncSelectedSessions();
            LoadSelectedDeviceDetails(value);
        }
    }

    private bool _isWindowMinimized;

    /// <summary>Set by the window. While it's minimised nobody sees the meters, so the selected mic is released.</summary>
    public bool IsWindowMinimized
    {
        get => _isWindowMinimized;
        set
        {
            if (SetField(ref _isWindowMinimized, value))
            {
                UpdateCaptureStream();
                SyncLiveSpectrumToSelection();
            }
        }
    }

    /// <summary>
    /// Holds a microphone open (so its meter is live) only while it's the selected row and the window isn't
    /// minimised; selecting anything else or minimising closes it. Opening a headset mic can switch the headset
    /// into call mode, so the app shouldn't keep doing that from the taskbar. A running mic test or A/B recording
    /// keeps its own capture open regardless. A mic being primed (<see cref="PrimeMicAfterConnectAsync"/>) is left
    /// alone until priming is over, so that closing the priming stream really closes the mic.
    /// </summary>
    private bool _autoMonitorSelectedMic = true;

    /// <summary>When true, selecting an active microphone opens a silent capture stream so its live level meter
    /// works. Turning it off lets you inspect Bluetooth/USB headset mics without putting them into call mode.</summary>
    public bool AutoMonitorSelectedMic
    {
        get => _autoMonitorSelectedMic;
        set
        {
            if (SetField(ref _autoMonitorSelectedMic, value))
            {
                UpdateCaptureStream();
                OnPropertyChanged(nameof(IsSelectedMicMeterOpen));
                OnPropertyChanged(nameof(IsSelectedMicMeterPaused));
            }
        }
    }

    public bool IsSelectedMicMeterOpen =>
        _autoMonitorSelectedMic && !_isWindowMinimized
        && SelectedDevice is { IsOutput: false, IsActive: true } row
        && !_micPrimingController.IsPriming(row.Device.Id);

    public bool IsSelectedMicMeterPaused =>
        !_autoMonitorSelectedMic && SelectedDevice is { IsOutput: false, IsActive: true };

    private void UpdateCaptureStream() =>
        _levelMeterService.SetCaptureStreamDevice(
            _autoMonitorSelectedMic && !_isWindowMinimized && SelectedDevice?.Device.Direction == AudioDirection.Input
                                    && !_micPrimingController.IsPriming(SelectedDevice.Device.Id)
                ? SelectedDevice.Device.Id
                : null);

    private DeviceDetails? _selectedDeviceDetails;
    public DeviceDetails? SelectedDeviceDetails
    {
        get => _selectedDeviceDetails;
        private set => SetField(ref _selectedDeviceDetails, value);
    }

    // Stored as volatile int so OnEndpointNotified (Core Audio notification thread) can read it safely.
    private volatile int _openSidePanel;

    /// <summary>Which panel the right-hand column shows (the tabs pick it); None collapses
    /// the column. The property store is only read while the PROPERTIES panel is open: opening it fetches the
    /// selected device's properties, closing it drops them. Events are recorded whatever is shown.</summary>
    public SidePanel OpenSidePanel
    {
        get => (SidePanel)_openSidePanel;
        set
        {
            var previous = (SidePanel)_openSidePanel;
            if (previous == value) return;
            _openSidePanel = (int)value;
            OnPropertyChanged(nameof(OpenSidePanel));
            OnPropertyChanged(nameof(IsPropertiesPanelOpen));
            OnPropertyChanged(nameof(IsEventsPanelOpen));
            OnPropertyChanged(nameof(IsProcessesPanelOpen));
            OnPropertyChanged(nameof(IsRecordingsPanelOpen));
            OnPropertyChanged(nameof(IsDriverPanelOpen));
            OnPropertyChanged(nameof(IsSettingsPanelOpen));
            if (value == SidePanel.Properties)
            {
                LoadSelectedDeviceProperties(SelectedDevice);
            }
            else if (previous == SidePanel.Properties)
            {
                SelectedDeviceProperties = null;
            }
            if (value == SidePanel.Processes)
            {
                RefreshAppRoutes();
            }
            if (value == SidePanel.Driver)
            {
                LoadSelectedDeviceInventory(SelectedDevice);
            }
            else if (previous == SidePanel.Driver)
            {
                SelectedDeviceInventory = null;
            }
            if (value == SidePanel.Settings)
            {
                LoadSelectedEndpointSettings(SelectedDevice);
            }
            else if (previous == SidePanel.Settings)
            {
                SelectedEndpointSettings = null;
            }
        }
    }

    // One bool per tab, for the tabs' toggle buttons: checking one opens its panel (closing any other).
    public bool IsPropertiesPanelOpen { get => OpenSidePanel == SidePanel.Properties; set => SetSidePanel(SidePanel.Properties, value); }
    public bool IsEventsPanelOpen { get => OpenSidePanel == SidePanel.Events; set => SetSidePanel(SidePanel.Events, value); }
    public bool IsProcessesPanelOpen { get => OpenSidePanel == SidePanel.Processes; set => SetSidePanel(SidePanel.Processes, value); }
    public bool IsRecordingsPanelOpen { get => OpenSidePanel == SidePanel.Recordings; set => SetSidePanel(SidePanel.Recordings, value); }
    public bool IsDriverPanelOpen { get => OpenSidePanel == SidePanel.Driver; set => SetSidePanel(SidePanel.Driver, value); }
    public bool IsSettingsPanelOpen { get => OpenSidePanel == SidePanel.Settings; set => SetSidePanel(SidePanel.Settings, value); }

    /// <summary>Capture panel works for any active device: Raw/Call/Standard A/B recording for mics, and WASAPI
    /// loopback capture for outputs.</summary>
    public bool CanOpenRecordingsPanel => SelectedDevice?.IsActive == true;

    private void SetSidePanel(SidePanel panel, bool open)
    {
        if (open)
        {
            OpenSidePanel = panel;
        }
        else if (OpenSidePanel == panel)
        {
            OpenSidePanel = SidePanel.None;
        }
    }

    /// <summary>The selected device's property-store dump; null while the panel is closed or still loading.</summary>
    public IReadOnlyList<PropertyEntry>? SelectedDeviceProperties
    {
        get => PropertiesPanel.AllProperties;
        private set
        {
            if (ReferenceEquals(PropertiesPanel.AllProperties, value)) return;
            PropertiesPanel.AllProperties = value;
            OnPropertyChanged(nameof(SelectedDeviceProperties));
            OnPropertyChanged(nameof(FilteredDeviceProperties));
            OnPropertyChanged(nameof(PropertiesCountText));
        }
    }

    public string PropertySearchText
    {
        get => PropertiesPanel.SearchText;
        set
        {
            string next = value ?? "";
            if (PropertiesPanel.SearchText == next) return;
            PropertiesPanel.SearchText = next;
            OnPropertyChanged(nameof(PropertySearchText));
            OnPropertyChanged(nameof(FilteredDeviceProperties));
            OnPropertyChanged(nameof(PropertiesCountText));
        }
    }

    public bool KnownPropertyKeysOnly
    {
        get => PropertiesPanel.KnownKeysOnly;
        set
        {
            if (PropertiesPanel.KnownKeysOnly == value) return;
            PropertiesPanel.KnownKeysOnly = value;
            OnPropertyChanged(nameof(KnownPropertyKeysOnly));
            OnPropertyChanged(nameof(FilteredDeviceProperties));
            OnPropertyChanged(nameof(PropertiesCountText));
        }
    }

    public IReadOnlyList<PropertyEntry>? FilteredDeviceProperties => PropertiesPanel.FilteredProperties;

    public string PropertiesCountText => PropertiesPanel.CountText;

    public static IReadOnlyList<PropertyEntry>? FilterProperties(IReadOnlyList<PropertyEntry>? source, string? search, bool knownOnly) =>
        PropertiesPanelViewModel.Filter(source, search, knownOnly);

    public string FormatShownPropertiesForCopy() => PropertiesPanel.FormatShownForCopy();

    /// <summary>The selected device's driver, USB connection and audio effects (the Driver tab); null while the tab
    /// is closed or still loading.</summary>
    public DeviceInventory? SelectedDeviceInventory
    {
        get => DriverPanel.Inventory;
        private set
        {
            if (ReferenceEquals(DriverPanel.Inventory, value)) return;
            DriverPanel.Inventory = value;
            OnPropertyChanged(nameof(SelectedDeviceInventory));
        }
    }

    private string? _statusMessage;
    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    private StatusSeverity _statusSeverity = StatusSeverity.Info;
    public StatusSeverity StatusSeverity
    {
        get => _statusSeverity;
        private set => SetField(ref _statusSeverity, value);
    }

    public string ThemePreferenceText => Views.ThemeManager.UserPreferenceName switch
    {
        "Dark" => "Dark",
        "Light" => "Light",
        _ => "Follow Windows (System)",
    };

    public bool HasThemeCommandLineOverride => Views.ThemeManager.HasCommandLineOverride;

    public void SetThemePreference(string preference)
    {
        Views.ThemeManager.SetUserPreference(preference);
        OnPropertyChanged(nameof(ThemePreferenceText));
        SetStatus($"Theme set to {ThemePreferenceText}.", StatusSeverity.Success);
    }

    private readonly Dictionary<string, AudioTestSession> _activeTests = new(StringComparer.OrdinalIgnoreCase);

    // Last mic recording per input device and processing mode (Standard from the row's Test button; Raw, Call and
    // Standard from Record A/B), why a mode couldn't be recorded, and which recording the channel strip plays.
    // Bounded to at most MaxCachedTakeDevices devices so uncompressed float audio buffers don't accumulate forever.
    internal const int MaxCachedTakeDevices = 4;
    private readonly Dictionary<string, Dictionary<CaptureMode, RecordedTake>> _takes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<CaptureMode, string>> _takeErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CaptureMode> _stripMode = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _takeOrder = new(); // oldest first, for LRU eviction

    private RecordedTake? StripTake(string id) =>
        _takes.TryGetValue(id, out var byMode) && _stripMode.TryGetValue(id, out var mode) && byMode.TryGetValue(mode, out var take)
            ? take
            : null;

    private void StoreTakes(string id, IReadOnlyList<RecordedTake> takes, IReadOnlyDictionary<CaptureMode, string>? errors, CaptureMode stripPreference)
    {
        if (!_takes.TryGetValue(id, out var byMode)) _takes[id] = byMode = new();
        if (!_takeErrors.TryGetValue(id, out var errorsByMode)) _takeErrors[id] = errorsByMode = new();
        foreach (var take in takes)
        {
            byMode[take.Mode] = take;
            errorsByMode.Remove(take.Mode);
        }
        foreach (var (mode, error) in errors ?? new Dictionary<CaptureMode, string>())
        {
            byMode.Remove(mode); // an older take would be mistaken for this recording
            errorsByMode[mode] = error;
        }
        if (takes.Count > 0)
        {
            _stripMode[id] = takes.Any(t => t.Mode == stripPreference) ? stripPreference : takes[0].Mode;
        }
        _takeOrder.Remove(id);
        _takeOrder.Add(id);
        EvictOldTakes(keepId: id);
    }

    private void EvictOldTakes(string keepId)
    {
        string? selectedId = SelectedDevice?.Device.Id;
        while (_takeOrder.Count > MaxCachedTakeDevices)
        {
            string? victim = _takeOrder.FirstOrDefault(id => id != keepId && id != selectedId && !_activeTests.ContainsKey(id));
            if (victim is null) break;
            _takeOrder.Remove(victim);
            _takes.Remove(victim);
            _takeErrors.Remove(victim);
            _stripMode.Remove(victim);
        }
    }

    private bool _canClearSelectedTakes;
    /// <summary>True when the selected mic has stored takes (or errors) that can be cleared from memory.</summary>
    public bool CanClearSelectedTakes
    {
        get => _canClearSelectedTakes;
        private set => SetField(ref _canClearSelectedTakes, value);
    }

    /// <summary>Drops the in-memory recordings kept for the currently selected microphone.</summary>
    public void ClearSelectedTakes()
    {
        var row = SelectedDevice;
        if (row is null) return;
        string id = row.Device.Id;
        if (_activeTests.ContainsKey(id)) return;
        if (!_takes.Remove(id) && !_takeErrors.Remove(id)) return;
        _takeErrors.Remove(id);
        _stripMode.Remove(id);
        _takeOrder.Remove(id);
        _bandwidthByDevice.Remove(id);
        RefreshChannelControls();
        NotifySelectedBandwidthChanged();
        SetStatus($"Cleared the stored recordings for \"{row.Device.FriendlyName}\".");
    }

    // ---- CAPTURE (inputs: Raw / Call / Standard A/B; outputs: WASAPI loopback) ----

    private readonly TakeRowViewModel[] _inputTakeRows =
    [
        new TakeRowViewModel(CaptureMode.Raw),
        new TakeRowViewModel(CaptureMode.Communications),
        new TakeRowViewModel(CaptureMode.Standard),
    ];

    private readonly TakeRowViewModel[] _outputTakeRows =
    [
        new TakeRowViewModel(CaptureMode.Loopback),
        new TakeRowViewModel(CaptureMode.AppLoopback),
    ];

    /// <summary>Take rows for the selected device: Raw/Call/Standard for inputs, Loopback for outputs.</summary>
    public ObservableCollection<TakeRowViewModel> SelectedDeviceTakes { get; } = new();

    private bool _showRecordings;
    /// <summary>The Capture section applies (any active input or output is selected).</summary>
    public bool ShowRecordings
    {
        get => _showRecordings;
        private set => SetField(ref _showRecordings, value);
    }

    private string _recordingsSummary = "";
    public string RecordingsSummary
    {
        get => _recordingsSummary;
        private set => SetField(ref _recordingsSummary, value);
    }

    private string _recordButtonText = "Record A/B";
    public string RecordButtonText
    {
        get => _recordButtonText;
        private set => SetField(ref _recordButtonText, value);
    }

    private string _recordingsDescription = "";
    public string RecordingsDescription
    {
        get => _recordingsDescription;
        private set => SetField(ref _recordingsDescription, value);
    }

    private string _recordAbToolTip = "";
    public string RecordAbToolTip
    {
        get => _recordAbToolTip;
        private set => SetField(ref _recordAbToolTip, value);
    }

    private void SyncTakeRows()
    {
        var row = SelectedDevice;
        string id = row?.Device.Id ?? "";
        bool active = row?.IsActive == true;
        bool isOutput = row?.IsOutput == true;
        ShowRecordings = active;

        var targetRows = isOutput ? _outputTakeRows : _inputTakeRows;
        if (SelectedDeviceTakes.Count != targetRows.Length || (targetRows.Length > 0 && SelectedDeviceTakes[0] != targetRows[0]))
        {
            SelectedDeviceTakes.Clear();
            foreach (var r in targetRows) SelectedDeviceTakes.Add(r);
        }

        var running = ActiveTestForDevice(id);
        _takes.TryGetValue(id, out var byMode);
        _takeErrors.TryGetValue(id, out var errors);
        var strip = StripTake(id);
        foreach (var line in SelectedDeviceTakes)
        {
            RecordedTake? take = byMode?.GetValueOrDefault(line.Mode);
            bool playing = running?.PlayingMode == line.Mode;
            bool canPlay = running is not null ? playing : take is not null && active;
            string tip = playing ? "Stop playback"
                : running is not null ? "A test is running on this device"
                : take is null ? "Not recorded yet"
                : $"Play the whole {line.Name} recording ({take.Duration.TotalSeconds:0.0} s)";
            line.Update(take, errors?.GetValueOrDefault(line.Mode), strip?.Mode == line.Mode, playing, canPlay, tip);
        }

        CanClearSelectedTakes = running is null && ((byMode?.Count ?? 0) > 0 || (errors?.Count ?? 0) > 0);
        RecordButtonText = running is not null ? "Stop" : isOutput ? "Record loopback" : "Record A/B";

        if (!active)
        {
            RecordingsSummary = "";
            RecordingsDescription = "Select an active microphone (Raw/Call/Standard A/B) or active output (WASAPI loopback capture).";
        }
        else if (isOutput)
        {
            RecordingsSummary = "WASAPI loopback capture (what Windows plays through this output)";
            RecordingsDescription = "Record loopback captures what is playing on this output (post-mix) so you can inspect its waveform, export WAV, or compare with Audio enhancements on/off.";
        }
        else
        {
            RecordingsSummary = SelectedDeviceDetails?.Id != id ? ""
                : SelectedDeviceDetails.RawProcessingSupported switch
                {
                    true => "The driver supports raw capture",
                    false => "The driver says it can't do raw capture (Raw may still be processed)",
                    null => "",
                };
            RecordingsDescription = "Record A/B records this mic three ways at the same time — Raw (no processing), Call (what Teams / Webex receive: what the other side of a call hears, before the app's own processing) and Standard (most apps) — then plays Raw and Call back to back. Pick a line to play its channels from the channel strip.";
        }

        RecordAbToolTip = running is not null
            ? "Stop the running test"
            : isOutput
                ? "Capture what is playing through this output via WASAPI loopback (uses the chosen duration and Record only setting)."
                : "Record from this mic in Raw, Call and Standard at the same time — speak while it records — " +
                  "then play Raw and Call back to back.\n" +
                  "Raw: straight from the mic. Call: what call apps (Teams, Webex…) receive, i.e. what the other side hears " +
                  "before the app's own processing. Standard: what most other apps receive.";
    }

    private string? _playbackOutputDeviceId;
    private int _recordingDurationSeconds = 5;
    private bool _recordOnly;

    /// <summary>Supported mic recording durations in seconds (0 = manual stop up to 60 s).</summary>
    public static readonly int[] RecordingDurationOptions = [3, 5, 10, 0];

    /// <summary>Recording duration in seconds (3, 5, 10, or 0 for manual stop).</summary>
    public int RecordingDurationSeconds
    {
        get => _recordingDurationSeconds;
        set
        {
            if (_recordingDurationSeconds == value) return;
            _recordingDurationSeconds = value;
            OnPropertyChanged(nameof(RecordingDurationSeconds));
            OnPropertyChanged(nameof(RecordingDurationLabel));
        }
    }

    public string RecordingDurationLabel => FormatRecordingDuration(_recordingDurationSeconds);

    public static string FormatRecordingDuration(int seconds) => seconds <= 0 ? "Manual stop" : $"{seconds} s";

    /// <summary>When true, mic tests and Record A/B stop after recording without automatic playback.</summary>
    public bool RecordOnly
    {
        get => _recordOnly;
        set
        {
            if (_recordOnly == value) return;
            _recordOnly = value;
            OnPropertyChanged(nameof(RecordOnly));
        }
    }

    private TimeSpan RecordingDurationSpan => _recordingDurationSeconds <= 0
        ? TimeSpan.Zero
        : TimeSpan.FromSeconds(_recordingDurationSeconds);

    public void ExportTakeToWav(TakeRowViewModel line, string path)
    {
        if (line.Take is not { } take) return;
        try
        {
            TakeWavExporter.WriteWav(take, path);
            SetStatus($"Saved {line.Name} recording to {System.IO.Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't export WAV: {ex.Message}");
        }
    }

    /// <summary>Output endpoint ID used for mic-test and A/B take playback, or null for the Windows default Multimedia output.</summary>
    public string? PlaybackOutputDeviceId
    {
        get => _playbackOutputDeviceId;
        set
        {
            if (string.Equals(_playbackOutputDeviceId, value, StringComparison.OrdinalIgnoreCase)) return;
            _playbackOutputDeviceId = value;
            OnPropertyChanged(nameof(PlaybackOutputDeviceId));
            OnPropertyChanged(nameof(PlaybackOutputLabel));
        }
    }

    /// <summary>Returns the chosen playback output if it is still active, otherwise null (Windows default).</summary>
    public string? EffectivePlaybackOutputDeviceId => ResolvePlaybackOutputDeviceId(
        _playbackOutputDeviceId,
        Devices.Where(d => d.IsOutput && d.IsActive).Select(d => d.Device));

    public string PlaybackOutputLabel => FormatPlaybackOutputLabel(
        _playbackOutputDeviceId,
        Devices.Where(d => d.IsOutput && d.IsActive).Select(d => d.Device));

    public IReadOnlyList<DeviceInfo> ActiveOutputDevices =>
        Devices.Where(d => d.IsOutput && d.IsActive).Select(d => d.Device).ToList();

    internal static string? ResolvePlaybackOutputDeviceId(string? selectedId, IEnumerable<DeviceInfo> activeOutputs)
    {
        if (string.IsNullOrWhiteSpace(selectedId)) return null;
        return activeOutputs.Any(d => string.Equals(d.Id, selectedId, StringComparison.OrdinalIgnoreCase))
            ? selectedId
            : null;
    }

    internal static string FormatPlaybackOutputLabel(string? selectedId, IEnumerable<DeviceInfo> activeOutputs)
    {
        if (string.IsNullOrWhiteSpace(selectedId)) return "Default output";
        var match = activeOutputs.FirstOrDefault(d => string.Equals(d.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        return match is not null ? match.FriendlyName : "Default output";
    }

    /// <summary>Records the selected mic in every processing mode at once (or captures WASAPI loopback on the selected
    /// output) — or stops the test running on it.</summary>
    public async Task ToggleRecordAbAsync()
    {
        var row = SelectedDevice;
        if (row is null || !row.IsActive) return;

        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }

        string name = row.Device.FriendlyName;
        string durationHint = RecordingDurationSeconds <= 0 ? "until you click Stop" : $"for {RecordingDurationSeconds} s";
        if (row.IsOutput)
        {
            await RunTestAsync(id, name, _testService.StartOutputLoopbackCapture(id, EffectivePlaybackOutputDeviceId, RecordingDurationSpan, RecordOnly),
                $"Capturing loopback audio from \"{name}\" ({durationHint})… play audio on this output, or click Stop to end early.",
                "Output loopback capture");
            return;
        }

        await RunTestAsync(id, name, _testService.StartModeComparison(id, EffectivePlaybackOutputDeviceId, RecordingDurationSpan, RecordOnly),
            $"Recording from \"{name}\" ({durationHint}) in Raw, Call and Standard at the same time — speak now… click Stop to end early.",
            "A/B recording (Raw, Call, Standard)");
    }

    /// <summary>Captures only one application's audio (Windows 10 2004+ process loopback) into the Capture tab's
    /// App capture row, switching to the app's output device so its waveform and WAV export appear immediately.</summary>
    public async Task RecordAppLoopbackAsync(SessionRowViewModel sessionRow)
    {
        if (!sessionRow.IsOutput || sessionRow.Info.ProcessId <= 0) return;

        var deviceRow = Devices.FirstOrDefault(d => string.Equals(d.Device.Id, sessionRow.Info.DeviceId, StringComparison.OrdinalIgnoreCase))
            ?? SelectedDevice;
        if (deviceRow is null || !deviceRow.IsActive) return;

        string id = deviceRow.Device.Id;
        if (_activeTests.TryGetValue(id, out var running))
        {
            running.Stop();
            return;
        }

        if (SelectedDevice != deviceRow) SelectedDevice = deviceRow;
        OpenSidePanel = SidePanel.Recordings;

        string durationHint = RecordingDurationSeconds <= 0 ? "until you click Stop" : $"for {RecordingDurationSeconds} s";
        await RunTestAsync(id, deviceRow.Device.FriendlyName,
            _testService.StartAppLoopbackCapture(sessionRow.Info.ProcessId, sessionRow.AppName, EffectivePlaybackOutputDeviceId, RecordingDurationSpan, RecordOnly),
            $"Capturing audio from \"{sessionRow.AppName}\" (PID {sessionRow.Info.ProcessId}, {durationHint})… click Stop to end early.",
            $"Per-app capture ({sessionRow.AppName})");
    }

    /// <summary>Plays one whole recording of the selected mic — or stops the test running on it.</summary>
    public async Task ToggleTakePlaybackAsync(TakeRowViewModel line)
    {
        var row = SelectedDevice;
        if (row is null) return;

        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }
        if (line.Take is not { } take) return;

        string name = row.Device.FriendlyName;
        await RunTestAsync(id, name, _testService.StartTakePlayback(new[] { take }, name, EffectivePlaybackOutputDeviceId),
            $"Playing the {line.Name} recording of \"{name}\" — {CaptureModeText.Description(line.Mode)}…",
            $"Playback of the {line.Name} recording");
    }

    private readonly Dictionary<string, BandwidthResult> _bandwidthByDevice = new(StringComparer.OrdinalIgnoreCase);

    public BandwidthResult? SelectedDeviceBandwidth =>
        SelectedDevice is { } row && _bandwidthByDevice.TryGetValue(row.Device.Id, out var res) ? res : null;

    public bool HasSelectedDeviceBandwidth => SelectedDeviceBandwidth is not null;

    public string SelectedDeviceBandwidthText => SelectedDeviceBandwidth?.SummaryText ?? "";

    public string SelectedDeviceQualityText => SelectedDeviceBandwidth?.Quality.ShortSummary ?? "";

    private void NotifySelectedBandwidthChanged()
    {
        OnPropertyChanged(nameof(SelectedDeviceBandwidth));
        OnPropertyChanged(nameof(HasSelectedDeviceBandwidth));
        OnPropertyChanged(nameof(SelectedDeviceBandwidthText));
        OnPropertyChanged(nameof(SelectedDeviceQualityText));
    }

    private async Task AnalyzeTakeBandwidthAsync(string deviceId, RecordedTake take, bool logEvent = false)
    {
        try
        {
            var result = await Task.Run(() => BandwidthAnalyzer.Analyze(take));
            if (_disposed) return;
            _bandwidthByDevice[deviceId] = result;
            if (SelectedDevice?.Device.Id == deviceId)
            {
                NotifySelectedBandwidthChanged();
            }
            if (logEvent)
            {
                LogForDevice(deviceId, AudioEventKind.TestProgress, AudioEventSource.ThisApp,
                    $"{result.SummaryText} ({result.Quality.ShortSummary})");
            }
        }
        catch
        {
            // Non-fatal: keep UI responsive even on unexpected take shapes.
        }
    }

    /// <summary>Makes the channel strip play the channels of this recording.</summary>
    public void SelectStripTake(TakeRowViewModel line)
    {
        var row = SelectedDevice;
        if (row is null || line.Take is null) return;
        _stripMode[row.Device.Id] = line.Mode;
        RefreshChannelControls();
        _ = AnalyzeTakeBandwidthAsync(row.Device.Id, line.Take);
    }

    /// <summary>Raised on the UI thread with a fresh sample whenever the *currently selected* device
    /// reports a new level — the view wires this straight to the big detail-panel graph.</summary>
    public event EventHandler<LevelSample>? SelectedDeviceLevelChanged;

    public void Refresh()
    {
        if (_disposed) return;
        string? previousId = SelectedDevice?.Device.Id;
        var latest = _enumerationService.GetDevices();
        var activeIds = latest.Where(d => d.State == DeviceConnectionState.Active)
            .Select(d => d.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = latest
            .OrderBy(d => d.Direction)
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var latestIds = ordered.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Stop metering anything that's gone *or* no longer active (for inputs this also closes the capture
        // stream the meter keeps open).
        foreach (var id in _rowsById.Keys.Where(id => !activeIds.Contains(id)))
        {
            _levelMeterService.StopMonitoring(id);
        }

        foreach (var id in _volumeService.MonitoredDeviceIds.Where(id => !activeIds.Contains(id)).ToList())
        {
            _volumeService.StopMonitoring(id);
        }

        // Remove rows for endpoints that disappeared from Windows.
        bool needsViewRefresh = false;
        for (int i = Devices.Count - 1; i >= 0; i--)
        {
            var old = Devices[i];
            if (!latestIds.Contains(old.Device.Id))
            {
                old.VolumeEditedByUser -= OnRowVolumeEdited;
                old.MuteEditedByUser -= OnRowMuteEdited;
                _rowsById.Remove(old.Device.Id);
                Devices.RemoveAt(i);
                needsViewRefresh = true;
            }
        }

        var deviceGroups = DeviceGrouping.ByDevice(latest);
        bool selectedDeviceUpdated = false;
        for (int i = 0; i < ordered.Count; i++)
        {
            var info = ordered[i];
            _knownDevices[info.Id] = info;
            var sectionGroup = GroupFor(DeviceGrouping.SectionOf(info.Direction));
            var deviceGroup = GroupFor(deviceGroups[info.Id]);

            if (_rowsById.TryGetValue(info.Id, out var row))
            {
                var oldState = row.Device.State;
                var oldGroup = row.DeviceGroup;
                bool changed = row.UpdateDevice(info);
                row.SectionGroup = sectionGroup;
                row.DeviceGroup = deviceGroup;
                row.ShowDirection = _groupByDevice;

                if (oldState != info.State || !ReferenceEquals(oldGroup, deviceGroup))
                {
                    needsViewRefresh = true;
                }
                if (changed && string.Equals(info.Id, previousId, StringComparison.OrdinalIgnoreCase))
                {
                    selectedDeviceUpdated = true;
                }

                int existingIndex = Devices.IndexOf(row);
                if (existingIndex >= 0 && existingIndex != i)
                {
                    Devices.Move(existingIndex, i);
                }
            }
            else
            {
                row = new DeviceRowViewModel(info)
                {
                    SectionGroup = sectionGroup,
                    DeviceGroup = deviceGroup,
                    ShowDirection = _groupByDevice,
                };
                row.VolumeEditedByUser += OnRowVolumeEdited;
                row.MuteEditedByUser += OnRowMuteEdited;
                _rowsById[info.Id] = row;
                Devices.Insert(i, row);
                needsViewRefresh = true;
            }

            ApplyTestState(row);
            if (info.State == DeviceConnectionState.Active)
            {
                _levelMeterService.StartMonitoring(info.Id, TimeSpan.FromMilliseconds(100));
                var volume = _volumeService.StartMonitoring(info.Id);
                row.ApplyVolumeState(volume);
                if (volume is { } v)
                {
                    _lastVolume[info.Id] = (ToPercent(v.Volume), v.Muted);
                }
            }
            else
            {
                row.ApplyVolumeState(null);
                row.CurrentPeak = 0;
            }
            row.ApplySessions(SessionsOf(info.Id));
        }

        _sessionService.SetDevices(activeIds);

        if (needsViewRefresh)
        {
            _devicesView.Refresh();
        }

        var nextSelected = previousId is not null
            && _rowsById.TryGetValue(previousId, out var prevRow)
            && IsShown(prevRow)
            ? prevRow
            : FirstShownDevice();

        if (!ReferenceEquals(SelectedDevice, nextSelected))
        {
            SelectedDevice = nextSelected;
        }
        else if (selectedDeviceUpdated && SelectedDevice is not null)
        {
            NotifySelectionStateProperties();
            UpdateCaptureStream();
            SyncSelectedSessions();
            LoadSelectedDeviceDetails(SelectedDevice);
        }

        OnPropertyChanged(nameof(DisabledDeviceCount));
        OnPropertyChanged(nameof(NotPresentDeviceCount));
        OnPropertyChanged(nameof(UnpluggedDeviceCount));
        // Notify properties that depend on the set of active devices even when SelectedDevice itself didn't change.
        OnPropertyChanged(nameof(ActiveOutputDevices));
        OnPropertyChanged(nameof(CanMirrorSelectedOutput));
        OnPropertyChanged(nameof(PlaybackOutputLabel));
        OnPropertyChanged(nameof(MicMonitorOutputLabel));
        OnPropertyChanged(nameof(CanMonitorSelectedMic));
        OnPropertyChanged(nameof(SelectedHeadsetPair));
        OnPropertyChanged(nameof(HasSelectedHeadsetPair));
        OnPropertyChanged(nameof(HeadsetModeAbToolTip));
    }

    private void NotifySelectionStateProperties()
    {
        OnPropertyChanged(nameof(CanSetDefaults));
        OnPropertyChanged(nameof(SessionsRouteHeader));
        OnPropertyChanged(nameof(IsSelectedNotPresent));
        OnPropertyChanged(nameof(CanRemoveGhostEndpoint));
        OnBluetoothButtonChanged();
        OnEnableButtonChanged();
        OnPrimingOptionChanged();
        OnPropertyChanged(nameof(CanOpenRecordingsPanel));
        OnPropertyChanged(nameof(CanMirrorSelectedOutput));
        OnPropertyChanged(nameof(IsSelectedOutput));
        OnPropertyChanged(nameof(IsSelectedActiveInput));
        OnPropertyChanged(nameof(CanMonitorSelectedMic));
        OnPropertyChanged(nameof(IsMonitoringSelectedMic));
        OnPropertyChanged(nameof(MicMonitorButtonText));
        OnPropertyChanged(nameof(SelectedMicCaptureError));
        OnPropertyChanged(nameof(IsSelectedMicMeterOpen));
        OnPropertyChanged(nameof(IsSelectedMicMeterPaused));
        NotifySelectedBandwidthChanged();
        SyncLiveSpectrumToSelection();
    }

    /// <summary>Default roles can only be assigned to an endpoint that's currently active — Windows rejects
    /// disabled / unplugged / not-present ones.</summary>
    public bool CanSetDefaults => SelectedDevice?.Device.State == DeviceConnectionState.Active;

    /// <summary>Assigns the given default role(s) to the currently selected device.</summary>
    public void SetSelectedAsDefault(DefaultRoles roles)
    {
        if (SelectedDevice is { } row) SetDeviceAsDefault(row.Device, roles);
    }

    /// <summary>Assigns the given default role(s) to <paramref name="device"/> (used by toolbar and tray menu).</summary>
    public void SetDeviceAsDefault(DeviceInfo device, DefaultRoles roles)
    {
        if (roles == DefaultRoles.None) return;

        string roleText = roles switch
        {
            DefaultRoles.Default => "default device",
            DefaultRoles.Communications => "default communications device",
            _ => "default and default communications device",
        };

        try
        {
            _anomalyDetector.RecordSelfDefaultRequest(device.Direction, DateTimeOffset.Now);
            if (roles.HasFlag(DefaultRoles.Default))
            {
                _defaultDeviceService.SetDefaultDevice(device.Id);
            }
            if (roles.HasFlag(DefaultRoles.Communications))
            {
                _defaultDeviceService.SetDefaultCommunicationsDevice(device.Id);
            }
            SetStatus($"Set \"{device.FriendlyName}\" as the {roleText}.");
            LogForDevice(device.Id, AudioEventKind.DefaultRequested, AudioEventSource.ThisApp, $"Set as the {roleText}");
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to set \"{device.FriendlyName}\" as the {roleText}: {ex.Message}");
            LogForDevice(device.Id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Failed to set as the {roleText}: {ex.Message}");
        }

        // Refresh even on partial failure (e.g. Default succeeded, Communications threw) so the role badges
        // reflect what Windows actually has now. Debounced: the change also triggers device notifications.
        RequestRefresh();
    }

    /// <summary>Toggles mute on the current default device for <paramref name="direction"/> (used by tray menu).</summary>
    public void ToggleMuteDefaultDevice(AudioDirection direction)
    {
        var row = Devices.FirstOrDefault(d => d.Device.Direction == direction && d.Device.IsDefaultDevice && d.IsActive)
                  ?? Devices.FirstOrDefault(d => d.Device.Direction == direction && d.IsActive);
        if (row is null) return;
        row.IsMuted = !row.IsMuted;
    }

    // ---- Background & system tray preferences ------------------------------------------------------------------------

    /// <summary>Raised when an audio anomaly (unexpected default hijack, mid-stream mic drop) should notify the user.</summary>
    public event EventHandler<AudioAnomalyAlert>? AnomalyAlertRaised;

    public bool MinimizeToTray
    {
        get => _backgroundPreferences.MinimizeToTray;
        set
        {
            if (_backgroundPreferences.MinimizeToTray == value) return;
            _backgroundPreferences.MinimizeToTray = value;
            OnPropertyChanged(nameof(MinimizeToTray));
            OnPropertyChanged(nameof(ShouldShowTrayIcon));
        }
    }

    public bool CloseToTray
    {
        get => _backgroundPreferences.CloseToTray;
        set
        {
            if (_backgroundPreferences.CloseToTray == value) return;
            _backgroundPreferences.CloseToTray = value;
            OnPropertyChanged(nameof(CloseToTray));
            OnPropertyChanged(nameof(ShouldShowTrayIcon));
        }
    }

    public bool StartWithWindows
    {
        get => _backgroundPreferences.StartWithWindows;
        set
        {
            if (_backgroundPreferences.StartWithWindows == value) return;
            try
            {
                _backgroundPreferences.StartWithWindows = value;
                OnPropertyChanged(nameof(StartWithWindows));
                SetStatus(value ? "Audio Device Debugger will start with Windows (minimized to tray)." : "Disabled starting with Windows.");
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't update Start with Windows: {ex.Message}");
            }
        }
    }

    public bool NotifyOnAnomalies
    {
        get => _backgroundPreferences.NotifyOnAnomalies;
        set
        {
            if (_backgroundPreferences.NotifyOnAnomalies == value) return;
            _backgroundPreferences.NotifyOnAnomalies = value;
            OnPropertyChanged(nameof(NotifyOnAnomalies));
            OnPropertyChanged(nameof(ShouldShowTrayIcon));
        }
    }

    public bool NotifyOnMicAccess
    {
        get => _backgroundPreferences.NotifyOnMicAccess;
        set
        {
            if (_backgroundPreferences.NotifyOnMicAccess == value) return;
            _backgroundPreferences.NotifyOnMicAccess = value;
            OnPropertyChanged(nameof(NotifyOnMicAccess));
            OnPropertyChanged(nameof(ShouldShowTrayIcon));
        }
    }

    public bool ShouldShowTrayIcon => MinimizeToTray || CloseToTray || NotifyOnAnomalies || NotifyOnMicAccess;

    private void RaiseAnomalyAlert(AudioAnomalyAlert? alert)
    {
        if (alert is not null && NotifyOnAnomalies)
        {
            AnomalyAlertRaised?.Invoke(this, alert);
        }
    }

    private void RaiseMicAccessAlert(AudioAnomalyAlert? alert)
    {
        if (alert is not null && NotifyOnMicAccess)
        {
            AnomalyAlertRaised?.Invoke(this, alert);
        }
    }

    // ---- Administrator rights ----------------------------------------------------------------------------------------

    /// <summary>Whether the app runs with administrator rights. Controls that need them are marked with
    /// <c>AdminOnly.IsRequired</c> and greyed out otherwise.</summary>
    public bool IsElevated => AppElevation.IsElevated;

    private bool _isRestartingAsAdmin;

    /// <summary>False while Windows' UAC prompt is up, so a second click doesn't start a second copy.</summary>
    public bool CanRestartAsAdmin => !IsElevated && !_isRestartingAsAdmin;

    /// <summary>Starts this exe again with administrator rights (and the same arguments). Returns true once the new
    /// copy has started; the caller then closes this one. If the user cancels the UAC prompt, this copy keeps
    /// running.</summary>
    public async Task<bool> RestartAsAdminAsync()
    {
        if (!CanRestartAsAdmin) return false;

        _isRestartingAsAdmin = true;
        OnPropertyChanged(nameof(CanRestartAsAdmin));
        SetStatus("Restarting as administrator — confirm in the Windows prompt…");
        try
        {
            var args = SingleInstance.WithoutInternalArgs(Environment.GetCommandLineArgs().Skip(1))
                .Append($"{SingleInstance.ReplacingPidPrefix}{Environment.ProcessId}")
                .ToArray();
            // Off the UI thread: ShellExecute blocks while the UAC prompt is up.
            var result = await Task.Run(() => AppElevation.RestartElevated(args));
            if (result.HasStarted) return true;

            SetStatus(result.WasCancelled
                ? "Restart as administrator cancelled; still running without admin rights."
                : $"Couldn't restart as administrator: {result.Error}");
            return false;
        }
        finally
        {
            _isRestartingAsAdmin = false;
            OnPropertyChanged(nameof(CanRestartAsAdmin));
        }
    }

    // ---- Enable / disable an endpoint ------------------------------------------------------------------------------

    /// <summary>Any endpoint Windows still has (Not present ones are only remembered, not there to switch).</summary>
    public bool CanToggleEndpointEnabled =>
        SelectedDevice?.Device is { } d && d.State != DeviceConnectionState.NotPresent;

    private bool IsSelectedDisabled => SelectedDevice?.Device.State == DeviceConnectionState.Disabled;

    /// <summary>"Enable" while the selected endpoint is disabled, else "Disable".</summary>
    public string EnableButtonText => IsSelectedDisabled ? "Enable" : "Disable";

    /// <summary>Segoe Fluent glyph: a check mark for Enable, the "blocked" sign for Disable.</summary>
    public string EnableButtonGlyph => IsSelectedDisabled ? "\uE73E" : "\uE733";

    public string EnableButtonToolTip => SelectedDevice?.Device switch
    {
        null => "Select a device to enable or disable it",
        { State: DeviceConnectionState.NotPresent } => "This device isn't connected; Windows only remembers it",
        { State: DeviceConnectionState.Disabled } => "Enable this endpoint again, like Enable in the Windows Sound settings",
        { Direction: AudioDirection.Input } => "Disable this input, like Disable in the Windows Sound settings: apps can't use it until it's enabled again. Disabling a headset's mic stops apps from switching the headset into call mode.",
        _ => "Disable this output, like Disable in the Windows Sound settings: apps can't use it until it's enabled again. The device's other endpoints keep working.",
    };

    private void OnEnableButtonChanged()
    {
        OnPropertyChanged(nameof(CanToggleEndpointEnabled));
        OnPropertyChanged(nameof(EnableButtonText));
        OnPropertyChanged(nameof(EnableButtonGlyph));
        OnPropertyChanged(nameof(EnableButtonToolTip));
    }

    /// <summary>Disables the selected endpoint, or enables it if it is disabled. Only that endpoint, like Windows:
    /// a headset's mic can be disabled while its speaker keeps playing.</summary>
    public void ToggleSelectedEndpointEnabled()
    {
        var row = SelectedDevice;
        if (row is null || !CanToggleEndpointEnabled) return;

        var device = row.Device;
        bool enable = device.State == DeviceConnectionState.Disabled;
        string verb = enable ? "enable" : "disable";
        try
        {
            _defaultDeviceService.SetEndpointEnabled(device.Id, enable);
            if (!enable) _keepShownId = device.Id;
            SetStatus(enable
                ? $"Enabled \"{device.FriendlyName}\"."
                : $"Disabled \"{device.FriendlyName}\": apps can't use it until it's enabled again.");
            LogForDevice(device.Id, AudioEventKind.EnableRequested, AudioEventSource.ThisApp, enable ? "Enabled" : "Disabled");
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to {verb} \"{device.FriendlyName}\": {ex.Message}");
            LogForDevice(device.Id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Failed to {verb}: {ex.Message}");
        }
        RequestRefresh();
    }

    // ---- Bluetooth connect / disconnect ----------------------------------------------------------------------------

    private bool _isBluetoothRequestRunning;

    /// <summary>A Bluetooth endpoint that Windows still knows (paired): Active means connected, Unplugged means paired
    /// but not connected. Not present (unpaired) and Disabled endpoints can't be connected from here.</summary>
    private static bool IsConnectable(DeviceInfo d) =>
        d.IsBluetooth && d.State is DeviceConnectionState.Active or DeviceConnectionState.Unplugged;

    public bool CanToggleBluetoothConnection =>
        !_isBluetoothRequestRunning && SelectedDevice?.Device is { } d && IsConnectable(d);

    /// <summary>"Disconnect" while the selected Bluetooth endpoint is active (connected), else "Connect".</summary>
    public string BluetoothButtonText =>
        SelectedDevice?.Device is { IsBluetooth: true, State: DeviceConnectionState.Active } ? "Disconnect" : "Connect";

    public string BluetoothButtonToolTip => SelectedDevice?.Device switch
    {
        null => "Select a Bluetooth device to connect or disconnect it",
        { IsBluetooth: false } => "Only for devices paired with Windows over Bluetooth (not USB dongles or wired devices)",
        { State: DeviceConnectionState.Active } => "Disconnect this Bluetooth device from Windows (it stays paired), like Disconnect in the Windows Sound settings",
        { State: DeviceConnectionState.Unplugged } => "Connect this paired Bluetooth device, like Connect in the Windows Sound settings. The device has to be on and in range.",
        { State: DeviceConnectionState.Disabled } => "This endpoint is disabled in Windows",
        _ => "Windows doesn't know this Bluetooth device any more (not paired): pair it in the Windows Bluetooth settings first",
    };

    private void OnBluetoothButtonChanged()
    {
        OnPropertyChanged(nameof(CanToggleBluetoothConnection));
        OnPropertyChanged(nameof(BluetoothButtonText));
        OnPropertyChanged(nameof(BluetoothButtonToolTip));
    }

    /// <summary>Connects the selected Bluetooth device if it isn't connected, disconnects it if it is. Acts on every
    /// Bluetooth endpoint of the same physical device (container), like the Windows Sound settings: a headset's
    /// Headphones (A2DP) and Hands-Free endpoints go up or down together.</summary>
    public async Task ToggleBluetoothConnectionAsync()
    {
        var row = SelectedDevice;
        if (row is null || !CanToggleBluetoothConnection) return;

        var selected = row.Device;
        bool connect = selected.State != DeviceConnectionState.Active;
        var endpointIds = _knownDevices.Values
            .Where(d => IsConnectable(d) && (d.Id == selected.Id || (selected.ContainerId is { } c && d.ContainerId == c)))
            .Select(d => d.Id)
            .Append(selected.Id)
            .Distinct()
            .ToList();
        string name = selected.InterfaceName ?? selected.FriendlyName;
        string verb = connect ? "connect" : "disconnect";

        _isBluetoothRequestRunning = true;
        OnBluetoothButtonChanged();
        try
        {
            int profiles = await _bluetoothService.SetConnectedAsync(endpointIds, connect);
            string what = profiles == 1 ? "1 Bluetooth audio profile" : $"{profiles} Bluetooth audio profiles";
            SetStatus(connect
                ? $"Asked Windows to connect \"{name}\" ({what}). The device has to be on and in range; its endpoints turn Active once it is connected."
                : $"Asked Windows to disconnect \"{name}\" ({what}). It stays paired.");
            LogForDevice(selected.Id, AudioEventKind.ConnectionRequested, AudioEventSource.ThisApp,
                $"Asked Windows to {verb} the Bluetooth device ({what})");
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to {verb} \"{name}\": {ex.Message}");
            LogForDevice(selected.Id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Failed to {verb} the Bluetooth device: {ex.Message}");
        }
        finally
        {
            _isBluetoothRequestRunning = false;
            OnBluetoothButtonChanged();
        }
        RequestRefresh();
    }

    // ---- Prime mic on connect --------------------------------------------------------------------------------------

    // Some Bluetooth headsets (seen on a Jabra Evolve3 75, on Windows and Android) deliver a robotic-sounding first
    // mic stream after connecting; the next stream is fine. Priming opens and closes the mic once, right after it
    // connects, so the stream an app opens later is the healthy second one.
    private static readonly TimeSpan PrimeSettleDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan PrimeDuration = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PrimeReleaseDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>The option only applies to Bluetooth mics (connected or not).</summary>
    public bool CanPrimeSelectedMic => SelectedDevice?.Device is { Direction: AudioDirection.Input, IsBluetooth: true };

    /// <summary>"Prime mic on connect" for the selected mic, kept per endpoint across restarts.</summary>
    public bool PrimeSelectedMicOnConnect
    {
        get => CanPrimeSelectedMic && _micPrimingController.IsEnabled(SelectedDevice!.Device.Id);
        set
        {
            if (!CanPrimeSelectedMic) return;
            var device = SelectedDevice!.Device;
            try
            {
                _micPrimingController.SetEnabled(device, value);
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't save the setting: {ex.Message}");
            }
            OnPropertyChanged(nameof(PrimeSelectedMicOnConnect));
        }
    }

    private void OnPrimingOptionChanged()
    {
        OnPropertyChanged(nameof(CanPrimeSelectedMic));
        OnPropertyChanged(nameof(PrimeSelectedMicOnConnect));
    }

    private Task PrimeMicAfterConnectAsync(string id) =>
        _micPrimingController.PrimeAfterConnectAsync(id, _shutdown.Token);

    /// <summary>Schedules a Refresh shortly from now, restarting the delay if one is already pending.</summary>
    private void RequestRefresh()
    {
        if (_disposed) return;
        _refreshDebounce.Stop();
        _refreshDebounce.Start();
    }

    private OutputTestSignal _selectedOutputSignal = OutputTestSignal.Music;

    /// <summary>Signal used when running an output Test or per-channel speaker test.</summary>
    public OutputTestSignal SelectedOutputSignal
    {
        get => _selectedOutputSignal;
        set
        {
            if (_selectedOutputSignal == value) return;
            _selectedOutputSignal = value;
            OnPropertyChanged(nameof(SelectedOutputSignal));
            OnPropertyChanged(nameof(SelectedOutputSignalText));
            OnPropertyChanged(nameof(SelectedOutputSignalToolTip));
        }
    }

    public string SelectedOutputSignalText => OutputTestSignalText.Name(_selectedOutputSignal);

    public string SelectedOutputSignalToolTip =>
        $"Output test signal: {OutputTestSignalText.Name(_selectedOutputSignal)} — {OutputTestSignalText.Description(_selectedOutputSignal)}";

    public bool IsSelectedOutput => SelectedDevice?.IsOutput == true;

    /// <summary>Starts a test on the row's device, or — if one is already running there — stops its current
    /// phase (output: stop the test signal; mic: stop recording and play back what was captured, or stop playback).</summary>
    public async Task ToggleTestAsync(DeviceRowViewModel row)
    {
        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }

        string name = row.Device.FriendlyName;
        if (row.Device.Direction == AudioDirection.Output)
        {
            var signal = _selectedOutputSignal;
            string label = OutputTestSignalText.Name(signal);
            await RunTestAsync(id, name, _testService.StartTestSound(id, signal), $"Playing {label} on \"{name}\"…", label);
        }
        else
        {
            await RunTestAsync(id, name, _testService.StartRecordAndPlayback(id, EffectivePlaybackOutputDeviceId, RecordingDurationSpan, RecordOnly),
                RecordOnly
                    ? $"Recording from \"{name}\"… click stop to end recording."
                    : $"Recording from \"{name}\"… click stop to end recording early and play it back.",
                RecordOnly ? "Mic recording (record only)" : "Mic test (record, then play back)");
        }
    }

    /// <summary>Selects <paramref name="signal"/> and plays it immediately on <paramref name="row"/>.</summary>
    public async Task PlayOutputSignalAsync(DeviceRowViewModel row, OutputTestSignal signal)
    {
        if (!row.IsOutput || !row.IsActive) return;
        SelectedOutputSignal = signal;
        if (_activeTests.TryGetValue(row.Device.Id, out var running))
        {
            running.Stop();
            return;
        }
        string label = OutputTestSignalText.Name(signal);
        await RunTestAsync(row.Device.Id, row.Device.FriendlyName,
            _testService.StartTestSound(row.Device.Id, signal),
            $"Playing {label} on \"{row.Device.FriendlyName}\"…", label);
    }

    /// <summary>
    /// Channel strip: plays one channel (<paramref name="channel"/>) or every channel in turn (null) of the selected
    /// device — test music on that output channel only, or that channel of the last mic recording. If a test is
    /// already running on the device, this stops it instead.
    /// </summary>
    public async Task ToggleChannelTestAsync(ChannelPeakViewModel? channel)
    {
        var row = SelectedDevice;
        if (row is null) return;

        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }

        string name = row.Device.FriendlyName;
        var channels = channel is null
            ? SelectedDeviceChannelPeaks.Select(c => c.Index).ToList()
            : new List<int> { channel.Index };

        if (row.Device.Direction == AudioDirection.Output)
        {
            if (channels.Count == 0) return;
            var signal = _selectedOutputSignal;
            string signalLabel = OutputTestSignalText.Name(signal);
            string status = channel is null
                ? $"Playing {signalLabel} on each channel of \"{name}\" in turn…"
                : $"Playing {signalLabel} on {channel.LongName} ({channel.ShortName}) of \"{name}\" only…";
            string label = channel is null
                ? $"{signalLabel} on each channel in turn"
                : $"{signalLabel} on {channel.LongName} ({channel.ShortName}) only";
            await RunTestAsync(id, name, _testService.StartChannelTestSound(id, channels, signal), status, label);
        }
        else
        {
            if (StripTake(id) is not { } take) return;
            channels = channels.Where(c => c < take.Channels).ToList();
            if (channels.Count == 0) return;
            string mode = CaptureModeText.Name(take.Mode);
            string status = channel is null
                ? $"Playing each channel of the {mode} recording of \"{name}\" in turn…"
                : $"Playing {channel.LongName} of the {mode} recording of \"{name}\"…";
            string label = channel is null
                ? $"Each channel of the {mode} recording in turn"
                : $"{channel.LongName} of the {mode} recording";
            await RunTestAsync(id, name, _testService.StartChannelPlayback(take, name, channels, EffectivePlaybackOutputDeviceId), status, label);
        }
    }

    /// <summary>Stops any active test on the selected device, or runs an exclusive-mode playback test at
    /// <paramref name="format"/> to verify the output genuinely opens and renders in exclusive mode.</summary>
    public async Task TestExclusiveModeAsync(EndpointFormat format)
    {
        var row = SelectedDevice;
        if (row is null || !row.IsOutput || !row.IsActive) return;

        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }

        string name = row.Device.FriendlyName;
        await RunTestAsync(id, name, _testService.StartExclusiveTestSound(id, format),
            $"Testing exclusive-mode playback on \"{name}\" at {format.Label}… click Stop to end early.",
            $"Exclusive-mode test ({format.Label})");
    }

    /// <summary>Stops any active test on the selected output, or plays the test clip with AUDCLNT_STREAMOPTIONS_RAW
    /// (render processing bypassed) to compare against normal processed playback.</summary>
    public async Task TestRawPlaybackAsync()
    {
        var row = SelectedDevice;
        if (row is null || !row.IsOutput || !row.IsActive) return;

        string id = row.Device.Id;
        if (ActiveTestForDevice(id) is { } running)
        {
            running.Stop();
            return;
        }

        string name = row.Device.FriendlyName;
        await RunTestAsync(id, name, _testService.StartRawTestSound(id),
            $"Playing test clip on \"{name}\" in raw mode (render processing bypassed)… click Stop to end early.",
            "Raw playback test");
    }

    /// <summary>Tracks a running test (row button state, channel highlight, status) until it completes; keeps a
    /// mic test's recording for per-channel playback.</summary>
    private async Task RunTestAsync(string id, string deviceName, AudioTestSession session, string startStatus, string testLabel)
    {
        _activeTests[id] = session;
        LogForDevice(id, AudioEventKind.TestStarted, AudioEventSource.ThisApp, $"{testLabel} started");
        session.PhaseChanged += (_, phase) => _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            UpdateRowTestState(id);
            if (phase == AudioTestPhase.PlayingBack && _activeTests.ContainsKey(id))
            {
                SetStatus($"Playing back the recording from \"{deviceName}\"… click stop to end playback.");
            }
        });
        session.Progress += (_, step) => _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            LogForDevice(id, AudioEventKind.TestProgress, AudioEventSource.ThisApp, step.Detail, step.Timestamp);
        });
        session.ChannelChanged += (_, channel) => _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (!string.Equals(SelectedDevice?.Device.Id, id, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var vm in SelectedDeviceChannelPeaks)
            {
                vm.IsPlaying = vm.Index == channel;
            }
            var playing = SelectedDeviceChannelPeaks.FirstOrDefault(vm => vm.Index == channel);
            if (playing is not null && _activeTests.ContainsKey(id))
            {
                SetStatus($"Channel test on \"{deviceName}\": now playing {playing.LongName} ({playing.ShortName})…");
            }
        });
        session.PlayingModeChanged += (_, mode) => _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (string.Equals(SelectedDevice?.Device.Id, id, StringComparison.OrdinalIgnoreCase)) SyncTakeRows();
            if (mode is { } m && _activeTests.ContainsKey(id))
            {
                SetStatus($"Playing the {CaptureModeText.Name(m)} recording of \"{deviceName}\" — {CaptureModeText.Description(m)}… click Stop to end.");
            }
        });
        UpdateRowTestState(id);
        RefreshChannelControls();
        SetStatus(startStatus);

        try
        {
            var outcome = await session.Completion;
            if (session.Take is { } take)
            {
                StoreTakes(id, new[] { take }, null, CaptureMode.Standard);
            }
            if (session.ModeTakes.Count > 0 || session.ModeErrors.Count > 0)
            {
                StoreTakes(id, session.ModeTakes, session.ModeErrors, CaptureMode.Raw);
            }
            var analyzedTake = session.ModeTakes.FirstOrDefault(t => t.Mode == CaptureMode.Raw)
                ?? session.ModeTakes.FirstOrDefault()
                ?? session.Take;
            if (analyzedTake is not null)
            {
                await AnalyzeTakeBandwidthAsync(id, analyzedTake, logEvent: true);
            }
            string statusLine = analyzedTake is not null && _bandwidthByDevice.TryGetValue(id, out var bw)
                ? $"{outcome.Message} {bw.BadgeText} · {bw.Quality.ShortSummary}"
                : outcome.Message;
            SetStatus(statusLine);
            LogForDevice(id, outcome.Success ? AudioEventKind.TestFinished : AudioEventKind.Error,
                AudioEventSource.ThisApp, outcome.Message);
        }
        catch (Exception ex)
        {
            SetStatus($"Test failed: {ex.Message}");
            LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"{testLabel} failed: {ex.Message}");
        }
        finally
        {
            _activeTests.Remove(id);
            UpdateRowTestState(id);
            RefreshChannelControls();
        }
    }

    /// <summary>Stops the active test on the selected device, or any running test if none is active on the selected device.</summary>
    public bool StopActiveTests()
    {
        if (SelectedDevice is { } row && _activeTests.TryGetValue(row.Device.Id, out var selectedSession))
        {
            selectedSession.Stop();
            return true;
        }
        if (_activeTests.Count > 0)
        {
            foreach (var session in _activeTests.Values.ToList()) session.Stop();
            return true;
        }
        return false;
    }

    // Rows are rebuilt on every Refresh, so a running test is tracked by device ID rather than by row.
    private void UpdateRowTestState(string deviceId)
    {
        var row = Devices.FirstOrDefault(d => d.Device.Id == deviceId);
        if (row is not null) ApplyTestState(row);
    }

    /// <summary>Syncs a row's Test button (Test ▶ / Test ■ / Playback ■) with any test running on its device.</summary>
    private void ApplyTestState(DeviceRowViewModel row)
    {
        _activeTests.TryGetValue(row.Device.Id, out var session);
        row.IsTesting = session is not null;
        row.IsPlayingBack = session?.Phase == AudioTestPhase.PlayingBack;
    }

    private BluetoothBatteryInfo? _selectedDeviceBattery;
    public BluetoothBatteryInfo? SelectedDeviceBattery
    {
        get => _selectedDeviceBattery;
        private set
        {
            if (SetField(ref _selectedDeviceBattery, value))
            {
                OnPropertyChanged(nameof(HasSelectedDeviceBattery));
                OnPropertyChanged(nameof(SelectedDeviceBatteryText));
                OnPropertyChanged(nameof(SelectedDeviceBatteryGlyph));
                OnPropertyChanged(nameof(IsSelectedDeviceBatteryLow));
                OnPropertyChanged(nameof(SelectedDeviceBatteryToolTip));
            }
        }
    }

    public bool HasSelectedDeviceBattery => _selectedDeviceBattery is not null;
    public string SelectedDeviceBatteryText => _selectedDeviceBattery?.DisplayText ?? "";
    public string SelectedDeviceBatteryGlyph => _selectedDeviceBattery?.Glyph ?? "";
    public bool IsSelectedDeviceBatteryLow => _selectedDeviceBattery?.IsLow == true;
    public string? SelectedDeviceBatteryToolTip => _selectedDeviceBattery?.ToolTip;

    private void LoadSelectedDeviceDetails(DeviceRowViewModel? row)
    {
        SelectedDeviceDetails = null;
        SelectedDeviceBattery = null;
        SelectedDeviceChannelPeaks.Clear();
        RefreshChannelControls();
        if (row is null) return;

        string id = row.Device.Id;
        bool isBluetooth = row.Device.IsBluetooth;
        var token = _shutdown.Token;
        Task.Run(() =>
        {
            if (token.IsCancellationRequested) return;
            try
            {
                var details = _detailsService.GetDetails(id);
                var battery = isBluetooth ? BluetoothBatteryService.TryReadBattery(id) : null;
                if (token.IsCancellationRequested) return;
                _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && SelectedDevice?.Device.Id == id)
                    {
                        SelectedDeviceDetails = details;
                        SelectedDeviceBattery = battery;
                        ApplyChannelLayout(details.SharedModeFormat?.ChannelLayout ?? Array.Empty<SpeakerChannel>());
                        SyncSelectedChannelBalances(id);
                    }
                });
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                _dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    SetStatus($"Couldn't load device details: {ex.Message}");
                    LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't load device details: {ex.Message}");
                });
            }
        });

        LoadSelectedDeviceProperties(row);
        LoadSelectedDeviceInventory(row);
        LoadSelectedEndpointSettings(row);
    }

    /// <summary>Reads the Driver tab's inventory for <paramref name="row"/> in the background — only while that tab is
    /// open. Results that arrive after the selection changed or the tab closed are discarded.</summary>
    private void LoadSelectedDeviceInventory(DeviceRowViewModel? row)
    {
        SelectedDeviceInventory = null;
        if (row is null || !IsDriverPanelOpen) return;

        string id = row.Device.Id;
        string name = row.Device.FriendlyName;
        var token = _shutdown.Token;
        Task.Run(() =>
        {
            if (token.IsCancellationRequested) return;
            var inventory = _inventoryService.GetInventory(id, name);
            if (token.IsCancellationRequested) return;
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && IsDriverPanelOpen && SelectedDevice?.Device.Id == id)
                {
                    SelectedDeviceInventory = inventory;
                }
            });
        });
    }

    // ---- Settings tab (N6): format, exclusive mode, enhancements -------------------------------------------------------

    private EndpointSettingsViewModel? _selectedEndpointSettings;

    /// <summary>The selected device's endpoint settings (the Settings tab); null while the tab is closed, still
    /// loading, or the device isn't active.</summary>
    public EndpointSettingsViewModel? SelectedEndpointSettings
    {
        get => _selectedEndpointSettings;
        private set
        {
            var old = _selectedEndpointSettings;
            if (!SetField(ref _selectedEndpointSettings, value)) return;
            if (old is not null)
            {
                old.EditedByUser -= OnEndpointSettingEdited;
                old.HardwareControlEdited -= OnHardwareControlEdited;
                old.ChannelBalanceEdited -= OnChannelBalanceEdited;
            }
            if (value is not null)
            {
                value.EditedByUser += OnEndpointSettingEdited;
                value.HardwareControlEdited += OnHardwareControlEdited;
                value.ChannelBalanceEdited += OnChannelBalanceEdited;
            }
        }
    }

    private string _settingsPlaceholder = "Select a device.";

    /// <summary>What the Settings tab says while it has no endpoint settings to show.</summary>
    public string SettingsPlaceholder
    {
        get => _settingsPlaceholder;
        private set => SetField(ref _settingsPlaceholder, value);
    }

    /// <summary>Reads the Settings tab's values for <paramref name="row"/> in the background — only while that tab is
    /// open. A re-read of the device already shown updates it in place (no flicker after each list refresh).</summary>
    private void LoadSelectedEndpointSettings(DeviceRowViewModel? row)
    {
        if (row is null || !IsSettingsPanelOpen || !row.IsActive)
        {
            SelectedEndpointSettings = null;
            SettingsPlaceholder = row is null ? "Select a device."
                : "Endpoint settings can be read and changed while the device is active (connected and enabled).";
            return;
        }

        string id = row.Device.Id;
        if (SelectedEndpointSettings?.DeviceId != id)
        {
            SelectedEndpointSettings = null;
            SettingsPlaceholder = "Reading the device's settings...";
        }
        _ = ReadEndpointSettingsAsync(id, row.IsOutput);
    }

    private async Task ReadEndpointSettingsAsync(string id, bool isOutput)
    {
        var topology = _topologyService.ReadAsync(id, isOutput);
        EndpointSettingsViewModel shown;
        try
        {
            var settings = await _settingsService.ReadAsync(id);
            if (!IsSettingsPanelOpen || SelectedDevice?.Device.Id != id) return;
            if (SelectedEndpointSettings is { } current && current.DeviceId == id)
            {
                if (!current.IsBusy) current.Update(settings);
                shown = current;
            }
            else
            {
                shown = new EndpointSettingsViewModel(settings, isOutput);
                SelectedEndpointSettings = shown;
            }
            SyncSelectedChannelBalances(id);
        }
        catch (Exception ex)
        {
            _ = topology.ContinueWith(t => t.Exception, TaskScheduler.Default); // observed; the settings error says enough
            if (!IsSettingsPanelOpen || SelectedDevice?.Device.Id != id) return;
            SelectedEndpointSettings = null;
            SettingsPlaceholder = $"Couldn't read the device's settings: {ex.Message}";
            return;
        }

        IReadOnlyList<HardwareControl>? controls = null;
        string? error = null;
        try
        {
            controls = TopologyFormat.Controls(await topology);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        if (SelectedEndpointSettings == shown) shown.SetHardwareControls(controls, error);
    }

    /// <summary>Re-reads the Settings tab soon if it shows <paramref name="deviceId"/> (e.g. its volume changed, which
    /// moves a hardware volume node).</summary>
    private void ScheduleSettingsReread(string deviceId)
    {
        if (_disposed) return;
        if (OpenSidePanel != SidePanel.Settings || !string.Equals(SelectedDevice?.Device.Id, deviceId, StringComparison.OrdinalIgnoreCase)) return;
        _settingsReread.Stop();
        _settingsReread.Start();
    }

    /// <summary>Applies a hardware control change. A slider drag produces many edits: while one is being applied,
    /// further edits only mark the control, and its latest value is applied next.</summary>
    private async void OnHardwareControlEdited(object? sender, HardwareControlViewModel control)
    {
        if (sender is not EndpointSettingsViewModel settings) return;
        if (control.IsApplying)
        {
            control.HasPendingEdit = true;
            return;
        }

        string id = settings.DeviceId;
        string name = DescribeDevice(id).Name ?? id;
        control.IsApplying = true;
        try
        {
            HardwareControl applied;
            do
            {
                control.HasPendingEdit = false;
                applied = control.Current;
                await _topologyService.ApplyAsync(id, settings.IsOutput, applied);
            }
            while (control.HasPendingEdit);

            string what = applied.Kind == TopologyControlKind.Volume
                ? $"{applied.Name} set to {TopologyFormat.Db(applied.LevelDb)}"
                : $"{control.SwitchLabel}: {(applied.Enabled ? "on" : "off")}";
            SetStatus($"{what} on \"{name}\".");
            // One line per control while it keeps changing (a slider drag), showing the latest value.
            var entry = NewDeviceEvent(id, AudioEventKind.SettingRequested, AudioEventSource.ThisApp, what, DateTimeOffset.Now);
            EventLog.AddOrMerge(entry, $"hardware|{id}|{applied.GlobalId}", TimeSpan.FromSeconds(1),
                (existing, incoming) => existing with { Detail = incoming.Detail });
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't change {control.Name} on \"{name}\": {ex.Message}");
            LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't change {control.Name}: {ex.Message}");
        }
        finally
        {
            control.IsApplying = false;
        }
        ScheduleSettingsReread(id);
    }

    private async void OnEndpointSettingEdited(object? sender, EndpointSetting setting)
    {
        if (sender is not EndpointSettingsViewModel settings) return;
        string id = settings.DeviceId;
        bool on;
        string what, attempt;
        Func<Task> change;
        switch (setting)
        {
            case EndpointSetting.Format when settings.SelectedFormat is { } format:
                (what, attempt) = ($"Format set to {format.Label}", $"set the format to {format.Label}");
                change = () => _settingsService.SetFormatAsync(id, format);
                break;
            case EndpointSetting.ExclusiveAllowed:
                on = settings.ExclusiveAllowed;
                (what, attempt) = on ? ("Exclusive mode allowed", "allow exclusive mode") : ("Exclusive mode not allowed", "disallow exclusive mode");
                change = () => _settingsService.SetExclusiveAllowedAsync(id, on);
                break;
            case EndpointSetting.ExclusivePriority:
                on = settings.ExclusivePriority;
                (what, attempt) = on
                    ? ("Exclusive-mode apps get priority", "give exclusive-mode apps priority")
                    : ("Exclusive-mode apps don't get priority", "take priority away from exclusive-mode apps");
                change = () => _settingsService.SetExclusivePriorityAsync(id, on);
                break;
            case EndpointSetting.Enhancements:
                on = settings.EnhancementsEnabled;
                (what, attempt) = on ? ("Audio enhancements on", "switch audio enhancements on") : ("Audio enhancements off", "switch audio enhancements off");
                change = () => _settingsService.SetEnhancementsEnabledAsync(id, on);
                break;
            default:
                return;
        }
        await ApplyEndpointSettingAsync(settings, setting, what, attempt, change);
    }

    /// <summary>Applies one change, reports it (status line, event log), then re-reads what Windows now has — which
    /// also puts a control back if the change failed.</summary>
    private async Task ApplyEndpointSettingAsync(EndpointSettingsViewModel settings, EndpointSetting setting, string what,
        string attempt, Func<Task> change)
    {
        string id = settings.DeviceId;
        string name = DescribeDevice(id).Name ?? id;
        // Format / enhancements restart streams on this endpoint; pause live mic monitoring and resume it afterwards
        // so the user hears the immediate effect without hitting AUDCLNT_E_DEVICE_INVALIDATED.
        MicMonitorSessionInfo? resumeMonitor =
            setting is EndpointSetting.Format or EndpointSetting.Enhancements
            && _micMonitorService.ActiveSession is { } activeMon
            && string.Equals(activeMon.MicDeviceId, id, StringComparison.OrdinalIgnoreCase)
                ? activeMon
                : null;
        if (resumeMonitor is not null) _micMonitorService.Stop();

        settings.IsBusy = true;
        try
        {
            await change();
            SetStatus($"{what} for \"{name}\".");
            LogForDevice(id, AudioEventKind.SettingRequested, AudioEventSource.ThisApp, what);
        }
        catch (Exception ex)
        {
            string reason = setting == EndpointSetting.Format && ex.HResult == AudclntEUnsupportedFormat
                ? "the driver (or its effects) doesn't accept that format in shared mode, though it does in exclusive mode"
                : ex.Message;
            SetStatus($"Couldn't {attempt} on \"{name}\": {reason}.");
            LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't {attempt}: {reason}");
        }
        finally
        {
            settings.IsBusy = false;
        }

        if (resumeMonitor is not null && !_disposed)
        {
            try
            {
                int formFactor = Devices.FirstOrDefault(d => string.Equals(d.Device.Id, resumeMonitor.OutputDeviceId, StringComparison.OrdinalIgnoreCase))?.Device.FormFactor ?? 0;
                _micMonitorService.Start(resumeMonitor.MicDeviceId, resumeMonitor.MicDeviceName,
                    resumeMonitor.OutputDeviceId, resumeMonitor.OutputDeviceName, formFactor, resumeMonitor.Gain);
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't resume live mic monitoring after setting change: {AudioErrorText.Describe(ex)}");
            }
        }

        if (SelectedDevice?.Device.Id != id) return;
        if (setting is EndpointSetting.Format or EndpointSetting.Enhancements)
        {
            // The engine restarted the device's streams: reopen the selected mic's meter stream, and re-read the
            // formats in the header (this also re-reads the settings).
            _levelMeterService.SetCaptureStreamDevice(null);
            UpdateCaptureStream();
            LoadSelectedDeviceDetails(SelectedDevice);
        }
        else
        {
            _ = ReadEndpointSettingsAsync(id, settings.IsOutput);
        }
    }

    /// <summary>Sets the selected device back to its driver's default format ("Restore Defaults" in the Windows Sound
    /// control panel). The default isn't always in the list, so it is set directly.</summary>
    public void RestoreDefaultFormat()
    {
        if (SelectedEndpointSettings is not { DriverDefaultFormat: { } format } settings || !settings.CanRestoreDefault) return;
        _ = ApplyEndpointSettingAsync(settings, EndpointSetting.Format, $"Format set to the driver default, {format.Label}",
            $"restore the default format ({format.Label})", () => _settingsService.SetFormatAsync(settings.DeviceId, format));
    }

    private const int AudclntEUnsupportedFormat = unchecked((int)0x88890008);

    // ---- Settings tab: per-channel volume balance ------------------------------------------------------------------

    private void SyncSelectedChannelBalances(string deviceId)
    {
        if (SelectedEndpointSettings is not { } settings || settings.DeviceId != deviceId) return;
        var layout = SelectedDeviceDetails?.Id == deviceId ? SelectedDeviceDetails.SharedModeFormat?.ChannelLayout : null;
        settings.SetChannelVolumes(_volumeService.GetChannelVolumes(deviceId), layout);
    }

    private void OnChannelBalanceEdited(object? sender, ChannelBalanceViewModel channel)
    {
        if (sender is not EndpointSettingsViewModel settings) return;
        string id = settings.DeviceId;
        string name = DescribeDevice(id).Name ?? id;
        try
        {
            _volumeService.SetChannelVolume(id, channel.Index, (float)(channel.VolumePercent / 100.0));
            RefreshRowAndSettingsChannelBalance(id);
            string detail = $"{channel.Name} balance set to {channel.VolumePercent:0} %";
            SetStatus($"{detail} on \"{name}\".");
            var entry = NewDeviceEvent(id, AudioEventKind.VolumeChanged, AudioEventSource.ThisApp, detail, DateTimeOffset.Now);
            EventLog.AddOrMerge(entry, $"balance|{id}|{channel.Index}", TimeSpan.FromSeconds(1),
                (existing, incoming) => existing with { Detail = incoming.Detail });
            ScheduleSettingsReread(id);
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't change {channel.Name} balance on \"{name}\": {ex.Message}");
            LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't change {channel.Name} balance: {ex.Message}");
        }
    }

    /// <summary>Equalizes every channel of the selected device to the loudest channel's level.</summary>
    public void CenterSelectedChannelBalance()
    {
        if (SelectedEndpointSettings is not { } settings || !settings.CanCenterBalance) return;
        string id = settings.DeviceId;
        string name = DescribeDevice(id).Name ?? id;
        try
        {
            _volumeService.BalanceChannels(id);
            RefreshRowAndSettingsChannelBalance(id);
            SetStatus($"Centered channel balance on \"{name}\".");
            LogForDevice(id, AudioEventKind.VolumeChanged, AudioEventSource.ThisApp, "Centered channel balance");
            ScheduleSettingsReread(id);
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't center channel balance on \"{name}\": {ex.Message}");
            LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't center channel balance: {ex.Message}");
        }
    }

    private void RefreshRowAndSettingsChannelBalance(string deviceId)
    {
        var row = Devices.FirstOrDefault(d => d.Device.Id == deviceId);
        var state = _volumeService.StartMonitoring(deviceId);
        row?.ApplyVolumeState(state);
        SyncSelectedChannelBalances(deviceId);
    }

    // ---- Global settings: Windows audio services health & restart (AdminOnly) --------------------------------------

    /// <summary>Refreshes system-wide values shown in the global Settings window (communications ducking and Windows audio services).</summary>
    public void RefreshGlobalSettings()
    {
        ReadDuckingPreference();
        _ = RefreshAudioServicesAsync();
    }

    /// <summary>Status of <c>Audiosrv</c> and <c>AudioEndpointBuilder</c>, read whenever the global Settings window opens.</summary>
    public ObservableCollection<AudioServiceStatus> AudioServices { get; } = new();

    private bool _isRestartingAudioServices;
    public bool CanRestartAudioServices => !_isRestartingAudioServices;

    public async Task RefreshAudioServicesAsync()
    {
        try
        {
            var statuses = await _audioServiceControl.QueryStatusAsync();
            if (_disposed) return;
            AudioServices.Clear();
            foreach (var s in statuses) AudioServices.Add(s);
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus($"Couldn't query Windows audio services: {ex.Message}");
        }
    }

    public async Task RestartAudioServicesAsync()
    {
        if (_isRestartingAudioServices) return;
        _isRestartingAudioServices = true;
        OnPropertyChanged(nameof(CanRestartAudioServices));
        SetStatus("Restarting Windows Audio and Audio Endpoint Builder services…");
        try
        {
            await _audioServiceControl.RestartServicesAsync();
            if (_disposed) return;
            SetStatus("Restarted Windows Audio services.");
            LogForDevice(null, AudioEventKind.SettingRequested, AudioEventSource.ThisApp,
                "Restarted Windows Audio (Audiosrv) and Audio Endpoint Builder services");
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                SetStatus($"Couldn't restart Windows audio services: {ex.Message}");
                LogForDevice(null, AudioEventKind.Error, AudioEventSource.ThisApp,
                    $"Failed to restart Windows audio services: {ex.Message}");
            }
        }
        finally
        {
            _isRestartingAudioServices = false;
            OnPropertyChanged(nameof(CanRestartAudioServices));
        }
        await RefreshAudioServicesAsync();
        RequestRefresh();
    }

    // ---- Ghost endpoint removal (AdminOnly) ------------------------------------------------------------------------

    private bool _isRemovingGhost;

    public bool IsSelectedNotPresent => SelectedDevice?.Device.State == DeviceConnectionState.NotPresent;

    public bool CanRemoveGhostEndpoint => !_isRemovingGhost && IsSelectedNotPresent;

    /// <summary>Uninstalls the selected disconnected ("Not present") endpoint node from Windows.</summary>
    public async Task RemoveSelectedGhostEndpointAsync()
    {
        var row = SelectedDevice;
        if (row is null || !CanRemoveGhostEndpoint) return;
        string id = row.Device.Id;
        string name = row.Device.FriendlyName;
        _isRemovingGhost = true;
        OnPropertyChanged(nameof(CanRemoveGhostEndpoint));
        SetStatus($"Removing disconnected endpoint \"{name}\"…");
        try
        {
            await _ghostEndpointService.RemoveEndpointAsync(id);
            if (_disposed) return;
            SetStatus($"Removed disconnected endpoint \"{name}\".");
            LogForDevice(id, AudioEventKind.DeviceRemoved, AudioEventSource.ThisApp,
                "Removed disconnected ghost endpoint");
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                SetStatus($"Couldn't remove \"{name}\": {ex.Message}");
                LogForDevice(id, AudioEventKind.Error, AudioEventSource.ThisApp,
                    $"Couldn't remove ghost endpoint: {ex.Message}");
            }
        }
        finally
        {
            _isRemovingGhost = false;
            OnPropertyChanged(nameof(CanRemoveGhostEndpoint));
        }
        RequestRefresh();
    }

    // ---- Quick Windows settings shortcuts --------------------------------------------------------------------------

    public void OpenWindowsSetting(WindowsSettingTarget target)
    {
        try
        {
            var row = SelectedDevice;
            WindowsSettingsLauncher.Open(target, isInput: row?.IsOutput == false, endpointId: row?.Device.Id);
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't open Windows setting: {ex.Message}");
        }
    }

    // ---- Global settings: communications ducking (all devices) -----------------------------------------------------

    private DuckingPreference _duckingPreference = DuckingPreference.ReduceBy80;

    /// <summary>What Windows does to other sounds during a call (a per-user setting, not per device).</summary>
    public DuckingPreference DuckingPreference
    {
        get => _duckingPreference;
        private set
        {
            if (SetField(ref _duckingPreference, value)) OnPropertyChanged(nameof(DuckingText));
        }
    }

    public string DuckingText => CommunicationsDuckingService.Label(_duckingPreference);

    /// <summary>Re-read whenever the global Settings window opens (the Sound control panel may have changed it meanwhile).</summary>
    private void ReadDuckingPreference()
    {
        try
        {
            DuckingPreference = _duckingService.Get();
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't read the communications ducking setting: {ex.Message}");
        }
    }

    /// <summary>Sets what Windows does to other sounds when it detects communications activity.</summary>
    public void SetDuckingPreference(DuckingPreference preference)
    {
        if (preference == _duckingPreference) return;
        string label = CommunicationsDuckingService.Label(preference);
        try
        {
            _duckingService.Set(preference);
            DuckingPreference = _duckingService.Get();
            SetStatus($"During calls, Windows will: {label.ToLowerInvariant()}.");
            LogForDevice(null, AudioEventKind.SettingRequested, AudioEventSource.ThisApp,
                $"Communications activity: {label.ToLowerInvariant()}");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't change the communications ducking setting: {ex.Message}");
            LogForDevice(null, AudioEventKind.Error, AudioEventSource.ThisApp, $"Couldn't change communications ducking: {ex.Message}");
        }
    }

    /// <summary>Fetches the property dump for <paramref name="row"/> in the background — only if the properties
    /// panel is open. Results that arrive after the selection changed or the panel closed are discarded.</summary>
    private void LoadSelectedDeviceProperties(DeviceRowViewModel? row)
    {
        SelectedDeviceProperties = null;
        if (row is null || !IsPropertiesPanelOpen) return;

        string id = row.Device.Id;
        var token = _shutdown.Token;
        Task.Run(() =>
        {
            if (token.IsCancellationRequested) return;
            try
            {
                var properties = _detailsService.GetProperties(id);
                if (token.IsCancellationRequested) return;
                _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && IsPropertiesPanelOpen && SelectedDevice?.Device.Id == id)
                    {
                        SelectedDeviceProperties = properties;
                    }
                });
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed) SetStatus($"Couldn't load device properties: {ex.Message}");
                });
            }
        });
    }

    private readonly VolumeWriteCoalescer _volumeCoalescer;
    private readonly IUiTimer _volumeFlushTimer;

    private void OnRowVolumeEdited(object? sender, EventArgs e)
    {
        if (sender is not DeviceRowViewModel row) return;
        float scalar = (float)(row.VolumePercent / 100.0);
        if (!_volumeCoalescer.Submit(row.Device.Id, scalar))
        {
            if (!_volumeFlushTimer.IsEnabled) _volumeFlushTimer.Start();
        }
    }

    private void CommitCoalescedVolume(string deviceId, float scalar)
    {
        string name = _rowsById.TryGetValue(deviceId, out var row)
            ? row.Device.FriendlyName
            : _knownDevices.TryGetValue(deviceId, out var info) ? info.FriendlyName : deviceId;
        bool muted = row?.IsMuted ?? false;
        try
        {
            _volumeService.SetVolume(deviceId, scalar);
            SyncSelectedChannelBalances(deviceId);
            ScheduleSettingsReread(deviceId);
            RecordVolume(deviceId, ToPercent(scalar), muted, AudioEventSource.ThisApp, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to set volume on \"{name}\": {ex.Message}");
            LogForDevice(deviceId, AudioEventKind.Error, AudioEventSource.ThisApp, $"Failed to set volume: {ex.Message}");
        }
    }

    private void OnRowMuteEdited(object? sender, EventArgs e)
    {
        if (sender is not DeviceRowViewModel row) return;
        _volumeCoalescer.Flush(row.Device.Id);
        try
        {
            _volumeService.SetMute(row.Device.Id, row.IsMuted);
            ScheduleSettingsReread(row.Device.Id);
            SetStatus($"{(row.IsMuted ? "Muted" : "Unmuted")} \"{row.Device.FriendlyName}\".");
            RecordVolume(row.Device.Id, ToPercent(row.VolumePercent / 100.0), row.IsMuted, AudioEventSource.ThisApp, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to {(row.IsMuted ? "mute" : "unmute")} \"{row.Device.FriendlyName}\": {ex.Message}");
            LogForDevice(row.Device.Id, AudioEventKind.Error, AudioEventSource.ThisApp,
                $"Failed to {(row.IsMuted ? "mute" : "unmute")}: {ex.Message}");
        }
    }

    private void OnExternalVolumeChanged(object? sender, EndpointVolumeChangedEventArgs e)
    {
        var timestamp = DateTimeOffset.Now;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (_rowsById.TryGetValue(e.DeviceId, out var row)) row.ApplyVolumeState(e.State);
            SyncSelectedChannelBalances(e.DeviceId);
            RecordVolume(e.DeviceId, ToPercent(e.State.Volume), e.State.Muted, AudioEventSource.Windows, timestamp);
            ScheduleSettingsReread(e.DeviceId);
        });
    }

    private void OnDevicesChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RequestRefresh);

    // ---- audio sessions ("used by") -----------------------------------------------------------------------------

    private Dictionary<string, IReadOnlyList<AudioSessionInfo>> _latestSessions = new(StringComparer.OrdinalIgnoreCase);

    // Last seen state of every other-app session (key "deviceId|sessionKey"), to log streaming start/stop.
    private Dictionary<string, AudioSessionInfo> _sessionStates = new();
    // Last known per-app volume/mute per session ("deviceId|sessionKey"), so app volume drags log "from -> to".
    private readonly Dictionary<string, (int Percent, bool Muted)> _lastSessionVolume = new();
    private bool _sessionsBaselined;

    private bool _showAllDevicesSessions;

    /// <summary>When on, the Processes tab shows sessions across every active device rather than only the selected one.</summary>
    public bool ShowAllDevicesSessions
    {
        get => _showAllDevicesSessions;
        set
        {
            if (!SetField(ref _showAllDevicesSessions, value)) return;
            OnPropertyChanged(nameof(SessionsSecondaryHeader));
            OnPropertyChanged(nameof(SessionsRouteHeader));
            _sessionService.SetPeakDevice(PeakTargetDeviceId());
            SyncSelectedSessions();
        }
    }

    private string? PeakTargetDeviceId() =>
        _showAllDevicesSessions
            ? IAudioSessionService.AllDevicesPeakTarget
            : SelectedDevice?.IsActive == true ? SelectedDevice.Device.Id : null;

    /// <summary>Heading of the Processes tab's second column: the endpoint name in "All devices" mode, or Process · PID.</summary>
    public string SessionsSecondaryHeader => _showAllDevicesSessions ? "ON DEVICE" : "PROCESS · PID";

    /// <summary>The selected device's (or all active devices') sessions for the Processes list: other apps streaming
    /// first, then idle ones, system sounds, and this app last.</summary>
    public ObservableCollection<SessionRowViewModel> SelectedDeviceSessions { get; } = new();

    private bool _showSessions;
    /// <summary>Whether the USED BY section applies (only active endpoints can have sessions).</summary>
    public bool ShowSessions
    {
        get => _showSessions;
        private set => SetField(ref _showSessions, value);
    }

    private string _sessionsSummary = "";
    public string SessionsSummary
    {
        get => _sessionsSummary;
        private set => SetField(ref _sessionsSummary, value);
    }

    private static IReadOnlyList<AudioSessionInfo> NoSessions { get; } = Array.Empty<AudioSessionInfo>();

    private IReadOnlyList<AudioSessionInfo> SessionsOf(string deviceId) =>
        _latestSessions.TryGetValue(deviceId, out var sessions) ? sessions : NoSessions;

    private void OnSessionsUpdated(object? sender, AudioSessionSnapshot snapshot) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            ApplySessionSnapshot(snapshot);
        });

    private void ApplySessionSnapshot(AudioSessionSnapshot snapshot)
    {
        LogSessionChanges(snapshot);
        _latestSessions = new Dictionary<string, IReadOnlyList<AudioSessionInfo>>(snapshot.ByDevice, StringComparer.OrdinalIgnoreCase);
        var activeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (deviceId, sessions) in snapshot.ByDevice)
        {
            foreach (var s in sessions)
            {
                string key = $"{deviceId}|{s.Key}";
                activeKeys.Add(key);
                if (!_lastSessionVolume.ContainsKey(key))
                {
                    _lastSessionVolume[key] = (ToPercent(s.Volume), s.Muted);
                }
            }
        }
        if (_lastSessionVolume.Count > activeKeys.Count)
        {
            foreach (var staleKey in _lastSessionVolume.Keys.Where(k => !activeKeys.Contains(k)).ToList())
            {
                _lastSessionVolume.Remove(staleKey);
            }
        }
        foreach (var row in Devices)
        {
            row.ApplySessions(SessionsOf(row.Device.Id));
        }
        SyncSelectedSessions();
    }

    private void OnSessionPeaks(object? sender, AudioSessionPeaks peaks) => _dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;
        if (!_showAllDevicesSessions && !string.Equals(SelectedDevice?.Device.Id, peaks.DeviceId, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var row in SelectedDeviceSessions)
        {
            if (!string.Equals(row.Info.DeviceId, peaks.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
            row.Peak = peaks.PeakByKey.TryGetValue(row.Key, out float peak) ? peak : 0f;
        }
    });

    /// <summary>Brings the Processes list in line with the latest snapshot for the selected device (or every active
    /// device when <see cref="ShowAllDevicesSessions"/> is on) — updating rows in place by composite session key so
    /// live meters and scroll position don't jump on every scan.</summary>
    private void SyncSelectedSessions()
    {
        var device = SelectedDevice;
        bool active = device?.IsActive == true;
        IEnumerable<(AudioSessionInfo Session, bool IsOutput, string DeviceName)> source;
        if (_showAllDevicesSessions)
        {
            source = Devices
                .Where(d => d.IsActive)
                .SelectMany(d => SessionsOf(d.Device.Id).Select(s => (s, d.IsOutput, d.Device.FriendlyName)));
        }
        else if (active)
        {
            source = SessionsOf(device!.Device.Id).Select(s => (s, device.IsOutput, device.Device.FriendlyName));
        }
        else
        {
            source = Array.Empty<(AudioSessionInfo, bool, string)>();
        }

        var ordered = source
            .Where(x => x.Session.State != AudioSessionActivity.Expired)
            .OrderBy(x => x.Session.IsThisApp)
            .ThenBy(x => x.Session.IsSystemSounds)
            .ThenByDescending(x => x.Session.State == AudioSessionActivity.Active)
            .ThenBy(x => x.Session.AppName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var keys = ordered.Select(x => $"{x.Session.DeviceId}|{x.Session.Key}").ToHashSet();
        for (int i = SelectedDeviceSessions.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(SelectedDeviceSessions[i].RowKey))
            {
                SelectedDeviceSessions[i].VolumeEditedByUser -= OnSessionVolumeEdited;
                SelectedDeviceSessions[i].MuteEditedByUser -= OnSessionMuteEdited;
                SelectedDeviceSessions.RemoveAt(i);
            }
        }
        for (int i = 0; i < ordered.Count; i++)
        {
            var (session, isOutput, deviceName) = ordered[i];
            string rowKey = $"{session.DeviceId}|{session.Key}";
            int existing = -1;
            for (int j = i; j < SelectedDeviceSessions.Count; j++)
            {
                if (SelectedDeviceSessions[j].RowKey == rowKey) { existing = j; break; }
            }
            if (existing < 0)
            {
                var row = new SessionRowViewModel(session, isOutput: isOutput,
                    deviceName: deviceName, showDeviceName: _showAllDevicesSessions);
                row.VolumeEditedByUser += OnSessionVolumeEdited;
                row.MuteEditedByUser += OnSessionMuteEdited;
                SelectedDeviceSessions.Insert(i, row);
            }
            else
            {
                if (existing != i) SelectedDeviceSessions.Move(existing, i);
                SelectedDeviceSessions[i].SetDeviceDisplay(deviceName, _showAllDevicesSessions);
                SelectedDeviceSessions[i].Update(session);
            }
        }

        ShowSessions = _showAllDevicesSessions || active;
        var others = ordered.Where(x => !x.Session.IsThisApp && !x.Session.IsSystemSounds).ToList();
        int streaming = others.Count(x => x.Session.State == AudioSessionActivity.Active);
        if (_showAllDevicesSessions)
        {
            int deviceCount = others.Select(x => x.Session.DeviceId).Distinct().Count();
            SessionsSummary = others.Count == 0
                ? "No other app has any active device open"
                : $"{others.Count} app session{(others.Count == 1 ? "" : "s")} across {deviceCount} device{(deviceCount == 1 ? "" : "s")}, {streaming} streaming";
        }
        else
        {
            SessionsSummary = others.Count == 0
                ? "No other app has this device open"
                : $"{others.Count} app session{(others.Count == 1 ? "" : "s")}, {streaming} streaming";
        }
        RefreshAppRoutes();
    }

    // ---- Per-app volume and mute -------------------------------------------------------------------------------------

    // Slider drags send many values; the service merges them, and the event log merges the burst into one line.
    private async void OnSessionVolumeEdited(object? sender, EventArgs e)
    {
        if (sender is not SessionRowViewModel row || !row.CanAdjustVolume) return;
        int percent = (int)Math.Round(row.VolumePercent);
        try
        {
            string? error = await _sessionService.SetSessionVolumeAsync(row.Info.DeviceId, row.Key,
                (float)(percent / 100.0), mute: null);
            if (_disposed) return;
            if (error is not null)
            {
                SetStatus($"Couldn't set the volume of {row.AppName}: {error}");
                return;
            }
            RecordAppVolume(row, percent, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus($"Couldn't set the volume of {row.AppName}: {ex.Message}");
        }
    }

    private async void OnSessionMuteEdited(object? sender, EventArgs e)
    {
        if (sender is not SessionRowViewModel row || !row.CanAdjustVolume) return;
        bool mute = row.IsMuted;
        try
        {
            string? error = await _sessionService.SetSessionVolumeAsync(row.Info.DeviceId, row.Key, volume: null, mute);
            if (_disposed) return;
            SetStatus(error is null
                ? $"{(mute ? "Muted" : "Unmuted")} {row.AppName} on {(row.DeviceName ?? "this device")}."
                : $"Couldn't {(mute ? "mute" : "unmute")} {row.AppName}: {error}");
            if (error is null)
            {
                string key = row.RowKey;
                int lastPercent = _lastSessionVolume.TryGetValue(key, out var prev) ? prev.Percent : (int)Math.Round(row.VolumePercent);
                _lastSessionVolume[key] = (lastPercent, mute);
                LogForDevice(row.Info.DeviceId, AudioEventKind.MuteChanged, AudioEventSource.ThisApp,
                    $"{row.AppName} {(mute ? "muted" : "unmuted")}");
            }
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus($"Couldn't {(mute ? "mute" : "unmute")} {row.AppName}: {ex.Message}");
        }
    }

    private void RecordAppVolume(SessionRowViewModel row, int percent, DateTimeOffset timestamp)
    {
        string key = row.RowKey;
        int from = _lastSessionVolume.TryGetValue(key, out var last) ? last.Percent : percent;
        bool muted = last.Muted;
        _lastSessionVolume[key] = (percent, muted);
        if (from == percent) return;

        var entry = NewDeviceEvent(row.Info.DeviceId, AudioEventKind.VolumeChanged, AudioEventSource.ThisApp,
                AppVolumeDetail(row.AppName, from, percent, from, percent), timestamp)
            with { FromValue = from.ToString(), Low = Math.Min(from, percent), High = Math.Max(from, percent) };
        EventLog.AddOrMerge(entry, $"appvol|{key}", TimeSpan.FromSeconds(1),
            (existing, incoming) =>
            {
                int start = int.Parse(existing.FromValue!);
                int low = Math.Min(existing.Low ?? start, percent);
                int high = Math.Max(existing.High ?? start, percent);
                return incoming with
                {
                    Timestamp = existing.Timestamp,
                    FromValue = existing.FromValue,
                    Low = low,
                    High = high,
                    Detail = AppVolumeDetail(row.AppName, start, percent, low, high),
                };
            });
    }

    internal static string AppVolumeDetail(string appName, int from, int to, int low, int high) =>
        $"{appName} {VolumeDetail(from, to, low, high).ToLowerInvariant()}";

    // ---- Per-app devices (N6) -----------------------------------------------------------------------------------------

    private AudioPolicyConfig? _policyConfig;
    private string? _policyConfigError;
    private bool _policyConfigTried;

    /// <summary>Windows' per-app device settings, created on first use on the UI thread and only used there.</summary>
    private AudioPolicyConfig? PolicyConfig
    {
        get
        {
            if (!_policyConfigTried)
            {
                _policyConfigTried = true;
                _policyConfig = AudioPolicyConfig.TryCreate(out _policyConfigError);
            }
            return _policyConfig;
        }
    }

    private AudioDirection SelectedDirection => SelectedDevice?.Device.Direction ?? AudioDirection.Output;

    /// <summary>Heading of the Processes tab's device column: an app on an output can be sent to another output,
    /// an app on a mic to another mic (or "ROUTED TO" in All-devices mode).</summary>
    public string SessionsRouteHeader => _showAllDevicesSessions
        ? "ROUTED TO"
        : SelectedDirection == AudioDirection.Output ? "OUTPUT" : "INPUT";

    /// <summary>Reads each listed app's per-app device (one call to the audio service per app), only while the
    /// Processes tab is open.</summary>
    private void RefreshAppRoutes()
    {
        if (OpenSidePanel != SidePanel.Processes || (!_showAllDevicesSessions && SelectedDevice is null)) return;
        foreach (var row in SelectedDeviceSessions)
        {
            var info = row.Info;
            var direction = row.Direction;
            string word = direction == AudioDirection.Output ? "output" : "input";
            if (info.IsSystemSounds || info.IsThisApp || info.ProcessExited)
            {
                row.SetRoute(false, null, null, word);
                continue;
            }
            if (PolicyConfig is not { } config)
            {
                row.SetRoute(false, null, null, word, _policyConfigError);
                continue;
            }
            try
            {
                string? endpointId = config.GetAppEndpoint(info.ProcessId, direction);
                row.SetRoute(true, endpointId, EndpointName(endpointId), word);
            }
            catch (Exception ex)
            {
                row.SetRoute(false, null, null, word, ex.Message);
            }
        }
    }

    private string? EndpointName(string? endpointId) =>
        endpointId is null ? null
        : _knownDevices.TryGetValue(endpointId, out var info) ? info.FriendlyName
        : _knownDevices.Values.FirstOrDefault(d => AppRouting.SameId(d.Id, endpointId))?.FriendlyName;

    /// <summary>The entries of an app's device menu: the Windows default, then every active device of the same
    /// direction (regardless of the list's filters).</summary>
    public IReadOnlyList<RouteChoice> AppRouteChoices(SessionRowViewModel row) =>
        AppRouting.BuildChoices(Devices.Select(d => d.Device), row.Direction, row.RouteEndpointId);

    /// <summary>Sets the app's device (null: follow the Windows default again), like "App volume and device
    /// preferences" in the Sound settings. Windows moves the app's streams that use the default device.</summary>
    public void SetAppRoute(SessionRowViewModel row, string? endpointId)
    {
        if (!row.CanRoute || PolicyConfig is not { } config) return;

        var direction = row.Direction;
        string word = direction == AudioDirection.Output ? "output" : "input";
        string target = endpointId is null ? $"the Windows default {word}" : $"\"{EndpointName(endpointId) ?? endpointId}\"";
        try
        {
            config.SetAppEndpoint(row.Info.ProcessId, direction, endpointId);
            SetStatus($"{row.AppName} now uses {target}.");
            LogForDevice(endpointId ?? row.Info.DeviceId, AudioEventKind.AppDeviceRequested, AudioEventSource.ThisApp,
                $"{row.AppName} set to use {target}");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't set the {word} of {row.AppName}: {ex.Message}");
            LogForDevice(row.Info.DeviceId, AudioEventKind.Error, AudioEventSource.ThisApp,
                $"Failed to set the {word} of {row.AppName}: {ex.Message}");
        }
        RefreshAppRoutes();
    }

    /// <summary>Logs other apps starting / stopping a stream (Active ↔ Inactive, or a streaming session that went
    /// away). This app's own streams and the system-sounds session (every notification "ding") aren't logged.</summary>
    private void LogSessionChanges(AudioSessionSnapshot snapshot)
    {
        var current = new Dictionary<string, AudioSessionInfo>();
        foreach (var (deviceId, sessions) in snapshot.ByDevice)
        {
            foreach (var s in sessions.Where(s => !s.IsThisApp && !s.IsSystemSounds))
            {
                current[$"{deviceId}|{s.Key}"] = s;
            }
        }

        foreach (var (key, s) in current)
        {
            bool isStreaming = s.State == AudioSessionActivity.Active;
            bool wasStreaming = _sessionStates.TryGetValue(key, out var previous) && previous.State == AudioSessionActivity.Active;
            if (isStreaming && !wasStreaming)
            {
                string detail = _sessionsBaselined
                    ? $"{s.AppName} started streaming (PID {s.ProcessId})"
                    : $"{s.AppName} was already streaming when the log started (PID {s.ProcessId})";
                LogForDevice(s.DeviceId, AudioEventKind.SessionStarted, AudioEventSource.Windows, detail, snapshot.Timestamp);

                if (_sessionsBaselined && IsInputDeviceId(s.DeviceId, out string micName))
                {
                    RaiseMicAccessAlert(_anomalyDetector.EvaluateMicAccessStart(
                        s.DeviceId, micName, s.AppName, s.ProcessId, snapshot.Timestamp));
                }
            }
            else if (!isStreaming && wasStreaming)
            {
                string how = s.State == AudioSessionActivity.Expired ? " and closed its session" : "";
                LogForDevice(s.DeviceId, AudioEventKind.SessionStopped, AudioEventSource.Windows,
                    $"{s.AppName} stopped streaming{how} (PID {s.ProcessId})", snapshot.Timestamp);
            }
        }

        foreach (var (key, previous) in _sessionStates)
        {
            if (current.ContainsKey(key) || previous.State != AudioSessionActivity.Active) continue;
            string why = snapshot.ByDevice.ContainsKey(previous.DeviceId) ? "session closed" : "device no longer active";
            LogForDevice(previous.DeviceId, AudioEventKind.SessionStopped, AudioEventSource.Windows,
                $"{previous.AppName} stopped streaming ({why}, PID {previous.ProcessId})", snapshot.Timestamp);
        }

        _sessionStates = current;
        _sessionsBaselined = true;
    }

    private bool IsInputDeviceId(string deviceId, out string friendlyName)
    {
        if (_knownDevices.TryGetValue(deviceId, out var known))
        {
            friendlyName = known.FriendlyName;
            return known.Direction == AudioDirection.Input;
        }
        friendlyName = deviceId;
        return deviceId.StartsWith("{0.0.1.", StringComparison.OrdinalIgnoreCase);
    }

    // ---- event timeline ----------------------------------------------------------------------------------------

    private static int ToPercent(double scalar) => (int)Math.Round(scalar * 100.0);

    /// <summary>Logs a volume and/or mute change against the last known values. Consecutive volume changes on the
    /// same device from the same source within a second (a slider drag, held media keys) merge into one line.</summary>
    private void RecordVolume(string deviceId, int percent, bool muted, AudioEventSource source, DateTimeOffset timestamp)
    {
        bool known = _lastVolume.TryGetValue(deviceId, out var last);
        _lastVolume[deviceId] = (percent, muted);
        if (!known) return;

        if (last.Muted != muted)
        {
            LogForDevice(deviceId, AudioEventKind.MuteChanged, source, muted ? "Muted" : "Unmuted", timestamp);
        }
        if (last.Percent != percent)
        {
            int from = last.Percent;
            var entry = NewDeviceEvent(deviceId, AudioEventKind.VolumeChanged, source, VolumeDetail(from, percent, from, percent), timestamp)
                with { FromValue = from.ToString(), Low = Math.Min(from, percent), High = Math.Max(from, percent) };
            EventLog.AddOrMerge(entry, $"volume|{deviceId}|{source}", TimeSpan.FromSeconds(1),
                (existing, incoming) =>
                {
                    int start = int.Parse(existing.FromValue!);
                    int low = Math.Min(existing.Low ?? start, percent);
                    int high = Math.Max(existing.High ?? start, percent);
                    return incoming with
                    {
                        Timestamp = existing.Timestamp,
                        FromValue = existing.FromValue,
                        Low = low,
                        High = high,
                        Detail = VolumeDetail(start, percent, low, high),
                    };
                });
        }
    }

    /// <summary>"Volume 40 % → 65 %", plus the range when a burst went beyond its start and end values
    /// (e.g. "Volume 100 % → 100 % (dipped to 90 %)").</summary>
    private static string VolumeDetail(int from, int to, int low, int high)
    {
        string text = $"Volume {from} % → {to} %";
        bool dipped = low < Math.Min(from, to);
        bool peaked = high > Math.Max(from, to);
        return (dipped, peaked) switch
        {
            (true, true) => $"{text} (ranged {low}–{high} %)",
            (true, false) => $"{text} (dipped to {low} %)",
            (false, true) => $"{text} (peaked at {high} %)",
            _ => text,
        };
    }

    private void OnEndpointNotified(object? sender, EndpointNotification notification)
    {
        // A setting of the device the Settings tab shows may have changed elsewhere (e.g. the Windows Sound control
        // panel): re-read it once the burst of notifications is over.
        if (notification.Kind == EndpointNotificationKind.PropertyChanged && OpenSidePanel == SidePanel.Settings)
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || SelectedDevice?.Device.Id != notification.DeviceId) return;
                _settingsReread.Stop();
                _settingsReread.Start();
            });
        }

        // Property changes are only recorded while their filter is on — checked here, on the notification thread,
        // so the constant stream of them isn't even marshalled to the UI otherwise.
        if (notification.Kind == EndpointNotificationKind.PropertyChanged && !EventLog.RecordPropertyChanges) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) LogEndpointNotification(notification);
        });
    }

    private void LogEndpointNotification(EndpointNotification n)
    {
        string? id = n.DeviceId;
        switch (n.Kind)
        {
            case EndpointNotificationKind.Added:
                LogForDevice(id, AudioEventKind.DeviceAdded, AudioEventSource.Windows, "Endpoint added", n.Timestamp);
                break;

            case EndpointNotificationKind.Removed:
                LogForDevice(id, AudioEventKind.DeviceRemoved, AudioEventSource.Windows, "Endpoint removed", n.Timestamp);
                break;

            case EndpointNotificationKind.StateChanged when id is not null && n.NewState is { } newState:
            {
                string detail = _knownDevices.TryGetValue(id, out var info)
                    ? $"{StateName(info.State)} → {StateName(newState)}"
                    : $"Now {StateName(newState)}";
                LogForDevice(id, AudioEventKind.StateChanged, AudioEventSource.Windows, detail, n.Timestamp);
                if (info is not null)
                {
                    if (info is { Direction: AudioDirection.Input, IsBluetooth: true }
                        && info.State != DeviceConnectionState.Active && newState == DeviceConnectionState.Active)
                    {
                        _ = PrimeMicAfterConnectAsync(id);
                    }
                    if (info.State == DeviceConnectionState.Active && newState != DeviceConnectionState.Active
                        && _latestSessions.TryGetValue(id, out var sessions))
                    {
                        var streamingApps = sessions
                            .Where(s => s.State == AudioSessionActivity.Active && !s.IsThisApp && !s.IsSystemSounds)
                            .Select(s => s.AppName)
                            .ToList();
                        RaiseAnomalyAlert(_anomalyDetector.EvaluateDeviceDrop(
                            id, info.FriendlyName, info.Direction, newState, streamingApps, n.Timestamp));
                    }
                    _knownDevices[id] = CopyWithState(info, newState);
                }
                break;
            }

            case EndpointNotificationKind.DefaultChanged when n.Flow is { } flow && n.Role is { } role:
            {
                string flowText = flow == AudioDirection.Output ? "output" : "input";
                // The previous holder, from the last refresh (which hasn't run yet — it's debounced).
                var previous = _knownDevices.Values.FirstOrDefault(d =>
                    d.Direction == flow && d.Id != id
                    && (role == DefaultRole.Communications ? d.IsDefaultCommunicationsDevice : d.IsDefaultDevice));
                string was = previous is null ? "" : $" (was {previous.FriendlyName})";
                string Detail(string roles) => id is null
                    ? $"No default {flowText} for {roles} any more{was}"
                    : $"Became the default {flowText} for {roles}{was}";

                // Windows reports each role separately (Set Default = Console + Multimedia): merge them into one line.
                // Communications stays separate — its previous holder ("was") is usually a different device.
                var entry = NewDeviceEvent(id, AudioEventKind.DefaultChanged, AudioEventSource.Windows, Detail(role.ToString()), n.Timestamp)
                    with { FromValue = role.ToString(), Direction = flow };
                string roleGroup = role == DefaultRole.Communications ? "comms" : "default";
                EventLog.AddOrMerge(entry, $"default|{flow}|{id}|{roleGroup}", TimeSpan.FromMilliseconds(500), (existing, incoming) =>
                {
                    var roles = existing.FromValue!.Split(" + ").Append(incoming.FromValue!).Distinct().ToList();
                    string joined = string.Join(" + ", roles);
                    return existing with { FromValue = joined, Detail = Detail(joined) };
                });

                if (id is not null && role != DefaultRole.Communications)
                {
                    _knownDevices.TryGetValue(id, out var newDev);
                    string newName = newDev?.FriendlyName ?? entry.DeviceName ?? id;
                    RaiseAnomalyAlert(_anomalyDetector.EvaluateDefaultChange(
                        flow, id, newName, previous?.FriendlyName, newDev?.FormFactor, n.Timestamp));
                }
                break;
            }

            case EndpointNotificationKind.PropertyChanged when id is not null && n.PropertyFormatId is { } fmtid && n.PropertyId is { } pid:
            {
                string? symbol = PropertyKeyNames.TryGetSymbol(fmtid, pid);
                string keyName = symbol is null ? PropertyKeyNames.FormatRaw(fmtid, pid) : PropertyKeyNames.ToDisplayName(symbol);
                var entry = NewDeviceEvent(id, AudioEventKind.PropertyChanged, AudioEventSource.Windows, $"{keyName} changed", n.Timestamp);
                EventLog.AddOrMerge(entry, $"property|{id}|{fmtid}|{pid}", TimeSpan.FromSeconds(1),
                    (existing, _) => existing);
                break;
            }
        }
    }

    private void LogStarted()
    {
        string StandardDefaultName(AudioDirection direction)
        {
            string? console = Devices.FirstOrDefault(d => d.Device.Direction == direction && d.Device.IsDefaultConsoleDevice)?.Device.FriendlyName;
            string? multimedia = Devices.FirstOrDefault(d => d.Device.Direction == direction && d.Device.IsDefaultMultimediaDevice)?.Device.FriendlyName;
            if (console == multimedia) return multimedia ?? "none";
            return $"Console: {console ?? "none"}, Multimedia: {multimedia ?? "none"}";
        }
        string CommsName(AudioDirection direction) =>
            Devices.FirstOrDefault(d => d.Device.Direction == direction && d.Device.IsDefaultCommunicationsDevice)
                ?.Device.FriendlyName ?? "none";

        int active = Devices.Count(d => d.IsActive);
        EventLog.Add(new AudioEvent
        {
            Timestamp = DateTimeOffset.Now,
            Kind = AudioEventKind.Started,
            Source = AudioEventSource.ThisApp,
            Detail = $"Started{(IsElevated ? " as administrator" : "")}: {Devices.Count} endpoints, {active} active. "
                     + $"Default output: {StandardDefaultName(AudioDirection.Output)}; "
                     + $"comms output: {CommsName(AudioDirection.Output)}; "
                     + $"default input: {StandardDefaultName(AudioDirection.Input)}; "
                     + $"comms input: {CommsName(AudioDirection.Input)}.",
        });
    }

    private void LogForDevice(string? deviceId, AudioEventKind kind, AudioEventSource source, string detail,
        DateTimeOffset? timestamp = null) =>
        EventLog.Add(NewDeviceEvent(deviceId, kind, source, detail, timestamp ?? DateTimeOffset.Now));

    private AudioEvent NewDeviceEvent(string? deviceId, AudioEventKind kind, AudioEventSource source, string detail,
        DateTimeOffset timestamp)
    {
        var (name, direction) = DescribeDevice(deviceId);
        return new AudioEvent
        {
            Timestamp = timestamp,
            Kind = kind,
            Source = source,
            DeviceId = deviceId,
            DeviceName = name,
            Direction = direction,
            Detail = detail,
        };
    }

    /// <summary>Name and direction for an endpoint ID: from devices seen so far, else read directly (a device
    /// added since the last refresh). Endpoint IDs start "{0.0.0." for outputs and "{0.0.1." for inputs.</summary>
    private (string? Name, AudioDirection? Direction) DescribeDevice(string? deviceId)
    {
        if (deviceId is null) return (null, null);
        if (_knownDevices.TryGetValue(deviceId, out var info)) return (info.FriendlyName, info.Direction);

        AudioDirection? direction = deviceId.StartsWith("{0.0.0.", StringComparison.Ordinal) ? AudioDirection.Output
            : deviceId.StartsWith("{0.0.1.", StringComparison.Ordinal) ? AudioDirection.Input
            : null;
        string? name = null;
        try
        {
            name = _enumerationService.TryGetFriendlyName(deviceId);
        }
        catch
        {
            // Removed endpoints may no longer be readable; fall back to the ID.
        }
        return (name ?? deviceId, direction);
    }

    private static string StateName(DeviceConnectionState state) =>
        state == DeviceConnectionState.NotPresent ? "Not present" : state.ToString();

    private static DeviceInfo CopyWithState(DeviceInfo info, DeviceConnectionState state) => new()
    {
        Id = info.Id,
        FriendlyName = info.FriendlyName,
        InterfaceName = info.InterfaceName,
        Direction = info.Direction,
        State = state,
        IsDefaultDevice = info.IsDefaultDevice,
        IsDefaultConsoleDevice = info.IsDefaultConsoleDevice,
        IsDefaultMultimediaDevice = info.IsDefaultMultimediaDevice,
        IsDefaultCommunicationsDevice = info.IsDefaultCommunicationsDevice,
        FormFactor = info.FormFactor,
        ContainerId = info.ContainerId,
        LinkedOutputName = info.LinkedOutputName,
        IsBluetooth = info.IsBluetooth,
    };

    // Live mic meter capture errors (keyed by device ID) — e.g. exclusive-mode lock or Windows mic privacy denial.
    private readonly Dictionary<string, string> _captureMeterErrors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why the selected mic's live meter capture stream couldn't be opened, or null when healthy / not a mic.</summary>
    public string? SelectedMicCaptureError =>
        SelectedDevice is { Device.Id: var id } && _captureMeterErrors.TryGetValue(id, out var error) ? error : null;

    private void OnCaptureStreamStatusChanged(object? sender, CaptureStreamStatusEventArgs e) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (e.Error is null)
            {
                if (_captureMeterErrors.Remove(e.DeviceId) && SelectedDevice?.Device.Id == e.DeviceId)
                {
                    OnPropertyChanged(nameof(SelectedMicCaptureError));
                }
                return;
            }

            bool isNew = !_captureMeterErrors.TryGetValue(e.DeviceId, out var previous) || previous != e.Error;
            _captureMeterErrors[e.DeviceId] = e.Error;
            if (SelectedDevice?.Device.Id == e.DeviceId)
            {
                OnPropertyChanged(nameof(SelectedMicCaptureError));
                if (isNew)
                {
                    string name = SelectedDevice.Device.FriendlyName;
                    SetStatus($"Couldn't open \"{name}\" for live metering: {e.Error}.");
                }
            }
            if (isNew)
            {
                LogForDevice(e.DeviceId, AudioEventKind.Error, AudioEventSource.ThisApp,
                    $"Couldn't open mic for live metering: {e.Error}");
            }
        });

    private void OnLevelsUpdated(object? sender, LevelsUpdatedEventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            string? selectedId = SelectedDevice?.Device.Id;
            foreach (var (deviceId, sample) in e.Snapshot.Samples)
            {
                if (_rowsById.TryGetValue(deviceId, out var row))
                {
                    row.CurrentPeak = sample.MasterPeak;
                }

                if (selectedId is not null && string.Equals(selectedId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedDeviceLevelChanged?.Invoke(this, sample);
                    UpdateSelectedDeviceChannelPeaks(sample.ChannelPeaks);
                }
            }
        });
    }

    private void UpdateSelectedDeviceChannelPeaks(IReadOnlyList<float> channelPeaks)
    {
        while (SelectedDeviceChannelPeaks.Count > channelPeaks.Count)
        {
            SelectedDeviceChannelPeaks.RemoveAt(SelectedDeviceChannelPeaks.Count - 1);
        }

        for (int i = 0; i < channelPeaks.Count; i++)
        {
            if (i >= SelectedDeviceChannelPeaks.Count)
            {
                // Meter arrived before the format/layout: show generic names until ApplyChannelLayout renames them.
                SelectedDeviceChannelPeaks.Add(new ChannelPeakViewModel(i));
                RefreshChannelControls();
            }

            SelectedDeviceChannelPeaks[i].Peak = channelPeaks[i];
        }
    }

    private void SetStatus(string message, StatusSeverity? severity = null)
    {
        StatusMessage = message;
        StatusSeverity = severity ?? StatusSeverityClassifier.Classify(message);
    }

    // ---- Play on several outputs at once (WASAPI loopback + per-app process loopback) ------------------------------

    public bool IsMirroringAudio => _multiOutputService.ActiveSession is not null;

    public string? MirrorStatusText => _multiOutputService.ActiveSession is { } s
        ? $"Also playing {s.SourceLabel} on {s.TargetDeviceName}"
        : null;

    public string? MirrorEchoWarning => _multiOutputService.ActiveSession?.EchoWarning;

    public int MirrorDelayMs
    {
        get => _multiOutputService.DelayMs;
        set
        {
            if (_multiOutputService.DelayMs == value) return;
            _multiOutputService.DelayMs = value;
            OnPropertyChanged(nameof(MirrorDelayMs));
            OnPropertyChanged(nameof(MirrorDelayText));
        }
    }

    public string MirrorDelayText => $"{MirrorDelayMs} ms";

    public bool CanMirrorSelectedOutput =>
        SelectedDevice is { IsOutput: true, Device.State: DeviceConnectionState.Active }
        && Devices.Count(d => d.IsOutput && d.Device.State == DeviceConnectionState.Active) >= 2;

    /// <summary>Active output endpoints eligible as a second output (excluding <paramref name="excludeDeviceId"/>).</summary>
    public IReadOnlyList<DeviceInfo> MirrorTargetOutputs(string? excludeDeviceId = null) =>
        Devices
            .Where(d => d.IsOutput && d.Device.State == DeviceConnectionState.Active
                        && !string.Equals(d.Device.Id, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Device)
            .ToList();

    public void StartMirrorSelectedOutputTo(DeviceInfo target)
    {
        if (SelectedDevice is not { IsOutput: true, Device.State: DeviceConnectionState.Active } source) return;
        bool hasCallApp = _latestSessions.Values.SelectMany(l => l)
            .Any(s => s.State == AudioSessionActivity.Active && !s.IsThisApp
                      && MultiOutputHelpers.IsLikelyCallApp(s.ProcessName, s.AppName));
        try
        {
            _multiOutputService.StartDeviceMirror(
                source.Device.Id, source.Device.FriendlyName,
                target.Id, target.FriendlyName,
                MirrorDelayMs, hasCallApp);
            SetStatus($"Also playing {source.Device.FriendlyName} on {target.FriendlyName}.");
            var now = DateTimeOffset.Now;
            EventLog.Add(new AudioEvent
            {
                Timestamp = now,
                LastTimestamp = now,
                Kind = AudioEventKind.SettingRequested,
                Source = AudioEventSource.ThisApp,
                DeviceId = target.Id,
                DeviceName = target.FriendlyName,
                Direction = AudioDirection.Output,
                Detail = $"Started mirroring all audio from {source.Device.FriendlyName} (delay {MirrorDelayMs} ms)",
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't mirror audio to {target.FriendlyName}: {AudioErrorText.Describe(ex)}");
        }
    }

    public void StartMirrorAppTo(SessionRowViewModel row, DeviceInfo target)
    {
        if (row.Info.ProcessId <= 0 || !row.IsOutput) return;
        try
        {
            _multiOutputService.StartAppMirror(
                row.Info.ProcessId, row.AppName, row.Info.ProcessName,
                target.Id, target.FriendlyName, MirrorDelayMs);
            SetStatus($"Also playing {row.AppName} on {target.FriendlyName}.");
            var now = DateTimeOffset.Now;
            EventLog.Add(new AudioEvent
            {
                Timestamp = now,
                LastTimestamp = now,
                Kind = AudioEventKind.SettingRequested,
                Source = AudioEventSource.ThisApp,
                DeviceId = target.Id,
                DeviceName = target.FriendlyName,
                Direction = AudioDirection.Output,
                Detail = $"Started mirroring {row.AppName} (PID {row.Info.ProcessId}) to {target.FriendlyName} (delay {MirrorDelayMs} ms)",
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't mirror {row.AppName} to {target.FriendlyName}: {AudioErrorText.Describe(ex)}");
        }
    }

    public void StopMirroringAudio()
    {
        var previous = _multiOutputService.ActiveSession;
        _multiOutputService.Stop();
        if (previous is not null)
        {
            SetStatus($"Stopped mirroring {previous.SourceLabel} to {previous.TargetDeviceName}.");
            var now = DateTimeOffset.Now;
            EventLog.Add(new AudioEvent
            {
                Timestamp = now,
                LastTimestamp = now,
                Kind = AudioEventKind.SettingRequested,
                Source = AudioEventSource.ThisApp,
                DeviceId = previous.TargetDeviceId,
                DeviceName = previous.TargetDeviceName,
                Direction = AudioDirection.Output,
                Detail = $"Stopped mirroring {previous.SourceLabel}",
            });
        }
    }

    private void OnMultiOutputSessionChanged(object? sender, MultiOutputSessionInfo? session) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(IsMirroringAudio));
            OnPropertyChanged(nameof(MirrorStatusText));
            OnPropertyChanged(nameof(MirrorEchoWarning));
            OnPropertyChanged(nameof(MirrorDelayMs));
            OnPropertyChanged(nameof(MirrorDelayText));
        });

    private void OnMultiOutputError(object? sender, string message) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            SetStatus(message);
            var now = DateTimeOffset.Now;
            EventLog.Add(new AudioEvent
            {
                Timestamp = now,
                LastTimestamp = now,
                Kind = AudioEventKind.Error,
                Source = AudioEventSource.ThisApp,
                Detail = message,
            });
        });

    // ---- Live mic monitoring ("Listen to this device" / sidetone) --------------------------------------------------

    private string? _micMonitorOutputDeviceId;

    public bool IsSelectedActiveInput => SelectedDevice is { IsOutput: false, IsActive: true };

    public bool CanMonitorSelectedMic => IsSelectedActiveInput && ActiveOutputDevices.Count > 0;

    public bool IsMonitoringMic => _micMonitorService.ActiveSession is not null;

    public bool IsMonitoringSelectedMic =>
        _micMonitorService.ActiveSession is { } s
        && SelectedDevice is { } row
        && string.Equals(s.MicDeviceId, row.Device.Id, StringComparison.OrdinalIgnoreCase);

    public string MicMonitorButtonText => IsMonitoringSelectedMic ? "Stop listening" : "Listen to mic";

    public string? MicMonitorStatusText => _micMonitorService.ActiveSession is { } s
        ? $"Listening: {s.MicDeviceName} → {s.OutputDeviceName}"
        : null;

    public string? MicMonitorFeedbackWarning => _micMonitorService.ActiveSession?.FeedbackWarning;

    public string? MicMonitorOutputDeviceId
    {
        get => _micMonitorOutputDeviceId;
        set
        {
            if (SetField(ref _micMonitorOutputDeviceId, value))
            {
                OnPropertyChanged(nameof(EffectiveMicMonitorOutputDeviceId));
                OnPropertyChanged(nameof(MicMonitorOutputLabel));
            }
        }
    }

    public string? EffectiveMicMonitorOutputDeviceId =>
        _micMonitorOutputDeviceId is not null
        && Devices.Any(d => d.IsOutput && d.IsActive && string.Equals(d.Device.Id, _micMonitorOutputDeviceId, StringComparison.OrdinalIgnoreCase))
            ? _micMonitorOutputDeviceId
            : null;

    public string MicMonitorOutputLabel
    {
        get
        {
            if (EffectiveMicMonitorOutputDeviceId is { } id)
            {
                var found = Devices.FirstOrDefault(d => string.Equals(d.Device.Id, id, StringComparison.OrdinalIgnoreCase));
                if (found is not null) return $"Output: {found.Device.FriendlyName}";
            }
            return "Output: Default output";
        }
    }

    public double MicMonitorLevelPercent
    {
        get => MicMonitorHelpers.GainToPercent(_micMonitorService.Gain);
        set
        {
            float next = MicMonitorHelpers.PercentToGain(value);
            if (Math.Abs(next - _micMonitorService.Gain) < 0.005f) return;
            _micMonitorService.Gain = next;
            OnPropertyChanged(nameof(MicMonitorLevelPercent));
            OnPropertyChanged(nameof(MicMonitorLevelText));
        }
    }

    public string MicMonitorLevelText => $"{MicMonitorHelpers.GainToPercent(_micMonitorService.Gain)}%";

    public void ToggleSelectedMicMonitor()
    {
        if (IsMonitoringSelectedMic)
        {
            StopMicMonitor();
            return;
        }
        if (SelectedDevice is not { IsOutput: false, IsActive: true } mic) return;

        DeviceInfo? output = null;
        if (EffectiveMicMonitorOutputDeviceId is { } id)
        {
            output = Devices.FirstOrDefault(d => d.IsOutput && d.IsActive && string.Equals(d.Device.Id, id, StringComparison.OrdinalIgnoreCase))?.Device;
        }
        output ??= Devices.FirstOrDefault(d => d.IsOutput && d.IsActive && d.Device.IsDefaultDevice)?.Device
                ?? ActiveOutputDevices.FirstOrDefault();

        if (output is null)
        {
            SetStatus("No active output device available to monitor the microphone.");
            return;
        }

        StartMicMonitor(mic.Device, output);
    }

    public void StartMicMonitor(DeviceInfo mic, DeviceInfo output)
    {
        try
        {
            _micMonitorService.Start(mic.Id, mic.FriendlyName, output.Id, output.FriendlyName, output.FormFactor ?? 0, _micMonitorService.Gain);
            SetStatus($"Listening to \"{mic.FriendlyName}\" on \"{output.FriendlyName}\".");
            LogForDevice(mic.Id, AudioEventKind.SettingRequested, AudioEventSource.ThisApp,
                $"Started live mic monitoring to {output.FriendlyName}");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't monitor \"{mic.FriendlyName}\": {AudioErrorText.Describe(ex)}");
            LogForDevice(mic.Id, AudioEventKind.Error, AudioEventSource.ThisApp,
                $"Live mic monitor failed: {AudioErrorText.Describe(ex)}");
        }
    }

    public void StopMicMonitor()
    {
        var previous = _micMonitorService.ActiveSession;
        _micMonitorService.Stop();
        if (previous is not null)
        {
            SetStatus($"Stopped listening to \"{previous.MicDeviceName}\".");
            LogForDevice(previous.MicDeviceId, AudioEventKind.SettingRequested, AudioEventSource.ThisApp,
                $"Stopped live mic monitoring to {previous.OutputDeviceName}");
        }
    }

    private void OnMicMonitorSessionChanged(object? sender, MicMonitorSessionInfo? session) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(IsMonitoringMic));
            OnPropertyChanged(nameof(IsMonitoringSelectedMic));
            OnPropertyChanged(nameof(MicMonitorButtonText));
            OnPropertyChanged(nameof(MicMonitorStatusText));
            OnPropertyChanged(nameof(MicMonitorFeedbackWarning));
            OnPropertyChanged(nameof(MicMonitorLevelPercent));
            OnPropertyChanged(nameof(MicMonitorLevelText));
        });

    private void OnMicMonitorError(object? sender, string message) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            SetStatus(message);
            LogForDevice(null, AudioEventKind.Error, AudioEventSource.ThisApp, message);
        });

    // ---- Live spectrum analyzer (any active input or output) -------------------------------------------------------

    private bool _isLiveSpectrumEnabled;
    private BandwidthResult? _liveSpectrum;

    public bool IsLiveSpectrumEnabled
    {
        get => _isLiveSpectrumEnabled;
        set
        {
            if (_isLiveSpectrumEnabled == value) return;
            _isLiveSpectrumEnabled = value;
            OnPropertyChanged(nameof(IsLiveSpectrumEnabled));
            SyncLiveSpectrumToSelection();
        }
    }

    public BandwidthResult? LiveSpectrum
    {
        get => _liveSpectrum;
        private set => SetField(ref _liveSpectrum, value);
    }

    public bool CanToggleLiveSpectrum => SelectedDevice?.IsActive == true;

    private void SyncLiveSpectrumToSelection()
    {
        OnPropertyChanged(nameof(CanToggleLiveSpectrum));
        if (!_isLiveSpectrumEnabled || _isWindowMinimized || SelectedDevice is not { IsActive: true } row)
        {
            _liveSpectrumService.Stop();
            LiveSpectrum = null;
            return;
        }
        if (string.Equals(_liveSpectrumService.DeviceId, row.Device.Id, StringComparison.OrdinalIgnoreCase)
            && _liveSpectrumService.IsRunning)
        {
            return;
        }
        LiveSpectrum = null;
        try
        {
            _liveSpectrumService.Start(row.Device.Id, row.IsOutput);
        }
        catch (Exception ex)
        {
            _isLiveSpectrumEnabled = false;
            OnPropertyChanged(nameof(IsLiveSpectrumEnabled));
            SetStatus($"Couldn't start live spectrum on \"{row.Device.FriendlyName}\": {AudioErrorText.Describe(ex)}");
        }
    }

    private void OnLiveSpectrumUpdated(object? sender, BandwidthResult result) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _isLiveSpectrumEnabled) LiveSpectrum = result;
        });

    private void OnLiveSpectrumError(object? sender, string message) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _isLiveSpectrumEnabled = false;
            LiveSpectrum = null;
            OnPropertyChanged(nameof(IsLiveSpectrumEnabled));
            SetStatus(message);
        });

    private bool _isMeasuringLatency;
    public bool IsMeasuringLatency
    {
        get => _isMeasuringLatency;
        private set
        {
            if (SetField(ref _isMeasuringLatency, value))
            {
                OnPropertyChanged(nameof(CanMeasureAcousticLatency));
                OnPropertyChanged(nameof(LatencyTestButtonText));
            }
        }
    }

    public HeadsetPair? SelectedHeadsetPair =>
        HeadsetPairing.FindPairFor(SelectedDevice?.Device, Devices.Select(d => d.Device));

    public bool HasSelectedHeadsetPair => SelectedHeadsetPair is not null;

    public string HeadsetModeAbToolTip => SelectedHeadsetPair is { } pair
        ? $"Play test music on \"{pair.Output.FriendlyName}\" in Media mode (mic closed), briefly open paired mic \"{pair.Input.FriendlyName}\" to trigger Call mode, then close it again so you can hear the quality switch."
        : "Available when a headset speaker and mic share the same physical device container.";

    public async Task ToggleHeadsetModeAbAsync()
    {
        if (SelectedHeadsetPair is not { } pair) return;
        string outputId = pair.Output.Id;
        if (_activeTests.TryGetValue(outputId, out var existing))
        {
            existing.Stop();
            return;
        }
        if (SelectedDevice is { } sel && _activeTests.TryGetValue(sel.Device.Id, out var selExisting))
        {
            selExisting.Stop();
            return;
        }

        // If the user currently has the paired mic selected with auto-monitoring on, pause the capture stream
        // during the A/B test so Phase 1 is genuinely Media mode (mic closed).
        bool pausedMicMeter = false;
        if (SelectedDevice?.Device.Id == pair.Input.Id && AutoMonitorSelectedMic)
        {
            _levelMeterService.SetCaptureStreamDevice(null);
            pausedMicMeter = true;
        }
        try
        {
            var session = _testService.StartHeadsetModeComparison(outputId, pair.Input.Id, pair.Input.FriendlyName);
            await RunTestAsync(outputId, pair.Output.FriendlyName, session,
                $"Media vs. Call A/B on \"{pair.Output.FriendlyName}\": Phase 1/3 Media mode (mic closed)…",
                "Media vs. Call A/B");
        }
        finally
        {
            if (pausedMicMeter) UpdateCaptureStream();
        }
    }

    public bool CanMeasureAcousticLatency => !_isMeasuringLatency && SelectedDevice?.IsActive == true;

    public string LatencyTestButtonText => _isMeasuringLatency ? "Measuring…" : "Latency test";

    public async Task MeasureAcousticLatencyAsync()
    {
        var row = SelectedDevice;
        if (row is null || !row.IsActive || _isMeasuringLatency) return;

        string? outputId;
        string? inputId;
        if (row.IsOutput)
        {
            outputId = row.Device.Id;
            inputId = Devices.FirstOrDefault(d => !d.IsOutput && d.IsActive && d.Device.IsDefaultDevice)?.Device.Id
                ?? Devices.FirstOrDefault(d => !d.IsOutput && d.IsActive)?.Device.Id;
        }
        else
        {
            inputId = row.Device.Id;
            outputId = EffectivePlaybackOutputDeviceId
                ?? Devices.FirstOrDefault(d => d.IsOutput && d.IsActive && d.Device.IsDefaultDevice)?.Device.Id
                ?? Devices.FirstOrDefault(d => d.IsOutput && d.IsActive)?.Device.Id;
        }

        if (outputId is null || inputId is null)
        {
            SetStatus("Need both an active output and an active microphone to measure acoustic round-trip latency.");
            return;
        }

        IsMeasuringLatency = true;
        SetStatus("Playing a short chirp to measure acoustic round-trip latency…");
        try
        {
            var result = await AcousticLatencyService.MeasureAsync(outputId, inputId, _shutdown.Token);
            if (_disposed) return;
            SetStatus(result.Summary);
            LogForDevice(row.Device.Id, AudioEventKind.TestFinished, AudioEventSource.ThisApp, result.Summary);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                SetStatus($"Acoustic latency test failed: {AudioErrorText.Describe(ex)}");
                LogForDevice(row.Device.Id, AudioEventKind.Error, AudioEventSource.ThisApp,
                    $"Acoustic latency test failed: {AudioErrorText.Describe(ex)}");
            }
        }
        finally
        {
            IsMeasuringLatency = false;
        }
    }

    /// <summary>Runs the one-button meeting readiness Pre-call check on the default communications speaker and mic.</summary>
    public Task<PreCallCheckReport> RunPreCallCheckAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var commsSpeaker = Devices.FirstOrDefault(d => d.IsOutput && d.IsActive && d.Device.IsDefaultCommunicationsDevice)
            ?? Devices.FirstOrDefault(d => d.IsOutput && d.IsActive && d.Device.IsDefaultDevice);
        var commsMic = Devices.FirstOrDefault(d => !d.IsOutput && d.IsActive && d.Device.IsDefaultCommunicationsDevice)
            ?? Devices.FirstOrDefault(d => !d.IsOutput && d.IsActive && d.Device.IsDefaultDevice);

        var spkVol = commsSpeaker is not null ? _volumeService.StartMonitoring(commsSpeaker.Device.Id) : null;
        var micVol = commsMic is not null ? _volumeService.StartMonitoring(commsMic.Device.Id) : null;

        IReadOnlyList<string> activeMicApps = commsMic is not null && _latestSessions.TryGetValue(commsMic.Device.Id, out var sessions)
            ? sessions.Where(s => s.State == AudioSessionActivity.Active && !s.IsThisApp).Select(s => s.AppName).Distinct().ToList()
            : Array.Empty<string>();

        return PreCallCheckService.RunAsync(commsSpeaker?.Device, spkVol, commsMic?.Device, micVol, activeMicApps, progress, ct);
    }

    // ---- Diagnostic report (Section 6) -----------------------------------------------------------------------------

    private bool _reportIncludeAllProperties;
    private bool _reportRedactIdentifiers = true;
    private bool _isCollectingReport;

    public bool ReportIncludeAllProperties
    {
        get => _reportIncludeAllProperties;
        set => SetField(ref _reportIncludeAllProperties, value);
    }

    public bool ReportRedactIdentifiers
    {
        get => _reportRedactIdentifiers;
        set => SetField(ref _reportRedactIdentifiers, value);
    }

    public bool IsCollectingReport
    {
        get => _isCollectingReport;
        private set => SetField(ref _isCollectingReport, value);
    }

    public async Task<DiagnosticReport?> CollectDiagnosticReportAsync()
    {
        if (_isCollectingReport) return null;
        IsCollectingReport = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var allDevices = Devices.Select(d => d.Device).ToList();
            var sessionsCopy = new Dictionary<string, IReadOnlyList<AudioSessionInfo>>(_latestSessions);
            var bwCopy = new Dictionary<string, BandwidthResult>(_bandwidthByDevice);
            var eventsCopy = EventLog.Events.ToList();
            var progress = new Progress<string>(msg => SetStatus(msg));

            var report = await DiagnosticReportService.CollectAsync(
                allDevices, sessionsCopy, bwCopy, eventsCopy,
                _detailsService, _inventoryService, _settingsService, _volumeService, _audioServiceControl,
                _reportIncludeAllProperties, _reportRedactIdentifiers, progress, _shutdown.Token);

            sw.Stop();
            SetStatus($"Collected diagnostic report ({report.Devices.Count} endpoints, {report.Events.Count} events) in {sw.Elapsed.TotalSeconds:0.1} s.");
            return report;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't build diagnostic report: {ex.Message}");
            return null;
        }
        finally
        {
            IsCollectingReport = false;
        }
    }

    /// <summary>Captures a restorable/diffable snapshot of current defaults, volumes, mute, formats, enhancements,
    /// ducking, and active per-app routes.</summary>
    public async Task<AudioSetupSnapshot> CaptureSetupSnapshotAsync()
    {
        var allDevices = Devices.Select(d => d.Device).ToList();
        var defOut = allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Output && d.IsDefaultMultimediaDevice);
        var commsOut = allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Output && d.IsDefaultCommunicationsDevice);
        var defIn = allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Input && d.IsDefaultMultimediaDevice);
        var commsIn = allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Input && d.IsDefaultCommunicationsDevice);

        var defaults = new SnapshotDefaults(
            defOut?.Id, defOut?.FriendlyName,
            commsOut?.Id, commsOut?.FriendlyName,
            defIn?.Id, defIn?.FriendlyName,
            commsIn?.Id, commsIn?.FriendlyName);

        var ducking = _duckingService.Get();
        var devStates = new List<SnapshotDeviceState>(allDevices.Count);
        foreach (var d in allDevices)
        {
            float? vol = null;
            bool? muted = null;
            EndpointSettings? ep = null;
            if (d.State == DeviceConnectionState.Active)
            {
                try
                {
                    var v = _volumeService.StartMonitoring(d.Id);
                    vol = v?.Volume;
                    muted = v?.Muted;
                }
                catch { }
                try { ep = await _settingsService.ReadAsync(d.Id); } catch { }
            }
            devStates.Add(new SnapshotDeviceState(d.Id, d.FriendlyName, d.Direction, d.State,
                vol, muted, ep?.Format, ep?.ExclusiveAllowed, ep?.ExclusivePriority, ep?.EnhancementsEnabled));
        }

        // Capture per-app routes for currently known apps on the UI thread (AudioPolicyConfig is STA-bound).
        var appRoutes = new List<SnapshotAppRoute>();
        var seenApps = new HashSet<(string, AudioDirection)>();
        foreach (var (devId, list) in _latestSessions)
        {
            var dev = allDevices.FirstOrDefault(x => string.Equals(x.Id, devId, StringComparison.OrdinalIgnoreCase));
            if (dev is null) continue;
            foreach (var s in list)
            {
                if (s.IsThisApp || s.IsSystemSounds || string.IsNullOrWhiteSpace(s.ExecutablePath)) continue;
                if (!seenApps.Add((s.ExecutablePath.ToLowerInvariant(), dev.Direction))) continue;
                string? routedId = null;
                try
                {
                    if (s.ProcessId > 0)
                    {
                        routedId = PolicyConfig?.GetAppEndpoint(s.ProcessId, dev.Direction);
                    }
                }
                catch { }
                string? routedName = routedId is null ? null
                    : allDevices.FirstOrDefault(x => string.Equals(x.Id, routedId, StringComparison.OrdinalIgnoreCase))?.FriendlyName;
                appRoutes.Add(new SnapshotAppRoute(s.ExecutablePath, s.AppName, dev.Direction, routedId, routedName));
            }
        }

        return new AudioSetupSnapshot(DateTimeOffset.Now, Environment.MachineName, defaults, ducking, devStates, appRoutes);
    }

    /// <summary>Restores defaults, volumes, mute states, formats, exclusive mode, enhancements, and ducking from a
    /// saved <see cref="AudioSetupSnapshot"/> (skipping endpoints that are no longer active).</summary>
    public async Task<SnapshotRestoreSummary> RestoreSetupSnapshotAsync(AudioSetupSnapshot snapshot)
    {
        int applied = 0;
        int skipped = 0;
        var notes = new List<string>();
        var activeById = Devices.Where(d => d.IsActive).ToDictionary(d => d.Device.Id, d => d.Device, StringComparer.OrdinalIgnoreCase);

        void TrySetDefault(string? id, DefaultRoles role, string label)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (!activeById.ContainsKey(id))
            {
                skipped++;
                notes.Add($"Skipped {label}: endpoint is not active.");
                return;
            }
            try
            {
                if (role == DefaultRoles.Communications) _defaultDeviceService.SetDefaultCommunicationsDevice(id);
                else _defaultDeviceService.SetDefaultDevice(id);
                applied++;
            }
            catch (Exception ex)
            {
                skipped++;
                notes.Add($"Failed {label}: {ex.Message}");
            }
        }

        TrySetDefault(snapshot.Defaults.DefaultOutputId, DefaultRoles.Default, "Default output");
        TrySetDefault(snapshot.Defaults.CommsOutputId, DefaultRoles.Communications, "Comms output");
        TrySetDefault(snapshot.Defaults.DefaultInputId, DefaultRoles.Default, "Default mic");
        TrySetDefault(snapshot.Defaults.CommsInputId, DefaultRoles.Communications, "Comms mic");

        try
        {
            _duckingService.Set(snapshot.Ducking);
            DuckingPreference = _duckingService.Get();
            applied++;
        }
        catch (Exception ex)
        {
            skipped++;
            notes.Add($"Failed communications ducking: {ex.Message}");
        }

        foreach (var d in snapshot.Devices)
        {
            if (!activeById.ContainsKey(d.Id))
            {
                if (d.State == DeviceConnectionState.Active)
                {
                    skipped++;
                    notes.Add($"Skipped \"{d.FriendlyName}\": not currently active.");
                }
                continue;
            }

            try
            {
                if (d.Volume is { } vol) { _volumeService.SetVolume(d.Id, vol); applied++; }
                if (d.Muted is { } muted) { _volumeService.SetMute(d.Id, muted); applied++; }
            }
            catch (Exception ex)
            {
                skipped++;
                notes.Add($"Volume/mute failed on \"{d.FriendlyName}\": {ex.Message}");
            }

            try
            {
                if (d.Format is { } fmt) { await _settingsService.SetFormatAsync(d.Id, fmt); applied++; }
                if (d.ExclusiveAllowed is { } exAllowed) { await _settingsService.SetExclusiveAllowedAsync(d.Id, exAllowed); applied++; }
                if (d.ExclusivePriority is { } exPrio) { await _settingsService.SetExclusivePriorityAsync(d.Id, exPrio); applied++; }
                if (d.EnhancementsEnabled is { } enh) { await _settingsService.SetEnhancementsEnabledAsync(d.Id, enh); applied++; }
            }
            catch (Exception ex)
            {
                skipped++;
                notes.Add($"Endpoint settings failed on \"{d.FriendlyName}\": {ex.Message}");
            }
        }

        RequestRefresh();
        string msg = $"Restored snapshot ({applied} applied, {skipped} skipped).";
        SetStatus(msg);
        LogForDevice(null, AudioEventKind.SettingRequested, AudioEventSource.ThisApp, msg);
        return new SnapshotRestoreSummary(applied, skipped, notes);
    }

    /// <summary>Shows a message in the status bar (for actions handled in the view, e.g. exporting the event log).</summary>
    public void ShowStatus(string message, StatusSeverity? severity = null) => SetStatus(message, severity);

    // ---- Historical event log browser --------------------------------------------------------------------------------

    public string EventLogDirectory => _logFile?.Directory ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioDeviceDebugger");

    public IReadOnlyList<DateOnly> ListSavedLogDays() => EventLogFile.ListLogDays(EventLogDirectory);

    public async Task LoadSavedLogDayAsync(DateOnly day)
    {
        try
        {
            if (_logFile is not null)
            {
                _logFile.Append(EventLog.TakeUnsaved(null));
                await Task.Run(() => _logFile.Flush(TimeSpan.FromSeconds(1)));
            }
            var entries = await Task.Run(() => EventLogFile.ReadDay(EventLogDirectory, day));
            if (_disposed) return;
            EventLog.ShowHistory(entries, $"{day:yyyy-MM-dd} ({entries.Count} events)");
            SetStatus($"Loaded {entries.Count} saved events from {day:yyyy-MM-dd}.");
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus($"Couldn't load saved event log for {day:yyyy-MM-dd}: {ex.Message}");
        }
    }

    public async Task LoadAllSavedLogDaysAsync()
    {
        try
        {
            if (_logFile is not null)
            {
                _logFile.Append(EventLog.TakeUnsaved(null));
                await Task.Run(() => _logFile.Flush(TimeSpan.FromSeconds(1)));
            }
            var days = ListSavedLogDays();
            var entries = await Task.Run(() => EventLogFile.ReadDays(EventLogDirectory, days));
            if (_disposed) return;
            EventLog.ShowHistory(entries, $"All {days.Count} saved days ({entries.Count} events)");
            SetStatus($"Loaded {entries.Count} saved events across {days.Count} day(s).");
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus($"Couldn't load saved event logs: {ex.Message}");
        }
    }

    public void OpenEventLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(EventLogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = EventLogDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't open log folder: {ex.Message}");
        }
    }

    // ---- ETW Glitch detection (AdminOnly) ---------------------------------------------------------------------------

    public bool IsGlitchMonitorRunning => _glitchMonitor.IsRunning;

    public string GlitchMonitorButtonText => _glitchMonitor.IsRunning
        ? $"Glitches: {_glitchMonitor.TotalGlitches}"
        : "Monitor glitches";

    public void ToggleGlitchMonitor()
    {
        if (!IsElevated)
        {
            SetStatus("ETW audio glitch monitoring requires administrator rights (click Restart as admin).");
            return;
        }
        try
        {
            if (_glitchMonitor.IsRunning)
            {
                _glitchMonitor.Stop();
                SetStatus($"Stopped ETW glitch monitor ({_glitchMonitor.TotalGlitches} glitches detected).");
            }
            else
            {
                _glitchMonitor.ResetCounts();
                _glitchMonitor.Start();
                SetStatus("ETW audio glitch monitoring started (Microsoft-Windows-Audio).");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't toggle ETW glitch monitor: {ex.Message}");
        }
        OnPropertyChanged(nameof(IsGlitchMonitorRunning));
        OnPropertyChanged(nameof(GlitchMonitorButtonText));
    }

    private void OnGlitchDetected(object? sender, AudioGlitchEvent glitch) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            string? devName = glitch.DeviceId is not null && _knownDevices.TryGetValue(glitch.DeviceId, out var dev)
                ? dev.FriendlyName
                : null;
            AudioDirection? dir = glitch.DeviceId is not null && _knownDevices.TryGetValue(glitch.DeviceId, out var dev2)
                ? dev2.Direction
                : null;
            var entry = new AudioEvent
            {
                Timestamp = glitch.Timestamp,
                LastTimestamp = glitch.Timestamp,
                Kind = AudioEventKind.Glitch,
                Source = AudioEventSource.Windows,
                DeviceId = glitch.DeviceId,
                DeviceName = devName,
                Direction = dir,
                Detail = glitch.Description,
            };
            EventLog.AddOrMerge(entry, $"glitch|{glitch.EventId}|{glitch.ProcessId}|{glitch.DeviceId}",
                TimeSpan.FromSeconds(1), (existing, _) => existing);
            OnPropertyChanged(nameof(GlitchMonitorButtonText));
        });

    private void OnGlitchMonitorError(object? sender, string message) =>
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            SetStatus(message);
            OnPropertyChanged(nameof(IsGlitchMonitorRunning));
            OnPropertyChanged(nameof(GlitchMonitorButtonText));
        });

    // ---- Windows System Event Log correlation -----------------------------------------------------------------------

    public async Task PullSystemLogsAsync(TimeSpan lookback)
    {
        try
        {
            SetStatus($"Querying Windows System log (last {lookback.TotalHours:0.#} h)...");
            var entries = await _systemLogService.QueryRecentAsync(lookback);
            var correlated = WindowsSystemLogService.CorrelateToTimelineEvents(entries, EventLog.Events.ToList());
            int added = EventLog.MergeExternalEvents(correlated);
            SetStatus(entries.Count == 0
                ? $"No Bluetooth, USB, or power events found in the Windows System log over the last {lookback.TotalHours:0.#} h."
                : $"Correlated {entries.Count} Windows System log event(s) ({added} new added to timeline).");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't query Windows System log: {ex.Message}");
        }
    }

    // ---- Long-term reliability stats per device ---------------------------------------------------------------------

    public async Task<ReliabilityReport> ComputeReliabilityReportAsync()
    {
        if (_logFile is not null)
        {
            _logFile.Append(EventLog.TakeUnsaved(null));
            await Task.Run(() => _logFile.Flush(TimeSpan.FromSeconds(1)));
        }
        var liveSnapshot = EventLog.Events.ToList();
        return await Task.Run(() => ReliabilityStatsService.SummarizeFromDirectory(EventLogDirectory, liveSnapshot));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SelectedEndpointSettings = null;
        _shutdown.Cancel();
        _refreshDebounce.Stop();
        _settingsReread.Stop();
        _volumeFlushTimer.Stop();
        _volumeCoalescer.FlushAll();
        foreach (var session in _activeTests.Values)
        {
            session.Stop();
        }
        foreach (var row in Devices)
        {
            row.VolumeEditedByUser -= OnRowVolumeEdited;
            row.MuteEditedByUser -= OnRowMuteEdited;
        }
        foreach (var row in SelectedDeviceSessions)
        {
            row.VolumeEditedByUser -= OnSessionVolumeEdited;
            row.MuteEditedByUser -= OnSessionMuteEdited;
        }

        _logFlush.Stop();
        if (_logFile is not null)
        {
            _logFile.Append(EventLog.TakeUnsaved(null));
            _logFile.Flush(TimeSpan.FromSeconds(2));
        }

        _enumerationService.DevicesChanged -= OnDevicesChanged;
        _enumerationService.EndpointNotified -= OnEndpointNotified;
        _levelMeterService.LevelsUpdated -= OnLevelsUpdated;
        _levelMeterService.CaptureStreamStatusChanged -= OnCaptureStreamStatusChanged;
        _volumeService.VolumeChanged -= OnExternalVolumeChanged;
        _sessionService.SessionsUpdated -= OnSessionsUpdated;
        _sessionService.PeaksUpdated -= OnSessionPeaks;
        _multiOutputService.SessionChanged -= OnMultiOutputSessionChanged;
        _multiOutputService.ErrorOccurred -= OnMultiOutputError;
        _multiOutputService.Dispose();
        _micMonitorService.SessionChanged -= OnMicMonitorSessionChanged;
        _micMonitorService.ErrorOccurred -= OnMicMonitorError;
        _micMonitorService.Dispose();
        _liveSpectrumService.SpectrumUpdated -= OnLiveSpectrumUpdated;
        _liveSpectrumService.ErrorOccurred -= OnLiveSpectrumError;
        _liveSpectrumService.Dispose();
        _glitchMonitor.GlitchDetected -= OnGlitchDetected;
        _glitchMonitor.ErrorOccurred -= OnGlitchMonitorError;
        _glitchMonitor.Dispose();
        _shutdown.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
