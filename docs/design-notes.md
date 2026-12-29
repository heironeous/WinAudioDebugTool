# Design notes

Technical implementation and verification notes kept for contributors: how major features were built, why certain Windows APIs were chosen, where code lives, and what was measured on real hardware.

> **Not a developer?** You don't need to read this file! Start with [README.md](../README.md) or the plain-English [Everyday Troubleshooting Guide](user-guide.md) instead.
>
> Open ideas live in [TODO.md](../TODO.md), completed milestones in [planning/DONE-TODO.md](../planning/DONE-TODO.md), and remaining manual hardware tests in [TODO-TESTS-MANUAL.md](../TODO-TESTS-MANUAL.md).

## Current architecture summary (v0.26.0)

The dated entries below are historical engineering logs written as the core features were first implemented in November 2026. Several major milestones have landed since then (see [planning/DONE-TODO.md](../planning/DONE-TODO.md) for the full list):

- **All planned N1–N9 capabilities are now implemented**, including Pre-call check (`PreCallCheckWindow`), bandwidth/quality analysis (`BandwidthAnalyzer`, `SpectrumView`, `LiveSpectrumService`), waveforms (`WaveformView`), acoustic round-trip latency (`AcousticLatencyService`), WASAPI periods & latency (`AudioLatencyService`), diagnostic report & redaction (`DiagnosticReportService`), setup snapshots & diff (`AudioSnapshotService`), multi-output & per-app mirroring (`MultiOutputService`, `ProcessLoopback`), live mic monitoring (`MicMonitorService`), system tray & anomaly/mic-access alerts (`TrayIcon`, `BackgroundPreferences`, `AudioAnomalyDetector`), Windows System log correlation (`WindowsSystemLogService`), ETW glitch monitoring (`AudioGlitchMonitor`), reliability stats (`ReliabilityStatsService`), mic & camera access history (`PrivacyAccessHistoryService`), Bluetooth battery (`BluetoothBatteryService`), Headset Media vs. Call A/B (`HeadsetPairing`), Mini meter (`MiniMeterWindow`), and output test signals (`TestSignalGenerator`).
- **UI & tab evolution:** The **Raw recording** tab was expanded and renamed to **Capture** (supporting both microphone A/B recordings and speaker/per-app loopback capture). Per-device controls live in the **Device Settings** tab, while program-wide and system-wide controls (theme, system tray, communications ducking, Windows audio services, About/update check) moved to the toolbar **Settings** window (`SettingsWindow`).
- **ViewModel & view decomposition:** `MainWindow` and `MainViewModel` were split into dedicated panel ViewModels (`PropertiesPanelViewModel`, `EventLogViewModel`, `ProcessesPanelViewModel`, `RecordingsPanelViewModel`, `DriverPanelViewModel`, `EndpointSettingsViewModel`), focused controllers (`AudioTestCoordinator`, `MicPrimingController`), `RelayCommand`/`AsyncRelayCommand`, and 6 `UserControl`s under `Views/Panels/`.
- **Interop & build:** Duplicated Core Audio COM declarations were consolidated into `Interop/CoreAudioNative.cs` (with singleton `MMDeviceEnumerator` never released via `Marshal.ReleaseComObject`). `Microsoft.Windows.CsWin32` (`NativeMethods.txt`) is configured for documented Win32 APIs (starting with `WindowTheme.cs`). Builds target `net10.0-windows` for both `win-x64` and `win-arm64`.
- **Historical references:** Numbered "Lesson n" callouts in the November 2026 entries below refer to Core Audio COM threading/apartment lessons from early development (e.g. keeping COM objects on a dedicated MTA thread, never calling `ReleaseComObject` on the `MMDeviceEnumerator` singleton, and resolving GUID constants from Win32 metadata structs). Hardware named in verification notes refers to the maintainer's Windows 11 development laptop and desktop.

## N1. "Who's using this device" — implemented (2026-11-10)
Goal: show which apps have a stream open on each device, especially the
headset mic. An app opening the mic is what switches a USB dongle (Jabra Link
390, Poly BT700) into call mode, so this answers "why does my headset suddenly
sound bad?" and "who is holding my mic?".

Decisions (the proposed defaults):
**read-only** (no control over other apps' volume), and sessions are shown for
**inputs and outputs**.

- [x] **Service** `Services/AudioSessionService.cs` (+ `IAudioSessionService`),
      model `Models/AudioSessionInfo.cs`.
  - One MTA thread; all COM objects live on it (lesson 3).
  - It keeps one NAudio `AudioSessionManager` per active endpoint, and
    re-lists every endpoint's sessions **every 500 ms** with
    `RefreshSessions`. `OnSessionCreated` triggers an immediate rescan. The
    callback only sets a flag, because re-enumerating inside it would
    re-register the notification from within itself.
  - `SessionsUpdated` is raised only when something changed (apps, states,
    volumes).
  - For the selected device, the session controls are kept between scans
    and their peaks are read 10× a second (`PeaksUpdated`).
  - Nothing is reported before the first `SetDevices`, so sessions already
    streaming at startup aren't logged as new.
  - Deviation from the plan: it polls instead of using per-session
    `IAudioSessionEvents`. A full scan of 4 endpoints costs ~0.5 ms, polling
    can't miss a lost notification, and the cost is ~0.5 s latency. A
    stream shorter than that can be missed.
  - Process names are resolved once per PID and cached:
    - `Process.GetProcessById` gives the name;
    - `QueryFullProcessImageName` with `PROCESS_QUERY_LIMITED_INFORMATION`
      gives the path (it works for elevated processes);
    - the app name is the executable's FileDescription (e.g. "Webex"), or
      else the session's display name or the process name;
    - PID 0 / `IsSystemSoundsSession` is shown as "System sounds";
    - a process that has exited is marked.
  - Sessions with `ProcessId == Environment.ProcessId` are flagged
    `IsThisApp`: the selected mic's meter stream and test streams.
- [x] **Device list.** The row subtitle gets " · In use by Webex" (+N),
      accent-coloured, while another app is *streaming* (Active). This app
      and the system-sounds session don't count.
  - The subtitle tooltip lists every app session, streaming first, with
    PIDs.
  - Headset or handset *input* rows that are in use add the call-mode hint.
    These are recognised by `PKEY_AudioEndpoint_FormFactor` 5/6, now read
    into `DeviceInfo.FormFactor` via `EndpointPropertyReader.TryGetUInt32`.
- [x] **Details panel.** Originally a "USED BY" section under the channel strip.
      Since 2026-11-11 it is the **PROCESSES** side-panel tab (see "Side-panel
      tabs" below). It covers active devices only, and adds a PROCESS · PID
      column.
  - The header gives a summary ("2 app sessions, 0 streaming").
  - Each row shows the app, "Streaming"/"Idle", the app's volume in
    Windows' volume mixer, and a live peak meter. Idle rows are dimmed.
  - Order: other apps' streaming sessions, then idle ones, then system
    sounds, then this app.
  - The row tooltip has the process name, PID, path, what Streaming/Idle
    means, and a note for browsers (one audio process, not per tab).
  - Rows are updated in place by session key.
- [x] **Events for N2.** "App" entries ("Webex started streaming (PID …)",
      "… stopped streaming", "(session closed)" / "(device no longer
      active)"), with an "Apps" filter.
  - Streams already running when the log starts are logged once as "was
    already streaming when the log started".
  - This app's own streams and system sounds aren't logged; every
    notification sound would otherwise make a pair of lines.
- **Limitations.**
  - Only streams that go through the Windows audio engine show up;
    exclusive-mode streams may not.
  - Sessions show what is open on the *Windows endpoint*; a dongle's
    Bluetooth link state is still invisible.
  - Peak meters start at −60 dBFS, so in a quiet room a streaming capture
    session can read empty: measured −50…−80 dBFS.
- **Verified** (2026-11-10, on the development machine). Silent; only the Intel mic array was used.
  - Probe of the real machine: Webex (`CiscoCollabHost` "Webex", `atmgr`
    "Cisco Webex Service") holds idle sessions on all 4 active endpoints,
    and there's a system-sounds session on each.
  - A separate process held a silent capture stream on the Intel array for
    5 s. Results:
    - the row showed "In use by n1probe", with the tooltip listing it as
      streaming, and cleared after the process stopped;
    - USED BY listed it first ("3 app sessions, 1 streaming");
    - the log got "started streaming" and "stopped streaming (session
      closed)" lines ~5 s apart;
    - the app's own meter stream showed as "This app … Streaming" and wasn't
      counted;
    - its peak tooltip read −43…−58 dBFS (room noise), so live peaks reach
      the UI.
- **Not yet verified (needs manual testing):**
  - Join a call on the Jabra headset, and check the hint and the "In use by
    Webex/Teams" marker on its mic row.
  - The visual layout: the screenshot came back white (display asleep).

## N2. Event timeline — implemented (2026-11-10)
Goal: a timestamped log of everything that happens to the audio devices, so
an intermittent problem ("my mic died in the meeting at 14:03") can be
reconstructed afterwards.

- [x] **Model and log.**
  - Model: `Models/AudioEvent.cs`, an immutable record with Timestamp,
    LastTimestamp, Kind, Category, Source = Windows | ThisApp, device ID,
    name and direction, Detail, Count, FromValue and Low/High.
  - Log: `ViewModels/EventLogViewModel.cs`, an in-memory ring buffer of 5,000
    entries, newest first, used on the UI thread only. It has per-category
    filters, "selected device only", and `AddOrMerge` for coalescing bursts.
    - Deviation from the plan: it's a view model rather than
      `Services/EventLogService.cs`, because it owns the filtered
      `ICollectionView` the panel binds to.
  - Kinds: Started, DeviceAdded, DeviceRemoved, StateChanged (old → new),
    DefaultChanged, DefaultRequested, VolumeChanged, MuteChanged,
    TestStarted, TestFinished, PropertyChanged, Error.
- [x] **Event sources.**
  - `DeviceEnumerationService`:
    - new `EndpointNotified` event carrying each IMMNotificationClient
      callback's data (`EndpointNotification`), timestamped in the callback,
      before the refresh debounce;
    - `OnPropertyValueChanged` is now forwarded, but only to the log; it
      still doesn't trigger a refresh;
    - new `TryGetFriendlyName` for endpoints not seen before.
  - Volume and mute:
    - external changes come from `EndpointVolumeService.VolumeChanged`
      (Source = Windows);
    - the app's own slider and mute edits are logged in `MainViewModel`
      (Source = ThisApp);
    - both are compared with the last known value per device.
  - The app's own actions in `MainViewModel`: Set Default/Comms/Both, test
    start and outcome (a failure is logged as Error), and load errors. On
    start the log records an entry with the endpoint count and the four
    current defaults.
- [x] **Names for removed devices.** `_knownDevices` (ID → last `DeviceInfo`)
      is filled on every refresh and never pruned. It also supplies the *old*
      state for a state change, and the previous default holder ("was X").
      Endpoints not seen yet are read directly. Their direction comes from the
      ID prefix: `{0.0.0.` is output, `{0.0.1.` is input.
- [x] **Grouping and coalescing.**
  - Default changes: callbacks for the same device and direction within
    500 ms merge into one line, e.g. "Became the default output for Console +
    Multimedia (was X)". Communications is kept as a separate line, because
    its previous holder usually differs.
  - Volume: changes on the same device from the same source with less than
    1 s between them merge, e.g. "Volume 40 % → 65 %". If the value went
    beyond its start and end during the burst, the range is shown, e.g.
    "100 % → 100 % (dipped to 90 %)".
  - Property changes: repeats of the same key within 1 s merge.
  - Each line records how many notifications it merged (Count; shown in the
    tooltip and exports).
    - Deviation from the plan: individual raw callbacks are not kept.
- [x] **UI.** An "EVENTS" strip toggle under PROPERTIES at the right edge.
      Both share the right-hand column, and opening one closes the other
      (`ApplySidePanelLayout`).
  - The panel has a header with its count, and buttons for Copy (plain text
    of the shown events), Export… (CSV / Markdown / JSON Lines; the format
    follows the chosen file extension, `Services/EventLogExporter.cs`) and
    Clear.
  - Filters: Devices, Defaults, Volume, Tests, Properties, and "Selected
    device only". Entries without a device (start, errors) stay visible under
    "Selected device only".
  - Properties is off by default. While it's off, property changes aren't
    *recorded* at all; the check happens on the notification thread.
  - The table follows the flat dark theme (`LogHeader`/`LogCell`/`LogRow` in
    `Theme.xaml`); Error is shown red, Default accent-coloured, and each row's
    tooltip has the full detail.
  - Deviation from the plan: no Pause button. Newest entries go on top, so
    there's no auto-scroll to pause.
- [x] **Session events** ("Webex started streaming …"), added with N1 ("Apps" filter).
- [x] **Persistence** (2026-11-23). See "Small follow-ups" below.
- **Limitation (historical).** The app must be running to record anything. *(Updated later: system tray mode and optional Start with Windows `--minimized` were added so background logging runs all day.)*
- **Verified** (2026-11-10, on the development machine). Silent; only the Intel mic array was touched,
  and it was restored.
  - Offline harness (`EventLogViewModel` and exporter), 15/15 checks:
    burst merging, merging past an interleaved event, filters, capacity,
    CSV/Markdown escaping, JSON Lines parsing.
  - In the app, via UI Automation:
    - start entry with the four defaults;
    - in-app mute and unmute → two "this app" lines;
    - in-app slider drag → one merged line;
    - level changes from a separate process → "Windows" lines, two bursts
      1.5 s apart giving two lines, with "dipped to" ranges.
  - No property-change notifications arrived in 6 s idle, nor during volume
    changes.
  - Screenshot checked: panel layout and both strips.
- **Not yet verified (needs manual testing):**
  - plugging or unplugging a device (state, added and removed lines);
  - default changes from Windows Settings, and Set Default in the app;
  - test start and finish lines (the tests are audible);
  - the Export… dialog itself (the writer is covered by the harness).

## N4. Raw mic capture vs. what the other side hears — implemented (2026-11-11)
Goal: record a mic with the driver's and Windows' processing switched off, and
compare it with the processed signal that call apps receive. Two expected uses:
finding out why the Intel array's channels 2 and 4 read below −60 dB, and why
its level seemed low.

Scope: compare "what is recorded raw and what the other side of a call
hears". So the main feature is an **A/B recording** that captures
the same sound in several modes at once. A "Raw" checkbox for the plain mic test
was not built.

- [x] **Interop** `Interop/AudioClient2.cs`.
  - `IAudioClient2` (full vtable), `IAudioCaptureClient`,
    `IAudioEffectsManager` (Windows 11), and the `AudioClientProperties` and
    `AUDIO_EFFECT` structs. IIDs, method order and enum values were checked
    against `Windows.Win32.winmd`.
  - `AudioClient2Activator` gets the IMMDevice through an enumerator created
    by CLSID (lesson 2).
  - Effect names come from the `AUDIO_EFFECT_TYPE_*` GUIDs in `ksmedia.h`;
    they aren't in the winmd. Unknown GUIDs are shown as-is.
  - `AudioPropertyKeys.RawProcessingSupported` holds the property key
    `{8943b373-…},2`. It is VT_BOOL, read with the new
    `EndpointPropertyReader.TryGetBool`.
- [x] **Capture** `Services/ModeCapture.cs`. One shared-mode stream per mode:
  - **Standard**: no client properties set; this is what NAudio's
    WasapiCapture gets.
  - **Call**: category `Communications`, which is what Teams and Webex request.
  - **Raw**: `AUDCLNT_STREAMOPTIONS_RAW`.
  - The properties are set with `SetClientProperties` before `Initialize`;
    then `GetMixFormat`, then shared-mode `Initialize` with a 200 ms buffer.
  - Capture is polled, not event-driven: `Drain` every 10 ms.
  - Silent packets are written as zeros. Discontinuities are counted as
    glitches.
  - The effects the engine reports for each stream are read through
    `IAudioEffectsManager`.
  - `SampleFormat` turns WAVE_FORMAT_EXTENSIBLE into the equivalent plain
    format, because NAudio's converters reject extensible headers.
- [x] **Test service.** `StartModeComparison(input, output)`:
  - It opens Raw, Call and Standard together and starts them back to back, so
    every take holds the same sound. It records 5 s, or until Stop.
  - It then plays Raw, then Call, with a 0.6 s gap.
  - `AudioTestSession.ModeTakes`, `ModeErrors` and `PlayingMode` (+ event)
    carry the results.
  - A mode that fails to open is reported and the others still record.
  - `StartTakePlayback(takes, …)` plays whole takes.
  - `RecordedTake` now carries Mode, Effects and Glitches, plus overall and
    per-channel RMS/peak in dBFS.
- [x] **UI.** A **RAW RECORDING** side-panel tab (first built as a RECORDINGS
      section below the channel strip; see "Side-panel tabs" below). It works
      for active inputs; any other selection shows a hint instead.
  - The header shows "· the driver supports raw capture" (or says it doesn't)
    and has a **Record A/B** button, which becomes Stop while a test runs.
  - There's one fixed line each for Raw, Call and Standard. Each line has:
    - ▶ to play the whole take;
    - its level ("−40.2 dB" RMS) and "4 ch · 48 kHz · 3.1 s";
    - the effects Windows reported ("Echo cancellation, Noise suppression" /
      "no effects");
    - a tooltip with per-channel RMS/peak, the full effect list, glitches and
      what the mode means.
  - The line that's playing is accent-coloured.
  - Clicking a line makes the **channel strip** play that take's channels. The
    highlighted line is the strip's source; after an A/B recording it is Raw.
    The strip tooltips name the mode ("Ch 2 of the Raw recording").
  - The row's plain **Test** still records with NAudio. Its take becomes the
    Standard line, marked "effects not checked".
  - The lines are a ListBox, so they're keyboard- and UI Automation-selectable.
  - Each line also shows what its mode means.
  - Log entries: "A/B recording (Raw, Call, Standard) started" and the
    outcome.
- **Limitations.**
  - "What the other side hears" is approximated by the Call take: the driver's
    and Windows' communications processing.
  - The call app's own processing (e.g. Teams noise suppression), the codec and
    the network come on top of that, and can't be captured here.
  - On some drivers Standard and Call are the same processing. On the Intel
    array both report echo cancellation and noise suppression.
  - Raw *output* (playback) isn't covered.
- **Verified** (2026-11-11, on the development machine). Only the Intel array was recorded.
  - Probe (`n4probe`, silent, no playback):
    - both active mics report raw support;
    - Raw, Call and Standard opened *at the same time* on the Intel array;
    - effects: Standard and Call reported echo cancellation and noise
      suppression, Raw reported none;
    - format: 48 kHz, 4 ch in all modes.
    - What the levels show:
      - the processed takes are one signal copied to all 4 channels, about
        −66 dB RMS in a quiet room;
      - Raw is four distinct capsules at about −40 dB;
      - so noise suppression removes about 25 dB of room noise.
  - UI (UI Automation):
    - Record A/B was stopped after ~3 s; Raw playback started and was stopped
      after ~0.5 s;
    - the three lines filled in (Raw −40.2 dB "no effects"; Call and Standard
      −47.5 dB, echo cancellation + noise suppression);
    - selecting a line switched the channel strip between Standard and Raw;
    - the plain mic Test replaced the Standard line;
    - RECORDINGS is hidden for outputs, and the log entries are right.
  - The layout was checked by screenshot at 1200×800 and at a taller size.
- **Not yet verified (needs manual testing):**
  - Listening to the A/B takes.
  - Recording the Jabra mic. Opening it switches the dongle to call mode, so
    the automated checks avoided it. It reports raw support.
- Found along the way: the Jabra Link 390 mic reports form factor 4
  (Microphone), not 5/6 (Headset). So N1's call-mode hint, which is keyed on
  5/6, never showed for it. Fixed 2026-11-23 by matching container IDs (see
  "Small follow-ups" below).

## Light theme and high contrast (2026-11-25)
`Views/ThemeManager.cs`, `Views/Themes/Dark.xaml`, `Views/Themes/Light.xaml`; `Theme.xaml` keeps the sizes and styles.

- **Mechanism.** The palette is the first merged dictionary of `App.Resources` (Dark.xaml in `App.xaml`, so the XAML
  designer still has colours). Every palette reference in the views is a `DynamicResource` (163 of them), so
  replacing that dictionary repaints the running app. Brushes in setters can't simply be recoloured instead: WPF
  freezes them when a style is sealed. Code that builds brushes from palette colours (the level graph's gridlines and
  gradient brushes, the title bar) listens to `ThemeManager.ThemeChanged`.
- **Choice**: `--theme=` override, then `SystemParameters.HighContrast`, then
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` (missing = light, as in
  Windows). Re-evaluated on `SystemEvents.UserPreferenceChanged` (General / Color / VisualStyle / Accessibility) and
  when `SystemParameters.HighContrast` changes.
- **High contrast** builds the palette from `SystemColors` (Window, WindowText, Highlight, HotTrack, GrayText):
  no translucent overlays, every text level in WindowText, the selected row outlined in Highlight (a 2 px top/bottom
  border on each cell that is transparent in the other palettes) rather than filled, and the title bar left to
  Windows (`DWMWA_CAPTION_COLOR` = default).
- **Title bar**: `DWMWA_USE_IMMERSIVE_DARK_MODE` 1 for dark, 0 for light and high contrast; caption colour = the
  palette's `SurfaceBase`.
- **Light palette**: white panels on a light grey window; the meaning colours are darker than in the dark palette
  (accent #0F6CBD, positive #107C41, caution #8A5300, negative #C42B1C) so they read as text on white.
  `ThemeTests` checks both palettes: same keys as `ThemeManager.PaletteKeys`, primary and secondary text ≥ 4.5:1 on
  every surface and on hovered / selected rows, tertiary text and the meaning colours ≥ 4.5:1 on the surfaces. The dark
  palette's tertiary text failed on raised surfaces (3.97:1) and is now #9C9CA3.
- Verified: screenshots with `--theme=light`, `dark` and `high-contrast` (the last with this desktop's normal system
  colours, since contrast themes are off here), and the live switch dark → light → dark in a scratch harness that
  opens the real main window and swaps the palette (everything repainted, `ThemeChanged` raised twice). Not checked:
  a real Windows contrast theme, the app-mode change coming from Windows itself (the registry value wasn't changed on
  the maintainer's machine), Windows 10.

## Device grouping (2026-11-25)
`Services/DeviceGrouping.cs` (pure, unit-tested), `ViewModels/DeviceListGroup.cs`, `ListSection` / `SectionExpander`
in `Theme.xaml`.

- **Key**: `DEVPKEY_Device_ContainerId`; Windows' "this PC" container (`00000000-0000-0000-ffff-ffffffffffff`) is
  "This PC", endpoints without one are "Other". On the desktop each old HDMI output has a container of its own (one per
  monitor ever connected), so several "High Definition Audio Device" groups appear when Not present is shown.
- **Names**: the container's own name (`DEVPKEY_ItemNameDisplay` through `DevGetObjectProperties`,
  DevObjectTypeDeviceContainer) would be ideal, but on the desktop every call took 60 s and then failed with
  ERROR_FILE_NOT_FOUND, so the name comes from the endpoints: `PKEY_DeviceInterface_FriendlyName` (the part in brackets
  of "Speakers (Jabra Link 380)", a "2- " duplicate prefix removed), except for display endpoints (form factor 9),
  whose interface is the graphics card's audio: there the endpoint part ("ASUS VP28U") is used, unless it's generic
  ("Digital Output", "NVIDIA Output"). The most common name among the active endpoints wins.
- **Grouping in WPF**: the view is grouped by a `DeviceListGroup` object per row (`SectionGroup` or `DeviceGroup`,
  swapped by `MainViewModel.ApplyGrouping`), sorted by `GroupDescription.CustomSort`. Refresh rebuilds every row, so
  the group objects are cached by key in the view model; they carry `IsExpanded`, which is why a collapsed group stays
  collapsed. The group template is an `Expander`: with a plain ToggleButton heading the GroupItem exposed no
  expand / collapse pattern to UI Automation (screen readers couldn't open a group).
- Verified on the desktop with all states shown: 14 groups, each collapsed through UI Automation; collapsed state
  survives Refresh; switching back restores OUTPUTS / INPUTS. Not checked: the laptop (Jabra Link 390 should group
  its speaker and mic, the Intel array and Realtek speakers under This PC), keyboard navigation across collapsed groups.

## Device inventory: the Driver tab (2026-11-25)
`Services/DeviceInventoryService.cs`, `Interop/DeviceNode.cs` (cfgmgr32), `Interop/UsbHub.cs`; pure helpers in
`Services/InventoryFormat.cs` (unit-tested).

- **Endpoint → device.** Every endpoint is a device node `SWD\MMDEVAPI\{endpoint ID}`; its parent is the audio device
  whose driver created it (e.g. `USB\VID_046D&PID_085C&MI_02\…`, `HDAUDIO\FUNC_01&VEN_10DE…`). Nodes of devices
  that aren't connected are found with `CM_LOCATE_DEVNODE_PHANTOM` and still carry their driver properties. Old
  endpoints whose device was removed from Device Manager have no node at all; the tab says so.
- **Connection** is the first real bus walking up from the device. A Bluetooth LE Audio headset (the desktop's Jabra
  Evolve3 75, 2026-11-25) is `APXENUM\{2D68507B…}&AUDIO\…` (Windows' audio proxy) under `BTHLE\DEV_…`, whose chain
  ends at the USB Bluetooth adapter: without that rule the tab showed the adapter's USB details as the headset's.
- **USB speed** comes from the hub: `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX` on the hub's interface
  (`GUID_DEVINTERFACE_USB_HUB`) with the port number (`DEVPKEY_Device_Address` of the USB device), opened with
  `GENERIC_WRITE` like USBView; no admin rights needed. `_EX_V2` adds "SuperSpeed capable", used for the "connected
  slower than it could" note. Checked on the desktop: C922 high speed / USB 2.0, the MSI lighting controller and the
  ASUS Bluetooth adapter full speed / USB 1.1, which matches their descriptors.
- **APOs** are in `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{Render|Capture}\{guid}\FxProperties`,
  values named `{fmtid},pid`: `PKEY_FX_*` (d04e05a6…: 5 SFX, 6 MFX, 7 EFX, 13–15 their composite lists, 1/2 legacy LFX
  / GFX, 3 the enhancements page), `PKEY_*FX_ProcessingModes_Supported_For_Streaming` (d3993a3f…, 5–7) and
  `PKEY_AudioEndpoint_Disable_SysFx` (1da5d803…,5). Names: `HKLM\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects`
  (`FriendlyName`), else the COM class name, else the driver package. Packaged APOs (Realtek's on this desktop) are in
  neither registry list; their `FxProperties` hold `{APO CLSID},100` = the instance ID of the package's software device
  (`SWD\DRIVERENUM\…#REALTEKAPO…`, "Realtek Audio Effects Component"), which also names Windows 11 effect packs that
  sit in no slot (Voice Clarity on the C922).
- Reading one endpoint takes ~7 ms (27 not-present endpoints measured from PowerShell through the app's assembly).
- Not checked: the laptop (Jabra Link 390, Intel array, Realtek HD Audio), a device with a Device Manager problem, a
  SuperSpeed device held back by a USB 2 port, classic (non-LE) Bluetooth headsets.

## Visual refresh (2026-11-25)
Branch `feature/visual-refresh`, one commit per item of "Visual refresh" in [TODO.md](../TODO.md). The layout stays:
device list on top, details below.

- **Theme.** `Theme.xaml` is merged in `App.xaml`, not in the window: tooltips live in their own popup window. It holds
  the palette (three surface levels, three text colours, accent / positive / caution / negative), the type scale and
  the icon sizes. Views use only those names. Tracks and outlines are translucent white, so they also show up on a
  selected row.
- **Title bar.** `Interop/WindowTheme.cs` sets DWM attributes 20 (dark mode, Windows 10 2004+) and 35 (caption colour,
  Windows 11). Older versions return an error, which is ignored.
- **PROPERTIES** was an unstyled `ListView`; now a `DataGrid` in the event log's style, with resizable columns
  (`LogHeaderResizable` has the `PART_RightHeaderGripper`).
- **Sections.** The default view is grouped by `DeviceRowViewModel.SectionText`. A grouped DataGrid doesn't recompute
  star columns when its viewport changes, so `DeviceGrid_ScrollChanged` sets the DEVICE column's width.
- **Icons** come from the form factor (`DeviceRowViewModel.IconGlyph`), so they are only as good as the driver: the Jabra
  Evolve3 75 dongle reports "Speakers" and "Microphone".
- **Header card.** The role pills are a `ContentControl`, because a `ContentPresenter`'s own data context is its content
  and triggers on it would resolve against the wrong object.
- **Level graph.** The gradient brushes use absolute mapping, so a colour always means the same dB value. Peak hold:
  1.5 s, then 20 dB/s. Smooth scrolling animates one `TranslateTransform` per sample.
- **Tabs.** With no tab open, the side-panel column shrinks to the tabs (Auto width) and the graph spans all columns
  (`ApplySidePanelLayout`).
- Verified by screenshot at 1200×800 and at 900 px width (the minimum), with the side panel open and closed; filters,
  tabs and selection by UI Automation; tooltips and the graph's loud levels in a scratch harness with synthetic
  samples; the test clip on a *muted* output (its meters still move). CPU use with the graph running: 4.7 % of one core
  before, 3.8 % after (the difference is noise).
- Not checked: dragging the splitters and the property columns, Windows 10, Windows high
  contrast mode, "Copy ID" (it would have overwritten the maintainer's clipboard).

## Side-panel tabs (2026-11-11)
Superseded in looks by "Visual refresh" above: the tabs are horizontal and labelled now; the rest still applies.

The right-hand column now has four tabs: **PROPERTIES**, **EVENTS**,
**PROCESSES** (the apps using the selected device, from N1) and **RAW
RECORDING** (A/B recording, from N4).
- One panel shows at a time (`MainViewModel.OpenSidePanel`, enum `SidePanel`).
  Clicking the open tab collapses the column.
- Each tab has an icon plus a vertical label. The labels hide when the strip
  is too short for all four (`SideTabsScroll_ScrollChanged`), e.g. at
  1200×800. Tooltips name every tab.
- The open tab is highlighted (accent border and text, via a `FlatStripToggle`
  IsChecked trigger). The chevrons were replaced by the icons.
- Moving PROCESSES and RAW RECORDING out of the left column gives the level
  graph and the channel strip their full height back.
- Verified by UI Automation: exactly one tab is on at a time; each opens its
  own panel; closing collapses the column; PROCESSES lists Webex, the Cisco
  service, system sounds and this app with process names and PIDs; RAW
  RECORDING shows its hint for an output.
- Checked by screenshot at 1200×800 (icons only) and at a taller size (labels
  shown).

## Property names and values (2026-11-11)
Goal: give the ~180 unnamed endpoint property keys readable names where possible, and show property *values* in a
readable form.

- **Research.** On the development machine, the 29 endpoints carry 207 distinct keys, of which 181 had no name.
  - **Online:** Microsoft documents none of them. Community sources only show example values for a few keys:
    - [alax.info](https://alax.info/blog/1279): `{b3f8fa53-…},6` holds a device name;
    - [sogen PR #1502](https://github.com/momo5502/sogen/pull/1502): `{9c119480-…},1` holds the endpoint's device
      interface path.
  - **Windows property schema:** none of the 181 resolve through `PSGetNameFromPropertyKey`. The lookup was checked
    with known keys, e.g. `System.Devices.ContainerId`.
  - **Windows' own PnP data:** this is how keys were confirmed. Each candidate's value was compared, per endpoint,
    with `Get-PnpDeviceProperty` on the endpoint device (`SWD\MMDEVAPI\<id>`) and on the audio device behind it.

  | Key | Holds | Matched |
  |---|---|---|
  | `{b3f8fa53-0004-438e-9003-51a46e139bfc},6` | audio device name | 27/29 (1 stale after a driver change, 1 console-encoding artefact) |
  | `{9c119480-ddc2-4954-a150-5bd240d454ad},1` and `,9` | endpoint device interface path | 6/6 and 20/20 |
  | `{9c119480-ddc2-4954-a150-5bd240d454ad},2` and `,10` | endpoint device instance ID | 6/6 and 20/20 |
  | `{80f111c3-b103-42e1-afb6-db7a6fa8be1f},0` | audio device's first hardware ID | 13/13 (USB devices) |
  | `{83da6326-97a6-4088-9453-a1923f573b29},3` | driver record: INF:hash:section:version:hardware ID | 25/29 (4 recorded before a driver update) |

  `{83da6326-…},3` is *not* `DEVPKEY_Device_ConfigurationId`. Windows lists that key separately, with a different
  format.
- **Names** live in `PropertyKeyNames.Undocumented`: a display name plus a note on how it was confirmed.
  - The note is the name's tooltip, and the Key column says "undocumented".
  - No PKEY_ symbol is invented.
- **GUID names.** The PropertyKeyNameGenerator now also writes `Interop/KnownGuidNames.g.cs` with 264 audio GUID
  constants from the Win32 metadata (jack/node types, categories, sample formats, processing modes, effect types).
  - In the metadata these are mostly empty structs with a GuidAttribute, which is why an earlier field-only scan
    missed them.
  - `AudioEffectNames` (N4) now uses this table, which adds the two newer effect types: far-field beamforming and
    deep noise suppression.
- **Values.** `Services/PropertyValueFormatter.cs` decodes in two ways.
  - **By key**, for documented properties:
    - form factor;
    - jack type and association (GUID names);
    - speaker masks;
    - Disable_SysFx;
    - event-driven support;
    - default/max volume as 16.16 fixed-point dB;
    - `KSAUDIO_MIC_ARRAY_GEOMETRY`: angles in 1/10000 rad, mm, Hz, per Microsoft Learn.
  - **By shape**, for any value:
    - WAVEFORMATEX/EXTENSIBLE, only when every field is consistent;
    - VS_FIXEDFILEINFO;
    - 16-byte SYSTEMTIME with every field in range;
    - Latin UTF-16 text in a blob, including fixed-size text fields such as the spatial-sound format names;
    - dates as ISO;
    - known GUIDs;
    - endpoint IDs resolved to the endpoint's name.
  - Shape decoding says what a value *contains*, never what an undocumented key *means*.
- **Result on the development machine:**
  - 33 of 207 keys named (26 from the SDK and existing tables, 7 undocumented); 44 keys with decoded values.
  - Examples: "Microphone (4)", "Microphone array", "20 dB", "48 kHz · 16-bit PCM · 4 ch", "Version 10.0.26100.9711",
    and the spatial-sound name "Windows Sonic for Headphones".
  - The Intel array's geometry decodes as a linear array of 4 subcardioid mics at y = −91, −55, 55, 91 mm.
- **Still unnamed (about 170):** most belong to driver/APO-private sets, such as `{f112024a-…}` (58 keys) and
  `{5510c7ab-…}` (14). No public source documents them, so they stay raw.
- **Verified:**
  - A probe that calls the app's `DeviceDetailsService` checked every endpoint.
  - UI Automation and a screenshot checked the PROPERTIES tab for the Intel mic: named rows, decoded values, and raw
    values in the tooltips.

## Small follow-ups (2026-11-23)
Built on a second machine: a desktop with Realtek USB Audio, an ASUS VP28U
monitor (NVIDIA HDMI audio), a Logitech C922 webcam mic, and not-present
Jabra Evolve3 75 / Link 370 / Link 380 endpoints.

- **Call-mode hint for form-factor-4 headset mics (N1).**
  - `DeviceEnumerationService` reads `DEVPKEY_Device_ContainerId`
    (`{8c7ed206-…},2`, VT_CLSID) for every endpoint. A capture endpoint with
    form factor 4 gets `DeviceInfo.LinkedOutputName` when a render endpoint
    has the same container ID; an active one is preferred.
  - The container `{00000000-0000-0000-ffff-ffffffffffff}` is ignored. Windows
    gives it to every built-in device, so on this machine the Realtek mic
    (form factor 4) and the Realtek headphones (form factor 3) share it.
  - The output's form factor isn't checked. The Jabra Evolve3 75 reports
    "Speakers" (1) and "Microphone" (4) for one headset.
  - The tooltip names the linked output and says "if that is a headset".
    A USB monitor with a webcam mic would also match, so the wording is
    hedged.
  - Probe through the app's own `DeviceEnumerationService`: 31 endpoints in
    21 ms. "Microphone (Jabra Evolve3 75)" was linked to "Speakers (Jabra
    Evolve3 75)". The Realtek mics and the C922 webcam mic were not linked.
    Headsets with form factor 5 were flagged as before.
- **Mic released while minimised.** `MainViewModel.IsWindowMinimized`, set
  from `Window.StateChanged`, makes `UpdateCaptureStream` pass null to
  `SetCaptureStreamDevice`. Tests and A/B recordings open their own streams,
  so they are not affected.
  - Verified with UI Automation and a session probe of the app's PID: with the
    C922 mic selected, its capture session was active; after minimising there
    was none; after restoring it was active again.
- **Event log on disk (N2).** `Services/EventLogFile.cs`: one JSON Lines file
  per local day, written by `EventLogExporter.ToJsonLine`.
  - Merging replaces entries, so `EventLogViewModel` keeps an "unsaved" list
    (merged entries replace theirs by reference: `AudioEvent` is a record).
    Every 2 s, the leading entries whose last merge is more than 3 s old are
    written. Merge windows are at most 1 s, so a written entry is final, and
    stopping at the first unsettled entry keeps the file in order.
  - Writes are chained tasks on the thread pool. On close, everything left is
    written and the app waits up to 2 s. The first write error goes to the
    status bar; later ones are ignored.
  - "Clear" empties the panel only. The file keeps everything.
  - At startup, files dated more than 13 days before today are deleted (14
    days are kept).
  - Verified: the start entry was written after ~5 s; closing the app within
    1 s of starting still wrote its line; a file dated 14 days ago was
    deleted and one dated 13 days ago was kept.
- **Not yet verified (needs manual testing):**
  - The hint with a form-factor-4 headset mic in a real call (no such headset
    was connected).
  - The log across midnight (the file is chosen per entry, so it should split).

## .NET 10 migration (2026-11-23)
.NET 8 support ended on 2026-11-10; .NET 10 is the current LTS (supported until November 2028).

- **Changes.** Only the target frameworks changed: `net10.0-windows` for the app and the publish profile (also its
  `PublishDir`), `net10.0` for `tools/PropertyKeyNameGenerator`, and `dotnet-version: 10.0.x` plus the publish path
  in CI. No code changes, no package updates: NAudio 2.2.1 and the Win32 metadata package work as they are.
- **Build.** SDK 10.0.404: 0 warnings, 0 errors for the app and the generator. The generator's output
  (`PropertyKeyNames.g.cs`, `KnownGuidNames.g.cs`) is byte-identical. A CI-style publish
  (`-p:PublishProfile=win-x64-selfcontained -p:Version=…`) gave a 75.9 MB single-file exe with the version stamped
  in.
- **Verified in the app** (desktop machine, UI Automation and screenshots; silent: both outputs were already muted at
  0 %, only the C922 webcam mic was opened):
  - the process loads `coreclr.dll` from the `net10.0-windows` output;
  - 31 endpoints enumerated; volume and mute read back as the real endpoint state (checked separately with NAudio);
  - PROPERTIES, EVENTS, PROCESSES and RAW RECORDING tabs open; the property table and live levels fill in;
  - selecting the C922 mic opens its meter stream, minimising releases it, restoring reopens it;
  - Record A/B captured Raw, Call and Standard at the same time (our IAudioClient2 interop), then playback was
    stopped;
  - the event log file got its start line; the app exits with code 0.
  - Screenshots of the .NET 8 and .NET 10 builds in the same state were identical.
- **Verified by the maintainer:** recording and playback, and Set Both (default + communications). The CI workflow
  built, tagged and released the .NET 10 exe. It warned that `actions/checkout@v4` and `actions/setup-dotnet@v4`
  target the deprecated Node.js 20, so they were moved to `checkout@v7` and `setup-dotnet@v6` (both Node.js 24). Our
  inputs (`fetch-depth`, `dotnet-version`) didn't change. Checkout v6+ keeps the credentials in a separate file,
  which still works for the workflow's `git push` of the tag.
- **Not verified:** volume changes, and the laptop hardware (Intel array, Jabra Link 390).

## Bluetooth connect / disconnect (2026-11-26)

The Windows Sound settings' **Connect** / **Disconnect** button for a Bluetooth headset is available in the toolbar.

- **Mechanism.** The Bluetooth audio drivers (A2DP `BTHENUM`, Hands-Free `BTHHFENUM`) support two one-shot KS
  properties in `KSPROPSETID_BtAudio` (`7fa06c40-b8f6-4c7e-8556-e8c33a12e54d`): `KSPROPERTY_ONESHOT_RECONNECT` (0)
  and `KSPROPERTY_ONESHOT_DISCONNECT` (1), sent as a GET with no data. The values were read from the Win32 metadata;
  like other GUID constants there, the property set is an empty struct with a GuidAttribute, not a field (lesson 16).
- **Reaching the driver** (`Interop/BluetoothAudioControl.cs`). Endpoint `IMMDevice` → `IDeviceTopology` → connector
  0 → `GetConnectedTo` (the KS filter's connector) → `IPart.GetTopologyObject` → `IDeviceTopology.GetDeviceId`
  (e.g. `{2}.\\?\bthhfenum#bthhfpaudio#…\wave`) → `IMMDeviceEnumerator.GetDevice` on that ID →
  `Activate(IKsControl)` → `KsProperty`. A Classic headset has two filters — A2DP behind "Headphones", Hands-Free
  behind the "Headset" output and mic — so `BluetoothConnectionService` collects the filter IDs of every Bluetooth
  endpoint in the selected device's container, de-duplicates them and signals each once, on a pool (MTA) thread.
  The enumerator is never `ReleaseComObject`ed: by CLSID it can be the same RCW as NAudio's (lesson 15).
- **Which devices.** `DeviceInfo.IsBluetooth` comes from the endpoint's device-tree chain
  (`InventoryFormat.IsBluetooth`, the same first-real-bus rule as the Driver tab's "Connection"), cached per endpoint
  in `DeviceEnumerationService`. USB dongles are USB to Windows and stay disabled. The button needs the endpoint to
  be Active (→ Disconnect) or Unplugged (paired but not connected → Connect); Not present means unpaired.
- **Verification.** A scratch harness opened `IKsControl` through this path on all three Evolve3 75 endpoints without
  sending anything; in the app UI Automation showed the button disabled with the right tooltip for the Realtek
  speakers and the webcam and "Disconnect" for the connected Jabra. The maintainer then used Disconnect and Connect on
  the Jabra Evolve3 75 (Bluetooth Classic, laptop): both worked. LE Audio (`APXENUM` under `BTHLE`) is untried.

## Per-app routing (N6, 2026-11-27)

The Processes tab's OUTPUT / INPUT column sets the device an app uses instead of the Windows default, the same
setting as "App volume and device preferences" in the Windows Sound settings.

- **Interface.** There is no public API. `Interop/AudioPolicyConfig.cs` activates the WinRT factory
  `Windows.Media.Internal.AudioPolicyConfig` (`RoGetActivationFactory`) and calls three methods of its undocumented
  `IAudioPolicyConfigFactory`: `SetPersistedDefaultAudioEndpoint`, `GetPersistedDefaultAudioEndpoint` and
  `ClearAllPersistedApplicationDefaultEndpoints` (declared, never called: it would wipe every app's setting). The
  method order follows EarTrumpet's declaration. .NET no longer supports `InterfaceIsIInspectable`, so the interface is
  declared as IUnknown with three placeholder slots for IInspectable's methods. The interface ID changed in Windows
  build 21390: `ab3d4648-…` is tried first, then Windows 10's `2a59116d-…` (same layout as far as is known; untested).
- **Values.** Device IDs go in and out as HSTRINGs in device-interface form,
  `\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{guid}#{interface class}` (render `e6327cad-…`, capture `2eef81be-…`);
  `ToInterfacePath` / `FromInterfacePath` convert, unit-tested. An empty value means "follow the default". Set is
  called for the console and multimedia roles, like the Sound settings; Get reads multimedia.
- **Scope.** Windows stores the setting per app (its executable), not per process: it outlives the process and also
  applies to the app's other processes. Get returns `E_INVALIDARG` for a process that hasn't used audio (and for
  some service processes); the Processes tab only lists processes with audio sessions, so that shows up only as
  "—" with the reason in the tooltip. Not offered for the system-sounds session (PID 0), this app's own sessions or
  exited processes.
- **Threading.** The factory is created on first use on the UI thread and only used there (lesson 3). Routes are
  read only while the Processes tab is open: one call per listed app whenever the session list changes.
- **UI.** The menu is a `ContextMenu` built in code-behind (`RouteButton_Click`) from `AppRouting.BuildChoices`:
  "Windows default (current default)", a separator, every active endpoint of the same direction by name, and, if the
  app is set to an endpoint that isn't active, that one marked unavailable. Theme.xaml got flat `ContextMenu`,
  `MenuItem` and separator styles (implicit, app-wide; no submenus or shortcut column), and `FlatButton` now honours
  `HorizontalContentAlignment`. Each change is logged as an "App device" event (Defaults filter).
- **Verification.** A scratch harness first checked the vtable: it opened a silent stream, set its own output to
  another endpoint, read the same ID back, and reset it. Then end to end via UI Automation on the desktop: a scratch
  process holding a silent idle session on the default output showed "Default"; picking the Jabra in its menu showed
  the Jabra, and "Windows default" restored "Default" (status line and two events as expected). The maintainer then
  connected a second Bluetooth headset (Jabra Evolve 75 next to the Evolve3 75) and confirmed an app's sound moves from
  one to the other. Windows 10 is still untried.

## Per-app volume and mute (N6, 2026-11-27)

The Processes tab's VOLUME column sets an app's own volume and mute on the selected device (its session's
`ISimpleAudioVolume`), the same as the Windows volume mixer. It works on capture sessions too (an app's mic level).

- **Threading.** Session objects belong to `AudioSessionService`'s MTA thread (lesson 3), so
  `SetSessionVolumeAsync(deviceId, sessionKey, volume?, mute?)` queues a request and wakes that thread, which applies
  it before its next scan and completes the task with null or the error. Requests for one session that pile up during
  a slider drag are merged (latest volume, latest mute). The session is found by its instance identifier on a fresh
  enumeration; a rescan is requested afterwards so the list shows the new values.
- **Row.** `SessionRowViewModel` mirrors the device rows: `VolumePercent` / `IsMuted` setters raise "edited by user"
  events, scans update them silently. For 1.5 s after a user change, scanned values are ignored, so a scan taken
  before the change reached Windows doesn't snap the slider back. Values are whole percent, 0–100. Not offered for
  this app's own sessions (its meter capture and tests) or for apps that have exited; the system sounds can be set.
- **Not logged (historical).** Initially, app volume changes only showed in the status line (mute) or not at all (slider). *(Updated later: per-app volume and mute changes are now logged and burst-merged in the Events timeline.)*
- **Verification.** End to end via UI Automation on the desktop: a silent scratch process printing its own session's
  volume and mute every 500 ms saw 0.35 and muted after the slider was set to 35 and the button toggled, and 1.00 /
  unmuted after both were restored. Then, with the maintainer's go-ahead, on Brave playing on the Jabra Evolve 75: a
  separate read-only NAudio reader saw Brave's session at 0.50, then muted, then back to 1.00 / unmuted after the
  original values were restored through the app. Unit tests cover the row (scan vs user edit, the hold, rounding, which sessions
  are adjustable).

## Endpoint settings: the Settings tab (N6, 2026-11-30)

The Settings tab gathers what the old Sound control panel keeps on a device's Advanced and Enhancements tabs.
`Services/EndpointSettingsService.cs` (reads and writes, on pool threads), `Models/EndpointFormat.cs` (pure,
unit-tested), `ViewModels/EndpointSettingsViewModel.cs`.

- **Mechanism.** Everything goes through the undocumented `IPolicyConfig` (`PolicyConfigClient`), whose methods were
  already declared: the audio service writes the MMDevices registry keys, which only it may write, so no admin
  rights are needed. `GetPropertyValue` / `SetPropertyValue` take a `bFxStore` flag: false for the endpoint's
  `Properties`, true for its `FxProperties`.
  - **Format:** `GetDeviceFormat(id, false)` returns the stored WAVEFORMATEXTENSIBLE (CoTaskMem, freed by us).
    `SetDeviceFormat(id, endpointFormat, mixFormat)` needs both: the mix format is 32-bit float at the same rate,
    channels and channel mask. Two surprises on the laptop (Windows 11 26300): `GetDeviceFormat(id, true)` returned
    the *stored* format too, not the driver default, and `ResetDeviceFormat` did *not* go back to the default (it
    stayed at 24 bit). So **Restore default** sets `PKEY_AudioEngine_OEMFormat` (`{e4870e26…},3`, a VT_BLOB read with
    `EndpointPropertyReader.TryGetBlob`) as the format instead.
  - **Format list:** each rate in 8–384 kHz × (16/16, 24/24, 32/24, 32/32 bits) at the current channel count and mask
    is offered to `IAudioClient::IsFormatSupported(EXCLUSIVE)` (bytes built by `EndpointFormat.ToBytes`, so a mic array
    keeps its mask 0 — NAudio's `WaveFormatExtensible` would invent one and every check failed). The details service
    already makes the same call on every selection, so this opens nothing new on a headset. The check over-promises:
    the laptop's Realtek speakers accept 8–192 kHz in exclusive mode but `SetDeviceFormat` refuses anything but
    48 kHz with `AUDCLNT_E_UNSUPPORTED_FORMAT` (also with enhancements off, so it isn't the APO). The app reports that
    in plain words and re-reads the stored format. The Intel array and the Jabra A2DP headphones offer only their
    current format.
  - **Exclusive mode:** undocumented keys `{b3f8fa53-0004-438e-9003-51a46e139bfc},3` (allow) and `,4` (priority),
    VT_UI4 0 / 1 (REG_DWORD in the registry); not set means on. Confirmed: with ,3 = 0 an exclusive-mode
    `IAudioClient::Initialize` fails with `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` (0x8889000E), with 1 it works.
  - **Enhancements:** `PKEY_AudioEndpoint_Disable_SysFx` (`{1da5d803…},5`) in the FX store, VT_UI4 1 = off. Offered
    only when `InventoryFormat.HasEffects` finds an APO in the endpoint's `FxProperties` (a PKEY_FX slot other than the
    UI page, or a driver package's `{APO},100`), since writing the key alone creates an `FxProperties` key.
- **After a change** the status line and a "Setting" event (Properties filter) say what changed. A format or
  enhancements change restarts the device's streams, so the selected mic's meter stream is reopened and the header's
  formats are re-read. Windows' own property-change notifications for the shown device trigger a re-read (debounced
  400 ms), so a change made in the Sound control panel shows up; a re-read of the same device updates the controls in
  place rather than rebuilding the panel.
- **UI.** The format picker is a flat button with a menu (like the Processes tab's device menu; the theme has no
  ComboBox style), the flags are `FlatCheckBox`es. The tab is read only while it is open, and only for active devices.
- **Spatial sound (historical):** Initially omitted because no endpoint registry property holds the choice and `ISpatialAudioClient` couldn't tell on from off. *(Updated later: implemented via the WinRT `Windows.Media.Audio.SpatialAudioDeviceConfiguration` API in `Interop/SpatialAudioConfig.cs`.)*
- **Verification.** Scratch harness (compiling the app's interop files) on the laptop's Realtek speakers (not a default,
  muted, not in use): each write read back through `IPolicyConfig` and the registry, exclusive open refused / allowed,
  formats set and restored. Then via UI Automation in the app: exclusive mode off / on, priority off / on,
  enhancements off / on (registry `0` / `1` each time), 24-bit picked and **Restore default**, 44.1 kHz refused with
  the message and the button back on 16 bit 48 kHz. A change made by the harness while the tab was open showed up
  without reselecting. Left as found except that the three flags are now stored explicitly (1, 1, 0 — the defaults).

## Communications ducking (N6, 2026-11-30)

"When Windows detects communications activity" (Sound control panel → Communications) is one per-user value:
`HKCU\Software\Microsoft\Multimedia\Audio\UserDuckingPreference`, a DWORD 0 = mute all other sounds, 1 = reduce
by 80 % (also what a missing value means), 2 = reduce by 50 %, 3 = do nothing. `Services/CommunicationsDuckingService.cs`
reads and writes it (no admin rights); unknown values read as the default. It sits at the bottom of the Settings tab,
outside the per-device part, so it shows even when no active device is selected; the menu follows the control panel's
order and wording. Ducking itself happens when an app opens a stream on the default communications device, so
checking the effect needs a real call on the maintainer's headset (lesson 5) and wasn't done; whether a running call
picks up a change is unknown. Verified: each menu pick wrote the expected value (UI Automation, laptop), and the value
was removed afterwards to leave the setting as it was.

## Hardware controls and the topology view (N6, 2026-11-30)

`Interop/DeviceTopology.cs` (`DeviceTopologyReader`), `Services/DeviceTopologyService.cs` (pool thread),
`Services/TopologyFormat.cs` (pure, unit-tested), `ViewModels/HardwareControlViewModel.cs`.

- **The walk.** Endpoint `IMMDevice` → `Activate(IDeviceTopology)` → connector 0 → `GetConnectedTo`. That lands on the
  *jack* (the far end of the signal path), not on the stream pin: the first version walked with the data flow
  (`EnumPartsOutgoing` for an output) and found only the jack. So the walk goes against the data flow for an output
  (`EnumPartsIncoming`: jack ← mute ← volume ← … ← stream pin) and with it for an input (`EnumPartsOutgoing`: mic
  jack → volume → ADC → pin), breadth first, each part once (by `IPart::GetGlobalId`, at most 200). A connector that
  is connected elsewhere (`IConnector::GetConnectedTo`) leads into the next filter — HD Audio has a topology filter
  and a wave filter, joined by "Software_Fixed" connectors — unless the other side is the endpoint itself (its
  topology's device ID is the endpoint ID). Every COM object is released after the walk; nothing is kept between
  calls, and writes walk again to find the part by its global ID.
- **What the laptop has.** Realtek speakers: jack → Master Mute → "Speakers" volume (−65.25…0 dB in 1/32 dB steps) →
  link → wave filter: DAC, and a `KSNODETYPE_AUDIO_ENGINE` node with its own volume, mute and peak meter, then the
  stream pins. Setting the "Speakers" node also moved the engine node: the driver links them, and both follow the
  endpoint volume (the list's slider). Intel array: "Mic Volume" (−96…+10 dB), "Mic Mute", a peak meter, ADC. Jabra
  A2DP and Hands-Free: volume and mute nodes. No boost and no AGC node anywhere; control interface names
  (`IControlInterface::GetName`) were all empty, so the part name or node type is shown.
- **Controls.** `TopologyFormat.Controls` offers every volume node with a range (slider from min to max, snapped to the
  driver's step, `SetLevelUniform` — all channels alike, like the Levels tab's main slider; the shown level is the
  loudest channel) and every mute, AGC and loudness node with a value (switch). Unnamed nodes are named by type and
  filter ("Audio engine (rearlineoutwavesst_a2d1)"). A slider drag sends many edits: while one is being applied the
  control only notes that another is pending, and the latest value is applied next; a re-read within 1.5 s of a user
  change is ignored for that control, and a re-read of the same set of controls updates them in place. Changes are
  logged as one "Setting" event per control and burst. The tab is re-read (debounced) when the device's volume or mute
  changes, since those move a node.
- **Topology view.** The Driver tab's last section, built by `TopologyFormat.Rows`: a muted "Filter" row where the walk
  enters a filter (its name is the last part of its device ID), then one row per part — jacks with their type and
  internal / external, nodes by type with name and values, stream pins and filter links — and the part's ID, node
  type symbol, control interfaces and filter in the tooltip. Only active endpoints have a topology.
- **Verification.** A scratch harness compiling the interop file read the topology of all four active endpoints on the
  laptop. In the app via UI Automation, on the Realtek speakers (by then the default output, after the maintainer's
  headset went off; muted throughout): "Speakers" set to −40 dB — status line and harness agreed, the engine node
  followed — and back to −65.25 dB. The mute switches weren't touched (unmuting is audible), and no boost / AGC node
  was available to try.

## Administrator rights (2026-11-27)

The app stays a single exe that runs unelevated (`asInvoker` in `app.manifest`); features that need administrator
rights are greyed out until the user restarts it elevated. A separate elevated helper was considered and rejected by
the maintainer: users should only ever download one exe.

- **Detection.** `AppElevation.IsElevated`: `WindowsPrincipal.IsInRole(Administrator)` on the process token, once at
  startup. With UAC on, an administrator's normal (filtered) token reports false, so only a copy started "as
  administrator" counts. Elevation can't change while a process runs.
- **Marking a feature.** `local:AdminOnly.IsRequired="True"` (an attached property, `Views/AdminOnly.cs`). Without
  admin rights it sets `IsEnabled = false` as a local value (replacing any IsEnabled binding, which is fine because the
  state is permanent), `ToolTipService.ShowOnDisabled`, and appends `AppElevation.AdminRequiredHint` to the control's
  own tooltip on Loaded (a bound tooltip isn't resolved while the XAML loads; a non-text tooltip is replaced). Elevated,
  it does nothing. *(Updated later: `AdminOnly.IsRequired` now marks **Restart Windows audio services**, **Remove ghost**, and **Monitor glitches**.)*
- **Restart.** **Restart as admin** calls `ShellExecute` with the `runas` verb on `Environment.ProcessPath` (the
  single-file exe), the same command-line arguments (re-quoted by `AppElevation.JoinArguments`, unit-tested against
  `CommandLineToArgvW`) and working directory. It runs on a pool thread because ShellExecute blocks while the UAC
  prompt is up; the button is disabled meanwhile. Only once the new process has started does this copy shut down
  (normal close: tests and streams stopped, event log saved). `ERROR_CANCELLED` (1223) means the user said no; the app
  keeps running and says so in the status bar.
- **Elevated look.** The button gives way to a shield + "Administrator" label; the window title gets
  "(Administrator)"; the event log's Started entry says "Started as administrator".
- **Toolbar width.** The extra button made the toolbar wider than the default window (1,200 px) can comfortably hold;
  below ~1,190 px the DockPanel clipped the filter chips (already below ~1,040 px before). `FitToolbar` (on the toolbar's
  SizeChanged and when a button label or chip count changes) drops labels until everything fits: "Also show", then the
  labels of Restart as admin, Disable/Enable, Connect/Disconnect and Refresh; those buttons keep icon, tooltip and
  accessible name. Measuring needs care: hiding a TextBlock only invalidates its direct parent's measure, so the
  enclosing Button answers `Measure` from its cache; the whole chain up to the toolbar is invalidated first.
- **Verification.** Unelevated on the desktop via UI Automation: button enabled, tooltip correct, no Administrator
  label, title without suffix; screenshots at 1,800 / 1,650 / 1,500 / 1,350 px (150 % scaling) show labels dropping
  one by one with all chips visible. The maintainer restarted it as administrator on the desktop (v0.8.0), where UAC
  is set to elevate administrators without prompting (`ConsentPromptBehaviorAdmin = 0`), so no prompt appeared.
  With the UAC prompt turned on, Yes opened the elevated window (and closed the old one), and No left the unelevated
  window running unchanged. UI Automation from an unelevated PowerShell can't drive an elevated window
  (UIPI), so checks of the elevated copy need an elevated shell.

## Disable / enable an endpoint (2026-11-26)

The Windows Sound settings' **Disable** ("Don't allow" in the Windows 11 settings) is available in the toolbar.

- **Mechanism.** `IPolicyConfig::SetEndpointVisibility(endpointId, visible)`, already declared next to
  `SetDefaultEndpoint` and called the same way (`PolicyConfigClient`). It works on one *endpoint*, not the device:
  the driver and the device's other endpoints keep running. Windows' audio service records it as a `0x10000000` flag
  on top of the real state in the endpoint's `MMDevices\Audio\{Render|Capture}\{guid}\DeviceState` (Stereo Mix,
  disabled by default, reads `0x10000001` = disabled + active), so it is kept per endpoint ID across reboots and
  reconnects; enumeration reports `DEVICE_STATE_DISABLED`. No elevation needed. Device Manager's "Disable device"
  (stops the driver, needs admin) is a different thing and isn't offered.
- **Keeping the row.** Disabled rows are hidden by default, so a row disabled here is pinned (`_keepShownId`) until
  another device is selected. `Refresh()` rebuilds the rows with `Devices.Clear()`, which makes the DataGrid push a
  *null* selection into `SelectedDevice`; the first build treated that as "another device was picked", unpinned the
  row and the selection jumped to the first visible row. `_isRebuildingRows` now marks the rebuild so those
  transient selection changes are ignored.
- **Verification.** UI Automation on the Realtek speakers and the Intel array (both not defaults): Disable → row
  stays, selected, "Disabled", button reads Enable; Enable → Active again; the array, disabled while selected (meter
  capture stream open), left the list once the speakers were selected, came back with the Disabled chip, and after
  Enable the app's capture session on it was Active again (checked with a NAudio session harness). The maintainer
  checked defaults (disabling a default moves it to another device; enabling moves it back) and the Jabra Evolve3 75
  Hands-Free mic (disabled, the headphones keep playing). Not tried: a USB dongle's mic (Jabra Link 390).
- **Test-script lesson.** The first run clicked the button twice blindly; with the bug above the selection had moved
  to the Jabra Headphones (default output), which the second click disabled (re-enabled within minutes; Windows
  restored the defaults). Scripts that press state-changing buttons must check the selected row before every click.

## Test failures, test steps and "Prime mic on connect" (2026-12-07)

Prompted by a Jabra Evolve3 75 (firmware bug, seen on the desktop over LE Audio, the laptop and an Android phone):
its first mic stream after connecting sounds robotic, the next is fine, and it often resets itself when a mic test
switches to playback — with the mic still open (the app's meter stream on the selected mic row), the headset has to
add the speaker direction. Windows logs nothing but the endpoints turning Unplugged (mic "Muted" first).

- **Tests fail when their device dies.** `AudioTestService.Play` (now used by the mic test too) watches
  `PlaybackStopped`'s exception and throws `PlaybackFailedException` when the stream reports an error or doesn't
  finish within the sound's length + 3 s (`PlaybackSlack`; a Bluetooth output can take a moment to start). Before,
  a dead output looked like a normal end and the test said "played it back". The mic test's recording phase ends on
  the capture's own `RecordingStopped` too, and a capture error fails the test (the partial take is kept).
  `AudioErrorText` turns the AUDCLNT HRESULTs NAudio passes on into words.
- **Test steps in the log.** `AudioTestSession.Report` raises `Progress` with a timestamp taken on the test thread;
  `MainViewModel` logs it as `TestProgress` ("Test"): recording started (with the format), playback started (with
  the recorded length), each A/B take's playback. The app's own UI timestamps lagged Windows' by up to 0.8 s while a
  test ended, so these carry their own time.
- **Prime mic on connect** (Settings tab, Bluetooth mics only, `CanPrimeSelectedMic`): kept per endpoint ID as a
  DWORD under `HKCU\Software\AudioDeviceDebugger\PrimeMicOnConnect` (`MicPrimingPreferences`). When a Bluetooth
  input's state notification goes to Active (Connect here, Windows, or the headset reconnecting itself),
  `PrimeMicAfterConnectAsync` waits 1.5 s, closes the app's own meter stream on that mic (`UpdateCaptureStream`
  skips mics in `_primingMics`), opens a capture for 2 s (`IAudioTestService.PrimeMicAsync`), waits 0.5 s for the
  endpoint to close, and reopens the meter. Skipped if a test uses the mic or it disconnected again. Logged as
  `MicPrimed` ("Prime"), naming apps that had the mic open meanwhile (their stream isn't restarted).
- Verified (desktop): unit tests; via UI Automation the option shows for an unplugged Bluetooth mic (old Evolve 75),
  not for a wired one, and writes / removes the registry value. The maintainer then tried priming on real connects of
  the Evolve3 75 (desktop, LE Audio): "works quite well". Not verified: the failure path and the progress lines (a
  mic test plays room sound on the headset). Priming only happens while the app is running.
