# <img src="src/AudioDeviceDebugger/Assets/app-icon.png" width="32" height="32" align="absmiddle" alt="" /> Windows Audio Device Debugger

[![Build, tag and release](https://github.com/heironeous/WinAudioDebugTool/actions/workflows/build-and-tag.yml/badge.svg)](https://github.com/heironeous/WinAudioDebugTool/actions/workflows/build-and-tag.yml)

**See why your microphone, speakers, or headset are acting up — and fix it from one screen.**

Windows hides audio controls across half a dozen different menus, and when something stops working it rarely tells you *why*. **Windows Audio Device Debugger** is a free, single-file Windows app that shows every speaker, headphone, and microphone on your PC, tells you which apps are using them, checks whether you're ready for a video call, and lets you test and fix common sound problems without digging through Windows settings.

- **No installation required** — just download one file and double-click it.
- **No administrator password needed** — works normally for everyday troubleshooting.
- **100% private & local** — your audio never leaves your PC, and nothing is sent online.

> New to audio troubleshooting? See the step-by-step **[Everyday Troubleshooting Guide](docs/user-guide.md)** for quick fixes to common problems and a plain-English glossary.

---

## How this tool helps you

| If you're thinking… | Here's how this app helps |
|---|---|
| **"Am I ready for my Teams / Zoom call?"** | Click **Pre-call check** in the toolbar. In a few seconds it checks your call speaker, mic, mute buttons, Windows microphone privacy, voice loudness, sound quality, echo, and delay — and gives you a simple **green / yellow / red** checklist with clear next steps. |
| **"Nobody can hear me" or "No sound is coming out"** | See every speaker and microphone in one list — including **muted** (red outline), **disabled** (red tint), **unplugged** (yellow tint), and **old disconnected** devices. Click **Test** on any speaker to hear a clip or spoken *"Left"* / *"Right"* voice, or click **Test** on a mic to record and play yourself back. |
| **"Which of my five headsets is Windows actually using?"** | Look for the **Default** (everyday sound) and **Comms** (video calls) badges right next to each device name, and switch them in one click with **Set Default**, **Set Comms**, or **Set Both**. |
| **"Why did my Bluetooth headset suddenly sound tinny and muffled?"** | Whenever any app opens a Bluetooth or USB headset's microphone, the headset switches into low-quality "call mode". Look for **· In use by *App*** in the list — or open the **Processes** tab — to see *exactly* which app grabbed your mic. |
| **"People say my mic sounds weird, robotic, or muffled"** | Open the **Capture** tab and click **Record A/B** to hear your microphone *without* Windows processing side-by-side against what call apps receive. Turn on **Live mic monitoring** in **Device Settings** to hear yourself in real time while adjusting settings, or turn on **Prime mic on connect** for Bluetooth headsets that sound robotic on their first call. |
| **"My mic died in the middle of a meeting — what happened?"** | Open the **Events** tab for a timestamped diary of every disconnect, mute, volume change, default switch, and app starting or stopping audio — saved automatically for 14 days. Click **System logs…** to match audio drops against Windows sleep, USB, or Bluetooth events. |
| **"My sound keeps switching to my monitor when it wakes up"** | Turn on **Minimize to system tray** and **Notify on audio anomalies** in **Settings** to get an alert if Windows hijacks your default speaker or drops your mic. Save a working setup with **Report ▾ → Save setup snapshot…** so you can restore it anytime. |
| **"I want music on my speakers and my call on my headset"** | In the **Processes** tab, pick a specific speaker or mic for any app, adjust each app's volume, or click **Also play on…** to play the same sound through **two speakers/headsets at the same time** (with a sync slider so Bluetooth and wired speakers stay in time). |
| **"Which apps have been using my microphone or camera?"** | Open **Windows ▾ → Mic & camera access history…** to see every app that accessed your mic or camera and whether one is active right now — or enable **Notify when an app opens a microphone** in **Settings** for live alerts. |
| **"IT support asked for details about my audio setup"** | Click **Report ▾ → Save diagnostic report** to create a single file with your whole setup and recent history. Personal details like your username, PC name, and hardware serial numbers are **hidden automatically**. |

---

![Audio Device Debugger showing the device list with OUTPUTS and INPUTS sections, device icons, Default and Comms badges, color-coded muted and unplugged devices, the live level graph, per-channel meters, and the Device Settings tab](docs/images/screenshot-v0.11.0.png)

*Screenshot from v0.11.0 (newer versions add the Pre-call check, Mini meter, Capture waveforms & frequency view, live spectrum, search boxes, and more; older screenshots are kept in [docs/images](docs/images)).*

---

## Getting started (Download & Run)

### Requirements
- **Windows 10 or Windows 11** (standard PCs `win-x64`, or ARM laptops like Snapdragon / Surface `win-arm64`).
- **Nothing else to install** — everything the app needs is already bundled inside the single `.exe` file.
- **No administrator rights needed** for everyday use.

### How to download
1. Open the **[Releases](https://github.com/heironeous/WinAudioDebugTool/releases)** page on GitHub.
2. Under the latest release, download:
   - **`AudioDeviceDebugger-vX.Y.Z-win-x64.exe`** for almost all Windows PCs and laptops.
   - **`AudioDeviceDebugger-vX.Y.Z-win-arm64.exe`** only if you have a Windows-on-ARM laptop (such as a Snapdragon X PC).
3. Double-click the downloaded file to run it. (You can place it anywhere — for example on your Desktop or in a `Tools` folder — and delete it whenever you like.)

> **About the "Windows protected your PC" message:** Because this is a free open-source tool without a paid Microsoft signing certificate yet, Windows SmartScreen may show a blue warning the first time you open it. Click **More info → Run anyway** if you downloaded it directly from this GitHub Releases page. Note that work-managed PCs may block unsigned apps.

<details>
<summary>Optional: verify your download hasn't been tampered with</summary>

Each release includes a `.sha256` checksum file next to the `.exe`. You can compare your download's fingerprint in PowerShell:

```powershell
Get-FileHash .\AudioDeviceDebugger-vX.Y.Z-win-x64.exe -Algorithm SHA256
```

If the hex string matches the `.sha256` file from the release page, the file is intact.

</details>

---

## What's inside — Feature guide

### 1. All your speakers & microphones in one list

- **Clear organization:** Devices are grouped into **OUTPUTS** (speakers, headphones, monitors) and **INPUTS** (microphones). Click **By device** in the list header to group each headset's speaker and mic together (with built-in hardware under **This PC**); click any group heading to collapse it.
- **Color-coded at a glance:**
  - **Soft red outline** — muted.
  - **Stronger red outline & tint** — disabled.
  - **Yellow tint** — unplugged (the hardware is there, but nothing is plugged in or connected).
  - **Greyed out** — inactive or previously connected. Use the **Also show** chips (**Unplugged**, **Disabled**, **Not present**) at the top right to show or hide them.
- **Live activity & quick controls:** Every active row shows a live sound-level bar, mute button, volume slider, **Test** button, and **· In use by *App*** when another program is actively playing or recording.
- **Default badges:** **Default** shows what everyday apps (music, videos, browser) use; **Comms** shows what call apps (Teams, Zoom, Webex) use. If Windows has split system sounds and media across two different devices, amber **Console** and **Multimedia** badges flag it immediately.
- **Quick actions (toolbar or right-click any device):**
  - **Set Default**, **Set Comms**, **Set Both** — switch which device Windows uses.
  - **Connect / Disconnect** — reconnect or disconnect a Bluetooth headset paired directly with Windows (stays paired; headset speaker and mic switch together). *(Headsets plugged in through a USB dongle like Jabra Link or Poly BT700 look like USB devices to Windows, so Windows does not expose Bluetooth disconnect for them.)*
  - **Disable / Enable** — turn off an unused speaker or mic so apps can't pick it by mistake (for example, turning off a headset mic while keeping its headphones active).
  - **Filter devices…** — type a few letters in the header to narrow down a long list.

### 2. Quick checks, speaker tests & floating Mini meter

- **Pre-call check** *(toolbar)* — one-click meeting readiness test for your default call speaker and microphone. Checks whether they're active, unmuted (including hardware mute switches), loud enough, allowed by Windows Microphone Privacy, picking up real voice (not a dead/muted mic), clear in sound quality, free of heavy echo, and responsive in delay — with a **Copy summary** button.
- **Testing speakers & headphones:**
  - Click **Test** on any speaker to play a short built-in music clip.
  - Under **CHANNELS** (bottom-left), click any single speaker's ▶ button or **Cycle all** to test one speaker at a time (Left, Right, Center, Subwoofer, Surround) and check your wiring.
  - Use the signal menu under **Cycle all** (or right-click an output → **Play test signal**) to choose: **Test music**, **1 kHz sine** (steady tone), **Sweep (20 Hz–20 kHz)**, **Pink noise**, **Polarity / phase** (checks if left/right wires are flipped), or **Spoken L / R labels** (a voice saying *"Left"* in the left speaker and *"Right"* in the right speaker).
- **Testing microphones:** Click **Test** on any mic to record 5 seconds and immediately hear yourself back. If a headset drops out mid-test, the status bar and Events tab tell you *why* and *how long* it ran.
- **Mini meter** *(toolbar or tray menu)* — opens a compact, always-on-top floating window showing live level bars and one-click mute buttons for every active speaker and mic, handy to keep visible in a corner during meetings.

### 3. Live meters, level graph & frequency view

Click any device to inspect it in the lower panel:

- **Header card:** Shows the device's name, badges, sound format, **Unbalanced** warning (if left and right volume don't match), **Bluetooth battery level** (for headsets paired directly with Windows), **Mic open for metering · Pause** (lets you pause live mic metering so inspecting a Bluetooth mic doesn't switch it into call mode), **Spectrum** toggle, and an **ID** copy button.
- **Rolling level graph:** Shows sound loudness over time with color zones (green = normal, yellow = getting loud, red = very loud), a peak-hold line, and handy controls in the top-right corner:
  - **CLIP** — lights up red if sound gets too loud and distorts (click to reset).
  - **-60 dB / -90 dB** — switch to `-90 dB` to see very quiet microphones clearly.
  - **Pause** — freeze the graph and hover your mouse over it to read the exact time and loudness at any point, along with small markers showing when events happened.
- **Live Spectrum** *(click **Spectrum** in the header card)* — opens a real-time frequency view for any active speaker or mic, with a plain badge telling you whether the sound is phone-quality (**Narrowband**), call-quality (**Wideband** / **Super-wideband**), or full clarity (**Full band**).

### 4. The six detail tabs

Click any tab on the right to open it (click it again to close it and give the graph full width):

- **Capture** — record, compare, and measure sound:
  - *For microphones:* Click **Record A/B** to record your voice three ways at the same time — **Raw** (straight from the mic, no Windows effects), **Call** (what Windows sends to Teams/Zoom/Webex), and **Standard** (what everyday apps receive) — then hear them back-to-back. Each recording shows its loudness, a visual waveform (highlighting silence, clipping, and audio dropouts), which Windows effects were active (such as noise suppression or echo cancellation), a sound-quality frequency chart, and a **WAV** button to save it as an audio file. You can pick the recording length (**3 s**, **5 s**, **10 s**, or **Manual stop**), tick **Record only** to skip auto-playback, pick which speaker plays it back (**Play on:**), or listen to each individual microphone capsule using the **CHANNELS** strip.
  - *For speakers/headphones:* Click **Record loopback** to record whatever Windows is currently playing through that output, view its waveform, play it back, or save it as a `.wav` file.
  - *For headsets:* **Media vs. Call A/B** plays music in normal stereo mode, briefly opens the headset's mic so you can hear how it sounds in Call mode, and then closes the mic so normal quality returns.
  - *For speakers + mic:* **Latency test** plays a brief chirp and measures the round-trip audio delay (in milliseconds) and how much your mic picks up your speakers (echo).
- **Processes** — see and control every app using audio:
  - Lists every app using the selected device — or tick **All devices** to see every audio app across your whole PC at once.
  - Adjust each app's own **volume and mute** (just like the Windows Volume Mixer, including for microphones).
  - Click an app's device dropdown to **route it to a specific speaker or mic** (Windows remembers your choice; pick **Windows default** to undo), choose **Record \<app\> only…** to capture just that one app's audio, or choose **Also play on…** to mirror either a whole speaker or a single app onto a second speaker/headset at the same time (with a **Sync delay** slider from 0 to 400 ms and an echo warning for call apps).
  - Click **Access history…** to see which apps used your microphone or camera recently.
- **Events** — an automatic timeline of everything that happens:
  - Records device connects/disconnects, default switches, volume/mute changes (showing whether Windows or this app changed them), apps starting/stopping audio, and tests.
  - Saved automatically to your PC for **14 days** (one file per day). Use **History…** to view older days without stopping live recording, **System logs…** to pull Windows Bluetooth, USB, and sleep/wake events onto the same timeline to explain why audio dropped, **Stats** for long-term reliability numbers per device (disconnects per day, glitches, time in call mode), **Search**, **Pause**, **Copy**, **Export…** (CSV, Markdown, or JSON Lines), or double-click any event to jump straight to that device.
  - **Monitor glitches** *(requires Administrator)* watches the Windows audio engine in real time and marks audio dropouts directly on the timeline.
- **Device Settings** — all the buried Windows per-device settings in one place:
  - **Live mic monitoring (sidetone):** Route your mic straight to your headphones so you can hear your own voice in real time while toggling enhancements, boost, or format settings (includes a level slider and speaker-feedback warning).
  - **Shared-mode format:** Change sample rate and bit depth, or click **Restore default** to go back to the manufacturer's original setting.
  - **Exclusive mode:** Control whether apps (like music players or recording software) can take exclusive control of the device, plus **Test exclusive playback** to verify it actually works.
  - **Audio enhancements:** Turn driver sound effects on or off, plus **Test raw playback** for speakers to hear them with Windows processing bypassed.
  - **Spatial sound:** See whether Windows Sonic, Dolby Atmos, or DTS:X is active and jump straight to Windows Sound settings to switch it.
  - **Channel balance:** Individual left/right sliders with an **Unbalanced** warning and one-click **Center balance** button.
  - **Hardware controls:** Direct access to the device's built-in sliders and switches (like **Mic Boost**, **Automatic Gain Control (AGC)**, **Loudness**, and hardware mute).
  - **Prime mic on connect** *(Bluetooth mics only)*: Automatically opens the mic for 2 seconds and closes it whenever the headset connects, working around headsets whose first mic stream sounds robotic.
- **Driver** — under-the-hood hardware & connection details:
  - Shows manufacturer, how the device is connected (USB, Bluetooth, built-in HD Audio, HDMI, etc.), Bluetooth battery level, whether Device Manager reports a problem, driver version/date, USB connection speed (with a warning if a fast USB device is plugged into a slow port or cable), installed audio effects, Windows audio delay/buffer metrics, and the device's internal signal path.
  - Click **Copy** to paste clean text into a support ticket, or **Remove ghost** *(requires Administrator)* on an old **Not present** device to remove its leftover entry from Windows.
- **Properties** — every low-level Windows setting for the device, translated from cryptic IDs into readable names and values, with search, a **Known keys only** filter, `Ctrl+C` row copy, and **Copy all**.

### 5. Reports, Windows shortcuts, tray mode & preferences

- **Report ▾** *(toolbar)*:
  - **Save diagnostic report** (Markdown or JSON) or **Copy as Markdown** — bundles your Windows version, audio service health, defaults, every device, settings, drivers, active apps, and recent events into one file. **Redact identifiers** is **on by default**, automatically hiding your username, PC name, USB serial numbers, and Bluetooth addresses before you share it.
  - **Setup snapshots** — save your current defaults, volumes, mute states, formats, enhancements, call ducking, and per-app device choices to a file, **restore** them later, or **diff** two snapshots (or a snapshot against your current setup) to see exactly what changed.
- **Windows ▾** *(toolbar)*: One-click shortcuts to the classic **Sound control panel** (`mmsys.cpl`, opening directly on Playback or Recording to match your selected device), **Windows Sound settings**, **Microphone / Camera privacy settings**, **Mic & camera access history…**, **Bluetooth & devices**, and **Device Manager**.
- **Settings** *(toolbar)*:
  - **Appearance:** Choose **Follow Windows (System)**, **Dark**, or **Light** theme (Windows High Contrast themes are always respected automatically).
  - **Background & system tray:** Toggle **Auto-monitor selected microphone**, **Minimize to system tray**, **Close button minimizes to system tray**, **Start with Windows (minimized to tray)**, **Notify on audio anomalies** (alerts if Windows hijacks your default device or drops a mic mid-stream), and **Notify when an app opens a microphone**. Right-click the tray icon anytime to switch default/comms devices, toggle mute, open the Mini meter, or exit.
  - **Communications activity (all devices):** Choose whether Windows mutes, lowers by 80%, lowers by 50%, or leaves other sounds alone during calls.
  - **Windows audio services:** Check whether Windows' audio services (`Audiosrv` and `AudioEndpointBuilder`) are running, with an admin-only **Restart Windows audio services** button if sound is stuck.
  - **About…:** Shows version info, license, and a manual **Check for updates** button (only connects to GitHub when you click it).
- **Administrator rights:** The app runs normally without admin rights. The three features that require Windows elevation (**Restart Windows audio services**, **Remove ghost**, and **Monitor glitches**) are clearly greyed out with an explanation until you click **Restart as admin** in the toolbar.
- **Remembers your layout:** Window size, panel layout, filters, theme, and preferences are automatically saved between runs.

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `F5` | Refresh the device list |
| `Ctrl+F` | Jump to the search box (Properties, Events, or Device list) |
| `Ctrl+1` … `Ctrl+6` | Switch between Properties, Events, Processes, Capture, Driver, and Device Settings |
| `M` | Mute / unmute the selected device (when not typing in a search box) |
| `Ctrl+C` | Copy the selected Property/Event row, or copy the selected device's ID |
| `Esc` | Clear the active search box, or stop a running audio test |

---

## Good to know (Privacy & tips)

- **Your audio and data stay on your computer.** Recordings stay in memory only and disappear when you close the app (unless you click **WAV** to save one). Event logs (last 14 days), layout preferences, and any crash logs are stored locally in `%LOCALAPPDATA%\AudioDeviceDebugger` (they contain device and app names, never audio). Nothing is sent over the internet — even update checks only happen if you open **Settings → About…** and click **Check for updates**.
- **Selecting a microphone opens it for live metering.** Windows only reports a microphone's live level while something is listening to it. On Bluetooth or USB headsets, opening the mic temporarily switches the headset into call mode (lowering music quality). To avoid that, either select a speaker, minimize the window, click **Pause** next to *"Mic open for metering"* in the header card, or turn off **Auto-monitor selected microphone** in **Settings**.
- **Tests make sound.** Speaker tests and mic playback play at your device's current volume.
- **Quiet rooms can look silent.** The default meter stops at −60 dB, so a quiet mic may look flat. Hover over the meter for the exact number, or click **-60 dB** on the graph to switch to **-90 dB**.
- **Call recording vs. what people on Teams/Zoom hear.** The **Call** take in Capture shows what Windows and your driver hand to call apps. Apps like Teams and Zoom add their own noise cancellation, compression, and internet connection on top.
- **Only one copy runs at a time.** Opening the app again brings the running window (or tray icon) to the front so two copies don't fight over logs or microphones. *(Power users can pass `--new-instance`, `--minimized`, or `--theme=light|dark|high-contrast` on the command line.)*
- **Some settings use standard internal Windows interfaces.** Switching default devices, disabling/enabling devices, changing per-device settings, and per-app routing use the same internal Windows interfaces that Windows' own Sound settings use. They have been stable across Windows 10 and 11, though Microsoft does not formally document them.

---

## Reporting a problem

Found a bug or something unexpected on your hardware? Please [open an issue on GitHub](https://github.com/heironeous/WinAudioDebugTool/issues) and include:
1. Your Windows version (10 or 11) and the audio device(s) involved.
2. What you expected to happen vs. what actually happened.
3. If helpful, attach a diagnostic report (**Report ▾ → Save diagnostic report as Markdown…** with **Redact identifiers** checked) or an exported Events log (**Events → Export…**).

---

## For developers & contributors

<details>
<summary>Building from source, architecture, repository layout, testing, and release process</summary>

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows 10/11 (`x64` or `ARM64`).

### Build, test & publish

```powershell
git clone https://github.com/heironeous/WinAudioDebugTool.git
cd WinAudioDebugTool

# Run the unit test suite (no audio hardware required)
dotnet test

# Build and run in Debug / Release
dotnet run --project src\AudioDeviceDebugger

# Build a single self-contained executable into dist\AudioDeviceDebugger.exe (optional -Test / -Run)
.\build.ps1 -Test
```

To publish self-contained single-file executables directly with `dotnet publish`:

```powershell
# x64
dotnet publish src\AudioDeviceDebugger\AudioDeviceDebugger.csproj -p:PublishProfile=win-x64-selfcontained

# ARM64
dotnet publish src\AudioDeviceDebugger\AudioDeviceDebugger.csproj -p:PublishProfile=win-arm64-selfcontained
```

### How it works

- **C# / .NET 10 (LTS), WPF** — native Windows desktop UI with direct access to Windows Core Audio COM APIs (`IMMDeviceEnumerator`, `IAudioEndpointVolume`, `IAudioMeterInformation`, `IAudioSessionManager2`, `IAudioClient2`, `IAudioClient3`, `IAudioEffectsManager`, `IDeviceTopology`).
- **[NAudio](https://github.com/naudio/NAudio) 2.2.1** — WASAPI playback/capture and standard Core Audio wrappers.
- **[CsWin32](https://github.com/microsoft/CsWin32)** (`NativeMethods.txt` / `NativeMethods.json`) — source-generated Win32 interop for documented APIs (such as `DwmSetWindowAttribute`).
- **Custom COM & Win32 interop** (`Interop/`) — consolidated core declarations in `CoreAudioNative.cs` plus interop where NAudio has no API or is too slow: `IPolicyConfig` (defaults, enable/disable, shared-mode format, endpoint settings), `AudioPolicyConfig` (per-app routing), `IAudioClient2` / `IAudioClient3` / `IAudioEffectsManager` (raw/call capture, low-latency periods, effects), `ProcessLoopback` (per-app capture/mirroring on Windows 10 2004+), `SpatialAudioConfig` (WinRT spatial sound), `IDeviceTopology` (hardware controls), `BluetoothAudioControl` (`IKsControl`), `DeviceNode` / `UsbHub` (driver & USB speed inventory), `TrayIcon` (`Shell_NotifyIconW`), and direct property-store reads.

### Repository layout

```
├── .github/                          CI workflows (build-and-tag, CodeQL, Dependabot) & versioning script
├── README.md                         Project overview & user guide
├── LICENSE                           MIT License
├── TODO.md                           Open roadmap & future ideas
├── TODO-TESTS-MANUAL.md              Manual hardware verification & release checklist
├── build.ps1                         Local single-file self-contained build script
├── AudioDeviceDebugger.sln
├── docs/
│   ├── user-guide.md                 Step-by-step troubleshooting guide & plain-English glossary
│   ├── design-notes.md               Implementation & verification notes for contributors
│   └── images/                       Versioned app screenshots
├── planning/
│   └── DONE-TODO.md                  Archive of completed features
├── packaging/
│   └── winget/                       WinGet 1.6 manifest templates & update helper script
├── src/AudioDeviceDebugger/          WPF application (net10.0-windows; win-x64 & win-arm64)
│   ├── Assets/                       App icons (app.ico, app-icon.png)
│   ├── Interop/                      Core Audio, WinRT, Win32 & Bluetooth interop + generated key/GUID tables
│   ├── Models/                       Plain data types (devices, formats, events, sessions, recordings, reports)
│   ├── Properties/PublishProfiles/   Self-contained publish profiles (win-x64, win-arm64)
│   ├── Services/                     Core Audio, metering, tests, analysis, snapshots, tray, logs, preferences
│   ├── ViewModels/                   MainViewModel, panel ViewModels, controllers, RelayCommand
│   └── Views/                        MainWindow, dialogs, LevelGraph, SpectrumView, WaveformView,
│       ├── Panels/                   Side-panel UserControls (Properties, Events, Processes, Capture, Driver, Device Settings)
│       └── Themes/                   Dark & Light palettes + High Contrast & Windows theme tracking
├── tests/AudioDeviceDebugger.Tests/  xUnit test suite covering hardware-free logic & ViewModel orchestration
└── tools/PropertyKeyNameGenerator/   Regenerates PropertyKeyNames.g.cs and KnownGuidNames.g.cs from Win32 metadata
```

### Property names and values

The Properties tab shows readable names instead of raw `{fmtid},pid` keys and decodes known value formats (`Services/PropertyValueFormatter.cs`):

- `src/AudioDeviceDebugger/Interop/PropertyKeyNames.g.cs` (**generated**): ~1,550 documented `PKEY_*` / `DEVPKEY_*` keys from Microsoft's [Win32 metadata](https://www.nuget.org/packages/Microsoft.Windows.SDK.Win32Metadata) package. Regenerate with `dotnet run --project tools/PropertyKeyNameGenerator`.
- `src/AudioDeviceDebugger/Interop/KnownGuidNames.g.cs` (**generated**): audio-related GUID constants (jack/node types, categories, sample formats, processing modes, effect types).
- `src/AudioDeviceDebugger/Interop/PropertyKeyNames.cs` (**hand-maintained**): confirmed undocumented keys (`ManualNames`, `Undocumented`). Only add keys whose meaning has been empirically verified (see [docs/design-notes.md](docs/design-notes.md)).

### Testing status

- **Automated tests (`tests/AudioDeviceDebugger.Tests`, xUnit):** Run automatically in CI on every push and pull request. They cover all hardware-free logic: event log coalescing/filtering/exporters/daily files, dB scales, channel layouts, property formatters, signal generation & sample encoding, bandwidth/quality/waveform/latency analysis, diagnostic report & redaction, snapshots & diffing, privacy history parsing, reliability stats, device grouping, theme contrast, per-app routing/volume, endpoint settings, topology formatting, single-instance/preferences/crash logs, and `MainViewModel` orchestration.
- **Manual hardware tests:** Tracked in [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md) and [planning/DONE-TODO.md](planning/DONE-TODO.md). Real-hardware verification has been performed on Windows 11 laptops and desktops across Realtek audio, Intel Smart Sound mic arrays, NVIDIA HDMI audio, Logitech USB webcams, and Jabra Bluetooth/USB dongle headsets. Reports from other hardware (surround systems, pro audio interfaces, ARM64 devices) are welcome.

### Versioning & CI

Versions follow [semantic versioning](https://semver.org/) driven by [conventional commits](https://www.conventionalcommits.org/) via `.github/workflows/build-and-tag.yml` (`.github/scripts/next-version.sh`):

| Commits since the last tag include… | Bump | Example |
|---|---|---|
| A breaking change (`feat!:`, `fix!:`, … or `BREAKING CHANGE:` footer) | major | `v1.4.2` → `v2.0.0` |
| A `feat:` | minor | `v1.4.2` → `v1.5.0` |
| Only other types (`fix:`, `perf:`, `docs:`, `chore:`, …) | patch | `v1.4.2` → `v1.4.3` |

Every non-docs push to `main` runs tests, builds self-contained `win-x64` and `win-arm64` executables (with Release warnings treated as errors, optional Authenticode signing, SHA-256 checksums, and Sigstore build-provenance attestations), tags the commit, and creates a GitHub Release. Pushes touching only `*.md` or `docs/**` skip the build workflow and are included in the next release tag. CodeQL and Dependabot are enabled.

### Contributing

Issues and pull requests are welcome! Check [TODO.md](TODO.md) for open ideas, [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md) for hardware tests that need verification, and [docs/design-notes.md](docs/design-notes.md) for implementation background.

</details>
