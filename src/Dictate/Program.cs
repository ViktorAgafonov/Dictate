using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Dictate.Cli;
using Dictate.Diagnostics;

namespace Dictate;

public static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    /// <summary>
    /// Duplicates writes to two streams: the (allocated) console and a log
    /// file beside the executable (or the writable fallback). A WinExe launched
    /// from a shell gets a fresh console via AllocConsole, so the launcher's
    /// captured stdout stays empty; the log file keeps the output visible.
    /// </summary>
    private sealed class TeeStream : Stream
    {
        private readonly Stream _primary;
        private readonly Stream _file;
        private readonly object _lock = new();

        public TeeStream(Stream primary, Stream file)
        {
            _primary = primary;
            _file = file;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
            _primary.Flush();
            lock (_lock)
                _file.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _primary.Write(buffer, offset, count);
            lock (_lock)
                _file.Write(buffer, offset, count);
        }
    }

    /// <summary>
    /// Entry point. Remaining "-..." arguments switch to CLI mode (file
    /// transcription, model download, mic listing); "--hidden" (autostart)
    /// starts the WPF app directly into the tray; no arguments — normal start.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        RegisterGlobalExceptionLogging();

        bool hidden = false;
        int i = 0;
        for (; i < args.Length; i++)
        {
            if (args[i].Equals("--hidden", StringComparison.OrdinalIgnoreCase))
            {
                hidden = true;
            }
            else
            {
                break;
            }
        }

        if (i < args.Length)
        {
            try { AllocConsole(); } catch { /* already have one */ }
            try { Console.OutputEncoding = Encoding.UTF8; } catch { /* non-Windows console */ }

            // Tee everything to a log file so the CLI run is inspectable from
            // the parent shell (the allocated console window is not captured).
            Stream? logFile = null;
            string logPath = "";
            string logName = $"cli-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log";
            logFile = AppLog.CreateRunLog(logName, out logPath);

            if (logFile != null)
            {
                var enc = new UTF8Encoding(false);
                Console.SetOut(new StreamWriter(new TeeStream(Console.OpenStandardOutput(), logFile), enc) { AutoFlush = true });
                Console.SetError(new StreamWriter(new TeeStream(Console.OpenStandardError(), logFile), enc) { AutoFlush = true });
                Console.WriteLine($"[Dictate] log: {logPath}");
            }

            int code;
            try
            {
                code = CliRunner.Run(args.Skip(i).ToArray());
            }
            catch (Exception ex)
            {
                LogUnhandledException("CLI", ex);
                try { Console.Error.WriteLine($"[Dictate] Fatal error: {ex}"); } catch { }
                code = 1;
            }
            finally
            {
                try { Console.Out.Flush(); } catch { }
                try { Console.Error.Flush(); } catch { }
                logFile?.Dispose();
                try { FreeConsole(); } catch { }
            }
            return code;
        }

        AppLog.WriteApp($"Starting GUI. Log directory: {AppLog.LogDirectory}");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;
        var win = new Ui.MainWindow(hidden);
        if (hidden)
        {
            // Start hidden: the window stays invisible until the tray says "Показать окно".
            app.Run();
        }
        else
        {
            app.Run(win);
        }
        return 0;
    }

    private static void RegisterGlobalExceptionLogging()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
                LogUnhandledException("AppDomain", exception);
            else
                AppLog.WriteApp($"FATAL AppDomain exception: {eventArgs.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
            AppLog.WriteApp($"Unobserved task exception: {eventArgs.Exception}");
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        LogUnhandledException("WPF dispatcher", eventArgs.Exception);
        // Preserve WPF's normal crash behavior; the exception is recorded first.
        eventArgs.Handled = false;
    }

    private static void LogUnhandledException(string source, Exception exception)
    {
        AppLog.WriteApp($"FATAL {source} exception: {exception}");
    }
}
