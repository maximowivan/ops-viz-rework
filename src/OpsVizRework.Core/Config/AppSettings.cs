using System.Text;
using System.Text.Json;
using OpsVizRework.Core.Import;

namespace OpsVizRework.Core.Config;

/// <summary>Настройки OpsViz Rework: допуск, вид схемы, подключения, последний файл.</summary>
public sealed class AppSettings
{
    public const double DefaultThresholdPct = 5.0;
    public const int DefaultStaleMinutes = 15;
    /// <summary>Сетевой сервер pioms, шара Log (как на рабочем ПК).</summary>
    public const string DefaultLogsDirectory = @"\\pioms\Log";
    /// <summary>Ошибочные пути по умолчанию из прошлых сборок — заменяются на актуальный.</summary>
    private const string LegacyLogsDirectory = @"C:\vpiems\Log";
    private const string LegacyLogsDirectory2 = @"\\pioms\Logs";
    private const string LegacyLogsDirectory3 = @"C:\vpiems\Logs";

    /// <summary>Сколько самых свежих файлов логов просматривать при поиске (по умолчанию 1).</summary>
    public const int DefaultLogsSearchFileLimit = 1;
    public int LogsSearchFileLimit { get; set; } = DefaultLogsSearchFileLimit;

    public double DivergenceThresholdPct { get; set; } = DefaultThresholdPct;
    public int StaleAfterMinutes { get; set; } = DefaultStaleMinutes;
    public bool GroupParallel { get; set; }
    public bool ShowEdgeLabels { get; set; } = true;
    public bool ChainHighlight { get; set; } = true;
    public string Theme { get; set; } = "Light";

    /// <summary>Строка подключения (null — проверенная по умолчанию).</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Сервер PI для чтения значений (как Servers("10.1.1.30") в макросе Excel).</summary>
    public string PiServer { get; set; } = "10.1.1.30";

    /// <summary>Папка с файлами журналов для вкладки «Логи».</summary>
    public string LogsDirectory { get; set; } = DefaultLogsDirectory;

    public string? LastFilePath { get; set; }
    public List<string> HiddenObjects { get; set; } = new();
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    public static string DataDirectory => AppPaths.DataDirectory;
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings is not null) return settings.Sanitize();
            }
        }
        catch
        {
            // Битый файл настроек не должен мешать запуску.
        }
        return new AppSettings();
    }

    public AppSettings Sanitize()
    {
        if (double.IsNaN(DivergenceThresholdPct) || double.IsInfinity(DivergenceThresholdPct) || DivergenceThresholdPct < 0)
            DivergenceThresholdPct = DefaultThresholdPct;
        if (DivergenceThresholdPct > 1000) DivergenceThresholdPct = 1000;
        if (StaleAfterMinutes < 1) StaleAfterMinutes = DefaultStaleMinutes;
        if (StaleAfterMinutes > 24 * 60) StaleAfterMinutes = 24 * 60;
        if (string.IsNullOrWhiteSpace(PiServer)) PiServer = "10.1.1.30";
        PiServer = PiServer.Trim();
        if (string.IsNullOrWhiteSpace(LogsDirectory) ||
            string.Equals(LogsDirectory.Trim(), LegacyLogsDirectory, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(LogsDirectory.Trim(), LegacyLogsDirectory2, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(LogsDirectory.Trim(), LegacyLogsDirectory3, StringComparison.OrdinalIgnoreCase))
            LogsDirectory = DefaultLogsDirectory;
        LogsDirectory = LogsDirectory.Trim();
        if (LogsSearchFileLimit < 1) LogsSearchFileLimit = DefaultLogsSearchFileLimit;
        if (LogsSearchFileLimit > 100_000) LogsSearchFileLimit = 100_000;
        HiddenObjects ??= new List<string>();
        return this;
    }

    public void Save()
    {
        try
        {
            Sanitize();
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        catch
        {
            // Настройки не критичны для работы.
        }
    }

    /// <summary>
    /// Итоговая строка подключения: sql.txt в папке данных → сохранённая строка →
    /// проверенная по умолчанию.
    /// </summary>
    public string ResolveConnectionString()
    {
        var overridePath = Path.Combine(DataDirectory, "sql.txt");
        try
        {
            if (File.Exists(overridePath))
            {
                var text = File.ReadAllText(overridePath).Trim();
                if (text.Length > 0)
                    return SqlTransferLoader.NormalizeConnectionString(text);
            }
        }
        catch
        {
            // нет доступа к sql.txt — идём дальше по цепочке
        }

        return string.IsNullOrWhiteSpace(ConnectionString)
            ? SqlTransferLoader.DefaultConnectionString
            : SqlTransferLoader.NormalizeConnectionString(ConnectionString);
    }
}
