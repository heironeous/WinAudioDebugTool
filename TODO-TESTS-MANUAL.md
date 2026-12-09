# Manual Tasks & Hardware Tests

This checklist tracks every manual hardware verification test, interactive UI check, and external/account task corresponding to features implemented from [TODO.md](TODO.md). Automated unit tests (`dotnet test`) verify all hardware-free logic; items below require live audio hardware, specific Windows states, elevated rights, or external accounts.

---

## Section 2 — Audio control centre

- [ ] **Spatial sound mode (Settings tab):**
  - Select an active output (e.g. speakers or headphones) and open **Settings**.
  - Verify **Spatial sound** shows `Off` (or the currently active format) and lists available encoders (e.g. Windows Sonic for Headphones, Dolby Atmos for Headphones).
  - Click **Sound settings...**, enable **Windows Sonic for Headphones** (or Dolby Atmos / DTS:X) in Windows Sound settings, then switch back to the app (or re-select the device) and verify **Spatial sound** updates in accent colour to show the active format.
  - Turn Spatial sound back off and verify it returns to `Off`.
  - Select an input device and verify the Spatial sound section is hidden.
- [ ] **Hardware controls on more hardware (Mic Boost & AGC):**
  - On a desktop with a Realtek analog/front-panel mic (or mic with hardware boost): open **Driver** and **Settings** tabs, verify the Mic Boost node (e.g. 0 / +10 / +20 / +30 dB) appears as a coarse-stepping dB slider, changes cleanly without error, and matches the Levels tab in `mmsys.cpl`.
  - On a USB headset with a hardware AGC or Loudness node: verify the AGC/Loudness toggle appears in **Settings**, switches cleanly, and stays in sync with `mmsys.cpl`.
- [ ] **Play on several outputs at once (Processes tab):**
  - Play music on one active output (e.g. speakers), open **Processes**, click **Also play on...** and pick a second active output (e.g. headphones/Bluetooth headset). Verify sound plays on both simultaneously.
  - Adjust the **Sync delay** slider (0–400 ms) and verify latency shifts smoothly (e.g. matching wired speakers to a Bluetooth headset).
  - Click **Stop** and verify mirroring ends cleanly and is logged in **Events**.
  - Test per-app mirroring: open an output app's route menu → **Also play on...** → pick a second output, and verify only that app mirrors onto the second output while other apps stay on the original output.
  - Test mirroring a call app (e.g. Teams / Webex / Zoom / Discord) and verify the caution echo warning appears in the mirror bar.
