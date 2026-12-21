# SystemAudioRecorder

Windows 10/11 system playback audio recorder. Uses WASAPI Loopback and writes WAV/PCM 16-bit audio.

## Features
- Captures the default Windows playback device.
- Start recording immediately; no Save As dialog before recording.
- Records to `%LOCALAPPDATA%\\SystemAudioRecorder\\Temp` while in progress.
- After stopping, preview with the system's default WAV player, save to a chosen location, or delete.
- If the app is closed with an unsaved recording, it asks whether to save, discard, or cancel.
- Temporary WAV files older than 7 days are cleaned up on startup.

## Build without a local development environment
1. Upload the contents of this ZIP to the root of a GitHub repository (not the ZIP file itself).
2. Ensure `.github/workflows/build.yml` is present in the repository's default branch.
3. Open the repository's Actions tab and run **Build Windows EXE** (or push a commit to `main`/`master`).
4. Download the `SystemAudioRecorder-Windows-x64` artifact from the completed workflow run.

The artifact is a self-contained Windows x64 publish. This source package has not been compiled or tested on the user's machine; GitHub Actions performs the Windows build.
