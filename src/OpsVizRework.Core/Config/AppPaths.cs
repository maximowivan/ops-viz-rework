namespace OpsVizRework.Core.Config;

/// <summary>
/// Папка данных приложения. По умолчанию %AppData%\OpsVizRework — отдельно от
/// старого OpsViz2, чтобы новая программа не задевала настройки старой.
/// Переопределяется ключом --data-dir (удобно для тестов и запуска с флешки).
/// </summary>
public static class AppPaths
{
    private static string? _override;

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

