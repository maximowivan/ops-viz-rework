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
        if (args.Any(a => a.StartsWith("--", StringComparison.Ordinal) && a is not "--demo"))
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* консоль может быть без окна */ }
        }
        var raw = args.ToList();
        var dataDir = TakeOptionValue(raw, "--data-dir");
        if (!string.IsNullOrWhiteSpace(dataDir)) AppPaths.SetDataDirectory(dataDir);

        if (raw.Count > 0)
        {
            var head = raw[0].ToLowerInvariant();
            switch (head)
            {
                case "--selftest":
                    return Cli.RunSelfTest(raw.Skip(1).ToArray());
                case "--pitest":
                    return Cli.RunPiTest(raw.Skip(1).ToArray());
                case "--diagnose":
                    return Cli.RunDiagnose(raw.Skip(1).ToArray());
                case "--help":
                case "-h":
                case "/?":
                    Console.WriteLine(Cli.Usage());
                    return 0;
                case "--version":
                    Console.WriteLine("OpsViz Rework " + (typeof(Program).Assembly.GetName().Version?.ToString() ?? "?"));
                    return 0;
                case "--demo":
                    AppOptions.StartWithDemo = true;
                    raw.RemoveAt(0);
                    break;
            }
        }

        // Если --selftest указан после --demo (--demo --selftest) или наоборот.
        if (raw.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            raw.RemoveAll(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
            var demo = raw.RemoveAll(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase)) > 0;
            return Cli.RunSelfTest(demo ? raw.Prepend("--demo").ToArray() : raw.ToArray());
        }
        if (raw.Contains("--pitest", StringComparer.OrdinalIgnoreCase))
        {
            raw.RemoveAll(a => a.Equals("--pitest", StringComparison.OrdinalIgnoreCase));
            return Cli.RunPiTest(raw.ToArray());
        }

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
