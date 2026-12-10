# <img src="src/AudioDeviceDebugger/Assets/app-icon.png" width="32" height="32" align="absmiddle" alt="" /> Windows Audio Device Debugger

[![Build, tag and release](https://github.com/heironeous/WinAudioDebugTool/actions/workflows/build-and-tag.yml/badge.svg)](https://github.com/heironeous/WinAudioDebugTool/actions/workflows/build-and-tag.yml)

A Windows desktop tool for finding out what's really going on with your audio devices: every input and output
Windows knows about, which one is the default, who is using it, what format it runs at, what processing Windows
applies to your microphone — and quick tests to check that a speaker or mic actually works.

Built for the "why isn't my mic/speaker working", "which of these five USB headsets is actually active" and "why
does my headset sound terrible in calls" situations, where Windows' own Sound settings only give you a name and a
default toggle.

![Audio Device Debugger v0.11.0: the device list with OUTPUTS and INPUTS sections, device icons, Default and Comms badges, unplugged devices tinted yellow and muted ones outlined in red; below it the selected speakers with their header card, level graph and channel meters, and the Settings tab open with the shared-mode format, exclusive mode, audio enhancements and the driver's hardware controls](docs/images/screenshot-v0.11.0.png)

*Version 0.11.0. The device list (device icons, Default and Comms badges, live levels, volume and mute, Test buttons;
unplugged devices tinted yellow, muted ones outlined in red) and, below it, the selected speakers: their format, level
graph, channel meters and the Settings tab — shared-mode format, exclusive mode, audio enhancements and the driver's
hardware controls. Screenshots are named after the version they show; older ones stay in
[docs/images](docs/images).*

## Features

**Device list**
- Every audio endpoint in two sections, **OUTPUTS** and **INPUTS**, including disabled, not-present and unplugged ones
  (the **Also show** chips at the top right), with an icon for its type, its role badges (Default · Comms), a live level
  meter, volume slider and mute button.
- Rows are coloured by state: a muted device is outlined in soft red, a disabled one outlined and tinted in a
  stronger red, an unplugged one tinted yellow. Inactive devices (disabled, unplugged, not present) are also greyed out.
- **By device** (in the list's header) groups the endpoints by physical device instead: a headset's speaker and
  microphone together, a monitor's outputs together, everything built in under **This PC**. Click a group's heading to
  collapse it. The button then reads **By input / output**, which switches back.
- Updates by itself when devices are plugged in or removed, or when another app changes a volume.
- "· In use by *App*" when another application is streaming to or from the device.

**Defaults** — make the selected device the default, the default *communications* device, or both.

**Bluetooth** — **Connect** / **Disconnect** a headset paired with Windows over Bluetooth, like the button in the
Windows Sound settings (it stays paired). It acts on the whole headset, so its Headphones and Headset endpoints go up
or down together. Only enabled for Bluetooth devices: a headset behind a USB dongle (Jabra Link, Poly BT700, …) is a
USB device to Windows, and the dongle's own link can't be switched from here.

**Disable / Enable** — switch off the selected input or output, like Disable in the Windows Sound settings: apps can't
use it until it's enabled again, while the device's other endpoints keep working (disable a headset's mic and its
headphones still play). Works for every kind of device and needs no admin rights. If it was a default device, Windows
moves the default to another device, and back when it's enabled again. A row you disable stays in the list while it's
selected, even with the **Disabled** chip off.

**Windows shortcuts** — a **Windows** menu in the toolbar jumps straight to the Sound control panel (`mmsys.cpl`, on the Playback or Recording tab matching the selected device), Windows Sound settings, Microphone privacy settings, Bluetooth settings, Device Manager, or the selected device's Device Manager properties dialog.

**Pre-call check** — a **Pre-call check** button in the toolbar runs a quick green / yellow / red meeting-readiness checklist on your default communications speaker and microphone: active/mute/volume checks (including hardware mute nodes), Windows Microphone privacy settings, dead-mic / all-zero buffer detection, speech level & bandwidth (`SpectrumView`), active mic apps (call mode) and exclusive locks, acoustic echo coupling, and round-trip latency.

**Diagnostic report & setup snapshots** — a **Report ▾** menu in the toolbar exports the entire audio setup (Windows build, audio services, all 6 default roles, every endpoint regardless of filters with formats/settings/driver/latency/sessions, optional full property stores, and recent events) as Markdown or JSON (or copies Markdown to clipboard), with privacy redaction of serials, Bluetooth MACs, and usernames enabled by default. The same menu lets you save a JSON **setup snapshot**, restore it later, or diff two snapshots (or a snapshot against your current setup).

**Settings** — a **Settings** button in the toolbar opens global program and system-wide settings:
- **Background & system tray** — **Minimize to system tray**, **Close button minimizes to system tray**, **Start with Windows** (launches with `--minimized`), and **Notify on audio anomalies** (Windows notifications for unexpected default-device hijacks or mid-stream mic drops). Right-clicking the tray icon lets you switch Default/Comms outputs and mics or toggle mute without opening the window.
- **Communications activity (all devices)** — what Windows does to other sounds during calls (mute them, reduce them by 80 % or 50 %, or nothing), the setting on the Sound control panel's Communications tab.
- **Windows audio services** — health of `Audiosrv` and `AudioEndpointBuilder` with an admin-only **Restart Windows audio services** button.

**Administrator rights** — the app runs without them. Features that need them (restarting Windows audio services and removing disconnected ghost endpoints) are greyed out, and their tooltip says so. **Restart as admin** in the toolbar starts the app again with administrator rights: Windows asks for permission first, and if you say no, the app keeps running as it is. Running as administrator, the toolbar shows **Administrator** instead and the title bar says so.

**Tests**
- **Outputs:** play a short generated music clip (drums, bass, chords, melody), or play it on one speaker channel at
  a time (front left, centre, LFE, …) to check wiring and channel order.
- **Inputs:** record 5 seconds and play it back; then listen to each microphone channel on its own.
- A test fails — in the status bar and the Events tab — when its device drops out during it (a Bluetooth headset that
  disconnects or resets, an unplugged USB device), with the reason Windows gave and how long it had been playing or
  recording. The Events tab also notes when recording and playback actually started, so a drop can be lined up with
  the moment it happened.

**Details** for the selected device: a header card (roles, state, shared- and exclusive-mode formats, whether the driver
supports raw (unprocessed) capture, a bandwidth badge after recordings, a **Spectrum** toggle for a live log-frequency FFT spectrum with Narrowband / Wideband / Full-band badge, and a button that copies the endpoint ID), a rolling dB level graph with peak hold and
colour zones (yellow from −12 dB, red from −3 dB), and per-channel meters.

**Side panel tabs** (beside the header card; one open at a time — click the open tab to close it)
- **Properties** — the endpoint's full property store, with readable names for ~1,550 documented keys (plus a few
  undocumented ones whose meaning was confirmed) and readable values where the format is known: "Headset (5)",
  "Communication speaker", "48 kHz · 32-bit float · 2 ch (FL FR)", "20 dB", a mic array's microphone positions, … —
  the raw value is in the tooltip.
- **Events** — a timeline of device changes, default switches, volume/mute changes (by Windows or by this app), apps
  starting and stopping streams, and tests. Filter it, copy it, or export it as CSV, Markdown or JSON Lines — handy
  for "my mic died in the meeting at 14:03". The timeline is also saved to disk, one JSON Lines file per day in
  `%LOCALAPPDATA%\AudioDeviceDebugger`, kept for 14 days; use **History…** to browse previous days (or all saved days) right inside the tab while live recording continues in the background, **System logs…** to pull Bluetooth, USB, and power/sleep events from the Windows System log onto the same timeline (with automatic drop correlation), **Stats** to view long-term per-device disconnects/day, glitches, default changes, and call-mode duration, **Log folder** to open the folder in Explorer, or **Monitor glitches** (admin) to capture real-time `Microsoft-Windows-Audio` ETW engine dropouts onto the timeline.
- **Processes** — which applications have the selected device open (or every active device via **All devices**): app, process and PID (or the device name in All devices mode), streaming or idle, live level, with each app's own **volume and mute** (logged in the Events tab), like the Windows volume mixer. Opening a Bluetooth/USB headset's mic is what switches it into low-quality "call mode", so this shows who is doing it. The **Output** / **Input** (or **Routed to**) column shows the device each app uses and lets you change it: send Spotify to the speakers while Teams stays on the headset, like "App volume and device preferences" in the Windows Sound settings. Windows remembers the choice per app; **Windows default** undoes it. Apps that pick a device in their own settings ignore it. **Also play on…** mirrors either an entire output (via WASAPI loopback) or a single app (via Windows 10 2004+ process loopback) onto a second output simultaneously, with an adjustable 0–400 ms sync delay and a call-app echo warning.
- **Capture** — for a microphone, **Record A/B** records three ways *at the same time*: **Raw** (no
  processing), **Call** (what call apps such as Teams or Webex receive — i.e. what the other side hears, before the
  app's own processing) and **Standard** (what most apps get), then plays Raw and Call back to back. Each take shows
  its level, format, per-channel levels, waveform with silence/clip/glitch markers, WAV export, and the effects Windows applied (echo cancellation, noise suppression, …), and
  you can listen to each channel of each take — for example the individual capsules of a laptop mic array. For an active output, **Record loopback** captures what Windows is playing through that output via WASAPI loopback with the same waveform view, playback, and WAV export — and **Record \<app\> only…** in the Processes tab's per-app route menu captures only a single application's audio (Windows 10 2004+ process loopback).
- **Driver** — what is behind the endpoint: the audio device (name, manufacturer, how it's connected — USB,
  HD Audio, Bluetooth, …, and whether Device Manager reports a problem), its driver (provider, version, date, INF, and
  whether it's Windows' generic class driver), for USB devices the vendor and product ID and the speed the device is
  connected at (with a warning when a faster device runs slower because of a USB 2 port or cable), and the audio
  effects (APOs) Windows runs on the endpoint, named, with the driver package that installed them, the **WASAPI periods & latency** metrics (default/minimum period, `IAudioClient3` low-latency shared engine periods, event-driven buffer limits, and stream latency), and the **device
  topology**: the jack, the driver's volume, mute, AGC and other nodes and its pins, with their current values. **Copy**
  puts it on the clipboard as text for a bug report (it contains device instance IDs). For a disconnected (**Not present**) endpoint, **Remove ghost** (admin) uninstalls the stale device node from Windows.
- **Device Settings** — the per-device settings Windows keeps several menus deep in the old Sound control panel, for an active device:
  its **shared-mode format** (the sample rate and bit depth Windows mixes at, from the formats its driver accepts, with
  **Restore default**), whether apps may take **exclusive control** of it (and get priority, plus **Test exclusive playback** to verify an output genuinely opens and plays in WASAPI exclusive mode at a chosen format), **audio
  enhancements** on or off (the driver's effects, plus **Test raw playback** for outputs to play with render processing bypassed via `AUDCLNT_STREAMOPTIONS_RAW`), **spatial sound** status (Off / Windows Sonic / Dolby Atmos / DTS:X and available encoders, with a shortcut to Windows Sound settings), and **channel balance** sliders with an **Unbalanced** warning and **Center balance** button when channels differ. Changes apply at once and are logged in the Events tab; apps'
  streams on the device restart when the format or the enhancements change. No admin rights needed. A driver can
  still refuse a format it accepts in exclusive mode (the app says so and keeps the old one). **Hardware controls**
  are the driver's own levels and switches, as on the old Levels tab: a dB slider for each volume node (mic boost
  included, where the driver has one) and switches for mute, automatic gain control (AGC) and loudness.
  For a Bluetooth mic (connected or not) there is also **Prime mic on connect**: each time the mic connects, the app
  opens it for 2 seconds and closes it again. That helps headsets whose first mic stream after connecting sounds
  robotic until something reopens the mic (seen on a Jabra Evolve3 75): the next app to use the mic gets a fresh
  stream. It only works while the app is running, and an app that grabs the mic before it keeps its first stream.
  For any active microphone, **Live mic monitoring (sidetone)** routes the mic directly to a chosen output at low latency (20 ms shared WASAPI) with a 0–150% level slider and speaker feedback warning, automatically resuming across Format and Enhancements edits so you can hear changes immediately.

All levels are shown in dBFS (−60…0 dB).

**Light, dark and high contrast** — the app follows Windows: light or dark after the app mode in Settings →
Personalisation → Colours, and Windows' own colours when a contrast theme is on. It switches while running. To force
one (for screenshots, say), start it with `--theme=light`, `--theme=dark` or `--theme=high-contrast`.

## Requirements

- Windows 10 or 11, x64. Developed and tested on Windows 11.
- No admin rights needed.
- The effects list in Raw recording needs Windows 11 (`IAudioEffectsManager`); raw capture needs a driver that
  supports it (the app tells you).
- To run the released exe: nothing else — it includes the .NET runtime.
- To build it yourself: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

## Getting it

### Download

Each version is published on the [Releases](https://github.com/heironeous/WinAudioDebugTool/releases) page.
Download `AudioDeviceDebugger-vX.Y.Z-win-x64.exe` from the latest release and run it — it's a single, self-contained
file (about 70 MB, because it includes the .NET runtime): no installer, no admin rights, nothing else to install.

- **Windows SmartScreen** may warn "Windows protected your PC", because the exe isn't code-signed. Click **More
  info → Run anyway** if you trust the download. Company-managed PCs may block unsigned executables altogether.
- To check the download wasn't corrupted or altered, compare its hash with the `.sha256` file next to it in the
  release:

  ```powershell
  Get-FileHash .\AudioDeviceDebugger-vX.Y.Z-win-x64.exe -Algorithm SHA256
  ```

### Build from source

```powershell
git clone https://github.com/heironeous/WinAudioDebugTool.git
cd WinAudioDebugTool\src\AudioDeviceDebugger
dotnet build -c Release
.\bin\Release\net10.0-windows\win-x64\AudioDeviceDebugger.exe
```

Or run it directly with `dotnet run` from `src\AudioDeviceDebugger`.

To produce a single self-contained `.exe` that runs on machines without .NET installed:

```powershell
cd src\AudioDeviceDebugger
dotnet publish -p:PublishProfile=win-x64-selfcontained
# → bin\Release\net10.0-windows\win-x64\publish\AudioDeviceDebugger.exe
```

(The same profile can be picked in Visual Studio's Publish dialog.)

To run the unit tests (from the repo root):

```powershell
dotnet test
```

## Good to know

- **Selecting a microphone opens it.** Windows only reports an input's level while something records from it, so
  the app keeps a silent capture stream open on the *selected* input (and only that one). On many Bluetooth/USB
  headsets, opening the mic switches the headset into call mode, which lowers playback quality while the mic is
  selected. Select an output device, or minimise the window, to release it.
- **Tests make sound.** Output tests and mic playback play through your speakers/headset at the current volume.
- **Your audio stays on your machine.** Recordings are kept in memory only and are gone when you close the app. The
  event log is saved locally in `%LOCALAPPDATA%\AudioDeviceDebugger` (device names and IDs, apps and their PIDs, no
  audio); files older than 14 days are deleted. Nothing is sent anywhere.
- **Bluetooth Connect / Disconnect** was tried with a Bluetooth Classic headset (Jabra Evolve3 75). LE Audio
  headsets get the button too, but haven't been tried; if Windows refuses, the status line shows why.
- **Disabling a USB headset dongle's mic** (to keep the headset out of call mode) hasn't been tried yet.
- **Set Default and Disable / Enable use an undocumented Windows interface** (`IPolicyConfig`) — the same one Windows'
  own Sound settings use. It has been stable for many Windows versions, but Microsoft doesn't guarantee it.
- **Call ≠ exactly what the other side hears.** The Call take is what Windows and the driver deliver to call apps;
  Teams, Webex & co. add their own processing, a codec and the network on top. On many drivers Standard and Call use
  the same processing.
- **Processes only sees shared-mode streams** going through the Windows audio engine; exclusive-mode streams may not
  show up. Very short streams (under ~0.5 s) can be missed.
- In a quiet room a microphone can read below the −60 dB meter floor and look dead — hover the meter for the exact
  dBFS value.

## Testing status

Every finished item in [planning/DONE-TODO.md](planning/DONE-TODO.md) was tested by hand on Windows 11: a laptop with
Realtek speakers, an Intel Smart Sound Technology 4-channel mic array, a Jabra Link 390 USB headset dongle and a Jabra
Evolve3 75 paired directly over Bluetooth Classic, and a desktop with Realtek USB audio, NVIDIA HDMI audio, a Logitech
C922 webcam mic and the same headset over Bluetooth LE Audio. Each item in that file says where it was tested and what
wasn't. Other hardware — surround setups, pro audio interfaces, mic boost or hardware AGC controls — hasn't been tried;
reports are welcome.

A GitHub Actions workflow builds every push to `main` on Windows (except documentation-only pushes), runs the unit
tests, tags it with the next version and publishes it as a release (see "Versioning" below). Pull requests into
`main` get the same tests and build, without a tag or release.

The unit tests (`tests/AudioDeviceDebugger.Tests`, xUnit) cover the parts that need no audio hardware: the event
log (merging bursts, filters, what gets written to disk), the exporters and the daily log files, the dB scale,
channel names, the property-value decoders, the channel conversion for test playback, the device rows' "in use"
text, grouping by device, the theme palettes' contrast, per-app routing and volume, the endpoint formats and settings,
the communications ducking values and the device-topology view and hardware controls. Most of the rest is a thin layer over live Windows Core Audio calls, which can't be meaningfully unit-tested
without real devices; that part is checked by hand. A quick manual check after building:

1. The device list matches what Windows Sound settings shows; plugging/unplugging a USB headset updates it.
2. **Set Default / Set Comms** change the defaults, and Windows Sound settings agrees.
   **Disconnect** / **Connect** on a Bluetooth headset drops and restores it (its rows go Unplugged and back).
3. **Test** on an output plays from the right device; **Test** on a mic records and plays back what you said.
4. Meters move for several devices at once; the channel strip plays one speaker at a time.
5. Events logs your volume changes and device switches; Processes shows a call app or browser that has the mic open.
6. Raw recording → **Record A/B**: the Raw and Call takes sound different and list different effects.
7. Settings: a format, exclusive-mode or enhancements change shows up in the old Sound control panel (`mmsys.cpl`),
   and a change made there shows up in the tab.

## Versioning

Versions follow [semantic versioning](https://semver.org/) and are derived from
[conventional commit](https://www.conventionalcommits.org/) messages by
`.github/workflows/build-and-tag.yml` (logic in `.github/scripts/next-version.sh`). On each push to `main` the
workflow publishes the self-contained exe and, if that succeeds, tags the commit with the next version and creates a
GitHub Release for the tag with the exe (`AudioDeviceDebugger-vX.Y.Z-win-x64.exe`) and its SHA-256 checksum
attached. The release notes list the commits since the previous release. The bump is chosen like this:

| Commits since the last tag include… | Bump | Example |
|---|---|---|
| a breaking change (`feat!:`, `fix!:`, … or a `BREAKING CHANGE:` footer) | major | v1.4.2 → v2.0.0 |
| a `feat:` | minor | v1.4.2 → v1.5.0 |
| only other types (`fix:`, `perf:`, `docs:`, `chore:`, …) | patch | v1.4.2 → v1.4.3 |

Pushes that only change documentation — Markdown files (`*.md`) and anything under `docs/` — don't run the
workflow, so they get no tag of their own; their commits are included in the next tag. A push that changes
documentation *and* anything else is built and tagged as usual.

The first tag uses the `<Version>` in `src/AudioDeviceDebugger/AudioDeviceDebugger.csproj` (0.1.0). The CI build
stamps the version into the executable (file and product version); local builds keep the `.csproj` version.

## Reporting problems

Please open an issue on GitHub with your Windows version, the device(s) involved, and — if relevant — the Events log
exported as Markdown (Export… → `.md`). Note that endpoint IDs in the log can contain hardware serial numbers.

## How it works

- **C# / .NET 10 (LTS), WPF** — a native Windows UI with direct access to the Core Audio COM APIs (`IMMDeviceEnumerator`,
  `IAudioEndpointVolume`, `IAudioMeterInformation`, `IAudioSessionManager2`, …).
- **[NAudio](https://github.com/naudio/NAudio) 2.2.1** for WASAPI playback/capture and most Core Audio wrappers.
- **Own COM interop** where NAudio has no API or is too slow: `IPolicyConfig` (defaults, enable / disable, the
  shared-mode format and the endpoint settings), the `AudioPolicyConfig` factory (per-app devices), `IAudioClient2`
  (raw and communications capture), `IAudioEffectsManager` (effects per stream), `IDeviceTopology` (the driver's
  volume, mute and AGC nodes), `IKsControl` (Bluetooth connect / disconnect), and direct property-store reads
  (NAudio's `FriendlyName` scans the whole store and takes ~0.5 s per device).

## Repository layout

```
├── .github/                     CI: build-and-tag workflow and its versioning script
├── README.md                    This file
├── TODO.md                      Open items and roadmap
├── planning/DONE-TODO.md        Finished features (checked items moved out of TODO.md)
├── CLAUDE.md                    Notes for AI coding agents (architecture, pitfalls, conventions)
├── docs/design-notes.md         Implementation and verification notes for the larger features
├── docs/images/                 Screenshots, named after the version they show (the newest is in this README)
├── AudioDeviceDebugger.sln
├── src/AudioDeviceDebugger/     The WPF app (net10.0-windows)
│   ├── Interop/                 Raw COM interop (IPolicyConfig, AudioPolicyConfig, IAudioClient2, device topology,
│   │                            Bluetooth, property reads, property-key names)
│   ├── Models/                  Plain data (devices, formats, events, sessions, recordings)
│   ├── Services/                Core Audio work, no UI: enumeration, defaults, details, volume, level meters,
│   │                            tests and recordings, app sessions, endpoint settings, device topology,
│   │                            driver inventory, event-log export
│   ├── ViewModels/              MVVM glue between services and views
│   ├── Views/                   MainWindow, LevelGraph, Theme.xaml (control styles), Themes/ (dark and light
│   │                            palettes), ThemeManager (follows the Windows app mode and high contrast)
│   └── Assets/                  App icon (app.ico, app-icon.png)
├── tests/AudioDeviceDebugger.Tests/  Unit tests (xUnit) for the parts that need no audio hardware
└── tools/PropertyKeyNameGenerator/   Regenerates the property-key name table
```

### Property names and values

The Properties tab shows each endpoint property by a readable name ("Device: Friendly Name") instead of its raw
`{fmtid},pid`, and decodes values whose format is known (`Services/PropertyValueFormatter.cs`). The names come from
tables compiled into the app:

- `src/AudioDeviceDebugger/Interop/PropertyKeyNames.g.cs`: **generated** — every documented `PKEY_*` / `DEVPKEY_*` in
  the Windows SDK (~1,550 keys), read from Microsoft's
  [Win32 metadata](https://www.nuget.org/packages/Microsoft.Windows.SDK.Win32Metadata) package. Don't edit by hand;
  regenerate from the repo root with `dotnet run --project tools/PropertyKeyNameGenerator` (bump the package version in
  `tools/PropertyKeyNameGenerator/PropertyKeyNameGenerator.csproj` to pick up newer SDKs).
- `src/AudioDeviceDebugger/Interop/KnownGuidNames.g.cs`: **generated** by the same tool — the audio-related GUID
  constants (jack/node types, categories, sample formats, signal-processing modes, effect types), used to show GUID
  values such as the jack type by name.
- `src/AudioDeviceDebugger/Interop/PropertyKeyNames.cs`: **hand-maintained** names for undocumented keys
  (`ManualNames`, `Undocumented`). Only add a key once its meaning is confirmed — see "Property names and values" in
  [docs/design-notes.md](docs/design-notes.md) for how the current ones were checked; unknown keys are shown by their
  raw `{fmtid},pid`.

## Contributing

Issues and pull requests are welcome. See [TODO.md](TODO.md) for the roadmap, one feature list in priority order
(bandwidth-based call-mode detection and a diagnostic report export are specified there), and [CLAUDE.md](CLAUDE.md)
for the hard-won lessons about Core Audio, COM apartments and WPF that the code relies on — worth reading before changing services or interop.
