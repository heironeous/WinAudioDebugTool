using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class RecordingsPanel : UserControl
{
    public RecordingsPanel()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void RecordingDurationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { } vm) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (int seconds in MainViewModel.RecordingDurationOptions)
        {
            int captured = seconds;
            var item = new MenuItem
            {
                Header = MainViewModel.FormatRecordingDuration(captured),
                IsChecked = vm.RecordingDurationSeconds == captured,
            };
            item.Click += (_, _) => vm.RecordingDurationSeconds = captured;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void PlaybackOutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { } vm) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        var defItem = new MenuItem { Header = "Windows default output", IsChecked = vm.EffectivePlaybackOutputDeviceId is null };
        defItem.Click += (_, _) => vm.PlaybackOutputDeviceId = null;
        menu.Items.Add(defItem);

        var outputs = vm.ActiveOutputDevices;
        if (outputs.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var output in outputs)
            {
                var captured = output;
                bool isCurrent = string.Equals(vm.EffectivePlaybackOutputDeviceId, captured.Id, StringComparison.OrdinalIgnoreCase);
                var item = new MenuItem { Header = captured.FriendlyName, IsChecked = isCurrent };
                item.Click += (_, _) => vm.PlaybackOutputDeviceId = captured.Id;
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    private void TakeExportWavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TakeRowViewModel line } || line.Take is null || ViewModel is not { } vm) return;
        string deviceName = vm.SelectedDevice?.Device.FriendlyName ?? "mic";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"Export {line.Name} recording as WAV",
            Filter = "WAV audio (*.wav)|*.wav",
            DefaultExt = ".wav",
            FileName = TakeWavExporter.SuggestedFileName(deviceName, line.Mode, line.Take.RecordedAt),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            vm.ExportTakeToWav(line, dialog.FileName);
        }
    }

    private void TakesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not TakeRowViewModel line || ViewModel is not { } vm) return;
        vm.SelectStripTake(line);
        Dispatcher.BeginInvoke(() => list.SelectedItem = null);
    }
}
