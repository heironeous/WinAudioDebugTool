using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views;

public partial class MainWindow : Window
{
    private readonly IDeviceEnumerationService _enumerationService;
    private readonly IDeviceDetailsService _detailsService;
    private readonly IDefaultDeviceService _defaultDeviceService;
    private readonly IAudioTestService _testService;
    private readonly ILevelMeterService _levelMeterService;
    private readonly IEndpointVolumeService _volumeService;
    private readonly IAudioSessionService _sessionService;
    private readonly MainViewModel _viewModel;
    private readonly TrayIcon _trayIcon = new();
    private MiniMeterWindow? _miniMeterWindow;
    private bool _exitRequested;
    private bool _startMinimizedToTray;

    public MainWindow()
    {
        InitializeComponent();

        _enumerationService = new DeviceEnumerationService();
        _detailsService = new DeviceDetailsService();
        _defaultDeviceService = new DefaultDeviceService();
        _testService = new AudioTestService();
        _levelMeterService = new LevelMeterService();
        _volumeService = new EndpointVolumeService();
        _sessionService = new AudioSessionService();

        var logFile = new EventLogFile(message => Dispatcher.BeginInvoke(() => _viewModel?.ShowStatus(message)));

        _viewModel = new MainViewModel(_enumerationService, _defaultDeviceService, _detailsService, _testService, _levelMeterService, _volumeService, _sessionService,
            new DeviceInventoryService(), new BluetoothConnectionService(), new EndpointSettingsService(), new CommunicationsDuckingService(), new DeviceTopologyService(),
            new MicPrimingPreferences(), logFile);
        _viewModel.SelectedDeviceLevelChanged += (_, sample) => DetailGraph.AddSample(sample.MasterPeak);
        _viewModel.EventLog.EventRecorded += OnEventRecorded;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.AnomalyAlertRaised += OnAnomalyAlertRaised;

        _trayIcon.LeftClicked += (_, _) => RestoreFromTray();
        _trayIcon.RightClicked += (_, _) => ShowTrayContextMenu();

        DataContext = _viewModel;
        if (AppElevation.IsElevated)
        {
            Title += " (Administrator)";
            RestartAsAdminButton.Visibility = Visibility.Collapsed;
            AdminBadge.Visibility = Visibility.Visible;
        }
        Closing += OnWindowClosing;
        Closed += OnClosed;
        StateChanged += OnWindowStateChanged;
        Loaded += (_, _) => FitToolbar();
        RestoreUserPreferences();
        ApplySidePanelLayout();
    }

    /// <summary>Starts the window hidden in the system tray (used by Start with Windows <c>--minimized</c>).</summary>
    public void StartMinimizedToTray()
    {
        _startMinimizedToTray = true;
        WindowState = WindowState.Minimized;
        ShowInTaskbar = false;
        Show();
        Hide();
        _viewModel.IsWindowMinimized = true;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool minimized = WindowState == WindowState.Minimized;
        _viewModel.IsWindowMinimized = minimized;
        if (minimized && _viewModel.MinimizeToTray)
        {
            HideToTray();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_exitRequested && _viewModel.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void HideToTray()
    {
        _trayIcon.IsVisible = true;
        ShowInTaskbar = false;
        Hide();
        _viewModel.IsWindowMinimized = true;
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Focus();
        _viewModel.IsWindowMinimized = false;
        _trayIcon.IsVisible = _viewModel.ShouldShowTrayIcon;
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        Close();
    }

    private void OnAnomalyAlertRaised(object? sender, AudioAnomalyAlert alert) =>
        Dispatcher.BeginInvoke(() => _trayIcon.ShowNotification(alert.Title, alert.Message, isWarning: alert.IsWarning));

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        bool inTextInput = Keyboard.FocusedElement is TextBoxBase or PasswordBox;

        if (e.Key == Key.F5 && modifiers == ModifierKeys.None)
        {
            _viewModel.Refresh();
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            TextBox target = _viewModel.OpenSidePanel switch
            {
                SidePanel.Properties => PropertiesPanel.SearchBox,
                SidePanel.Events => EventsPanel.SearchBox,
                _ => DeviceSearchBox,
            };
            target.Focus();
            target.SelectAll();
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control)
        {
            SidePanel? tab = e.Key switch
            {
                Key.D1 or Key.NumPad1 => SidePanel.Properties,
                Key.D2 or Key.NumPad2 => SidePanel.Events,
                Key.D3 or Key.NumPad3 => SidePanel.Processes,
                Key.D4 or Key.NumPad4 => SidePanel.Recordings,
                Key.D5 or Key.NumPad5 => SidePanel.Driver,
                Key.D6 or Key.NumPad6 => SidePanel.Settings,
                _ => null,
            };
            if (tab is { } panel)
            {
                _viewModel.OpenSidePanel = panel;
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            if (Keyboard.FocusedElement is TextBox tb && tb.Text.Length > 0)
            {
                tb.Clear();
                e.Handled = true;
                return;
            }
            if (_viewModel.StopActiveTests())
            {
                e.Handled = true;
                return;
            }
        }

        if (!inTextInput && modifiers == ModifierKeys.None && e.Key == Key.M)
        {
            if (_viewModel.SelectedDevice is { IsActive: true } row)
            {
                row.IsMuted = !row.IsMuted;
                e.Handled = true;
            }
            return;
        }

        if (!inTextInput && modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            if (IsDescendantOf(Keyboard.FocusedElement as DependencyObject, EventsPanel.Grid)
                && EventsPanel.Grid.SelectedItem is AudioEvent ev)
            {
                TryCopy($"{ev.TimeText}\t{ev.KindText}\t{ev.SourceText}\t{ev.DeviceText}\t{ev.Detail}", "event row");
                e.Handled = true;
                return;
            }
            if (IsDescendantOf(Keyboard.FocusedElement as DependencyObject, PropertiesPanel.Grid))
            {
                // PropertiesGrid handles Ctrl+C natively via CopyingRowClipboardContent.
                return;
            }
            if (_viewModel.SelectedDevice is { } row)
            {
                TryCopy(row.Device.Id, "endpoint ID");
                e.Handled = true;
            }
        }
    }

    private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
    {
        for (var cur = element; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (ReferenceEquals(cur, ancestor)) return true;
        }
        return false;
    }

    private void TryCopy(string text, string label)
    {
        try
        {
            Clipboard.SetText(text);
            _viewModel.ShowStatus($"Copied {label} to clipboard.");
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't copy {label}: {ex.Message}");
        }
    }

    private void OnEventRecorded(object? sender, AudioEvent ev)
    {
        if (ev.Kind is AudioEventKind.PropertyChanged or AudioEventKind.Started) return;
        string? selectedId = _viewModel.SelectedDevice?.Device.Id;
        if (selectedId is null) return;
        if (ev.DeviceId is null || string.Equals(ev.DeviceId, selectedId, StringComparison.OrdinalIgnoreCase))
        {
            DetailGraph.AddEventMarker(ev.Timestamp, $"{ev.KindText}: {ev.Detail}", ev.Kind);
        }
    }

    private void ShowTrayContextMenu()
    {
        var menu = new ContextMenu();

        var openItem = new MenuItem { Header = "Open Audio Device Debugger", FontWeight = FontWeights.SemiBold };
        openItem.Click += (_, _) => RestoreFromTray();
        menu.Items.Add(openItem);
        var miniMeterItem = new MenuItem { Header = "Mini meter window", IsChecked = _miniMeterWindow is not null };
        miniMeterItem.Click += (_, _) => ToggleMiniMeterWindow();
        menu.Items.Add(miniMeterItem);
        menu.Items.Add(new Separator());

        MenuItem BuildRoleMenu(string header, AudioDirection direction, DefaultRoles role)
        {
            var parent = new MenuItem { Header = header };
            var active = _viewModel.Devices
                .Where(d => d.Device.Direction == direction && d.IsActive)
                .Select(d => d.Device)
                .ToList();
            if (active.Count == 0)
            {
                parent.Items.Add(new MenuItem { Header = "(No active devices)", IsEnabled = false });
            }
            else
            {
                foreach (var dev in active)
                {
                    bool isCurrent = role == DefaultRoles.Communications ? dev.IsDefaultCommunicationsDevice : dev.IsDefaultDevice;
                    var item = new MenuItem { Header = dev.FriendlyName, IsChecked = isCurrent };
                    if (!isCurrent) item.Click += (_, _) => _viewModel.SetDeviceAsDefault(dev, role);
                    parent.Items.Add(item);
                }
            }
            return parent;
        }

        menu.Items.Add(BuildRoleMenu("Default Output", AudioDirection.Output, DefaultRoles.Default));
        menu.Items.Add(BuildRoleMenu("Comms Output", AudioDirection.Output, DefaultRoles.Communications));
        menu.Items.Add(BuildRoleMenu("Default Microphone", AudioDirection.Input, DefaultRoles.Default));
        menu.Items.Add(BuildRoleMenu("Comms Microphone", AudioDirection.Input, DefaultRoles.Communications));
        menu.Items.Add(new Separator());

        var defOut = _viewModel.Devices.FirstOrDefault(d => d.IsOutput && d.Device.IsDefaultDevice && d.IsActive);
        var muteOut = new MenuItem
        {
            Header = defOut?.IsMuted == true ? "Unmute Default Output" : "Mute Default Output",
            IsEnabled = defOut is not null,
        };
        muteOut.Click += (_, _) => _viewModel.ToggleMuteDefaultDevice(AudioDirection.Output);
        menu.Items.Add(muteOut);

        var defIn = _viewModel.Devices.FirstOrDefault(d => !d.IsOutput && d.Device.IsDefaultDevice && d.IsActive);
        var muteIn = new MenuItem
        {
            Header = defIn?.IsMuted == true ? "Unmute Default Microphone" : "Mute Default Microphone",
            IsEnabled = defIn is not null,
        };
        muteIn.Click += (_, _) => _viewModel.ToggleMuteDefaultDevice(AudioDirection.Input);
        menu.Items.Add(muteIn);

        menu.Items.Add(new Separator());
        var aboutItem = new MenuItem { Header = "About Audio Device Debugger…" };
        aboutItem.Click += (_, _) => new AboutWindow { Owner = IsVisible ? this : null }.ShowDialog();
        menu.Items.Add(aboutItem);
        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => ExitFromTray();
        menu.Items.Add(exitItem);

        menu.IsOpen = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
        ThemeManager.ThemeChanged += OnThemeChanged;
        _trayIcon.IsVisible = _startMinimizedToTray || _viewModel.ShouldShowTrayIcon;
        _trayIcon.Attach(this);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTitleBar();

    private void ApplyTitleBar()
    {
        if (TryFindResource("SurfaceBase") is SolidColorBrush background)
        {
            WindowTheme.ApplyTitleBar(this, background.Color, dark: ThemeManager.Current == AppTheme.Dark,
                systemColors: ThemeManager.Current == AppTheme.HighContrast);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedDevice))
        {
            DetailGraph.Clear();
        }
        else if (e.PropertyName == nameof(MainViewModel.OpenSidePanel))
        {
            ApplySidePanelLayout();
        }
        else if (e.PropertyName == nameof(MainViewModel.ShouldShowTrayIcon))
        {
            _trayIcon.IsVisible = !IsVisible || _viewModel.ShouldShowTrayIcon;
        }
        else if (e.PropertyName is nameof(MainViewModel.BluetoothButtonText) or nameof(MainViewModel.EnableButtonText)
                 or nameof(MainViewModel.UnpluggedDeviceCount) or nameof(MainViewModel.DisabledDeviceCount)
                 or nameof(MainViewModel.NotPresentDeviceCount))
        {
            // The toolbar's content got wider or narrower; check after the new text is laid out.
            Dispatcher.BeginInvoke(FitToolbar, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitToolbar();
    }

    /// <summary>Drops toolbar labels, least needed first, until the actions and the filter chips fit side by side
    /// (otherwise the DockPanel clips the chips). The buttons keep their icon, tooltip and accessible name.</summary>
    private void FitToolbar()
    {
        double available = Toolbar.ActualWidth;
        if (available <= 0) return;

        TextBlock[] labels = [AlsoShowLabel, RestartAsAdminLabel, RefreshLabel, MiniMeterLabel, PreCallCheckLabel, ReportLabel, WindowsShortcutsLabel, SettingsLabel, EnableLabel, BluetoothLabel];
        foreach (var label in labels) SetToolbarLabelShown(label, true);
        for (int hidden = 0; hidden < labels.Length && ToolbarContentWidth() > available; hidden++)
        {
            SetToolbarLabelShown(labels[hidden], false);
        }
    }

    // Changing a label's visibility only marks its direct parent for re-measuring; the button around it would
    // answer Measure from its cache. Mark the whole chain up to the toolbar so ToolbarContentWidth sees the change.
    private void SetToolbarLabelShown(TextBlock label, bool shown)
    {
        label.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        for (DependencyObject? element = label; element is not null && element != Toolbar; element = VisualTreeHelper.GetParent(element))
        {
            (element as UIElement)?.InvalidateMeasure();
        }
    }

    private double ToolbarContentWidth()
    {
        double width = 0;
        foreach (UIElement child in Toolbar.Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width += child.DesiredSize.Width;
        }
        return width;
    }

    // Width the side panel had when last open (keeps the user's splitter position across collapse/expand).
    private GridLength _sidePanelWidth = new(3, GridUnitType.Star);
    private const double SidePanelMinWidth = 560; // the row of tabs

    /// <summary>Shows the open panel (properties, events, processes, raw recording, driver or settings) in the right-hand column. With
    /// none open the column shrinks to the row of tabs, beside the header card, and the graph below takes the full
    /// width. Done here rather than in XAML because the GridSplitter writes local Width values that would override
    /// style triggers.</summary>
    private void ApplySidePanelLayout()
    {
        var panel = _viewModel.OpenSidePanel;
        PropertiesPanel.Visibility = panel == SidePanel.Properties ? Visibility.Visible : Visibility.Collapsed;
        EventsPanel.Visibility = panel == SidePanel.Events ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPanel.Visibility = panel == SidePanel.Processes ? Visibility.Visible : Visibility.Collapsed;
        RecordingsPanel.Visibility = panel == SidePanel.Recordings ? Visibility.Visible : Visibility.Collapsed;
        DriverPanel.Visibility = panel == SidePanel.Driver ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = panel == SidePanel.Settings ? Visibility.Visible : Visibility.Collapsed;

        bool open = panel != SidePanel.None;
        if (!open && !SidePanelColumn.Width.IsAuto)
        {
            _sidePanelWidth = SidePanelColumn.Width;
        }
        SidePanelColumn.MinWidth = open ? SidePanelMinWidth : 0;
        SidePanelColumn.Width = open ? _sidePanelWidth : GridLength.Auto;
        SidePanelSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidePanelHost.Margin = new Thickness(open ? 0 : 8, 0, 0, 0); // the splitter's width, when it isn't there
        Grid.SetRowSpan(SidePanelHost, open ? 2 : 1);
        Grid.SetColumnSpan(DetailsBody, open ? 1 : 3);
    }

    /// <summary>Gives the DEVICE column the width the other columns leave. A grouped DataGrid doesn't recompute star
    /// widths when its viewport changes (window resized, scrollbar shown or hidden), so this does.</summary>
    private void DeviceGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange == 0) return;
        double others = DeviceGrid.Columns.Where(c => c != DeviceColumn).Sum(c => c.ActualWidth);
        DeviceColumn.Width = new DataGridLength(Math.Max(DeviceColumn.MinWidth, e.ViewportWidth - others));
    }

    private void CopyIdButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedDevice is not { } row) return;
        try
        {
            Clipboard.SetText(row.Device.Id);
            _viewModel.ShowStatus($"Copied the endpoint ID of \"{row.Device.FriendlyName}\" to the clipboard.");
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't copy the endpoint ID: {ex.Message}");
        }
    }

    private void EventsPanel_DeviceActivated(object? sender, string deviceId)
    {
        if (_viewModel.SelectDeviceById(deviceId))
        {
            DeviceGrid.ScrollIntoView(_viewModel.SelectedDevice);
        }
    }

    private void DeviceGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DeviceGrid.ContextMenu is not { } menu) return;
        menu.Items.Clear();

        // Find the DeviceRowViewModel under the mouse click and select it.
        DeviceRowViewModel? row = null;
        for (DependencyObject? dep = e.OriginalSource as DependencyObject; dep is not null; dep = VisualTreeHelper.GetParent(dep))
        {
            if (dep is DataGridRow dgr && dgr.DataContext is DeviceRowViewModel vm)
            {
                row = vm;
                break;
            }
        }
        if (row is null)
        {
            e.Handled = true;
            return;
        }

        _viewModel.SelectedDevice = row;

        void AddAction(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        AddAction("Set Default", () => _viewModel.SetSelectedAsDefault(DefaultRoles.Default), _viewModel.CanSetDefaults);
        AddAction("Set Comms", () => _viewModel.SetSelectedAsDefault(DefaultRoles.Communications), _viewModel.CanSetDefaults);
        AddAction("Set Both", () => _viewModel.SetSelectedAsDefault(DefaultRoles.Both), _viewModel.CanSetDefaults);
        menu.Items.Add(new Separator());
        AddAction(row.IsMuted ? "Unmute" : "Mute", () => row.IsMuted = !row.IsMuted, row.HasVolume);
        AddAction(row.IsTesting ? "Stop test" : "Test", () => _ = _viewModel.ToggleTestAsync(row), row.IsActive || row.IsTesting);
        if (row.IsOutput && row.IsActive)
        {
            var signalMenu = new MenuItem { Header = "Play test signal" };
            foreach (var signal in OutputTestSignalText.All)
            {
                var captured = signal;
                var sub = new MenuItem
                {
                    Header = OutputTestSignalText.Name(captured),
                    ToolTip = OutputTestSignalText.Description(captured),
                    IsChecked = _viewModel.SelectedOutputSignal == captured,
                };
                sub.Click += (_, _) => _ = _viewModel.PlayOutputSignalAsync(row, captured);
                signalMenu.Items.Add(sub);
            }
            menu.Items.Add(signalMenu);
        }
        menu.Items.Add(new Separator());
        AddAction(_viewModel.EnableButtonText, () => _viewModel.ToggleSelectedEndpointEnabled(), _viewModel.CanToggleEndpointEnabled);
        AddAction(_viewModel.BluetoothButtonText, () => _ = _viewModel.ToggleBluetoothConnectionAsync(), _viewModel.CanToggleBluetoothConnection);
        menu.Items.Add(new Separator());
        AddAction("Copy endpoint ID", () => CopyIdButton_Click(sender, new RoutedEventArgs()));
    }

    private async void ReliabilityStatsButton_Click(object? sender, EventArgs e)
    {
        try
        {
            var report = await _viewModel.ComputeReliabilityReportAsync();
            string text = ReliabilityStatsService.FormatReport(report);
            var dialog = new Window
            {
                Title = "Audio Reliability Stats",
                Owner = this,
                Width = 620,
                Height = 460,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)FindResource("SurfaceBase"),
                Foreground = (Brush)FindResource("TextPrimary"),
            };
            var root = new DockPanel { Margin = new Thickness(12) };
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            var copyBtn = new Button { Content = "Copy summary", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            copyBtn.Click += (_, _) =>
            {
                try { Clipboard.SetText(text); _viewModel.ShowStatus("Copied reliability summary to clipboard."); }
                catch (Exception ex) { _viewModel.ShowStatus($"Couldn't copy: {ex.Message}"); }
            };
            var closeBtn = new Button { Content = "Close", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
            closeBtn.Click += (_, _) => dialog.Close();
            footer.Children.Add(copyBtn);
            footer.Children.Add(closeBtn);
            root.Children.Add(footer);

            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Background = (Brush)FindResource("SurfacePanel"),
                Foreground = (Brush)FindResource("TextPrimary"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                Padding = new Thickness(8),
            };
            root.Children.Add(box);
            dialog.Content = root;
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't compute reliability stats: {ex.Message}");
        }
    }

    private void RestoreUserPreferences()
    {
        var prefs = UserPreferencesService.Load();

        if (prefs.WindowWidth is { } w && prefs.WindowHeight is { } h)
        {
            double left = prefs.WindowLeft ?? Left;
            double top = prefs.WindowTop ?? Top;
            var (cl, ct, cw, ch) = UserPreferencesService.ClampWindowBounds(
                left, top, w, h,
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight,
                MinWidth, MinHeight);
            Width = cw;
            Height = ch;
            if (prefs.WindowLeft.HasValue && prefs.WindowTop.HasValue)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = cl;
                Top = ct;
            }
        }
        if (prefs.IsMaximized) WindowState = WindowState.Maximized;

        if (prefs.DeviceListHeightStar is > 0.1 and < 100 && prefs.DetailsHeightStar is > 0.1 and < 100)
        {
            DeviceListRow.Height = new GridLength(prefs.DeviceListHeightStar.Value, GridUnitType.Star);
            DetailsRow.Height = new GridLength(prefs.DetailsHeightStar.Value, GridUnitType.Star);
        }
        if (prefs.SidePanelWidthStar is > 0.1 and < 100)
        {
            _sidePanelWidth = new GridLength(prefs.SidePanelWidthStar.Value, GridUnitType.Star);
        }

        _viewModel.ShowUnpluggedDevices = prefs.ShowUnpluggedDevices;
        _viewModel.ShowDisabledDevices = prefs.ShowDisabledDevices;
        _viewModel.ShowNotPresentDevices = prefs.ShowNotPresentDevices;
        _viewModel.GroupByDevice = prefs.GroupByDevice;
        _viewModel.AutoMonitorSelectedMic = prefs.AutoMonitorSelectedMic;

        _viewModel.EventLog.ShowDevices = prefs.EventShowDevices;
        _viewModel.EventLog.ShowDefaults = prefs.EventShowDefaults;
        _viewModel.EventLog.ShowVolume = prefs.EventShowVolume;
        _viewModel.EventLog.ShowTests = prefs.EventShowTests;
        _viewModel.EventLog.ShowApps = prefs.EventShowApps;
        _viewModel.EventLog.SelectedDeviceOnly = prefs.EventSelectedDeviceOnly;

        ThemeManager.SetUserPreference(prefs.ThemePreference);

        if (!string.IsNullOrEmpty(prefs.LastOpenSidePanel) && Enum.TryParse<SidePanel>(prefs.LastOpenSidePanel, out var panel))
        {
            _viewModel.OpenSidePanel = panel;
        }
    }

    private void SaveUserPreferences()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        var existing = UserPreferencesService.Load();

        double? sideStar = SidePanelColumn.Width.IsStar ? SidePanelColumn.Width.Value
            : _sidePanelWidth.IsStar ? _sidePanelWidth.Value : null;

        var prefs = existing with
        {
            WindowWidth = bounds.Width > 0 ? bounds.Width : Width,
            WindowHeight = bounds.Height > 0 ? bounds.Height : Height,
            WindowLeft = double.IsFinite(bounds.Left) ? bounds.Left : null,
            WindowTop = double.IsFinite(bounds.Top) ? bounds.Top : null,
            IsMaximized = WindowState == WindowState.Maximized,
            DeviceListHeightStar = DeviceListRow.Height.IsStar ? DeviceListRow.Height.Value : null,
            DetailsHeightStar = DetailsRow.Height.IsStar ? DetailsRow.Height.Value : null,
            SidePanelWidthStar = sideStar,
            LastOpenSidePanel = _viewModel.OpenSidePanel.ToString(),
            ShowUnpluggedDevices = _viewModel.ShowUnpluggedDevices,
            ShowDisabledDevices = _viewModel.ShowDisabledDevices,
            ShowNotPresentDevices = _viewModel.ShowNotPresentDevices,
            GroupByDevice = _viewModel.GroupByDevice,
            AutoMonitorSelectedMic = _viewModel.AutoMonitorSelectedMic,
            EventShowDevices = _viewModel.EventLog.ShowDevices,
            EventShowDefaults = _viewModel.EventLog.ShowDefaults,
            EventShowVolume = _viewModel.EventLog.ShowVolume,
            EventShowTests = _viewModel.EventLog.ShowTests,
            EventShowApps = _viewModel.EventLog.ShowApps,
            EventSelectedDeviceOnly = _viewModel.EventLog.SelectedDeviceOnly,
            ThemePreference = ThemeManager.UserPreferenceName,
        };
        UserPreferencesService.Save(prefs);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _miniMeterWindow?.Close();
        _miniMeterWindow = null;
        SaveUserPreferences();
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _viewModel.AnomalyAlertRaised -= OnAnomalyAlertRaised;
        _trayIcon.Dispose();
        _viewModel.Dispose();
        _levelMeterService.Dispose();
        _volumeService.Dispose();
        _sessionService.Dispose();
        _enumerationService.Dispose();
        (_detailsService as IDisposable)?.Dispose();
    }

    private void OutputSignalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var signal in OutputTestSignalText.All)
        {
            var captured = signal;
            var item = new MenuItem
            {
                Header = OutputTestSignalText.Name(captured),
                ToolTip = OutputTestSignalText.Description(captured),
                IsChecked = _viewModel.SelectedOutputSignal == captured,
            };
            item.Click += (_, _) => _viewModel.SelectedOutputSignal = captured;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshGlobalSettings();
        var dialog = new SettingsWindow(_viewModel) { Owner = this };
        dialog.ShowDialog();
    }

    private void PreCallCheckButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PreCallCheckWindow(_viewModel) { Owner = this };
        dialog.ShowDialog();
    }

    private void MiniMeterButton_Click(object sender, RoutedEventArgs e) => ToggleMiniMeterWindow();

    private void ToggleMiniMeterWindow()
    {
        if (_miniMeterWindow is not null)
        {
            if (_miniMeterWindow.WindowState == WindowState.Minimized)
                _miniMeterWindow.WindowState = WindowState.Normal;
            _miniMeterWindow.Activate();
            return;
        }

        var vm = new MiniMeterViewModel(_viewModel.Devices);
        var win = new MiniMeterWindow(vm, RestoreFromTray);
        win.Closed += (_, _) => _miniMeterWindow = null;
        _miniMeterWindow = win;
        win.Show();
    }

    private void ReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        var saveMd = new MenuItem { Header = "Save diagnostic report as Markdown…", IsEnabled = !_viewModel.IsCollectingReport };
        saveMd.Click += async (_, _) => await SaveDiagnosticReportAsync(isJson: false);
        menu.Items.Add(saveMd);

        var saveJson = new MenuItem { Header = "Save diagnostic report as JSON…", IsEnabled = !_viewModel.IsCollectingReport };
        saveJson.Click += async (_, _) => await SaveDiagnosticReportAsync(isJson: true);
        menu.Items.Add(saveJson);

        var copyMd = new MenuItem { Header = "Copy diagnostic report as Markdown", IsEnabled = !_viewModel.IsCollectingReport };
        copyMd.Click += async (_, _) =>
        {
            var report = await _viewModel.CollectDiagnosticReportAsync();
            if (report is null) return;
            try
            {
                Clipboard.SetText(DiagnosticReportWriter.ToMarkdown(report));
                _viewModel.ShowStatus($"Copied Markdown diagnostic report ({report.Devices.Count} endpoints) to the clipboard.");
            }
            catch (Exception ex)
            {
                _viewModel.ShowStatus($"Couldn't copy diagnostic report: {ex.Message}");
            }
        };
        menu.Items.Add(copyMd);

        menu.Items.Add(new Separator());

        var redactItem = new MenuItem { Header = "Redact identifiers (serials, MACs, user/PC name)", IsCheckable = true, IsChecked = _viewModel.ReportRedactIdentifiers };
        redactItem.Click += (_, _) => _viewModel.ReportRedactIdentifiers = redactItem.IsChecked;
        menu.Items.Add(redactItem);

        var propsItem = new MenuItem { Header = "Include all property stores (~150 keys/device)", IsCheckable = true, IsChecked = _viewModel.ReportIncludeAllProperties };
        propsItem.Click += (_, _) => _viewModel.ReportIncludeAllProperties = propsItem.IsChecked;
        menu.Items.Add(propsItem);

        menu.Items.Add(new Separator());

        var saveSnap = new MenuItem { Header = "Save setup snapshot…" };
        saveSnap.Click += async (_, _) => await SaveSetupSnapshotAsync();
        menu.Items.Add(saveSnap);

        var restoreSnap = new MenuItem { Header = "Restore setup snapshot…" };
        restoreSnap.Click += async (_, _) => await RestoreSetupSnapshotAsync();
        menu.Items.Add(restoreSnap);

        var diffCurrent = new MenuItem { Header = "Diff snapshot vs. current setup…" };
        diffCurrent.Click += async (_, _) => await DiffSnapshotWithCurrentAsync();
        menu.Items.Add(diffCurrent);

        var diffTwo = new MenuItem { Header = "Diff two snapshots…" };
        diffTwo.Click += async (_, _) => await DiffTwoSnapshotsAsync();
        menu.Items.Add(diffTwo);

        menu.IsOpen = true;
    }

    private async Task SaveSetupSnapshotAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save audio setup snapshot",
            FileName = $"audio-snapshot-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = "Audio snapshot JSON (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var snapshot = await _viewModel.CaptureSetupSnapshotAsync();
            await File.WriteAllTextAsync(dialog.FileName, AudioSnapshotService.ToJson(snapshot), new System.Text.UTF8Encoding(false));
            _viewModel.ShowStatus($"Saved setup snapshot ({snapshot.Devices.Count} endpoints) to {dialog.FileName}.");
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't save setup snapshot: {ex.Message}");
        }
    }

    private async Task RestoreSetupSnapshotAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose setup snapshot to restore",
            Filter = "Audio snapshot JSON (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            string json = await File.ReadAllTextAsync(dialog.FileName);
            var snapshot = AudioSnapshotService.FromJson(json)
                ?? throw new InvalidDataException("Invalid snapshot file.");
            var confirm = MessageBox.Show(
                this,
                $"Restore audio setup from \"{Path.GetFileName(dialog.FileName)}\" ({snapshot.CapturedAt:yyyy-MM-dd HH:mm})?\n\nThis will update default devices, volumes/mute, endpoint formats, enhancements, and communications ducking for active devices.",
                "Restore setup snapshot",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            var summary = await _viewModel.RestoreSetupSnapshotAsync(snapshot);
            if (summary.Notes.Count > 0)
            {
                ShowTextDialog("Snapshot Restore Details", $"Applied: {summary.Applied}\nSkipped: {summary.Skipped}\n\n" + string.Join("\n", summary.Notes));
            }
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't restore snapshot: {ex.Message}");
        }
    }

    private async Task DiffSnapshotWithCurrentAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select baseline snapshot to compare against current setup",
            Filter = "Audio snapshot JSON (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var before = AudioSnapshotService.FromJson(await File.ReadAllTextAsync(dialog.FileName))
                ?? throw new InvalidDataException("Invalid snapshot file.");
            var after = await _viewModel.CaptureSetupSnapshotAsync();
            string text = AudioSnapshotService.FormatDiff(Path.GetFileName(dialog.FileName), before, "Current setup", after);
            ShowTextDialog("Audio Setup Diff", text);
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't diff snapshot: {ex.Message}");
        }
    }

    private async Task DiffTwoSnapshotsAsync()
    {
        var firstDlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select BEFORE snapshot (e.g. working)",
            Filter = "Audio snapshot JSON (*.json)|*.json",
        };
        if (firstDlg.ShowDialog(this) != true) return;

        var secondDlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select AFTER snapshot (e.g. broken)",
            Filter = "Audio snapshot JSON (*.json)|*.json",
        };
        if (secondDlg.ShowDialog(this) != true) return;

        try
        {
            var before = AudioSnapshotService.FromJson(await File.ReadAllTextAsync(firstDlg.FileName))
                ?? throw new InvalidDataException("Invalid first snapshot file.");
            var after = AudioSnapshotService.FromJson(await File.ReadAllTextAsync(secondDlg.FileName))
                ?? throw new InvalidDataException("Invalid second snapshot file.");
            string text = AudioSnapshotService.FormatDiff(Path.GetFileName(firstDlg.FileName), before, Path.GetFileName(secondDlg.FileName), after);
            ShowTextDialog("Audio Setup Snapshot Diff", text);
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't diff snapshots: {ex.Message}");
        }
    }

    private void ShowTextDialog(string title, string text)
    {
        var dlg = new Window
        {
            Title = title,
            Owner = this,
            Width = 620,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("SurfaceBase"),
            Foreground = (Brush)FindResource("TextPrimary"),
        };
        var root = new DockPanel { Margin = new Thickness(12) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var copyBtn = new Button { Content = "Copy", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        copyBtn.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); _viewModel.ShowStatus($"Copied {title.ToLowerInvariant()} to clipboard."); }
            catch (Exception ex) { _viewModel.ShowStatus($"Couldn't copy: {ex.Message}"); }
        };
        var closeBtn = new Button { Content = "Close", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
        closeBtn.Click += (_, _) => dlg.Close();
        footer.Children.Add(copyBtn);
        footer.Children.Add(closeBtn);
        root.Children.Add(footer);

        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Background = (Brush)FindResource("SurfacePanel"),
            Foreground = (Brush)FindResource("TextPrimary"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            Padding = new Thickness(8),
        };
        root.Children.Add(box);
        dlg.Content = root;
        dlg.ShowDialog();
    }

    private async Task SaveDiagnosticReportAsync(bool isJson)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = isJson ? "Save diagnostic report (JSON)" : "Save diagnostic report (Markdown)",
            FileName = $"audio-report-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = isJson ? "JSON (*.json)|*.json" : "Markdown (*.md)|*.md",
            DefaultExt = isJson ? ".json" : ".md",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        var report = await _viewModel.CollectDiagnosticReportAsync();
        if (report is null) return;
        try
        {
            string content = isJson ? DiagnosticReportWriter.ToJson(report) : DiagnosticReportWriter.ToMarkdown(report);
            await File.WriteAllTextAsync(dialog.FileName, content, new System.Text.UTF8Encoding(false));
            _viewModel.ShowStatus($"Saved diagnostic report ({report.Devices.Count} endpoints) to {dialog.FileName}.");
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't save diagnostic report: {ex.Message}");
        }
    }

    private void WindowsShortcutsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        void AddItem(string header, WindowsSettingTarget target, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => _viewModel.OpenWindowsSetting(target);
            menu.Items.Add(item);
        }

        string cplTab = _viewModel.SelectedDevice?.IsOutput == false ? "Recording" : "Playback";
        AddItem($"Sound control panel ({cplTab}) — mmsys.cpl", WindowsSettingTarget.SoundControlPanel);
        AddItem("Windows Sound settings", WindowsSettingTarget.SoundSettings);
        AddItem("Microphone privacy settings", WindowsSettingTarget.MicrophonePrivacy);
        AddItem("Camera privacy settings", WindowsSettingTarget.CameraPrivacy);
        var historyItem = new MenuItem { Header = "Mic & camera access history…" };
        historyItem.Click += (_, _) => OpenPrivacyHistory();
        menu.Items.Add(historyItem);
        AddItem("Bluetooth & devices", WindowsSettingTarget.BluetoothSettings);
        menu.Items.Add(new Separator());
        AddItem("Device Manager", WindowsSettingTarget.DeviceManager);
        AddItem("Selected device properties (Device Manager)", WindowsSettingTarget.SelectedDeviceProperties,
            enabled: _viewModel.SelectedDevice is not null);

        menu.IsOpen = true;
    }

    private void PrivacyHistoryButton_Click(object? sender, EventArgs e) => OpenPrivacyHistory();

    private void OpenPrivacyHistory()
    {
        var dialog = new PrivacyHistoryWindow(msg => _viewModel.ShowStatus(msg)) { Owner = this };
        dialog.ShowDialog();
    }

    // The elevated copy is already starting when this one closes (closing first would lose the app if the user
    // said no to the UAC prompt). Closing runs OnClosed, which stops tests and streams and saves the event log.
    private async void RestartAsAdminButton_Click(object sender, RoutedEventArgs e)
    {
        if (await _viewModel.RestartAsAdminAsync())
        {
            _exitRequested = true;
            Application.Current.Shutdown();
        }
    }
}
