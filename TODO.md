# TODO — Windows Audio Device Debugger

Open work as one prioritized list, **highest priority first**. Check off items (`[x]`) as they are implemented; once a feature or group is complete, move finished items to [planning/DONE-TODO.md](planning/DONE-TODO.md). Implementation and verification notes for the larger features live in [docs/design-notes.md](docs/design-notes.md).

- **Section 1** covers immediate code-level bugs and COM/runtime stability fixes to land first as a clean foundation.
- **Sections 2–5** are the primary product focus in priority order, with the call-mode bandwidth analysis and latency metrics nested as prerequisites under Section 5 (Pre-call check), merged with closely related capability improvements.
- **Sections 6–14** cover the diagnostic report, daily-use UX polish, hardware/privacy/testing additions, architecture/performance refactors, property naming, and release/engineering chores.

Each larger feature needs a short spec (like Section 5's bandwidth analysis and Section 6 below) before it is built. If you'd like to work on one, please open an issue first to discuss it. Each feature lands as its own commit, with this file (and `README.md`, if user-visible) updated in the same commit. Features that need administrator rights mark their controls with `AdminOnly.IsRequired` (see [docs/design-notes.md](docs/design-notes.md), "Administrator rights").

---

## 1. Bug fixes & COM / runtime stability
Immediate correctness and safety fixes found in the current codebase.

- [x] **Stop releasing the `MMDeviceEnumerator` COM singleton RCW.** Remove `Marshal.ReleaseComObject` on the `CLSID_MMDeviceEnumerator` singleton in `Interop/AudioClient2.cs` (`AudioClient2Activator.Activate`) and `Interop/EndpointPropertyReader.cs` (`Dispose`) — matching `BluetoothAudioControl.cs` and `DeviceTopology.cs` — so releasing a transient helper can never detach NAudio's shared RCW.
- [x] **Dispose `device.AudioClient` in `DeviceDetailsService`.** Wrap `device.AudioClient` in `using` inside `TryGetSharedModeFormat` and `TryGetExclusiveModeFormat` (currently 3 `AudioClient` COM wrappers leak to GC on every device selection).
- [x] **Report mid-recording disconnects in `ModeCapture` (A/B recordings).** Propagate failing `HRESULT`s (e.g., `AUDCLNT_E_DEVICE_INVALIDATED`, `AUDCLNT_E_RESOURCES_INVALIDATED`) from `ModeCapture.Drain()` instead of returning silently, so dropped Bluetooth/USB mics fail with a clear reason via `AudioErrorText.Describe` just like the plain mic test.
- [x] **Surface failed mic-meter capture opens.** Instead of swallowing exceptions in `LevelMeterService.Monitor.SetCaptureStreamOpen` (exclusive-mode lock, Windows mic privacy denial), surface the failure in the header card/status bar and log it so a flat 0 dB meter explains *why* it cannot open the mic.
- [x] **Fix shutdown, timer, and threading edge cases.**
  - Stop `_settingsReread` in `MainViewModel.Dispose()` and cancel in-flight `PrimeMicAfterConnectAsync` and `LoadSelectedDevice*` tasks on exit (so background tasks don't touch a disposed `DeviceDetailsService._enumerator`).
  - Make `_openSidePanel` thread-safe (or pass state safely) where `MainViewModel.OnEndpointNotified` reads it on the Core Audio notification thread.
  - Dispose `_wake` (`AutoResetEvent`) in `AudioSessionService.Dispose()`, and ensure `AudioSessionService.SetVolume` refreshes sessions if a newly created session isn't in the cached collection yet.
  - Unsubscribe `SystemEvents.UserPreferenceChanged` on `Application.Exit` in `ThemeManager`.
- [x] **Bound long-running memory growth.**
  - Prune stale entries from `EventLogViewModel._mergeTargets` (e.g., older than the max merge window) so long sessions with property logging enabled don't accumulate keys indefinitely.
  - Cap or offer a "Clear recordings" action for `MainViewModel._takes` (uncompressed 32-bit float buffers kept per device/mode until exit).
- [x] **Multi-instance safety & crash logging.**
  - Enforce single-instance (focusing the running window on second launch, with an optional `--new-instance` flag) and/or resilient file locking in `EventLogFile` so two copies can't collide writing the same daily `events-YYYY-MM-DD.log` or fight over mic priming.
  - Hook `AppDomain.CurrentDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` in `App.xaml.cs` and write crash details to `%LOCALAPPDATA%\AudioDeviceDebugger`.

---

## 2. Audio control centre
Manage what Windows hides several menus deep. Per-app routing, per-app volume and mute, endpoint settings (format, exclusive mode, enhancements: the Settings tab), communications ducking, and hardware controls (device topology) are done (see [planning/DONE-TODO.md](planning/DONE-TODO.md)).

- [x] **Cross-device "All apps" mixer & routing view.** Add an **All devices** toggle in the Processes tab so you can immediately see every app streaming or holding a mic across *all* endpoints (with volume, mute, live peak, and per-app output/input routing in one place).
- [x] **Log per-app volume and mute changes.** Record Processes-tab volume/mute edits in the Events timeline with the same burst-merging as device volume drags.
- [x] **Surface Console vs. Multimedia default role divergence.** Check `Role.Console` alongside `Role.Multimedia` in `DeviceEnumerationService` so the UI shows when Windows has different devices assigned to Console and Multimedia.
- [x] **Per-channel volume balance & imbalance warning.** Expose per-channel levels (`IAudioEndpointVolume::GetChannelVolumeLevelScalar` / `SetChannelVolumeLevelScalar`) in the Settings tab and flag accidental L/R channel imbalances.
- [x] **Windows Audio Services health & restart (`AdminOnly`).** Show `Audiosrv` and `AudioEndpointBuilder` service status and offer a **Restart Windows Audio Services** button marked with `AdminOnly.IsRequired` (the first `AdminOnly` control).
- [x] **Remove stale "Not present" ghost endpoints (`AdminOnly`).** Allow uninstalling dead/phantom audio endpoints when dozens of old USB headsets clutter Windows.
- [x] **Quick Windows settings shortcuts.** Add menu/toolbar shortcuts to open `mmsys.cpl` (Sound control panel), `ms-settings:sound`, `ms-settings:privacy-microphone`, `ms-settings:bluetooth`, and Device Manager for the selected device.
- [x] **Spatial sound mode** (Off / Windows Sonic / Dolby Atmos …) in the Settings tab. Read via the WinRT `Windows.Media.Audio.SpatialAudioDeviceConfiguration` API (`Interop/SpatialAudioConfig.cs`) showing active/default spatial sound format and supported encoders, with a shortcut to Windows Sound settings (Windows restricts programmatic changes to the OS Settings shell / owning codec app).
- [x] **Hardware controls on more hardware.** Added per-channel `SetLevel` fallback when a driver rejects `SetLevelUniform` and coarse discrete-step snapping (`TickFrequency` / `LargeStepDb`) for Mic Boost nodes (e.g. 0 / +10 / +20 / +30 dB), plus Loudness/AGC unit tests; real-hardware verification on a Realtek line-in/front-panel mic and a USB headset with AGC is tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- [x] **Play on several outputs at once** (idea, 2026-11-30). Hear the same sound on more than one device, e.g., the laptop speakers *and* the Jabra.
  - **Everything:** all apps (Webex, the browser, …) on both devices via WASAPI loopback (`Services/MultiOutputService.cs`, Processes tab **Also play on…** button).
  - **Bonus, one app only:** only that app plays on both, while others stay on their own device (Windows 10 2004+ process loopback via `Interop/ProcessLoopback.cs`, Processes tab per-app route menu **Also play on…**).
  - Includes configurable sync delay (0–400 ms `DelaySampleProvider`), automatic resampling and channel matching, and an acoustic echo warning when mirroring a call app.

---

## 3. Reliability monitoring & background watchdog
"Why did my audio break?"

- [x] **System tray mode & background operation.**
  - Optional **Minimize to tray** / **Close to tray** and optional **Start with Windows** (`--minimized` via HKCU Run key, `Services/BackgroundPreferences.cs`), so the event timeline and **Prime mic on connect** work all day without keeping the window open.
  - Native Win32 `Shell_NotifyIconW` tray icon (`Interop/TrayIcon.cs`) with right-click context menu for quick Default / Comms switching and Mute, plus single-instance window restore.
  - Optional Windows notifications for anomalies (`Services/AudioAnomalyDetector.cs`: unexpected default-device hijack by an HDMI monitor waking from sleep, or a mic/output dropping mid-stream).
- [x] **In-app historical event log browser.** Added **History…** (load any saved day or all 14 days without interrupting live recording, with a "Back to live" banner) and **Log folder** buttons in the Events tab, backed by JSON Lines parsing in `EventLogExporter` / `EventLogFile`.
- [x] **Glitch detection (`AdminOnly`).** Real-time ETW consumer (`Services/AudioGlitchMonitor.cs`) subscribing to `Microsoft-Windows-Audio` (`{AE4BD3BE-F36F-45B6-8D21-BDD6FB832853}`), decoding metadata via `tdh.dll`, counting dropouts per device/app, and logging burst-merged `Glitch` entries on the Events timeline via an `AdminOnly.IsRequired` **Monitor glitches** toggle.
- [x] **Correlate with Windows system logs.** Added `Services/WindowsSystemLogService.cs` (`wevtapi.dll` XPath query over the Windows `System` log for Bluetooth, USB, Power/Sleep, PnP, and Audio Service events) with automatic ±15 s correlation hints against audio drops and a **System logs…** menu in the Events tab.
- [x] **Long-term reliability stats per device.** Added `Services/ReliabilityStatsService.cs` summarizing per-device disconnects/day, stream resets/glitches, time spent in call mode (paired mic sessions), and default switches across all persisted daily log files + live session, accessible from the **Stats** button in the Events tab with one-click copy.

---

## 4. Seeing the signal: loopback, analysis & richer testing

- [x] **Selectable playback output for mic tests & A/B playback.** Exposed `PlaybackOutputDeviceId` via the **Play on: Default output ▾** selector in the Raw recording tab, wired into `StartRecordAndPlayback`, `StartModeComparison`, `StartTakePlayback`, and `StartChannelPlayback`, with automatic fallback to Windows default if the chosen output disconnects.
- [x] **Export A/B recordings as WAV.** Added `Services/TakeWavExporter.cs` (16-bit PCM WAV export via per-take **WAV** buttons), configurable recording duration (`3 s` / `5 s` / `10 s` / `Manual stop`), and a **Record only** checkbox (skips automatic playback) in the Raw recording tab.
- [x] **Waveform view & glitch/clip markers for takes.** Added `Services/WaveformAnalyzer.cs`, `RecordedTake.DiscontinuityFrames` (from `ModeCapture`), and `Views/WaveformView.cs` embedded in every Raw / Call / Standard take row to visually compare noise floor, clipping spikes (red), silence gaps (shaded), and WASAPI discontinuity markers (dashed amber).
- [x] **Live mic monitoring ("Listen to this device" / sidetone).** Low-latency event-driven WASAPI capture→render toggle (`Services/MicMonitorService.cs`) in the **Device Settings** tab routing the selected mic to a chosen output with 0–150% monitor level, speaker feedback warning, and automatic resume across Format/Enhancements edits.
- [x] **Exclusive-mode playback test.** Added `Services/SampleFormatEncoder.cs` (16/24/24-in-32/32 PCM + float encoding and `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` period alignment) and `AudioTestService.StartExclusiveTestSound` via `IAudioClient2Native`/`IAudioRenderClientNative`, exposed via **Test exclusive playback ▾** in **Device Settings → Exclusive mode** so you can verify an output genuinely opens and plays in exclusive mode at any chosen format.
- [x] **Loopback capture of outputs** (WASAPI loopback): added `CaptureMode.Loopback` and `AudioTestService.StartOutputLoopbackCapture` in the **Capture** tab (formerly **Raw recording**, now enabled for active outputs too) with waveform view, WAV export, configurable duration, Record only, and playback.
- [x] **Per-app capture** (process loopback, Windows 10 2004+): added `CaptureMode.AppLoopback`, `AudioTestService.StartAppLoopbackCapture` (via `ProcessLoopbackCapture`), and **Record \<app\> only…** in the Processes tab's per-app route menu, landing in the **Capture** tab's **App capture** row with waveform, playback, and WAV export.
- [x] **Raw playback path.** Added `AudioTestService.StartRawTestSound` (`IAudioClient2::SetClientProperties` with `AUDCLNT_STREAMOPTIONS_RAW`, plus `IAudioEffectsManager` active-effect readback on Windows 11), exposed via **Test raw playback** in **Device Settings → Audio enhancements** for active outputs.
- [ ] **Live spectrum / spectrogram** for any device, generalizing Section 5's planned `SpectrumView` (with live narrowband / wideband / fullband call-mode badge).

---

## 5. Pre-call check
One button that answers "am I ready for this meeting?" with a short green / yellow / red checklist for non-experts.

- [ ] **Default & mute check:** Is the right mic/speaker the comms default, active, unmuted (both endpoint and hardware mute node), and at a sensible volume?
- [ ] **Windows Microphone Privacy check:** Read `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone` (and `NonPackaged`) to immediately warn if Windows privacy settings block desktop apps.
- [ ] **Dead-mic / hardware-mute detection:** Distinguish all-zero digital buffers (boom-up mute, inline hardware mute, privacy block) from real room noise.
- [ ] **Level & bandwidth check:** Is the speech level healthy, and is the bandwidth wideband or better (bandwidth analysis, below)?
- [ ] **Acoustic echo path check:** Play a short chirp and check whether the mic picks it up (acoustic coupling).
- [ ] **Call-mode, exclusive-lock & latency check:** Is the headset already in call mode (via active mic sessions), is another app holding an exclusive lock, and what is the round-trip latency (below)?
- [ ] **Mic quality metrics:** After a mic test, report noise floor, signal-to-noise ratio (SNR), clipped sample count, and DC offset alongside the bandwidth verdict.

### Needs first: call-mode detection from a recording (specified)
Goal: after a mic test, report the *audio bandwidth* actually reaching Windows, which shows the Bluetooth codec in use even through a USB dongle, where Windows sees no format change.

- **Background:**
  - Typical bandwidth limits:

    | Mode | Sample rate | Bandwidth |
    |---|---|---|
    | Narrowband call (HFP CVSD) | 8 kHz | ≈ 4 kHz |
    | Wideband call (HFP mSBC) | 16 kHz | ≈ 8 kHz |
    | Super-wideband (LE Audio LC3 at 32 kHz) | 32 kHz | ≈ 16 kHz |
    | Full band (wired/USB mics, laptop arrays) | — | ≈ 20 kHz |

  - A Bluetooth headset *mic* only works in a call codec, so for headset mics this tells narrowband from wideband or better call quality.
  - The headset's *playback* degradation can't be measured directly (we can't record what the headset plays); it is inferred from active mic sessions instead (mic open ⇒ dongle switches to call mode).
  - The endpoint's own sample rate caps the result (Nyquist = rate / 2). A 16 kHz endpoint can never show more than 8 kHz, so the report must say "limited by the device format" rather than "call mode".
- [ ] **Analysis (`Services/BandwidthAnalyzer.cs`).** Pure, unit-testable function: `Analyze(RecordedTake take) → BandwidthResult`.
  - Mix channels to mono or analyse the loudest channel.
  - Average the power spectrum over the recording (Welch's method): 4,096-point FFT frames (`NAudio.Dsp.FastFourierTransform`), Hann window, 50% overlap.
  - **Signal frames only:** skip frames whose RMS is below `median frame + 10 dB` (silence / room noise); require ≥ ~1 s of active frames, else return "not enough signal — speak during the test".
  - Smooth into 1/6-octave bands; take the 300 Hz–3 kHz speech band level as reference.
  - **Find the cutoff:** highest band within 45 dB of reference and above the quiet-frame noise floor in that band. A steep drop (≥ 25 dB within one 1/6-octave step) marks a codec "brick wall" vs. natural roll-off; report which it was.
  - **Classify:** ≤ 4.5 kHz narrowband; ≤ 8.5 kHz wideband; ≤ 16.5 kHz super-wideband; else full band. Treat a cutoff within 10% of Nyquist as "limited by device format".
  - Tune starting thresholds on real recordings (headsets, laptop mic arrays, USB mics).
- [ ] **Hook-up.** Run analysis on a pool thread in `RunTestAsync` when an input test completes using the kept `RecordedTake`, and store the result next to `_takes`.
- [ ] **UI & `Views/SpectrumView`.**
  - Details panel summary line (e.g., *"Bandwidth: ≈ 7.9 kHz (sharp cutoff) — wideband call quality (e.g. HFP mSBC). Format 16 kHz."*) plus short form in the status bar.
  - `Views/SpectrumView`: averaged spectrum on a log frequency axis (50 Hz to Nyquist) and dB scale, markers at 4 / 8 / 16 kHz and detected cutoff, styled like `LevelGraph`.
- [ ] **Verification & tuning.**
  - Unit tests: white noise and speech-like noise low-passed at 3.4, 7, 14, and 20 kHz, plus silence and too-short-signal cases.
  - Hardware verification (Intel array → full band, Jabra headset mic → wideband); record measured values in [docs/design-notes.md](docs/design-notes.md).
- *Open questions:* Is the spectrum plot wanted or only the one-line verdict? Should "Record only" be added?

### Needs first: latency numbers
- [ ] **Surface WASAPI period & latency metrics.** Display default/minimum device period (`GetDevicePeriod`), stream latency (`GetStreamLatency`), buffer limits (`GetBufferSizeLimits` — already declared on `IAudioClient2Native`), and `IAudioClient3` low-latency engine period in the details/Driver view.
- [ ] **Acoustic round-trip latency test.** Play a click/chirp on a chosen output, detect it on a mic, report the round-trip delay in ms, and explain what the number means:
  - under ~10 ms: not noticeable, even when monitoring yourself;
  - ~20–30 ms: hearing yourself starts to sound like an echo; musicians feel it;
  - > ~45 ms behind video: lip-sync errors become noticeable (ITU-R BT.1359);
  - one-way call delay: up to ~150 ms is fine; beyond ~400 ms conversation breaks down (ITU-T G.114).

---

## 6. Diagnostic report and setup snapshots (specified)
Goal: one file describing the complete audio setup and its recent history—useful for IT support, vendor tickets, or comparing a "working" vs. "broken" state.

- [ ] **Toolbar "Report" menu.** Save as Markdown…, Save as JSON…, Copy as Markdown (`SaveFileDialog` default `audio-report-YYYYMMDD-HHmmss`).
- [ ] **Service (`Services/DiagnosticReportService.cs`) & writers.**
  - Build a plain DTO tree (`Models/Report/*`), never NAudio objects.
  - `MarkdownReportWriter` (headings per device, tables for formats, sessions, properties) and indented `System.Text.Json` writer (enums as strings).
- [ ] **Contents.**
  - **Header:** app version, timestamp with timezone, Windows edition/version/display version (e.g., 24H2) and build.UBR (`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion`), .NET runtime version, `Audiosrv` / `AudioEndpointBuilder` status.
  - **Defaults:** all roles (render/capture × console/multimedia/communications) with device names.
  - **Per device:** every endpoint (including disabled, not-present, unplugged) regardless of UI filters — name, ID, direction, state, roles, volume %/dB + mute, shared & exclusive formats with channel layout, endpoint settings, driver/USB/APO/topology inventory, raw-capture support, active sessions & per-app routes, last test outcome & bandwidth analysis (Section 5).
  - **Property stores:** full readable dump behind an "Include all properties" option (~150 keys × ~29 endpoints).
  - **Event timeline:** last 500 entries or everything since startup.
- [ ] **Performance & threading.** Gather on a background MTA thread using `EndpointPropertyReader` (never `MMDevice.FriendlyName`, lesson 1), report progress in the status bar ("Collecting device 12/29…"), target < 5 s with properties included.
- [ ] **Privacy redaction ("Redact identifiers", on by default).** Mask USB serial numbers inside endpoint/instance IDs (e.g., trailing serial in `USB\VID_0B0E&PID_2E56\…`), machine/user names and user paths, and Bluetooth addresses while keeping devices distinguishable.
- [ ] **Verification.** Verify both formats include all endpoints matching filter totals, JSON round-trips cleanly, redaction strips serials/usernames, measure runtime with/without properties, and verify UI stays responsive during generation.
- *Open questions:* Default format (Markdown or JSON)? Include all properties by default? Redaction on by default? Include full driver/topology inventory now or behind a toggle?
- [ ] **Setup snapshots & diff.** Save the whole audio setup (defaults, volumes, mute, formats, enhancements, per-app routes) as JSON, restore a saved snapshot, and diff two snapshots ("what changed between working and broken?").

---

## 7. UX, search, graph & workflow polish

- [ ] **Optional "Auto-monitor selected mic" toggle.** Add a header badge (*"Mic open for metering · [Pause]"*) and a toggle so clicking a Bluetooth/USB headset mic to inspect Driver, Properties, or Settings doesn't automatically open a capture stream and switch the headset into call mode.
- [ ] **Search, filter & copy in Properties, Events, and Device list.**
  - **Properties tab:** add a search box (name / value / raw key), a "Known keys only" toggle, `Ctrl+C` row copy (remove `ClipboardCopyMode="None"`), and a "Copy all" button.
  - **Events tab:** add a text search box, a **Pause** toggle, and double-click to select the event's device in the device list.
  - **Device list:** add a search/filter box (especially helpful with 30+ `Not present` endpoints) and a right-click context menu on rows (Set Default / Comms / Both, Mute, Test, Disable/Enable, Bluetooth Connect/Disconnect, Copy ID).
- [ ] **Persist window layout & user preferences.** Save and restore window size/position/maximized state, splitter positions, last open side panel, `Also show` chips, `By device` grouping, Event log filter checkboxes, and theme override across restarts.
- [ ] **Enhanced `LevelGraph`.**
  - Persistent **clipping indicator** (`CLIP` badge when peak hits ≥ −0.5 dBFS, click to reset).
  - Selectable floor (**−60 dB** vs **−90 dB** for quiet mics).
  - **Pause / Freeze** toggle, mouse-hover crosshair readout (time & dB), and subtle vertical event tick markers synced with the timeline.
- [ ] **Keyboard shortcuts.** `F5` (Refresh), `Ctrl+F` (focus search), `Ctrl+C` (copy selected row), `Esc` (stop running test), `M` (toggle mute on selected device), `Ctrl+1`…`Ctrl+6` (switch side panel tabs).
- [ ] **In-UI theme picker & status-bar severity.** Allow picking System / Dark / Light in the UI (not only via `--theme=`), and visually distinguish error vs. confirmation vs. info messages in the status bar.

---

## 8. Headsets and Bluetooth

- [ ] **Bluetooth Connect / Disconnect on LE Audio.** The button is enabled for LE Audio headsets too, but was only verified over Bluetooth Classic — test on the desktop's Jabra Evolve3 75 over LE Audio.
- [ ] **Disabling a USB dongle's mic.** Verify that disabling the Jabra Link 390's mic keeps the headset out of call mode while leaving playback working.
- [ ] **Battery level** for headsets paired directly with Windows (from Bluetooth PnP properties; doesn't apply behind USB dongles).
- [ ] **A/B listening test** for headsets in media vs. call mode (pair speaker and mic by `DEVPKEY_Device_ContainerId`).

---

## 9. Microphone privacy

- [ ] **Mic and camera access history.** Show which apps used the microphone (and camera) and when, from Windows' `CapabilityAccessManager\ConsentStore` registry data, as a per-app timeline.
- [ ] **Live alert when an app opens a mic.** Optional tray notification when an app starts capturing, built on session tracking and tray mode (Section 3).

---

## 10. Mini meter window

- [ ] **Always-on-top mini meter window.** A compact floating window with one live dB level bar per active device (plus mute status) for watching during a call.

---

## 11. Signal generator

- [ ] **Additional output test signals.** Sine (e.g., 1 kHz), frequency sweep (20 Hz–20 kHz), pink noise, stereo polarity/phase test, and spoken "Left" / "Right" channel labels — selectable per output and per channel.

---

## 12. Architecture, performance & testability

- [ ] **Consolidate duplicated Core Audio COM interop.** Extract duplicated `IMMDeviceEnumeratorRaw`, `IMMDeviceRaw`, `IDeviceTopology`, `IConnector`, and `IPart` declarations from `AudioClient2.cs`, `EndpointPropertyReader.cs`, `DeviceTopology.cs`, and `BluetoothAudioControl.cs` into a shared `Interop/CoreAudioNative.cs` with one safe singleton enumerator activator.
- [ ] **Decompose `MainViewModel` (2,193 lines) and `MainWindow.xaml` (1,447 lines).**
  - Split each side panel into its own ViewModel + `UserControl` (`Properties`, `Events`, `Processes`, `Recordings`, `Driver`, `Settings`) plus focused `AudioTestCoordinator` and `MicPrimingController` classes.
  - Replace code-behind `*_Click` handlers and `async void` event handlers with `ICommand` / async commands (e.g., `RelayCommand` or `CommunityToolkit.Mvvm` source generators).
- [ ] **Update `Devices` in place on `Refresh()`.** Diff/update `DeviceRowViewModel` instances by `Device.Id` instead of `Devices.Clear()` full rebuilds — eliminating flicker, preserving DataGrid scroll/focus, and removing the `_isRebuildingRows` workaround.
- [ ] **Reduce metering & UI-thread overhead.**
  - Batch `LevelMeterService` updates into one `LevelSnapshot` per poll tick (one `Dispatcher.BeginInvoke` instead of one per device) and index rows by `Dictionary<string, DeviceRowViewModel>` instead of linear `FirstOrDefault`.
  - Coalesce/throttle device volume slider COM writes in `MainViewModel.OnRowVolumeEdited` instead of calling COM synchronously on every mouse-move tick.
  - Key `AudioSessionService`'s `processCache` by `(pid, processStartTime)` to avoid stale app names if Windows recycles a PID.
  - Optimize `LevelGraph.Redraw()` (reuse geometry/buffers or `DrawingVisual` / `StreamGeometry`) to avoid allocating two `PointCollection`s every 100 ms.
- [ ] **Expand unit test coverage to ViewModel & orchestration logic.** Introduce thin `IUiDispatcher` / `ITimerFactory` abstractions so debounced refresh, selection preservation, mic priming, session event diffing, and test lifecycle can be unit-tested without audio hardware.

---

## 13. Property names

- [ ] **Name more undocumented property keys.** ~170 endpoint keys still show as raw `{fmtid},pid`; confirm and add verified entries to `PropertyKeyNames.Undocumented` as they are proven.

---

## 14. Project, release and code

- [ ] **License file.** Add a `LICENSE` file to the repository.
- [ ] **Code signing.** Sign the published executable (e.g., SignPath.io or Azure Trusted Signing) to remove SmartScreen warnings and unblock corporate-managed PCs.
- [ ] **Release hardening.** Add GitHub build-provenance attestation for the exe, pin GitHub Actions to commit SHAs, enable Dependabot and CodeQL for C#.
- [ ] **ARM64 release & WinGet package.** Publish a `win-arm64` self-contained binary alongside `win-x64` in CI and create a WinGet manifest.
- [ ] **Build & quality guardrails.** Add `.editorconfig` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` for Release/CI builds; add an in-app **About / Version** popover with an opt-in manual *"Check for updates"* button.
- [ ] **CsWin32 source generator** for new Win32/COM interop: generate declarations from Win32 metadata instead of hand-writing them (undocumented interfaces like `IPolicyConfig` stay hand-written; convert existing working interop only when touched).

---

## Nice to have (not the focus)
Ideas from the 2026-11-27 brainstorm judged useful but outside the tool's core focus; not planned unless priorities change.

- **Automation and CLI:** a command-line mode (`set-default "Jabra*" --role comms`, `list --json`) for scripts and Intune; rules ("when the headset connects, make it the comms default"); global hotkeys to cycle outputs or mute the default mic.
- **Wider hardware coverage:** what an HDMI / DisplayPort sink claims to support (channels, rates, passthrough), a 5.1 / 7.1 speaker check with level and delay measured through a mic, the active Bluetooth codec (if Windows exposes it), virtual devices (Voicemeeter, VB-Cable, NVIDIA Broadcast) and the chain through them, MIDI devices through Windows MIDI Services.
