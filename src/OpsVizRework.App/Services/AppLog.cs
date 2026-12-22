using System.Text;
using OpsVizRework.Core.Config;

namespace OpsVizRework.Services;

/// <summary>Простой файловый журнал в папке данных приложения. Не должен ронять программу.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string LogPath => Path.Combine(AppPaths.DataDirectory, "app.log");
    public static string CrashPath => Path.Combine(AppPaths.DataDirectory, "crash.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : message + Environment.NewLine + exception);

    public static void Crash(string kind, Exception? exception)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                File.AppendAllText(CrashPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {kind}: {exception}{Environment.NewLine}", Utf8);
            }
        }
        catch
        {
            // журнал не должен сам ронять приложение
        }
        Error(kind, exception);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                RotateIfNeeded();
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogPath, line, Utf8);
            }
        }
        catch
        {
            // журнал не должен сам ронять приложение
        }
    }

    private static void RotateIfNeeded()
    {
        var info = new FileInfo(LogPath);
        if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
        var old = LogPath + ".1";
        if (File.Exists(old)) File.Delete(old);
        File.Move(LogPath, old);
    }
}

