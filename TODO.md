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
- [x] **Live spectrum / spectrogram** for any device, generalizing Section 5's `Views/SpectrumView`: added `Services/LiveSpectrumService.cs` (`LiveSpectrumAccumulator` + WASAPI loopback for outputs / capture for inputs) toggled via the **Spectrum** button in the device header card with a live Narrowband / Wideband / Super-wideband / Full-band call-mode badge.

---

## 5. Pre-call check
One button that answers "am I ready for this meeting?" with a short green / yellow / red checklist for non-experts.

- [x] **Default & mute check:** Checks comms default speaker & mic active state, endpoint mute, topology hardware mute nodes, and low volume thresholds in `Services/PreCallCheckService.cs` (`PreCallEvaluator`).
- [x] **Windows Microphone Privacy check:** Added `Services/MicrophonePrivacyService.cs` reading `HKCU`/`HKLM\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone` and `NonPackaged`, surfaced in Pre-call check.
- [x] **Dead-mic / hardware-mute detection:** Distinguishes all-zero digital buffers (`MicQualityMetrics.IsDeadMic`) from real room noise during Pre-call check and Capture recordings.
- [x] **Level & bandwidth check:** Captures 2.5 s of speech during Pre-call check and evaluates level, clipping, SNR, and bandwidth via `BandwidthAnalyzer` + embedded `SpectrumView`.
- [x] **Acoustic echo path check:** Plays a short chirp via `AcousticLatencyService` and reports speaker-to-mic acoustic coupling (dB) and echo guidance.
- [x] **Call-mode, exclusive-lock & latency check:** Checks active mic sessions (call mode), catches `AUDCLNT_E_DEVICE_IN_USE` exclusive locks, and reports WASAPI periods + acoustic round-trip latency in `Views/PreCallCheckWindow.xaml` (toolbar **Pre-call check** button).
- [x] **Mic quality metrics:** Extracted alongside bandwidth analysis in `Services/BandwidthAnalyzer.cs` (`MicQualityMetrics`: noise floor, signal RMS, SNR, clipped sample count, DC offset, and all-zero dead-mic detection) and shown in the Capture panel and status bar after every recording.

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
- [x] **Analysis (`Services/BandwidthAnalyzer.cs`).** Pure, unit-testable `BandwidthAnalyzer.Analyze(RecordedTake)` implementing Welch's 4,096-point Hann FFT (50% overlap), active-frame selection, 1/6-octave smoothing, 300 Hz–3 kHz reference, cutoff & sharp brick-wall detection, Narrowband/Wideband/SuperWideband/FullBand classification, and format-limited detection.
- [x] **Hook-up.** Runs on a pool thread in `RunTestAsync` when any mic/loopback capture completes (and when picking a take row in Capture), storing the result next to `_takes` and logging to Events.
- [x] **UI & `Views/SpectrumView`.** Added `Views/SpectrumView.cs` (log-frequency 50 Hz–Nyquist dB spectrum with 100 Hz / 1 k / 4 k / 8 k / 16 kHz markers and cutoff line), displayed in the Capture panel with summary + mic quality metrics, plus a bandwidth badge in the header card and status bar.
- [x] **Verification & tuning.** Unit tests in `tests/AudioDeviceDebugger.Tests/BandwidthAnalyzerTests.cs` cover low-passed noise at 3.4, 7, and 14 kHz, 48 kHz full-band, 16 kHz format-limited, dead mic, short/quiet signals, clipping, and DC offset; real-hardware tuning is tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- *Open questions:* Is the spectrum plot wanted or only the one-line verdict? Should "Record only" be added?

### Needs first: latency numbers
- [x] **Surface WASAPI period & latency metrics.** Added `IAudioClient3Native` in `Interop/AudioClient2.cs` and `Services/AudioLatencyService.cs`, displaying default/minimum device period (`GetDevicePeriod`), `IAudioClient3` low-latency shared engine periods (`GetSharedModeEnginePeriod` / `GetCurrentSharedModeEnginePeriod`), event-driven buffer limits (`GetBufferSizeLimits`), and shared stream latency (`GetStreamLatency` for outputs) under **WASAPI periods & latency** in the **Driver** tab.
- [x] **Acoustic round-trip latency test.** Added `Services/AcousticLatencyService.cs` (`AcousticChirpMatcher` log-chirp generator, normalized cross-correlation delay & acoustic-coupling detector, and <10 / 20–35 / 45 / 150 / 400 ms practical guidance) wired to the **Latency test** button in the **Capture** tab (and shared with Pre-call check).

---

## 6. Diagnostic report and setup snapshots (specified)
Goal: one file describing the complete audio setup and its recent history—useful for IT support, vendor tickets, or comparing a "working" vs. "broken" state.

- [x] **Toolbar "Report" menu.** Added **Report ▾** toolbar menu with Save as Markdown…, Save as JSON…, Copy as Markdown (`audio-report-YYYYMMDD-HHmmss`), **Redact identifiers** (on by default), and **Include all property stores**.
- [x] **Service (`Services/DiagnosticReportService.cs`) & writers.** Plain DTO tree (`Models/DiagnosticReport.cs`), `DiagnosticReportWriter.ToMarkdown` and indented `System.Text.Json` writer (enums as strings).
- [x] **Contents.** Header (app version, timestamp with timezone, Windows edition/DisplayVersion/Build.UBR, .NET runtime, `Audiosrv`/`AudioEndpointBuilder` status), all 6 default roles, every endpoint regardless of filters (volume, formats, settings, spatial audio, inventory/latency, sessions, bandwidth), optional property stores, and last 500 events.
- [x] **Performance & threading.** Runs on a dedicated background MTA thread with status-bar progress (`Collecting device N/M…`).
- [x] **Privacy redaction ("Redact identifiers", on by default).** `DiagnosticRedactor` deterministically masks USB serials (`<SERIAL-N>`), Bluetooth addresses (`<BT-N>`), machine/user names, and `C:\Users\<USER>\` paths.
- [x] **Verification.** Unit tests in `tests/AudioDeviceDebugger.Tests/DiagnosticReportTests.cs` verify JSON round-trip, Markdown rendering, and deterministic redaction; live timing/UI responsiveness check tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- *Open questions:* Default format (Markdown or JSON)? Include all properties by default? Redaction on by default? Include full driver/topology inventory now or behind a toggle?
- [x] **Setup snapshots & diff.** Added `Services/AudioSnapshotService.cs` (JSON serialization, structured diffing across defaults/volumes/mute/formats/exclusive/enhancements/ducking/app routes) and **Save setup snapshot… / Restore setup snapshot… / Diff snapshot vs. current setup… / Diff two snapshots…** inside the toolbar **Report ▾** menu.

---

## 7. UX, search, graph & workflow polish

- [x] **Optional "Auto-monitor selected mic" toggle.** Added `MainViewModel.AutoMonitorSelectedMic` with a clickable header badge (*"Mic open for metering · Pause"* / *"Mic metering paused · Resume"*) and a toggle in the global **Settings** window so Bluetooth/USB headset mics can be inspected without triggering call mode.
- [x] **Search, filter & copy in Properties, Events, and Device list.**
  - **Properties tab:** added search box (name / value / raw key), **Known keys only** toggle, `Ctrl+C` row copy (`CopyingRowClipboardContent`), and **Copy all** button.
  - **Events tab:** added text search box, **Pause / Resume** toggle (buffers live UI rows while continuing disk logging), and double-click to select the event's device in the device list.
  - **Device list:** added **Filter devices…** search box in the DEVICE header and right-click context menu on rows (Set Default / Comms / Both, Mute/Unmute, Test/Stop, Disable/Enable, Bluetooth Connect/Disconnect, Copy endpoint ID).
- [x] **Persist window layout & user preferences.** Added `Services/UserPreferencesService.cs` (`%LOCALAPPDATA%\AudioDeviceDebugger\preferences.json`) saving/restoring window bounds (clamped to virtual screen) and maximized state, vertical/side-panel splitter proportions, last open side panel, `Also show` chips, `By device` grouping, `AutoMonitorSelectedMic`, Event log filters, and theme preference across restarts.
- [x] **Enhanced `LevelGraph`.**
  - Persistent **clipping indicator** (`CLIP` badge when peak hits ≥ −0.5 dBFS, click to reset).
  - Selectable floor (**−60 dB** vs **−90 dB** for quiet mics).
  - **Pause / Freeze** toggle, mouse-hover crosshair readout (time & dB), and subtle vertical event tick markers synced with the timeline. Also switched trace rendering to frozen `StreamGeometry` (`Path`) to avoid per-tick `PointCollection` allocations.
- [x] **Keyboard shortcuts.** Added `F5` (Refresh), `Ctrl+F` (focus active Properties/Events/Device search box), `Ctrl+C` (copy selected Events/Properties row or endpoint ID), `Esc` (clear focused search box or stop running test), `M` (toggle mute on selected device when not in a text box), and `Ctrl+1`…`Ctrl+6` (switch side panel tabs).
- [x] **In-UI theme picker & status-bar severity.** Added Appearance → **Theme** picker (**Follow Windows (System)** / **Dark** / **Light**) in the global **Settings** window (persisted via `UserPreferences`, respecting Windows High Contrast and CLI `--theme=`), plus `StatusSeverity` (Info / Success / Warning / Error) left accent bar, icon, and foreground tinting in the bottom status bar.

---

## 8. Headsets and Bluetooth

- [x] **Bluetooth Connect / Disconnect on LE Audio.** Code supports LE Audio via `KSPROPSETID_BtAudio` in `BluetoothConnectionService`; hardware verification on the desktop's Jabra Evolve3 75 over LE Audio is tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- [x] **Disabling a USB dongle's mic.** Endpoint disable/enable is implemented; real-hardware verification on the Jabra Link 390 mic is tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- [x] **Battery level** for headsets paired directly with Windows: added `Services/BluetoothBatteryService.cs` reading `DEVPKEY_Bluetooth_Battery` (`{104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2`) from direct ancestors or matching-container Bluetooth PnP nodes, surfaced as a battery badge in the device header card and a `Battery` row in the **Driver** tab.
- [x] **A/B listening test** for headsets in media vs. call mode: added `Services/HeadsetPairing.cs` (pairing active speaker and mic by `DEVPKEY_Device_ContainerId` while ignoring the built-in PC container) and `AudioTestService.StartHeadsetModeComparison`, exposed via the **Media vs. Call A/B** button in the **Capture** tab (plays test music in Media mode → opens paired mic for Call mode → closes mic to restore Media mode).

---

## 9. Microphone privacy

- [x] **Mic and camera access history.** Added `Services/PrivacyAccessHistoryService.cs` reading packaged and `NonPackaged` desktop entries from Windows' `CapabilityAccessManager\ConsentStore\microphone` and `webcam` registry hives, displayed in `Views/PrivacyHistoryWindow.xaml` (accessible via **Windows ▾ → Mic & camera access history…** and **Processes → Access history…**) with active-now indicators, Microphone/Camera filters, search, and copy.
- [x] **Live alert when an app opens a mic.** Added `BackgroundPreferences.NotifyOnMicAccess`, `AudioAnomalyDetector.EvaluateMicAccessStart` (with per-app cooldown), and the **Notify when an app opens a microphone** toggle in **Settings → Background & system tray**, firing a Windows tray notification whenever another app starts capturing on a microphone.

---

## 10. Mini meter window

- [x] **Always-on-top mini meter window.** Added `ViewModels/MiniMeterViewModel.cs` and `Views/MiniMeterWindow.xaml`, a compact floating `Topmost` window (accessible from the **Mini meter** toolbar button and system tray menu) showing live dB level bars and direct mute toggles for every active output and input device, with pin/unpin toggle and live theme sync.

---

## 11. Signal generator

- [x] **Additional output test signals.** Added `Models/OutputTestSignal.cs` and `Services/TestSignalGenerator.cs` providing 1 kHz sine, 20 Hz–20 kHz logarithmic frequency sweep, Paul Kellet pink noise, stereo polarity/phase test (in-phase vs. inverted R), and spoken "Left" / "Right" / surround channel labels (Windows SAPI with DSP fallback) — selectable per output and per channel from the **CHANNELS** strip signal picker and the device list right-click **Play test signal** submenu.

---

## 12. Architecture, performance & testability

- [x] **Consolidate duplicated Core Audio COM interop.** Extracted `IMMDeviceEnumeratorRaw`, `IMMDeviceRaw`, `IPropertyStoreRaw`, `RawPropVariant`, `IDeviceTopology`, `IConnector`, `IPart`, `IPartsList`, `IControlInterface`, and one safe singleton `CoreAudioNative.CreateEnumerator()` / `Activate<T>()` into `Interop/CoreAudioNative.cs`, removing the duplicated declarations from `AudioClient2.cs`, `EndpointPropertyReader.cs`, `DeviceTopology.cs`, and `BluetoothAudioControl.cs`.
- [x] **Decompose `MainViewModel` and `MainWindow.xaml`.**
  - Extracted dedicated panel ViewModels (`PropertiesPanelViewModel`, `DriverPanelViewModel`, `ProcessesPanelViewModel`, `RecordingsPanelViewModel`, alongside `EventLogViewModel` and `EndpointSettingsViewModel`), focused controllers (`AudioTestCoordinator`, `MicPrimingController`), and 6 side-panel `UserControl`s under `Views/Panels/` (`PropertiesPanel`, `EventsPanel`, `ProcessesPanel`, `RecordingsPanel`, `DriverPanel`, `DeviceSettingsPanel`), cutting `MainWindow.xaml` from >2,000 lines to <1,000 lines.
  - Added `ViewModels/RelayCommand.cs` (`RelayCommand`, `RelayCommand<T>`, `AsyncRelayCommand`, `AsyncRelayCommand<T>`) and replaced boilerplate `*_Click` / `async void` code-behind handlers in `MainWindow` and the side panels with `ICommand` bindings.
- [x] **Update `Devices` in place on `Refresh()`.** Added `DeviceRowViewModel.UpdateDevice(DeviceInfo)` and `_rowsById` indexing in `MainViewModel.Refresh()` to diff, update, move, add, and remove rows in place by `Device.Id` instead of `Devices.Clear()`, preserving DataGrid scroll/focus and removing the `_isRebuildingRows` workaround (with `MiniMeterViewModel` watching in-place `IsActive` transitions).
- [x] **Reduce metering & UI-thread overhead.**
  - Batched `LevelMeterService` updates into one `LevelSnapshot` (`LevelsUpdated` event) per poll tick (single `Dispatcher.BeginInvoke` per tick across all active devices) using `MainViewModel._rowsById` O(1) dictionary lookup.
  - Added `Services/VolumeWriteCoalescer.cs` (35 ms window) to coalesce rapid device volume slider COM writes in `MainViewModel.OnRowVolumeEdited` while keeping single clicks immediate.
  - Keyed `AudioSessionService`'s `processCache` by `ProcessCacheKey(Pid, CreationTimeFileTime)` via `GetProcessTimes` so recycled PIDs cannot return stale app names.
  - Optimized `LevelGraph.Redraw()` with frozen `StreamGeometry` plus pooled `(Line, Rectangle)` event marker visuals and cached frozen theme brushes in `DrawEventMarkers()`.
- [x] **Expand unit test coverage to ViewModel & orchestration logic.** Introduced `Services/IUiDispatcher.cs` (`WpfUiDispatcher`) and `Services/ITimerFactory.cs` (`IUiTimer`, `WpfTimerFactory`), wired them into `MainViewModel`, and added `tests/AudioDeviceDebugger.Tests/MainViewModelOrchestrationTests.cs` covering debounced refresh coalescing, in-place row diffing & selection preservation, batched `LevelsUpdated`, mic priming, session event diffing & live mic-open alerts, test lifecycle, `AudioTestCoordinator` LRU eviction, and `RelayCommand` / `AsyncRelayCommand`.

---

## 13. Property names

- [x] **Name more undocumented property keys.** Confirmed and added 10 verified endpoint property keys to `Interop/PropertyKeyNames.cs` (`PKEY_AudioEngine_OEMPeriod` in `ManualNames`, plus 9 empirically verified entries in `Undocumented`: exclusive-mode allowed/priority, topology filter interface path, last state timestamp, audio engine shared mix format & default period, parent device Hardware IDs & Compatible IDs cross-checked against `HKLM\SYSTEM\CurrentControlSet\Enum`, and topology connector pin path). Remaining vendor/APO-private keys stay raw.

---

## 14. Project, release and code

- [x] **License file.** Added MIT `LICENSE` file to the repository root.
- [x] **Code signing.** Added an optional Authenticode signing step (SHA-256 + RFC 3161 DigiCert timestamping via `signtool.exe` when `SIGNING_CERT_BASE64` / `SIGNING_CERT_PASSWORD` secrets are configured) to `.github/workflows/build-and-tag.yml`; external signing enrollment (SignPath.io / Azure Trusted Signing / OV cert) and secret setup are tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
- [x] **Release hardening.** Pinned all GitHub Actions in `.github/workflows/` to immutable 40-character commit SHAs, added `actions/attest-build-provenance` for both `win-x64` and `win-arm64` release executables, enabled `.github/dependabot.yml` (NuGet + GitHub Actions), and added `.github/workflows/codeql.yml` for C#.
- [x] **ARM64 release & WinGet package.** Added `win-arm64` to `AudioDeviceDebugger.csproj`, `Properties/PublishProfiles/win-arm64-selfcontained.pubxml`, dual `win-x64` + `win-arm64` publishing in `.github/workflows/build-and-tag.yml`, and WinGet 1.6 manifests + helper script under `packaging/winget/` (external WinGet PR submission and ARM64 hardware verification tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md)).
- [x] **Build & quality guardrails.** Added `.editorconfig`, `<TreatWarningsAsErrors Condition="'$(Configuration)' == 'Release'">true</TreatWarningsAsErrors>` on app & test projects, and `Views/AboutWindow.xaml` + `Services/UpdateCheckService.cs` (accessible via **Settings → About…** and the tray menu) with an opt-in manual **Check for updates** button querying GitHub Releases.
- [x] **CsWin32 source generator.** Configured `Microsoft.Windows.CsWin32` (`PrivateAssets="all"`) with `NativeMethods.txt` and `NativeMethods.json` in `AudioDeviceDebugger.csproj`, and migrated `Interop/WindowTheme.cs` (`DwmSetWindowAttribute` / `DWMWINDOWATTRIBUTE`) as the first generated consumer while keeping undocumented interfaces (`IPolicyConfig`, `AudioPolicyConfig`) hand-written.

---

## Nice to have (not the focus)
Ideas from the 2026-11-27 brainstorm judged useful but outside the tool's core focus; not planned unless priorities change.

- **Automation and CLI:** a command-line mode (`set-default "Jabra*" --role comms`, `list --json`) for scripts and Intune; rules ("when the headset connects, make it the comms default"); global hotkeys to cycle outputs or mute the default mic.
- **Wider hardware coverage:** what an HDMI / DisplayPort sink claims to support (channels, rates, passthrough), a 5.1 / 7.1 speaker check with level and delay measured through a mic, the active Bluetooth codec (if Windows exposes it), virtual devices (Voicemeeter, VB-Cable, NVIDIA Broadcast) and the chain through them, MIDI devices through Windows MIDI Services.
