using System.IO;
using System.Windows;

namespace SystemAudioRecorder;

public partial class App : Application
{
    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SystemAudioRecorder", "crash.log");

    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            LogCrash(e.Exception);
            MessageBox.Show("程序运行出错，详情已写入：" + CrashLogPath + "\n\n" + e.Exception.Message,
                "System Recorder 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
    }

    private static void LogCrash(System.Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            File.AppendAllText(CrashLogPath,
                System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine +
                ex + Environment.NewLine + "----" + Environment.NewLine);
        }
        catch { }
    }
}
