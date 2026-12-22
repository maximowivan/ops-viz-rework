using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OpsVizRework.Core.Config;
using OpsVizRework.Services;
using OpsVizRework.Views;

namespace OpsVizRework;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        WriteStartupLog();

        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Crash("Unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Crash("UnobservedTask", e.Exception);
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            AppLog.Crash("Dispatcher", e.Exception);
            e.Handled = true;
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    private static void WriteStartupLog()
    {
        try
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";
            var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} start v{version} os={Environment.OSVersion} " +
                       $"runtime={Environment.Version} exe={Environment.ProcessPath} data={AppPaths.DataDirectory}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(AppPaths.DataDirectory, "startup.log"), text, new UTF8Encoding(false));
        }
        catch
        {
            // журнал не критичен
        }
    }
}

