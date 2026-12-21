using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SystemAudioRecorder;

public partial class MainWindow : Window
{
    private WasapiLoopbackCapture? capture;
    private WaveFileWriter? writer;
    private readonly object writerLock = new();
    private readonly DispatcherTimer timer;
    private readonly Stopwatch clock = new();
    private volatile bool paused, recording;
    private string? tempPath;
    private WaveFormat? sourceFormat;
    private double leftPeak, rightPeak;
    private bool closeAfterStop;

    private static string TempDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SystemAudioRecorder", "Temp");

    public MainWindow()
    {
        InitializeComponent();
        Directory.CreateDirectory(TempDirectory);
        CleanupOldTemporaryFiles();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            DurationText.Text = clock.Elapsed.ToString(@"hh\:mm\:ss");
            LeftLevel.Value = Math.Clamp(leftPeak, 0, 1);
            RightLevel.Value = Math.Clamp(rightPeak, 0, 1);
            LeftDb.Text = Db(leftPeak); RightDb.Text = Db(rightPeak);
            leftPeak = rightPeak = 0;
        };
        Loaded += (_, _) => RefreshDevice();
    }

    private static void CleanupOldTemporaryFiles()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(TempDirectory, "*.wav"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7))
                    try { File.Delete(file); } catch { }
        }
        catch { }
    }

    private void RefreshDevice()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            DeviceText.Text = "默认播放设备：" + dev.FriendlyName;
        }
        catch { DeviceText.Text = "默认播放设备：暂时无法读取"; }
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (recording || tempPath != null) return;
        try
        {
            tempPath = Path.Combine(TempDirectory, $"SystemAudio_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.wav");
            capture = new WasapiLoopbackCapture();
            sourceFormat = capture.WaveFormat;
            var outputFormat = new WaveFormat(sourceFormat.SampleRate, 16, sourceFormat.Channels);
            writer = new WaveFileWriter(tempPath, outputFormat);
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
            paused = false; recording = true; leftPeak = rightPeak = 0;
            clock.Reset(); clock.Start();
            capture.StartRecording(); timer.Start();
            StartButton.IsEnabled = false; PauseButton.IsEnabled = StopButton.IsEnabled = true;
            PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = false;
            PauseButton.Content = "Ⅱ  暂停";
            StatusText.Text = "录制中"; StatusPill.Background = System.Windows.Media.Brushes.MistyRose;
            FormatText.Text = $"{sourceFormat.SampleRate / 1000.0:0.##} kHz / {sourceFormat.Channels} ch";
            FileText.Text = "正在录制到临时目录，停止后可试听或另存为...";
            DeviceText.Text = $"正在捕获默认播放设备 · {sourceFormat.Encoding}";
        }
        catch (Exception ex)
        {
            Cleanup(deleteTemp: true);
            MessageBox.Show(this, "无法开始录制：\n" + ex.Message, "录制失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (paused || !recording || sourceFormat == null || e.BytesRecorded == 0) return;
        try
        {
            int bps = sourceFormat.BitsPerSample / 8, channels = sourceFormat.Channels;
            if (bps <= 0 || channels <= 0) return;
            int frames = e.BytesRecorded / (bps * channels);
            byte[] pcm = new byte[frames * channels * 2];
            double lp = 0, rp = 0;
            for (int f = 0; f < frames; f++)
            for (int c = 0; c < channels; c++)
            {
                int i = f * channels + c;
                float s = ReadSample(e.Buffer, i * bps, sourceFormat);
                if (!float.IsFinite(s)) s = 0;
                s = Math.Clamp(s, -1f, 1f);
                if (c == 0) lp = Math.Max(lp, Math.Abs(s));
                if (c == 1) rp = Math.Max(rp, Math.Abs(s));
                short v = (short)Math.Clamp((int)Math.Round(s < 0 ? s * 32768.0 : s * 32767.0), -32768, 32767);
                pcm[i * 2] = (byte)(v & 255); pcm[i * 2 + 1] = (byte)((v >> 8) & 255);
            }
            if (channels == 1) rp = lp;
            lock (writerLock) { if (!paused && recording && writer != null) writer.Write(pcm, 0, pcm.Length); }
            leftPeak = lp; rightPeak = rp;
        }
        catch { }
    }

    private static float ReadSample(byte[] b, int o, WaveFormat f)
    {
        if (f.Encoding == WaveFormatEncoding.IeeeFloat && f.BitsPerSample == 32) return BitConverter.ToSingle(b, o);
        if (f.Encoding != WaveFormatEncoding.Pcm) throw new NotSupportedException("不支持音频编码：" + f.Encoding);
        return f.BitsPerSample switch
        {
            8 => (b[o] - 128) / 128f,
            16 => BitConverter.ToInt16(b, o) / 32768f,
            24 => Read24(b, o) / 8388608f,
            32 => BitConverter.ToInt32(b, o) / 2147483648f,
            _ => throw new NotSupportedException($"不支持 {f.BitsPerSample}-bit PCM")
        };
    }
    private static int Read24(byte[] b, int o)
    {
        int v = b[o] | b[o + 1] << 8 | b[o + 2] << 16;
        return (v & 0x800000) != 0 ? v | unchecked((int)0xFF000000) : v;
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!recording) return;
        paused = !paused;
        if (paused) { clock.Stop(); PauseButton.Content = "▶  继续"; StatusText.Text = "已暂停"; }
        else { clock.Start(); PauseButton.Content = "Ⅱ  暂停"; StatusText.Text = "录制中"; }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (capture == null) return;
        recording = false; paused = false; clock.Stop(); timer.Stop();
        StopButton.IsEnabled = PauseButton.IsEnabled = false;
        try { capture.StopRecording(); } catch { Finish(); }
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            Finish();
            if (e.Exception != null)
                MessageBox.Show(this, "录制异常：\n" + e.Exception.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            if (closeAfterStop) { closeAfterStop = false; Close(); }
        });
    }

    private void Finish()
    {
        lock (writerLock) { writer?.Dispose(); writer = null; }
        if (capture != null)
        {
            capture.DataAvailable -= OnData; capture.RecordingStopped -= OnStopped;
            capture.Dispose(); capture = null;
        }
        recording = paused = false; timer.Stop();
        PauseButton.IsEnabled = StopButton.IsEnabled = false;
        LeftLevel.Value = RightLevel.Value = 0;
        LeftDb.Text = RightDb.Text = "-∞ dB";
        if (tempPath != null && File.Exists(tempPath) && new FileInfo(tempPath).Length > 44)
        {
            var size = new FileInfo(tempPath).Length / 1024.0 / 1024.0;
            StatusText.Text = "待保存"; StatusPill.Background = System.Windows.Media.Brushes.LemonChiffon;
            FileText.Text = $"临时录音已就绪：{Path.GetFileName(tempPath)} · {size:0.0} MB · 尚未保存";
            PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = true;
            StartButton.IsEnabled = false;
        }
        else
        {
            DeleteTemporaryRecording();
            StatusText.Text = "待机"; StatusPill.Background = System.Windows.Media.Brushes.LightGray;
            FileText.Text = "没有录到有效音频。点击开始录制即可重新录制。";
            StartButton.IsEnabled = true;
        }
        RefreshDevice();
    }

    private void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (tempPath == null || !File.Exists(tempPath)) return;
        try { Process.Start(new ProcessStartInfo(tempPath) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "无法打开试听：\n" + ex.Message, "试听失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveTemporaryRecording();

    private bool SaveTemporaryRecording()
    {
        if (tempPath == null || !File.Exists(tempPath)) return true;
        var dlg = new SaveFileDialog
        {
            Filter = "WAV 音频文件 (*.wav)|*.wav", DefaultExt = ".wav", AddExtension = true,
            FileName = $"SystemAudio_{DateTime.Now:yyyyMMdd_HHmmss}.wav"
        };
        if (dlg.ShowDialog(this) != true) return false;
        try
        {
            File.Copy(tempPath, dlg.FileName, true);
            var savedPath = dlg.FileName;
            DeleteTemporaryRecording();
            FileText.Text = "已保存：" + savedPath;
            StatusText.Text = "已保存"; StatusPill.Background = System.Windows.Media.Brushes.Honeydew;
            StartButton.IsEnabled = true;
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败，临时录音仍然保留：\n" + ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "确定删除这段尚未保存的录音吗？此操作无法撤销。", "删除录音", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        DeleteTemporaryRecording();
        StatusText.Text = "待机"; StatusPill.Background = System.Windows.Media.Brushes.LightGray;
        FileText.Text = "录音已删除。点击开始录制即可重新录制。";
        StartButton.IsEnabled = true;
    }

    private void DeleteTemporaryRecording()
    {
        try { if (tempPath != null && File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        tempPath = null;
        PreviewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = false;
    }

    private static string Db(double p) => p < 0.000001 ? "-∞ dB" : $"{20 * Math.Log10(p):0.0} dB";

    private void Cleanup(bool deleteTemp)
    {
        timer.Stop(); clock.Stop(); recording = paused = false;
        try { capture?.Dispose(); } catch { } capture = null;
        lock (writerLock) { try { writer?.Dispose(); } catch { } writer = null; }
        if (deleteTemp) DeleteTemporaryRecording();
        StartButton.IsEnabled = true; PauseButton.IsEnabled = StopButton.IsEnabled = false;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (recording || capture != null)
        {
            e.Cancel = true;
            if (MessageBox.Show(this, "当前正在录制。是否停止录制并继续关闭程序？录音停止后仍可选择保存。", "正在录制", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                closeAfterStop = true;
                StopButton_Click(this, new RoutedEventArgs());
            }
            return;
        }
        if (tempPath != null && File.Exists(tempPath))
        {
            var result = MessageBox.Show(this, "有一段尚未保存的录音。\n\n选择“是”保存，选择“否”丢弃，选择“取消”返回程序。", "未保存的录音", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (result == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (result == MessageBoxResult.Yes && !SaveTemporaryRecording()) { e.Cancel = true; return; }
            if (result == MessageBoxResult.No) DeleteTemporaryRecording();
        }
        base.OnClosing(e);
    }
}
