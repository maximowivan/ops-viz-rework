using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Demo;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;
using OpsVizRework.Services;

namespace OpsVizRework.ViewModels;

/// <summary>
/// Общее состояние приложения: загруженный срез, период, допуск, выбранная операция,
/// отметки, навигация и запросы на тренд. Страницы и инспектор читают его и
/// подписываются на события, не храня собственных копий данных.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly List<OperationRow> _allRows = new();
    private readonly HashSet<string> _hidden;
    private DemoDataset? _demo;
    private AppSettings _settings;
    private PiReadingService _pi;
    private DateRange _period;
    private AppPage _currentPage = AppPage.Operations;
    private OperationRow? _selectedRow;
    private TrendRequest? _pendingTrend;
    private int _trendSerial;
    private int _lastMarkColor;
    private string? _pendingSchemaOperationKey;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "Готово. Загрузите операции из базы, откройте файл или демо-набор.";

    public MainViewModel()
    {
        _settings = AppSettings.Load();
        _hidden = new HashSet<string>(_settings.HiddenObjects ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        _period = OperationalDay.Current(DateTime.Now);
        _pi = new PiReadingService(new RealPiProvider(_settings.PiServer));
    }

    // ---------- события для страниц ----------

    /// <summary>Загружены новые данные, изменён период/допуск или пересчитаны оценки.</summary>
    public event Action? DataChanged;
    public event Action? SelectionChanged;
    public event Action? PageChanged;
    public event Action? MarksChanged;
    public event Action? SettingsChanged;
    public event Action? TrendRequested;
    /// <summary>Нужно открыть схему и показать операцию (двойной клик по строке таблицы).</summary>
    public event Action? SchemaFocusRequested;
    public event Action<string, string>? ErrorOccurred;

    // ---------- общие свойства ----------

    public AppSettings Settings => _settings;
    public DataSnapshot Snapshot { get; private set; } = DataSnapshot.Empty;
    public ObservableCollection<OperationRow> Operations { get; } = new();
    public ObservableCollection<string> Products { get; } = new();
    public PiReadCache PiCache { get; } = new();
    public PiReadingService Pi => _pi;
    public DateRange Period => _period;
    public string PeriodText => _period.ToString();
    public AppPage CurrentPage => _currentPage;
    public OperationRow? SelectedRow => _selectedRow;
    public bool IsInspectorVisible => _selectedRow is not null && _currentPage != AppPage.Trends && _currentPage != AppPage.Logs;
    public bool HasData => _allRows.Count > 0;
    public bool HasVisibleData => Operations.Count > 0;
    public bool IsEmpty => Snapshot.Origin == DataOrigin.Empty;
    public bool IsDemo => Snapshot.IsDemo;
    public bool IsDatabase => Snapshot.IsDatabase;
    public bool IsFile => Snapshot.IsFile;
    public string SourceTitle => Snapshot.Origin switch
    {
        DataOrigin.Demo => "Демо-набор",
        DataOrigin.Database => "I-OMS · база",
        DataOrigin.File => "Файл · " + (Snapshot.SourceTitle.Replace("Файл: ", "")),
        _ => "Нет данных"
    };
    public string SourceSubtitle => Snapshot.Origin switch
    {
        DataOrigin.Demo => "синтетические операции и смоделированный PI",
        DataOrigin.Database => "oms.Transfer · только чтение",
        DataOrigin.File => Snapshot.SourcePath ?? Snapshot.SourceTitle,
        _ => ""
    };
    public string DemoBadge => IsDemo ? "ДЕМО" : "";
    public double ThresholdPct => _settings.DivergenceThresholdPct;
    public int StaleAfterMinutes => _settings.StaleAfterMinutes;
    public int MarkedCount => _allRows.Count(r => r.IsMarked);
    public int VisibleCount => Operations.Count;
    public int AttentionCount => Operations.Count(r => r.IsAttention);
    public int CriticalCount => Operations.Count(r => r.IsCritical);
    public int ImbalanceCount => Operations.Count(r => r.HasImbalance);
    public int ManualCount => Operations.Count(r => r.HasManual);
    public int OpenCount => Operations.Count(r => r.IsOpen);
    public IReadOnlySet<string> HiddenObjects => _hidden;
    public int HiddenCount => _hidden.Count;
    public string HiddenText => $"Показать скрытые ({_hidden.Count})";
    public string LogsDirectory => _settings.LogsDirectory;
    public int LogsSearchFileLimit => _settings.LogsSearchFileLimit;

    public OperationRow? LastSelectedRow { get; private set; }
    /// <summary>Последний выбранный цвет отметки (для галочки в таблице: включить = этим цветом).</summary>
    public int LastMarkColor => _lastMarkColor;
    public string? PendingSchemaOperationKey => _pendingSchemaOperationKey;

    public TrendRequest? PendingTrend => _pendingTrend;
    public int TrendSerial => _trendSerial;

    // ---------- загрузка данных ----------

    public async Task LoadDemoAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Готовлю демо-набор…";
        try
        {
            var now = DateTime.Now;
            var dataset = await Task.Run(() => DemoDataset.Create(now));
            _demo = dataset;
            var snapshot = dataset.Snapshot;
            _pi = new PiReadingService(new DemoPiProvider(dataset.Archive));
            PiCache.Clear();
            _period = dataset.Range;
            _allRows.Clear();
            _allRows.AddRange(snapshot.Operations
                .OrderBy(o => o.Start).ThenBy(o => o.RowNumber)
                .Select((op, i) => new OperationRow(op, IssueAnalyzer.Analyze(op, ThresholdPct), i)));
            Snapshot = snapshot;
            RebuildVisibleRows(selectFirst: true);
            OnPropertyChanged(nameof(SourceTitle));
            OnPropertyChanged(nameof(SourceSubtitle));
            OnPropertyChanged(nameof(IsDemo));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsDatabase));
            OnPropertyChanged(nameof(IsFile));
            OnPropertyChanged(nameof(HasData));
            StatusText = $"Демо-набор загружен: операций {_allRows.Count}, требуют внимания {AttentionCount}. Это синтетические данные.";
            await Task.CompletedTask;
            if (_currentPage != AppPage.Operations) Navigate(AppPage.Operations);
            else DataChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ReportError("Не удалось подготовить демо-набор", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadFileAsync(string path)
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(path)) return;
        IsBusy = true;
        StatusText = "Чтение файла " + Path.GetFileName(path) + "…";
        try
        {
            var loaded = await Task.Run(() =>
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                var list = ext is ".csv" or ".txt" ? OperationsCsv.Read(path) : ExcelOperationsReader.Read(path);
                return list;
            });
            if (loaded.Count == 0) throw new InvalidDataException("В файле не найдено ни одной операции. Проверьте, что это выгрузка I-OMS с листом «Операции».");
            var now = DateTime.Now;
            var range = OperationalDay.Covering(loaded, now);
            Snapshot = new DataSnapshot
            {
                Operations = loaded,
                Origin = DataOrigin.File,
                SourceTitle = "Файл: " + Path.GetFileName(path),
                SourcePath = path,
                LoadedRange = range,
                LoadedAt = now
            };
            _demo = null;
            _pi = new PiReadingService(new RealPiProvider(_settings.PiServer));
            PiCache.Clear();
            _period = range;
            BuildRows();
            _settings.LastFilePath = path;
            _settings.Save();
            RebuildVisibleRows(selectFirst: true);
            RaiseSnapshotProps();
            OnPropertyChanged(nameof(Period));
            OnPropertyChanged(nameof(PeriodText));
            StatusText = $"Загружен файл «{Path.GetFileName(path)}»: операций {loaded.Count}, требуют внимания {AttentionCount}.";
            if (_currentPage != AppPage.Operations) Navigate(AppPage.Operations);
            else DataChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка чтения файла: " + ex.Message;
            ReportError("Не удалось открыть файл", ex, logOnly: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadFromDatabaseAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        var range = _period;
        StatusText = "Загрузка из базы: " + range + "…";
        try
        {
            var connectionString = _settings.ResolveConnectionString();
            var operations = await Task.Run(() => SqlTransferLoader.Load(range, connectionString));
            if (operations.Count == 0)
            {
                StatusText = $"В базе нет операций за период {range}. Прежние данные оставлены на экране.";
                return;
            }
            var now = DateTime.Now;
            Snapshot = new DataSnapshot
            {
                Operations = operations,
                Origin = DataOrigin.Database,
                SourceTitle = "I-OMS · " + range,
                LoadedRange = range,
                LoadedAt = now
            };
            _demo = null;
            _pi = new PiReadingService(new RealPiProvider(_settings.PiServer));
            PiCache.Clear();
            BuildRows();
            RebuildVisibleRows(selectFirst: true);
            RaiseSnapshotProps();
            StatusText = $"Загружено из базы: операций {operations.Count}, требуют внимания {AttentionCount}.";
            if (_currentPage != AppPage.Operations) Navigate(AppPage.Operations);
            else DataChanged?.Invoke();
        }
        catch (DatabaseLoadException ex)
        {
            StatusText = "Не удалось подключиться к базе — подробности в окне ошибки.";
            AppLog.Error("DB load failed", ex);
            ErrorOccurred?.Invoke("Ошибка подключения к базе", ex.Message + Environment.NewLine + Environment.NewLine +
                "Проверьте строку подключения в «Настройках» или файл sql.txt рядом с exe (или в папке данных). Диагностика: меню «Настройки» → «Диагностика».");
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка загрузки из базы: " + ex.Message;
            ReportError("Ошибка загрузки из базы", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void BuildRows()
    {
        _allRows.Clear();
        var ordered = Snapshot.Operations.OrderBy(o => o.Start).ThenBy(o => o.RowNumber).ToList();
        for (var i = 0; i < ordered.Count; i++)
            _allRows.Add(new OperationRow(ordered[i], IssueAnalyzer.Analyze(ordered[i], ThresholdPct), i));
    }

    private void RebuildVisibleRows(bool selectFirst)
    {
        var previousKey = _selectedRow?.Key;
        Operations.Clear();
        foreach (var row in _allRows)
            if (_period.Includes(row.Operation))
                Operations.Add(row);
        Products.Clear();
        foreach (var product in Operations
                     .SelectMany(r => new[] { r.Operation.SourceProduct, r.Operation.ReceiverProduct })
                     .Where(p => !string.IsNullOrWhiteSpace(p))
                     .Select(p => p!.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            Products.Add(product);

        OnPropertyChanged(nameof(HasVisibleData));
        OnPropertyChanged(nameof(VisibleCount));
        RaiseSummaryProps();

        if (selectFirst)
        {
            var first = Operations.OrderByDescending(r => r.Priority).ThenBy(r => r.Start).FirstOrDefault(r => r.Priority > 0);
            SelectOperation(first);
        }
        else if (previousKey is not null)
        {
            SelectOperation(Operations.FirstOrDefault(r => r.Key == previousKey));
        }
        else
        {
            SelectOperation(null);
        }

        DataChanged?.Invoke();
    }

    private void RaiseSnapshotProps()
    {
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(SourceTitle));
        OnPropertyChanged(nameof(SourceSubtitle));
        OnPropertyChanged(nameof(IsDemo));
        OnPropertyChanged(nameof(IsDatabase));
        OnPropertyChanged(nameof(IsFile));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(Period));
        OnPropertyChanged(nameof(PeriodText));
        RaiseSummaryProps();
    }

    private void RaiseSummaryProps()
    {
        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(ImbalanceCount));
        OnPropertyChanged(nameof(ManualCount));
        OnPropertyChanged(nameof(OpenCount));
        OnPropertyChanged(nameof(MarkedCount));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HiddenText));
    }

    // ---------- период ----------

    public void ApplyPeriod(DateRange range)
    {
        if (range.To <= range.From) range = new DateRange(range.From, range.From.AddHours(1));
        _period = range;
        OnPropertyChanged(nameof(Period));
        OnPropertyChanged(nameof(PeriodText));
        RebuildVisibleRows(selectFirst: false);
        StatusText = $"Период: {range} · операций в периоде: {Operations.Count}.";
    }

    public void ShiftPeriod(int days) => ApplyPeriod(OperationalDay.Shift(_period, days));

    public void SetCurrentOperationalDay() => ApplyPeriod(OperationalDay.Current(DateTime.Now));

    // ---------- выбор и навигация ----------

    public void SelectOperation(OperationRow? row)
    {
        var next = row is not null && Operations.Contains(row) ? row : null;
        if (ReferenceEquals(_selectedRow, next)) return;
        if (_selectedRow is not null) _selectedRow.IsSelected = false;
        _selectedRow = next;
        LastSelectedRow = next;
        if (_selectedRow is not null) _selectedRow.IsSelected = true;
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(LastSelectedRow));
        OnPropertyChanged(nameof(IsInspectorVisible));
        SelectionChanged?.Invoke();
    }

    public void Navigate(AppPage page)
    {
        if (_currentPage == page)
        {
            OnPropertyChanged(nameof(IsInspectorVisible));
            return;
        }
        _currentPage = page;
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(IsInspectorVisible));
        PageChanged?.Invoke();
        if (page == AppPage.Trends) TrendRequested?.Invoke();
    }

    public void OpenTrend(TrendRequest request)
    {
        _pendingTrend = request;
        _trendSerial++;
        OnPropertyChanged(nameof(PendingTrend));
        OnPropertyChanged(nameof(TrendSerial));
        _currentPage = AppPage.Trends;
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(IsInspectorVisible));
        PageChanged?.Invoke();
        TrendRequested?.Invoke();
    }

    /// <summary>
    /// Перейти на вкладку «Схема» и показать там нужную операцию (двойной клик по строке таблицы).
    /// </summary>
    public void OpenSchemaForOperation(OperationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!Operations.Contains(row)) return;
        SelectOperation(row);
        _pendingSchemaOperationKey = row.Key;
        if (_currentPage != AppPage.Schema)
        {
            _currentPage = AppPage.Schema;
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(IsInspectorVisible));
            PageChanged?.Invoke();
        }
        SchemaFocusRequested?.Invoke();
    }

    public string? TakePendingSchemaOperationKey()
    {
        var key = _pendingSchemaOperationKey;
        _pendingSchemaOperationKey = null;
        return key;
    }

    public TrendRequest CreateTrendForOperation(OperationRow row, bool includeRelated = false)
    {
        var op = row.Operation;
        var start = op.Start > DateTime.MinValue ? op.Start : Snapshot.LoadedAt;
        var end = op.End ?? Snapshot.LoadedAt;
        var from = start.AddHours(-1);
        var to = end.AddHours(1);
        if (to <= from) to = from.AddHours(2);
        var tags = new List<TrendTagRequest>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? tag, string role)
        {
            if (string.IsNullOrWhiteSpace(tag)) return;
            var t = tag.Trim();
            if (seen.Add(t)) tags.Add(new TrendTagRequest(t, role));
        }
        Add(op.SourceTag, "источник");
        Add(op.ReceiverTag, "приёмник");
        if (includeRelated)
        {
            var ctx = TagGraph.BuildContext(op, _allRows.Select(r => r.Operation));
            foreach (var related in ctx.RelatedTags) Add(related.Tag, "связанный");
        }
        return new TrendRequest(tags, from, to, $"{op.SourceName} → {op.ReceiverName}", row.Key,
            $"операция {row.StartFullText} — {row.EndFullText}");
    }

    public TrendRequest? CreateTrendForMarked()
    {
        var marked = MarkedOperations();
        if (marked.Count == 0) return null;
        var roles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var row in marked)
        {
            void Add(string? tag, string role)
            {
                if (string.IsNullOrWhiteSpace(tag)) return;
                var t = tag.Trim();
                if (!roles.ContainsKey(t))
                {
                    roles[t] = role;
                    ordered.Add(t);
                }
            }
            Add(row.Operation.SourceTag, "источник");
            Add(row.Operation.ReceiverTag, "приёмник");
        }
        var validStarts = marked.Where(r => r.Operation.Start > DateTime.MinValue).Select(r => r.Operation.Start).ToList();
        var from = (validStarts.Count > 0 ? validStarts.Min() : Snapshot.LoadedAt).AddHours(-1);
        var to = marked.Select(r => r.Operation.End ?? Snapshot.LoadedAt).DefaultIfEmpty(Snapshot.LoadedAt).Max().AddHours(1);
        if (to <= from) to = from.AddHours(2);
        return new TrendRequest(
            ordered.Select(t => new TrendTagRequest(t, roles[t])).ToList(),
            from, to,
            $"Отмеченные операции ({marked.Count})",
            null,
            string.Join(" · ", marked.Take(3).Select(r => r.RouteText)) + (marked.Count > 3 ? " …" : ""));
    }

    // ---------- отметки ----------

    public void SetMark(OperationRow row, int color)
    {
        if (color < -1 || color >= Palette.MarkCount) color = -1;
        if (row.Mark == color) return;
        row.Mark = color;
        if (color >= 0)
        {
            _lastMarkColor = color;
            OnPropertyChanged(nameof(LastMarkColor));
        }
        OnPropertyChanged(nameof(MarkedCount));
        MarksChanged?.Invoke();
    }

    public void CycleMark(OperationRow row)
    {
        var next = row.Mark + 1;
        if (next >= Palette.MarkCount) next = -1;
        SetMark(row, next);
    }

    public void ClearMarks()
    {
        var any = false;
        foreach (var row in _allRows)
        {
            if (row.Mark < 0) continue;
            row.Mark = -1;
            any = true;
        }
        if (!any) return;
        OnPropertyChanged(nameof(MarkedCount));
        MarksChanged?.Invoke();
    }

    public IReadOnlyList<OperationRow> MarkedOperations() =>
        Operations.Where(r => r.IsMarked).OrderBy(r => r.Start).ToList();

    // ---------- настройки ----------

    public AppSettings CloneSettings()
    {
        var json = JsonSerializer.Serialize(_settings, AppSettings.JsonOptions);
        return JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions) ?? new AppSettings();
    }

    public void UpdateSettings(AppSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        var oldPi = _settings.PiServer;
        updated.Sanitize();
        _settings = updated;
        _settings.HiddenObjects = _hidden.ToList();
        _settings.Save();
        var piChanged = !string.Equals(oldPi, updated.PiServer, StringComparison.OrdinalIgnoreCase);
        if (piChanged)
        {
            PiCache.Clear();
            if (_demo is not null)
                _pi = new PiReadingService(new DemoPiProvider(_demo.Archive));
            else
                _pi = new PiReadingService(new RealPiProvider(_settings.PiServer));
        }
        foreach (var row in _allRows)
            row.UpdateAssessment(IssueAnalyzer.Analyze(row.Operation, ThresholdPct));
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(ThresholdPct));
        OnPropertyChanged(nameof(StaleAfterMinutes));
        RaiseSummaryProps();
        SettingsChanged?.Invoke();
        DataChanged?.Invoke();
        StatusText = $"Настройки сохранены: допуск {Core.Formatting.Num.Short(ThresholdPct)}%, устаревание {StaleAfterMinutes} мин, PI {_settings.PiServer}.";
    }

    // ---------- скрытые объекты схемы ----------

    public void SetHiddenObjects(IEnumerable<string> hidden)
    {
        _hidden.Clear();
        foreach (var h in hidden.Where(h => !string.IsNullOrWhiteSpace(h))) _hidden.Add(h.Trim());
        _settings.HiddenObjects = _hidden.ToList();
        _settings.Save();
        RaiseSummaryProps();
    }

    public void HideObject(string name) => SetHiddenObjects(_hidden.Append(name));

    public void ClearHiddenObjects() => SetHiddenObjects(Array.Empty<string>());

    // ---------- аудит ----------

    public async Task<IReadOnlyList<AuditEntry>> LoadAuditAsync(OperationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var uid = row.Operation.Uid?.Trim();
        if (string.IsNullOrWhiteSpace(uid))
            throw new InvalidOperationException("У операции нет UID — журнал аудита для неё недоступен.");
        if (_demo is not null)
        {
            var term = uid.Trim('{', '}');
            return _demo.AuditEntries
                .Where(e => string.Equals(e.TransferId.Trim('{', '}'), term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.ActionTime)
                .ToList();
        }
        var cs = _settings.ResolveConnectionString();
        return await Task.Run(() => AuditLoader.Load(new[] { uid }, cs));
    }

    public async Task<IReadOnlyList<AuditEntry>> LoadAuditForMarkedAsync()
    {
        var marked = MarkedOperations();
        var uids = marked.Select(r => r.Operation.Uid).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (uids.Count == 0) throw new InvalidOperationException("У отмеченных операций нет UID — аудит недоступен.");
        if (_demo is not null)
        {
            var set = uids.Select(u => u.Trim('{', '}')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _demo.AuditEntries
                .Where(e => set.Contains(e.TransferId.Trim('{', '}')))
                .OrderBy(e => e.ActionTime)
                .ToList();
        }
        var cs = _settings.ResolveConnectionString();
        return await Task.Run(() => AuditLoader.Load(uids, cs));
    }

    // ---------- служебное ----------

    public void SetStatus(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) StatusText = text;
    }

    /// <summary>Запомнить папку логов, выбранную на вкладке «Логи».</summary>
    public void SetLogsDirectory(string? path)
    {
        var next = (path ?? "").Trim();
        if (next.Length == 0 || string.Equals(_settings.LogsDirectory, next, StringComparison.OrdinalIgnoreCase)) return;
        _settings.LogsDirectory = next;
        _settings.Save();
        OnPropertyChanged(nameof(LogsDirectory));
    }

    /// <summary>Сколько самых свежих файлов логов просматривать при поиске (1..100000).</summary>
    public void SetLogsSearchFileLimit(int value)
    {
        value = Math.Clamp(value, 1, 100_000);
        if (_settings.LogsSearchFileLimit == value) return;
        _settings.LogsSearchFileLimit = value;
        _settings.Save();
        OnPropertyChanged(nameof(LogsSearchFileLimit));
    }

    private void ReportError(string title, Exception ex, bool logOnly = false)
    {
        AppLog.Error(title, ex);
        if (!logOnly) ErrorOccurred?.Invoke(title, ex.GetBaseException().Message);
    }
}
