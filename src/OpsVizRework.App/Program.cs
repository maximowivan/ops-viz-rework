using Avalonia;
using OpsVizRework.Core.Config;
using OpsVizRework.Services;

namespace OpsVizRework;

internal static class Program
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software }
            })
            .LogToTrace();

    [STAThread]
    public static int Main(string[] args)
    {
        var raw = args.ToList();
        var dataDir = TakeOptionValue(raw, "--data-dir");
        if (!string.IsNullOrWhiteSpace(dataDir)) AppPaths.SetDataDirectory(dataDir);

        // Флаг --demo может стоять в любом месте: OperationOMSViewer.exe --demo --selftest [отчёт]
        // должен работать так же, как --selftest --demo [отчёт].
        var demoFlag = raw.RemoveAll(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase)) > 0;

        if (raw.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            raw.RemoveAll(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
            if (demoFlag) raw.Insert(0, "--demo");
            return Cli.RunSelfTest(raw.ToArray());
        }
        if (raw.Contains("--pitest", StringComparer.OrdinalIgnoreCase))
        {
            raw.RemoveAll(a => a.Equals("--pitest", StringComparison.OrdinalIgnoreCase));
            return Cli.RunPiTest(raw.ToArray());
        }
        if (raw.Count > 0)
        {
            switch (raw[0].ToLowerInvariant())
            {
                case "--diagnose":
                    return Cli.RunDiagnose(raw.Skip(1).ToArray());
                case "--help":
                case "-h":
                case "/?":
                    Cli.PrintUsage();
                    return 0;
                case "--version":
                Console.WriteLine("OperationOMSViewer " + (typeof(Program).Assembly.GetName().Version?.ToString() ?? "?"));
                    return 0;
            }
        }

        AppOptions.StartWithDemo = demoFlag;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(raw.ToArray());
        return 0;
    }

    private static string? TakeOptionValue(List<string> args, string name)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 >= args.Count) return null;
            var value = args[i + 1];
            args.RemoveAt(i + 1);
            args.RemoveAt(i);
            return value;
        }
        return null;
    }
}
