using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SystemAudioRecorder;

public partial class MainWindow : Window
{
    private WasapiLoopbackCapture? systemCapture;
    private WaveFileWriter? systemWriter;
    private WaveInEvent? micCapture;
    private WaveFileWriter? micWriter;
    private readonly List<MicDeviceItem> micDevices = new();
    private Process? ffmpeg;
    private readonly StringBuilder ffmpegErrorLog = new();
    private readonly object ffmpegLogLock = new();
    private string? ffmpegLogPath;
    private TaskCompletionSource? ffmpegExitSignal;
    private bool ffmpegExpectedExit;
    private int stopping; // 0=空闲, 1=停止流程进行中（Interlocked 原子访问）
    private readonly DispatcherTimer timer;
    private readonly Stopwatch clock = new();
    private string? tempVideo, tempSystemAudio, tempMicAudio, tempFinal;
    private bool recording, closingAfterStop;
    private int regionX, regionY, regionW, regionH;
    private int audioWriteErrorReported; // 0=未上报, 1=本次录制已上报音频写入错误（避免刷屏）
    private RegionOverlay? regionOverlay;
    private RecordingIndicator? recordingIndicator;
    private static string TempDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemAudioRecorder", "Temp");
    private static string FfmpegPath => Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");

    public MainWindow()
    {
        InitializeComponent(); Directory.CreateDirectory(TempDir); CleanupOldFiles(); RefreshWindows();
        RefreshMicrophoneDevices();
        UpdateScreenOptionState();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => { string s = clock.Elapsed.ToString(@"hh\:mm\:ss"); DurationText.Text = s; recordingIndicator?.SetElapsed(s); }; timer.Start();
        WindowRadio.Checked += (_, _) => { WindowCombo.IsEnabled = true; HideRegionOverlay(); };
        FullScreenRadio.Checked += (_, _) => { WindowCombo.IsEnabled = false; HideRegionOverlay(); };
        RegionRadio.Checked += (_, _) => { WindowCombo.IsEnabled = false; ShowRegionOverlay(); };
    }

    // 全局热键 F9：无论焦点在哪个程序，一键切换开始/停止录制
    private const int HotKeyId = 9001;
    private const int WmHotKey = 0x0312;
    private const uint VkF9 = 0x78;
    private HwndSource? hwndSource;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwndSource = (HwndSource?)PresentationSource.FromVisual(this);
        if (hwndSource == null) return;
        hwndSource.AddHook(HwndHook);
        // 第二个参数 0 = 无修饰键（MOD_NONE）；注册失败通常是被其它程序占用
        if (!RegisterHotKey(hwndSource.Handle, HotKeyId, 0, VkF9))
            Dispatcher.BeginInvoke(() => MessageBox.Show(this, "全局快捷键 F9 注册失败，可能被其它程序占用。仍可点击按钮录制。", "快捷键", MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // WM_HOTKEY 在 UI 线程的消息循环里触发，可直接操作控件
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            handled = true;
            ToggleRecording();
        }
        return IntPtr.Zero;
    }

    private void ToggleRecording()
    {
        // 复用按钮的禁用状态与 StopCaptureAsync 的重入保护
        if (recording) _ = StopCaptureAsync(true);
        else if (StartButton.IsEnabled) StartButton_Click(this, new RoutedEventArgs());
    }

    protected override void OnClosed(EventArgs e)
    {
        if (hwndSource != null)
        {
            UnregisterHotKey(hwndSource.Handle, HotKeyId);
            hwndSource.RemoveHook(HwndHook);
            hwndSource = null;
        }
        base.OnClosed(e);
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [StructLayout(LayoutKind.Sequential)] private struct WinRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hWnd, out WinRect lpRect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    private const int SW_RESTORE = 9;
    private const int HWND_TOPMOST = -1;
    private const int HWND_NOTOPMOST = -2;
    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
    private IntPtr pinnedWindow = IntPtr.Zero; // 录制期间临时置顶的目标窗口，结束后恢复

    private void ScreenCheck_Changed(object sender, RoutedEventArgs e)
    {
        // 初始化期间 ScreenCheck 的 IsChecked 赋值会触发本事件，此时其它控件尚未创建，
        // 必须整体跳过，否则访问 RegionRadio 会空引用导致启动崩溃。
        if (!IsInitialized) return;
        UpdateScreenOptionState();
        // 取消录屏时边框没有意义，隐藏；重新勾选且处于框选模式时恢复
        if (ScreenCheck.IsChecked == true) ShowRegionOverlay();
        else HideRegionOverlay();
    }

    private void UpdateScreenOptionState()
    {
        bool enabled = ScreenCheck.IsChecked == true && !recording;
        ScreenOptions.IsEnabled = enabled;
        VideoOptions.IsEnabled = enabled;
    }

    private static void CleanupOldFiles()
    {
        try { foreach (var f in Directory.EnumerateFiles(TempDir)) if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) try { File.Delete(f); } catch { } } catch { }
    }

    private void RefreshWindows()
    {
        // 过滤掉托盘小窗（如 FlClash 144x19）、不可见窗口和极小窗口，
        // 否则 NVENC 会因尺寸低于最小要求报 -22；同时减少无意义的候选。
        var list = new List<WindowItem>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var h = p.MainWindowHandle;
                string title = p.MainWindowTitle;
                if (h == IntPtr.Zero || string.IsNullOrWhiteSpace(title)) continue;
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                if (!GetWindowRect(h, out var r)) continue;
                if (r.Right - r.Left < 200 || r.Bottom - r.Top < 150) continue;
                list.Add(new WindowItem(h, title));
            }
            catch { }
        }
        WindowCombo.ItemsSource = list.OrderBy(x => x.Title).ToList();
        if (list.Count > 0) WindowCombo.SelectedIndex = 0;
    }
    private sealed record WindowItem(IntPtr Handle, string Title) { public override string ToString() => Title; }

    // 取窗口当前屏幕矩形，裁剪到虚拟屏幕并保证宽高为偶数（yuv420p / NVENC 要求）。
    // 用坐标 + desktop 采集替代 -i title="..."，同时避开中文标题编码 bug 与 GDI 抓不到硬件加速窗口的白屏问题。
    private bool TryGetWindowCaptureRect(IntPtr handle, out int x, out int y, out int w, out int h)
    {
        x = y = w = h = 0;
        if (!GetWindowRect(handle, out var r)) return false;
        int vx = (int)SystemParameters.VirtualScreenLeft;
        int vy = (int)SystemParameters.VirtualScreenTop;
        int vr = vx + (int)SystemParameters.VirtualScreenWidth;
        int vb = vy + (int)SystemParameters.VirtualScreenHeight;
        int left = Math.Max(r.Left, vx);
        int top = Math.Max(r.Top, vy);
        int right = Math.Min(r.Right, vr);
        int bottom = Math.Min(r.Bottom, vb);
        w = (right - left) & ~1; // 向下取偶数
        h = (bottom - top) & ~1;
        x = left; y = top;
        return w >= 200 && h >= 150;
    }

    // 录制「指定窗口」前，把目标窗口恢复、置前并临时置顶，保证它完整露在最上层、不被遮挡。
    // 否则 desktop 区域采集拿到的是覆盖在该区域的其它窗口（或最小化后的无效矩形）。
    private void BringWindowToFrontForCapture(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;
        if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
        // 绕过 Windows 前台锁：临时把本线程附加到当前前台线程再置前
        IntPtr fg = GetForegroundWindow();
        uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        uint curTid = GetCurrentThreadId();
        bool attached = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
        try { SetForegroundWindow(handle); }
        finally { if (attached) AttachThreadInput(curTid, fgTid, false); }
        // 置顶确保录制期间不会被其它窗口弹出遮挡；结束后由 ReleasePinnedWindow 恢复
        SetWindowPos(handle, new IntPtr(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        pinnedWindow = handle;
    }

    private void ReleasePinnedWindow()
    {
        if (pinnedWindow == IntPtr.Zero) return;
        SetWindowPos(pinnedWindow, new IntPtr(HWND_NOTOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
        pinnedWindow = IntPtr.Zero;
    }

    private void SelectRegionButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new RegionPicker();
        if (picker.ShowDialog() == true) { regionX = picker.LeftPx; regionY = picker.TopPx; regionW = picker.WidthPx; regionH = picker.HeightPx; RegionText.Text = $"区域：X={regionX}, Y={regionY}, {regionW} × {regionH}"; RegionRadio.IsChecked = true; ShowRegionOverlay(); }
    }

    // 选区确定后显示常驻边框：选区未取消、以及录制期间都保持可见。
    // regionX/Y/W/H 是物理像素，WPF 窗口用 DIP，需按当前显示器 DPI 换算回去。
    private void ShowRegionOverlay()
    {
        if (!IsInitialized || RegionRadio == null || RegionRadio.IsChecked != true || regionW <= 0 || regionH <= 0) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        double x = regionX / scale, y = regionY / scale, w = regionW / scale, h = regionH / scale;
        if (regionOverlay == null)
        {
            regionOverlay = new RegionOverlay();
            regionOverlay.MinWidthDip = 200 / scale;
            regionOverlay.MinHeightDip = 150 / scale;
            regionOverlay.RectChanged = (nx, ny, nw, nh) =>
            {
                regionX = (int)Math.Round(nx * scale);
                regionY = (int)Math.Round(ny * scale);
                regionW = (int)Math.Round(nw * scale);
                regionH = (int)Math.Round(nh * scale);
                RegionText.Text = $"区域：X={regionX}, Y={regionY}, {regionW} × {regionH}";
            };
            regionOverlay.Show();
        }
        regionOverlay.Place(x, y, w, h);
        // 录制期间锁定拖动，选区调整阶段保持可交互
        regionOverlay.SetInteractive(!recording);
    }

    private void HideRegionOverlay()
    {
        regionOverlay?.Close();
        regionOverlay = null;
    }

    // 录制中浮标：主窗口不在前台时（F9 全局触发）也能看到录制状态与计时
    private void ShowRecordingIndicator()
    {
        if (recordingIndicator == null)
        {
            recordingIndicator = new RecordingIndicator();
            recordingIndicator.Show();
        }
        recordingIndicator.SetElapsed(clock.Elapsed.ToString(@"hh\:mm\:ss"));
    }

    private void HideRecordingIndicator()
    {
        recordingIndicator?.Close();
        recordingIndicator = null;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (recording) return;

        bool captureScreen = ScreenCheck.IsChecked == true;
        bool captureSystem = SystemAudioCheck.IsChecked == true;
        bool captureMic = MicrophoneCheck.IsChecked == true;

        if (!captureScreen && !captureSystem && !captureMic)
        {
            MessageBox.Show(this, "请至少选择一种录制来源：屏幕、系统声音或麦克风。", "没有选择录制来源", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Screen capture needs FFmpeg. Audio-only system or microphone capture does not.
        // FFmpeg is also needed when both audio sources must be mixed into one WAV file.
        if ((captureScreen || (captureSystem && captureMic)) && !File.Exists(FfmpegPath))
        {
            MessageBox.Show(this, $"找不到 FFmpeg：\\n{FfmpegPath}\\n\\n请重新下载完整的 Windows 发布压缩包，并将程序与 ffmpeg.exe 放在同一目录。", "缺少编码组件", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (captureScreen && RegionRadio.IsChecked == true && (regionW <= 0 || regionH <= 0))
        {
            MessageBox.Show(this, "请先点击“选择区域”。");
            return;
        }
        if (captureScreen && WindowRadio.IsChecked == true && WindowCombo.SelectedItem is not WindowItem)
        {
            MessageBox.Show(this, "请先选择要录制的窗口。");
            return;
        }

        try
        {
            Interlocked.Exchange(ref audioWriteErrorReported, 0);
            string id = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N");
            tempVideo = captureScreen ? Path.Combine(TempDir, $"{id}_video.mp4") : null;
            tempSystemAudio = captureSystem ? Path.Combine(TempDir, $"{id}_system.wav") : null;
            tempMicAudio = captureMic ? Path.Combine(TempDir, $"{id}_mic.wav") : null;
            tempFinal = Path.Combine(TempDir, id + (captureScreen ? ".mp4" : ".wav"));

            if (captureScreen)
            {
                // 指定窗口：先恢复/置前/置顶，再取矩形，避免最小化报错或被其它窗口遮挡录成别的内容
                if (WindowRadio.IsChecked == true && WindowCombo.SelectedItem is WindowItem target)
                {
                    BringWindowToFrontForCapture(target.Handle);
                    await Task.Delay(200); // 给 DWM 一点时间完成置前与重绘
                }
                int fps = SelectedFps();
                string codec = ((ComboBoxItem)CodecCombo.SelectedItem!).Tag!.ToString()!;
                string quality = SelectedInt(QualityCombo, 23).ToString();
                var args = BuildFfmpegArgs(fps, codec, quality);
                lock (ffmpegLogLock) ffmpegErrorLog.Clear();
                ffmpegExpectedExit = false;
                ffmpegLogPath = Path.Combine(TempDir, $"{id}_ffmpeg.log");
                ffmpeg = new Process
                {
                    StartInfo = new ProcessStartInfo(FfmpegPath, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardInput = true
                    },
                    EnableRaisingEvents = true
                };
                ffmpeg.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is null) return;
                    lock (ffmpegLogLock) ffmpegErrorLog.AppendLine(e.Data);
                    try { File.AppendAllText(ffmpegLogPath!, e.Data + Environment.NewLine); } catch { }
                };
                ffmpegExitSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ffmpeg.Exited += (_, _) =>
                {
                    ffmpegExitSignal?.TrySetResult();
                    if (!ffmpegExpectedExit) OnFfmpegUnexpectedExit();
                };
                ffmpeg.Start();
                ffmpeg.BeginErrorReadLine();
            }

            // Audio capture is independent from screen capture. No FFmpeg video process is
            // created for audio-only sessions.
            if (captureSystem) StartSystemAudio();
            // Microphone capture is opt-in only. A microphone failure must not abort
            // screen or system-audio recording, so it is handled independently.
            bool micActive = false;
            if (captureMic) micActive = TryStartMicrophone();
            captureMic = micActive;

            recording = true;
            clock.Restart();
            ShowRecordingIndicator();
            ShowRegionOverlay(); // 确保每次录制期间（含再次录制同一区域）边框都在
            StartButton.Content = "● 录制中";
            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            ScreenCheck.IsEnabled = false;
            MicOptions.IsEnabled = false;
            RefreshMicButton.IsEnabled = false;
            UpdateScreenOptionState();
            StatusText.Text = "录制中";
            StatusDetail.Text = captureScreen
                ? $"{SelectedFps()} FPS · 屏幕录制 · 系统声音 {(captureSystem ? "开启" : "关闭")} · 麦克风 {(captureMic ? "开启" : "关闭")}"
                : $"独立音频录制 · 系统声音 {(captureSystem ? "开启" : "关闭")} · 麦克风 {(captureMic ? "开启" : "关闭")}";
            PerformanceText.Text = captureScreen
                ? "正在采集画面与所选音频来源。停止后自动合成 MP4。"
                : "正在独立采集音频，不会启动屏幕录制。停止后生成 WAV 音频文件。";
            FileText.Text = "正在写入临时文件，不需要选择保存位置。";
        }
        catch (Exception ex)
        {
            await StopCaptureAsync(false);
            MessageBox.Show(this, "无法开始录制：\\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string BuildFfmpegArgs(int fps, string codec, string quality)
    {
        var a = new StringBuilder("-hide_banner -y ");
        if (WindowRadio.IsChecked == true)
        {
            var w = (WindowItem)WindowCombo.SelectedItem!;
            if (!TryGetWindowCaptureRect(w.Handle, out int wx, out int wy, out int ww, out int wh))
                throw new InvalidOperationException("目标窗口尺寸过小或已最小化，无法录制。请恢复窗口后重试，或改用「整个屏幕 / 框选区域」。");
            // 用 desktop 区域采集：能抓到 GPU 加速窗口（抖音/QQ 等），且不受中文标题编码影响。
            // 代价是需保持目标窗口在前台、不被遮挡；被遮挡或被其它窗口覆盖时会录到遮挡内容。
            a.Append($"-f gdigrab -framerate {fps} -draw_mouse 1 -offset_x {wx} -offset_y {wy} -video_size {ww}x{wh} -i desktop ");
        }
        else if (RegionRadio.IsChecked == true)
            a.Append($"-f gdigrab -framerate {fps} -draw_mouse 1 -offset_x {regionX} -offset_y {regionY} -video_size {regionW}x{regionH} -i desktop ");
        else a.Append($"-f gdigrab -framerate {fps} -draw_mouse 1 -i desktop ");
        string selectedCodec = codec == "auto" ? (HasNvidiaEncoder() ? "h264_nvenc" : "libx264") : codec;
        string q = selectedCodec == "libx264" ? "-preset veryfast -crf " + quality : "-preset p4 -cq " + quality;
        a.Append($"-an -c:v {selectedCodec} {q} -pix_fmt yuv420p -r {fps} \"{tempVideo}\"");
        return a.ToString();
    }
    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static int SelectedInt(ComboBox c, int fallback) => int.TryParse(((ComboBoxItem)c.SelectedItem!)?.Tag?.ToString(), out int v) ? v : fallback;
    private int SelectedFps()
    {
        string? tag = ((ComboBoxItem)FpsCombo.SelectedItem!)?.Tag?.ToString();
        if (int.TryParse(tag, out int fps)) return fps;
        int hz = GetDisplayRefreshRate();
        if (hz >= 165 && HasNvidiaEncoder()) return 144;
        if (hz >= 120 && HasNvidiaEncoder()) return 120;
        if (hz >= 60) return 60;
        return 30;
    }
    private static bool HasNvidiaEncoder()
    {
        try { using var p = Process.Start(new ProcessStartInfo("nvidia-smi", "-L") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }); p!.WaitForExit(1500); return p.ExitCode == 0 && p.StandardOutput.ReadToEnd().Contains("NVIDIA", StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
        public short dmOrientation, dmPaperSize, dmPaperLength, dmPaperWidth, dmScale, dmCopies, dmDefaultSource, dmPrintQuality, dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DevMode devMode);
    private static int GetDisplayRefreshRate()
    {
        var dm = new DevMode { dmDeviceName = new string(' ', 32), dmFormName = new string(' ', 32), dmSize = (short)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : 60;
    }

    private async void OnFfmpegUnexpectedExit()
    {
        // FFmpeg 的 Exited 事件在非 UI 线程触发，先切回 UI 线程再操作控件
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnFfmpegUnexpectedExit); return; }

        // 正常停止会先把 ffmpegExpectedExit 置 true，据此区分正常/异常退出，避免误报
        if (ffmpegExpectedExit || stopping != 0) return;
        if (Interlocked.Exchange(ref stopping, 1) != 0) return;

        int exitCode = -1;
        try { if (ffmpeg != null && ffmpeg.HasExited) exitCode = ffmpeg.ExitCode; } catch { }
        string reason = ExtractFfmpegErrorReason();

        try
        {
            // 释放采集进程，但保留临时文件（不合成、不删除）
            await StopCaptureAsync(keep: false, preserveTempFiles: true, fromCrash: true);

            StatusText.Text = "录制失败";
            StatusDetail.Text = $"FFmpeg 意外退出（代码 {exitCode}）";
            PerformanceText.Text = "编码进程中断，录制已停止。";
            FileText.Text = "已保留临时文件与日志：" + (ffmpegLogPath ?? "无日志文件");

            string message = "录制过程中 FFmpeg 意外退出，录制已停止。\n\n" +
                (string.IsNullOrWhiteSpace(reason) ? $"退出代码：{exitCode}" : reason) +
                "\n\n已产生的临时文件与日志已保留，未删除。";
            try { MessageBox.Show(this, message, "录制中断", MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
        }
        finally
        {
            Interlocked.Exchange(ref stopping, 0);
        }
    }

    private string ExtractFfmpegErrorReason()
    {
        string log;
        lock (ffmpegLogLock) log = ffmpegErrorLog.ToString();
        if (string.IsNullOrWhiteSpace(log)) return string.Empty;

        // FFmpeg 的致命错误通常在末尾，抓取包含 error 关键字的最后若干行
        var lines = log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var errors = lines.Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                                      l.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                                      l.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
                                      l.Contains("cannot", StringComparison.OrdinalIgnoreCase)).ToList();
        IEnumerable<string> source = errors.Count > 0 ? errors : lines;
        var tail = source.TakeLast(5);
        return string.Join("\n", tail);
    }

    // 音频写入失败（磁盘满/设备流异常等）不能静默吞掉：记录到日志，切回 UI 线程提示并中止继续刷屏
    private void ReportAudioWriteError(string source, Exception ex)
    {
        if (Interlocked.Exchange(ref audioWriteErrorReported, 1) != 0) return; // 本次录制只提示一次
        string logPath = Path.Combine(TempDir, "audio-write.log");
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + $" [{source}] 音频写入失败：{ex}";
        try { File.AppendAllText(logPath, line + Environment.NewLine); } catch { }
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                StatusDetail.Text = $"{source}写入失败，该路音频可能不完整：{ex.Message}";
                MessageBox.Show(this, $"{source}写入失败：{ex.Message}\n\n详情已写入：{logPath}\n本次录制该路音频可能不完整。",
                    "音频写入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            });
        }
        catch { }
    }

    private void StartSystemAudio()
    {
        systemCapture = new WasapiLoopbackCapture(); systemWriter = new WaveFileWriter(tempSystemAudio!, systemCapture.WaveFormat);
        systemCapture.DataAvailable += (_, e) =>
        {
            try { systemWriter?.Write(e.Buffer, 0, e.BytesRecorded); }
            catch (Exception ex) { ReportAudioWriteError("系统声音", ex); }
        };
        systemCapture.StartRecording();
    }
    private sealed record MicDeviceItem(int Number, string Name)
    {
        public override string ToString() => Name;
    }

    // 归一化设备名用于匹配：忽略大小写、空白与常见标点差异
    private static string NormalizeDeviceName(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (!char.IsWhiteSpace(c) && !char.IsPunctuation(c) && !char.IsSymbol(c))
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private void RefreshMicrophoneDevices()
    {
        micDevices.Clear();
        try
        {
            int count = WaveInEvent.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                var caps = WaveInEvent.GetCapabilities(i);
                micDevices.Add(new MicDeviceItem(i, string.IsNullOrWhiteSpace(caps.ProductName) ? $"麦克风 {i}" : caps.ProductName));
            }
        }
        catch (Exception ex)
        {
            MicHint.Text = "无法枚举麦克风设备：" + ex.Message;
        }

        MicCombo.ItemsSource = null;
        MicCombo.ItemsSource = micDevices;

        // 默认选择 Windows 默认输入设备：Multimedia 对应系统「默认输入设备」，
        // 比 Communications（默认通信设备）更贴近用户预期；名称匹配可能不精确，仅作尽力匹配。
        int defaultIndex = -1;
        string? defaultName = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            defaultName = endpoint?.FriendlyName;
            endpoint?.Dispose();
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(defaultName))
        {
            string norm = NormalizeDeviceName(defaultName);
            // 先精确匹配，再退化为包含匹配
            defaultIndex = micDevices.FindIndex(d => NormalizeDeviceName(d.Name) == norm);
            if (defaultIndex < 0)
                defaultIndex = micDevices.FindIndex(d => NormalizeDeviceName(d.Name).Contains(norm) ||
                                                         norm.Contains(NormalizeDeviceName(d.Name)));
        }

        if (micDevices.Count > 0)
        {
            MicCombo.SelectedIndex = defaultIndex >= 0 ? defaultIndex : 0;
            if (defaultIndex < 0 && !string.IsNullOrWhiteSpace(defaultName))
                MicHint.Text = $"未能自动匹配默认设备「{defaultName}」，已选第一个，请手动确认输入设备。";
        }
        else
            MicHint.Text = "未检测到可用的麦克风输入设备。";
    }

    private void RefreshMicButton_Click(object sender, RoutedEventArgs e) => RefreshMicrophoneDevices();

    private void MicrophoneCheck_Changed(object sender, RoutedEventArgs e)
    {
        bool on = MicrophoneCheck.IsChecked == true && !recording;
        MicOptions.IsEnabled = on;
    }

    private bool TryStartMicrophone()
    {
        if (MicCombo.SelectedItem is not MicDeviceItem device)
        {
            MessageBox.Show(this, "请先选择麦克风输入设备，或点击“刷新”重新枚举设备。", "麦克风不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        // 不假定所有麦克风都支持 48kHz 双声道：按优先级尝试多种常见格式，
        // 用驱动是否接受来决定，失败则自动降级（需求 6、7）
        var candidates = new[]
        {
            new WaveFormat(48000, 16, 2),
            new WaveFormat(44100, 16, 2),
            new WaveFormat(48000, 16, 1),
            new WaveFormat(44100, 16, 1),
            new WaveFormat(16000, 16, 1),
            new WaveFormat(8000, 16, 1)
        };

        Exception? lastError = null;
        foreach (var fmt in candidates)
        {
            WaveInEvent? capture = null;
            WaveFileWriter? writer = null;
            try
            {
                capture = new WaveInEvent { DeviceNumber = device.Number, BufferMilliseconds = 100, WaveFormat = fmt };
                writer = new WaveFileWriter(tempMicAudio!, fmt);
                capture.DataAvailable += (_, e) =>
                {
                    try { writer.Write(e.Buffer, 0, e.BytesRecorded); }
                    catch (Exception ex) { ReportAudioWriteError("麦克风", ex); }
                };
                capture.RecordingStopped += (_, e) =>
                {
                    if (e.Exception != null)
                        Dispatcher.BeginInvoke(() => MicHint.Text = "麦克风采集中断：" + e.Exception.Message);
                };
                capture.StartRecording(); // 真正打开设备，格式不支持会在此抛异常

                micCapture = capture;
                micWriter = writer;
                MicHint.Text = $"麦克风：{device.Name} · {fmt.SampleRate} Hz / {fmt.Channels} 声道 · {fmt.BitsPerSample}-bit";
                return true;
            }
            catch (Exception ex)
            {
                lastError = ex;
                capture?.Dispose(); // 清理占用，尝试下一个格式
                writer?.Dispose();
            }
        }

        // 设备不存在、被占用、被拔出或所有格式都不支持：明确提示，但不影响系统音频/屏幕录制
        micCapture = null;
        micWriter = null;
        string detail = lastError?.Message ?? "未知错误";
        MicHint.Text = "麦克风初始化失败：" + detail;
        MessageBox.Show(this,
            $"无法启动麦克风「{device.Name}」：{detail}\n\n系统声音与屏幕录制不受影响，可继续录制；或换一个输入设备后重试。",
            "麦克风初始化失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e) => await StopCaptureAsync(true);
    private async Task StopCaptureAsync(bool keep, bool preserveTempFiles = false, bool fromCrash = false)
    {
        ReleasePinnedWindow(); // 无论正常结束还是启动异常，都恢复目标窗口层级
        // 重入保护：异常退出与用户点停止可能同时触发，只允许一个清理流程执行
        // 崩溃路径已由 OnFfmpegUnexpectedExit 置位 stopping，这里放行
        if (stopping != 0 && !fromCrash) return;
        if (!recording && ffmpeg == null && systemCapture == null && micCapture == null) return;
        if (!fromCrash) Interlocked.Exchange(ref stopping, 1);
        try
        {
        recording = false;
        clock.Stop();
        HideRecordingIndicator();
        HideRegionOverlay(); // 录制结束自动收掉选区边框，无需手动切换模式
        StartButton.Content = "● 开始录制";
        StopButton.IsEnabled = false;
        ScreenCheck.IsEnabled = true;
        RefreshMicButton.IsEnabled = true;
        MicOptions.IsEnabled = MicrophoneCheck.IsChecked == true;
        UpdateScreenOptionState();
        if (!fromCrash) StatusText.Text = "正在结束";

        if (ffmpeg != null)
        {
            // 正常停止：先置标志，避免 Exited 事件被误判为异常退出
            ffmpegExpectedExit = true;
            try
            {
                if (!ffmpeg.HasExited)
                {
                    try { ffmpeg.StandardInput.WriteLine("q"); ffmpeg.StandardInput.Flush(); } catch { }
                    await ffmpeg.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                }
                // 等待 Exited 事件完成处理，确保资源引用稳定
                if (ffmpegExitSignal != null) await ffmpegExitSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                try { ffmpeg.Kill(true); } catch { }
            }
            // stderr 已由 ErrorDataReceived 实时收集，无需再读取
            ffmpeg.Dispose();
            ffmpeg = null;
        }

        if (systemCapture != null)
        {
            var cap = systemCapture;
            var stopped = new TaskCompletionSource();
            EventHandler<StoppedEventArgs> handler = (_, _) => stopped.TrySetResult();
            cap.RecordingStopped += handler;
            try { cap.StopRecording(); await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            cap.RecordingStopped -= handler;
            cap.Dispose();
            systemCapture = null;
        }
        systemWriter?.Dispose();
        systemWriter = null;

        if (micCapture != null)
        {
            var cap = micCapture;
            var stopped = new TaskCompletionSource();
            EventHandler<StoppedEventArgs> handler = (_, _) => stopped.TrySetResult();
            cap.RecordingStopped += handler;
            try { cap.StopRecording(); await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            cap.RecordingStopped -= handler;
            cap.Dispose();
            micCapture = null;
        }
        micWriter?.Dispose();
        micWriter = null;

        if (keep)
        {
            try
            {
                bool hasVideo = tempVideo != null && File.Exists(tempVideo) && new FileInfo(tempVideo).Length > 0;
                bool hasSys = tempSystemAudio != null && File.Exists(tempSystemAudio) && new FileInfo(tempSystemAudio).Length > 44;
                bool hasMic = tempMicAudio != null && File.Exists(tempMicAudio) && new FileInfo(tempMicAudio).Length > 44;

                if (hasVideo)
                {
                    var inputs = new List<string> { "-i " + Q(tempVideo!) };
                    if (hasSys) inputs.Add("-i " + Q(tempSystemAudio!));
                    if (hasMic) inputs.Add("-i " + Q(tempMicAudio!));

                    string map;
                    if (hasSys && hasMic)
                        map = "-filter_complex \"[1:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a1];[2:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a2];[a1][a2]amix=inputs=2:duration=longest:dropout_transition=2[a]\" -map 0:v -map \"[a]\"";
                    else if (hasSys)
                        map = "-map 0:v -map 1:a";
                    else if (hasMic)
                        map = "-map 0:v -map 1:a";
                    else
                        map = "-map 0:v";

                    string muxArgs = "-hide_banner -y " + string.Join(" ", inputs) + " " + map +
                        " -c:v copy " + ((hasSys || hasMic) ? "-c:a aac -b:a 192k " : "") + Q(tempFinal!);

                    using var mux = new Process
                    {
                        StartInfo = new ProcessStartInfo(FfmpegPath, muxArgs)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardError = true
                        }
                    };
                    mux.Start();
                    Task<string> errorTask = mux.StandardError.ReadToEndAsync();
                    await mux.WaitForExitAsync();
                    string muxError = await errorTask;
                    if (mux.ExitCode != 0) throw new Exception(muxError);

                    StatusDetail.Text = "屏幕与音频已合成为 MP4";
                }
                else if (hasSys || hasMic)
                {
                    if (hasSys && hasMic)
                    {
                        string mixArgs = "-hide_banner -y -i " + Q(tempSystemAudio!) + " -i " + Q(tempMicAudio!) +
                            " -filter_complex \"[0:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a0];[1:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a1];[a0][a1]amix=inputs=2:duration=longest:dropout_transition=2[a]\" -map \"[a]\" -c:a pcm_s16le " + Q(tempFinal!);

                        using var mix = new Process
                        {
                            StartInfo = new ProcessStartInfo(FfmpegPath, mixArgs)
                            {
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                RedirectStandardError = true
                            }
                        };
                        mix.Start();
                        Task<string> errorTask = mix.StandardError.ReadToEndAsync();
                        await mix.WaitForExitAsync();
                        string mixError = await errorTask;
                        if (mix.ExitCode != 0) throw new Exception(mixError);
                    }
                    else
                    {
                        string source = hasSys ? tempSystemAudio! : tempMicAudio!;
                        File.Copy(source, tempFinal!, true);
                    }

                    StatusDetail.Text = "音频已独立保存为 WAV，没有启动屏幕采集";
                }
                else
                {
                    throw new Exception("没有采集到有效的录制数据。");
                }

                foreach (var f in new[] { tempVideo, tempSystemAudio, tempMicAudio })
                    try { if (f != null && File.Exists(f)) File.Delete(f); } catch { }

                FileText.Text = $"录制完成：{new FileInfo(tempFinal!).Length / 1024d / 1024d:0.0} MB · 尚未保存";
                StatusText.Text = "待保存";
                PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = true;
                SaveButton.Content = Path.GetExtension(tempFinal!).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ? "保存录屏..." : "保存音频...";
                StartButton.IsEnabled = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "录制文件处理失败：\\n" + ex.Message + "\\n临时文件仍保留。", "处理失败", MessageBoxButton.OK, MessageBoxImage.Error);
                StartButton.IsEnabled = true;
                StatusText.Text = "处理失败";
            }
        }
        else
        {
            // 崩溃中断时保留临时文件与日志，供用户排查；不要误删数据
            if (preserveTempFiles)
            {
                StartButton.IsEnabled = true;
            }
            else
            {
                DeleteTemp();
                StartButton.IsEnabled = true;
                StatusText.Text = "待机";
            }
        }

        if (closingAfterStop)
        {
            closingAfterStop = false;
            Close();
        }
        }
        finally
        {
            // 正常停止流程结束后释放重入锁；崩溃路径由 OnFfmpegUnexpectedExit 释放
            if (!fromCrash) Interlocked.Exchange(ref stopping, 0);
        }
    }
    private static string Q(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private void PreviewButton_Click(object sender, RoutedEventArgs e) { if (tempFinal != null && File.Exists(tempFinal)) Process.Start(new ProcessStartInfo(tempFinal) { UseShellExecute = true }); }
    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (tempFinal == null || !File.Exists(tempFinal)) return;
        bool isVideo = Path.GetExtension(tempFinal).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
        string extension = isVideo ? ".mp4" : ".wav";
        var d = new SaveFileDialog
        {
            Filter = isVideo ? "MP4 视频 (*.mp4)|*.mp4" : "WAV 音频 (*.wav)|*.wav",
            DefaultExt = extension,
            FileName = $"{(isVideo ? "ScreenRecording" : "AudioRecording")}_{DateTime.Now:yyyyMMdd_HHmmss}{extension}"
        };
        if (d.ShowDialog(this) == true)
        {
            try
            {
                File.Copy(tempFinal, d.FileName, true);
                DeleteTemp();
                FileText.Text = "已保存：" + d.FileName;
                StatusText.Text = "已保存";
                StartButton.IsEnabled = true;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }
    }
    // 根据当前成品类型返回「视频」或「音频」，供删除/关闭确认文案使用
    private string CurrentMediaKind =>
        tempFinal != null && Path.GetExtension(tempFinal).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ? "视频" : "音频";

    private void DeleteButton_Click(object sender, RoutedEventArgs e) { if (MessageBox.Show(this, $"确定删除未保存的{CurrentMediaKind}？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) { DeleteTemp(); StartButton.IsEnabled = true; StatusText.Text = "待机"; FileText.Text = "临时录制已删除。"; } }
    private void DeleteTemp() { foreach (var f in new[] { tempFinal, tempVideo, tempSystemAudio, tempMicAudio }) try { if (f != null && File.Exists(f)) File.Delete(f); } catch { } tempFinal = tempVideo = tempSystemAudio = tempMicAudio = null; PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = false; }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (recording) { e.Cancel = true; if (MessageBox.Show(this, "正在录制，是否停止并关闭？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { closingAfterStop = true; await StopCaptureAsync(true); } return; }
        if (tempFinal != null && File.Exists(tempFinal)) { string kind = CurrentMediaKind; var r = MessageBox.Show(this, $"有未保存的{kind}。选择“是”保存，“否”删除，“取消”返回。", $"未保存{kind}", MessageBoxButton.YesNoCancel); if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; } if (r == MessageBoxResult.Yes) { SaveButton_Click(this, new RoutedEventArgs()); if (tempFinal != null) { e.Cancel = true; return; } } else DeleteTemp(); }
        HideRegionOverlay();
        HideRecordingIndicator();
        base.OnClosing(e);
    }
}

// 左上角"录制中"浮标：主窗口不在前台时（F9 全局触发）也能看到状态与计时。
// 半透明深色胶囊 + 闪烁红点，鼠标穿透、不抢焦点、排除屏幕捕获（不录进视频）。
internal sealed class RecordingIndicator : Window
{
    private const int WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly TextBlock elapsedText;

    public RecordingIndicator()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false; // 绝不抢走正在操作的程序的焦点
        IsHitTestVisible = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        // 主屏工作区左上角（避开任务栏）
        var work = SystemParameters.WorkArea;
        Left = work.Left + 18;
        Top = work.Top + 18;

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 10, Height = 10,
            Fill = new SolidColorBrush(Color.FromRgb(245, 108, 108)), // #F56C6C 录制红
            VerticalAlignment = VerticalAlignment.Center
        };

        var title = new TextBlock
        {
            Text = "录制中",
            Foreground = Brushes.White,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 9, 0)
        };

        elapsedText = new TextBlock
        {
            Text = "00:00:00",
            Foreground = new SolidColorBrush(Color.FromRgb(220, 226, 235)),
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(dot);
        row.Children.Add(title);
        row.Children.Add(elapsedText);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(205, 32, 38, 48)), // 半透明深色
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 7, 14, 7),
            Child = row
        };

        // 红点呼吸闪烁（用 DispatcherTimer 而非 Storyboard，规避 Freezable 崩溃坑）
        bool bright = true;
        var blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        blink.Tick += (_, _) => { bright = !bright; dot.Opacity = bright ? 1.0 : 0.25; };
        blink.Start();
        Unloaded += (_, _) => blink.Stop();

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
            try { SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT); } catch { }
        };
    }

    public void SetElapsed(string text) => elapsedText.Text = text;
}

internal sealed class RegionOverlay : Window
{
    private const int WDA_EXCLUDEFROMCAPTURE = 0x11; // 尽力让屏幕捕获忽略本窗口，避免边框/手柄被录进视频
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint lpPoint);

    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONUP = 0x0202;

    private IntPtr hwnd = IntPtr.Zero;
    private HwndSource? source;

    private enum DragMode { None, Move, NW, N, NE, E, SE, S, SW, W }

    private readonly Grid root;
    private readonly TextBlock sizeText;
    private readonly Border sizeTag;
    private readonly List<Border> handles = new();
    private DragMode mode = DragMode.None;
    private Point dragStart;
    private double startL, startT, startW, startH;
    private bool interactive = true;
    public double MinWidthDip { get; set; } = 120;
    public double MinHeightDip { get; set; } = 90;
    // 位置/尺寸变化回调（DIP 坐标），由 MainWindow 换算回物理像素并更新界面
    public Action<double, double, double, double>? RectChanged;

    public RegionOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;

        // 命中层：极低不透明度的背景，既能接收拖动又几乎不可见
        root = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.SizeAll };
        var box = new System.Windows.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromArgb(255, 64, 158, 255)), // #409EFF
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 6, 4 },
            Fill = new SolidColorBrush(Color.FromArgb(14, 64, 158, 255)),
            RadiusX = 3,
            RadiusY = 3,
            IsHitTestVisible = false,
            Margin = new Thickness(1)
        };
        root.Children.Add(box);

        // 实时尺寸标签，浮在选框上方
        sizeText = new TextBlock { Foreground = Brushes.White, FontSize = 11, FontFamily = new FontFamily("Microsoft YaHei, Segoe UI") };
        sizeTag = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(210, 48, 49, 51)),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 2, 6, 2),
            Child = sizeText,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14, 4, 0, 0)
        };
        root.Children.Add(sizeTag);

        // 8 个缩放手柄（四角 + 四边中点），贴框内侧对齐避免被窗口边界裁剪
        var zero = new Thickness(0);
        AddHandle(HorizontalAlignment.Left, VerticalAlignment.Top, zero, Cursors.SizeNWSE, DragMode.NW);
        AddHandle(HorizontalAlignment.Center, VerticalAlignment.Top, zero, Cursors.SizeNS, DragMode.N);
        AddHandle(HorizontalAlignment.Right, VerticalAlignment.Top, zero, Cursors.SizeNESW, DragMode.NE);
        AddHandle(HorizontalAlignment.Right, VerticalAlignment.Center, zero, Cursors.SizeWE, DragMode.E);
        AddHandle(HorizontalAlignment.Right, VerticalAlignment.Bottom, zero, Cursors.SizeNWSE, DragMode.SE);
        AddHandle(HorizontalAlignment.Center, VerticalAlignment.Bottom, zero, Cursors.SizeNS, DragMode.S);
        AddHandle(HorizontalAlignment.Left, VerticalAlignment.Bottom, zero, Cursors.SizeNESW, DragMode.SW);
        AddHandle(HorizontalAlignment.Left, VerticalAlignment.Center, zero, Cursors.SizeWE, DragMode.W);

        Content = root;

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(WndProc);
            try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
            ApplyHitTransparency();
        };
    }

    private void AddHandle(HorizontalAlignment ha, VerticalAlignment va, Thickness margin, Cursor cursor, DragMode mode)
    {
        var h = new Border
        {
            Width = 10, Height = 10,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 64, 158, 255)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = ha, VerticalAlignment = va, Margin = margin,
            Cursor = cursor,
            Tag = mode
        };
        handles.Add(h);
        root.Children.Add(h);
    }

    // 用屏幕 DIP 坐标计算拖动位移：窗口跟随移动时相对坐标会「粘住」，屏幕坐标不会
    private Point CursorDip()
    {
        GetCursorPos(out var pt);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        return new Point(pt.X / scale, pt.Y / scale);
    }

    // 用 Win32 窗口消息 + SetCapture 处理拖动：
    // WPF 的 CaptureMouse 捕获到 Window 后，MouseMove/MouseUp 只从捕获元素向上冒泡，
    // 不会下发到子元素 root，导致按下后收不到拖动事件（移动/8 手柄全部失效，且 mode 卡住造成"跟随"）。
    // 直接拦截窗口消息并用屏幕坐标计算位移，彻底绕开 WPF 捕获路由问题。
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!interactive) return IntPtr.Zero;
        if (msg == WM_LBUTTONDOWN)
        {
            var p = CursorDip();
            double rx = p.X - Left, ry = p.Y - Top;
            const double edge = 12; // 手柄命中带（DIP）
            bool nearL = rx <= edge, nearR = rx >= Width - edge;
            bool nearT = ry <= edge, nearB = ry >= Height - edge;
            mode = (nearL, nearT, nearR, nearB) switch
            {
                (true, true, _, _) => DragMode.NW,
                (_, true, true, _) => DragMode.NE,
                (true, _, _, true) => DragMode.SW,
                (_, _, true, true) => DragMode.SE,
                (true, _, _, _) => DragMode.W,
                (_, _, true, _) => DragMode.E,
                (_, true, _, _) => DragMode.N,
                (_, _, _, true) => DragMode.S,
                _ => DragMode.Move
            };
            dragStart = p;
            startL = Left; startT = Top; startW = Width; startH = Height;
            SetCapture(hwnd);
            handled = true;
        }
        else if (msg == WM_MOUSEMOVE && mode != DragMode.None)
        {
            UpdateDrag();
            handled = true;
        }
        else if (msg == WM_LBUTTONUP && mode != DragMode.None)
        {
            mode = DragMode.None;
            ReleaseCapture();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void UpdateDrag()
    {
        var p = CursorDip();
        double dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
        double l = startL, t = startT, w = startW, h = startH;

        switch (mode)
        {
            case DragMode.Move: l += dx; t += dy; break;
            case DragMode.NW: l += dx; t += dy; w -= dx; h -= dy; break;
            case DragMode.N: t += dy; h -= dy; break;
            case DragMode.NE: t += dy; w += dx; h -= dy; break;
            case DragMode.E: w += dx; break;
            case DragMode.SE: w += dx; h += dy; break;
            case DragMode.S: h += dy; break;
            case DragMode.SW: l += dx; w -= dx; h += dy; break;
            case DragMode.W: l += dx; w -= dx; break;
        }

        // 最小尺寸约束（左/上边拖动时要反向补偿位置）
        if (w < MinWidthDip)
        {
            if (mode == DragMode.NW || mode == DragMode.W || mode == DragMode.SW) l = startL + startW - MinWidthDip;
            w = MinWidthDip;
        }
        if (h < MinHeightDip)
        {
            if (mode == DragMode.NW || mode == DragMode.N || mode == DragMode.NE) t = startT + startH - MinHeightDip;
            h = MinHeightDip;
        }

        // 限制在虚拟屏幕内
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double vr = vx + SystemParameters.VirtualScreenWidth, vb = vy + SystemParameters.VirtualScreenHeight;
        l = Math.Max(vx, Math.Min(l, vr - w));
        t = Math.Max(vy, Math.Min(t, vb - h));

        Apply(l, t, w, h);
    }

    private void Apply(double x, double y, double w, double h)
    {
        Left = x; Top = y; Width = w; Height = h;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        sizeText.Text = $"{Math.Round(w * scale)} × {Math.Round(h * scale)}";
        RectChanged?.Invoke(x, y, w, h);
    }

    public void Place(double x, double y, double w, double h)
    {
        Apply(x, y, w, h);
    }

    // 录制期间锁定交互并穿透鼠标，避免挡住用户操作；结束后恢复可调
    public void SetInteractive(bool value)
    {
        interactive = value;
        if (!value) { mode = DragMode.None; if (hwnd != IntPtr.Zero) ReleaseCapture(); }
        foreach (var h in handles) h.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        sizeTag.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        root.Cursor = value ? Cursors.SizeAll : Cursors.Arrow;
        ApplyHitTransparency();
    }

    private void ApplyHitTransparency()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex = interactive ? (ex & ~WS_EX_TRANSPARENT) : (ex | WS_EX_TRANSPARENT);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        }
        catch { }
    }
}

internal sealed class RegionPicker : Window
{
    private Point start; private bool dragging;
    public int LeftPx { get; private set; } public int TopPx { get; private set; } public int WidthPx { get; private set; } public int HeightPx { get; private set; }
    private readonly System.Windows.Shapes.Rectangle rect;
    public RegionPicker()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = System.Windows.Media.Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop; Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;
        var grid = new System.Windows.Controls.Grid { Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(75, 0, 0, 0)) };
        rect = new System.Windows.Shapes.Rectangle { Stroke = System.Windows.Media.Brushes.DeepSkyBlue, StrokeThickness = 2, Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(35, 30, 144, 255)), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        grid.Children.Add(rect); Content = grid; MouseLeftButtonDown += Down; MouseMove += Move; MouseLeftButtonUp += Up; KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) DialogResult = false; };
    }
    private void Down(object s, System.Windows.Input.MouseButtonEventArgs e) { start = e.GetPosition(this); dragging = true; rect.Visibility = Visibility.Visible; CaptureMouse(); }
    private void Move(object s, System.Windows.Input.MouseEventArgs e) { if (!dragging) return; var p = e.GetPosition(this); rect.Margin = new Thickness(Math.Min(start.X,p.X), Math.Min(start.Y,p.Y),0,0); rect.Width = Math.Abs(p.X-start.X); rect.Height = Math.Abs(p.Y-start.Y); }
    private void Up(object s, System.Windows.Input.MouseButtonEventArgs e) { if (!dragging) return; dragging = false; ReleaseMouseCapture(); var p=e.GetPosition(this); double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX; LeftPx=(int)Math.Round((Left+Math.Min(start.X,p.X))*scale); TopPx=(int)Math.Round((Top+Math.Min(start.Y,p.Y))*scale); WidthPx=(int)Math.Round(Math.Abs(p.X-start.X)*scale); HeightPx=(int)Math.Round(Math.Abs(p.Y-start.Y)*scale); if(WidthPx>0&&HeightPx>0) DialogResult=true; }
}
