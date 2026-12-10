using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class ProcessesPanel : UserControl
{
    public ProcessesPanel()
    {
        InitializeComponent();
    }

    public event EventHandler? PrivacyHistoryRequested;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void PrivacyHistoryButton_Click(object sender, RoutedEventArgs e) =>
        PrivacyHistoryRequested?.Invoke(this, EventArgs.Empty);

    private void RouteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SessionRowViewModel row } button || ViewModel is not { } vm) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var choice in vm.AppRouteChoices(row))
        {
            if (choice.EndpointId is not null && menu.Items.Count == 1) menu.Items.Add(new Separator());
            var item = new MenuItem { Header = choice.Name, IsChecked = choice.IsCurrent, IsEnabled = choice.IsAvailable };
            if (!choice.IsCurrent) item.Click += (_, _) => vm.SetAppRoute(row, choice.EndpointId);
            menu.Items.Add(item);
        }

        if (row.IsOutput && row.Info.ProcessId > 0 && ProcessLoopbackCapture.IsSupportedOnCurrentOs)
        {
            menu.Items.Add(new Separator());
            var recordApp = new MenuItem { Header = $"Record {row.AppName} only…" };
            recordApp.Click += (_, _) => _ = vm.RecordAppLoopbackAsync(row);
            menu.Items.Add(recordApp);

            var targets = vm.MirrorTargetOutputs(row.Info.DeviceId);
            if (targets.Count > 0)
            {
                var alsoPlay = new MenuItem { Header = "Also play on..." };
                foreach (var target in targets)
                {
                    var sub = new MenuItem { Header = target.FriendlyName };
                    sub.Click += (_, _) => vm.StartMirrorAppTo(row, target);
                    alsoPlay.Items.Add(sub);
                }
                menu.Items.Add(alsoPlay);
            }
        }
        menu.IsOpen = true;
    }

    private void MirrorOutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel is not { SelectedDevice: { } selected } vm) return;
        var targets = vm.MirrorTargetOutputs(selected.Device.Id);
        if (targets.Count == 0) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var target in targets)
        {
            var item = new MenuItem { Header = target.FriendlyName };
            item.Click += (_, _) => vm.StartMirrorSelectedOutputTo(target);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
