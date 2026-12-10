using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

public interface IAudioTestService
{
    /// <summary>Starts playing the chosen test signal (default: <see cref="OutputTestSignal.Music"/>) through the given
    /// output device. It ends by itself after the clip, or early when <see cref="AudioTestSession.Stop"/> is called.</summary>
    AudioTestSession StartTestSound(string outputDeviceId, OutputTestSignal signal = OutputTestSignal.Music);

    /// <summary>Verifies an output actually opens and plays in WASAPI exclusive mode at <paramref name="format"/>
    /// (handling <c>AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED</c> retry).</summary>
    AudioTestSession StartExclusiveTestSound(string outputDeviceId, EndpointFormat format);

    /// <summary>Plays the test music through <paramref name="outputDeviceId"/> with <c>AUDCLNT_STREAMOPTIONS_RAW</c>
    /// (render processing bypassed, the playback counterpart of raw mic capture).</summary>
    AudioTestSession StartRawTestSound(string outputDeviceId);

    /// <summary>Starts recording from the given input device; when recording ends (by itself after
    /// <paramref name="duration"/>, or via <see cref="AudioTestSession.Stop"/> when <paramref name="duration"/> is
    /// <see cref="TimeSpan.Zero"/> for manual stop) the captured audio is played back through
    /// <paramref name="outputDeviceId"/> unless <paramref name="recordOnly"/> is true.</summary>
    AudioTestSession StartRecordAndPlayback(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false);

    /// <summary>Plays the chosen test signal (mono) on one output channel only — or, given several channels, on each
    /// in turn — with all other channels silent. <see cref="AudioTestSession.Channel"/> reports the channel currently
    /// sounding.</summary>
    AudioTestSession StartChannelTestSound(string outputDeviceId, IReadOnlyList<int> channels, OutputTestSignal signal = OutputTestSignal.Music);

    /// <summary>Plays one channel of a recorded mic take — or several, in turn — in mono on every speaker of
    /// <paramref name="outputDeviceId"/> (or the default output if null).</summary>
    AudioTestSession StartChannelPlayback(RecordedTake take, string inputName, IReadOnlyList<int> channels, string? outputDeviceId);

    /// <summary>A/B recording: records from one mic in the Raw, Call (communications) and Standard processing modes
    /// at once, then plays the Raw and Call takes back to back unless <paramref name="recordOnly"/> is true.</summary>
    AudioTestSession StartModeComparison(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false);

    /// <summary>WASAPI loopback capture of an output endpoint: records what is playing through
    /// <paramref name="outputDeviceId"/> and optionally plays it back on <paramref name="playbackOutputDeviceId"/>.</summary>
    AudioTestSession StartOutputLoopbackCapture(string outputDeviceId, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false);

    /// <summary>Windows 10 2004+ process loopback capture: records only <paramref name="processId"/>'s audio and
    /// optionally plays it back on <paramref name="playbackOutputDeviceId"/>.</summary>
    AudioTestSession StartAppLoopbackCapture(int processId, string appName, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false);

    /// <summary>Plays whole recordings (all channels, mixed to the output) one after another.</summary>
    AudioTestSession StartTakePlayback(IReadOnlyList<RecordedTake> takes, string inputName, string? outputDeviceId);

    /// <summary>Headset media vs. call mode A/B listening test: plays the test music on <paramref name="outputDeviceId"/>
    /// normally (media mode), briefly opens the paired microphone (<paramref name="pairedMicDeviceId"/>) so the headset
    /// switches into call mode, then closes the mic again so media quality returns.</summary>
    AudioTestSession StartHeadsetModeComparison(string outputDeviceId, string pairedMicDeviceId, string pairedMicName);

    /// <summary>"Primes" a mic: opens a capture stream on it for <paramref name="duration"/>, discards the audio and
    /// closes it again — a throwaway first stream for headsets whose first mic stream after connecting is faulty.
    /// Completes with what happened; never throws.</summary>
    Task<TestOutcome> PrimeMicAsync(string inputDeviceId, TimeSpan duration);
}
