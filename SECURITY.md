# Security

## Reporting a problem

Please report security problems privately through GitHub's
[private vulnerability reporting](../../security/advisories/new) for this repository rather than in a
public issue. Include the SanCorder version (Settings → About), what you did and what happened. You can
expect a first answer within a week.

Only the latest release gets security fixes.

## What SanCorder does and does not do

- It works offline: no account, no telemetry, no update check and no networking code.
- It runs as your Windows user and never asks for administrator rights. The installer writes to
  `%LOCALAPPDATA%\Programs\SanCorder`, the Start menu and your own part of the registry (`HKCU`).
- It captures only the window or display you chose, the apps whose sound you allow, your microphone and,
  if you turn it on, your webcam. Clips stay in `%LOCALAPPDATA%\SanCorder` until you export them.

## Hardening in place

| Area | Measure |
|---|---|
| Interface (WebView2) | Navigation is limited to `https://app.sancorder/`; frames, pop-ups and downloads are blocked |
| Native bridge | Messages are accepted only from the app's own origin; camera and microphone permissions only for it |
| Content-Security-Policy | Scripts only from the app folder; no inline scripts, `eval`, plugins, frames or form posts |
| Rendering | All text from window titles, app names and file names is inserted as text, never as HTML |
| File actions | The page can open folders in Explorer; it cannot run or open files by path |
| Export names | File names are sanitised (no paths, reserved device names or invalid characters) |
| FFmpeg calls | Arguments are passed as a list, never through a shell; every video option is scoped to the video stream |
| Library | An unreadable index no longer deletes drafts: the file is kept and the clips are recovered |
| Installer | Per-user, unpacked paths are checked to stay inside the install folder, uninstall removes only a real SanCorder folder |
| Build | FFmpeg is pinned by SHA-256; CI runs with read-only permissions except the release job; releases carry `SHA256SUMS.txt` |

## Known limits

- The installer is not code-signed, so Windows SmartScreen may warn the first time you run it. Compare
  the file's SHA-256 with `SHA256SUMS.txt` on the release page:
  `Get-FileHash .\SanCorder-Setup-x.y.z.exe -Algorithm SHA256`.
- Any program running as your user can already read your files, so SanCorder does not try to protect its
  drafts or settings from other local programs.
