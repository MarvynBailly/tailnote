# Tailnote

Notes that sync between my Windows machines and my Android phone over my tailnet.

- `hub/`: the sync hub, a Python stdlib service that runs in WSL on the desktop and keeps the
  main copy of the notes (plain Markdown files in a git repo, so every version is kept).
- `windows/`: the Windows app (WPF, .NET 10, AvalonEdit).
- `android/`: the Android app (Kotlin, Jetpack Compose, Glance widget). Install through Obtainium
  from this repo's releases.
- `docs/SPEC.md`: the file format and the sync protocol. `docs/DESIGN.md`: the look and features.

## Hub

In WSL: `cd hub && bash install.sh`. It serves `http://<this machine's tailnet name>:8790`,
keeps the notes in `~/tailnote/notes`, and runs as the user service `tailnote-hub`
(`systemctl --user status tailnote-hub`). Tests: `python3 -m unittest -v test_hub.py`.

Import Google Keep from the WSL command line:
`python3 ~/.local/share/tailnote-hub/tailnote_hub.py import-keep takeout.zip`
(or from the Windows app: Import Google Keep…).

## Install

- **Android:** in Obtainium, add `https://github.com/MarvynBailly/tailnote`. Keep the Tailscale
  app connected and enter the hub URL in Settings on first run.
- **Windows:** download `tailnote-windows-X.Y.Z.zip` from the latest release, unzip it somewhere
  permanent (for example `%LOCALAPPDATA%\Programs\Tailnote`) and run `Tailnote.App.exe`. On first run
  it asks for the hub URL. It starts with Windows and lives in the tray. Self-contained: no .NET install needed.
  It updates itself: it checks this repo's latest release at start and every 12 hours, downloads a
  newer one in the background and shows "Restart to update" in the sidebar (Settings and the
  palette also have "Check for updates"). Notes and settings live in `%LOCALAPPDATA%\Tailnote`
  and are not touched. The folder must be writable, so not under Program Files.

## Release

`git tag vX.Y.Z && git push origin vX.Y.Z`. CI builds the signed APK (`tailnote-X.Y.Z.apk`) and the
Windows zip and publishes them as one release; installed Windows apps pick the zip up themselves. Tags must only go up: the Android version code comes
from the tag (0.1.0 -> 100, 1.4.2 -> 10402). The signing keystore is `android/keystore/release.jks`
(git-ignored) with its credentials in `android/keystore.properties`; repo secrets `KEYSTORE_BASE64`,
`KEYSTORE_PASSWORD`, `KEY_ALIAS`, `KEY_PASSWORD` hold the same.
