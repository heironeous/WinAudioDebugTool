using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioDeviceDebugger.Services;

public sealed class AudioTestService : IAudioTestService
{
    private static readonly TimeSpan DefaultRecordDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxManualRecordDuration = TimeSpan.FromSeconds(60);

    private static TimeSpan EffectiveRecordDuration(TimeSpan? duration) =>
        duration is null ? DefaultRecordDuration
        : duration.Value <= TimeSpan.Zero ? MaxManualRecordDuration
        : duration.Value;

    public AudioTestService()
    {
        _ = Task.Run(() => TestMusic.Prewarm());
    }

    public AudioTestSession StartTestSound(string outputDeviceId, OutputTestSignal signal = OutputTestSignal.Music) =>
        new(AudioTestPhase.PlayingTestSound, session => PlayTestSound(outputDeviceId, signal, session));

    public AudioTestSession StartExclusiveTestSound(string outputDeviceId, EndpointFormat format) =>
        new(AudioTestPhase.PlayingTestSound, session => PlayExclusiveTestSound(outputDeviceId, format, session));

    public AudioTestSession StartRawTestSound(string outputDeviceId) =>
        new(AudioTestPhase.PlayingTestSound, session => PlayRawTestSound(outputDeviceId, session));

    public AudioTestSession StartRecordAndPlayback(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false) =>
        new(AudioTestPhase.Recording, session => RecordAndPlayback(inputDeviceId, outputDeviceId, EffectiveRecordDuration(duration), recordOnly, session));

    public AudioTestSession StartChannelTestSound(string outputDeviceId, IReadOnlyList<int> channels, OutputTestSignal signal = OutputTestSignal.Music) =>
        new(AudioTestPhase.PlayingTestSound, session => PlayChannelTestSound(outputDeviceId, channels, signal, session));

    public AudioTestSession StartChannelPlayback(RecordedTake take, string inputName, IReadOnlyList<int> channels, string? outputDeviceId) =>
        new(AudioTestPhase.PlayingBack, session => PlayTakeChannels(take, inputName, channels, outputDeviceId, session));

    public AudioTestSession StartModeComparison(string inputDeviceId, string? outputDeviceId, TimeSpan? duration = null, bool recordOnly = false) =>
        new(AudioTestPhase.Recording, session => RecordModesAndPlayback(inputDeviceId, outputDeviceId, EffectiveRecordDuration(duration), recordOnly, session));

    public AudioTestSession StartOutputLoopbackCapture(string outputDeviceId, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false) =>
        new(AudioTestPhase.Recording, session => RecordOutputLoopback(outputDeviceId, playbackOutputDeviceId, EffectiveRecordDuration(duration), recordOnly, session));

    public AudioTestSession StartAppLoopbackCapture(int processId, string appName, string? playbackOutputDeviceId, TimeSpan? duration = null, bool recordOnly = false) =>
        new(AudioTestPhase.Recording, session => RecordAppLoopback(processId, appName, playbackOutputDeviceId, EffectiveRecordDuration(duration), recordOnly, session));

    public AudioTestSession StartTakePlayback(IReadOnlyList<RecordedTake> takes, string inputName, string? outputDeviceId) =>
        new(AudioTestPhase.PlayingBack, session => PlayTakes(takes, inputName, outputDeviceId, session));

    public AudioTestSession StartHeadsetModeComparison(string outputDeviceId, string pairedMicDeviceId, string pairedMicName) =>
        new(AudioTestPhase.PlayingTestSound, session => PlayHeadsetModeComparison(outputDeviceId, pairedMicDeviceId, pairedMicName, session));

    public Task<TestOutcome> PrimeMicAsync(string inputDeviceId, TimeSpan duration) =>
        Task.Run(() => PrimeMic(inputDeviceId, duration));

    private static TestOutcome PlayHeadsetModeComparison(string outputDeviceId, string pairedMicDeviceId, string pairedMicName, AudioTestSession session)
    {
        WasapiCapture? micCapture = null;
        MMDevice? micDevice = null;
        using var micStopped = new ManualResetEventSlim(false);
        using var playbackStopped = new ManualResetEventSlim(false);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outputDevice = enumerator.GetDevice(outputDeviceId);
            string outputName = SafeName(outputDevice);
            var mixFormat = GetMixFormat(outputDevice);
            var provider = new ConcatenatingSampleProvider(new[]
            {
                TestMusic.Create(mixFormat),
                TestMusic.Create(mixFormat),
            });

            using var output = new WasapiOut(outputDevice, AudioClientShareMode.Shared, true, 100);
            output.Init(provider);

            Exception? playbackError = null;
            output.PlaybackStopped += (_, e) =>
            {
                playbackError = e.Exception;
                playbackStopped.Set();
            };

            var stopWait = session.CurrentStopToken.WaitHandle;
            var waits = new[] { playbackStopped.WaitHandle, stopWait };

            output.Play();
            session.Report($"Phase 1/3 — Media mode on \"{outputName}\" (mic closed)");
            int s1 = WaitHandle.WaitAny(waits, TimeSpan.FromSeconds(3.5));
            if (s1 == 1)
            {
                output.Stop();
                return TestOutcome.Ok($"Stopped media vs. call A/B test on \"{outputName}\" during media phase.");
            }
            if (s1 == 0)
            {
                return playbackError is not null
                    ? TestOutcome.Fail($"Media vs. call A/B playback failed: {AudioErrorText.Describe(playbackError)}.")
                    : TestOutcome.Fail($"Media vs. call A/B playback ended unexpectedly during media phase on \"{outputName}\".");
            }

            // Phase 2: open the paired microphone silently so the Bluetooth headset / dongle switches to call mode.
            string? micOpenError = null;
            try
            {
                micDevice = enumerator.GetDevice(pairedMicDeviceId);
                micCapture = new WasapiCapture(micDevice);
                micCapture.DataAvailable += (_, _) => { };
                micCapture.RecordingStopped += (_, _) => micStopped.Set();
                micCapture.StartRecording();
                session.Report($"Phase 2/3 — Call mode (opened \"{pairedMicName}\")");
            }
            catch (Exception ex)
            {
                micOpenError = AudioErrorText.Describe(ex);
                session.Report($"Phase 2/3 — Couldn't open \"{pairedMicName}\": {micOpenError}");
            }

            if (micOpenError is not null)
            {
                output.Stop();
                return TestOutcome.Fail($"Played media phase on \"{outputName}\", but couldn't open paired mic \"{pairedMicName}\": {micOpenError}.");
            }

            int s2 = WaitHandle.WaitAny(waits, TimeSpan.FromSeconds(4.0));
            if (micCapture is not null)
            {
                try { micCapture.StopRecording(); } catch { }
                micStopped.Wait(TimeSpan.FromSeconds(2));
                micCapture.Dispose();
                micCapture = null;
            }
            micDevice?.Dispose();
            micDevice = null;

            if (s2 == 1)
            {
                output.Stop();
                return TestOutcome.Ok($"Stopped media vs. call A/B test on \"{outputName}\" during call-mode phase.");
            }
            if (s2 == 0)
            {
                return playbackError is not null
                    ? TestOutcome.Fail($"Media vs. call A/B playback failed during call-mode phase: {AudioErrorText.Describe(playbackError)}.")
                    : TestOutcome.Fail($"Media vs. call A/B playback ended unexpectedly during call-mode phase on \"{outputName}\".");
            }

            // Phase 3: mic closed again — headset should switch back to high-quality media mode.
            session.Report($"Phase 3/3 — Media mode restored (closed \"{pairedMicName}\")");
            int s3 = WaitHandle.WaitAny(waits, TimeSpan.FromSeconds(3.5));
            output.Stop();

            if (s3 == 1)
            {
                return TestOutcome.Ok($"Stopped media vs. call A/B test on \"{outputName}\" during restore phase.");
            }
            if (playbackError is not null)
            {
                return TestOutcome.Fail($"Media vs. call A/B playback ended with error: {AudioErrorText.Describe(playbackError)}.");
            }
            return TestOutcome.Ok($"Completed media → call → media A/B listening test on \"{outputName}\" (paired mic \"{pairedMicName}\").");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Media vs. call A/B test failed: {AudioErrorText.Describe(ex)}.");
        }
        finally
        {
            if (micCapture is not null)
            {
                try { micCapture.StopRecording(); } catch { }
                micStopped.Wait(TimeSpan.FromSeconds(2));
                micCapture.Dispose();
            }
            micDevice?.Dispose();
        }
    }

    private static TestOutcome PrimeMic(string inputDeviceId, TimeSpan duration)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(inputDeviceId);
            using var stopped = new ManualResetEventSlim(false);
            long bytes = 0;
            Exception? error = null;
            TimeSpan elapsed;
            WaveFormat waveFormat;

            using (var capture = new WasapiCapture(device))
            {
                waveFormat = capture.WaveFormat;
                capture.DataAvailable += (_, e) => Interlocked.Add(ref bytes, e.BytesRecorded);
                capture.RecordingStopped += (_, e) =>
                {
                    error = e.Exception;
                    stopped.Set();
                };

                capture.StartRecording();
                var sw = Stopwatch.StartNew();
                stopped.Wait(duration);
                elapsed = sw.Elapsed;
                try { capture.StopRecording(); } catch { }
                stopped.Wait(TimeSpan.FromSeconds(2));
            }

            if (error is not null)
            {
                return TestOutcome.Fail($"Couldn't prime the mic: its stream stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(error)}.");
            }
            double audioSeconds = (double)Interlocked.Read(ref bytes) / waveFormat.AverageBytesPerSecond;
            return TestOutcome.Ok($"Primed the mic: held it open for {elapsed.TotalSeconds:0.0} s " +
                                  $"({audioSeconds:0.0} s of audio arrived, {FormatText(waveFormat)}) and closed it again.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Couldn't prime the mic: {AudioErrorText.Describe(ex)}.");
        }
    }

    /// <summary>The modes an A/B recording captures. Raw and Call are played back automatically, in that order;
    /// Standard is recorded too (on many drivers it matches Call) and can be played from the list.</summary>
    private static readonly CaptureMode[] ComparisonModes = { CaptureMode.Raw, CaptureMode.Communications, CaptureMode.Standard };
    private static readonly CaptureMode[] ComparisonPlayback = { CaptureMode.Raw, CaptureMode.Communications };

    /// <summary>
    /// Records the same few seconds from one mic in several processing modes at once — one shared-mode stream per
    /// mode, all started together, so every take holds the same sound — then plays the Raw and Call takes back to back.
    /// </summary>
    private static TestOutcome RecordModesAndPlayback(string inputDeviceId, string? outputDeviceId, TimeSpan recordDuration, bool recordOnly, AudioTestSession session)
    {
        var captures = new List<ModeCapture>();
        var errors = new Dictionary<CaptureMode, string>();
        try
        {
            string inputName = NameOf(inputDeviceId);
            foreach (var mode in ComparisonModes)
            {
                try
                {
                    captures.Add(ModeCapture.Open(inputDeviceId, mode));
                }
                catch (Exception ex)
                {
                    errors[mode] = AudioErrorText.Describe(ex);
                }
            }
            if (captures.Count == 0)
            {
                return TestOutcome.Fail($"A/B recording failed: couldn't open \"{inputName}\" ({string.Join("; ", errors.Values)}).");
            }

            // Phase 1: record until the fixed duration elapses, the user hits Stop, or every stream dies.
            var stop = session.CurrentStopToken;
            foreach (var capture in captures) capture.Start();
            var sw = Stopwatch.StartNew();
            session.Report($"Recording from \"{inputName}\" as {string.Join(", ", captures.Select(c => CaptureModeText.Name(c.Mode)))} at the same time");
            bool stoppedEarly = false;
            var failedCaptures = new HashSet<ModeCapture>();
            Exception? fatalError = null;
            TimeSpan failedAfter = default;
            while (sw.Elapsed < recordDuration)
            {
                foreach (var capture in captures)
                {
                    if (failedCaptures.Contains(capture)) continue;
                    try
                    {
                        capture.Drain();
                    }
                    catch (Exception ex)
                    {
                        var elapsed = sw.Elapsed;
                        failedCaptures.Add(capture);
                        errors[capture.Mode] = $"stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(ex)}";
                        if (fatalError is null)
                        {
                            fatalError = ex;
                            failedAfter = elapsed;
                        }
                    }
                }
                if (failedCaptures.Count == captures.Count) break;
                if (stop.WaitHandle.WaitOne(10))
                {
                    stoppedEarly = true;
                    break;
                }
            }
            foreach (var capture in captures)
            {
                if (failedCaptures.Contains(capture)) continue;
                try
                {
                    capture.Stop();
                }
                catch (Exception ex)
                {
                    var elapsed = sw.Elapsed;
                    failedCaptures.Add(capture);
                    errors[capture.Mode] = $"stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(ex)}";
                    if (fatalError is null)
                    {
                        fatalError = ex;
                        failedAfter = elapsed;
                    }
                }
            }

            var takes = new List<RecordedTake>();
            foreach (var capture in captures)
            {
                if (capture.BytesCaptured == 0)
                {
                    errors.TryAdd(capture.Mode, "no audio arrived");
                    continue;
                }
                takes.Add(ToTake(capture.GetRecording(), capture.SampleFormat, capture.Mode, capture.Effects, capture.Glitches, capture.DiscontinuityFrames));
            }
            session.SetModeTakes(takes, errors);
            if (failedCaptures.Count == captures.Count && fatalError is not null)
            {
                return TestOutcome.Fail($"A/B recording from \"{inputName}\" stopped after {failedAfter.TotalSeconds:0.0} s: " +
                                        $"{AudioErrorText.Describe(fatalError)}.");
            }
            if (takes.Count == 0)
            {
                return TestOutcome.Fail($"No audio captured from \"{inputName}\" — check it's active and not muted.");
            }

            string recorded = string.Join(", ", takes.Select(t => CaptureModeText.Name(t.Mode)));
            string failed = errors.Count == 0
                ? ""
                : " Not recorded: " + string.Join("; ", errors.Select(e => $"{CaptureModeText.Name(e.Key)} ({e.Value})")) + ".";
            string recordPart = $"Recorded {takes[0].Duration.TotalSeconds:0.0}s{(stoppedEarly ? " (stopped early)" : "")} " +
                                $"from \"{inputName}\" as {recorded} at the same time.{failed}";

            // Phase 2: play Raw, then Call (what the other side hears), back to back — unless Record only is enabled.
            if (recordOnly) return TestOutcome.Ok(recordPart);
            var playback = ComparisonPlayback
                .Select(mode => takes.FirstOrDefault(t => t.Mode == mode))
                .OfType<RecordedTake>()
                .ToList();
            if (playback.Count == 0) return TestOutcome.Ok(recordPart);

            session.BeginPhase(AudioTestPhase.PlayingBack);
            (string OutputName, CaptureMode Last, bool StoppedEarly) played;
            try
            {
                played = PlayTakesOn(playback, outputDeviceId, session);
            }
            catch (PlaybackFailedException ex)
            {
                return TestOutcome.Fail($"{recordPart} But {ex.Message}.");
            }
            var (outputName, last, playbackStoppedEarly) = played;
            string playPart = playbackStoppedEarly
                ? $" Playback stopped early (during {CaptureModeText.Name(last)})."
                : $" Played {string.Join(", then ", playback.Select(t => CaptureModeText.Name(t.Mode)))} through \"{outputName}\".";
            return TestOutcome.Ok(recordPart + playPart);
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"A/B recording failed: {AudioErrorText.Describe(ex)}.");
        }
        finally
        {
            foreach (var capture in captures) capture.Dispose();
        }
    }

    /// <summary>Plays whole recordings (all channels mixed to the output's layout) one after another.</summary>
    private static TestOutcome PlayTakes(IReadOnlyList<RecordedTake> takes, string inputName, string? outputDeviceId, AudioTestSession session)
    {
        if (takes.Count == 0) return TestOutcome.Fail("No recordings available to play.");
        try
        {
            var (outputName, last, stoppedEarly) = PlayTakesOn(takes, outputDeviceId, session);
            string names = string.Join(", then ", takes.Select(t => CaptureModeText.Name(t.Mode)));
            return stoppedEarly
                ? TestOutcome.Ok($"Stopped playing the {CaptureModeText.Name(last)} recording of \"{inputName}\".")
                : TestOutcome.Ok($"Played the {names} recording of \"{inputName}\" through \"{outputName}\".");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Playback failed: {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Playback failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    /// <summary>Plays <paramref name="takes"/> in turn on the output (default output if null), reporting each one's
    /// mode through <see cref="AudioTestSession.SetPlayingMode"/>. Returns the output's name, the mode playing when
    /// it ended, and whether Stop cut it short.</summary>
    private static (string OutputName, CaptureMode Last, bool StoppedEarly) PlayTakesOn(IReadOnlyList<RecordedTake> takes, string? outputDeviceId, AudioTestSession session)
    {
        if (takes.Count == 0) throw new ArgumentException("At least one take is required.", nameof(takes));
        using var enumerator = new MMDeviceEnumerator();
        using var outputDevice = outputDeviceId is null
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            : enumerator.GetDevice(outputDeviceId);
        string outputName = SafeName(outputDevice);
        var mix = GetMixFormat(outputDevice);
        var stop = session.CurrentStopToken;
        try
        {
            for (int i = 0; i < takes.Count; i++)
            {
                var take = takes[i];
                session.SetPlayingMode(take.Mode);
                var (stoppedEarly, _) = Play(outputDevice, outputName, ConvertToMixFormat(new TakeSampleProvider(take), mix), take.Duration, stop,
                    () => session.Report($"Playback of the {CaptureModeText.Name(take.Mode)} recording started on \"{outputName}\""));
                if (stoppedEarly) return (outputName, take.Mode, true);
                if (i < takes.Count - 1 && stop.WaitHandle.WaitOne(TakeGap)) return (outputName, take.Mode, true);
            }
            return (outputName, takes[^1].Mode, false);
        }
        finally
        {
            session.SetPlayingMode(null);
        }
    }

    private static readonly TimeSpan TakeGap = TimeSpan.FromSeconds(0.6);

    /// <summary>Reads a whole <see cref="RecordedTake"/> as a sample stream, with short fades at both ends.</summary>
    private sealed class TakeSampleProvider : ISampleProvider
    {
        private readonly float[] _samples;
        private int _position;

        public TakeSampleProvider(RecordedTake take)
        {
            _samples = (float[])take.Interleaved.Clone();
            int channels = take.Channels;
            int fadeIn = Math.Min(take.Frames / 2, take.SampleRate / 100);       // 10 ms
            int fadeOut = Math.Min(take.Frames / 2, take.SampleRate * 3 / 100);  // 30 ms
            for (int f = 0; f < fadeIn; f++)
                for (int c = 0; c < channels; c++) _samples[f * channels + c] *= (float)f / fadeIn;
            for (int f = 0; f < fadeOut; f++)
                for (int c = 0; c < channels; c++) _samples[(take.Frames - 1 - f) * channels + c] *= (float)f / fadeOut;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(take.SampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _samples.Length - _position);
            Array.Copy(_samples, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }

    private static TestOutcome PlayTestSound(string outputDeviceId, OutputTestSignal signal, AudioTestSession session)
    {
        string signalLabel = OutputTestSignalText.Name(signal);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(outputDeviceId);
            string deviceName = SafeName(device);

            // Render directly in the device's shared-mode mix format: shared-mode WASAPI won't open a
            // stream whose channel count differs from the device's (e.g. stereo on a 5.1 or mono endpoint).
            var mix = GetMixFormat(device);
            var layout = ChannelLayout.Describe(mix, isOutput: true);
            var (provider, duration) = TestSignalGenerator.CreateOutputProvider(signal, mix, layout);
            if (provider is ChannelSegmentsSampleProvider segProvider)
            {
                segProvider.ChannelStarted += session.SetChannel;
            }

            bool stoppedEarly;
            TimeSpan elapsed;
            try
            {
                (stoppedEarly, elapsed) = Play(device, deviceName, provider, duration, session.CurrentStopToken);
            }
            finally
            {
                session.SetChannel(null);
            }

            return stoppedEarly
                ? TestOutcome.Ok($"Stopped {signalLabel} on \"{deviceName}\" after {elapsed.TotalSeconds:0.0}s.")
                : TestOutcome.Ok($"Played {signalLabel} through \"{deviceName}\" ({duration.TotalSeconds:0.0}s).");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Failed to play {signalLabel}: {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Failed to play {signalLabel}: {AudioErrorText.Describe(ex)}.");
        }
    }

    private static TestOutcome RecordAndPlayback(string inputDeviceId, string? outputDeviceId, TimeSpan recordDuration, bool recordOnly, AudioTestSession session)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var inputDevice = enumerator.GetDevice(inputDeviceId);
            string inputName = SafeName(inputDevice);

            // Phase 1: record until the fixed duration elapses, the user hits Stop, or the mic's stream dies.
            using var recorded = new MemoryStream();
            using var captureStopped = new ManualResetEventSlim(false);
            Exception? captureError = null;
            bool recordingStoppedEarly;
            TimeSpan recordingElapsed;
            WaveFormat captureFormat;

            using (var capture = new WasapiCapture(inputDevice))
            {
                captureFormat = capture.WaveFormat;
                capture.DataAvailable += (_, e) =>
                {
                    if (e.BytesRecorded <= 0) return;
                    lock (recorded) recorded.Write(e.Buffer, 0, e.BytesRecorded);
                };
                capture.RecordingStopped += (_, e) =>
                {
                    captureError = e.Exception;
                    captureStopped.Set();
                };

                capture.StartRecording();
                var sw = Stopwatch.StartNew();
                session.Report($"Recording from \"{inputName}\" ({FormatText(captureFormat)})");
                int signalled = WaitHandle.WaitAny(
                    new[] { session.CurrentStopToken.WaitHandle, captureStopped.WaitHandle }, recordDuration);
                recordingStoppedEarly = signalled == 0;
                recordingElapsed = sw.Elapsed;
                try { capture.StopRecording(); } catch { }
                captureStopped.Wait(TimeSpan.FromSeconds(2));
            }

            byte[] recordedBytes;
            lock (recorded) recordedBytes = recorded.ToArray();

            if (captureError is not null)
            {
                if (recordedBytes.Length > 0) session.SetTake(ToTake(recordedBytes, captureFormat));
                return TestOutcome.Fail($"Recording from \"{inputName}\" stopped after {recordingElapsed.TotalSeconds:0.0} s: " +
                                        $"{AudioErrorText.Describe(captureError)}.");
            }
            if (recordedBytes.Length == 0)
            {
                return TestOutcome.Fail($"No audio captured from \"{inputName}\" — check it's active and not muted.");
            }

            var recordedLength = TimeSpan.FromSeconds((double)recordedBytes.Length / captureFormat.AverageBytesPerSecond);

            // Keep the take so each input channel can be replayed on its own later.
            session.SetTake(ToTake(recordedBytes, captureFormat));
            string recordPart = recordingStoppedEarly
                ? $"Recorded {recordedLength.TotalSeconds:0.0}s (stopped early)"
                : $"Recorded {recordedLength.TotalSeconds:0.0}s";

            // Phase 2: play back what was captured — unless Record only is enabled.
            if (recordOnly)
            {
                return TestOutcome.Ok($"{recordPart} from \"{inputName}\" (record only).");
            }
            var playbackToken = session.BeginPhase(AudioTestPhase.PlayingBack);

            using var outputDevice = outputDeviceId is null
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : enumerator.GetDevice(outputDeviceId);
            string outputName = SafeName(outputDevice);

            using var playbackMs = new MemoryStream(recordedBytes, writable: false);
            using var rawStream = new RawSourceWaveStream(playbackMs, captureFormat);
            var source = rawStream.ToSampleProvider();
            try
            {
                var (playbackStoppedEarly, _) = Play(outputDevice, outputName,
                    ConvertToMixFormat(source, GetMixFormat(outputDevice)), recordedLength, playbackToken,
                    () => session.Report($"Playback started on \"{outputName}\" ({recordedLength.TotalSeconds:0.0}s recorded)"));
                string playbackPart = playbackStoppedEarly ? "; playback stopped early" : "";
                return TestOutcome.Ok($"{recordPart} from \"{inputName}\" and played it back through \"{outputName}\"{playbackPart}.");
            }
            catch (PlaybackFailedException ex)
            {
                return TestOutcome.Fail($"{recordPart} from \"{inputName}\", but {ex.Message}.");
            }
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Microphone test failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    /// <summary>Length of the excerpt each channel gets when cycling through all of them.</summary>
    private static readonly TimeSpan CycleExcerpt = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan CycleGap = TimeSpan.FromSeconds(0.25);

    /// <summary>Plays the chosen test signal (mono) on one output channel, or on each listed channel in turn, with every
    /// other channel silent. The LFE channel gets a low-passed / low-frequency version (a subwoofer can't reproduce the rest).</summary>
    private static TestOutcome PlayChannelTestSound(string outputDeviceId, IReadOnlyList<int> channels, OutputTestSignal signal, AudioTestSession session)
    {
        if (channels.Count == 0) return TestOutcome.Fail("No channels selected for channel test.");
        string signalLabel = OutputTestSignalText.Name(signal);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(outputDeviceId);
            string deviceName = SafeName(device);

            var mix = GetMixFormat(device);
            var layout = ChannelLayout.Describe(mix, isOutput: true);
            var validChannels = channels.Where(c => c >= 0 && c < layout.Count).ToList();
            if (validChannels.Count == 0)
            {
                return TestOutcome.Fail($"Selected channel is no longer present on \"{deviceName}\" ({layout.Count} ch).");
            }

            int sampleRate = mix.SampleRate;
            bool cycle = validChannels.Count > 1;
            int gapFrames = cycle ? (int)(CycleGap.TotalSeconds * sampleRate) : 0;

            List<ChannelSegmentsSampleProvider.Segment> segments;
            if (signal == OutputTestSignal.Music)
            {
                var music = TestMusic.GetMono(sampleRate);
                int excerptFrames = cycle ? Math.Min(music.Length, (int)(CycleExcerpt.TotalSeconds * sampleRate)) : music.Length;
                segments = validChannels
                    .Select(c => new ChannelSegmentsSampleProvider.Segment(
                        c, ChannelTestSignal(music, excerptFrames, sampleRate, layout[c].IsLfe), gapFrames))
                    .ToList();
            }
            else
            {
                TimeSpan segDuration = cycle ? CycleExcerpt : TimeSpan.FromSeconds(2.5);
                segments = validChannels
                    .Select(c => new ChannelSegmentsSampleProvider.Segment(
                        c, TestSignalGenerator.GenerateChannelMono(signal, sampleRate, segDuration, layout[c], mix.Channels), gapFrames))
                    .ToList();
            }

            var provider = new ChannelSegmentsSampleProvider(segments, sampleRate, mix.Channels, routeToAllChannels: false);
            provider.ChannelStarted += session.SetChannel;

            var expected = TimeSpan.FromSeconds((double)provider.TotalFrames / sampleRate);
            bool stoppedEarly;
            TimeSpan elapsed;
            try
            {
                (stoppedEarly, elapsed) = Play(device, deviceName, provider, expected, session.CurrentStopToken);
            }
            finally
            {
                session.SetChannel(null);
            }

            string names = string.Join(", ", validChannels.Select(c => layout[c].ShortName));
            if (stoppedEarly)
            {
                return TestOutcome.Ok($"Stopped the channel test ({signalLabel}) on \"{deviceName}\" after {elapsed.TotalSeconds:0.0}s.");
            }
            return cycle
                ? TestOutcome.Ok($"Played {signalLabel} on each channel of \"{deviceName}\" in turn: {names}.")
                : TestOutcome.Ok($"Played {signalLabel} on {layout[validChannels[0]].LongName} ({names}) only, on \"{deviceName}\".");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Channel test failed: {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Channel test failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    /// <summary>Plays one channel of a mic recording (or each listed channel in turn) in mono on every speaker of
    /// the output device.</summary>
    private static TestOutcome PlayTakeChannels(RecordedTake take, string inputName, IReadOnlyList<int> channels, string? outputDeviceId, AudioTestSession session)
    {
        var validChannels = channels.Where(c => c >= 0 && c < take.Channels).ToList();
        if (validChannels.Count == 0) return TestOutcome.Fail("No valid channels selected for playback.");
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outputDevice = outputDeviceId is null
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : enumerator.GetDevice(outputDeviceId);
            string outputName = SafeName(outputDevice);
            bool cycle = validChannels.Count > 1;
            int gapFrames = cycle ? (int)(CycleGap.TotalSeconds * take.SampleRate) : 0;

            var segments = validChannels
                .Select(c => new ChannelSegmentsSampleProvider.Segment(c, WithFades(take.GetChannel(c), take.SampleRate), gapFrames))
                .ToList();
            var provider = new ChannelSegmentsSampleProvider(segments, take.SampleRate, outputChannels: 1, routeToAllChannels: true);
            provider.ChannelStarted += session.SetChannel;

            var expected = TimeSpan.FromSeconds((double)provider.TotalFrames / take.SampleRate);
            bool stoppedEarly;
            TimeSpan elapsed;
            try
            {
                (stoppedEarly, elapsed) = Play(outputDevice, outputName, ConvertToMixFormat(provider, GetMixFormat(outputDevice)), expected, session.CurrentStopToken);
            }
            finally
            {
                session.SetChannel(null);
            }

            string names = string.Join(", ", validChannels.Select(c => $"Ch {c + 1}"));
            if (stoppedEarly)
            {
                return TestOutcome.Ok($"Stopped channel playback of \"{inputName}\" after {elapsed.TotalSeconds:0.0}s.");
            }
            return TestOutcome.Ok(cycle
                ? $"Played each channel of the \"{inputName}\" recording in turn ({names}) through \"{outputName}\"."
                : $"Played {names} of the \"{inputName}\" recording through \"{outputName}\".");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Channel playback failed: {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Channel playback failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    /// <summary>How much longer than the sound itself playback may take before the output counts as stuck (a
    /// Bluetooth output can take a moment to start its link).</summary>
    private static readonly TimeSpan PlaybackSlack = TimeSpan.FromSeconds(3);

    /// <summary>Plays <paramref name="provider"/> on <paramref name="device"/> until it ends by itself or the stop
    /// token fires. Returns whether it was stopped early, and how long it ran. <paramref name="onStarted"/> runs
    /// once playback has been started.</summary>
    /// <exception cref="PlaybackFailedException">The output stopped by itself before the end — its stream reported
    /// an error (e.g. a Bluetooth headset dropped the link), or it stopped taking audio.</exception>
    private static (bool StoppedEarly, TimeSpan Elapsed) Play(MMDevice device, string outputName, ISampleProvider provider,
        TimeSpan expected, CancellationToken stop, Action? onStarted = null)
    {
        using var playbackStopped = new ManualResetEventSlim(false);
        Exception? error = null;
        int signalled;
        TimeSpan elapsed;

        using (var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 100))
        {
            output.Init(provider);
            output.PlaybackStopped += (_, e) =>
            {
                error = e.Exception;
                playbackStopped.Set();
            };

            var sw = Stopwatch.StartNew();
            output.Play();
            onStarted?.Invoke();
            signalled = WaitHandle.WaitAny(new[] { playbackStopped.WaitHandle, stop.WaitHandle }, expected + PlaybackSlack);
            try { output.Stop(); } catch { }
            elapsed = sw.Elapsed;
        }

        if (signalled == 1) return (true, elapsed);
        if (signalled == WaitHandle.WaitTimeout || error is not null)
        {
            throw new PlaybackFailedException(outputName, elapsed, error);
        }
        return (false, elapsed);
    }

    private static TestOutcome RecordOutputLoopback(string outputDeviceId, string? playbackOutputDeviceId, TimeSpan recordDuration, bool recordOnly, AudioTestSession session)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var sourceDevice = enumerator.GetDevice(outputDeviceId);
            string sourceName = SafeName(sourceDevice);

            byte[] capturedBytes;
            WaveFormat captureFormat;
            Exception? captureError = null;
            int signalled;
            TimeSpan elapsed;

            using (var buffer = new MemoryStream())
            using (var stopped = new ManualResetEventSlim(false))
            {
                using (var capture = new WasapiLoopbackCapture(sourceDevice))
                {
                    captureFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
                    capture.DataAvailable += (_, e) =>
                    {
                        if (e.BytesRecorded <= 0) return;
                        lock (buffer) buffer.Write(e.Buffer, 0, e.BytesRecorded);
                    };
                    capture.RecordingStopped += (_, e) =>
                    {
                        captureError = e.Exception;
                        stopped.Set();
                    };

                    var stop = session.CurrentStopToken;
                    capture.StartRecording();
                    var sw = Stopwatch.StartNew();
                    session.Report($"Loopback capture started on \"{sourceName}\" ({FormatText(captureFormat)})");

                    var handles = new WaitHandle[] { stopped.WaitHandle, stop.WaitHandle };
                    signalled = WaitHandle.WaitAny(handles, recordDuration);
                    elapsed = sw.Elapsed;
                    try { capture.StopRecording(); } catch { }
                    stopped.Wait(TimeSpan.FromSeconds(2));
                }

                lock (buffer) capturedBytes = buffer.ToArray();
            }

            if (captureError is not null)
            {
                return TestOutcome.Fail($"Loopback capture on \"{sourceName}\" stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(captureError)}.");
            }
            if (signalled == 0 && capturedBytes.Length == 0)
            {
                return TestOutcome.Fail($"Loopback capture on \"{sourceName}\" ended with no audio.");
            }
            if (capturedBytes.Length == 0)
            {
                return TestOutcome.Ok($"Loopback capture on \"{sourceName}\" finished — no audio was playing on this output.");
            }

            var take = ToTake(capturedBytes, captureFormat, CaptureMode.Loopback);
            session.SetModeTakes([take], new Dictionary<CaptureMode, string>());

            if (recordOnly)
            {
                return TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s of loopback audio from \"{sourceName}\" ({FormatText(captureFormat)}).");
            }

            var playStop = session.BeginPhase(AudioTestPhase.PlayingBack);
            session.SetPlayingMode(CaptureMode.Loopback);
            using var playbackDevice = playbackOutputDeviceId is not null
                ? enumerator.GetDevice(playbackOutputDeviceId)
                : enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string playbackName = SafeName(playbackDevice);
            var mix = GetMixFormat(playbackDevice);
            var source = ConvertToMixFormat(new TakeSampleProvider(take), mix);
            var (stoppedEarly, _) = Play(playbackDevice, playbackName, source, take.Duration, playStop,
                () => session.Report($"Loopback playback started on \"{playbackName}\""));
            session.SetPlayingMode(null);

            return stoppedEarly
                ? TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s from \"{sourceName}\" (playback stopped early).")
                : TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s from \"{sourceName}\" and played it back on \"{playbackName}\".");
        }
        catch (PlaybackFailedException ex)
        {
            session.SetPlayingMode(null);
            return TestOutcome.Fail($"Loopback playback failed: {ex.Message}.");
        }
        catch (Exception ex)
        {
            session.SetPlayingMode(null);
            return TestOutcome.Fail($"Loopback capture failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    private static TestOutcome RecordAppLoopback(int processId, string appName, string? playbackOutputDeviceId, TimeSpan recordDuration, bool recordOnly, AudioTestSession session)
    {
        try
        {
            byte[] capturedBytes;
            WaveFormat captureFormat;
            Exception? captureError = null;
            int signalled;
            TimeSpan elapsed;

            using (var buffer = new MemoryStream())
            using (var stopped = new ManualResetEventSlim(false))
            {
                using (var capture = new ProcessLoopbackCapture(processId, ProcessLoopbackMode.IncludeTargetProcessTree))
                {
                    captureFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
                    capture.DataAvailable += (data, count) =>
                    {
                        if (count <= 0) return;
                        lock (buffer) buffer.Write(data, 0, count);
                    };
                    capture.Stopped += ex =>
                    {
                        captureError = ex;
                        stopped.Set();
                    };

                    var stop = session.CurrentStopToken;
                    capture.Start();
                    var sw = Stopwatch.StartNew();
                    session.Report($"Per-app capture started for {appName} (PID {processId}, {FormatText(captureFormat)})");

                    var handles = new WaitHandle[] { stopped.WaitHandle, stop.WaitHandle };
                    signalled = WaitHandle.WaitAny(handles, recordDuration);
                    elapsed = sw.Elapsed;
                    try { capture.Stop(); } catch { }
                    stopped.Wait(TimeSpan.FromSeconds(2));
                }

                lock (buffer) capturedBytes = buffer.ToArray();
            }

            if (captureError is not null)
            {
                return TestOutcome.Fail($"Per-app capture for \"{appName}\" stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(captureError)}.");
            }
            if (signalled == 0 && capturedBytes.Length == 0)
            {
                return TestOutcome.Fail($"Per-app capture for \"{appName}\" ended with no audio.");
            }
            if (capturedBytes.Length == 0)
            {
                return TestOutcome.Ok($"Per-app capture for \"{appName}\" finished — no audio was produced by that app.");
            }

            var take = ToTake(capturedBytes, captureFormat, CaptureMode.AppLoopback);
            session.SetModeTakes([take], new Dictionary<CaptureMode, string>());

            if (recordOnly)
            {
                return TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s from \"{appName}\" ({FormatText(captureFormat)}).");
            }

            var playStop = session.BeginPhase(AudioTestPhase.PlayingBack);
            session.SetPlayingMode(CaptureMode.AppLoopback);
            using var enumerator = new MMDeviceEnumerator();
            using var playbackDevice = playbackOutputDeviceId is not null
                ? enumerator.GetDevice(playbackOutputDeviceId)
                : enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string playbackName = SafeName(playbackDevice);
            var mix = GetMixFormat(playbackDevice);
            var source = ConvertToMixFormat(new TakeSampleProvider(take), mix);
            var (stoppedEarly, _) = Play(playbackDevice, playbackName, source, take.Duration, playStop,
                () => session.Report($"Per-app playback started on \"{playbackName}\""));
            session.SetPlayingMode(null);

            return stoppedEarly
                ? TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s from \"{appName}\" (playback stopped early).")
                : TestOutcome.Ok($"Captured {take.Duration.TotalSeconds:0.1} s from \"{appName}\" and played it back on \"{playbackName}\".");
        }
        catch (PlaybackFailedException ex)
        {
            session.SetPlayingMode(null);
            return TestOutcome.Fail($"Per-app playback failed: {ex.Message}.");
        }
        catch (Exception ex)
        {
            session.SetPlayingMode(null);
            return TestOutcome.Fail($"Per-app capture failed: {AudioErrorText.Describe(ex)}.");
        }
    }

    private static TestOutcome PlayRawTestSound(string outputDeviceId, AudioTestSession session)
    {
        const int ShareModeShared = 0;
        const int StreamFlagsEventCallback = 0x00040000;
        const uint BufferFlagsSilent = 2;

        string outputName = NameOf(outputDeviceId);
        IAudioClient2Native? client = null;
        IAudioRenderClientNative? renderClient = null;
        EventWaitHandle? waitEvent = null;
        IntPtr mixPtr = IntPtr.Zero;

        try
        {
            client = AudioClient2Activator.Activate(outputDeviceId);
            var props = new AudioClientPropertiesNative
            {
                Size = Marshal.SizeOf<AudioClientPropertiesNative>(),
                IsOffload = 0,
                Category = Interop.AudioStreamCategory.Other,
                Options = AudioClientStreamOptionFlags.Raw,
            };
            Marshal.ThrowExceptionForHR(client.SetClientProperties(ref props));

            Marshal.ThrowExceptionForHR(client.GetMixFormat(out mixPtr));
            ushort extra = (ushort)Marshal.ReadInt16(mixPtr, 16);
            int totalBytes = 18 + extra;
            var rawFmtBytes = new byte[totalBytes];
            Marshal.Copy(mixPtr, rawFmtBytes, 0, totalBytes);
            var format = EndpointFormat.Parse(rawFmtBytes)
                ?? throw new NotSupportedException("Endpoint mix format is not PCM or IEEE float.");

            Marshal.ThrowExceptionForHR(client.Initialize(ShareModeShared, StreamFlagsEventCallback, 0, 0, mixPtr, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(client.GetBufferSize(out uint bufferFrames));

            var activeEffects = TryGetRenderEffects(client);

            waitEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
            Marshal.ThrowExceptionForHR(client.SetEventHandle(waitEvent.SafeWaitHandle.DangerousGetHandle()));

            Guid iidRender = typeof(IAudioRenderClientNative).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iidRender, out object serviceObj));
            renderClient = (IAudioRenderClientNative)serviceObj;

            var music = TestMusic.Create(WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels));
            int frameBytes = SampleFormatEncoder.FrameSizeBytes(format);
            var floatBuf = new float[bufferFrames * format.Channels];
            var byteBuf = new byte[bufferFrames * frameBytes];

            bool finished = FillExclusiveBuffer(renderClient, music, format, bufferFrames, floatBuf, byteBuf, out _);

            var stop = session.CurrentStopToken;
            var handles = new WaitHandle[] { waitEvent, stop.WaitHandle };
            Marshal.ThrowExceptionForHR(client.Start());
            var sw = Stopwatch.StartNew();

            string effectsSummary = activeEffects is null ? "effects not queried"
                : activeEffects.Count == 0 ? "no active render effects"
                : $"active effects: {string.Join(", ", activeEffects)}";
            session.Report($"Raw playback started ({format.Label}, {effectsSummary})");

            bool stoppedEarly = false;
            uint silentFrames = 0;

            while (true)
            {
                int signalled = WaitHandle.WaitAny(handles, TimeSpan.FromSeconds(2));
                if (signalled == 1)
                {
                    stoppedEarly = true;
                    break;
                }
                if (signalled == WaitHandle.WaitTimeout)
                {
                    throw new PlaybackFailedException(outputName, sw.Elapsed, null);
                }

                Marshal.ThrowExceptionForHR(client.GetCurrentPadding(out uint padding));
                uint avail = bufferFrames > padding ? bufferFrames - padding : 0;
                if (avail == 0) continue;

                if (finished)
                {
                    Marshal.ThrowExceptionForHR(renderClient.GetBuffer(avail, out _));
                    Marshal.ThrowExceptionForHR(renderClient.ReleaseBuffer(avail, BufferFlagsSilent));
                    silentFrames += avail;
                    if (silentFrames >= bufferFrames) break;
                }
                else
                {
                    finished = FillExclusiveBuffer(renderClient, music, format, avail, floatBuf, byteBuf, out _);
                }
            }

            client.Stop();
            var elapsed = sw.Elapsed;
            return stoppedEarly
                ? TestOutcome.Ok($"Raw playback on \"{outputName}\" ({format.Label}) stopped after {elapsed.TotalSeconds:0.0} s.")
                : TestOutcome.Ok($"Raw playback succeeded on \"{outputName}\" ({format.Label}; {effectsSummary}).");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Raw playback failed on \"{outputName}\": {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Raw playback failed on \"{outputName}\": {AudioErrorText.Describe(ex)}.");
        }
        finally
        {
            if (client is not null) { try { client.Stop(); } catch { } }
            if (renderClient is not null) Marshal.ReleaseComObject(renderClient);
            if (client is not null) Marshal.ReleaseComObject(client);
            waitEvent?.Dispose();
            if (mixPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixPtr);
        }
    }

    private static IReadOnlyList<string>? TryGetRenderEffects(IAudioClient2Native client)
    {
        IAudioEffectsManagerNative? mgr = null;
        IntPtr ptr = IntPtr.Zero;
        try
        {
            Guid iid = typeof(IAudioEffectsManagerNative).GUID;
            if (client.GetService(ref iid, out object obj) != 0) return null;
            mgr = (IAudioEffectsManagerNative)obj;
            if (mgr.GetAudioEffects(out ptr, out uint count) != 0) return null;
            var active = new List<string>();
            int elemSize = Marshal.SizeOf<AudioEffectNative>();
            for (int i = 0; i < count; i++)
            {
                var eff = Marshal.PtrToStructure<AudioEffectNative>(IntPtr.Add(ptr, i * elemSize));
                if (eff.State != 0) active.Add(AudioEffectNames.Describe(eff.Id));
            }
            return active;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
            if (mgr is not null) Marshal.ReleaseComObject(mgr);
        }
    }

    private static TestOutcome PlayExclusiveTestSound(string outputDeviceId, EndpointFormat format, AudioTestSession session)
    {
        const int ShareModeExclusive = 1;
        const int StreamFlagsEventCallback = 0x00040000;
        const uint BufferFlagsSilent = 2;

        string outputName = NameOf(outputDeviceId);
        IAudioClient2Native? client = null;
        IAudioRenderClientNative? renderClient = null;
        EventWaitHandle? waitEvent = null;
        IntPtr formatPtr = IntPtr.Zero;

        try
        {
            byte[] formatBytes = format.ToBytes();
            formatPtr = Marshal.AllocCoTaskMem(formatBytes.Length);
            Marshal.Copy(formatBytes, 0, formatPtr, formatBytes.Length);

            client = AudioClient2Activator.Activate(outputDeviceId);
            Marshal.ThrowExceptionForHR(client.GetDevicePeriod(out long defaultPeriod, out _));
            long period = defaultPeriod > 0 ? defaultPeriod : 100_000; // fallback 10 ms

            int hr = client.Initialize(ShareModeExclusive, StreamFlagsEventCallback, period, period, formatPtr, IntPtr.Zero);
            if (hr == AudioErrorText.BufferSizeNotAligned)
            {
                // Official WASAPI exclusive-mode retry: ask the driver for its aligned frame count, compute the exact
                // 100-ns period, release and re-activate IAudioClient, then re-initialize.
                Marshal.ThrowExceptionForHR(client.GetBufferSize(out uint alignedFrames));
                period = SampleFormatEncoder.AlignedPeriod100Ns(alignedFrames, format.SampleRate);
                Marshal.ReleaseComObject(client);
                client = null;
                client = AudioClient2Activator.Activate(outputDeviceId);
                hr = client.Initialize(ShareModeExclusive, StreamFlagsEventCallback, period, period, formatPtr, IntPtr.Zero);
            }
            Marshal.ThrowExceptionForHR(hr);

            Marshal.ThrowExceptionForHR(client.GetBufferSize(out uint bufferFrames));
            waitEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
            Marshal.ThrowExceptionForHR(client.SetEventHandle(waitEvent.SafeWaitHandle.DangerousGetHandle()));

            Guid iidRender = typeof(IAudioRenderClientNative).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iidRender, out object serviceObj));
            renderClient = (IAudioRenderClientNative)serviceObj;

            var music = TestMusic.Create(WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels));
            int frameBytes = SampleFormatEncoder.FrameSizeBytes(format);
            var floatBuf = new float[bufferFrames * format.Channels];
            var byteBuf = new byte[bufferFrames * frameBytes];

            // Pre-fill the initial exclusive buffer before starting the clock.
            bool finished = FillExclusiveBuffer(renderClient, music, format, bufferFrames, floatBuf, byteBuf, out _);

            var stop = session.CurrentStopToken;
            var handles = new WaitHandle[] { waitEvent, stop.WaitHandle };
            Marshal.ThrowExceptionForHR(client.Start());
            var sw = Stopwatch.StartNew();
            double periodMs = period / 10_000.0;
            session.Report($"Exclusive playback started ({format.Label}, buffer {bufferFrames} frames / {periodMs:0.#} ms)");

            bool stoppedEarly = false;
            int trailingSilentBuffers = 0;

            while (true)
            {
                int signalled = WaitHandle.WaitAny(handles, TimeSpan.FromSeconds(2));
                if (signalled == 1)
                {
                    stoppedEarly = true;
                    break;
                }
                if (signalled == WaitHandle.WaitTimeout)
                {
                    throw new PlaybackFailedException(outputName, sw.Elapsed, null);
                }

                if (finished)
                {
                    Marshal.ThrowExceptionForHR(renderClient.GetBuffer(bufferFrames, out _));
                    Marshal.ThrowExceptionForHR(renderClient.ReleaseBuffer(bufferFrames, BufferFlagsSilent));
                    trailingSilentBuffers++;
                    if (trailingSilentBuffers >= 2) break;
                }
                else
                {
                    finished = FillExclusiveBuffer(renderClient, music, format, bufferFrames, floatBuf, byteBuf, out _);
                }
            }

            client.Stop();
            var elapsed = sw.Elapsed;
            return stoppedEarly
                ? TestOutcome.Ok($"Exclusive-mode playback on \"{outputName}\" ({format.Label}) stopped after {elapsed.TotalSeconds:0.0} s.")
                : TestOutcome.Ok($"Exclusive-mode playback succeeded on \"{outputName}\" ({format.Label}, {bufferFrames} frames / {periodMs:0.#} ms).");
        }
        catch (PlaybackFailedException ex)
        {
            return TestOutcome.Fail($"Exclusive-mode test failed on \"{outputName}\" ({format.Label}): {ex.Message}.");
        }
        catch (Exception ex)
        {
            return TestOutcome.Fail($"Exclusive-mode test failed on \"{outputName}\" ({format.Label}): {AudioErrorText.Describe(ex)}.");
        }
        finally
        {
            if (client is not null) { try { client.Stop(); } catch { } }
            if (renderClient is not null) Marshal.ReleaseComObject(renderClient);
            if (client is not null) Marshal.ReleaseComObject(client);
            waitEvent?.Dispose();
            if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
        }
    }

    private static bool FillExclusiveBuffer(
        IAudioRenderClientNative renderClient,
        ISampleProvider source,
        EndpointFormat format,
        uint bufferFrames,
        float[] floatBuf,
        byte[] byteBuf,
        out int framesWritten)
    {
        int samplesNeeded = (int)bufferFrames * format.Channels;
        int read = source.Read(floatBuf, 0, samplesNeeded);
        if (read < samplesNeeded)
        {
            Array.Clear(floatBuf, read, samplesNeeded - read);
        }

        int bytes = SampleFormatEncoder.Encode(floatBuf.AsSpan(0, samplesNeeded), format, byteBuf);
        Marshal.ThrowExceptionForHR(renderClient.GetBuffer(bufferFrames, out IntPtr dataPtr));
        Marshal.Copy(byteBuf, 0, dataPtr, bytes);
        Marshal.ThrowExceptionForHR(renderClient.ReleaseBuffer(bufferFrames, 0));

        framesWritten = read / format.Channels;
        return read < samplesNeeded;
    }

    private static string FormatText(WaveFormat format) =>
        $"{format.SampleRate / 1000.0:0.###} kHz, {format.Channels} ch";

    /// <summary>First <paramref name="frames"/> of the mono test music for one channel: low-passed and re-levelled
    /// for an LFE channel, with short fades so cutting an excerpt doesn't click.</summary>
    private static float[] ChannelTestSignal(float[] music, int frames, int sampleRate, bool isLfe)
    {
        var signal = music[..frames];
        if (isLfe)
        {
            // Two cascaded 2nd-order low-pass stages at 120 Hz (the usual LFE crossover), then back to the clip's level.
            var stage1 = NAudio.Dsp.BiQuadFilter.LowPassFilter(sampleRate, 120, 0.707f);
            var stage2 = NAudio.Dsp.BiQuadFilter.LowPassFilter(sampleRate, 120, 0.707f);
            float peak = 1e-6f;
            for (int i = 0; i < signal.Length; i++)
            {
                signal[i] = stage2.Transform(stage1.Transform(signal[i]));
                peak = Math.Max(peak, Math.Abs(signal[i]));
            }
            float gain = 0.35f / peak;
            for (int i = 0; i < signal.Length; i++) signal[i] *= gain;
        }
        return WithFades(signal, sampleRate);
    }

    private static float[] WithFades(float[] signal, int sampleRate)
    {
        int fadeIn = Math.Min(signal.Length / 2, sampleRate / 100);   // 10 ms
        int fadeOut = Math.Min(signal.Length / 2, sampleRate * 3 / 100); // 30 ms
        for (int i = 0; i < fadeIn; i++) signal[i] *= (float)i / fadeIn;
        for (int i = 0; i < fadeOut; i++) signal[signal.Length - 1 - i] *= (float)i / fadeOut;
        return signal;
    }

    /// <summary>Converts raw captured bytes (in the capture's format) to an interleaved float take.</summary>
    internal static RecordedTake ToTake(byte[] bytes, WaveFormat format, CaptureMode mode = CaptureMode.Standard,
        IReadOnlyList<AudioEffectInfo>? effects = null, int glitches = 0, IReadOnlyList<int>? discontinuityFrames = null)
    {
        var sampleFormat = MicMonitorHelpers.ToSampleWaveFormat(format);
        if (sampleFormat.Encoding == WaveFormatEncoding.IeeeFloat && sampleFormat.BitsPerSample == 32)
        {
            int floatCount = bytes.Length / sizeof(float);
            var direct = new float[floatCount];
            Buffer.BlockCopy(bytes, 0, direct, 0, floatCount * sizeof(float));
            return new RecordedTake(direct, sampleFormat.Channels, sampleFormat.SampleRate, mode, effects, glitches, discontinuityFrames);
        }

        using var ms = new MemoryStream(bytes, writable: false);
        using var raw = new RawSourceWaveStream(ms, sampleFormat);
        var provider = raw.ToSampleProvider();
        var samples = new List<float>(bytes.Length / Math.Max(1, sampleFormat.BitsPerSample / 8));
        var buffer = new float[sampleFormat.Channels * 4096];
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < read; i++) samples.Add(buffer[i]);
        }
        return new RecordedTake(samples.ToArray(), sampleFormat.Channels, sampleFormat.SampleRate, mode, effects, glitches, discontinuityFrames);
    }

    private static WaveFormat GetMixFormat(MMDevice device)
    {
        using var client = device.AudioClient; // NAudio creates a fresh IAudioClient per access
        return client.MixFormat;
    }

    /// <summary>
    /// Adapts a recording to the output device's mix format. Shared-mode WASAPI rejects a stream whose channel
    /// count doesn't match the endpoint (E_INVALIDARG) — e.g. a 4-channel mic array played back on stereo speakers —
    /// so channels are matched first, then the sample rate if it differs.
    /// </summary>
    private static ISampleProvider ConvertToMixFormat(ISampleProvider source, WaveFormat mix)
    {
        if (source.WaveFormat.Channels != mix.Channels)
        {
            source = new ChannelMatchingSampleProvider(source, mix.Channels);
        }
        if (source.WaveFormat.SampleRate != mix.SampleRate)
        {
            source = new WdlResamplingSampleProvider(source, mix.SampleRate);
        }
        return source;
    }

    // Not NAudio's device.FriendlyName — see EndpointPropertyReader for why that's slow.
    private static string SafeName(MMDevice device) => NameOf(device.ID);

    private static string NameOf(string deviceId)
    {
        using var reader = new EndpointPropertyReader();
        return reader.TryGetString(deviceId, PropertyKeys.PKEY_Device_FriendlyName) ?? deviceId;
    }
}
