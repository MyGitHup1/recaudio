# SystemAudioRecorder

Windows 10/11 system audio recorder. C# / .NET 8 WPF / NAudio / WASAPI Loopback.

## No local development environment required
Upload the contents of this folder to a GitHub repository. The included workflow `.github/workflows/build.yml` automatically builds on pushes to `main` or `master`. You can also manually run it from **Actions → Build Windows EXE → Run workflow**.

When the run succeeds, open the workflow run and download the artifact named `SystemAudioRecorder-Windows-x64`. Extract the ZIP and run `SystemAudioRecorder.exe`.

## Local development (optional)
Requires .NET 8 SDK and Windows. Open `SystemAudioRecorder.sln` in Visual Studio 2022 or run `dotnet run`.

## Audio behavior
Captures the default Windows playback endpoint using WASAPI loopback. Writes WAV PCM 16-bit. The captured stream may already have undergone Windows audio-engine mixing, volume changes, or effects; PCM means the saved file is not further lossy-compressed, not that it is guaranteed bit-identical to the original application's pre-mix samples.
