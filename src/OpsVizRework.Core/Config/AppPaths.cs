namespace OpsVizRework.Core.Config;

/// <summary>
/// Папка данных приложения. По умолчанию %AppData%\OpsVizRework — отдельно от
/// старого OpsViz2, чтобы новая программа не задевала настройки старой.
/// Переопределяется ключом --data-dir (удобно для тестов и запуска с флешки).
/// </summary>
public static class AppPaths
{
    private static string? _override;

    /// <summary>
    /// Папка, где лежит исполняемый файл (рядом с exe). Для single-file self-contained —
    /// каталог <c>OperationOMSViewer.exe</c>; если процесс запущен через <c>dotnet</c>
    /// (dotnet run/тесты) — <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public static string ProgramDirectory
    {
        get
        {
            try
            {
                var processPath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(processPath))
                {
                    var name = Path.GetFileNameWithoutExtension(processPath);
                    if (!string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
                        return Path.GetDirectoryName(processPath) ?? AppContext.BaseDirectory;
                }
            }
            catch
            {
                // ниже — AppContext.BaseDirectory
            }
            return AppContext.BaseDirectory;
        }
    }

    public static string DataDirectory
    {
        get
        {
            var dir = string.IsNullOrWhiteSpace(_override)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpsVizRework")
                : Path.GetFullPath(_override);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string? OverrideDirectory => _override;

    public static void SetDataDirectory(string? path)
    {
        _override = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }
}
