using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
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
    private string? outputPath;
    private WaveFormat? sourceFormat;
    private double leftPeak, rightPeak;

    public MainWindow()
    {
        InitializeComponent();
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
        if (recording) return;
        var dlg = new SaveFileDialog
        {
            Filter = "WAV 音频文件 (*.wav)|*.wav", DefaultExt = ".wav", AddExtension = true,
            FileName = $"SystemAudio_{DateTime.Now:yyyyMMdd_HHmmss}.wav"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            outputPath = dlg.FileName;
            capture = new WasapiLoopbackCapture();
            sourceFormat = capture.WaveFormat;
            var outputFormat = new WaveFormat(sourceFormat.SampleRate, 16, sourceFormat.Channels);
            writer = new WaveFileWriter(outputPath, outputFormat);
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
            paused = false; recording = true; leftPeak = rightPeak = 0;
            clock.Reset(); clock.Start();
            capture.StartRecording(); timer.Start();
            StartButton.IsEnabled = false; PauseButton.IsEnabled = StopButton.IsEnabled = true;
            PauseButton.Content = "Ⅱ  暂停";
            StatusText.Text = "录制中";
            FormatText.Text = $"{sourceFormat.SampleRate / 1000.0:0.##} kHz / {sourceFormat.Channels} ch";
            FileText.Text = "保存位置：" + outputPath;
            DeviceText.Text = $"正在捕获默认播放设备 · {sourceFormat.Encoding}";
        }
        catch (Exception ex)
        {
            Cleanup();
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
        try { capture.StopRecording(); } catch { Finish(); }
    }
    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            Finish();
            if (e.Exception != null)
                MessageBox.Show(this, "录制异常：\n" + e.Exception.Message, "错误");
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
        StartButton.IsEnabled = true; PauseButton.IsEnabled = StopButton.IsEnabled = false;
        StatusText.Text = "待机"; LeftLevel.Value = RightLevel.Value = 0;
        LeftDb.Text = RightDb.Text = "-∞ dB";
        if (outputPath != null && File.Exists(outputPath))
            FileText.Text = $"录制完成：{outputPath} ({new FileInfo(outputPath).Length / 1024.0 / 1024.0:0.0} MB)";
        RefreshDevice();
    }
    private static string Db(double p) => p < 0.000001 ? "-∞ dB" : $"{20 * Math.Log10(p):0.0} dB";
    private void Cleanup()
    {
        timer.Stop(); clock.Stop(); recording = paused = false;
        try { capture?.Dispose(); } catch { } capture = null;
        lock (writerLock) { try { writer?.Dispose(); } catch { } writer = null; }
        StartButton.IsEnabled = true; PauseButton.IsEnabled = StopButton.IsEnabled = false;
    }
    protected override void OnClosed(EventArgs e)
    {
        if (capture != null)
        {
            recording = false; timer.Stop();
            try { capture.StopRecording(); } catch { }
            Cleanup();
        }
        base.OnClosed(e);
    }
}
