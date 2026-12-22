using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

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
            bool fatal = IsFatal(e.Exception);
            string advice = fatal
                ? "这是致命错误，程序将退出以避免在不完整状态下继续运行。"
                : "可尝试继续运行；若界面异常，请重启程序。";
            MessageBox.Show("程序运行出错，详情已写入：" + CrashLogPath + "\n\n" + e.Exception.Message + "\n\n" + advice,
                fatal ? "System Recorder 致命错误" : "System Recorder 错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            // 致命异常不吞掉，交还 WPF 让进程按默认行为终止；非致命异常标记已处理以保持运行
            e.Handled = !fatal;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
    }

    // 明显致命、继续运行会导致状态不一致或数据损坏的异常类型
    private static bool IsFatal(System.Exception? ex) => ex switch
    {
        OutOfMemoryException => true,
        AccessViolationException => true,
        StackOverflowException => true,
        TypeInitializationException => true,
        BadImageFormatException => true,
        InvalidProgramException => true,
        SEHException => true,
        // 聚合/包装异常递归检查内层
        System.Reflection.TargetInvocationException te => IsFatal(te.InnerException),
        System.AggregateException ae => ae.InnerExceptions.Any(IsFatal),
        _ => false
    };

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
