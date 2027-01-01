using System.Reflection;
using System.Text;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Services;

/// <summary>Диагностика рабочей машины без запуска окна: ОС, папка данных, БД, PI, последний файл.</summary>
public static class AppDiagnostics
{
    public static string BuildReport(string? piServerOverride = null)
    {
        var sb = new StringBuilder();
        var settings = AppSettings.Load();
        var server = string.IsNullOrWhiteSpace(piServerOverride) ? settings.PiServer : piServerOverride.Trim();
        sb.AppendLine("OperationOMSViewer — диагностика");
        sb.AppendLine("Дата: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"));
        sb.AppendLine("Версия: " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?"));
        sb.AppendLine("ОС: " + Environment.OSVersion);
        sb.AppendLine("Процесс: " + (Environment.Is64BitProcess ? "64-бит" : "32-бит") + ", .NET " + Environment.Version);
        sb.AppendLine("Exe: " + Environment.ProcessPath);
        sb.AppendLine("Папка данных: " + AppPaths.DataDirectory);
        sb.AppendLine("Файл настроек: " + AppSettings.SettingsPath);
        try
        {
            var probe = Path.Combine(AppPaths.DataDirectory, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            sb.AppendLine("Запись в папку данных: OK");
        }
        catch (Exception ex)
        {
            sb.AppendLine("Запись в папку данных: ОШИБКА — " + ex.Message);
        }
        sb.AppendLine();
        sb.AppendLine("I-OMS / SQL:");
        try
        {
            var cs = settings.ResolveConnectionString(out var csSource);
            sb.AppendLine("  Строка подключения: " + DescribeConnection(cs));
            sb.AppendLine("  Источник строки подключения: " + csSource);
            var programSql = Path.Combine(AppPaths.ProgramDirectory, "sql.txt");
            var dataSql = Path.Combine(AppPaths.DataDirectory, "sql.txt");
            sb.AppendLine("  sql.txt рядом с exe: " + (File.Exists(programSql) ? "есть (приоритет)" : "нет") + " — " + programSql);
            sb.AppendLine("  sql.txt в папке данных: " + (File.Exists(dataSql) ? "есть (запасной)" : "нет") + " — " + dataSql);
            // Диагностика не должна висеть минуту в закрытом контуре: ограничиваем
            // время установления соединения и проверяем оба провайдера параллельно.
            // Сохранённая строка подключения при этом не меняется.
            var probeCs = WithProbeTimeout(cs, 4);
            var sqlTask = Task.Run(() =>
            {
                var text = new StringBuilder();
                try
                {
                    SqlTransferLoader.TestConnection(probeCs);
                    text.AppendLine("  SqlClient: OK");
                    try { text.AppendLine("  Версия сервера: " + SqlTransferLoader.QueryServerVersion(probeCs).Replace(Environment.NewLine, " ").Trim()); }
                    catch { /* не критично */ }
                }
                catch (Exception ex)
                {
                    text.AppendLine("  SqlClient: ОШИБКА — " + Flatten(ex));
                }
                return text.ToString();
            });
            var oleTask = Task.Run(() =>
            {
                try
                {
                    SqlTransferLoader.TestOleDbConnection(probeCs);
                    return "  OLE DB (SQLOLEDB): OK" + Environment.NewLine;
                }
                catch (Exception ex)
                {
                    return "  OLE DB (SQLOLEDB): ОШИБКА — " + Flatten(ex) + Environment.NewLine;
                }
            });
            Task.WaitAll(sqlTask, oleTask);
            sb.Append(sqlTask.Result);
            sb.Append(oleTask.Result);
        }
        catch (Exception ex)
        {
            sb.AppendLine("  ОШИБКА: " + Flatten(ex));
        }
        sb.AppendLine();
        sb.AppendLine("PI System (сервер " + server + "):");
        try
        {
            sb.Append(PiAccess.Probe(server));
        }
        catch (Exception ex)
        {
            sb.AppendLine("  ОШИБКА: " + Flatten(ex));
        }
        sb.AppendLine();
        sb.AppendLine("Последний файл: " + (string.IsNullOrWhiteSpace(settings.LastFilePath) ? "—" : settings.LastFilePath));
        if (!string.IsNullOrWhiteSpace(settings.LastFilePath))
            sb.AppendLine("  Существует: " + (File.Exists(settings.LastFilePath) ? "да" : "нет"));
        sb.AppendLine("Последние строки app.log:");
        try
        {
            var log = AppLog.LogPath;
            if (File.Exists(log))
            {
                var lines = File.ReadLines(log).TakeLast(20).ToList();
                foreach (var line in lines) sb.AppendLine("  " + line);
            }
            else sb.AppendLine("  (журнала пока нет)");
        }
        catch (Exception ex)
        {
            sb.AppendLine("  ОШИБКА чтения журнала: " + ex.Message);
        }
        return sb.ToString();
    }

    public static string SaveReport(string? path = null, string? piServer = null)
    {
        var target = string.IsNullOrWhiteSpace(path) ? Path.Combine(AppPaths.DataDirectory, "diagnose.txt") : path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        File.WriteAllText(target, BuildReport(piServer), new UTF8Encoding(false));
        return target;
    }

    private static string DescribeConnection(string cs)
    {
        var parts = cs.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.TrimStart().StartsWith("Password=", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Trim());
        return string.Join("; ", parts);
    }

    /// <summary>Копия строки для диагностической пробы с коротким Connect Timeout (если он не задан явно).</summary>
    private static string WithProbeTimeout(string cs, int seconds)
    {
        if (cs.Contains("Connect Timeout", StringComparison.OrdinalIgnoreCase) ||
            cs.Contains("Connection Timeout", StringComparison.OrdinalIgnoreCase))
            return cs;
        return cs.TrimEnd(';') + ";Connect Timeout=" + seconds;
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
            parts.Add(e.GetType().Name + ": " + e.Message.Replace(Environment.NewLine, " ").Trim());
        return string.Join(" -> ", parts);
    }
}
