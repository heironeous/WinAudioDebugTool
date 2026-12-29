# Manual Tasks & Hardware Tests

This checklist tracks hands-on verification tests that automated tests cannot run on their own — because they require real speakers, microphones, Bluetooth headsets, specific Windows settings, administrator permissions, or external release accounts.

> **Looking for how to use the app?** See [README.md](README.md) or the [Everyday Troubleshooting Guide](docs/user-guide.md).
> Automated unit tests (`dotnet test`) verify all hardware-free logic; completed features are archived in [planning/DONE-TODO.md](planning/DONE-TODO.md).

---

## Section 2 — Audio control centre

- [ ] **Global Settings window vs. Device Settings tab:**
  - Click **Settings** in the top toolbar and verify the modal **Settings** window opens centered over the main window with **Background & system tray**, **Communications activity (all devices)**, and **Windows audio services**; test toggling a setting and clicking **Close** (or pressing `Esc`).
  - Open the **Device Settings** side-panel tab and verify it only shows per-device settings (shared-mode format, exclusive mode, audio enhancements, spatial sound, channel balance, hardware controls, and Bluetooth mic priming) with no global program sections.
  - Check **Settings** in Light and High Contrast themes to verify title bar and palette colours update cleanly.
- [ ] **Spatial sound mode (Device Settings tab):**
  - Select an active output (e.g. speakers or headphones) and open **Device Settings**.
  - Verify **Spatial sound** shows `Off` (or the currently active format) and lists available encoders (e.g. Windows Sonic for Headphones, Dolby Atmos for Headphones).
  - Click **Sound settings...**, enable **Windows Sonic for Headphones** (or Dolby Atmos / DTS:X) in Windows Sound settings, then switch back to the app (or re-select the device) and verify **Spatial sound** updates in accent colour to show the active format.
  - Turn Spatial sound back off and verify it returns to `Off`.
  - Select an input device and verify the Spatial sound section is hidden.
- [ ] **Hardware controls on more hardware (Mic Boost & AGC):**
  - On a desktop with a Realtek analog/front-panel mic (or mic with hardware boost): open **Driver** and **Device Settings** tabs, verify the Mic Boost node (e.g. 0 / +10 / +20 / +30 dB) appears as a coarse-stepping dB slider, changes cleanly without error, and matches the Levels tab in `mmsys.cpl`.
  - On a USB headset with a hardware AGC or Loudness node: verify the AGC/Loudness toggle appears in **Device Settings**, switches cleanly, and stays in sync with `mmsys.cpl`.
- [ ] **Play on several outputs at once (Processes tab):**
  - Play music on one active output (e.g. speakers), open **Processes**, click **Also play on...** and pick a second active output (e.g. headphones/Bluetooth headset). Verify sound plays on both simultaneously.
  - Adjust the **Sync delay** slider (0–400 ms) and verify latency shifts smoothly (e.g. matching wired speakers to a Bluetooth headset).
  - Click **Stop** and verify mirroring ends cleanly and is logged in **Events**.
  - Test per-app mirroring: open an output app's route menu → **Also play on...** → pick a second output, and verify only that app mirrors onto the second output while other apps stay on the original output.
  - Test mirroring a call app (e.g. Teams / Webex / Zoom / Discord) and verify the caution echo warning appears in the mirror bar.

---

## Section 3 — Reliability monitoring & background watchdog

- [ ] **System tray mode & background operation:**
  - Open **Settings** (top toolbar) **→ Background & system tray**, enable **Minimize to system tray** and minimize the window; verify the taskbar button hides, the tray icon appears, and clicking/double-clicking it restores the window.
  - Enable **Close button minimizes to system tray**, click the window's `X` button, verify the app stays in the tray, then right-click the tray icon and verify switching **Default Output / Comms Output / Default Microphone / Comms Microphone** and **Mute Default Output / Microphone** works; click **Exit** to verify the app shuts down cleanly.
  - Enable **Start with Windows (minimized to tray)**, verify the HKCU Run entry is created with `--minimized`, sign out/in (or launch with `--minimized`), and verify it starts hidden in the tray; disable it afterwards if unwanted.
  - Enable **Notify on audio anomalies**, trigger an external default-device change (via Windows Sound settings or waking an HDMI monitor) or unplug a mic while an app is recording from it, and verify a Windows notification pops up.
- [ ] **In-app historical event log browser (Events tab):**
  - Open **Events**, click **Log folder** and verify `%LOCALAPPDATA%\AudioDeviceDebugger` opens in Explorer.
  - Click **History…**, select today's or a previous day's log (or **All saved days**), verify the blue banner appears, category filters work on historical rows, and clicking **Back to live** restores the live session including any events that occurred while browsing history.
- [ ] **ETW glitch detection (`AdminOnly`, Events tab):**
  - Unelevated: open **Events** and verify **Monitor glitches** is greyed out with the `AdminOnly` tooltip.
  - Click **Restart as admin**, open **Events**, click **Monitor glitches** and verify the button highlights (`Glitches: 0`) and status confirms ETW monitoring started without error.
  - Under heavy audio load / buffer stress (or unplugging a streaming USB device), verify `Glitch` entries appear in amber on the timeline, then click **Glitches: N** to stop and verify `logman query -ets` shows no leftover `AudioDeviceDebugger-GlitchMonitor` session.
- [ ] **Windows System log correlation (Events tab):**
  - Open **Events**, click **System logs… → Pull last 24 hours**, and verify power/sleep, USB, and Bluetooth events from Windows Event Viewer merge chronologically onto the timeline without requiring administrator rights.
  - Sleep/wake the PC or unplug a USB headset, pull the last 1 hour of system logs, and verify correlation hints (`X.X s before/after ...`) appear next to nearby audio drops.
- [ ] **Long-term reliability stats per device (Events tab):**
  - Open **Events**, click **Stats**, and verify the summary dialog lists per-device disconnects/day, glitches/resets, default changes, and call-mode duration across all saved daily logs + current session, and that **Copy summary** copies cleanly.

---

## Section 4 — Seeing the signal: loopback, analysis & richer testing

- [ ] **Selectable playback output for mic tests & A/B playback:**
  - Select an active microphone, open **Capture**, click **Play on: Default output**, and pick a non-default active output (e.g. speakers while a Bluetooth headset is default).
  - Run both a plain mic **Test** and **Record A/B** (plus channel-strip playback) and verify audio plays back on the chosen output rather than the default output.
- [ ] **Export A/B recordings as WAV, duration, and Record only (Capture tab):**
  - Change recording duration to **3 s**, **10 s**, and **Manual stop**, verify **Record A/B** and plain mic **Test** respect the chosen duration (and stop when clicked in Manual stop mode).
  - Tick **Record only**, run **Record A/B**, verify recording finishes without playing back automatically, then click **WAV** on a take row, save the `.wav` file, and play it in Windows Media Player / Audacity to verify clear audio.
- [ ] **Waveform view & glitch/clip markers (Capture tab):**
  - Run **Record A/B**, speak loudly (inducing a brief clip if possible) and leave a brief pause of silence.
  - Verify stacked waveforms appear under Raw, Call, and Standard showing the noise floor difference, shaded silence gaps, and red clip bars where peaks reach ≥ 0.99.
- [ ] **Live mic monitoring / sidetone (Device Settings tab):**
  - Put on headphones, select an active microphone, open **Device Settings**, choose the headphones under **Output: …**, and click **Listen to mic**.
  - Speak and verify low-latency sidetone plays cleanly; adjust the **Monitor level** slider (0–150%) and verify gain responds smoothly.
  - Toggle **Audio enhancements**, **AGC**, **Boost**, or **Shared-mode format** while listening and verify sidetone resumes automatically and the sound changes immediately.
  - Select laptop speakers as monitor output and verify the amber **Feedback warning** appears; click **Stop** (or **Stop listening**) and verify capture/render closes cleanly.
- [ ] **Exclusive-mode playback test (Device Settings tab):**
  - Select an active output with exclusive mode allowed, open **Device Settings → Exclusive mode**, click **Test exclusive playback ▾**, and pick the current format (and another supported rate/depth if offered).
  - Verify the test clip plays cleanly in exclusive mode, other apps' sound is bypassed while it plays, and the Events tab logs the buffer size/period and pass verdict.
  - Uncheck **Allow apps to take exclusive control of this device**, verify **Test exclusive playback** disables cleanly (or fails with `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` if disallowed externally).
- [ ] **Loopback capture of outputs (Capture tab):**
  - Select an active output (e.g. speakers or headphones) while music/video is playing on it, open **Capture**, and click **Record loopback** (try both **Record only** on and off).
  - Verify the **Loopback** take row shows the captured level, duration, waveform view, plays back cleanly via its **Play** button, and exports a valid `.wav` file via **WAV**.
- [ ] **Per-app capture (Processes → Capture tab, Windows 10 2004+):**
  - Play audio in two different apps at once (e.g. a browser tab and a call/music app), open **Processes**, click one app's route dropdown → **Record \<app\> only…**.
  - Verify the app switches to the **Capture** tab, records only that single application's audio into the **App capture** row (ignoring the other app), shows its waveform, plays back cleanly, and exports a `.wav` file.
- [ ] **Raw playback path (Device Settings tab):**
  - Select an active output (e.g. laptop Realtek speakers with vendor EQ/enhancements enabled), click normal **Test** in the device list, then open **Device Settings → Audio enhancements** and click **Test raw playback**.
  - Verify the raw playback test plays cleanly (bypassing render APO processing) or reports `AUDCLNT_E_RAW_MODE_UNSUPPORTED` on drivers without raw render support, and logs active render effects (if any) in **Events**.
- [ ] **Live spectrum analyzer (header card Spectrum toggle):**
  - Select an active output playing music, click **Spectrum** in the header card, and verify the real-time log-frequency `SpectrumView` appears below the level graph showing live frequency response and a **Full band** (or call-mode) badge.
  - Switch to an active microphone while **Spectrum** is toggled on and speak; verify the live spectrum tracks your voice and switches badge between **Quiet / idle** and **Full band / Wideband / Narrowband**.
  - Toggle **Spectrum** off and verify the panel collapses cleanly and closes its loopback/capture stream.

---

## Section 5 — Pre-call check, bandwidth & latency

- [ ] **Bandwidth analysis, SpectrumView & mic quality metrics (Capture tab):**
  - Run a mic **Test** or **Record A/B** while speaking clearly for 3–5 s on the laptop's Intel mic array; verify the header card badge and **Capture** tab show **Full band**, the `SpectrumView` curve extends past 16 kHz, and noise floor / SNR / clipping metrics appear.
  - Repeat on a Bluetooth headset mic (e.g. Jabra Evolve3 75 / Link 390); verify the bandwidth verdict shows **Wideband** (~7–8 kHz) or **Narrowband** (~3.5–4 kHz) with the cutoff marker in `SpectrumView`.
  - Click between Raw, Call, and Standard take rows and verify the spectrum and quality metrics update for each take.
  - Mute the mic in hardware (e.g. boom up) and record; verify the dead-mic / all-zero warning appears.
- [ ] **WASAPI period & latency metrics (Driver tab):**
  - Select an active output (e.g. Realtek speakers) and open **Driver**; verify **WASAPI periods & latency** shows Default/min period, `IAudioClient3` low-latency engine min/default/max frames, Current engine period, event-driven buffer limits, and Stream latency.
  - Select an active Bluetooth headset mic and open **Driver**; verify periods show without triggering headset call mode (stream latency is omitted for inputs to avoid opening the mic).
- [ ] **Acoustic round-trip latency test (Capture tab):**
  - Select laptop speakers (or laptop mic with speakers chosen under **Play on:**) at moderate volume, open **Capture**, and click **Latency test**.
  - Verify a short chirp plays, the status bar and **Events** log report the round-trip latency in ms + acoustic coupling in dB + threshold explanation (e.g. under 10 ms / 20–35 ms / ITU-R BT.1359 lip-sync).
  - Repeat with well-isolated headphones (or muted speakers) and verify it cleanly reports that the chirp was not heard by the mic.
- [ ] **Pre-call check (toolbar Pre-call check button):**
  - Click **Pre-call check** in the top toolbar and speak a short sentence during the 2.5 s listening phase (let the brief chirp play afterwards).
  - Verify the green / yellow / red checklist reports: Communications speaker, Communications microphone, Windows microphone privacy, Call mode & engine periods, Level & bandwidth (with embedded `SpectrumView`), and Echo path & round-trip latency, and that **Copy summary** and **Run again** work cleanly.
  - Test failure/warning paths: mute the comms mic (or toggle hardware mute / boom up), lower speaker volume below 10%, or turn off Windows Microphone privacy for desktop apps, and verify red/yellow checklist items and action hints appear.

---

## Section 6 — Diagnostic report & setup snapshots

- [ ] **Diagnostic report (toolbar Report ▾ menu):**
  - Click **Report ▾ → Save diagnostic report as Markdown…** (and **Save diagnostic report as JSON…** / **Copy diagnostic report as Markdown**).
  - Verify status bar reports collection progress while the UI stays responsive, total endpoint count matches Active + Unplugged + Disabled + Not present, and **Redact identifiers** masks USB serials, Bluetooth addresses, and your username/PC name.
  - Toggle **Include all property stores** on, re-export, and verify runtime stays quick (< 5 s) and property tables appear for every endpoint.
- [ ] **Setup snapshots & diff (toolbar Report ▾ menu):**
  - Click **Report ▾ → Save setup snapshot…** to save a baseline JSON.
  - Change a volume, mute state, or ducking preference, then click **Report ▾ → Diff snapshot vs. current setup…** and verify the diff dialog highlights the exact change(s).
  - Click **Report ▾ → Restore setup snapshot…**, confirm, and verify your previous settings are restored cleanly (and **Diff snapshot vs. current setup…** reports no differences).

---

## Section 7 — UX, search, graph & workflow polish

- [ ] **Auto-monitor selected mic toggle (header card & Settings):**
  - Select an active Bluetooth/USB headset mic, verify the header card shows **Mic open for metering · Pause** and the live level meter moves.
  - Click **Pause** (or uncheck **Auto-monitor selected microphone for live meter** in **Settings**), verify the badge changes to **Mic metering paused · Resume**, the mic capture stream closes, and headset playback leaves call mode.
- [ ] **Search, filter, copy & context menu (Device list, Properties, Events):**
  - Type in **Filter devices…** in the DEVICE header and verify matching rows filter live; right-click a device row and verify the context menu (Set Default/Comms/Both, Mute/Unmute, Test, Disable/Enable, Connect/Disconnect, Copy ID) works.
  - Open **Properties**, type in **Search properties…**, toggle **Known keys only**, press `Ctrl+C` on a row, and click **Copy all**; verify clipboard contents are cleanly tab-separated.
  - Open **Events**, type in **Search events…**, toggle **Pause** while triggering a volume change, then click **Resume** and verify buffered events flush; double-click an event row and verify its device selects and scrolls into view in the device list.
- [ ] **Persist window layout & user preferences:**
  - Resize/move the window, adjust splitters, toggle **By device**, **Unplugged**, **Disabled**, open a side panel (e.g. **Events**), uncheck an Event filter, close the app, and relaunch it.
  - Verify window size/position, splitters, open side panel, chips, grouping, and Event filter checkboxes restore cleanly.
- [ ] **Enhanced `LevelGraph` (CLIP badge, −60/−90 dB floor, Pause/Freeze, hover crosshair & event markers):**
  - Play loud audio or tap a mic close to 0 dBFS and verify the red **CLIP** badge latches on the level graph; click **CLIP** and verify it clears.
  - Toggle **-60 dB** / **-90 dB** on a quiet microphone and verify the gridlines and trace rescale smoothly to reveal low noise floors.
  - Click **Pause** (becomes **Frozen**), hover across the frozen trace, and verify the vertical crosshair, dot, and top-left time/dB readout track the trace; trigger a mute/volume/test event while unpaused and verify a subtle vertical tick marker appears and shows its label on hover.
- [ ] **Keyboard shortcuts:**
  - Press `F5` to refresh, `Ctrl+1`…`Ctrl+6` to switch across Properties / Events / Processes / Capture / Driver / Device Settings, `Ctrl+F` to focus the active panel's search box (or device filter), `M` to mute/unmute the selected device (and verify typing `m` inside a search box does NOT mute), `Ctrl+C` on an Event/Property/Device row to copy cleanly, and `Esc` during a Test to stop playback/recording.
- [ ] **In-UI theme picker & status-bar severity:**
  - Open **Settings** (top bar) → **Appearance → Theme**, switch between **Dark**, **Light**, and **Follow Windows (System)**, and verify both windows and title bars repaint immediately and persist across restart (and that `--theme=dark` overrides the saved choice with the yellow CLI note shown).
  - Trigger a confirmation (e.g. Copy ID or Save snapshot), a warning (e.g. paused/muted), and an error, and verify the status bar displays green/amber/red left accent stripe + matching icon.

---

## Section 8 — Headsets and Bluetooth

- [ ] **Bluetooth Connect / Disconnect on LE Audio:**
  - Connect a Bluetooth LE Audio headset (e.g. Jabra Evolve3 75 over LE Audio), click **Disconnect** in the toolbar, verify endpoints transition cleanly, then click **Connect** and verify LE Audio reconnects without errors.
- [ ] **Disabling a USB dongle's mic:**
  - Select the Jabra Link 390 microphone, click **Disable**, play music on the headset while opening a call app (or checking Windows Sound settings), and verify the headset stays out of call mode while playback continues cleanly; re-enable afterwards.
- [ ] **Bluetooth headset battery level:**
  - Connect a Bluetooth headset paired directly with Windows (not behind a USB dongle) and select its speaker or mic endpoint.
  - Verify the battery percentage pill (with battery icon, amber when ≤ 20%) appears in the device header card and a **Battery** row appears in **Driver → Device** matching Windows Bluetooth settings.
- [ ] **Headset Media vs. Call A/B listening test (Capture tab):**
  - Select an active Bluetooth headset or USB headset dongle speaker (or mic) that has a paired active mic/speaker, open **Capture**, and verify the **Media vs. Call A/B** button appears (and does NOT appear on built-in PC speakers/mic).
  - Click **Media vs. Call A/B** and listen through the three phases: Media mode (full highs/hi-hats), Call mode (paired mic opens — headset drops to call codec), and Media mode restored (paired mic closes — highs return); verify Events logs all three phases.

---

## Section 9 — Microphone privacy

- [ ] **Mic and camera access history (Windows ▾ menu / Processes tab → Access history…):**
  - Open **Windows ▾ → Mic & camera access history…** (or click **Access history…** in the **Processes** tab) and verify desktop and Store apps that previously used the microphone or camera appear with local start timestamps, durations, and executable paths/package names.
  - Open an app that uses the microphone or camera (e.g. Voice Recorder, Camera, or a browser meeting tab), click **Refresh**, and verify it moves to the top with a green **Active now** indicator.
  - Test the **Microphone**, **Camera**, and **Active now only** filter chips, search box, **Copy timeline**, and the **Mic / Camera privacy settings** shortcut buttons.
- [ ] **Live alert when an app opens a microphone (Settings → Background & system tray):**
  - Open **Settings** (top toolbar) **→ Background & system tray** and enable **Notify when an app opens a microphone**; verify the tray icon appears.
  - Open another app that captures audio (e.g. Sound Recorder, Audacity, or a browser meeting/mic test) and verify a Windows notification pops up naming the app, PID, and microphone.
  - Verify selecting a microphone inside Audio Device Debugger itself (for metering) does NOT trigger a self-notification.

---

## Section 10 — Mini meter window

- [ ] **Always-on-top mini meter window (toolbar Mini meter button & tray menu):**
  - Click **Mini meter** in the top toolbar and verify a compact floating window opens showing every active output and input with live dB level bars, numeric dB readouts, and mute toggle buttons.
  - Switch focus to another application (e.g. a browser or call app) and verify the mini meter stays on top; click its pin icon to unpin and verify it drops behind other windows, then re-pin it.
  - Toggle mute on a device inside the mini meter and verify the row outlines in red with `"Muted"` and stays in sync with the main window; plug/unplug a headset and verify the mini meter adds/removes the device automatically.
  - Minimize the main window to tray and verify the mini meter stays visible and accessible from the tray context menu (**Mini meter window**).

---

## Section 11 — Signal generator

- [ ] **Additional output test signals (CHANNELS strip signal selector & device context menu):**
  - Select an active stereo output, click the signal selector under **Cycle all** (default `Test music`), and play each signal via **Test**, **Cycle all**, and an individual channel ▶ button:
    - **1 kHz sine** — clean steady 1 kHz tone without start/stop clicks.
    - **Sweep (20 Hz–20 kHz)** — smooth rising sweep from deep bass to high treble.
    - **Pink noise** — warm, balanced broadband noise.
    - **Polarity / phase** — first 2 s sounds centered and solid (in-phase); after a short gap the second 2 s sounds wide/hollow (out-of-phase R inverted).
    - **Spoken L / R labels** — clearly speaks "Left" in the left speaker only and "Right" in the right speaker only, highlighting each active channel in the strip.
  - Right-click an output row in the device list → **Play test signal** and verify picking a signal starts playback immediately and logs the signal name in **Events**.

---

## Section 14 — Project, release & code

- [ ] **About dialog & opt-in update check (Settings → About… / tray menu):**
  - Open **Settings → About…** and verify version, .NET runtime, OS version, MIT license, and **GitHub repository** button render cleanly in Dark, Light, and High Contrast themes.
  - Click **Check for updates** and verify it queries GitHub Releases only on click, reports whether a newer version exists (or that you are up to date), and opens the release page when **Open release page on GitHub** is clicked.
- [ ] **ARM64 release & WinGet package submission:**
  - On a Windows-on-ARM64 device (e.g. Snapdragon X / Surface ARM64), download `AudioDeviceDebugger-vX.Y.Z-win-arm64.exe` from GitHub Releases and verify enumeration, metering, tests, and COM interop run natively as ARM64.
  - After the first release with both `win-x64` and `win-arm64` binaries, run `packaging/winget/update-winget-manifest.ps1` with the published version and SHA-256 hashes, validate with `winget validate packaging/winget`, and open a PR to `microsoft/winget-pkgs`.
- [ ] **Code signing & release attestation verification (external account / GitHub Secrets):**
  - Enroll in SignPath.io (free OSS tier) or Azure Trusted Signing (or obtain a code-signing certificate), then configure `SIGNING_CERT_BASE64` and `SIGNING_CERT_PASSWORD` in GitHub Repository Secrets (or swap in the SignPath/Trusted Signing action in `.github/workflows/build-and-tag.yml`).
  - After the next tagged release, verify `Get-AuthenticodeSignature .\AudioDeviceDebugger-vX.Y.Z-win-x64.exe` reports `Valid` and `gh attestation verify .\AudioDeviceDebugger-vX.Y.Z-win-x64.exe --repo heironeous/WinAudioDebugTool` passes.
