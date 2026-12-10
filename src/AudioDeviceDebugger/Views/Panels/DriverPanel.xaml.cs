using System.Windows;
using System.Windows.Controls;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class DriverPanel : UserControl
{
    public DriverPanel()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void CopyInventoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedDeviceInventory is not { } inventory) return;
        try
        {
            Clipboard.SetText(inventory.ToText());
            ViewModel.ShowStatus($"Copied the driver details of \"{inventory.EndpointName}\" to the clipboard.");
        }
        catch (Exception ex)
        {
            ViewModel.ShowStatus($"Couldn't copy the driver details: {ex.Message}");
        }
    }

    private void RemoveGhostButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedDevice: { } row } vm) return;
        var confirm = MessageBox.Show(
            Window.GetWindow(this),
            $"Remove disconnected ghost endpoint \"{row.Device.FriendlyName}\" from Windows?\n\nWindows will recreate it automatically if you plug the device in again.",
            "Remove ghost endpoint",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        _ = vm.RemoveSelectedGhostEndpointAsync();
    }
}
