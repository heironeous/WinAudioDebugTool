using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>What a running test is doing right now.</summary>
public enum AudioTestPhase
{
    /// <summary>Output test: playing the test music.</summary>
    PlayingTestSound,

    /// <summary>Input test, first phase: recording from the microphone.</summary>
    Recording,

    /// <summary>Input test, second phase: playing the recording back.</summary>
    PlayingBack,
}

/// <summary>A step of a running test, timestamped when it happened (on the test's thread).</summary>
public sealed record TestProgress(DateTimeOffset Timestamp, string Detail);

/// <summary>
/// Handle to a running device test. A test runs through one or more phases (output: play test music; mic: record, then
/// play back). <see cref="Stop"/> ends only the phase that is currently running — so stopping a mic test
/// while it records still plays back what was captured, and stopping again cuts the playback.
/// </summary>
public sealed class AudioTestSession
{
    private readonly object _lock = new();
    private CancellationTokenSource _stopCurrentPhase = new();
    private AudioTestPhase _phase;

    internal AudioTestSession(AudioTestPhase initialPhase, Func<AudioTestSession, TestOutcome> run)
    {
        _phase = initialPhase;
        Completion = Task.Run(() =>
        {
            try
            {
                return run(this);
            }
            finally
            {
                lock (_lock) _stopCurrentPhase.Dispose();
            }
        });
    }

    /// <summary>Completes with the test's outcome once every phase has finished.</summary>
    public Task<TestOutcome> Completion { get; }

    /// <summary>The phase the test is currently in.</summary>
    public AudioTestPhase Phase
    {
        get { lock (_lock) return _phase; }
    }

    /// <summary>Raised (on the test's worker thread) when the test moves to a new phase.</summary>
    public event EventHandler<AudioTestPhase>? PhaseChanged;

    private int? _channel;

    /// <summary>For per-channel tests: the channel currently sounding (null between/after channels, and for
    /// whole-device tests).</summary>
    public int? Channel
    {
        get { lock (_lock) return _channel; }
    }

    /// <summary>Raised (on the audio/worker thread) when <see cref="Channel"/> changes.</summary>
    public event EventHandler<int?>? ChannelChanged;

    /// <summary>The audio captured by a mic test (set once recording ends), so its channels can be replayed
    /// individually afterwards.</summary>
    public RecordedTake? Take { get; private set; }

    internal void SetChannel(int? channel)
    {
        lock (_lock)
        {
            if (_channel == channel) return;
            _channel = channel;
        }
        ChannelChanged?.Invoke(this, channel);
    }

    internal void SetTake(RecordedTake take) => Take = take;

    /// <summary>For an A/B recording: one take per processing mode that could be recorded (set once recording
    /// ends), and why any other mode couldn't.</summary>
    public IReadOnlyList<RecordedTake> ModeTakes { get; private set; } = Array.Empty<RecordedTake>();
    public IReadOnlyDictionary<CaptureMode, string> ModeErrors { get; private set; } = new Dictionary<CaptureMode, string>();

    internal void SetModeTakes(IReadOnlyList<RecordedTake> takes, IReadOnlyDictionary<CaptureMode, string> errors)
    {
        ModeTakes = takes;
        ModeErrors = errors;
    }

    private CaptureMode? _playingMode;

    /// <summary>While whole recordings are played back: the processing mode of the one currently playing.</summary>
    public CaptureMode? PlayingMode
    {
        get { lock (_lock) return _playingMode; }
    }

    /// <summary>Raised (on the worker thread) when <see cref="PlayingMode"/> changes.</summary>
    public event EventHandler<CaptureMode?>? PlayingModeChanged;

    internal void SetPlayingMode(CaptureMode? mode)
    {
        lock (_lock)
        {
            if (_playingMode == mode) return;
            _playingMode = mode;
        }
        PlayingModeChanged?.Invoke(this, mode);
    }

    /// <summary>Raised (on the worker thread) at the moments worth a line in the event log — recording started,
    /// playback started — with the time they happened, so the log can be lined up with what Windows reports.</summary>
    public event EventHandler<TestProgress>? Progress;

    internal void Report(string detail) => Progress?.Invoke(this, new TestProgress(DateTimeOffset.Now, detail));

    /// <summary>Ends the currently running phase early.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            try
            {
                _stopCurrentPhase.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Test already finished.
            }
        }
    }

    /// <summary>Token signalled when the user stops the current phase.</summary>
    internal CancellationToken CurrentStopToken
    {
        get { lock (_lock) return _stopCurrentPhase.Token; }
    }

    /// <summary>Moves to the next phase, so a <see cref="Stop"/> aimed at the previous phase doesn't carry over,
    /// and returns the new phase's stop token.</summary>
    internal CancellationToken BeginPhase(AudioTestPhase phase)
    {
        CancellationToken token;
        lock (_lock)
        {
            _stopCurrentPhase.Dispose();
            _stopCurrentPhase = new CancellationTokenSource();
            _phase = phase;
            token = _stopCurrentPhase.Token;
        }
        PhaseChanged?.Invoke(this, phase);
        return token;
    }
}
