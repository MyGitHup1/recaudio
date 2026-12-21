using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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
    private Process? ffmpeg;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch clock = new();
    private string? tempVideo, tempSystemAudio, tempMicAudio, tempFinal;
    private bool recording, closingAfterStop;
    private int regionX, regionY, regionW, regionH;
    private static string TempDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemAudioRecorder", "Temp");
    private static string FfmpegPath => Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");

    public MainWindow()
    {
        InitializeComponent(); Directory.CreateDirectory(TempDir); CleanupOldFiles(); RefreshWindows();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => DurationText.Text = clock.Elapsed.ToString(@"hh\:mm\:ss"); timer.Start();
        WindowRadio.Checked += (_, _) => WindowCombo.IsEnabled = true;
        FullScreenRadio.Checked += (_, _) => WindowCombo.IsEnabled = false;
        RegionRadio.Checked += (_, _) => WindowCombo.IsEnabled = false;
    }

    private static void CleanupOldFiles()
    {
        try { foreach (var f in Directory.EnumerateFiles(TempDir)) if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) try { File.Delete(f); } catch { } } catch { }
    }

    private void RefreshWindows()
    {
        var list = Process.GetProcesses().Select(p => { try { return new WindowItem(p.MainWindowHandle, p.MainWindowTitle); } catch { return null; } })
            .Where(x => x != null && x.Handle != IntPtr.Zero && !string.IsNullOrWhiteSpace(x.Title)).OrderBy(x => x!.Title).ToList();
        WindowCombo.ItemsSource = list; if (list.Count > 0) WindowCombo.SelectedIndex = 0;
    }
    private sealed record WindowItem(IntPtr Handle, string Title) { public override string ToString() => Title; }

    private void SelectRegionButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new RegionPicker();
        if (picker.ShowDialog() == true) { regionX = picker.LeftPx; regionY = picker.TopPx; regionW = picker.WidthPx; regionH = picker.HeightPx; RegionText.Text = $"区域：X={regionX}, Y={regionY}, {regionW} × {regionH}"; RegionRadio.IsChecked = true; }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (recording) return;
        if (!File.Exists(FfmpegPath)) { MessageBox.Show(this, "缺少 ffmpeg.exe。请使用 GitHub Actions 构建包中的完整发布文件。", "缺少编码组件", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        if (RegionRadio.IsChecked == true && (regionW <= 0 || regionH <= 0)) { MessageBox.Show(this, "请先点击“选择区域”。"); return; }
        if (WindowRadio.IsChecked == true && WindowCombo.SelectedItem is not WindowItem) { MessageBox.Show(this, "请先选择要录制的窗口。"); return; }
        try
        {
            string id = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N");
            tempVideo = Path.Combine(TempDir, $"{id}_video.mp4"); tempSystemAudio = Path.Combine(TempDir, $"{id}_system.wav"); tempMicAudio = Path.Combine(TempDir, $"{id}_mic.wav"); tempFinal = Path.Combine(TempDir, $"{id}.mp4");
            int fps = SelectedFps(); string codec = ((ComboBoxItem)CodecCombo.SelectedItem!).Tag!.ToString()!; string quality = SelectedInt(QualityCombo, 23).ToString();
            var args = BuildFfmpegArgs(fps, codec, quality);
            ffmpeg = new Process { StartInfo = new ProcessStartInfo(FfmpegPath, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = false, RedirectStandardInput = true } };
            ffmpeg.Start();
            if (SystemAudioCheck.IsChecked == true) StartSystemAudio();
            // Microphone capture is opt-in only. No microphone object is created unless explicitly checked.
            if (MicrophoneCheck.IsChecked == true) StartMicrophone();
            recording = true; clock.Restart(); StartButton.IsEnabled = false; StopButton.IsEnabled = true;
            StatusText.Text = "录制中"; StatusDetail.Text = $"{fps} FPS · {codec} · 麦克风 {(MicrophoneCheck.IsChecked == true ? "开启" : "关闭")}";
            PerformanceText.Text = "正在采集画面并编码。停止后将自动合成音视频。"; FileText.Text = "正在写入临时文件，不需要选择保存位置。";
        }
        catch (Exception ex) { await StopCaptureAsync(false); MessageBox.Show(this, "无法开始录制：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private string BuildFfmpegArgs(int fps, string codec, string quality)
    {
        var a = new StringBuilder("-hide_banner -y ");
        if (WindowRadio.IsChecked == true)
        {
            var w = (WindowItem)WindowCombo.SelectedItem!;
            a.Append($"-f gdigrab -framerate {fps} -draw_mouse 1 -i title=\"{Escape(w.Title)}\" ");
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

    private void StartSystemAudio()
    {
        systemCapture = new WasapiLoopbackCapture(); systemWriter = new WaveFileWriter(tempSystemAudio!, systemCapture.WaveFormat);
        systemCapture.DataAvailable += (_, e) => { try { systemWriter?.Write(e.Buffer, 0, e.BytesRecorded); } catch { } };
        systemCapture.StartRecording();
    }
    private void StartMicrophone()
    {
        micCapture = new WaveInEvent { DeviceNumber = 0, WaveFormat = new WaveFormat(48000, 16, 2), BufferMilliseconds = 100 };
        micWriter = new WaveFileWriter(tempMicAudio!, micCapture.WaveFormat);
        micCapture.DataAvailable += (_, e) => { try { micWriter?.Write(e.Buffer, 0, e.BytesRecorded); } catch { } };
        micCapture.StartRecording();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e) => await StopCaptureAsync(true);
    private async Task StopCaptureAsync(bool keep)
    {
        if (!recording && ffmpeg == null) return;
        recording = false; clock.Stop(); StopButton.IsEnabled = false; StatusText.Text = "正在结束";
        try { if (ffmpeg != null && !ffmpeg.HasExited) { ffmpeg.StandardInput.WriteLine("q"); ffmpeg.StandardInput.Flush(); await ffmpeg.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); } } catch { try { ffmpeg?.Kill(true); } catch { } }
        ffmpeg?.Dispose(); ffmpeg = null;
        if (systemCapture != null)
        {
            var cap = systemCapture; var stopped = new TaskCompletionSource();
            EventHandler<StoppedEventArgs> handler = (_, _) => stopped.TrySetResult(); cap.RecordingStopped += handler;
            try { cap.StopRecording(); await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            cap.RecordingStopped -= handler; cap.Dispose(); systemCapture = null;
        }
        systemWriter?.Dispose(); systemWriter = null;
        if (micCapture != null)
        {
            var cap = micCapture; var stopped = new TaskCompletionSource();
            EventHandler<StoppedEventArgs> handler = (_, _) => stopped.TrySetResult(); cap.RecordingStopped += handler;
            try { cap.StopRecording(); await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            cap.RecordingStopped -= handler; cap.Dispose(); micCapture = null;
        }
        micWriter?.Dispose(); micWriter = null;
        if (keep && tempVideo != null && File.Exists(tempVideo))
        {
            try
            {
                var inputs = new List<string> { "-i " + Q(tempVideo) }; bool hasSys = tempSystemAudio != null && File.Exists(tempSystemAudio) && new FileInfo(tempSystemAudio).Length > 44; bool hasMic = MicrophoneCheck.IsChecked == true && tempMicAudio != null && File.Exists(tempMicAudio) && new FileInfo(tempMicAudio).Length > 44;
                if (hasSys) inputs.Add("-i " + Q(tempSystemAudio!)); if (hasMic) inputs.Add("-i " + Q(tempMicAudio!));
                string mix;
                if (hasSys && hasMic) mix = "-filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:dropout_transition=2[a]\" -map 0:v -map \"[a]\"";
                else if (hasSys) mix = "-map 0:v -map 1:a"; else if (hasMic) mix = "-map 0:v -map 1:a"; else mix = "-map 0:v";
                string muxArgs = "-hide_banner -y " + string.Join(" ", inputs) + " " + mix + " -c:v copy " + ((hasSys || hasMic) ? "-c:a aac -b:a 192k " : "") + Q(tempFinal!);
                var mux = Process.Start(new ProcessStartInfo(FfmpegPath, muxArgs) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = false })!;
                await mux.WaitForExitAsync(); if (mux.ExitCode != 0) throw new Exception(await mux.StandardError.ReadToEndAsync());
                File.Delete(tempVideo); if (File.Exists(tempSystemAudio)) File.Delete(tempSystemAudio); if (File.Exists(tempMicAudio)) File.Delete(tempMicAudio);
                FileText.Text = $"录制完成：{new FileInfo(tempFinal!).Length / 1024d / 1024d:0.0} MB · 尚未保存"; StatusText.Text = "待保存"; StatusDetail.Text = "音视频已合成 MP4";
                PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = true; StartButton.IsEnabled = false;
            }
            catch (Exception ex) { MessageBox.Show(this, "音视频合成失败：\n" + ex.Message + "\n临时文件仍保留。", "合成失败", MessageBoxButton.OK, MessageBoxImage.Error); StartButton.IsEnabled = true; }
        }
        else { StartButton.IsEnabled = true; StatusText.Text = "待机"; }
        if (closingAfterStop) { closingAfterStop = false; Close(); }
    }
    private static string Q(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private void PreviewButton_Click(object sender, RoutedEventArgs e) { if (tempFinal != null && File.Exists(tempFinal)) Process.Start(new ProcessStartInfo(tempFinal) { UseShellExecute = true }); }
    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (tempFinal == null || !File.Exists(tempFinal)) return;
        var d = new SaveFileDialog { Filter = "MP4 视频 (*.mp4)|*.mp4", DefaultExt = ".mp4", FileName = $"ScreenRecording_{DateTime.Now:yyyyMMdd_HHmmss}.mp4" };
        if (d.ShowDialog(this) == true) { try { File.Copy(tempFinal, d.FileName, true); DeleteTemp(); FileText.Text = "已保存：" + d.FileName; StatusText.Text = "已保存"; StartButton.IsEnabled = true; } catch (Exception ex) { MessageBox.Show(this, ex.Message); } }
    }
    private void DeleteButton_Click(object sender, RoutedEventArgs e) { if (MessageBox.Show(this, "确定删除未保存的视频？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) { DeleteTemp(); StartButton.IsEnabled = true; StatusText.Text = "待机"; FileText.Text = "临时录制已删除。"; } }
    private void DeleteTemp() { foreach (var f in new[] { tempFinal, tempVideo, tempSystemAudio, tempMicAudio }) try { if (f != null && File.Exists(f)) File.Delete(f); } catch { } tempFinal = tempVideo = tempSystemAudio = tempMicAudio = null; PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = false; }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (recording) { e.Cancel = true; if (MessageBox.Show(this, "正在录制，是否停止并关闭？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { closingAfterStop = true; await StopCaptureAsync(true); } return; }
        if (tempFinal != null && File.Exists(tempFinal)) { var r = MessageBox.Show(this, "有未保存的视频。选择“是”保存，“否”删除，“取消”返回。", "未保存视频", MessageBoxButton.YesNoCancel); if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; } if (r == MessageBoxResult.Yes) { SaveButton_Click(this, new RoutedEventArgs()); if (tempFinal != null) { e.Cancel = true; return; } } else DeleteTemp(); }
        base.OnClosing(e);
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
