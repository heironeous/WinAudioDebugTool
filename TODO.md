# Roadmap & Open Work — Windows Audio Device Debugger

This file tracks planned features and open ideas for **Windows Audio Device Debugger**.

> **Current status (v0.26.0):** All planned roadmap milestones (Sections 1–14) have been implemented and moved to [planning/DONE-TODO.md](planning/DONE-TODO.md).
>
> - Looking for how to use the app? Start with [README.md](README.md) or the [Everyday Troubleshooting Guide](docs/user-guide.md).
> - Looking for manual hardware tests or external release tasks (such as code signing or WinGet submission)? See [TODO-TESTS-MANUAL.md](TODO-TESTS-MANUAL.md).
> - Looking for implementation notes? See [docs/design-notes.md](docs/design-notes.md).

---

## Future ideas (not currently scheduled)

Ideas that could be useful in the future, kept here in case priorities change. If you'd like to propose or work on one, please [open an issue on GitHub](https://github.com/heironeous/WinAudioDebugTool/issues) first to discuss it.

- **Automation, scripts & global hotkeys**
  - A command-line mode (for example, `set-default "Jabra*" --role comms` or `list --json`) for IT scripts, shortcuts, or Intune deployments.
  - Automatic rules (for example, *"whenever my headset connects, make it the default communications device"*).
  - Global keyboard shortcuts to switch speakers or mute/unmute the default microphone from any app.
- **Wider hardware & audio ecosystem coverage**
  - Inspecting what an HDMI or DisplayPort monitor/receiver claims to support (channels, sample rates, passthrough formats).
  - Guided 5.1 / 7.1 surround-sound speaker calibration checking each speaker's level and delay through a microphone.
  - Displaying the active Bluetooth audio codec (if/when Windows exposes a reliable API for it).
  - Visualizing virtual audio chains (such as Voicemeeter, VB-Cable, or NVIDIA Broadcast).
  - Inspecting MIDI devices through Windows MIDI Services.

---

## Working conventions (for contributors)

- Keep open items prioritized in this file, and move completed groups to [planning/DONE-TODO.md](planning/DONE-TODO.md) once finished.
- Update [README.md](README.md) (and [docs/user-guide.md](docs/user-guide.md) when helpful) in the same commit as any user-visible change.
- Mark any UI control that requires administrator elevation with `local:AdminOnly.IsRequired="True"` so unelevated users see a clear explanation and can use **Restart as admin**.
