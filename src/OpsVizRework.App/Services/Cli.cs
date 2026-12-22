using System.Diagnostics;
using System.Reflection;
using System.Text;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Demo;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Services;

/// <summary>Команды без окна: --selftest, --pitest, --diagnose.</summary>
public static class Cli
{
    /// <summary>Консольный вывод всегда в UTF-8; для перенаправленного stdout ставим свой StreamWriter.</summary>
    private static void EnsureUtf8Console()
    {
        try
        {
            var utf8 = new UTF8Encoding(false);
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            else
                Console.OutputEncoding = utf8;
            if (Console.IsErrorRedirected)
                Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }
        catch
        {
            // консоль может отсутствовать (WinExe) — не критично
        }
    }

    public static string Usage() => string.Join(Environment.NewLine, new[]
    {
        "OpsViz Rework — разбор операций перекачки I-OMS + PI System",
        "",
        "Запуск окна:",
        "  OpsVizRework.exe [--demo] [--data-dir <папка>]",
        "",
        "Команды без окна:",
        "  OpsVizRework.exe --selftest <файл.xlsx|--demo> [отчёт.md]",
        "  OpsVizRework.exe --pitest <тег> [отчёт.txt] [сервер PI]",
        "  OpsVizRework.exe --diagnose [отчёт.txt]",
        "  OpsVizRework.exe --version | --help",
        "",
        "Настройки и журналы: %AppData%\\OpsVizRework (или --data-dir)."
    });

    public static void PrintUsage()
    {
        EnsureUtf8Console();
        Console.WriteLine(Usage());
    }

    public static int RunSelfTest(string[] args)
    {
        EnsureUtf8Console();
        try
        {
            var demo = args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
            var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
            if (demo) positional.Insert(0, "--demo");
            if (positional.Count == 0)
            {
                Console.Error.WriteLine("Нужно указать файл выгрузки или --demo. Пример: --selftest --demo");
                return 2;
            }

            var started = DateTime.Now;
            var sw = Stopwatch.StartNew();
            DataSnapshot snapshot;
            DemoDataset? dataset = null;
            string? providerName = null;
            var cache = new PiReadCache();
            string? piProviderLog = null;

            if (demo)
            {
                dataset = DemoDataset.Create(started);
                snapshot = dataset.Snapshot;
                var service = new PiReadingService(new DemoPiProvider(dataset.Archive));
                var reads = new List<PiReadKey>();
                foreach (var op in snapshot.Operations)
                {
                    var end = op.End ?? snapshot.LoadedAt;
                    if (!string.IsNullOrWhiteSpace(op.SourceTag))
                    {
                        reads.Add(PiReadKey.Create(op.SourceTag!, op.Start));
                        reads.Add(PiReadKey.Create(op.SourceTag!, end));
                    }
                    if (!string.IsNullOrWhiteSpace(op.ReceiverTag))
                    {
                        reads.Add(PiReadKey.Create(op.ReceiverTag!, op.Start));
                        reads.Add(PiReadKey.Create(op.ReceiverTag!, end));
                    }
                }
                var result = service.ReadBoundaryAsync(reads).GetAwaiter().GetResult();
                providerName = result.Provider;
                piProviderLog = result.ProviderLog;
                cache.PutRange(result.Readings);
            }
            else
            {
                var path = positional[0];
                if (!File.Exists(path)) throw new FileNotFoundException("Файл не найден", path);
                var ext = Path.GetExtension(path).ToLowerInvariant();
                var operations = ext is ".csv" or ".txt" ? OperationsCsv.Read(path) : ExcelOperationsReader.Read(path);
                snapshot = new DataSnapshot
                {
                    Operations = operations,
                    Origin = DataOrigin.File,
                    SourceTitle = "Файл: " + Path.GetFileName(path),
                    SourcePath = Path.GetFullPath(path),
                    LoadedAt = started,
                    LoadedRange = OperationalDay.Covering(operations, started)
                };
            }

            var settings = AppSettings.Load();
            var options = new DiagnosisOptions
            {
                ThresholdPct = settings.DivergenceThresholdPct,
                StaleAfter = TimeSpan.FromMinutes(settings.StaleAfterMinutes)
            };
            var all = snapshot.Operations;
            var assessments = new Dictionary<Operation, OperationAssessment>();
            foreach (var op in all) assessments[op] = IssueAnalyzer.Analyze(op, options.ThresholdPct);
            var diagnoses = new List<OperationDiagnosis>();
            foreach (var op in all)
            {
                var context = TagGraph.BuildContext(op, all);
                diagnoses.Add(DiagnosisBuilder.Build(op, assessments[op], cache, context, snapshot.LoadedAt, options));
            }
            sw.Stop();

            var summary = ReportBuilder.BuildSummaryMarkdown(
                diagnoses,
                snapshot.SourceTitle,
                started,
                options.ThresholdPct,
                providerName ?? "PI не читался (файл)");
            var sb = new StringBuilder();
            sb.AppendLine(summary);
            sb.AppendLine();
            sb.AppendLine($"> Время расчёта: {sw.ElapsedMilliseconds} мс. Загрузка: {snapshot.Origin}. PI: {providerName ?? "не использовался"}{(piProviderLog is null ? "" : " (" + piProviderLog + ")")}.");
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
            var attention = diagnoses.Where(d => d.RequiresAttention).OrderByDescending(d => d.Assessment.Priority).ToList();
            foreach (var diag in attention)
            {
                sb.AppendLine(ReportBuilder.BuildMarkdown(diag, providerName));
                sb.AppendLine();
                sb.AppendLine("---");
                sb.AppendLine();
            }

            var reportPath = positional.Count >= 2 ? positional[1] : Path.Combine(Path.GetTempPath(), "opsviz_rework_selftest.md");
            var dir = Path.GetDirectoryName(Path.GetFullPath(reportPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(false));

            Console.WriteLine($"OpsViz Rework selftest: {snapshot.SourceTitle}");
            Console.WriteLine($"Операций: {all.Count}; объектов: {all.SelectMany(o => new[] { o.SourceName, o.ReceiverName }).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Count()}");
            Console.WriteLine($"Требуют внимания: {diagnoses.Count(d => d.RequiresAttention)}; критичных (нули/нет массы): {diagnoses.Count(d => d.Assessment.HasZeroMass || d.Assessment.HasMissingMass)}; разбаланс: {diagnoses.Count(d => d.HasImbalance)}; ручной ввод: {diagnoses.Count(d => d.HasManualInput)}; не закрыты: {diagnoses.Count(d => d.IsOpen)}");
            Console.WriteLine($"PI: {providerName ?? "не использовался"}");
            Console.WriteLine($"Отчёт: {Path.GetFullPath(reportPath)}");
            foreach (var diag in attention.OrderByDescending(d => d.Assessment.Priority))
                Console.WriteLine($"  [{diag.Severity}] {diag.Operation.SourceName} → {diag.Operation.ReceiverName}: {diag.Verdict}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка selftest: " + ex);
            AppLog.Error("selftest", ex);
            return 1;
        }
    }

    public static int RunPiTest(string[] args)
    {
        EnsureUtf8Console();
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Использование: --pitest <тег> [отчёт.txt] [сервер PI]");
            return 2;
        }
        try
        {
            var settings = AppSettings.Load();
            var tag = args[0];
            var report = args.Length >= 2 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : Path.Combine(AppPaths.DataDirectory, "pitest.txt");
            var server = args.Length >= 3 && !string.IsNullOrWhiteSpace(args[2]) ? args[2] : settings.PiServer;
            var text = PiAccess.TestRead(server, tag, DateTime.Now);
            var dir = Path.GetDirectoryName(Path.GetFullPath(report));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(report, text, new UTF8Encoding(false));
            Console.WriteLine(text);
            Console.WriteLine("Отчёт: " + Path.GetFullPath(report));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка pitest: " + ex);
            AppLog.Error("pitest", ex);
            return 1;
        }
    }

    public static int RunDiagnose(string[] args)
    {
        EnsureUtf8Console();
        try
        {
            var report = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : null;
            var path = AppDiagnostics.SaveReport(report);
            Console.WriteLine("Диагностика сохранена: " + path);
            Console.WriteLine(File.ReadAllText(path, Encoding.UTF8));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка диагностики: " + ex);
            return 1;
        }
    }
}
