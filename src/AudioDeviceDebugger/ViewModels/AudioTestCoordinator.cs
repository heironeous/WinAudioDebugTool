using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>
/// Manages active audio test sessions and bounded in-memory <see cref="RecordedTake"/> storage (per device and
/// <see cref="CaptureMode"/>), plus per-device channel-strip mode selection and capture errors.
/// </summary>
public sealed class AudioTestCoordinator
{
    public const int MaxTakeDevices = 4;

    private readonly Dictionary<string, AudioTestSession> _activeTests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<CaptureMode, RecordedTake>> _takes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _takeOrder = new();
    private readonly Dictionary<string, CaptureMode> _stripMode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<CaptureMode, string>> _takeErrors = new(StringComparer.OrdinalIgnoreCase);

    public bool HasActiveTests => _activeTests.Count > 0;

    public bool IsTesting(string deviceId) => _activeTests.ContainsKey(deviceId);

    public bool TryGetActiveSession(string deviceId, out AudioTestSession? session) =>
        _activeTests.TryGetValue(deviceId, out session);

    public void RegisterActive(string deviceId, AudioTestSession session) =>
        _activeTests[deviceId] = session;

    public void UnregisterActive(string deviceId) =>
        _activeTests.Remove(deviceId);

    public bool StopAll()
    {
        if (_activeTests.Count == 0) return false;
        foreach (var session in _activeTests.Values.ToList())
        {
            session.Stop();
        }
        return true;
    }

    public bool HasTakes(string deviceId) =>
        (_takes.TryGetValue(deviceId, out var byMode) && byMode.Count > 0)
        || (_takeErrors.TryGetValue(deviceId, out var errs) && errs.Count > 0);

    public IReadOnlyDictionary<CaptureMode, RecordedTake>? GetTakes(string deviceId) =>
        _takes.TryGetValue(deviceId, out var byMode) ? byMode : null;

    public IReadOnlyDictionary<CaptureMode, string>? GetErrors(string deviceId) =>
        _takeErrors.TryGetValue(deviceId, out var errs) ? errs : null;

    public CaptureMode? GetStripMode(string deviceId) =>
        _stripMode.TryGetValue(deviceId, out var mode) ? mode : null;

    public void SetStripMode(string deviceId, CaptureMode mode) =>
        _stripMode[deviceId] = mode;

    public RecordedTake? GetStripTake(string deviceId) =>
        _takes.TryGetValue(deviceId, out var byMode)
        && _stripMode.TryGetValue(deviceId, out var mode)
        && byMode.TryGetValue(mode, out var take)
            ? take
            : null;

    public void StoreTake(string deviceId, RecordedTake take, string? selectedDeviceId)
    {
        if (!_takes.TryGetValue(deviceId, out var byMode))
        {
            _takes[deviceId] = byMode = new Dictionary<CaptureMode, RecordedTake>();
        }
        byMode[take.Mode] = take;
        if (_takeErrors.TryGetValue(deviceId, out var errors))
        {
            errors.Remove(take.Mode);
        }
        TouchTakeDevice(deviceId, selectedDeviceId);
    }

    public void SetModeErrors(string deviceId, IReadOnlyDictionary<CaptureMode, string> errors)
    {
        if (errors.Count == 0)
            _takeErrors.Remove(deviceId);
        else
            _takeErrors[deviceId] = new Dictionary<CaptureMode, string>(errors);
    }

    public bool ClearTakes(string deviceId)
    {
        if (_activeTests.ContainsKey(deviceId)) return false;
        bool removed = _takes.Remove(deviceId) | _takeErrors.Remove(deviceId);
        _stripMode.Remove(deviceId);
        _takeOrder.Remove(deviceId);
        return removed;
    }

    private void TouchTakeDevice(string deviceId, string? selectedDeviceId)
    {
        _takeOrder.Remove(deviceId);
        _takeOrder.Add(deviceId);
        while (_takes.Count > MaxTakeDevices)
        {
            string? victim = _takeOrder.FirstOrDefault(id =>
                !string.Equals(id, deviceId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(id, selectedDeviceId, StringComparison.OrdinalIgnoreCase)
                && !_activeTests.ContainsKey(id));
            if (victim is null) break;
            _takeOrder.Remove(victim);
            _takes.Remove(victim);
            _takeErrors.Remove(victim);
            _stripMode.Remove(victim);
        }
    }
}
