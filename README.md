<p align="center">
  <img src="src/SanCorder/Assets/sancorder-256.png" width="88" alt="SanCorder logo">
</p>

<h1 align="center">SanCorder</h1>

<p align="center">
  Instant replay, screen recording and a real clip editor for Windows,<br>
  made to stay out of your game's way.
</p>

<p align="center">
  <a href="../../releases/latest"><b>Download for Windows</b></a>
</p>

![The SanCorder editor with a clip open: video with a webcam overlay, filmstrip timeline, one waveform lane per audio track and the audio panel](docs/screenshots/editor.png)

SanCorder keeps the last few minutes of your game in memory. When something good happens you press
`Alt` + `F10` and those minutes become a clip. Every app you hear is saved on its own audio track,
your webcam is saved as its own layer, and the editor lets you trim, crop, rebalance and export the
clip at the size you need, or ready for TikTok. Everything stays on your PC: there is no account, no cloud and no telemetry,
and the app makes no network connections.

The screenshots on this page use a made-up game ("Starfall") and a drawn stand-in for the webcam.

## Contents

- [Download and install](#download-and-install)
- [Instant replay](#instant-replay)
- [Choosing what to record](#choosing-what-to-record)
- [Quality](#quality)
- [Sound: one track per app](#sound-one-track-per-app)
- [Fine-tune and Auto](#fine-tune-and-auto)
- [The editor](#the-editor)
- [Editing sound inside a clip](#editing-sound-inside-a-clip)
- [Trimming](#trimming)
- [Cropping](#cropping)
- [Webcam overlay](#webcam-overlay)
- [Exporting](#exporting)
- [Gallery](#gallery)
- [Shortcuts and on-screen feedback](#shortcuts-and-on-screen-feedback)
- [Where things go](#where-things-go)
- [Privacy and security](#privacy-and-security)
- [Building from source](#building-from-source)
- [How it works](#how-it-works)
- [License](#license)

## Download and install

Get `SanCorder-Setup-x.y.z.exe` from [Releases](../../releases) and run it. It installs for your
Windows user only, so there is no administrator prompt. Running a newer installer updates the app and
keeps your clips and settings. Each release lists the SHA-256 of the installer in `SHA256SUMS.txt`.

**Needs:** Windows 10 (version 2004 or newer) or Windows 11, 64-bit, and the Microsoft Edge WebView2
Runtime (already part of Windows 11 and up-to-date Windows 10). A graphics card with a hardware video
encoder (Intel Quick Sync, NVIDIA NVENC or AMD AMF) is strongly recommended. Without one SanCorder falls
back to the CPU and tells you so.

The interface is available in English, Turkish and Spanish.

## Instant replay

![Instant replay settings: on/off switch, replay length from 15 seconds to 20 minutes with a memory estimate, the save shortcut and the six quality steps](docs/screenshots/replay-quality.png)

- **Length from 15 seconds to 20 minutes.** The replay is held in RAM, never written to disk until you
  save. SanCorder shows how much memory the chosen length takes at the current quality and marks
  lengths that would be too much for your PC in red.
- **Saves the moment you press the key.** The clip ends exactly when you press `Alt` + `F10`; the
  "Clip saved" notice and sound come right away, and the clip is ready in the gallery a second or two
  later. Press it again while one is still being written and you get a second clip.
- **Starts by itself.** SanCorder remembers the games and apps you pick and starts the replay as soon as
  one of them opens. When none of them is open, nothing is captured.
- **Turn it off when you don't need it** with `Alt` + `Shift` + `F10` or from the tray menu. The replay
  keeps capturing for as long as it is on, which costs some GPU time.

## Choosing what to record

![The source picker: a live preview of the game, the list of remembered games and apps with which one is recording now, and the options to add another app or record a whole screen](docs/screenshots/capture-source.png)

- **Games and apps.** Pick a window once and SanCorder remembers its app. Whichever remembered app is
  open gets recorded, and the list shows which one is being captured right now. Remove an app with ×.
- **A whole screen.** Choose a display instead, for desktop work or games that change windows.
- **Live preview** of exactly what will be captured, and a switch for recording the mouse cursor.
- **Recordings and screenshots.** Besides the replay you can make a normal recording (`Alt` + `F9` to
  start and stop) or a screenshot (`Alt` + `F1`), which can also be copied to the clipboard.

## Quality

Six steps cover most needs, from old laptops to high-refresh monitors:

| Step | Resolution | Frame rate |
|---|---|---|
| Potato | 480p | 30 |
| Light | 720p | 30 |
| Balanced | 1080p | 30 |
| Smooth | 1080p | 60 |
| High | native | 60 |
| Best | native | your monitor's refresh rate, no bitrate cap |

Under the steps SanCorder shows the resolution, frame rate, bitrate and encoder it will use. **Advanced**
opens the codec (H.264, HEVC or AV1, if your GPU supports it), encoder and rate-control settings, each
with a short explanation of what it changes.

## Sound: one track per app

![Audio settings: microphone device with a level meter, automatic enhancement with fine-tune, Test microphone, and a list of apps with a volume slider and on/off switch for each](docs/screenshots/audio-sources.png)

- **Every app on its own track.** The game, your voice chat and your music are captured separately
  with Windows' per-process audio capture, so in the clip you can turn the chat down without touching
  the game. Only apps that actually made sound during the clip get a track.
- **Leave apps out.** Switch off any app you never want in your clips (a music player, say). Each app's
  volume is remembered.
- **Microphone** on a track of its own, with a device picker and a live level meter.
  **Test microphone** records five seconds and plays them back through the filters so you can hear the
  result before recording anything.

## Fine-tune and Auto

![The fine-tune panel for the microphone: noise gate threshold, leveler target, compressor threshold, ratio, attack, release and makeup gain, and limiter ceiling](docs/screenshots/fine-tune.png)

Each track has an optional processing chain that you hear live while the clip plays, and that is
applied exactly the same way when you export:

| Stage | What it does | Settings |
|---|---|---|
| Noise gate | Silences the track between words, so fans and keyboards drop out | Threshold |
| Leveler | Evens out loud and quiet talking | Target level |
| Compressor | Tames peaks and gives the voice body | Threshold, ratio, attack, release, makeup gain |
| Limiter | Stops anything from clipping | Ceiling |

- **On for the microphone, off for apps.** Game and app sound goes out the way you heard it unless you
  turn fine-tune on for that track.
- **Auto listens to the clip.** Pressing **Auto** on a track measures how that track sounds in the clip
  you are watching (the room noise, how loud the talking or the game is, its peaks and dynamic range)
  and sets every stage to suit it. For the microphone this happens for each new clip by itself. When
  there is no clear talking, or the room is noisy, Auto does not add gain, so it never makes background
  noise louder.
- **Adjust by hand** with the sliders at any time. Changes made to an app's track are remembered for
  that app.

## The editor

Click a clip in the gallery to open it.

- **Player** with play/pause, ±5 second buttons, `Shift` + arrows for 5 s and `J` / `L` for 10 s.
- **True full screen**: the player fills the whole monitor, with its own seek bar (hover shows the time)
  and skip buttons that hide while you watch. `Esc` leaves full screen.
- **Filmstrip timeline** with the clip's frames, a playhead you can drag, and trim handles.
- **One waveform lane per audio track** under the filmstrip, labelled with the app's name.
- **Audio panel** on the right: a volume slider, mute and fine-tune for each track, and the camera
  options.

## Editing sound inside a clip

![Waveform lanes for the microphone, the game and a voice chat app. A stretch of the game track is selected and turned down to 40%, with Mute and Reset buttons in the bar below](docs/screenshots/audio-lanes.png)

Drag across any lane to select a stretch of that track. A bar opens under the timeline where you can:

- set the **volume in that range** from silent to 200%,
- **Mute** it in one click, for example to cut a sentence from the voice chat,
- **Reset** it, which puts edits inside the selection back to normal and keeps edits around it.

The edited level is drawn on the lane, so you can see at a glance which parts were changed.

## Trimming

![The filmstrip timeline with both trim handles pulled in, the playhead, and the trim range with Reset and Trim buttons](docs/screenshots/timeline.png)

Pull the handles at either end of the filmstrip to set where the clip starts and ends. The time readout
under it shows the start, the end and the new length, frame-accurate.

- The handles alone only change what gets exported; nothing is cut yet, so you can change your mind.
- **Trim** cuts the draft itself (video, every audio track and the webcam layer together) to free disk
  space. **Reset** brings the handles back to the full clip.

## Cropping

![The crop tool in the editor: a 9:16 frame placed over the planet with the rest of the picture dimmed, and the shapes Full, 9:16, 1:1, 4:5, 16:9 and Free with the size in pixels, Cancel and Apply](docs/screenshots/crop.png)

Press **Crop** under the video (or `C`) to choose which part of the picture to keep.

- **Shapes**: 9:16 for phones, 1:1, 4:5, 16:9, or **Free** for any size. **Full** removes the crop.
- **Drag the frame** to move it and its corners to resize it. The size in pixels is shown next to the shapes.
- **The webcam has its own place in a crop.** In an upright crop it starts at the top; drag it where you
  want it. Its place in the uncropped clip doesn't change.
- **Nothing is cut from the clip.** The crop is applied when you export and can be changed at any time.

## Webcam overlay

![The editor with the webcam picture over the game, and the Camera options: show camera, Rounded, Circle or Rectangle shape, and Mirror](docs/screenshots/webcam.png)

The webcam is recorded as its own layer next to the clip, never burned into the video. That means you
can decide later:

- **Show or hide** the camera for this clip,
- **move and resize** it by dragging it on the video,
- choose a **shape** (rounded, circle or rectangle) and **mirror** it,
- leave it out of a particular export with **Include the camera**.

![Camera settings in Capture: record the camera, device, camera quality, shape, mirror and a layout editor where the camera picture can be dragged and resized over the game](docs/screenshots/webcam-setup.png)

In **Capture** you choose the camera, its quality (720p or 1080p at 30 or 60 fps) and where new clips
should place it.

## Exporting

![The Export window: TikTok, Original, 10 MB, 25 MB, 50 MB, 100 MB or a custom size, the resulting resolution and frame rate, Include the camera, file name and the folder to save to](docs/screenshots/export.png)

- **TikTok** makes an upright 1080×1920 H.264 MP4 at up to 60 fps with 256 kbps audio. It uses the clip's
  9:16 crop, or the middle of the picture if there is none. A clip recorded below 60 fps keeps its own
  frame rate. TikTok doesn't publish a recommended bitrate, so SanCorder encodes for quality, up to 25 Mbps.
- **Original** keeps the clip's resolution and frame rate at full quality, with 256 kbps audio.
- **Export to a size**: pick 10, 25, 50 or 100 MB, or type any size. SanCorder works out the resolution,
  frame rate and bitrates that fit, shows them before you export, and encodes in two passes so the file
  lands just under the limit (handy for upload limits on chat apps). Sound gets a fair share of the
  size: 64 to 192 kbps depending on the target.
- Each track's volume, range edits and fine-tune are mixed in; the webcam layer is added if you want it.
- **File name and folder** can be changed for each export; the default folder is `Videos\SanCorder`.

Clips stay as editable drafts inside SanCorder until you export them. After an uncropped export the
gallery item becomes the exported file and the draft is removed, so a clip never takes up space twice.
A TikTok or cropped export leaves out part of the picture, so the draft stays in the gallery next to the
exported file until you delete it.

## Gallery

![The gallery: clips grouped by day with thumbnails, durations, the game's icon and the time, plus filters for all items, clips, recordings and screenshots](docs/screenshots/gallery.png)

- Clips, recordings and screenshots grouped by day, with filters for each kind. The grid uses the whole
  window: the wider it is, the more columns.
- **Right-click** a card to open, export, show it in Explorer, copy a screenshot, select or delete it.
- **Select** several items (or press `Delete` with a selection) to delete them together.
- **Deleting is safe for exports.** Removing an exported clip from the gallery only removes it from the
  list; the file stays in the folder you exported it to. Drafts are deleted and recordings go to the
  Recycle Bin.

## Shortcuts and on-screen feedback

![Settings: language, the four shortcuts with a warning that another app is already using one of them, the export and screenshot folders, and the clipboard option](docs/screenshots/settings-shortcuts.png)

| Action | Default keys |
|---|---|
| Save clip | `Alt` + `F10` |
| Start / stop recording | `Alt` + `F9` |
| Screenshot | `Alt` + `F1` |
| Turn instant replay on / off | `Alt` + `Shift` + `F10` |

- Click a shortcut to change it. If another program already owns that combination, SanCorder says so.
- The shortcuts also work in games that block ordinary Windows hotkeys while they are in front.

![Settings: on-screen notices, a sound when a clip is saved, the red dot in a corner of the game with a corner picker, and startup options](docs/screenshots/settings-onscreen.png)

- **On-screen notices** confirm a saved clip, a started or stopped recording, or a screenshot.
- **A short sound** plays when a clip is saved (and when a recording starts or stops).
- **A tiny red dot** in the corner of your choice shows while instant replay is on. It ignores the
  mouse, and like the notices it is excluded from capture, so it never shows up in your clips.
- **Startup**: start with Windows, start in the background, and keep running in the tray when the window
  is closed.

## Where things go

| What | Where |
|---|---|
| Exported videos | `Videos\SanCorder` (changeable) |
| Screenshots | `Pictures\SanCorder` (changeable) |
| Drafts | `%LOCALAPPDATA%\SanCorder\Library` |
| Settings | `%APPDATA%\SanCorder\settings.json` |
| Logs | `%LOCALAPPDATA%\SanCorder\Logs` |

Uninstalling (Windows Settings → Apps → SanCorder) keeps your exported videos and screenshots. It
asks before deleting drafts and settings.

## Privacy and security

- SanCorder works entirely offline. It has no account, sends no telemetry and contains no networking
  code. Capture, editing and export all happen on your PC.
- The interface runs in WebView2 locked to SanCorder's own bundled pages: it cannot navigate to a
  website, open pop-ups, frames or downloads, and only its own page may talk to the app. A
  Content-Security-Policy allows scripts from the app's folder only.
- The page can ask the app to open folders in Explorer, never to run or open a file by path.
- The installer is per-user (no administrator rights), checks every file it unpacks stays inside the
  install folder, and the uninstaller only removes a folder that really holds SanCorder.
- Builds pin FFmpeg by SHA-256, so a changed download stops the build instead of reaching the installer.

See [SECURITY.md](SECURITY.md) for how to report a problem.

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and PowerShell.

```powershell
.\build.ps1
```

That downloads FFmpeg into `_deps\` (first run only, verified against a pinned SHA-256), publishes the
app as a self-contained build and writes `Surumler\v<version>\SanCorder-Setup-<version>.exe`.

For day-to-day work:

```powershell
.\build.ps1 -DepsOnly
dotnet run --project src\SanCorder
```

The interface is plain HTML, CSS and JavaScript in `src/SanCorder/ui`. To work on it in a browser with
a fake backend, run `node tools/serve-ui.js` and open http://127.0.0.1:5317.

Pushing a tag such as `v0.2.4` makes GitHub Actions build the installer and attach it, with its
checksum, to a release.

## How it works

```
src/
  SanCorder/          the app (.NET 10, WinForms host)
    Capture/          screen, audio and webcam capture, replay ring buffer, recording
    Media/            export, trim, audio processing, Auto analysis
    Library/          drafts and exported files
    Shell/            window, tray icon, notifications, bridge to the interface
    ui/               the interface (WebView2)
  SanCorder.Setup/    installer and uninstaller (.NET Framework 4.8, built into Windows)
tools/                interface preview server, icon script
```

- Video comes from Windows.Graphics.Capture through FFmpeg's `gfxcapture` source and is encoded on the
  GPU into an MPEG-TS stream held in a RAM ring. Saving a clip copies the last N seconds out without
  re-encoding.
- Each app's sound is captured on its own with WASAPI process loopback; the microphone through WASAPI as
  well. Every source has its own ring, so tracks stay separate in the clip. Draft tracks are stored
  lossless (FLAC), so the export is the only lossy step.
- The interface is a web page in WebView2 that talks to the app over JSON messages. The audio chain is
  written once in C# and ported line for line to an AudioWorklet, so what you hear in the editor is what
  gets exported.
- Auto reads each track's level history (20 ms steps) to find its noise floor, typical level, peaks and
  dynamic range, and derives the gate, leveler, compressor and makeup settings from them.

## License

SanCorder is MIT licensed. The installer bundles FFmpeg (GPL v3) as a separate program; see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
