using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>
/// Coordinates automatic Bluetooth microphone priming on connect: waits for the Bluetooth audio link to settle,
/// opens a throwaway capture stream via <see cref="IAudioTestService.PrimeMicAsync"/>, warns if another app already
/// grabbed the stream, and notifies callers to release/restore the live meter stream around priming.
/// </summary>
public sealed class MicPrimingController
{
    private readonly IMicPrimingPreferences _preferences;
    private readonly IAudioTestService _testService;
    private readonly Func<string, DeviceInfo?> _getDevice;
    private readonly Func<string, bool> _isDeviceTesting;
    private readonly Func<string, IReadOnlyList<AudioSessionInfo>> _getSessions;
    private readonly Action _onPrimingStateChanged;
    private readonly Action<string, AudioEventKind, AudioEventSource, string> _logEvent;
    private readonly Action<string> _setStatus;
    private readonly HashSet<string> _primingMics = new(StringComparer.OrdinalIgnoreCase);

    public MicPrimingController(
        IMicPrimingPreferences preferences,
        IAudioTestService testService,
        Func<string, DeviceInfo?> getDevice,
        Func<string, bool> isDeviceTesting,
        Func<string, IReadOnlyList<AudioSessionInfo>> getSessions,
        Action onPrimingStateChanged,
        Action<string, AudioEventKind, AudioEventSource, string> logEvent,
        Action<string> setStatus,
        TimeSpan? settleDelay = null,
        TimeSpan? primeDuration = null,
        TimeSpan? releaseDelay = null)
    {
        _preferences = preferences;
        _testService = testService;
        _getDevice = getDevice;
        _isDeviceTesting = isDeviceTesting;
        _getSessions = getSessions;
        _onPrimingStateChanged = onPrimingStateChanged;
        _logEvent = logEvent;
        _setStatus = setStatus;
        SettleDelay = settleDelay ?? TimeSpan.FromMilliseconds(500);
        PrimeDuration = primeDuration ?? TimeSpan.FromSeconds(2);
        ReleaseDelay = releaseDelay ?? TimeSpan.FromMilliseconds(300);
    }

    public TimeSpan SettleDelay { get; }
    public TimeSpan PrimeDuration { get; }
    public TimeSpan ReleaseDelay { get; }

    public bool IsPriming(string deviceId) => _primingMics.Contains(deviceId);

    public bool IsEnabled(string deviceId)
    {
        try { return _preferences.IsEnabled(deviceId); }
        catch { return false; }
    }

    public void SetEnabled(DeviceInfo device, bool enabled)
    {
        _preferences.SetEnabled(device.Id, enabled);
        _logEvent(device.Id, AudioEventKind.SettingRequested, AudioEventSource.ThisApp,
            $"Prime mic on connect: {(enabled ? "on" : "off")}");
        _setStatus(enabled
            ? $"\"{device.FriendlyName}\" will be primed each time it connects (while this app is running)."
            : $"\"{device.FriendlyName}\" won't be primed any more.");
    }

    /// <summary>Runs the settle → prime → release sequence when a Bluetooth mic transitions to Active.</summary>
    public async Task PrimeAfterConnectAsync(string deviceId, CancellationToken cancellationToken)
    {
        if (!IsEnabled(deviceId) || !_primingMics.Add(deviceId)) return;

        try
        {
            if (SettleDelay > TimeSpan.Zero)
                await Task.Delay(SettleDelay, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;

            var info = _getDevice(deviceId);
            if (info is null || info.State != DeviceConnectionState.Active)
            {
                _logEvent(deviceId, AudioEventKind.MicPrimed, AudioEventSource.ThisApp, "Didn't prime the mic: it disconnected again");
                return;
            }
            if (_isDeviceTesting(deviceId))
            {
                _logEvent(deviceId, AudioEventKind.MicPrimed, AudioEventSource.ThisApp, "Didn't prime the mic: a test is using it");
                return;
            }

            _onPrimingStateChanged();
            _logEvent(deviceId, AudioEventKind.MicPrimed, AudioEventSource.ThisApp,
                $"Priming the mic after it connected: opening it for {PrimeDuration.TotalSeconds:0.#} s");
            _setStatus($"Priming \"{info.FriendlyName}\": opening the mic for {PrimeDuration.TotalSeconds:0.#} s and closing it again…");

            var outcome = await _testService.PrimeMicAsync(deviceId, PrimeDuration);
            if (cancellationToken.IsCancellationRequested) return;

            var holders = _getSessions(deviceId)
                .Where(s => !s.IsThisApp && !s.IsSystemSounds && s.State == AudioSessionActivity.Active)
                .Select(s => s.AppName)
                .Distinct()
                .ToList();
            string message = outcome.Message;
            if (outcome.Success && holders.Count > 0)
            {
                message += $" {string.Join(", ", holders)} had it open too, so {(holders.Count == 1 ? "that stream wasn't" : "those streams weren't")} restarted.";
            }
            _logEvent(deviceId, outcome.Success ? AudioEventKind.MicPrimed : AudioEventKind.Error, AudioEventSource.ThisApp, message);
            _setStatus($"\"{info.FriendlyName}\": {message}");

            if (ReleaseDelay > TimeSpan.Zero)
                await Task.Delay(ReleaseDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // App is closing.
        }
        finally
        {
            _primingMics.Remove(deviceId);
            if (!cancellationToken.IsCancellationRequested) _onPrimingStateChanged();
        }
    }
}
