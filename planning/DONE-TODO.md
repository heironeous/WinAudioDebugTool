# Completed Features — Windows Audio Device Debugger

A historical record of everything built and shipped so far, moved here from [TODO.md](../TODO.md).
For user-facing guides, see [README.md](../README.md) and the [Everyday Troubleshooting Guide](../docs/user-guide.md).
Hardware-free logic is covered by automated unit tests (`tests/AudioDeviceDebugger.Tests`); remaining manual hardware checks live in [TODO-TESTS-MANUAL.md](../TODO-TESTS-MANUAL.md), and architectural notes for earlier milestones live in [docs/design-notes.md](../docs/design-notes.md).

## Project setup
- [x] Solution + WPF project (`.sln`, `.csproj`), .NET 10 LTS (.NET 8 until
      2026-11-23), NAudio 2.2.1
- [x] `.gitignore` for .NET build artifacts
- [x] `README.md` (features, build, usage), `TODO.md`, `docs/design-notes.md`,
      `docs/user-guide.md`
- [x] CI: GitHub Actions builds every push to `main` on `windows-latest` and
      tags it `vX.Y.Z` (version bump from conventional commits; see README
      "Versioning"); documentation-only pushes are skipped
- [x] Prebuilt releases on GitHub: each tag gets a release with the
      self-contained `.exe` and its SHA-256 checksum

## Device enumeration
- [x] Enumerate all active output (render) devices
- [x] Enumerate all active input (capture) devices
- [x] Include disabled / unplugged / not-present devices (with state shown)
- [x] "Refresh" button that re-enumerates devices and diffs against current list
- [x] Toolbar "Show:" checkboxes, one per non-active state — Disabled,
      Not present, Unplugged — each with its device count (Disabled and
      Not present hidden by default, Unplugged shown; Active always shown)
- [x] Auto-refresh on Windows device change notifications (plug/unplug events)
- [x] Flat, dark device list (`Views/Theme.xaml`): name + "Output ·
      Active" subtitle, quiet uppercase headers, hairline row separators,
      subtle hover/selection, dimmed inactive rows, thin meter/slider, flat
      mute and Test buttons; no images or shadows
- [x] Same flat theme for the toolbar buttons, Show: checkboxes, the
      side-panel tab strip, the level graph panel and the per-channel bars

## Default device roles
- [x] Show current default device for Render / Multimedia role
- [x] Show current default device for Render / Communications role
- [x] Show current default device for Capture / Multimedia role
- [x] Show current default device for Capture / Communications role
- [x] "Set Default" toolbar button for the selected device (Console + Multimedia roles)
- [x] "Set Comms" toolbar button for the selected device (Communications role)
- [x] "Set Both" toolbar button (Default + Communications in one click);
      all three are disabled unless the selected device is Active
- [x] Visual indicator in the device list for current defaults ("Role" column badge)

## Device details panel
- [x] Friendly name, endpoint ID, data flow, device state
- [x] Default format: sample rate, bit depth, channel count (shared-mode mix format)
- [x] Shared-mode mix format vs. exclusive-mode supported formats
- [x] Raw property store dump (all discoverable `PROPERTYKEY` values, via `device.Properties`)
- [x] Details panel rendering in the UI (name, ID, formats, property grid)
- [x] Layout: device list on top, details below (resizable); the property
      table is the PROPERTIES side-panel tab (collapsed by default) and the
      property store is only read while it is open
- [x] Human-readable property names: compiled-in table of all ~1,550 documented
      PKEY_/DEVPKEY_ keys generated from Win32 metadata
      (`tools/PropertyKeyNameGenerator` → `Interop/PropertyKeyNames.g.cs`) plus a
      manual table for confirmed undocumented keys; unknown keys keep their UID
- [x] Names for 7 undocumented endpoint keys whose meaning was confirmed
      against Windows' own PnP data (audio device name, hardware ID and driver;
      the endpoint's device instance ID and interface path), shown as
      "undocumented" with a note on how each was confirmed
      (see docs/design-notes.md, "Property names and values")
- [x] Readable property *values*: form factor ("Microphone (4)"), jack type and
      other GUIDs by their SDK names (264 generated from the Win32 metadata into
      `Interop/KnownGuidNames.g.cs`), channel masks, the 16.16 fixed-point
      default volume ("20 dB"), the microphone-array geometry, wave-format
      blobs ("48 kHz · 32-bit float · 2 ch (FL FR)"), version blocks, SYSTEMTIME
      and UTF-16 text in blobs, dates, and endpoint IDs resolved to names; the
      raw value stays in the tooltip
- [x] Raw-capture support (`RawProcessingSupported`) shown for inputs

## Testing devices
- [x] "Test" button per device row — plays a short generated music clip (TestMusic: drums, bass, chords, melody, bells; full-band, panned) for outputs, records 5s
      and plays it back for inputs
- [x] Start/stop toggle on the Test button (▶ / ■): stopping an output test
      ends the music; stopping an input test ends recording early and still
      plays the capture back (stop again to cut the playback)
- [x] Input tests show their phase on the button: "Test ■" while recording,
      "Playback ■" while playing the recording back
- [x] Test audio is converted to the output's shared-mode mix format (channel
      count + sample rate), so e.g. a 4-channel mic array plays back on stereo
      speakers (previously failed with E_INVALIDARG)
- [x] Clear pass/fail + error reporting if a device fails to open/start
      (shown in the bottom status bar)

## Volume control
- [x] Per-device volume slider (0–100%) + mute toggle in every active row,
      via `IAudioEndpointVolume` (`EndpointVolumeService`) — same setting as
      Windows' volume flyout; mic level for inputs
- [x] Stays in sync with external changes (flyout, media keys, other apps)
      via `OnVolumeNotification`; own changes are tagged with an event-context
      GUID so they don't echo back into the slider while dragging

## Per-channel testing
- [x] Channel strip in the details panel names each channel from the mix
      format's speaker mask (FL, FR, C, LFE, …; inputs "Ch n") with a live
      meter, dB readout and its own play button (`ChannelLayout`)
- [x] Outputs: test music on one channel only (others silent; LFE gets a
      120 Hz low-passed version), or "Cycle all" — a 1.5 s excerpt per
      channel in turn, with the sounding channel highlighted
- [x] Inputs: the last mic-test recording is kept per device; play any one
      channel (mono, on every speaker of the default output) or cycle
      through all of them; buttons disabled until a recording exists
- [x] Raw capture (IAudioClient2 stream options) to bypass mic-array processing
      and expose the individual capsules: Record A/B, then pick the Raw line
      for the strip (see "Raw recording" below)

## Live level metering
- [x] Real-time peak-level meter per device using `IAudioMeterInformation`
      — `LevelMeterService`. All Core Audio objects live on one dedicated
      MTA polling thread (IMMDevice can't cross from the UI STA: E_NOINTERFACE).
      Windows only feeds an input's meter while something records from it,
      so the *selected* input (only) gets a silent shared-mode capture
      stream; it closes when the selection moves. Opening a headset mic
      switches it into call/hands-free mode, so no mic is held open otherwise
      (a running mic test keeps its own capture open while recording)
- [x] Rolling graph (time-series) for the selected device — `LevelGraph`
      control in the detail panel
- [x] Simultaneous mini-meters next to every device in the list — a live
      `ProgressBar` per row, all updating independently and concurrently
- [x] Per-channel peak levels where the endpoint reports more than stereo
      (`SelectedDeviceChannelPeaks` in `MainViewModel`, rendered as a row of
      vertical bars below the rolling graph in the detail panel)
- [x] All meters (row bars, level graph, per-channel bars) on a dB scale,
      −60…0 dBFS (`Models/LevelScale`), with dBFS tooltips, a live readout
      and −12/−24/−36/−48 dB gridlines on the graph

## Packaging
- [x] `dotnet publish` profile for a single self-contained `.exe`
      (`Properties/PublishProfiles/win-x64-selfcontained.pubxml`)
- [x] App icon / metadata (version, product name) — `Assets/app.ico` +
      `app.manifest` (DPI awareness, OS compatibility, no elevation) wired
      up via `ApplicationIcon`/`ApplicationManifest` in the `.csproj`

## Apps using a device (N1)
- [x] Per-endpoint audio sessions, polled every 500 ms (`AudioSessionService`)
- [x] Device row subtitle "· In use by Webex" (+N) while another app streams;
      tooltip lists every app session with PIDs
- [x] Call-mode hint on headset mic rows that are in use (form factor 5/6)
- [x] PROCESSES side-panel tab: app, process · PID, Streaming/Idle, app
      volume (volume mixer) and a live level per session

## Event timeline (N2)
- [x] EVENTS side-panel tab: devices added/removed/state changes, default
      changes, volume/mute (Windows vs this app), tests, apps starting and
      stopping streams, optional property changes
- [x] Bursts merged (default-change callbacks, slider drags), "was X" for
      previous defaults, names kept for removed devices
- [x] Filters by category and "selected device only"; Copy; Export… as CSV,
      Markdown or JSON Lines

## Raw recording (N4)
- [x] Own IAudioClient2 interop (NAudio can't set stream categories or the
      RAW option) — `Interop/AudioClient2.cs`, `Services/ModeCapture.cs`
- [x] RAW RECORDING side-panel tab: **Record A/B** captures the selected mic
      as Raw, Call (communications category, what Teams/Webex receive) and
      Standard *at the same time*, then plays Raw and Call back to back
- [x] Per take: level, format, duration, per-channel RMS/peak, and the effects
      Windows reports for the stream (echo cancellation, noise suppression, …;
      Windows 11)
- [x] Play any take whole, or pick it for the channel strip to hear single
      channels / mic-array capsules

## Side panel
- [x] Four tabs at the right edge — PROPERTIES, EVENTS, PROCESSES, RAW
      RECORDING; one open at a time, clicking the open tab collapses it
- [x] Tab labels hide (icons only) when the strip is too short for all four
- [x] Role column shows "Default" and "Comms" on separate lines (each with a
      tooltip), matching the name/subtitle lines; row height unchanged

## Runtime
- [x] Moved to .NET 10 LTS (2026-11-23): .NET 8 support ended on 2026-11-10.
      The app, the property-key generator, the publish profile and CI target
      .NET 10; no code changes were needed
      (see docs/design-notes.md, ".NET 10 migration")

## Small follow-ups (2026-11-23)
- [x] Call-mode hint for headsets whose mic reports form factor 4
      ("Microphone"), e.g. the Jabra Link 390 — the mic is matched to an
      output with the same container ID (`DEVPKEY_Device_ContainerId`); the
      built-in "this PC" container is ignored (N1)
- [x] Close the selected mic's meter stream while the window is minimised;
      it reopens on restore (live level metering)
- [x] Persist the event log to disk: JSON Lines in
      `%LOCALAPPDATA%\AudioDeviceDebugger\events-YYYY-MM-DD.log`, same format
      as Export… → JSON Lines; files older than 14 days are deleted at
      startup (N2)

## Visual refresh (v0.3.0, 2026-11-25)
Built on `feature/visual-refresh`, one commit per item, merged in PR #1. It
replaces the look described under "Device enumeration" and "Side panel"
above (Show: checkboxes, ROLE column, icon strip at the right edge); see
docs/design-notes.md, "Visual refresh".
- [x] **A1. Finish the dark theme.** Title bar, thin scrollbars, tooltips and
      the PROPERTIES list, which still used the light Windows look
- [x] **A2. One palette and type scale.** Three surface levels, one meter
      green, named text colours and four text sizes instead of hard-coded
      values
- [x] **B3. Role badges.** "Default" / "Comms" pills next to the device name,
      instead of a ROLE column
- [x] **C1. Single-line toolbar.** The Show: filters became "Also show" chips
      on the right; "Selected: …" went (the list and the details already say
      it)
- [x] **B1. OUTPUTS / INPUTS sections** in the device list, so the rows don't
      repeat "Output ·" / "Input ·"
- [x] **B2. Device-type icons.** A monochrome Segoe Fluent glyph per form
      factor (speakers, headphones, headset, microphone, digital, …)
- [x] **D1. Details header card.** Icon, name, badges and format chips; the
      endpoint ID behind a copy button
- [x] **D2. Better level graph.** Soft fill, peak-hold line, yellow and red
      zones near 0 dB, smooth scrolling
- [x] **D3. Horizontal tabs with labels** for the side panel, instead of the
      icon strip at the right edge

## Small fixes (2026-11-26)
- [x] The **By device** chip is labelled with the grouping a click switches
      to: it reads **By input / output** while grouped by device, without the
      chip's "on" highlight (which would make that label look current)
- [x] The **Raw recording** tab is greyed out while an output is selected
      (raw capture is for microphones); selecting an output closes the panel

## Bluetooth connect / disconnect (2026-11-26)
- [x] **Connect / Disconnect** toolbar button for devices paired with Windows
      over Bluetooth, like the Windows Sound settings: Windows' Bluetooth audio
      one-shot reconnect / disconnect (`KSPROPSETID_BtAudio`) sent to every
      Bluetooth endpoint of the headset, so A2DP and Hands-Free go together.
      Enabled only for Bluetooth endpoints that are Active (→ Disconnect) or
      Unplugged (→ Connect); a tooltip says why otherwise. Logged as a
      "Bluetooth" event. Tested with the Jabra Evolve3 75 (Bluetooth Classic)
      by the maintainer (see docs/design-notes.md)

## Disable / enable an endpoint (2026-11-26)
- [x] **Disable / Enable** toolbar button next to Connect / Disconnect, like
      Disable in the Windows Sound settings: `IPolicyConfig::
      SetEndpointVisibility` on the selected endpoint only, any device type,
      no admin rights. A row disabled here stays listed (and selected) until
      another device is selected, even with the Disabled chip off. Logged as
      an "Endpoint" event. Tested on the Realtek speakers and the Intel array
      (meter stream reopens after Enable) and by the maintainer on default
      devices and the Jabra Evolve3 75 mic (see docs/design-notes.md)

## Tests, Driver tab, grouping and themes (v0.4.0, 2026-11-26)
From the 2026-11-23 brainstorm; built on
`feature/tests-inventory-grouping-theme` and merged in PR #2.
- [x] Automated tests for the pure-logic parts that don't need audio hardware:
      event log merging and filters, exporters, `LevelScale`, `ChannelLayout`
      (an offline harness covered the event log during development).
      Done: `tests/AudioDeviceDebugger.Tests` (xUnit, 114 tests), also the
      property-value decoders, the daily log files, the channel conversion and
      the device rows' "in use" text; CI runs them on every push to `main` and
      on pull requests, which are built but not released.
- [x] **Device grouping.** Group the endpoints of one physical device by
      container ID (`DEVPKEY_Device_ContainerId`), e.g. "Jabra Evolve3 75"
      with its Speakers and Microphone rows. Switch the device list from a
      flat list to a grouped view (collapsible groups; built-in devices in a
      "This PC" group).
      Done: a **By device** chip in the DEVICE header switches between
      OUTPUTS / INPUTS and one group per container; while grouped it reads
      **By input / output**, the grouping a click returns to (state lines then say
      "Output ·" / "Input ·"). Group names come from the endpoints: the
      interface name ("Jabra Link 380"), or the monitor name for HDMI /
      DisplayPort ("ASUS VP28U", not "NVIDIA High Definition Audio"). Groups
      with an active endpoint come first. Every group heading (sections too)
      collapses on click and stays collapsed across refreshes. Not kept
      between app starts (the app has no settings file yet).
- [x] **Device inventory.** Driver name, version and date, USB VID/PID and
      USB speed, and the processing modules (APOs) installed per endpoint
      (`FxProperties` keys).
      Done as a fifth side-panel tab, **Driver** (read only while it is open):
  - Device: name, manufacturer, connection (the first real bus in the device
    tree, so a Bluetooth LE Audio headset reads "Bluetooth", not the USB
    adapter its radio hangs off), Device Manager status, hardware and
    instance ID.
  - Driver: description, provider, version, date, INF file and section,
    service, generic class driver or not.
  - USB (USB audio devices only): product, VID / PID, revision, composite
    interface, speed from the hub (IOCTL_USB_GET_NODE_CONNECTION_INFORMATION
    _EX and _EX_V2; works unelevated), declared USB version, port and hub.
  - Audio effects: every SFX / MFX / EFX (and composite, legacy, keyword and
    offload) slot in the endpoint's `FxProperties` key, named from the APO
    registration, the COM class or the driver package that installed it
    (`{APO CLSID},100`); effect packs; supported processing modes; whether
    enhancements are switched off.
  - Copy as text.
- [x] **Follow the Windows theme.** A light theme next to the dark one, chosen
      from the Windows app mode, plus high-contrast support.
      Done: palettes in `Views/Themes/Dark.xaml` and `Light.xaml`; with high
      contrast on, a palette from Windows' system colours (no translucency,
      the selected row outlined). `ThemeManager` follows changes while the
      app runs (title bar and level graph too); `--theme=light|dark|
      high-contrast` forces one. Unit tests check that the palettes define
      the same keys and that text meets 4.5:1 contrast (dark tertiary text
      was brightened from #8F8F96 to #9C9CA3 to pass on raised surfaces).
      Not tested with a real Windows contrast theme switched on.

## Row colours by state (v0.7.0, 2026-11-27)
- [x] **Row colours by state.** Muted, disabled, unplugged and not-present
      devices easy to tell apart in the list.
      Done (`DeviceRowViewModel.RowState`): muted → soft red outline;
      disabled → stronger red outline plus red tint; unplugged → soft yellow
      tint; not present → only the existing dimming (opacity 0.55, kept for
      every inactive row). The tint is drawn in the cell between the
      hover/selection background and the text, the outline in a copy of
      DataGridRow's template on top of the cells (no layout shift). High
      contrast: outlines only, no tints. Muted not yet seen on real hardware.

## Administrator rights (v0.8.0, 2026-11-27)
- [x] **Least privilege.** The app runs unelevated. Detect whether it runs as
      administrator, and show features that need elevation only when they
      can work (or show them disabled, with the reason in the tooltip).
      Done: the app stays one exe, with no elevated helper (the maintainer's
      decision). `AppElevation.IsElevated` is checked once at startup; a
      control marked `local:AdminOnly.IsRequired="True"` is greyed out
      without admin rights, its tooltip saying to use **Restart as admin**.
      That toolbar button starts the same exe again through UAC ("runas",
      same arguments) and closes this copy once the new one has started;
      if the UAC prompt is cancelled the app keeps running. Elevated, the
      button gives way to an "Administrator" label and the title says
      "(Administrator)". No feature needs admin rights yet, so nothing is
      marked; N7's glitch detection is the likely first. Tested by the
      maintainer on the desktop with and without the UAC prompt (Yes →
      elevated window, No → the app keeps running unchanged).

## Audio control centre (N6)
- [x] **Per-app routing** (2026-11-27). The Processes tab has an OUTPUT
      (INPUT for a mic) column: each app's device, "Default" when it
      follows the Windows default. Its menu offers "Windows default (…)"
      and every active device of the same direction; choosing one sets the
      app's device like "App volume and device preferences" in the Windows
      Sound settings (undocumented `Windows.Media.Internal.
      AudioPolicyConfig` factory, as EarTrumpet uses; no admin rights).
      Logged as an "App device" event. Not offered for the system sounds,
      this app or exited processes. Tested end to end on the desktop with a
      silent scratch process (set to the Jabra, read back, reset to the
      default), and by the maintainer with two Bluetooth headphones on the
      desktop (Jabra Evolve3 75 and Evolve 75): an app's sound moved from
      one to the other. The Windows 10 interface ID is untested (see
      docs/design-notes.md)
- [x] **Per-app volume and mute** (2026-11-27). The Processes tab's VOLUME
      column is a mute button and a slider per app, like the Windows volume
      mixer: the app's own level on the selected device (outputs and
      inputs), not the device's. Not offered for this app's own sessions or
      exited apps. Tested end to end on the desktop with a silent scratch
      process that reported its own volume and mute while the slider and
      button were driven by UI Automation (then restored), and on Brave
      playing on the Jabra Evolve 75 with the maintainer's go-ahead
      (Windows read 0.50, then muted, then 1.00 / unmuted again)
- [x] **Endpoint settings in one place** (2026-11-30). A **Settings** tab
      for the selected active device: the shared-mode format (the formats
      the driver accepts in exclusive mode, at the current channel count;
      **Restore default** goes back to the driver's `OEMFormat`), "allow
      exclusive mode" and "exclusive-mode apps get priority", and audio
      enhancements on / off (only where effects are registered). All
      through `IPolicyConfig` (no admin rights), logged as "Setting" events,
      re-read when Windows reports a property change (e.g. a change in the
      Sound control panel). Tested on the laptop's Realtek speakers via UI
      Automation (each setting switched and restored, checked in the
      registry; exclusive mode off made an exclusive open fail with
      `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED`). The spatial sound mode is
      still open (see TODO.md)
- [x] **Communications ducking** (2026-11-30). The Settings tab's
      "Communications activity (all devices)" menu: mute other sounds,
      reduce them by 80 % (Windows' default) or 50 %, or do nothing — the
      Sound control panel's Communications tab, i.e. the per-user DWORD
      `UserDuckingPreference` in `HKCU\Software\Microsoft\Multimedia\Audio`
      (no value = 80 %). Read each time the tab opens, logged as a "Setting"
      event. Tested via UI Automation on the laptop (the registry read 2, 3,
      1 after each pick; the value was then removed again, as before). Not
      checked: whether a call that is already running picks up a change
- [x] **Hardware controls through device topology** (2026-11-30). The
      Settings tab's "Hardware controls": a dB slider for each volume node
      (`IAudioVolumeLevel`, all channels set alike) and a switch for each
      mute, AGC (`IAudioAutoGainControl`) and loudness node, found by
      walking the endpoint's `IDeviceTopology` from its jack across the
      driver's filters, like the Levels tab. The Driver tab gained a
      read-only "Device topology" section: jack, nodes, pins and the links
      between filters, with values and the control interfaces in the
      tooltip. Tested on the laptop: the topology of the Realtek speakers,
      Intel array and Jabra Evolve3 75 (A2DP headphones and Hands-Free mic) read by a
      harness; in the app, the muted Realtek speakers' "Speakers" volume
      node set to −40 dB and back to −65.25 dB via UI Automation (read back
      by the harness). No device here has a boost or AGC node, so those
      switches are untested (see TODO.md)

## Headset drop-outs during tests (2026-12-07)
- [x] **Tests fail when their device dies.** A mic test, test music or
      channel test whose output (or mic) stops with an error, or stops
      taking audio, now fails with the reason (e.g. "the device was
      disconnected or removed") and how long it had run, instead of
      reporting a normal playback. Prompted by a Jabra Evolve3 75 that
      resets itself when a mic test switches to playback.
- [x] **Test steps in the Events tab.** "Recording from …" and "Playback
      started on …" lines, timestamped when they happened, so a drop can
      be lined up with Windows' state changes.
- [x] **Prime mic on connect.** Settings tab, Bluetooth mics only, kept per
      endpoint: each time the mic connects the app opens it for 2 s and
      closes it again, so the next app gets a fresh stream (works around
      a robotic first mic stream after connecting). Tried by the
      maintainer on real connects of the Evolve3 75 (desktop, LE Audio).

---

## v0.12.0 – v0.26.0 Milestones (moved from TODO.md)

### 1. Bug fixes & COM / runtime stability
- [x] **Stop releasing the `MMDeviceEnumerator` COM singleton RCW** in `Interop/AudioClient2.cs` and `Interop/EndpointPropertyReader.cs` so transient helpers never detach NAudio's shared RCW.
- [x] **Dispose `device.AudioClient` in `DeviceDetailsService`** (`TryGetSharedModeFormat` and `TryGetExclusiveModeFormat`) to stop leaking COM wrappers on device selection.
- [x] **Report mid-recording disconnects in `ModeCapture` (A/B recordings)** by propagating failing `HRESULT`s from `ModeCapture.Drain()` with readable descriptions via `AudioErrorText.Describe`.
- [x] **Surface failed mic-meter capture opens** in the header card (`Meter blocked`), status bar, and Events log instead of swallowing exceptions.
- [x] **Fix shutdown, timer, and threading edge cases** (`_settingsReread` disposal, task cancellation on exit, thread-safe `_openSidePanel`, `_wake` disposal in `AudioSessionService`, and `ThemeManager` event unsubscription).
- [x] **Bound long-running memory growth** (pruning stale `_mergeTargets` in `EventLogViewModel` and adding **Clear** for in-memory recordings).
- [x] **Multi-instance safety & crash logging** (`SingleInstance` focusing the running window with optional `--new-instance`, plus unhandled exception crash logs saved to `%LOCALAPPDATA%\AudioDeviceDebugger`).

### 2. Audio control centre
- [x] **Cross-device "All apps" mixer & routing view** (**All devices** toggle in the Processes tab).
- [x] **Log per-app volume and mute changes** in the Events timeline with burst-merging.
- [x] **Surface Console vs. Multimedia default role divergence** with amber **Console** / **Multimedia** badges when Windows splits them.
- [x] **Per-channel volume balance & imbalance warning** in Device Settings with **Unbalanced** badge and **Center balance** button.
- [x] **Windows Audio Services health & restart (`AdminOnly`)** for `Audiosrv` and `AudioEndpointBuilder` in the global **Settings** window.
- [x] **Remove stale "Not present" ghost endpoints (`AdminOnly`)** via **Remove ghost** in the Driver tab.
- [x] **Quick Windows settings shortcuts** via the toolbar **Windows ▾** menu (`mmsys.cpl`, Sound settings, Mic/Camera privacy, Bluetooth, Device Manager).
- [x] **Spatial sound mode** readout (Off / Windows Sonic / Dolby Atmos / DTS:X) and encoder list in Device Settings via WinRT `SpatialAudioDeviceConfiguration`.
- [x] **Hardware controls on more hardware** (per-channel `SetLevel` fallback, coarse discrete stepping for Mic Boost, Loudness/AGC unit tests).
- [x] **Play on several outputs at once** (**Also play on…** for an entire output via WASAPI loopback or a single app via Windows 10 2004+ process loopback, with 0–400 ms sync delay slider and call-app echo warning).

### 3. Reliability monitoring & background watchdog
- [x] **System tray mode & background operation** (Minimize/Close to tray, Start with Windows `--minimized`, native tray quick-switcher, and anomaly notifications via `AudioAnomalyDetector`).
- [x] **In-app historical event log browser** (**History…** for the last 14 days without interrupting live recording, plus **Log folder**).
- [x] **Glitch detection (`AdminOnly`)** via real-time ETW `Microsoft-Windows-Audio` consumer (`AudioGlitchMonitor`) and **Monitor glitches** toggle in Events.
- [x] **Correlate with Windows system logs** (`WindowsSystemLogService`, **System logs…** in Events with ±15 s audio-drop correlation hints).
- [x] **Long-term reliability stats per device** (`ReliabilityStatsService`, **Stats** dialog in Events with one-click copy).

### 4. Seeing the signal: loopback, analysis & richer testing
- [x] **Selectable playback output** (**Play on:** selector in Capture) for mic tests, A/B playback, and channel playback.
- [x] **Export recordings as WAV** (`TakeWavExporter`, 16-bit PCM), configurable recording duration (`3 s` / `5 s` / `10 s` / `Manual stop`), and **Record only** toggle.
- [x] **Waveform view & glitch/clip markers** (`WaveformAnalyzer` + `WaveformView` embedded in every take row).
- [x] **Live mic monitoring ("Listen to this device" / sidetone)** (`MicMonitorService`) in Device Settings with 0–150% level slider, feedback warning, and auto-resume across setting changes.
- [x] **Exclusive-mode playback test** (**Test exclusive playback ▾** in Device Settings → Exclusive mode).
- [x] **Loopback capture of outputs** (**Record loopback** in the Capture tab, formerly Raw recording).
- [x] **Per-app capture** (**Record \<app\> only…** in Processes → Capture tab via Windows 10 2004+ process loopback).
- [x] **Raw playback path** (**Test raw playback** via `AUDCLNT_STREAMOPTIONS_RAW` in Device Settings → Audio enhancements).
- [x] **Live spectrum analyzer** (`LiveSpectrumService` + header **Spectrum** toggle with Narrowband / Wideband / Super-wideband / Full-band call-mode badge).

### 5. Pre-call check, bandwidth analysis & latency metrics
- [x] **Bandwidth & mic quality analysis** (`BandwidthAnalyzer` Welch 4,096-point Hann FFT, cutoff/brick-wall classification, format-limited detection, SNR/noise floor/clipping/DC offset/all-zero dead-mic detection, and `SpectrumView`).
- [x] **WASAPI period & latency metrics** (`IAudioClient3` low-latency engine periods, buffer limits, and stream latency in Driver tab).
- [x] **Acoustic round-trip latency test** (`AcousticLatencyService` log-chirp cross-correlation, acoustic coupling readout, and practical guidance in Capture tab).
- [x] **One-button Pre-call check** (`PreCallCheckWindow` green/yellow/red meeting readiness checklist covering defaults, mute/hardware mute, Windows Microphone Privacy, dead mic, level/bandwidth, active call mode/exclusive locks, echo coupling, and round-trip latency).

### 6. Diagnostic report & setup snapshots
- [x] **Diagnostic report export** (**Report ▾** toolbar menu: Markdown/JSON/clipboard export across all endpoints, audio services, defaults, formats, drivers, sessions, optional property stores, and recent events, with deterministic privacy redaction on by default).
- [x] **Setup snapshots & diff** (`AudioSnapshotService`: save, restore, diff snapshot vs. current setup, or diff two snapshots).

### 7. UX, search, graph & workflow polish
- [x] **Optional "Auto-monitor selected mic" toggle** and clickable header badge (*"Mic open for metering · Pause"* / *"Mic metering paused · Resume"*).
- [x] **Search, filter, copy & context menus** across the Device list, Properties (**Known keys only**, **Copy all**, `Ctrl+C`), and Events (**Pause**, double-click to select device).
- [x] **Persisted window layout & user preferences** (`%LOCALAPPDATA%\AudioDeviceDebugger\preferences.json`).
- [x] **Enhanced `LevelGraph`** (`CLIP` badge, `-60 dB` / `-90 dB` floor toggle, Pause/Freeze, hover crosshair readout, vertical event tick markers, and frozen `StreamGeometry` rendering).
- [x] **Keyboard shortcuts** (`F5`, `Ctrl+F`, `Ctrl+C`, `Esc`, `M`, `Ctrl+1`…`Ctrl+6`).
- [x] **In-UI theme picker & status-bar severity** (**Settings → Appearance → Theme** + Info/Success/Warning/Error status bar accents and icons).

### 8. Headsets & Bluetooth
- [x] **Bluetooth headset battery level** (`DEVPKEY_Bluetooth_Battery` badge in header card & Driver tab).
- [x] **Headset Media vs. Call A/B listening test** (`HeadsetPairing` + **Media vs. Call A/B** button in Capture).
- [x] **LE Audio Connect/Disconnect & USB dongle mic disable** implemented (real-hardware checks tracked in [TODO-TESTS-MANUAL.md](../TODO-TESTS-MANUAL.md)).

### 9. Microphone privacy
- [x] **Mic & camera access history** (`PrivacyHistoryWindow` reading Windows `CapabilityAccessManager\ConsentStore` for packaged and desktop apps).
- [x] **Live alert when an app opens a microphone** (**Settings → Notify when an app opens a microphone**).

### 10. Mini meter window
- [x] **Always-on-top Mini meter window** (`MiniMeterWindow`) with live dB level bars, mute toggles, pin/unpin, and tray menu access.

### 11. Signal generator
- [x] **Additional output test signals** (1 kHz sine, 20 Hz–20 kHz sweep, pink noise, polarity/phase check, spoken L/R/surround labels) in the **CHANNELS** strip and device context menu.

### 12. Architecture, performance & testability
- [x] **Consolidated Core Audio COM interop** (`Interop/CoreAudioNative.cs`).
- [x] **Decomposed `MainViewModel` and `MainWindow`** into 6 panel ViewModels, 6 side-panel `UserControl`s (`Views/Panels/`), controllers, and `RelayCommand` / `AsyncRelayCommand`.
- [x] **In-place `Devices` diffing on `Refresh()`** preserving scroll and focus.
- [x] **Metering & UI-thread optimizations** (batched `LevelSnapshot` updates, 35 ms `VolumeWriteCoalescer`, PID+start-time process cache keys, pooled `LevelGraph` visuals).
- [x] **Expanded ViewModel & orchestration unit tests** (`IUiDispatcher`, `ITimerFactory`, `MainViewModelOrchestrationTests`).

### 13. Property names
- [x] **10 additional verified property keys** added to `Interop/PropertyKeyNames.cs`.

### 14. Project, release & code quality
- [x] **MIT `LICENSE`**, `.editorconfig`, Release `TreatWarningsAsErrors`, **About** dialog with opt-in manual **Check for updates**.
- [x] **ARM64 support & WinGet manifests** (`win-arm64` publish profile, dual x64/ARM64 CI releases, `packaging/winget/`).
- [x] **Release hardening & signing hook** (SHA-pinned Actions, Sigstore build-provenance attestations, CodeQL, Dependabot, optional Authenticode signing step).
- [x] **CsWin32 source generator** configured (`NativeMethods.txt` / `NativeMethods.json`, migrated `WindowTheme.cs`).
