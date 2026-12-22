using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>ViewModel for the Properties side panel: search, known-keys-only filter, count summary, and clipboard copy formatting.</summary>
public sealed class PropertiesPanelViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<PropertyEntry>? _allProperties;
    private string _searchText = "";
    private bool _knownKeysOnly;

    public IReadOnlyList<PropertyEntry>? AllProperties
    {
        get => _allProperties;
        set
        {
            if (SetField(ref _allProperties, value))
            {
                OnPropertyChanged(nameof(FilteredProperties));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            string next = value ?? "";
            if (SetField(ref _searchText, next))
            {
                OnPropertyChanged(nameof(FilteredProperties));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public bool KnownKeysOnly
    {
        get => _knownKeysOnly;
        set
        {
            if (SetField(ref _knownKeysOnly, value))
            {
                OnPropertyChanged(nameof(FilteredProperties));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public IReadOnlyList<PropertyEntry>? FilteredProperties =>
        Filter(_allProperties, _searchText, _knownKeysOnly);

    public string CountText
    {
        get
        {
            if (_allProperties is null) return "";
            int shown = FilteredProperties?.Count ?? 0;
            return shown == _allProperties.Count
                ? $"{shown} keys"
                : $"{shown} of {_allProperties.Count} keys";
        }
    }

    public static IReadOnlyList<PropertyEntry>? Filter(IReadOnlyList<PropertyEntry>? source, string? search, bool knownOnly)
    {
        if (source is null) return null;
        string? q = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (!knownOnly && q is null) return source;
        return source.Where(p =>
            (!knownOnly || p.IsKnown)
            && (q is null
                || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Value.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.RawKey.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (p.KeyLabel?.Contains(q, StringComparison.OrdinalIgnoreCase) == true))).ToList();
    }

    public string FormatShownForCopy()
    {
        var list = FilteredProperties;
        if (list is null || list.Count == 0) return "";
        return string.Join(Environment.NewLine, list.Select(p =>
        {
            string keyColumn = string.IsNullOrEmpty(p.KeyLabel) ? p.RawKey : $"{p.KeyLabel} {p.RawKey}";
            return $"{p.Name}\t{p.Value}\t{keyColumn}";
        }));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
