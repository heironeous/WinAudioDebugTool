using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class EventsPanel : UserControl
{
    public EventsPanel()
    {
        InitializeComponent();
    }

    public TextBox SearchBox => EventSearchBox;
    public DataGrid Grid => EventsGrid;

    public event EventHandler<string>? DeviceActivated;
    public event EventHandler? ReliabilityStatsRequested;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void EventsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EventsGrid.SelectedItem is AudioEvent ev && !string.IsNullOrWhiteSpace(ev.DeviceId))
        {
            DeviceActivated?.Invoke(this, ev.DeviceId);
        }
    }

    private void ReliabilityStatsButton_Click(object sender, RoutedEventArgs e) =>
        ReliabilityStatsRequested?.Invoke(this, EventArgs.Empty);

    private void CopyEventsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var events = vm.EventLog.ShownEventsOldestFirst();
        if (events.Count == 0)
        {
            vm.ShowStatus("No events to copy.");
            return;
        }
        try
        {
            Clipboard.SetText(EventLogExporter.ToText(events, EventLogFormat.PlainText));
            vm.ShowStatus($"Copied {events.Count} event(s) to the clipboard.");
        }
        catch (Exception ex)
        {
            vm.ShowStatus($"Couldn't copy the events: {ex.Message}");
        }
    }

    private void ExportEventsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var events = vm.EventLog.ShownEventsOldestFirst();
        if (events.Count == 0)
        {
            vm.ShowStatus("No events to export.");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export events",
            FileName = $"audio-events-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = "CSV (*.csv)|*.csv|Markdown (*.md)|*.md|JSON Lines (*.jsonl)|*.jsonl",
            DefaultExt = ".csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            using var writer = new StreamWriter(dialog.FileName, append: false, new System.Text.UTF8Encoding(false));
            EventLogExporter.Write(events, EventLogExporter.FormatFromExtension(dialog.FileName), writer);
            vm.ShowStatus($"Exported {events.Count} event(s) to {dialog.FileName}.");
        }
        catch (Exception ex)
        {
            vm.ShowStatus($"Couldn't export the events: {ex.Message}");
        }
    }

    private void SystemLogsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { } vm) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void AddRange(string header, TimeSpan lookback)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => _ = vm.PullSystemLogsAsync(lookback);
            menu.Items.Add(item);
        }
        AddRange("Pull last 1 hour (Bluetooth, USB, Power)", TimeSpan.FromHours(1));
        AddRange("Pull last 6 hours", TimeSpan.FromHours(6));
        AddRange("Pull last 24 hours", TimeSpan.FromHours(24));
        menu.IsOpen = true;
    }

    private void EventHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { } vm) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        var liveItem = new MenuItem { Header = "Live (current session)", IsChecked = !vm.EventLog.IsViewingHistory };
        liveItem.Click += (_, _) => vm.EventLog.ExitHistoryMode();
        menu.Items.Add(liveItem);

        var days = vm.ListSavedLogDays();
        if (days.Count == 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "(No saved daily logs yet)", IsEnabled = false });
        }
        else
        {
            menu.Items.Add(new Separator());
            var allDays = new MenuItem { Header = $"All saved days ({days.Count})" };
            allDays.Click += (_, _) => _ = vm.LoadAllSavedLogDaysAsync();
            menu.Items.Add(allDays);
            menu.Items.Add(new Separator());
            foreach (var day in days)
            {
                var captured = day;
                string label = captured == DateOnly.FromDateTime(DateTime.Today)
                    ? $"{captured:yyyy-MM-dd} (Today)"
                    : $"{captured:yyyy-MM-dd} ({captured:ddd})";
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => _ = vm.LoadSavedLogDayAsync(captured);
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }
}
