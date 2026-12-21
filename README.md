# System Recorder

**A lightweight Windows desktop recorder for screen capture and system audio recording.**

**一款轻量级 Windows 桌面录制工具，支持屏幕录制与系统音频录制。**

---

## 🇨🇳 中文说明

### 项目介绍

System Recorder 是一款面向 Windows 用户的桌面录制工具，旨在提供简单、直观的屏幕和音频录制体验。

无需复杂配置，即可录制屏幕画面和电脑播放的声音。

### 功能特性

- **屏幕录制**
  - 支持整个屏幕录制。
  - 支持指定窗口录制。
  - 支持鼠标拖动框选区域录制。

- **帧率设置**
  - 支持手动选择录制帧率。
  - 根据硬件配置提供帧率建议。
  - 可根据实际设备性能选择合适的录制参数。

- **系统音频录制**
  - 支持录制电脑正在播放的声音。
  - 保留原始音频采集质量，避免不必要的音频处理。

- **麦克风录制**
  - 麦克风为可选功能。
  - 默认关闭，不会未经用户允许启动麦克风录音。

- **录制文件管理**
  - 录制过程中使用临时文件。
  - 录制结束后可预览录制内容。
  - 用户可以选择保存位置，也可以删除不需要的录制文件。

### 运行环境

- 操作系统：Windows 10 / Windows 11
- 架构：x64
- 需要支持的屏幕采集与音频设备。

### FFmpeg

本项目使用 FFmpeg 处理视频录制与编码。

普通用户无需单独下载或安装 FFmpeg。项目构建工作流会自动获取所需的 FFmpeg 文件，并将其包含在发布包中。

### 下载与使用

1. 前往本项目的 **Releases** 页面。
2. 下载最新版本的 Windows 发布包。
3. 解压文件。
4. 运行程序即可开始使用。

**注意：** 请勿在解压前直接运行压缩包内的程序。实际发布包中的文件结构以对应版本为准。

### 项目构建

本项目使用 GitHub Actions 自动构建。

当代码推送至仓库后，GitHub Actions 会执行项目构建流程，并生成可供下载的发布文件。

---

## 🇬🇧 English

### Introduction

System Recorder is a lightweight desktop recording application for Windows.

It provides a simple and intuitive way to capture your screen and system audio without complicated configuration.

### Features

- **Screen Recording**
  - Record the entire screen.
  - Record a selected application window.
  - Select a custom recording area by dragging the mouse.

- **Frame Rate Settings**
  - Manually select the recording frame rate.
  - Get frame rate recommendations based on hardware specifications.
  - Adjust recording settings according to your system performance.

- **System Audio Recording**
  - Capture audio played by your computer.
  - Preserve the captured audio quality without unnecessary audio processing.

- **Microphone Recording**
  - Microphone recording is optional.
  - Disabled by default.
  - The microphone will not be activated without user selection.

- **Recording Management**
  - Temporary files are used during recording.
  - Preview recordings after stopping.
  - Choose where to save recordings or delete unwanted files.

### System Requirements

- Operating System: Windows 10 / Windows 11
- Architecture: x64
- Compatible screen capture and audio devices.

### FFmpeg

This project uses FFmpeg for video capture processing and encoding.

Regular users do not need to download or install FFmpeg manually. The GitHub Actions workflow automatically retrieves the required FFmpeg files and includes them in the release package.

### Download and Usage

1. Visit the project's **Releases** page.
2. Download the latest Windows release package.
3. Extract the archive.
4. Run the application.

**Note:** Do not run the application directly from inside the compressed archive. The actual package structure may vary between releases.

### Build

This project uses GitHub Actions for automated builds.

When code is pushed to the repository, GitHub Actions runs the build workflow and generates downloadable release artifacts.

---

## License / 许可证

Please refer to the `LICENSE` file in this repository for licensing information.

本项目的许可信息请参阅仓库中的 `LICENSE` 文件。