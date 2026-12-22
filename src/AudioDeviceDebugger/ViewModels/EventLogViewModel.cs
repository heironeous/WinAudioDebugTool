using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>
/// The event timeline: an in-memory ring buffer (newest first) of device, default, volume and test events, with
/// per-category filters. UI-thread only — callers marshal notifications onto the dispatcher first.
/// </summary>
public sealed class EventLogViewModel : INotifyPropertyChanged
{
    public const int Capacity = 5000;

    // How far back from the newest entry a coalescing target is searched for (bursts are always near the top).
    private const int MergeSearchDepth = 200;

    // All merge windows are at most 1 s; drop stale keys once _mergeTargets grows past PruneThreshold so long
    // sessions (especially with property logging enabled) don't accumulate keys indefinitely.
    internal const int MergeTargetPruneThreshold = 256;
    private static readonly TimeSpan MergeTargetMaxAge = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, AudioEvent> _mergeTargets = new();

    internal int MergeTargetCount => _mergeTargets.Count;

    // Entries not yet handed to the log file, oldest first. Merging replaces an entry here too, so each one is
    // written once, in its final form. Clear() empties the panel only; the file is the full record.
    private readonly List<AudioEvent> _unsaved = new();

    // Live events backed up while browsing saved daily log files so background recording continues uninterrupted.
    private List<AudioEvent>? _liveBackup;
    private string? _historyLabel;
    private readonly List<AudioEvent> _pausedBuffer = new();
    private bool _isPaused;
    private string _searchText = "";

    public EventLogViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Events);
        View.Filter = item => item is AudioEvent e && IsShown(e);
    }

    /// <summary>True while displaying a saved historical log file instead of the live session timeline.</summary>
    public bool IsViewingHistory => _liveBackup is not null;

    public string? HistoryBannerText => _historyLabel is null ? null : $"Viewing saved log: {_historyLabel}";

    /// <summary>All recorded events, newest first.</summary>
    public ObservableCollection<AudioEvent> Events { get; } = new();

    /// <summary>Raised on the UI thread whenever a new event is recorded (even while the table is paused or viewing history).</summary>
    public event EventHandler<AudioEvent>? EventRecorded;

    /// <summary>The filtered view the panel binds to.</summary>
    public ICollectionView View { get; }

    private bool _showDevices = true;
    public bool ShowDevices { get => _showDevices; set { if (SetField(ref _showDevices, value)) ApplyFilter(); } }

    private bool _showDefaults = true;
    public bool ShowDefaults { get => _showDefaults; set { if (SetField(ref _showDefaults, value)) ApplyFilter(); } }

    private bool _showVolume = true;
    public bool ShowVolume { get => _showVolume; set { if (SetField(ref _showVolume, value)) ApplyFilter(); } }

    private bool _showTests = true;
    public bool ShowTests { get => _showTests; set { if (SetField(ref _showTests, value)) ApplyFilter(); } }

    private bool _showApps = true;
    public bool ShowApps { get => _showApps; set { if (SetField(ref _showApps, value)) ApplyFilter(); } }

    private volatile bool _recordPropertyChanges;

    /// <summary>Property-store changes are very chatty, so they're only <em>recorded</em> while this is on (off by
    /// default) — otherwise they would push everything else out of the buffer. Read from notification threads.</summary>
    public bool RecordPropertyChanges
    {
        get => _recordPropertyChanges;
        set
        {
            if (_recordPropertyChanges == value) return;
            _recordPropertyChanges = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    private bool _selectedDeviceOnly = true;
    public bool SelectedDeviceOnly { get => _selectedDeviceOnly; set { if (SetField(ref _selectedDeviceOnly, value)) ApplyFilter(); } }

    public string SearchText
    {
        get => _searchText;
        set
        {
            string normalized = value ?? "";
            if (SetField(ref _searchText, normalized)) ApplyFilter();
        }
    }

    /// <summary>When true, new live events are buffered instead of scrolling the visible table; unpausing flushes them.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (!SetField(ref _isPaused, value)) return;
            OnPropertyChanged(nameof(PauseButtonText));
            if (!value && _pausedBuffer.Count > 0)
            {
                if (_liveBackup is not null)
                {
                    foreach (var ev in _pausedBuffer) _liveBackup.Insert(0, ev);
                    while (_liveBackup.Count > Capacity) _liveBackup.RemoveAt(_liveBackup.Count - 1);
                }
                else
                {
                    foreach (var ev in _pausedBuffer) Events.Insert(0, ev);
                    while (Events.Count > Capacity) Events.RemoveAt(Events.Count - 1);
                }
                _pausedBuffer.Clear();
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public string PauseButtonText => _isPaused
        ? (_pausedBuffer.Count > 0 ? $"Resume ({_pausedBuffer.Count})" : "Resume")
        : "Pause";

    private string? _selectedDeviceId;

    /// <summary>Kept in sync with the device list selection, for <see cref="SelectedDeviceOnly"/>.</summary>
    public string? SelectedDeviceId
    {
        get => _selectedDeviceId;
        set
        {
            if (_selectedDeviceId == value) return;
            _selectedDeviceId = value;
            if (_selectedDeviceOnly) ApplyFilter();
        }
    }

    /// <summary>e.g. "12 of 40" when filtered, "40" otherwise.</summary>
    public string CountText
    {
        get
        {
            int shown = ShownCount;
            return shown == Events.Count ? $"{Events.Count}" : $"{shown} of {Events.Count}";
        }
    }

    private int ShownCount => Events.Count(IsShown);

    /// <summary>
    /// Removes and returns the entries to write to the log file, oldest first. With <paramref name="settledBefore"/>:
    /// only the leading entries whose last merge is older than that time (a later burst can't change them any more,
    /// and stopping at the first unsettled one keeps the file in order). Without it: all of them.
    /// </summary>
    public IReadOnlyList<AudioEvent> TakeUnsaved(DateTimeOffset? settledBefore)
    {
        int count = settledBefore is { } cutoff
            ? _unsaved.TakeWhile(e => e.LastTimestamp < cutoff).Count()
            : _unsaved.Count;
        var taken = _unsaved.GetRange(0, count);
        _unsaved.RemoveRange(0, count);
        return taken;
    }

    /// <summary>The events currently shown, oldest first (for copy / export).</summary>
    public IReadOnlyList<AudioEvent> ShownEventsOldestFirst() => Events.Where(IsShown).Reverse().ToList();

    public void Add(AudioEvent entry)
    {
        if (entry.LastTimestamp == default)
        {
            entry = entry with { LastTimestamp = entry.Timestamp };
        }
        _unsaved.Add(entry);
        EventRecorded?.Invoke(this, entry);
        if (_isPaused)
        {
            _pausedBuffer.Add(entry);
            while (_pausedBuffer.Count > Capacity) _pausedBuffer.RemoveAt(0);
            OnPropertyChanged(nameof(PauseButtonText));
            return;
        }
        if (_liveBackup is not null)
        {
            _liveBackup.Insert(0, entry);
            while (_liveBackup.Count > Capacity) _liveBackup.RemoveAt(_liveBackup.Count - 1);
            return;
        }
        Events.Insert(0, entry);
        while (Events.Count > Capacity)
        {
            Events.RemoveAt(Events.Count - 1);
        }
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>
    /// Adds <paramref name="entry"/>, or — if the last entry added under <paramref name="key"/> is recent (its
    /// <see cref="AudioEvent.LastTimestamp"/> within <paramref name="window"/>) and still near the top — replaces that
    /// entry with <c>merge(existing, entry)</c>. Collapses bursts such as a volume drag into a single line.
    /// </summary>
    public void AddOrMerge(AudioEvent entry, string key, TimeSpan window, Func<AudioEvent, AudioEvent, AudioEvent> merge)
    {
        if (_mergeTargets.TryGetValue(key, out var existing) && entry.Timestamp - existing.LastTimestamp <= window)
        {
            if (_isPaused)
            {
                int pausedIndex = IndexOfRecentPaused(existing);
                if (pausedIndex >= 0)
                {
                    var merged = merge(existing, entry) with
                    {
                        LastTimestamp = entry.Timestamp,
                        Count = existing.Count + entry.Count,
                    };
                    _pausedBuffer[pausedIndex] = merged;
                    _mergeTargets[key] = merged;
                    int unsavedIndex = _unsaved.FindIndex(e => ReferenceEquals(e, existing));
                    if (unsavedIndex >= 0) _unsaved[unsavedIndex] = merged;
                    else _unsaved.Add(merged);
                    return;
                }
            }
            else
            {
                int index = IndexOfRecent(existing);
                if (index >= 0)
                {
                    var merged = merge(existing, entry) with
                    {
                        LastTimestamp = entry.Timestamp,
                        Count = existing.Count + entry.Count,
                    };
                    if (_liveBackup is not null) _liveBackup[index] = merged;
                    else Events[index] = merged;
                    _mergeTargets[key] = merged;
                    // AudioEvent is a record (value equality), so find the entry by reference.
                    int unsavedIndex = _unsaved.FindIndex(e => ReferenceEquals(e, existing));
                    if (unsavedIndex >= 0) _unsaved[unsavedIndex] = merged;
                    else _unsaved.Add(merged); // already written (a very late notification): write the update too
                    return;
                }
            }
        }

        if (entry.LastTimestamp == default)
        {
            entry = entry with { LastTimestamp = entry.Timestamp };
        }
        Add(entry);
        _mergeTargets[key] = entry;
        if (_mergeTargets.Count > MergeTargetPruneThreshold)
        {
            PruneMergeTargets(entry.Timestamp - MergeTargetMaxAge);
        }
    }

    /// <summary>Switches the Events panel to display persisted historical entries without losing live events.</summary>
    public void ShowHistory(IReadOnlyList<AudioEvent> historicalNewestFirst, string label)
    {
        _liveBackup ??= Events.ToList();
        _historyLabel = label;
        Events.Clear();
        foreach (var e in historicalNewestFirst)
        {
            Events.Add(e);
        }
        OnPropertyChanged(nameof(IsViewingHistory));
        OnPropertyChanged(nameof(HistoryBannerText));
        ApplyFilter();
    }

    /// <summary>Returns the Events panel from a saved historical log back to the live session timeline.</summary>
    public void ExitHistoryMode()
    {
        if (_liveBackup is null) return;
        var live = _liveBackup;
        _liveBackup = null;
        _historyLabel = null;
        Events.Clear();
        foreach (var e in live)
        {
            Events.Add(e);
        }
        OnPropertyChanged(nameof(IsViewingHistory));
        OnPropertyChanged(nameof(HistoryBannerText));
        ApplyFilter();
    }

    private void PruneMergeTargets(DateTimeOffset cutoff)
    {
        List<string>? stale = null;
        foreach (var (k, target) in _mergeTargets)
        {
            if (target.LastTimestamp < cutoff)
            {
                (stale ??= new List<string>()).Add(k);
            }
        }
        if (stale is null) return;
        foreach (var k in stale) _mergeTargets.Remove(k);
    }

    /// <summary>Merges external events (e.g. correlated Windows System log entries) chronologically into the visible
    /// timeline without queuing them to the daily audio log file or duplicating identical entries.</summary>
    public int MergeExternalEvents(IReadOnlyList<AudioEvent> externalEvents)
    {
        if (externalEvents.Count == 0) return 0;
        var existingKeys = new HashSet<(DateTimeOffset, AudioEventKind, string)>(
            Events.Select(e => (e.Timestamp, e.Kind, e.Detail)));
        int added = 0;
        var merged = Events.ToList();
        foreach (var e in externalEvents)
        {
            if (existingKeys.Add((e.Timestamp, e.Kind, e.Detail)))
            {
                merged.Add(e);
                added++;
            }
        }
        if (added == 0) return 0;

        merged.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        Events.Clear();
        foreach (var item in merged.Take(Capacity))
        {
            Events.Add(item);
        }
        ApplyFilter();
        return added;
    }

    public void Clear()
    {
        if (_liveBackup is not null)
        {
            ExitHistoryMode();
            return;
        }
        Events.Clear();
        _pausedBuffer.Clear();
        _mergeTargets.Clear();
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(PauseButtonText));
    }

    private int IndexOfRecentPaused(AudioEvent target)
    {
        int start = Math.Max(0, _pausedBuffer.Count - MergeSearchDepth);
        for (int i = _pausedBuffer.Count - 1; i >= start; i--)
        {
            if (ReferenceEquals(_pausedBuffer[i], target)) return i;
        }
        return -1;
    }

    private int IndexOfRecent(AudioEvent target)
    {
        if (_liveBackup is not null)
        {
            int backupDepth = Math.Min(_liveBackup.Count, MergeSearchDepth);
            for (int i = 0; i < backupDepth; i++)
            {
                if (ReferenceEquals(_liveBackup[i], target)) return i;
            }
            return -1;
        }
        int depth = Math.Min(Events.Count, MergeSearchDepth);
        for (int i = 0; i < depth; i++)
        {
            if (ReferenceEquals(Events[i], target)) return i;
        }
        return -1;
    }

    private bool IsShown(AudioEvent e)
    {
        bool categoryShown = e.Category switch
        {
            AudioEventCategory.Devices => _showDevices,
            AudioEventCategory.Defaults => _showDefaults,
            AudioEventCategory.Volume => _showVolume,
            AudioEventCategory.Tests => _showTests,
            AudioEventCategory.Apps => _showApps,
            AudioEventCategory.Properties => _recordPropertyChanges,
            _ => true,
        };
        if (!categoryShown) return false;
        // "Selected device only" keeps device-less entries (start, errors) — they're context for everything.
        if (_selectedDeviceOnly && e.DeviceId is not null
            && !string.Equals(e.DeviceId, _selectedDeviceId, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            string q = _searchText.Trim();
            bool hit = (e.DeviceName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || e.Detail.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.KindText.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.SourceText.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    private void ApplyFilter()
    {
        View.Refresh();
        OnPropertyChanged(nameof(CountText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
