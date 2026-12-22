using System.Windows;
using System.Windows.Controls;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views.Panels;

public partial class PropertiesPanel : UserControl
{
    public PropertiesPanel()
    {
        InitializeComponent();
    }

    public TextBox SearchBox => PropertySearchBox;
    public DataGrid Grid => PropertiesGrid;

    private void CopyAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        string text = vm.FormatShownPropertiesForCopy();
        if (string.IsNullOrEmpty(text))
        {
            vm.ShowStatus("No properties to copy.");
            return;
        }
        try
        {
            Clipboard.SetText(text);
            vm.ShowStatus($"Copied {vm.FilteredDeviceProperties?.Count ?? 0} property entries to the clipboard.");
        }
        catch (Exception ex)
        {
            vm.ShowStatus($"Couldn't copy properties: {ex.Message}");
        }
    }

    private void PropertiesGrid_CopyingRowClipboardContent(object sender, DataGridRowClipboardEventArgs e)
    {
        if (e.Item is not PropertyEntry prop) return;
        e.ClipboardRowContent.Clear();
        e.ClipboardRowContent.Add(new DataGridClipboardCellContent(e.Item, PropertiesGrid.Columns[0], prop.Name));
        e.ClipboardRowContent.Add(new DataGridClipboardCellContent(e.Item, PropertiesGrid.Columns[1], prop.Value));
        string keyColumn = string.IsNullOrEmpty(prop.KeyLabel) ? prop.RawKey : $"{prop.KeyLabel} {prop.RawKey}";
        e.ClipboardRowContent.Add(new DataGridClipboardCellContent(e.Item, PropertiesGrid.Columns[2], keyColumn));
    }
}
