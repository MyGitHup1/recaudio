# SystemAudioRecorder

Windows 10/11 系统音频录制工具，使用 C#、.NET 8 WPF 和 NAudio。

## 功能
- WASAPI Loopback 捕获默认播放设备的系统声音，不使用麦克风。
- 输出标准 WAV / PCM 16-bit。
- 自动跟随当前默认播放设备的采样率和声道数。
- 开始、暂停、继续、停止。
- 左右声道实时峰值电平显示。
- 录制前选择 WAV 保存位置。

## 不想安装开发环境？用 GitHub 云端编译
项目已包含 `.github/workflows/build-windows.yml`。GitHub Actions 会在 Windows 云端自动编译自包含的 Windows x64 程序。

1. 在 GitHub 网站登录或注册账号，创建一个空的 Public 或 Private repository。
2. 解压本项目 ZIP，将里面的所有文件和文件夹上传到仓库根目录，确保 `.github/workflows/build-windows.yml` 也上传了。
3. 打开仓库的 **Actions** 页面，选择 **Build Windows EXE**，点击 **Run workflow**。
4. 等待任务完成，进入成功的运行记录页面，在底部 **Artifacts** 下载 `SystemAudioRecorder-Windows-x64`。
5. 解压后运行 `SystemAudioRecorder.exe`。

整个编译过程在 GitHub 的 Windows 云端完成，你的电脑不需要安装 Visual Studio、.NET SDK 或其他开发工具。GitHub 账号及上传项目这一步仍需要你操作。

## 本地开发（可选）
需要 Windows 10/11、.NET 8 SDK。打开 `SystemAudioRecorder.sln` 后按 F5，或在项目目录运行 `dotnet restore` 和 `dotnet run`。

## 音质说明
本程序捕获的是 Windows 音频引擎提供给回环接口的播放流。输出文件使用 PCM 16-bit WAV，不做 MP3/AAC 有损编码。若 Windows 混音器、音效增强、音量或应用自身已改变声音，录制结果也会包含这些处理；因此“PCM 无损”表示保存阶段不再进行有损压缩，并不保证与应用最初输出的数字样本逐位相同。
