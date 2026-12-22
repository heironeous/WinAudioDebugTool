using System.Text;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;
using NAudio.Wave;

namespace AudioDeviceDebugger.Tests;

public class RegressionAuditTests
{
    [Fact]
    public void EventLog_setting_requested_is_shown_by_default_without_property_logging()
    {
        var log = new EventLogViewModel { SelectedDeviceOnly = false };
        Assert.False(log.RecordPropertyChanges);

        var now = DateTimeOffset.Now;
        log.Add(new AudioEvent
        {
            Timestamp = now,
            Kind = AudioEventKind.SettingRequested,
            Source = AudioEventSource.ThisApp,
            DeviceId = "dev-1",
            DeviceName = "Speakers",
            Detail = "Enhancements turned off",
        });

        Assert.Single(log.ShownEventsOldestFirst());
    }

    [Fact]
    public void EventLog_pause_mode_merges_bursts_and_clear_empties_paused_buffer()
    {
        var log = new EventLogViewModel { SelectedDeviceOnly = false, IsPaused = true };
        var t0 = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        AudioEvent Vol(DateTimeOffset ts, string detail) => new()
        {
            Timestamp = ts,
            Kind = AudioEventKind.VolumeChanged,
            Source = AudioEventSource.ThisApp,
            DeviceId = "dev-1",
            DeviceName = "Speakers",
            Detail = detail,
        };

        log.AddOrMerge(Vol(t0, "Volume 50% -> 55%"), "vol|dev-1", TimeSpan.FromSeconds(1), (_, inc) => inc);
        log.AddOrMerge(Vol(t0.AddMilliseconds(200), "Volume 50% -> 70%"), "vol|dev-1", TimeSpan.FromSeconds(1),
            (existing, inc) => existing with { Detail = inc.Detail });

        Assert.Equal("Resume (1)", log.PauseButtonText);

        // Unpausing flushes the single merged event rather than two separate unmerged entries.
        log.IsPaused = false;
        Assert.Single(log.Events);
        Assert.Equal(2, log.Events[0].Count);
        Assert.Equal("Volume 50% -> 70%", log.Events[0].Detail);
        Assert.Single(log.TakeUnsaved(null));

        // Clear() while paused must also drop buffered events so unpausing does not resurrect them.
        log.IsPaused = true;
        log.Add(Vol(t0.AddSeconds(5), "Volume 70% -> 80%"));
        Assert.Equal("Resume (1)", log.PauseButtonText);
        log.Clear();
        Assert.Equal("Resume", log.PauseButtonText);
        log.IsPaused = false;
        Assert.Empty(log.Events);
    }

    [Fact]
    public void DiagnosticRedactor_redacts_hash_delimited_usb_serials_bt_macs_and_bounded_machine_name()
    {
        var redactor = new DiagnosticRedactor(machineName: "PC", userName: "alice");

        string usbInterface = @"\\?\usb#vid_0b0e&pid_24ca&mi_00#7&1a2b3c4d&0&0000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}";
        string btInterface = @"\\?\bthhfenum#dev_a1b2c3d4e5f6#{6994ad04-93ef-11d0-a3cc-00a0c9223196}";
        string btLe = @"BTHLE\Dev_a1b2c3d4e5f6\8&1234";

        string redactedUsb = redactor.Redact(usbInterface);
        Assert.DoesNotContain("7&1a2b3c4d&0&0000", redactedUsb);
        Assert.Contains("<SERIAL-1>", redactedUsb);

        string redactedBt1 = redactor.Redact(btInterface);
        string redactedBt2 = redactor.Redact(btLe);
        Assert.DoesNotContain("a1b2c3d4e5f6", redactedBt1, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<BT-1>", redactedBt1);
        Assert.Contains("<BT-1>", redactedBt2);

        // Short hostname "PC" must not corrupt normal words like "PCM" or "RPC", only whole-word/path matches.
        string text = @"16-bit PCM on \\PC\Share and PC audio (RPC)";
        string redactedHost = redactor.Redact(text);
        Assert.Contains("16-bit PCM", redactedHost);
        Assert.Contains("(RPC)", redactedHost);
        Assert.Contains(@"\\<MACHINE>\Share", redactedHost);
        Assert.Contains("and <MACHINE> audio", redactedHost);
    }

    [Fact]
    public void AudioSnapshotService_Diff_detects_ExclusivePriority_and_handles_duplicate_or_null_keys()
    {
        var dev1 = new SnapshotDeviceState("id-1", "Speakers", AudioDirection.Output, DeviceConnectionState.Active,
            0.5f, false, null, ExclusiveAllowed: true, ExclusivePriority: true, EnhancementsEnabled: true);
        var dev1Updated = dev1 with { ExclusivePriority = false };

        var before = new AudioSetupSnapshot(
            DateTimeOffset.UtcNow,
            "Host",
            new SnapshotDefaults(null, null, null, null, null, null, null, null),
            DuckingPreference.DoNothing,
            new[] { dev1, dev1 }, // duplicate device ID
            new[]
            {
                new SnapshotAppRoute("App", null!, AudioDirection.Output, "id-1", "Speakers"),
                new SnapshotAppRoute("Spotify", @"C:\Apps\Spotify.exe", AudioDirection.Output, "id-1", "Speakers"),
                new SnapshotAppRoute("Spotify", @"c:\apps\spotify.exe", AudioDirection.Output, "id-1", "Speakers"),
            });

        var after = before with
        {
            Devices = new[] { dev1Updated },
            AppRoutes = new[]
            {
                new SnapshotAppRoute("Spotify", @"C:\Apps\Spotify.exe", AudioDirection.Output, "id-1", "Speakers"),
            },
        };

        var diffs = AudioSnapshotService.Diff(before, after);
        var prio = Assert.Single(diffs, d => d.Category == "Exclusive priority");
        Assert.Equal("On", prio.Before);
        Assert.Equal("Off", prio.After);
    }

    [Fact]
    public void AudioGlitchClassifier_ExtractEndpointIdFromUserData_finds_utf16_endpoint_id()
    {
        const string expected = "{0.0.0.00000000}.{12345678-1234-1234-1234-123456789abc}";
        byte[] prefix = [0x01, 0x00, 0x00, 0x00, 0x2A, 0x00, 0x00, 0x00];
        byte[] utf16 = Encoding.Unicode.GetBytes($"Endpoint={expected}\0");
        byte[] payload = [.. prefix, .. utf16];

        Assert.Equal(expected, AudioGlitchClassifier.ExtractEndpointIdFromUserData(payload));
        Assert.Null(AudioGlitchClassifier.ExtractEndpointIdFromUserData(new byte[32]));
    }

    [Fact]
    public void AudioTestService_ToTake_converts_ieee_float_and_pcm16_accurately()
    {
        float[] srcFloats = [0.25f, -0.5f, 0.75f, -0.125f];
        byte[] floatBytes = new byte[srcFloats.Length * sizeof(float)];
        Buffer.BlockCopy(srcFloats, 0, floatBytes, 0, floatBytes.Length);

        var floatTake = AudioTestService.ToTake(floatBytes, WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2), CaptureMode.Loopback);
        Assert.Equal(2, floatTake.Channels);
        Assert.Equal(48_000, floatTake.SampleRate);
        Assert.Equal(CaptureMode.Loopback, floatTake.Mode);
        Assert.Equal(srcFloats, floatTake.Interleaved);

        short[] pcm16 = [16384, -16384];
        byte[] pcmBytes = new byte[pcm16.Length * sizeof(short)];
        Buffer.BlockCopy(pcm16, 0, pcmBytes, 0, pcmBytes.Length);

        var pcmTake = AudioTestService.ToTake(pcmBytes, new WaveFormat(16_000, 16, 1), CaptureMode.Standard);
        Assert.Equal(2, pcmTake.Interleaved.Length);
        Assert.InRange(pcmTake.Interleaved[0], 0.49f, 0.51f);
        Assert.InRange(pcmTake.Interleaved[1], -0.51f, -0.49f);
    }

    [Fact]
    public async Task AudioTestSession_handles_phase_transitions_stop_and_post_completion_stop()
    {
        using var phase1Gate = new ManualResetEventSlim(false);
        using var phase2Gate = new ManualResetEventSlim(false);
        var phases = new List<AudioTestPhase>();
        var channels = new List<int?>();

        var session = new AudioTestSession(AudioTestPhase.Recording, s =>
        {
            s.SetChannel(0);
            phase1Gate.Set();
            s.CurrentStopToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            var phase2Token = s.BeginPhase(AudioTestPhase.PlayingBack);
            s.SetChannel(null);
            phase2Gate.Set();
            Assert.False(phase2Token.IsCancellationRequested);
            phase2Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            return TestOutcome.Ok("done");
        });

        session.PhaseChanged += (_, p) => phases.Add(p);
        session.ChannelChanged += (_, c) => channels.Add(c);

        Assert.True(phase1Gate.Wait(TimeSpan.FromSeconds(5)));
        session.Stop(); // ends phase 1 only
        Assert.True(phase2Gate.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(AudioTestPhase.PlayingBack, session.Phase);
        session.Stop(); // ends phase 2

        var outcome = await session.Completion;
        Assert.True(outcome.Success);
        Assert.Contains(AudioTestPhase.PlayingBack, phases);

        // Calling Stop() after completion must not throw ObjectDisposedException.
        session.Stop();
    }

    [Fact]
    public void TestSignalGenerator_validates_sample_rate_and_low_passes_lfe_pink_noise()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TestSignalGenerator.GenerateSineMono(0, 1000, TimeSpan.FromSeconds(0.1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => TestSignalGenerator.GenerateLogSweepMono(-1, 20, 20000, TimeSpan.FromSeconds(0.1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => TestSignalGenerator.GeneratePinkNoiseMono(0, TimeSpan.FromSeconds(0.1)));

        var normal = new SpeakerChannel(0, "FL", "Front Left", IsLfe: false);
        var lfe = new SpeakerChannel(3, "LFE", "Subwoofer", IsLfe: true);
        float[] normalPink = TestSignalGenerator.GenerateChannelMono(OutputTestSignal.PinkNoise, 48_000, TimeSpan.FromSeconds(0.5), normal, 6);
        float[] lfePink = TestSignalGenerator.GenerateChannelMono(OutputTestSignal.PinkNoise, 48_000, TimeSpan.FromSeconds(0.5), lfe, 6);

        // Low-passed LFE pink noise must have much lower high-frequency energy (estimated via mean squared first difference) than full-range pink noise.
        static double HighFreqRatio(float[] s)
        {
            double diffSq = 0, sigSq = 0;
            for (int i = 1; i < s.Length; i++)
            {
                double d = s[i] - s[i - 1];
                diffSq += d * d;
                sigSq += (double)s[i] * s[i];
            }
            return diffSq / Math.Max(sigSq, 1e-12);
        }

        Assert.True(HighFreqRatio(lfePink) < HighFreqRatio(normalPink) * 0.25);
    }

    [Fact]
    public void PropertiesPanelViewModel_separates_key_label_and_raw_key_with_space()
    {
        var vm = new PropertiesPanelViewModel
        {
            AllProperties = new[]
            {
                new PropertyEntry
                {
                    Name = "Friendly Name",
                    Value = "Speakers",
                    RawValue = "Speakers",
                    RawKey = "{a45c254e-df1c-4efd-8020-67d146a850e0},14",
                    Symbol = "PKEY_Device_FriendlyName",
                },
                new PropertyEntry
                {
                    Name = "{00000000-0000-0000-0000-000000000000},99",
                    Value = "42",
                    RawValue = "42",
                    RawKey = "{00000000-0000-0000-0000-000000000000},99",
                },
            },
        };

        string copied = vm.FormatShownForCopy();
        string[] lines = copied.Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("\tPKEY_Device_FriendlyName {a45c254e-df1c-4efd-8020-67d146a850e0},14", lines[0]);
        Assert.EndsWith("\t{00000000-0000-0000-0000-000000000000},99", lines[1]);
    }
}
