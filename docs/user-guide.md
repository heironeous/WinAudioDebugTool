# Everyday Troubleshooting Guide

This guide walks through common Windows audio problems in plain English — no technical background needed. Every step uses **Windows Audio Device Debugger** and explains *what to click* and *what to look for*.

- [1. Quick check before an important call](#1-quick-check-before-an-important-call)
- [2. Nobody can hear my microphone](#2-nobody-can-hear-my-microphone)
- [3. I can't hear anything from my speakers or headphones](#3-i-cant-hear-anything-from-my-speakers-or-headphones)
- [4. My Bluetooth headset suddenly sounds muffled or tinny](#4-my-bluetooth-headset-suddenly-sounds-muffled-or-tinny)
- [5. People say my voice sounds robotic, quiet, or overly processed](#5-people-say-my-voice-sounds-robotic-quiet-or-overly-processed)
- [6. My mic or headset cut out mid-meeting — what happened?](#6-my-mic-or-headset-cut-out-mid-meeting--what-happened)
- [7. Sound keeps switching to my monitor or another device](#7-sound-keeps-switching-to-my-monitor-or-another-device)
- [8. Send one app to speakers and another app to headphones (or play on both)](#8-send-one-app-to-speakers-and-another-app-to-headphones-or-play-on-both)
- [9. Check which apps have been using my microphone or camera](#9-check-which-apps-have-been-using-my-microphone-or-camera)
- [10. Share your setup with IT support (without leaking personal info)](#10-share-your-setup-with-it-support-without-leaking-personal-info)
- [Plain-English glossary](#plain-english-glossary)

---

## 1. Quick check before an important call

1. Click **Pre-call check** in the top toolbar.
2. When prompted, say a normal sentence out loud for a couple of seconds, then let the brief chirp finish.
3. Read the checklist:
   - **Green checkmark** — ready to go.
   - **Yellow warning** — works, but could be better (for example, low volume, slight echo, or a headset already stuck in call mode).
   - **Red X** — something will block your call (for example, a muted mic, Windows Microphone Privacy turned off, or a hardware mute switch on your headset boom).
4. Follow the blue action hint under any yellow or red item, then click **Run again** to confirm everything turns green.

---

## 2. Nobody can hear my microphone

1. Look under **INPUTS** in the device list for the microphone you want to use.
   - **Don't see it?** Turn on the **Unplugged**, **Disabled**, and **Not present** chips at the top right of the toolbar.
   - **Tinted red (Disabled)?** Select it and click **Enable** in the toolbar.
   - **Tinted yellow (Unplugged)?** Check the cable, or if it's a Bluetooth headset, click **Connect** in the toolbar.
2. **Check mute and volume:** Look for a red outline on the row. If the mic icon is red, click it to unmute, and drag the volume slider up (70%–100% is typical for mics).
3. **Check which mic Windows uses:** Make sure your preferred mic has the **Default** and **Comms** badges. If not, select it and click **Set Both** in the toolbar.
4. **Speak and watch the meter:** Select the mic and talk normally.
   - **Does the green bar move?** Great — Windows hears you! The issue is likely inside your call app's own settings (check which mic Teams/Zoom/Discord has picked).
   - **Does the header card say `Meter blocked`?** Windows Microphone Privacy or another app is blocking access. Click **Windows ▾ → Microphone privacy settings** to allow desktop apps, or check the **Processes** tab to see what's holding the mic.
   - **Completely flat, even when you tap the mic?** Check for a physical mute button on the cable, a flip-up boom arm on your headset, or open **Device Settings → Hardware controls** to check for a hardware mute switch.
5. **Hear yourself back:** Click **Test** on the microphone row, speak for a few seconds, and listen to the playback.

---

## 3. I can't hear anything from my speakers or headphones

1. Find your speakers or headphones under **OUTPUTS**. (Turn on **Unplugged** / **Disabled** at the top right if it's missing.)
2. **Check the obvious culprits:**
   - Red outline? Click the speaker icon to unmute, and turn up the volume slider.
   - Missing the **Default** badge? Select the device and click **Set Both** in the toolbar.
   - **Unbalanced** badge in the header card? Open **Device Settings → Channel balance** and click **Center balance**.
3. **Run a quick sound test:** Click **Test** on the row. You should hear a short music clip.
   - **Want to check Left vs. Right?** Look at **CHANNELS** at the bottom-left, click the signal menu (default: `Test music`), choose **Spoken L / R labels**, and click **Cycle all**. You'll hear *"Left"* in the left ear/speaker and *"Right"* in the right ear/speaker.
4. **Still silent in one specific app?** Open the **Processes** tab (tick **All devices** if you aren't sure which device the app is using). Check whether that app is muted, turned down to 0%, or routed to a different speaker in the **OUTPUT** column.
5. **Sound completely stuck across all of Windows?** Open **Settings** (top toolbar) and check **Windows audio services**. If either service isn't running (or Windows audio is frozen), click **Restart as admin** in the toolbar, reopen **Settings**, and click **Restart Windows audio services**.

---

## 4. My Bluetooth headset suddenly sounds muffled or tinny

**Why this happens:** Bluetooth headsets have two modes. When you're only listening to music or videos (**Media mode**), they sound crisp and full. The moment *any* app turns on the headset's microphone, the headset switches to **Call mode** (hands-free mode), which cuts sound quality drastically so voice can travel in both directions at once.

**How to find the culprit and fix it:**
1. Look at your headset's microphone under **INPUTS** — if it says **· In use by *App***, that app is what switched your headset into Call mode.
2. Open the **Processes** tab with the headset mic selected (or tick **All devices**) to see the exact app and process holding the mic open. Close that app or switch its microphone in its settings to your laptop/webcam mic instead.
3. **Never want to use the headset's mic?** Select the headset's microphone under **INPUTS** and click **Disable** in the toolbar. Your headset's headphones will keep playing high-quality audio and apps won't be able to trigger Call mode. *(You can click **Enable** later whenever you need the mic back.)*
4. **Want to hear the difference yourself?** Select your headset, open the **Capture** tab, and click **Media vs. Call A/B** — it plays music in Media mode, briefly triggers Call mode, and switches back.
5. **Tip while using this app:** Simply clicking on a microphone in the list opens it so the live volume meter can move. If you want to inspect a Bluetooth headset mic *without* triggering Call mode, click **Pause** next to *"Mic open for metering"* in the header card (or uncheck **Auto-monitor selected microphone** in **Settings**).

---

## 5. People say my voice sounds robotic, quiet, or overly processed

1. Select your microphone and open the **Capture** tab.
2. Click **Record A/B** and speak a normal sentence. The app records your voice three ways at the same time:
   - **Raw** — straight from the microphone, before Windows touches it.
   - **Call** — with the noise suppression / echo cancellation that Windows applies for call apps.
   - **Standard** — what everyday recording apps receive.
3. Listen to **Raw** vs. **Call**:
   - **If Raw sounds clear, but Call sounds muffled or chopped up:** Windows' audio effects are being too aggressive. Open **Device Settings** and try turning off **Audio enhancements** (note: this briefly restarts active audio streams).
   - **If Raw sounds quiet:** Open **Device Settings → Hardware controls** to see if your mic has a **Mic Boost** slider or **Automatic Gain Control (AGC)** toggle.
   - **Want to hear changes live as you tweak them?** Put on headphones, open **Device Settings**, pick your headphones under **Live mic monitoring (sidetone)**, and click **Listen to mic**. You'll hear your own voice in real time as you flip enhancements, boost, or format settings.
   - **Bluetooth headset sounds robotic only on the first call after connecting?** Open **Device Settings** for that Bluetooth mic and turn on **Prime mic on connect**. Whenever the headset connects (while this app is running in the background or tray), the app will briefly open and close the mic for 2 seconds so your next call gets a clean connection.
   - **Check the frequency chart in Capture:** After recording, look at the badge — **Narrowband** sounds like an old phone line (~4 kHz), **Wideband** is standard call quality (~8 kHz), and **Full band** is clear studio-like speech (~20 kHz).

---

## 6. My mic or headset cut out mid-meeting — what happened?

1. Open the **Events** tab. Every device disconnect, mute, default change, and app starting/stopping audio is logged with exact timestamps.
2. **Happened earlier today or earlier this week?** Click **History…** to load any of the last **14 days** of saved logs without interrupting live recording.
3. **Find out *why* it dropped:** Click **System logs… → Pull last 1 hour** (or **last 24 hours**). The app pulls Bluetooth, USB, and sleep/wake events from Windows and automatically highlights events that happened within 15 seconds of an audio drop.
4. **Check if one device is chronically unreliable:** Click **Stats** in the **Events** tab to see disconnects per day, glitches, default switches, and call-mode time for every device over the past 14 days.
5. **Hearing crackles or brief audio stutters?** Click **Restart as admin** in the toolbar, open the **Events** tab, and turn on **Monitor glitches** to catch Windows audio-engine dropouts live as they happen.

---

## 7. Sound keeps switching to my monitor or another device

Windows loves switching your default speaker whenever an HDMI/DisplayPort monitor wakes from sleep or a USB hub reconnects.

1. **Disable devices you never want to hear from:** Select your monitor's speaker under **OUTPUTS** and click **Disable** in the toolbar. Windows will stop switching to it.
2. **Get alerted immediately if it happens:** Click **Settings** in the top toolbar and turn on:
   - **Minimize to system tray** (and optionally **Start with Windows**)
   - **Notify on audio anomalies**
   Now you can minimize the app to the tray and it will pop up a Windows notification if your default speaker is hijacked or your mic drops mid-call. Right-click the tray icon anytime to switch defaults right back.
3. **Save a "known good" snapshot:** Once your speakers, mics, volumes, and app routing are set up the way you like, click **Report ▾ → Save setup snapshot…**. If a Windows update or dock ever scrambles your audio setup, click **Report ▾ → Restore setup snapshot…** to put everything back — or **Diff snapshot vs. current setup…** to see exactly what changed.

---

## 8. Send one app to speakers and another app to headphones (or play on both)

### Route different apps to different devices
1. Start playing audio in the app (so it shows up in Windows' audio list).
2. Open the **Processes** tab and tick **All devices** so you can see every audio app.
3. Find the app (for example, Spotify or Chrome) and click the button in the **ROUTED TO** column.
4. Pick the speaker or headset you want that app to use. Windows remembers your choice across restarts. Pick **Windows default** later to reset it. *(Note: apps like Teams or Zoom that pick a specific device in their own settings will follow their own settings instead.)*

### Play the same audio on two outputs at once
1. Select the output that is currently playing sound and open the **Processes** tab.
   - **To mirror everything playing on that speaker:** Click **Also play on…** at the top of the **Processes** tab and choose a second output.
   - **To mirror just one app:** Click that app's device menu in the **ROUTED TO** column → **Also play on…** and choose a second output.
2. If one output is Bluetooth and the other is wired, drag the **Sync delay** slider (0–400 ms) until both sound lined up with no echo.
3. Click **Stop** in the blue bar whenever you're done.

---

## 9. Check which apps have been using my microphone or camera

- **See the history:** Click **Windows ▾ → Mic & camera access history…** (or click **Access history…** in the **Processes** tab). You'll see every desktop and Microsoft Store app that Windows recorded using your microphone or camera, when it started, how long it ran, and a green **Active now** label if it's using one right now.
- **Get live alerts:** Click **Settings** in the toolbar and turn on **Notify when an app opens a microphone**. Whenever another app starts listening to your mic, Windows will show a notification naming the app and microphone.

---

## 10. Share your setup with IT support (without leaking personal info)

1. Click **Report ▾** in the toolbar.
2. Make sure **Redact identifiers (serials, MACs, user/PC name)** is checked (it is on by default).
3. Click **Save diagnostic report as Markdown…** (best for emails, Slack, Teams, or GitHub) or **Save diagnostic report as JSON…** (best for automated tools).
4. Attach the saved file to your support ticket — it gives IT a complete picture of your devices, drivers, formats, active apps, and recent events without exposing your username, computer name, or hardware serial numbers.

---

## Plain-English glossary

| Term in the app | What it actually means |
|---|---|
| **Output / Input** | **Output** = something that plays sound (speakers, headphones, monitor). **Input** = something that listens (microphone, webcam mic, headset mic). |
| **Default vs. Comms** | Windows has two main default slots. **Default** is used by everyday apps (browsers, music, games, videos). **Comms** (Communications) is used by phone and video-call apps (Teams, Zoom, Webex). That's why music can play on your speakers while calls ring in your headset! |
| **Console vs. Multimedia** | Under the hood, **Default** is actually two sub-roles: *Console* (system sounds and games) and *Multimedia* (music and videos). Normally they match and show a single **Default** badge. If they ever drift apart, this app highlights them in yellow so you can fix them with **Set Default**. |
| **Call mode (Hands-Free)** | A special Bluetooth/headset mode that turns on whenever a microphone is used. It allows two-way voice, at the cost of much lower playback audio quality. |
| **Audio enhancements** | Sound-processing filters added by your PC or headset driver — such as bass boost, virtual surround, noise suppression, or echo cancellation. Sometimes helpful, sometimes the cause of muffled or robotic audio. |
| **Exclusive mode** | Lets a single app (like a pro music player or audio editor) take direct control of a speaker or mic, bypassing Windows' volume mixer. If an app locks your device in exclusive mode, other apps may go silent. |
| **Shared-mode format** | The sound quality setting (such as `48 kHz · 24-bit · 2 ch`) that Windows uses when mixing sound from multiple apps together. |
| **dB / dBFS (loudness scale)** | A scale for digital audio loudness where **0 dB** is the loudest possible before distortion (**CLIP**) and **−60 dB** (or **−90 dB**) is near-silence. Normal speaking voice usually lands around **−25 dB to −10 dB**. |
| **Clipping (CLIP)** | Sound pushed past 0 dB so the tops of the sound wave get flattened — it sounds harsh, crunchy, or distorted. Lower your mic volume or move slightly farther from the mic. |
| **Bandwidth (Narrowband / Wideband / Full band)** | How much of the high-pitched detail of your voice actually makes it through. **Narrowband** (~4 kHz) sounds like an old telephone; **Wideband** (~8 kHz) is clear voice call quality; **Full band** (~20 kHz) captures crisp, natural sound. |
| **Latency** | The delay (in milliseconds) between a sound happening and hearing it. Under 35 ms feels instant; over 150 ms starts feeling sluggish in conversations. |
| **Loopback** | Recording the sound that is currently *playing out* of your speakers (or out of one specific app) — useful for checking what Windows is actually sending to a speaker. |
| **Sidetone (Live mic monitoring)** | Hearing your own microphone through your headphones in real time, with almost no delay. |
| **Communications ducking** | The Windows setting that automatically lowers (or mutes) your music and videos whenever a call starts. Change it in **Settings → Communications activity**. |
| **Ghost device (Not present)** | A leftover entry Windows remembers for a USB headset or monitor you plugged in once and no longer own. Harmless, or removable with **Driver → Remove ghost** (as administrator). |
| **Spatial sound** | Virtual 3D surround sound for headphones or speakers (such as Windows Sonic, Dolby Atmos, or DTS:X). |
| **Channel balance** | Separate volume sliders for Left and Right (or surround speakers). If one ear sounds quieter than the other, check **Device Settings → Channel balance**. |
| **Hardware controls / Mic Boost / AGC** | Controls built directly into the audio hardware or driver: **Mic Boost** adds extra loudness to quiet analog mics; **AGC** (Automatic Gain Control) lets the driver auto-adjust mic volume up and down. |
