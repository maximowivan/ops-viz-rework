using System.ComponentModel;
using System.Reflection;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;
using OpsVizRework.Services;

namespace OpsVizRework.ViewModels;

/// <summary>
/// Состояние и логика правой карточки «Разбор операции»: пересобирает диагноз при
/// смене выбранной операции/данных/настроек, читает PI на границы (с отменой и
/// защитой от устаревших результатов), лениво грузит аудит, формирует Markdown-отчёт
/// и списки связанных тегов/операций. Все тексты и цвета для XAML — свойства этого
/// класса; вложенные элементы списков — простые неизменяемые объекты.
/// </summary>
public sealed class InspectorViewModel : ObservableObject
{
    private enum AuditState
    {
        Idle,
        Loading,
        Loaded,
        Error
    }

    /// <summary>Ширина полосы соотношения масс в пикселях (совпадает с Width трека в XAML).</summary>
    public const double MassBarMaxWidth = 150;

    private const int RelatedPreviewLimit = 6;

    private static readonly string[] BindablePropertyNames = typeof(InspectorViewModel)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
        .Select(p => p.Name)
        .ToArray();

    private readonly MainViewModel _vm;

    private OperationRow? _currentRow;
    private OperationDiagnosis? _diag;
    private string? _diagnosisError;
    private string? _bannerText;
    private string _noticeText = "";
    private bool _isNoticeVisible;
    private int _noticeVersion;

    private IReadOnlyList<InspectorFindingItem> _findings = Array.Empty<InspectorFindingItem>();
    private IReadOnlyList<SideCard> _sides = Array.Empty<SideCard>();

    private IReadOnlyList<InspectorRelatedTagItem> _allRelatedTags = Array.Empty<InspectorRelatedTagItem>();
    private IReadOnlyList<InspectorRelatedOpItem> _allRelatedOps = Array.Empty<InspectorRelatedOpItem>();
    private IReadOnlyList<InspectorRelatedTagItem> _visibleRelatedTags = Array.Empty<InspectorRelatedTagItem>();
    private IReadOnlyList<InspectorRelatedOpItem> _visibleRelatedOps = Array.Empty<InspectorRelatedOpItem>();
    private bool _isRelatedExpanded = true;
    private bool _showAllTags;
    private bool _showAllOps;

    private IReadOnlyList<InspectorAuditItem> _auditItems = Array.Empty<InspectorAuditItem>();
    private IReadOnlyList<AuditEntry>? _auditEntries;
    private AuditState _auditState = AuditState.Idle;
    private string? _auditError;
    private int _auditGeneration;

    private bool _isPiReading;
    private int _piDone;
    private int _piTotal;
    private string? _piCurrentTag;
    private CancellationTokenSource? _piCts;
    private int _readGeneration;
    private string? _piFailureKey;
    private string? _piFailureText;
    private string? _lastPiProvider;
    private DataSnapshot? _lastPiSnapshot;
    private PiView _piView = PiView.Placeholder;

    public InspectorViewModel(MainViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _vm.SelectionChanged += OnSelectionChanged;
        _vm.DataChanged += OnDataChanged;
        _vm.SettingsChanged += OnSettingsChanged;
        _vm.PageChanged += OnPageChanged;
        // DataChanged при загрузке приходит до сброса IsBusy, поэтому доступность
        // кнопки «Читать PI» (она зависит от IsBusy) обновляем по факту смены флага.
        _vm.PropertyChanged += OnVmPropertyChanged;
        RefreshFromVm();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsBusy)) RefreshUi();
    }

    /// <summary>Инспектор просит прокрутить карточку наверх (выбрана другая операция).</summary>
    public event Action? ScrollToTopRequested;

    // ==================================================================== события VM

    private void OnSelectionChanged() => RefreshFromVm();

    private void OnDataChanged() => RefreshFromVm();

    private void OnSettingsChanged()
    {
        // Сервер PI мог измениться — незавершённое чтение относится к старому провайдеру.
        CancelReadInternal();
        _piFailureKey = null;
        _piFailureText = null;
        RefreshFromVm();
    }

    private void OnPageChanged() => RefreshFromVm();

    // ==================================================================== действия из View

    public OperationRow? CurrentRow => _currentRow;

    /// <summary>Пересобрать разбор для текущей выбранной операции (вызывается событиями VM).</summary>
    public void RefreshFromVm()
    {
        var row = _vm.SelectedRow;
        var sameRow = row is not null && ReferenceEquals(row, _currentRow);
        if (!sameRow)
        {
            ResetForRowChange();
            _currentRow = row;
        }

        _diagnosisError = null;
        _diag = null;
        if (row is null)
        {
            _findings = Array.Empty<InspectorFindingItem>();
            _sides = Array.Empty<SideCard>();
            _allRelatedTags = Array.Empty<InspectorRelatedTagItem>();
            _allRelatedOps = Array.Empty<InspectorRelatedOpItem>();
            RefreshRelatedLists();
            RefreshUi();
            return;
        }

        try
        {
            _diag = BuildDiagnosis(row);
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: не удалось построить разбор", ex);
            _diagnosisError = ex.GetBaseException().Message;
            _diag = null;
        }

        if (_diag is not null)
        {
            PublishFromDiag(row);
        }
        else
        {
            _findings = Array.Empty<InspectorFindingItem>();
            _sides = Array.Empty<SideCard>();
            _allRelatedTags = Array.Empty<InspectorRelatedTagItem>();
            _allRelatedOps = Array.Empty<InspectorRelatedOpItem>();
            RefreshRelatedLists();
        }

        if (!sameRow) ScrollToTopRequested?.Invoke();

        // В демо-наборе журнал аудита синтетический и доступен мгновенно — показываем сразу.
        if (_vm.IsDemo && _diag is not null && _auditState == AuditState.Idle)
            _ = LoadAuditAsync();

        RefreshUi();
    }

    /// <summary>Прочитать значения PI на границы операции; устойчиво к отмене и смене выбора.</summary>
    public async Task ReadPiAsync()
    {
        var row = _currentRow;
        var diag = _diag;
        if (row is null || diag is null || _isPiReading || _vm.IsBusy) return;
        var keys = BuildPiKeys(diag);
        if (keys.Count == 0)
        {
            _vm.SetStatus("У операции не указаны теги — читать из PI нечего.");
            return;
        }

        CancelReadInternal();
        var gen = ++_readGeneration;
        _isPiReading = true;
        _piDone = 0;
        _piTotal = keys.Count;
        _piCurrentTag = null;
        _piFailureKey = null;
        _piFailureText = null;
        _bannerText = null;
        var cts = new CancellationTokenSource();
        _piCts = cts;
        RefreshUi();
        _vm.SetStatus($"Чтение PI: {keys.Count} {Plural(keys.Count, "значение", "значения", "значений")} на границах операции…");

        var progress = new Progress<PiProgress>(p =>
        {
            if (gen != _readGeneration || !_isPiReading) return;
            _piTotal = Math.Max(1, p.Total);
            _piDone = Math.Clamp(p.Completed, 0, _piTotal);
            _piCurrentTag = p.CurrentTag;
            RefreshUi();
        });

        try
        {
            var result = await _vm.Pi.ReadBoundaryAsync(keys, progress, cts.Token);
            if (gen != _readGeneration || !ReferenceEquals(_currentRow, row)) return;
            _isPiReading = false;
            if (ReferenceEquals(_piCts, cts)) _piCts = null;

            if (!result.Available)
            {
                _piFailureKey = row.Key;
                _piFailureText = string.IsNullOrWhiteSpace(result.ProviderLog)
                    ? "Провайдер PI недоступен: причина не указана."
                    : result.ProviderLog.Trim();
                RefreshUi();
                _vm.SetStatus("PI недоступен: " + Shorten(OneLine(_piFailureText), 160));
                return;
            }

            _lastPiProvider = result.Provider;
            _lastPiSnapshot = _vm.Snapshot;
            _vm.PiCache.PutRange(result.Readings);
            RefreshFromVm();
            var total = result.Readings.Count;
            var text = $"PI: прочитано {result.ValueCount} из {total} значений · {result.Provider}.";
            if (result.ErrorCount > 0) text += $" Ошибок чтения: {result.ErrorCount} — подробности в карточке разбора.";
            _vm.SetStatus(text);
        }
        catch (OperationCanceledException)
        {
            if (gen != _readGeneration) return;
            _isPiReading = false;
            _piCts = null;
            _piDone = 0;
            _piCurrentTag = null;
            RefreshUi();
            _vm.SetStatus("Чтение PI отменено.");
        }
        catch (Exception ex)
        {
            if (gen != _readGeneration || !ReferenceEquals(_currentRow, row)) return;
            _isPiReading = false;
            _piCts = null;
            AppLog.Error("Inspector: ошибка чтения PI", ex);
            _piFailureKey = row.Key;
            _piFailureText = "Не удалось выполнить чтение PI: " + ex.GetBaseException().Message;
            RefreshUi();
            _vm.SetStatus("Ошибка чтения PI: " + ex.GetBaseException().Message);
        }
        finally
        {
            if (ReferenceEquals(_piCts, cts)) _piCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Отменить идущее чтение PI (кнопка «Отменить» в строке состояния PI).</summary>
    public void CancelPiRead()
    {
        if (!_isPiReading) return;
        CancelReadInternal();
        RefreshUi();
        _vm.SetStatus("Чтение PI отменено.");
    }

    /// <summary>Загрузить (или перезагрузить) журнал аудита выбранной операции.</summary>
    public async Task LoadAuditAsync()
    {
        var row = _currentRow;
        if (row is null || _diag is null || _auditState == AuditState.Loading) return;
        var gen = ++_auditGeneration;
        _auditState = AuditState.Loading;
        _auditError = null;
        _auditEntries = null;
        _auditItems = Array.Empty<InspectorAuditItem>();
        RefreshUi();
        try
        {
            var entries = await _vm.LoadAuditAsync(row);
            if (gen != _auditGeneration || !ReferenceEquals(_currentRow, row)) return;
            var list = (entries ?? Array.Empty<AuditEntry>())
                .Where(e => e is not null)
                .OrderBy(e => e.ActionTime ?? DateTime.MaxValue)
                .ToList();
            _auditEntries = list;
            _auditItems = list.Select(e => new InspectorAuditItem(e, row.Operation.Start.Date)).ToList();
            _auditState = AuditState.Loaded;
            _auditError = null;
            RefreshUi();
        }
        catch (Exception ex)
        {
            if (gen != _auditGeneration || !ReferenceEquals(_currentRow, row)) return;
            var message = ex.GetBaseException().Message;
            AppLog.Warn("Inspector: аудит недоступен — " + message);
            var soft = string.IsNullOrWhiteSpace(message) ? "Причина не указана." : message.Trim();
            _auditEntries = null;
            _auditItems = Array.Empty<InspectorAuditItem>();
            _auditError = soft;
            _auditState = AuditState.Error;
            RefreshUi();
        }
    }

    /// <summary>Тренд по текущей операции: только прямые теги или прямые + связанные.</summary>
    public void OpenCurrentTrend(bool includeRelated)
    {
        var row = _currentRow;
        if (row is null) return;
        var request = _vm.CreateTrendForOperation(row, includeRelated);
        if (request.Tags.Count == 0)
        {
            _vm.SetStatus("У операции нет тегов для построения тренда.");
            return;
        }
        _vm.OpenTrend(request);
    }

    /// <summary>Открыть тренд с прямыми, возможным (подсказанным) и связанными тегами.</summary>
    public void OpenTrendForSuggestion(InspectorSuggestionItem? item)
    {
        var row = _currentRow;
        var diag = _diag;
        if (item is null || row is null || diag is null) return;
        var direct = _vm.CreateTrendForOperation(row, includeRelated: false);
        var tags = direct.Tags.ToList();
        var seen = new HashSet<string>(tags.Select(t => t.Tag), StringComparer.OrdinalIgnoreCase);
        var suggestionIndex = 0;
        foreach (var s in diag.TagContext.Suggestions.Where(s => s.Side == item.Side).Take(3))
        {
            if (!seen.Add(s.Tag)) continue;
            tags.Add(new TrendTagRequest(s.Tag, suggestionIndex == 0 ? "возможный" : "возможный"));
            suggestionIndex++;
        }
        foreach (var related in diag.TagContext.RelatedTags)
        {
            if (!seen.Add(related.Tag)) continue;
            tags.Add(new TrendTagRequest(related.Tag, "связанный"));
        }
        if (tags.Count == 0)
        {
            _vm.SetStatus("Нет тегов для построения тренда.");
            return;
        }
        var sideLabel = item.Side == Side.Source ? "источника" : "приёмника";
        var subtitle = string.IsNullOrWhiteSpace(direct.Subtitle)
            ? $"подсказка тега {sideLabel}: {item.Tag}"
            : $"{direct.Subtitle} · подсказка тега {sideLabel}: {item.Tag}";
        _vm.OpenTrend(direct with { Tags = tags, Subtitle = subtitle });
    }

    /// <summary>Клик по связанной операции в карточке — выбрать её в общем состоянии.</summary>
    public void SelectRelatedOperation(InspectorRelatedOpItem? item)
    {
        if (item is null) return;
        var row = _vm.Operations.FirstOrDefault(r => string.Equals(r.Key, item.Key, StringComparison.Ordinal));
        if (row is null)
        {
            _vm.SetStatus("Связанная операция не найдена в операциях текущего периода.");
            return;
        }
        _vm.SelectOperation(row);
    }

    /// <summary>Открыть текущую операцию в таблице «Операции» (вкладка + выбор строки).</summary>
    public void ShowInOperations()
    {
        var row = _currentRow;
        if (row is null) return;
        _vm.Navigate(AppPage.Operations);
        _vm.SelectOperation(row);
    }

    public void ToggleRelated()
    {
        _isRelatedExpanded = !_isRelatedExpanded;
        RefreshUi();
    }

    public void ShowAllRelatedTags()
    {
        _showAllTags = true;
        RefreshRelatedLists();
        RefreshUi();
    }

    public void ShowAllRelatedOps()
    {
        _showAllOps = true;
        RefreshRelatedLists();
        RefreshUi();
    }

    /// <summary>Markdown-разбор текущей операции (аудит включается, если он уже загружен).</summary>
    public string BuildReportMarkdown()
    {
        var diag = _diag;
        if (diag is null) return "";
        try
        {
            IReadOnlyList<AuditEntry>? audit = _auditState == AuditState.Loaded ? _auditEntries : null;
            // Провайдер из прошлого чтения годится только для того же снимка данных:
            // после загрузки файла/демо кэш PI очищается, и «Демо-PI» не должен попасть в отчёт по файлу.
            var provider = (diag.HasPiReadings ? SessionPiProvider : null) ?? (_vm.IsDemo ? "Демо-PI (симуляция)" : null);
            return ReportBuilder.BuildFactMarkdown(diag, provider, audit);
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: не удалось сформировать отчёт", ex);
            ShowError("Не удалось сформировать отчёт: " + ex.GetBaseException().Message);
            return "";
        }
    }

    public string SuggestedReportName
    {
        get
        {
            var row = _currentRow;
            if (row is null) return "report_operation.md";
            var start = row.Operation.Start > DateTime.MinValue ? row.Operation.Start : DateTime.Now;
            return $"report_operation_{row.Operation.RowNumber}_{start:yyyy-MM-dd_HHmm}.md";
        }
    }

    public string SuggestedCsvName
    {
        get
        {
            var row = _currentRow;
            if (row is null) return "operation.csv";
            var start = row.Operation.Start > DateTime.MinValue ? row.Operation.Start : DateTime.Now;
            return $"operation_{row.Operation.RowNumber}_{start:yyyy-MM-dd_HHmm}.csv";
        }
    }

    /// <summary>Короткое всплывающее подтверждение внизу карточки (скопировано/сохранено).</summary>
    public void Notify(string text)
    {
        _noticeText = text;
        _isNoticeVisible = true;
        var version = ++_noticeVersion;
        RefreshUi();
        _ = HideNoticeAfterAsync(version);
    }

    private async Task HideNoticeAfterAsync(int version)
    {
        try
        {
            await Task.Delay(2800);
        }
        catch
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _noticeVersion) return;
            _isNoticeVisible = false;
            RefreshUi();
        });
    }

    public void ShowError(string message)
    {
        _bannerText = string.IsNullOrWhiteSpace(message) ? "Произошла ошибка." : message.Trim();
        RefreshUi();
    }

    public void DismissBanner()
    {
        if (_bannerText is null) return;
        _bannerText = null;
        RefreshUi();
    }

    // ==================================================================== внутренняя механика

    private void CancelReadInternal()
    {
        _readGeneration++;
        var cts = _piCts;
        _piCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // отмена не должна ронять UI
            }
        }
        _isPiReading = false;
        _piDone = 0;
        _piTotal = 0;
        _piCurrentTag = null;
    }

    private void ResetForRowChange()
    {
        CancelReadInternal();
        _auditGeneration++;
        _auditState = AuditState.Idle;
        _auditError = null;
        _auditEntries = null;
        _auditItems = Array.Empty<InspectorAuditItem>();
        _piFailureKey = null;
        _piFailureText = null;
        _showAllTags = false;
        _showAllOps = false;
        _bannerText = null;
        _noticeVersion++;
        _isNoticeVisible = false;
        _diagnosisError = null;
    }

    private void RefreshUi()
    {
        _piView = ComputePiView();
        foreach (var name in BindablePropertyNames) OnPropertyChanged(name);
    }

    private OperationDiagnosis BuildDiagnosis(OperationRow row)
    {
        var op = row.Operation;
        // Контекст связей строим по операциям текущего периода: тогда любая связанная
        // операция из карточки гарантированно открывается в таблице/очереди.
        var allOps = _vm.Operations.Select(r => r.Operation).ToList();
        if (!allOps.Any(o => ReferenceEquals(o, op))) allOps.Add(op);
        TagContext context;
        try
        {
            context = TagGraph.BuildContext(op, allOps);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Inspector: не удалось построить связи тегов — " + ex.GetBaseException().Message);
            context = TagContext.Empty;
        }
        var options = new DiagnosisOptions
        {
            ThresholdPct = _vm.ThresholdPct,
            StaleAfter = TimeSpan.FromMinutes(Math.Max(1, _vm.StaleAfterMinutes))
        };
        var processedAt = _vm.Snapshot.LoadedAt == default ? DateTime.Now : _vm.Snapshot.LoadedAt;
        return DiagnosisBuilder.Build(op, row.Assessment, _vm.PiCache, context, processedAt, options);
    }

    private void PublishFromDiag(OperationRow row)
    {
        var diag = _diag!;
        var op = diag.Operation;

        // Выводы: сначала критичные и предупреждения, затем информация и подтверждения.
        _findings = diag.Findings
            .Select((f, i) => (Finding: f, Index: i))
            .OrderBy(x => FindingRank(x.Finding.Severity))
            .ThenBy(x => x.Index)
            .Select(x => new InspectorFindingItem(x.Finding))
            .ToList();

        var suggestions = diag.TagContext.Suggestions;
        _sides = new[]
        {
            BuildSideCard(diag.Source, diag, suggestions, op),
            BuildSideCard(diag.Receiver, diag, suggestions, op)
        };

        _allRelatedTags = diag.TagContext.RelatedTags
            .Select(t => new InspectorRelatedTagItem(t))
            .ToList();
        var refDate = op.Start > DateTime.MinValue ? op.Start.Date : diag.ProcessedAt.Date;
        var relatedOps = new List<InspectorRelatedOpItem>(diag.TagContext.RelatedOperations.Count);
        foreach (var related in diag.TagContext.RelatedOperations)
        {
            var relatedRow = _vm.Operations.FirstOrDefault(r => string.Equals(r.Key, related.Operation.Key, StringComparison.Ordinal));
            relatedOps.Add(new InspectorRelatedOpItem(related, relatedRow, refDate));
        }
        _allRelatedOps = relatedOps;
        RefreshRelatedLists();
    }

    private static int FindingRank(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => 0,
        FindingSeverity.Warning => 1,
        FindingSeverity.Info => 2,
        _ => 3
    };

    private void RefreshRelatedLists()
    {
        _visibleRelatedTags = _showAllTags
            ? _allRelatedTags
            : _allRelatedTags.Take(RelatedPreviewLimit).ToList();
        _visibleRelatedOps = _showAllOps
            ? _allRelatedOps
            : _allRelatedOps.Take(RelatedPreviewLimit).ToList();
    }

    private static SideCard BuildSideCard(SideDiagnosis side, OperationDiagnosis diag, IReadOnlyList<TagSuggestion> suggestions, Operation op)
    {
        var items = suggestions
            .Where(s => s.Side == side.Side)
            .Take(3)
            .Select(s => new InspectorSuggestionItem(s))
            .ToList();
        return new SideCard(side, diag.Options, items, op);
    }

    /// <summary>Имя провайдера, прочитавшего значения для текущего снимка данных (если читали).</summary>
    private string? SessionPiProvider =>
        _lastPiProvider is not null && ReferenceEquals(_lastPiSnapshot, _vm.Snapshot) ? _lastPiProvider : null;

    private static List<PiReadKey> BuildPiKeys(OperationDiagnosis diag)
    {
        var keys = new List<PiReadKey>();
        var seen = new HashSet<PiReadKey>();
        foreach (var side in new[] { diag.Source, diag.Receiver })
        {
            if (!side.HasTag || string.IsNullOrWhiteSpace(side.Tag)) continue;
            foreach (var moment in new[] { side.StartMoment, side.EndMoment })
            {
                var key = PiReadKey.Create(side.Tag!, moment);
                if (seen.Add(key)) keys.Add(key);
            }
        }
        return keys;
    }

    // ==================================================================== строка статуса PI

    private PiView ComputePiView()
    {
        var diag = _diag;
        if (_isPiReading)
        {
            var total = Math.Max(1, _piTotal);
            var done = Math.Clamp(_piDone, 0, total);
            var busyDetail = string.IsNullOrWhiteSpace(_piCurrentTag)
                ? "Запрос значений на границы операции…"
                : "Текущий тег: " + _piCurrentTag;
            return new PiView(
                "Читаю PI… " + done + " из " + total,
                busyDetail,
                null,
                InspectorUi.AccentDark,
                InspectorUi.AccentSoft,
                InspectorUi.AccentBorder,
                InspectorUi.Accent,
                InspectorUi.AccentDark);
        }

        if (diag is null)
            return PiView.Placeholder;

        if (_piFailureKey is not null && _currentRow is not null && string.Equals(_piFailureKey, _currentRow.Key, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(_piFailureText))
        {
            var full = _piFailureText.Trim();
            return new PiView(
                "PI недоступен — значения не прочитаны",
                Shorten(OneLine(full), 320),
                full,
                InspectorUi.InkSoft,
                InspectorUi.WarningSoft,
                InspectorUi.WarningBorder,
                InspectorUi.Warning,
                InspectorUi.Warning);
        }

        var keys = BuildPiKeys(diag);
        if (keys.Count == 0)
        {
            return new PiView(
                "PI не требуется",
                "У операции не указаны теги — читать нечего.",
                null,
                InspectorUi.Muted,
                InspectorUi.SurfaceAlt,
                InspectorUi.Border,
                InspectorUi.Faint,
                InspectorUi.Muted);
        }

        var values = 0;
        var errors = 0;
        var missing = 0;
        var errorTexts = new List<string>();
        foreach (var key in keys)
        {
            var reading = _vm.PiCache.Get(key.Tag, key.Moment);
            if (reading is null) continue;
            if (!reading.Ok)
            {
                errors++;
                errorTexts.Add($"{reading.Tag}: {reading.Error}");
            }
            else if (reading.HasValue)
            {
                values++;
            }
            else
            {
                missing++;
            }
        }

        if (values + errors + missing == 0)
        {
            var providerHint = _vm.IsDemo ? "Демо-PI (симуляция)" : "PI, сервер " + _vm.Settings.PiServer;
            return new PiView(
                "PI не прочитан",
                $"Значения на начало и конец операции ещё не запрашивались. Провайдер: {providerHint}. Нажмите «Читать PI».",
                null,
                InspectorUi.InkSoft,
                InspectorUi.SurfaceAlt,
                InspectorUi.Border,
                InspectorUi.Faint,
                InspectorUi.Muted);
        }

        var provider = SessionPiProvider ?? (diag.Operation.SourceTag?.StartsWith("DEMO:", StringComparison.OrdinalIgnoreCase) == true ? "Демо-PI" : "PI");
        var allGood = errors == 0 && values == keys.Count;
        var head = allGood
            ? $"PI: прочитано {values} из {keys.Count} значений · {provider}"
            : $"PI: получено {values} из {keys.Count} значений · {provider}";
        string detail;
        string? tooltip = null;
        if (errors > 0)
        {
            var joined = string.Join("; ", errorTexts.Distinct(StringComparer.OrdinalIgnoreCase));
            tooltip = joined;
            detail = "Ошибки: " + Shorten(OneLine(joined), 300);
        }
        else if (values < keys.Count)
        {
            detail = missing > 0
                ? "В архиве PI нет значения на части границ операции."
                : "Не все значения на границах операции получены.";
        }
        else
        {
            detail = "";
        }

        if (allGood)
        {
            return new PiView(head, detail, tooltip, InspectorUi.Ink, InspectorUi.SurfaceAlt, InspectorUi.Border, InspectorUi.Success, InspectorUi.InkSoft);
        }
        return new PiView(head, detail, tooltip, InspectorUi.Ink, InspectorUi.WarningSoft, InspectorUi.WarningBorder, InspectorUi.Warning, InspectorUi.Warning);
    }

    // ==================================================================== вспомогательное форматирование

    private static string Plural(int count, string one, string few, string many)
    {
        var n = Math.Abs(count);
        var mod100 = n % 100;
        if (mod100 is >= 11 and <= 14) return many;
        return (n % 10) switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }

    internal static string AgeText(TimeSpan age)
    {
        if (age.TotalDays >= 1) return Num.Short(age.TotalDays, "0.#") + " сут";
        if (age.TotalHours >= 1) return Num.Short(age.TotalHours, "0.#") + " ч";
        return Math.Max(1, (int)Math.Round(age.TotalMinutes)) + " мин";
    }

    internal static string OneLine(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        return text[..(max - 1)].TrimEnd() + "…";
    }

    internal static string Signed3(double? value) =>
        value.HasValue ? Num.Signed(value, "+0.000;-0.000;0") + " т" : "—";

    // ==================================================================== свойства для XAML: каркас

    public bool HasSelection => _currentRow is not null;
    public bool ShowContent => _currentRow is not null && _diag is not null;
    public bool ShowPlaceholder => !ShowContent;

    public string PlaceholderTitle => _currentRow is null
        ? "Выберите операцию"
        : (_diag is null ? "Не удалось построить разбор" : "");

    public string PlaceholderHint
    {
        get
        {
            if (_currentRow is null)
            {
                return _vm.IsEmpty || !_vm.HasVisibleData
        ? "Данные ещё не загружены. Загрузите операции из базы, откройте файл или демо-набор — затем выберите операцию."
                    : "Нажмите на операцию в очереди или таблице — здесь появится разбор: что случилось, почему и что проверить.";
            }
            return string.IsNullOrWhiteSpace(_diagnosisError)
        ? "Попробуйте выбрать операцию заново или обновить данные."
                : "Ошибка: " + _diagnosisError;
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(_bannerText);
    public string BannerText => _bannerText ?? "";
    public bool IsNoticeVisible => _isNoticeVisible;
    public string NoticeText => _noticeText;

    // ==================================================================== шапка операции

    public string SourceName => _currentRow?.SourceName ?? "";
    public string ReceiverName => _currentRow?.ReceiverName ?? "";
    public string ProductLine
    {
        get
        {
            var op = _currentRow?.Operation;
            if (op is null) return "";
            var s = op.SourceProduct?.Trim();
            var r = op.ReceiverProduct?.Trim();
            if (string.IsNullOrEmpty(s) && string.IsNullOrEmpty(r)) return "Продукт: —";
            if (string.IsNullOrEmpty(s)) return "Продукт: " + r;
            if (string.IsNullOrEmpty(r) || string.Equals(s, r, StringComparison.OrdinalIgnoreCase)) return "Продукт: " + s;
            return $"Продукт: {s} (источник) / {r} (приёмник)";
        }
    }

    public IBrush ProductBrush => Palette.ProductBrush(_currentRow?.ProductShort);
    public bool ProductDotVisible => _currentRow is not null && _currentRow.ProductShort != "—";

    public string PeriodText
    {
        get
        {
            var row = _currentRow;
            if (row is null) return "—";
            var op = row.Operation;
            var start = op.Start > DateTime.MinValue ? op.Start.ToString("dd.MM.yyyy HH:mm:ss") : "не указано";
            string end;
            if (op.End is { } e)
            {
                end = op.Start > DateTime.MinValue && e.Date == op.Start.Date
                    ? e.ToString("HH:mm:ss")
                    : e.ToString("dd.MM.yyyy HH:mm:ss");
            }
            else
            {
                end = "не закрыта";
            }
            return start + " → " + end;
        }
    }

    public string DurationText
    {
        get
        {
            var row = _currentRow;
            if (row is null) return "—";
            return row.IsOpen ? "— (операция не закрыта)" : row.DurationText;
        }
    }

    public string UidText
    {
        get
        {
            var uid = _currentRow?.Uid?.Trim();
            return string.IsNullOrWhiteSpace(uid) ? "—" : uid;
        }
    }

    public bool HasUid => !string.IsNullOrWhiteSpace(_currentRow?.Uid);
    public string UidTooltip => HasUid ? "UID операции: " + UidText + ". Нажмите на значок, чтобы скопировать." : "У операции нет UID.";

    // ==================================================================== вердикт и важность

    private FindingSeverity Severity => _diag?.Severity ?? FindingSeverity.Info;
    private Tone SeverityTone => Tones.For(Severity);

    public string SeverityBadgeText => Severity switch
    {
        FindingSeverity.Critical => "Критично",
        FindingSeverity.Warning => "Предупреждение",
        FindingSeverity.Success => "Подтверждено тегами",
        _ => "Массы в допуске"
    };

    public IBrush SeverityPillBg => SeverityTone.Bg;
    public IBrush SeverityPillBorder => SeverityTone.Border;
    public IBrush SeverityPillFg => SeverityTone.Fg;
    public IBrush SeverityPillDot => SeverityTone.Fg;

    public string IssueLabel => _diag?.Assessment.IssueLabel ?? "";
    public bool HasIssueLabel => !string.IsNullOrWhiteSpace(IssueLabel);

    public string VerdictText => _diag?.Verdict ?? "";
    public string NextStepText => _diag?.NextStep ?? "";
    public string VerdictGlyph => SeverityTone.Glyph;
    public IBrush VerdictBg => SeverityTone.Bg;
    public IBrush VerdictBorder => SeverityTone.Border;
    public IBrush VerdictAccent => SeverityTone.Fg;

    public IBrush VerdictDivider
    {
        get
        {
            var c = Severity switch
            {
                FindingSeverity.Critical => Palette.Danger,
                FindingSeverity.Warning => Palette.Warning,
                FindingSeverity.Success => Palette.Success,
                _ => Palette.Info
            };
            return new SolidColorBrush(Color.FromArgb(46, c.R, c.G, c.B));
        }
    }

    // ==================================================================== PI-строка

    public string PiStatusText => _piView.StatusText;
    public string PiDetailText => _piView.DetailText;
    public string? PiDetailTooltip => _piView.DetailTooltip;
    public bool HasPiDetail => !string.IsNullOrWhiteSpace(_piView.DetailText);
    public IBrush PiDetailBrush => _piView.DetailBrush;
    public IBrush PiStripBg => _piView.StripBg;
    public IBrush PiStripBorder => _piView.StripBorder;
    public IBrush PiDotBrush => _piView.DotBrush;
    public IBrush PiTextBrush => _piView.TextBrush;
    public bool IsPiReading => _isPiReading;
    public double PiProgressPercent => _piTotal > 0 ? Math.Clamp(_piDone * 100.0 / _piTotal, 0, 100) : 0;

    // ==================================================================== массы

    private SideDiagnosis? SourceSide => _diag?.Source;
    private SideDiagnosis? ReceiverSide => _diag?.Receiver;

    public string SourceMassText => SourceSide?.Mass is { } m ? Num.Mass(m) + " т" : "—";
    public string ReceiverMassText => ReceiverSide?.Mass is { } m ? Num.Mass(m) + " т" : "—";
    public IBrush SourceMassBrush => MassBrush(SourceSide?.Mass);
    public IBrush ReceiverMassBrush => MassBrush(ReceiverSide?.Mass);

    public double SourceBarWidth => BarWidth(SourceSide?.Mass);
    public double ReceiverBarWidth => BarWidth(ReceiverSide?.Mass);

    public bool SourceManualVisible => SourceSide?.HasManual == true;
    public bool ReceiverManualVisible => ReceiverSide?.HasManual == true;
    public string SourceManualText => ManualLine(SourceSide);
    public string ReceiverManualText => ManualLine(ReceiverSide);

    private double BarWidth(double? mass)
    {
        var src = SourceSide?.Mass;
        var rcv = ReceiverSide?.Mass;
        if (mass is null || src is null || rcv is null) return 0;
        var max = Math.Max(Math.Abs(src.Value), Math.Abs(rcv.Value));
        if (max <= 0) return 0;
        return Math.Round(MassBarMaxWidth * Math.Clamp(Math.Abs(mass.Value) / max, 0, 1), 1);
    }

    private static IBrush MassBrush(double? mass) =>
        mass is null ? InspectorUi.Muted : mass.Value == 0 ? InspectorUi.Danger : InspectorUi.Ink;

    private static string ManualLine(SideDiagnosis? side)
    {
        if (side is null || !side.HasManual) return "";
        var measured = side.MeasuredMass.HasValue
            ? "приборная " + Num.Mass(side.MeasuredMass) + " т"
            : "приборная отсутствует";
        return "Ручной ввод: вручную " + Num.Mass(side.ManualMass) + " т (" + measured + ")";
    }

    private bool BothMassesKnown => _diag?.Operation.SourceMass is not null && _diag?.Operation.ReceiverMass is not null;

    public string DeltaPillText
    {
        get
        {
            if (_diag is null || !BothMassesKnown) return "Δ —";
            var op = _diag.Operation;
            var delta = op.Delta ?? 0;
            if (op.SourceMass == 0 || op.ReceiverMass == 0)
                return "Δ " + Num.Signed(delta, "+0.000;-0.000;0") + " т";
            return "Δ " + Num.Signed(delta, "+0.000;-0.000;0") + " т · " + Num.Pct(op.DeltaPct) + "%";
        }
    }

    private enum DeltaTone
    {
        Missing,
        Zero,
        Imbalance,
        Within
    }

    private DeltaTone CurrentDeltaTone
    {
        get
        {
            var op = _diag?.Operation;
            if (op is null || op.SourceMass is null || op.ReceiverMass is null) return DeltaTone.Missing;
            if (op.SourceMass == 0 || op.ReceiverMass == 0) return DeltaTone.Zero;
            return _diag!.Assessment.HasImbalance ? DeltaTone.Imbalance : DeltaTone.Within;
        }
    }

    public IBrush DeltaPillBg => CurrentDeltaTone switch
    {
        DeltaTone.Zero => InspectorUi.DangerSoft,
        DeltaTone.Imbalance => InspectorUi.WarningSoft,
        DeltaTone.Within => InspectorUi.SuccessSoft,
        _ => InspectorUi.SurfaceMuted
    };

    public IBrush DeltaPillBorder => CurrentDeltaTone switch
    {
        DeltaTone.Zero => InspectorUi.DangerBorder,
        DeltaTone.Imbalance => InspectorUi.WarningBorder,
        DeltaTone.Within => InspectorUi.SuccessBorder,
        _ => InspectorUi.Border
    };

    public IBrush DeltaPillFg => CurrentDeltaTone switch
    {
        DeltaTone.Zero => InspectorUi.Danger,
        DeltaTone.Imbalance => InspectorUi.Warning,
        DeltaTone.Within => InspectorUi.Success,
        _ => InspectorUi.Muted
    };

    public string DeltaDetailText
    {
        get
        {
            var diag = _diag;
            if (diag is null) return "";
            var op = diag.Operation;
            var src = op.SourceMass;
            var rcv = op.ReceiverMass;
            var threshold = Num.Short(diag.Options.ThresholdPct);
            if (src is null || rcv is null)
            {
                var missing = src is null && rcv is null
                    ? "нет массы источника и приёмника"
                    : src is null ? "нет массы источника" : "нет массы приёмника";
                return "Δ не рассчитана: " + missing + ".";
            }
            var delta = rcv.Value - src.Value;
            if (src == 0 || rcv == 0)
                return $"Δ = приёмник − источник: {Num.Signed(delta, "+0.000;-0.000;0")} т · есть нулевая масса, допуск {threshold}% не применяется";
            var dir = delta < 0 ? "меньше" : "больше";
            if (diag.Assessment.HasImbalance)
                return $"Приёмник {dir} источника на {Num.Mass(Math.Abs(delta))} т · допуск {threshold}% превышен";
            if (Math.Abs(delta) < 0.0005)
                return $"Массы равны · допуск {threshold}% соблюдён";
            return $"Приёмник {dir} источника на {Num.Mass(Math.Abs(delta))} т · допуск {threshold}% соблюдён";
        }
    }

    // ==================================================================== выводы

    public IReadOnlyList<InspectorFindingItem> Findings => _findings;
    public string FindingsCountText => _findings.Count.ToString();
    public bool HasNoFindings => _diag is not null && _findings.Count == 0;

    public bool HasFindingsHint
    {
        get
        {
            var diag = _diag;
            if (diag is null) return false;
            return !diag.HasPiReadings;
        }
    }

    public string FindingsHintText
    {
        get
        {
            var diag = _diag;
            if (diag is null) return "";
            var anyTag = diag.Source.HasTag || diag.Receiver.HasTag;
            if (!anyTag)
                return "У операции не указаны теги — приборное подтверждение масс невозможно. Проверьте привязку тегов, ручной ввод и аудит.";
            return "PI не прочитан: показаны только базовые выводы по массам. Нажмите «Читать PI», чтобы проверить подтверждение масс тегами.";
        }
    }

    // ==================================================================== теги и PI

    public IReadOnlyList<SideCard> Sides => _sides;

    // ==================================================================== связанные

    public IReadOnlyList<InspectorRelatedTagItem> VisibleRelatedTags => _visibleRelatedTags;
    public IReadOnlyList<InspectorRelatedOpItem> VisibleRelatedOps => _visibleRelatedOps;
    public bool HasRelated => _allRelatedTags.Count > 0 || _allRelatedOps.Count > 0;
    public bool HasNoRelated => !HasRelated;
    public bool HasRelatedTags => _allRelatedTags.Count > 0;
    public bool HasRelatedOps => _allRelatedOps.Count > 0;
    public bool IsRelatedExpanded => _isRelatedExpanded;
    public string RelatedToggleText => _isRelatedExpanded ? "Свернуть" : "Развернуть";

    public string RelatedSummary
    {
        get
        {
            var parts = new List<string>();
            if (_allRelatedTags.Count > 0) parts.Add(_allRelatedTags.Count + " " + Plural(_allRelatedTags.Count, "тег", "тега", "тегов"));
            if (_allRelatedOps.Count > 0) parts.Add(_allRelatedOps.Count + " " + Plural(_allRelatedOps.Count, "операция", "операции", "операций"));
            return string.Join(" · ", parts);
        }
    }

    public string RelatedTagsHeader => "ТЕГИ · " + _allRelatedTags.Count;
    public string RelatedOpsHeader => "ОПЕРАЦИИ · " + _allRelatedOps.Count;
    public bool HasMoreTags => _visibleRelatedTags.Count < _allRelatedTags.Count;
    public bool HasMoreOps => _visibleRelatedOps.Count < _allRelatedOps.Count;

    public string MoreTagsText
    {
        get
        {
            var n = _allRelatedTags.Count - _visibleRelatedTags.Count;
            return "Ещё " + n + " " + Plural(n, "тег", "тега", "тегов");
        }
    }

    public string MoreOpsText
    {
        get
        {
            var n = _allRelatedOps.Count - _visibleRelatedOps.Count;
            return "Ещё " + n + " " + Plural(n, "операция", "операции", "операций");
        }
    }

    // ==================================================================== аудит

    public bool IsAuditIdle => _auditState == AuditState.Idle;
    public bool IsAuditLoading => _auditState == AuditState.Loading;
    public bool IsAuditLoaded => _auditState == AuditState.Loaded;
    public bool HasAuditError => _auditState == AuditState.Error;
    public string AuditErrorText => _auditError ?? "";
    public IReadOnlyList<InspectorAuditItem> AuditItems => _auditItems;
    public bool HasAuditItems => _auditState == AuditState.Loaded && _auditItems.Count > 0;
    public bool IsAuditEmpty => _auditState == AuditState.Loaded && _auditItems.Count == 0;
    public bool HasAuditCount => _auditState == AuditState.Loaded && _auditItems.Count > 0;

    public string AuditCountText
    {
        get
        {
            var n = _auditItems.Count;
            return n + " " + Plural(n, "событие", "события", "событий");
        }
    }

    public string AuditActionText => _auditState switch
    {
        AuditState.Loading => "Загрузка…",
        AuditState.Loaded => "Обновить",
        AuditState.Error => "Повторить",
        _ => "Загрузить аудит"
    };

    public bool CanRefreshAudit => _auditState != AuditState.Loading && _currentRow is not null && _diag is not null;
    public string AuditActionTooltip => _auditState == AuditState.Loaded
        ? "Обновить журнал изменений I-OMS по этой операции"
        : "Загрузить журнал изменений I-OMS по этой операции; после загрузки он войдёт в отчёт .md";
    public bool HasAuditReportHint => _auditState == AuditState.Loaded;

    // ==================================================================== нижняя панель действий

    public string ReadPiButtonText
    {
        get
        {
            if (!_isPiReading) return "Читать PI";
            return _piTotal > 0 ? $"Читаю PI… {Math.Clamp(_piDone, 0, _piTotal)} из {_piTotal}" : "Читаю PI…";
        }
    }

    public bool CanReadPi
    {
        get
        {
            var diag = _diag;
            if (_currentRow is null || diag is null || _isPiReading || _vm.IsBusy) return false;
            return diag.Source.HasTag || diag.Receiver.HasTag;
        }
    }

    public bool CanTrend => _diag is not null && (_diag.Source.HasTag || _diag.Receiver.HasTag);
    public bool CanRelatedTrend => _diag is not null && ((_diag.Source.HasTag || _diag.Receiver.HasTag) || _diag.TagContext.RelatedTags.Count > 0);

    public string ReadPiTooltip
    {
        get
        {
            var diag = _diag;
            if (diag is null) return "";
            if (!diag.Source.HasTag && !diag.Receiver.HasTag) return "У операции не указаны теги — читать нечего.";
            if (_isPiReading) return "Идёт чтение значений PI…";
            var tail = diag.Operation.IsOpen ? " Для незакрытой операции конец — время разбора." : "";
            return "Прочитать значения тегов источника и приёмника на начало и конец операции." + tail + " Значения сохраняются в кэше и используются в разборе и отчёте.";
        }
    }

    public string TrendTooltip => CanTrend
        ? "Открыть тренд по прямым тегам операции: график, окно операции, значения и экспорт"
        : "У операции нет тегов для тренда";

    public string RelatedTrendTooltip => CanRelatedTrend
        ? "Открыть тренд по прямым и связанным тегам операции (связанные — подсказка для проверки, не подтверждение массы)"
        : "У операции и её связей нет тегов для тренда";
}

// ======================================================================== вспомогательные типы для XAML

internal sealed record Tone(IBrush Bg, IBrush Border, IBrush Fg, string Glyph);

internal static class Tones
{
    public static readonly Tone Critical = new(
        new SolidColorBrush(Palette.DangerSoft), new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Critical)),
        new SolidColorBrush(Palette.Danger), "!");
    public static readonly Tone Warning = new(
        new SolidColorBrush(Palette.WarningSoft), new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Warning)),
        new SolidColorBrush(Palette.Warning), "!");
    public static readonly Tone Success = new(
        new SolidColorBrush(Palette.SuccessSoft), new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Success)),
        new SolidColorBrush(Palette.Success), "✓");
    public static readonly Tone Info = new(
        new SolidColorBrush(Palette.InfoSoft), new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Info)),
        new SolidColorBrush(Palette.Info), "i");
    public static readonly Tone Neutral = new(
        new SolidColorBrush(Palette.SurfaceMuted), new SolidColorBrush(Palette.Border),
        new SolidColorBrush(Palette.Muted), "i");

    public static Tone For(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => Critical,
        FindingSeverity.Warning => Warning,
        FindingSeverity.Success => Success,
        _ => Info
    };
}

internal static class InspectorUi
{
    public static readonly IBrush Ink = new SolidColorBrush(Palette.Ink);
    public static readonly IBrush InkSoft = new SolidColorBrush(Palette.InkSoft);
    public static readonly IBrush Muted = new SolidColorBrush(Palette.Muted);
    public static readonly IBrush Faint = new SolidColorBrush(Palette.Faint);
    public static readonly IBrush SurfaceAlt = new SolidColorBrush(Palette.SurfaceAlt);
    public static readonly IBrush SurfaceMuted = new SolidColorBrush(Palette.SurfaceMuted);
    public static readonly IBrush Border = new SolidColorBrush(Palette.Border);
    public static readonly IBrush BorderSoft = new SolidColorBrush(Palette.BorderSoft);
    public static readonly IBrush Accent = new SolidColorBrush(Palette.Accent);
    public static readonly IBrush AccentDark = new SolidColorBrush(Palette.AccentDark);
    public static readonly IBrush AccentSoft = new SolidColorBrush(Palette.AccentSoft);
    public static readonly IBrush AccentBorder = new SolidColorBrush(Color.Parse("#B3E1E1"));
    public static readonly IBrush Danger = new SolidColorBrush(Palette.Danger);
    public static readonly IBrush DangerSoft = new SolidColorBrush(Palette.DangerSoft);
    public static readonly IBrush DangerBorder = new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Critical));
    public static readonly IBrush Warning = new SolidColorBrush(Palette.Warning);
    public static readonly IBrush WarningSoft = new SolidColorBrush(Palette.WarningSoft);
    public static readonly IBrush WarningBorder = new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Warning));
    public static readonly IBrush Success = new SolidColorBrush(Palette.Success);
    public static readonly IBrush SuccessSoft = new SolidColorBrush(Palette.SuccessSoft);
    public static readonly IBrush SuccessBorder = new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Success));
    public static readonly IBrush Info = new SolidColorBrush(Palette.Info);
    public static readonly IBrush InfoSoft = new SolidColorBrush(Palette.InfoSoft);
    public static readonly IBrush InfoBorder = new SolidColorBrush(Palette.SeverityBorderColor(FindingSeverity.Info));
    public static readonly IBrush Receiver = new SolidColorBrush(Palette.Info);
}

/// <summary>Готовые цвета/тексты строки состояния PI (пересчитываются при каждом обновлении).</summary>
internal sealed record PiView(
    string StatusText,
    string DetailText,
    string? DetailTooltip,
    IBrush TextBrush,
    IBrush StripBg,
    IBrush StripBorder,
    IBrush DotBrush,
    IBrush DetailBrush)
{
    public static readonly PiView Placeholder = new(
        "PI не прочитан", "", null, InspectorUi.InkSoft, InspectorUi.SurfaceAlt, InspectorUi.Border, InspectorUi.Faint, InspectorUi.Muted);
}

/// <summary>Один вывод в списке «Выводы».</summary>
public sealed class InspectorFindingItem
{
    public string Title { get; }
    public string Detail { get; }
    public string Recommendation { get; }
    public bool HasRecommendation { get; }
    public string Glyph { get; }
    public IBrush IconBg { get; }
    public IBrush IconFg { get; }
    public string SideText { get; }
    public bool HasSide { get; }
    public IBrush SideBg { get; }
    public IBrush SideBorder { get; }
    public IBrush SideFg { get; }

    public InspectorFindingItem(Finding finding)
    {
        Title = finding.Title;
        Detail = finding.Detail;
        Recommendation = finding.Recommendation ?? "";
        HasRecommendation = !string.IsNullOrWhiteSpace(finding.Recommendation);
        var tone = Tones.For(finding.Severity);
        Glyph = tone.Glyph;
        IconBg = tone.Bg;
        IconFg = tone.Fg;
        var isSource = finding.Side == Side.Source;
        HasSide = finding.Side is not null;
        SideText = finding.Side is null ? "" : isSource ? "ИСТОЧНИК" : "ПРИЁМНИК";
        SideBg = isSource ? InspectorUi.AccentSoft : InspectorUi.InfoSoft;
        SideBorder = isSource ? InspectorUi.AccentBorder : InspectorUi.InfoBorder;
        SideFg = isSource ? InspectorUi.AccentDark : InspectorUi.Info;
    }
}

/// <summary>Подсказка тега для стороны без тега.</summary>
public sealed class InspectorSuggestionItem
{
    public string Tag { get; }
    public string Reason { get; }
    public int Occurrences { get; }
    public Side Side { get; }
    public string DetailText { get; }
    public string ToolTipText { get; }

    public InspectorSuggestionItem(TagSuggestion suggestion)
    {
        Tag = suggestion.Tag;
        Reason = suggestion.Reason;
        Occurrences = suggestion.Occurrences;
        Side = suggestion.Side;
        var word = suggestion.Occurrences % 100 is >= 11 and <= 14
            ? "раз"
            : (suggestion.Occurrences % 10) switch { 1 => "раз", 2 or 3 or 4 => "раза", _ => "раз" };
        DetailText = $"{suggestion.Reason} · {suggestion.Occurrences} {word}";
        ToolTipText = $"Открыть тег «{suggestion.Tag}» в тренде вместе с прямыми тегами операции. Это подсказка по другим операциям объекта, а не подтверждение массы.";
    }
}

/// <summary>Карточка одной стороны операции в блоке «Теги и PI».</summary>
public sealed class SideCard
{
    public const string KindTooltipText =
        "Тип тега определён по имени (эвристика). Суточный сумматор (Q_…SUM…, Q_…DAY…) ожидается растущим; масса резервуара (M_R…, M_E…, M_LINEREZ…, MASS…) и уровень резервуара у источника снижаются, у приёмника растут; для другого тега (давление, температура, мгновенный расход и т.п.) направление не проверяется, сравнивается модуль изменения.";

    private readonly SideDiagnosis _side;

    public string RoleLabel { get; }
    public IBrush RoleBrush { get; }
    public IBrush RoleSoftBrush { get; }
    public IBrush RoleBorderBrush { get; }
    public bool HasTag { get; }
    public bool ShowMissingTag => !HasTag;
    public string TagText { get; }
    public string TagTooltip { get; }
    public string KindLabel { get; }
    public string KindTooltip => KindTooltipText;

    public IReadOnlyList<InspectorSuggestionItem> Suggestions { get; }
    public bool HasSuggestions => Suggestions.Count > 0;
    public bool ShowNoSuggestionsNote => !HasTag && Suggestions.Count == 0;

    public bool ShowMassRows => HasTag;
    public string MassRowText { get; }
    public IBrush MassRowBrush { get; }
    public bool HasManualRow { get; }
    public string ManualRowText { get; }

    public bool ShowBoundaryRows { get; }
    public string StartLabel { get; }
    public string EndLabel { get; }
    public string StartValueText { get; }
    public IBrush StartValueBrush { get; }
    public string StartNoteText { get; }
    public bool IsStartNoteVisible { get; }
    public IBrush StartNoteBrush { get; }
    public string EndValueText { get; }
    public IBrush EndValueBrush { get; }
    public string EndNoteText { get; }
    public bool IsEndNoteVisible { get; }
    public IBrush EndNoteBrush { get; }

    public bool ShowDeltaRows { get; }
    public string DeltaRowText { get; }
    public IBrush DeltaRowBrush { get; }
    public string ExpectedRowText { get; }
    public IBrush ExpectedRowBrush { get; }
    public string MassMinusRowText { get; }
    public IBrush MassMinusRowBrush { get; }

    public bool ShowStatusFooter { get; }
    public string StatusGlyph { get; }
    public IBrush StatusBg { get; }
    public IBrush StatusBorder { get; }
    public IBrush StatusFg { get; }
    public string StatusLabel { get; }
    public string StatusDetail { get; }
    public bool ShowReadLink { get; }

    public SideCard(SideDiagnosis side, DiagnosisOptions options, IReadOnlyList<InspectorSuggestionItem> suggestions, Operation op)
    {
        _side = side;
        Suggestions = suggestions;
        var isSource = side.Side == Side.Source;
        RoleLabel = isSource ? "ИСТОЧНИК" : "ПРИЁМНИК";
        RoleBrush = isSource ? InspectorUi.AccentDark : InspectorUi.Info;
        RoleSoftBrush = isSource ? InspectorUi.AccentSoft : InspectorUi.InfoSoft;
        RoleBorderBrush = isSource ? InspectorUi.AccentBorder : InspectorUi.InfoBorder;

        var tag = side.Tag?.Trim();
        HasTag = !string.IsNullOrWhiteSpace(tag);
        TagText = tag ?? "";
        TagTooltip = HasTag ? "Тег: " + TagText : "Тег стороны не указан";
        KindLabel = side.TagKindLabel;

        // ---- масса стороны ----
        MassRowText = side.Mass.HasValue ? Num.Mass(side.Mass) + " т" : "—";
        MassRowBrush = side.Mass is null ? InspectorUi.Muted : side.Mass.Value == 0 ? InspectorUi.Danger : InspectorUi.Ink;
        HasManualRow = side.HasManual;
        if (side.HasManual)
        {
            var measured = side.MeasuredMass.HasValue ? "приборная " + Num.Mass(side.MeasuredMass) + " т" : "приборная отсутствует";
            ManualRowText = measured + " → вручную " + Num.Mass(side.ManualMass) + " т";
        }
        else
        {
            ManualRowText = "";
        }

        // ---- границы ----
        var opStartDate = op.Start > DateTime.MinValue ? op.Start.Date : side.StartMoment.Date;
        ShowBoundaryRows = HasTag && side.State != SideTagState.NotRead;
        StartLabel = "Начало · " + BoundaryTime(side.StartMoment, opStartDate);
        EndLabel = op.IsOpen
            ? "Конец · " + BoundaryTime(side.EndMoment, opStartDate) + " (разбор)"
            : "Конец · " + BoundaryTime(side.EndMoment, opStartDate);

        var startView = ReadingView(side.StartReading, side.StartMoment, options);
        StartValueText = startView.Value;
        StartValueBrush = startView.ValueBrush;
        StartNoteText = startView.Note;
        IsStartNoteVisible = startView.Note.Length > 0;
        StartNoteBrush = startView.NoteBrush;

        var endView = ReadingView(side.EndReading, side.EndMoment, options);
        EndValueText = endView.Value;
        EndValueBrush = endView.ValueBrush;
        EndNoteText = endView.Note;
        IsEndNoteVisible = endView.Note.Length > 0;
        EndNoteBrush = endView.NoteBrush;

        // ---- расчётные строки ----
        ShowDeltaRows = HasTag && side.SignedTagDelta.HasValue;
        DeltaRowText = InspectorViewModel.Signed3(side.SignedTagDelta);
        DeltaRowBrush = side.State is SideTagState.ResetSuspected or SideTagState.DirectionAnomaly ? InspectorUi.Warning : InspectorUi.Ink;

        if (side.ExpectedTagDelta.HasValue)
        {
            ExpectedRowText = "+" + Num.Mass(side.ExpectedTagDelta.Value) + " т";
            ExpectedRowBrush = InspectorUi.Ink;
        }
        else if (side.State == SideTagState.ResetSuspected)
        {
            ExpectedRowText = "недействительно (сброс)";
            ExpectedRowBrush = InspectorUi.Warning;
        }
        else
        {
            ExpectedRowText = "—";
            ExpectedRowBrush = InspectorUi.Muted;
        }

        if (side.MassMinusExpected.HasValue)
        {
            MassMinusRowText = InspectorViewModel.Signed3(side.MassMinusExpected);
            MassMinusRowBrush = side.State switch
            {
                SideTagState.Confirmed => InspectorUi.Success,
                SideTagState.Inconsistent => side.Findings.Any(f => f.Severity == FindingSeverity.Critical) ? InspectorUi.Danger : InspectorUi.Warning,
                SideTagState.TagUnchanged => InspectorUi.Warning,
                _ => InspectorUi.Ink
            };
        }
        else
        {
            MassMinusRowText = "—";
            MassMinusRowBrush = InspectorUi.Muted;
        }

        // ---- статус ----
        ShowStatusFooter = HasTag;
        ShowReadLink = side.State == SideTagState.NotRead;
        var tone = ToneFor(side);
        StatusGlyph = tone.Glyph;
        StatusBg = tone.Bg;
        StatusBorder = tone.Border;
        StatusFg = tone.Fg;
        StatusLabel = string.IsNullOrWhiteSpace(side.StatusLabel) ? "—" : side.StatusLabel;
        if (side.State == SideTagState.NotRead)
        {
            StatusDetail = $"Значения на {BoundaryTime(side.StartMoment, opStartDate)} и {BoundaryTime(side.EndMoment, opStartDate)} не запрашивались.";
        }
        else
        {
            StatusDetail = side.StatusDetail;
        }
    }

    private static Tone ToneFor(SideDiagnosis side)
    {
        // Устаревшее, но формально подтверждённое значение подсвечиваем янтарным: доверять ему без оговорки нельзя.
        if (side.IsStale && side.State == SideTagState.Confirmed) return Tones.Warning;
        return side.State switch
        {
            SideTagState.Confirmed => Tones.Success,
            SideTagState.ResetSuspected => Tones.Warning,
            SideTagState.DirectionAnomaly => Tones.Warning,
            SideTagState.TagUnchanged => Tones.Warning,
            SideTagState.Inconsistent => side.Findings.Any(f => f.Severity == FindingSeverity.Critical) ? Tones.Critical : Tones.Warning,
            SideTagState.ReadError => Tones.Critical,
            SideTagState.NoData => Tones.Info,
            _ => Tones.Neutral
        };
    }

    private static string BoundaryTime(DateTime moment, DateTime referenceDate)
    {
        if (moment == default) return "—";
        return moment.Date == referenceDate ? moment.ToString("HH:mm:ss") : moment.ToString("dd.MM HH:mm:ss");
    }

    private readonly record struct ReadingVm(string Value, IBrush ValueBrush, string Note, IBrush NoteBrush);

    private static ReadingVm ReadingView(PiReading? reading, DateTime requested, DiagnosisOptions options)
    {
        if (reading is null)
            return new ReadingVm("—", InspectorUi.Muted, "не запрашивалось", InspectorUi.Muted);
        if (!reading.Ok)
            return new ReadingVm("ошибка PI", InspectorUi.Danger, "", InspectorUi.Muted);
        if (!reading.Value.HasValue)
            return new ReadingVm("нет значения", InspectorUi.Warning, "", InspectorUi.Muted);

        var value = Num.Mass(reading.Value.Value) + " т";
        var archive = reading.ArchiveTime;
        if (archive.HasValue && archive.Value != requested)
        {
            var archiveText = archive.Value.Date == requested.Date
                ? archive.Value.ToString("HH:mm:ss")
                : archive.Value.ToString("dd.MM HH:mm:ss");
            var age = requested - archive.Value;
            if (reading.IsStale(options.StaleAfter) && age > TimeSpan.Zero)
                return new ReadingVm(value, InspectorUi.Ink, $"архив {archiveText} · устарело на {InspectorViewModel.AgeText(age)}", InspectorUi.Warning);
            return new ReadingVm(value, InspectorUi.Ink, "архив " + archiveText, InspectorUi.Muted);
        }
        return new ReadingVm(value, InspectorUi.Ink, "", InspectorUi.Muted);
    }
}

public sealed class InspectorRelatedTagItem
{
    public string Tag { get; }
    public int Depth { get; }
    public string DepthText { get; }
    public string Reason { get; }
    public IBrush SeriesBrush { get; }
    public string Tooltip { get; }

    public InspectorRelatedTagItem(RelatedTag tag)
    {
        Tag = tag.Tag;
        Depth = tag.Depth;
        DepthText = tag.Depth + " " + (tag.Depth == 1 ? "шаг" : tag.Depth is >= 2 and <= 4 ? "шага" : "шагов");
        Reason = tag.Reason;
        SeriesBrush = Palette.SeriesBrush(tag.Tag);
        Tooltip = $"Связанный тег {tag.Tag} (глубина {tag.Depth}): {tag.Reason}. Связь через другие операции — подсказка для тренда, а не подтверждение массы.";
    }
}

public sealed class InspectorRelatedOpItem
{
    public string Key { get; }
    public string RouteText { get; }
    public string TimeText { get; }
    public string SharedText { get; }
    public string Tooltip { get; }
    public IBrush DotBrush { get; }

    public InspectorRelatedOpItem(RelatedOperation related, OperationRow? row, DateTime referenceDate)
    {
        var op = related.Operation;
        Key = op.Key;
        var source = string.IsNullOrWhiteSpace(op.SourceName) ? "источник" : op.SourceName.Trim();
        var receiver = string.IsNullOrWhiteSpace(op.ReceiverName) ? "приёмник" : op.ReceiverName.Trim();
        RouteText = source + " → " + receiver;
        TimeText = FormatSpan(op, referenceDate);
        var tags = related.SharedTags is { Count: > 0 } ? string.Join(", ", related.SharedTags) : "";
        SharedText = tags.Length > 0 ? "общие теги: " + tags : "";
        var depthText = related.Depth + " " + (related.Depth == 1 ? "шаг" : related.Depth is >= 2 and <= 4 ? "шага" : "шагов");
        Tooltip = $"{RouteText} · {TimeText} · связь: {depthText}" + (tags.Length > 0 ? " · общие теги: " + tags : "") + ". Нажмите, чтобы открыть разбор этой операции.";
        DotBrush = row is null
            ? InspectorUi.Faint
            : row.IsAttention ? new SolidColorBrush(Palette.SeverityColor(row.Severity))
            : row.HasAnyFlag ? InspectorUi.Info
            : InspectorUi.Faint;
    }

    private static string FormatSpan(Operation op, DateTime referenceDate)
    {
        if (op.Start <= DateTime.MinValue) return "—";
        var start = op.Start.Date == referenceDate ? op.Start.ToString("HH:mm") : op.Start.ToString("dd.MM HH:mm");
        if (op.End is not { } end) return start + "–не закрыта";
        var endText = end.Date == op.Start.Date ? end.ToString("HH:mm") : end.ToString("dd.MM HH:mm");
        return start + "–" + endText;
    }
}

public sealed class InspectorAuditItem
{
    public string TimeText { get; }
    public string ActionText { get; }
    public string PersonText { get; }
    public string ObjectText { get; }
    public string Changeset { get; }
    public bool HasChangeset { get; }
    public string Tooltip { get; }
    public IBrush DotBrush { get; }

    public InspectorAuditItem(AuditEntry entry, DateTime referenceDate)
    {
        var time = entry.ActionTime;
        TimeText = time.HasValue
            ? (time.Value.Date == referenceDate ? time.Value.ToString("HH:mm:ss") : time.Value.ToString("dd.MM HH:mm:ss"))
            : "время не указано";
        ActionText = string.IsNullOrWhiteSpace(entry.ActionType) ? "Действие не указано" : entry.ActionType.Trim();
        var user = string.IsNullOrWhiteSpace(entry.UserName) ? "не указан" : entry.UserName.Trim();
        var obj = string.IsNullOrWhiteSpace(entry.ObjectId) ? "не указан" : entry.ObjectId.Trim();
        PersonText = "Пользователь: " + user;
        ObjectText = "Объект: " + obj;
        Changeset = OneLine(entry.Changeset);
        HasChangeset = Changeset.Length > 0;
        Tooltip = $"Время: {(time.HasValue ? time.Value.ToString("dd.MM.yyyy HH:mm:ss") : "не указано")}\nДействие: {ActionText}\nПользователь: {user}\nОбъект: {obj}" +
                  (HasChangeset ? "\nИзменения: " + Changeset : "");
        var action = ActionText.ToLowerInvariant();
        DotBrush = action.Contains("ручн") ? InspectorUi.Warning
            : action.Contains("создан") ? InspectorUi.Accent
            : action.Contains("закры") ? InspectorUi.Success
            : InspectorUi.Faint;
    }

    private static string OneLine(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
}
