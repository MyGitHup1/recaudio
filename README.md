# System Recorder

**A lightweight Windows desktop recorder for screen capture and system audio recording.**

**一款轻量级 Windows 桌面录制工具，支持屏幕录制与系统音频录制。**

---

## 🇨🇳 中文说明

### 项目介绍

System Recorder 是一款面向 Windows 用户的桌面录制工具，旨在提供简单、直观的屏幕和音频录制体验。

无需复杂配置，即可录制屏幕画面、电脑播放的声音以及麦克风输入。免安装、零依赖，解压即用，启动迅速。

### 功能特性

- **屏幕录制**
  - 支持整个屏幕录制。
  - 支持指定窗口录制：开始录制时自动恢复并置前目标窗口，结束后自动恢复层级。
  - 支持鼠标拖动框选区域录制；框选后可在选区内拖动移动、用 8 个手柄调整大小，并实时显示尺寸。
  - 选区边框与录制浮标不会录进成品视频，录制结束后选区边框自动隐藏。

- **视频参数**
  - 帧率：提供「自动推荐」（根据显示器刷新率与是否具备 NVIDIA 编码器推荐）以及 30 / 60 / 120 / 144 / 165 FPS 手动选择，均按所选值实际录制。
  - 视频编码：自动（优先 NVENC）、H.264 / NVENC、H.265 / NVENC、H.264 / CPU。无 NVIDIA 显卡时可选择 CPU 编码。
  - 画质：高 / 标准 / 省空间三档。

- **音频录制**
  - 系统音频：录制电脑正在播放的声音，保留原始采集质量。
  - 麦克风：可选功能，默认关闭，不会未经允许启动麦克风录音；支持枚举/刷新输入设备与格式兼容降级，单个麦克风失败不影响系统声音与屏幕录制。
  - 系统声音与麦克风可同时录制并自动混音。

- **快捷操作**
  - 全局快捷键 **F9**：开始 / 停止录制，无需切回本窗口。
  - 录制状态浮标：主窗口不在前台时，屏幕左上角显示「录制中」提示与计时。

- **可靠性**
  - 监控 FFmpeg 进程，异常退出时给出明确原因并保留临时文件与日志便于排查。
  - 录制过程中使用临时文件，结束后可预览录制内容。
  - 用户可以选择保存位置，也可以删除不需要的录制文件。

### 运行环境

- 操作系统：Windows 10 / Windows 11
- 架构：x64
- 需要支持的屏幕采集与音频设备。
- 使用 NVENC 硬件编码需要支持 NVENC 的 NVIDIA 显卡；无此显卡时可选择 CPU 编码。

### FFmpeg

本项目使用 FFmpeg 处理视频录制与编码，采用仅包含所需模块的精简定制版（n7.1.1，GPLv3）。

普通用户无需单独下载或安装 FFmpeg，精简 `ffmpeg.exe` 已随仓库与发布包提供，并与程序放在同一目录。许可说明见 `THIRD-PARTY-NOTICES.md`。

### 下载与使用

1. 前往本项目的 **Releases** 页面。
2. 下载最新版本的 Windows 发布包（zip）。
3. **将压缩包完整解压到同一个文件夹**，再双击文件夹中的 `SystemAudioRecorder.exe` 运行。
4. 注意：本程序为免安装的多文件自包含版本，请勿只单独拷出 `SystemAudioRecorder.exe` 运行，否则会因缺少同目录下的 DLL 与 `ffmpeg.exe` 而无法启动。

### 项目构建

本项目使用 GitHub Actions 自动构建：推送至 `main` / `master` 分支后自动编译并发布到 Releases。

构建为自包含 Windows x64 多文件发布，预编译的精简 `ffmpeg.exe` 随仓库提供，无需在 CI 上重新编译 FFmpeg，因此构建速度较快。

---

## 🇬🇧 English

### Introduction

System Recorder is a lightweight desktop recording application for Windows.

It provides a simple and intuitive way to capture your screen, system audio, and microphone input — no installation, no external dependencies, extract and run, with fast startup.

### Features

- **Screen Recording**
  - Record the entire screen.
  - Record a selected application window: automatically restored and brought to the front when recording starts, and its window state restored afterwards.
  - Select a custom recording area by dragging the mouse; after selection, drag inside to move it or use 8 handles to resize it, with a live size display.
  - The selection border and recording indicator are never captured into the output video, and the border hides automatically when recording ends.

- **Video Settings**
  - Frame rate: "Auto" recommendation (based on display refresh rate and NVIDIA encoder availability) plus manual 30 / 60 / 120 / 144 / 165 FPS, all applied as selected.
  - Video codec: Auto (prefers NVENC), H.264 / NVENC, H.265 / NVENC, H.264 / CPU. CPU encoding is available without an NVIDIA GPU.
  - Quality: High / Standard / Space-saving.

- **Audio Recording**
  - System audio: capture audio played by your computer, preserving original capture quality.
  - Microphone: optional and disabled by default — never activated without your selection; supports device enumeration/refresh and format fallback, and a microphone failure does not affect system audio or screen recording.
  - System audio and microphone can be recorded together and mixed automatically.

- **Shortcuts**
  - Global hotkey **F9**: start / stop recording without switching back to this window.
  - Recording indicator: when the main window is not in the foreground, a "Recording" badge with elapsed time shows in the top-left corner of the screen.

- **Reliability**
  - Monitors the FFmpeg process; on unexpected exit it reports a clear reason and preserves temporary files and logs for troubleshooting.
  - Uses temporary files during recording; preview the result after stopping.
  - Choose where to save recordings or delete unwanted ones.

### System Requirements

- Operating System: Windows 10 / Windows 11
- Architecture: x64
- Compatible screen capture and audio devices.
- NVENC hardware encoding requires an NVIDIA GPU with NVENC support; otherwise CPU encoding can be selected.

### FFmpeg

This project uses a minimal custom build of FFmpeg (n7.1.1, GPLv3) containing only the modules it needs.

Regular users do not need to download or install FFmpeg separately — the minimal `ffmpeg.exe` is shipped in the repository and release package beside the application. See `THIRD-PARTY-NOTICES.md` for licensing details.

### Download and Usage

1. Visit the project's **Releases** page.
2. Download the latest Windows release package (zip).
3. **Extract the entire archive into a single folder**, then run `SystemAudioRecorder.exe` from that folder.
4. Note: this is a portable, self-contained multi-file build. Do not copy out `SystemAudioRecorder.exe` alone — it will fail to start without the accompanying DLLs and `ffmpeg.exe` in the same directory.

### Build

This project uses GitHub Actions for automated builds: pushing to `main` / `master` automatically builds and publishes to Releases.

The build produces a self-contained Windows x64 multi-file layout, with the prebuilt minimal `ffmpeg.exe` shipped in the repository, so FFmpeg does not need to be recompiled in CI.

---

## License / 许可证

This project is licensed under the MIT License — see the `LICENSE` file.

For third-party components bundled in the release (FFmpeg under GPLv3, NAudio under MIT), see `THIRD-PARTY-NOTICES.md`.

本项目采用 MIT 许可证，详见 `LICENSE` 文件。

发布包中包含的第三方组件（FFmpeg 为 GPLv3，NAudio 为 MIT）许可说明，请参阅 `THIRD-PARTY-NOTICES.md`。
