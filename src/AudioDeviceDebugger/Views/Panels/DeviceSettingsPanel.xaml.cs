using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class DeviceSettingsPanel : UserControl
{
    public DeviceSettingsPanel()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void MicMonitorOutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { } vm) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        var defItem = new MenuItem { Header = "Windows default output", IsChecked = vm.EffectiveMicMonitorOutputDeviceId is null };
        defItem.Click += (_, _) => vm.MicMonitorOutputDeviceId = null;
        menu.Items.Add(defItem);

        var outputs = vm.ActiveOutputDevices;
        if (outputs.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var output in outputs)
            {
                var captured = output;
                bool isCurrent = string.Equals(vm.EffectiveMicMonitorOutputDeviceId, captured.Id, StringComparison.OrdinalIgnoreCase);
                var item = new MenuItem { Header = captured.FriendlyName, IsChecked = isCurrent };
                item.Click += (_, _) => vm.MicMonitorOutputDeviceId = captured.Id;
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    private void FormatButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel?.SelectedEndpointSettings is not { } settings) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var format in settings.Formats)
        {
            bool current = format.SameChoiceAs(settings.CurrentFormat);
            var item = new MenuItem { Header = format.Label, IsChecked = current };
            if (!current) item.Click += (_, _) => settings.SelectedFormat = format;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void TestExclusiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { SelectedEndpointSettings: { IsOutput: true } settings } vm) return;

        if (vm.IsSelectedDeviceTesting && vm.SelectedDevice is { } selected)
        {
            _ = vm.ToggleTestAsync(selected);
            return;
        }

        var formats = settings.Formats.Count > 0
            ? settings.Formats
            : settings.CurrentFormat is { } cur ? new[] { cur } : Array.Empty<EndpointFormat>();
        if (formats.Count == 0) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var format in formats)
        {
            var captured = format;
            bool isCurrent = captured.SameChoiceAs(settings.CurrentFormat);
            var item = new MenuItem { Header = isCurrent ? $"{captured.Label} (current)" : captured.Label, IsChecked = isCurrent };
            item.Click += (_, _) => _ = vm.TestExclusiveModeAsync(captured);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
