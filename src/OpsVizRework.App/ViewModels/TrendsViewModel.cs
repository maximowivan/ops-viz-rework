using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Controls;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;
using OpsVizRework.Services;

namespace OpsVizRework.ViewModels;

public enum TrendTagChange
{
    Visibility,
    Axis
}

/// <summary>Кэш кистей для элементов страницы тренда (создаются один раз на цвет).</summary>
internal static class TrendBrushes
{
    private static readonly Dictionary<Color, IBrush> Cache = new();

    public static IBrush Of(Color color)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(color, out var brush)) return brush;
            brush = new SolidColorBrush(color);
            Cache[color] = brush;
            return brush;
        }
    }

    public static IBrush Hex(string hex) => Of(Color.Parse(hex));

    public static readonly IBrush Ink = Hex("#14212B");
    public static readonly IBrush Soft = Hex("#35485A");
    public static readonly IBrush Muted = Hex("#6B7A89");
    public static readonly IBrush Faint = Hex("#9AA7B4");
    public static readonly IBrush Danger = Hex("#C93636");
    public static readonly IBrush DangerDark = Hex("#A72525");
    public static readonly IBrush Warning = Hex("#B86E00");
    public static readonly IBrush WarningText = Hex("#9A5B00");
    public static readonly IBrush AmberText = Hex("#B45309");
    public static readonly IBrush Success = Hex("#157A54");
    public static readonly IBrush AccentDark = Hex("#086F73");
    public static readonly IBrush Accent = Hex("#0B8A8F");
    public static readonly IBrush White = Hex("#FFFFFF");
    public static readonly IBrush RowEven = Hex("#FFFFFF");
    public static readonly IBrush RowOdd = Hex("#FAFCFD");
    public static readonly IBrush DangerSoft = Hex("#FDECEB");
    public static readonly IBrush WarningSoft = Hex("#FFF4E0");
    public static readonly IBrush InfoSoft = Hex("#EAF0FB");
    public static readonly IBrush SurfaceAlt = Hex("#F7F9FB");
}

/// <summary>Строка списка тегов в боковой панели тренда: видимость, ось, роль, состояние чтения.</summary>
public sealed class TrendTagVm : ObservableObject
{
    private readonly Action<TrendTagVm, TrendTagChange> _changed;
    private bool _suppress;
    private bool _isVisible;
    private TrendAxis _axis;
    private bool _canChangeAxis;
    private string _statusText = "не загружено";
    private IBrush _statusBrush = TrendBrushes.Muted;
    private string _statusToolTip = "Значения ещё не прочитаны из PI.";

    public TrendTagVm(string tag, string role, Color color, TrendAxis axis, Action<TrendTagVm, TrendTagChange> changed)
    {
        Tag = tag;
        Role = role;
        Color = color;
        ColorBrush = TrendBrushes.Of(color);
        _changed = changed;
        _axis = axis;
        RoleLabel = role.Length == 0 ? "тег" : role;
        var (bg, fg) = ColorForRole(role);
        RoleBackground = TrendBrushes.Of(bg);
        RoleForeground = TrendBrushes.Of(fg);
        var kind = TagSemantics.Infer(tag);
        KindLabel = TagSemantics.KindLabel(kind);
        KindShort = TagSemantics.KindShort(kind);
        TagToolTip = tag + "\n" + KindLabel + (role.Length > 0 ? " · " + role : "");
    }

    public string Tag { get; }
    public string Role { get; }
    public string RoleLabel { get; }
    public Color Color { get; }
    public IBrush ColorBrush { get; }
    public IBrush RoleBackground { get; }
    public IBrush RoleForeground { get; }
    public string KindLabel { get; }
    public string KindShort { get; }
    public string TagToolTip { get; }

    // ---- состояние чтения (обновляется только из TrendsViewModel)
    internal bool IsLoaded { get; private set; }
    internal bool HasValues { get; private set; }
    internal int PointCount { get; private set; }
    internal int ValueCount { get; private set; }
    internal string? Error { get; private set; }
    internal bool OverLimit { get; private set; }
    /// <summary>Тег уже пытались прочитать в текущем контексте: при &gt;24 тегах ошибки не должны занимать все слоты лимита.</summary>
    internal bool WasAttempted { get; private set; }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RowBackground));
            OnPropertyChanged(nameof(RowBorderBrush));
            OnPropertyChanged(nameof(NameBrush));
            if (!_suppress) _changed(this, TrendTagChange.Visibility);
        }
    }

    public TrendAxis Axis
    {
        get => _axis;
        set
        {
            if (_axis == value) return;
            _axis = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLeftAxis));
            OnPropertyChanged(nameof(IsRightAxis));
            OnPropertyChanged(nameof(AxisLabel));
            OnPropertyChanged(nameof(AxisToolTip));
            if (!_suppress) _changed(this, TrendTagChange.Axis);
        }
    }

    public bool IsLeftAxis => _axis == TrendAxis.Left;
    public bool IsRightAxis => _axis == TrendAxis.Right;
    public string AxisLabel => _axis == TrendAxis.Left ? "Л" : "П";
    public string AxisToolTip => _axis == TrendAxis.Left
        ? "Левая ось Y. Нажмите, чтобы перенести серию на правую ось."
        : "Правая ось Y. Нажмите, чтобы перенести серию на левую ось.";

    public bool CanChangeAxis
    {
        get => _canChangeAxis;
        set
        {
            if (_canChangeAxis == value) return;
            _canChangeAxis = value;
            OnPropertyChanged();
        }
    }

    public IBrush NameBrush => _isVisible ? TrendBrushes.Ink : TrendBrushes.Muted;
    public IBrush RowBackground => _isVisible ? TrendBrushes.Of(Color.Parse("#F7FAFC")) : Brushes.Transparent;
    public IBrush RowBorderBrush => _isVisible ? TrendBrushes.Of(Color.Parse("#DDE7EC")) : TrendBrushes.Of(Color.Parse("#EEF2F5"));

    public string StatusText => _statusText;
    public IBrush StatusBrush => _statusBrush;
    public string StatusToolTip => _statusToolTip;

    internal void SetVisibleSilently(bool visible)
    {
        _suppress = true;
        try { IsVisible = visible; }
        finally { _suppress = false; }
    }

    internal void SetLoaded(PiSeries series)
    {
        IsLoaded = true;
        Error = string.IsNullOrWhiteSpace(series.Error) ? null : series.Error.Trim();
        HasValues = series.HasValues;
        PointCount = series.Points.Count;
        ValueCount = series.Points.Count(p => p.Value.HasValue);
        OverLimit = false;
        WasAttempted = true;
        RefreshStatus();
    }

    internal void SetError(string error)
    {
        IsLoaded = false;
        Error = string.IsNullOrWhiteSpace(error) ? "ошибка чтения" : error.Trim();
        HasValues = false;
        PointCount = 0;
        ValueCount = 0;
        OverLimit = false;
        WasAttempted = true;
        RefreshStatus();
    }

    internal void ResetState()
    {
        IsLoaded = false;
        Error = null;
        HasValues = false;
        PointCount = 0;
        ValueCount = 0;
        OverLimit = false;
        WasAttempted = false;
        RefreshStatus();
    }

    internal void SetOverLimit(bool overLimit)
    {
        if (OverLimit == overLimit) return;
        OverLimit = overLimit;
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        string text;
        IBrush brush;
        string tip;
        if (!string.IsNullOrWhiteSpace(Error))
        {
            text = "ошибка: " + ShortError(Error!);
            brush = TrendBrushes.Danger;
            tip = "Ошибка чтения тега из PI:\n" + Error;
        }
        else if (IsLoaded)
        {
            tip = $"Архивных записей: {PointCount}, из них со значением: {ValueCount}.";
            if (!HasValues)
            {
                text = PointCount == 0 ? "нет записей" : "нет значений";
                brush = TrendBrushes.Warning;
                tip += "\nВ ответе PI нет числовых значений по этому тегу.";
            }
            else
            {
                text = $"загружено {PointCount} {Plural(PointCount, "запись", "записи", "записей")}";
                brush = TrendBrushes.Success;
            }
            if (OverLimit)
            {
                text += " · не обновлён";
                brush = TrendBrushes.Warning;
                tip += $"\nPI читает не более {PiReadingService.MaxTrendTags} тегов за один запрос: тег не попал в лимит обновления, показаны прежние значения. Нажмите «Дочитать из PI».";
            }
        }
        else if (OverLimit)
        {
            text = $"лимит {PiReadingService.MaxTrendTags} тега за запрос";
            brush = TrendBrushes.Warning;
            tip = $"PI читает не более {PiReadingService.MaxTrendTags} тегов за один запрос. Нажмите «Дочитать из PI», чтобы прочитать оставшиеся видимые теги.";
        }
        else
        {
            text = "не загружено";
            brush = TrendBrushes.Muted;
            tip = "Значения ещё не прочитаны из PI. Нажмите «Читать из PI» или «Дочитать из PI» в панели тегов сверху.";
        }
        _statusText = text;
        _statusBrush = brush;
        _statusToolTip = tip;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusToolTip));
    }

    private static string ShortError(string error)
    {
        var line = error.Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length <= 38 ? line : line[..37] + "…";
    }

    private static (Color Background, Color Foreground) ColorForRole(string role) => role switch
    {
        "источник" => (Color.Parse("#E2F4F4"), Color.Parse("#086F73")),
        "приёмник" => (Color.Parse("#EAF0FB"), Color.Parse("#2E5FB2")),
        "связанный" => (Color.Parse("#F1EAFE"), Color.Parse("#6D28D9")),
        _ => (Color.Parse("#EEF2F6"), Color.Parse("#6B7A89"))
    };

    internal static string Plural(int n, string one, string few, string many)
    {
        var mod100 = Math.Abs(n) % 100;
        var mod10 = Math.Abs(n) % 10;
        if (mod100 is >= 11 and <= 14) return many;
        return mod10 switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }
}

/// <summary>Сообщение под графиком: ошибка чтения тега, недоступность PI, лимит тегов, лог провайдера.</summary>
public sealed class TrendMessageVm
{
    public TrendMessageVm(string text, string toolTip, IBrush background, IBrush foreground, IBrush dotBrush)
    {
        Text = text;
        ToolTip = toolTip;
        Background = background;
        Foreground = foreground;
        DotBrush = dotBrush;
    }

    public string Text { get; }
    public string ToolTip { get; }
    public IBrush Background { get; }
    public IBrush Foreground { get; }
    public IBrush DotBrush { get; }

    public static TrendMessageVm Error(string text, string toolTip) =>
        new(text, string.IsNullOrWhiteSpace(toolTip) ? text : toolTip, TrendBrushes.DangerSoft, TrendBrushes.DangerDark, TrendBrushes.Danger);

    public static TrendMessageVm Warning(string text, string toolTip) =>
        new(text, string.IsNullOrWhiteSpace(toolTip) ? text : toolTip, TrendBrushes.WarningSoft, TrendBrushes.WarningText, TrendBrushes.Warning);

    public static TrendMessageVm Info(string text, string toolTip) =>
        new(text, string.IsNullOrWhiteSpace(toolTip) ? text : toolTip, TrendBrushes.SurfaceAlt, TrendBrushes.Soft, TrendBrushes.Of(Color.Parse("#2E5FB2")));
}

public sealed class TrendTableColumnVm
{
    public TrendTableColumnVm(string tag, string header, IBrush brush, double width)
    {
        Tag = tag;
        Header = header;
        Brush = brush;
        Width = width;
    }

    public string Tag { get; }
    public string Header { get; }
    public IBrush Brush { get; }
    public double Width { get; }
}

public sealed class TrendTableCellVm
{
    public TrendTableCellVm(string text, IBrush foreground, string toolTip, double width)
    {
        Text = text;
        Foreground = foreground;
        ToolTip = toolTip;
        Width = width;
    }

    public string Text { get; }
    public IBrush Foreground { get; }
    public string ToolTip { get; }
    public double Width { get; }
}

public sealed class TrendTableRowVm
{
    public TrendTableRowVm(string timeText, string timeToolTip, IReadOnlyList<TrendTableCellVm> cells, IBrush background)
    {
        TimeText = timeText;
        TimeToolTip = timeToolTip;
        Cells = cells;
        Background = background;
    }

    public string TimeText { get; }
    public string TimeToolTip { get; }
    public IReadOnlyList<TrendTableCellVm> Cells { get; }
    public IBrush Background { get; }
}

/// <summary>Элемент внешней панели readout под графиком (обновляется в точке курсора).</summary>
public sealed class TrendReadoutItemVm : ObservableObject
{
    private string _valueText = "";
    private IBrush _valueBrush = TrendBrushes.Muted;
    private string _noteText = "";
    private IBrush _noteBrush = TrendBrushes.Muted;

    public TrendReadoutItemVm(string tag, Color color)
    {
        Tag = tag;
        ColorBrush = TrendBrushes.Of(color);
        ShortTag = TrendChart.ShortTag(tag, 30);
        ToolTip = tag + "\n" + TagSemantics.KindLabel(TagSemantics.Infer(tag));
    }

    public string Tag { get; }
    public string ShortTag { get; }
    public IBrush ColorBrush { get; }
    public string ToolTip { get; }
    public string ValueText => _valueText;
    public IBrush ValueBrush => _valueBrush;
    public string NoteText => _noteText;
    public IBrush NoteBrush => _noteBrush;
    public bool HasNote => _noteText.Length > 0;

    internal void Update(TrendCursorValue value, string note, IBrush noteBrush)
    {
        var vt = value.HasValue ? Num.Mass(value.Value) + " т" : "нет данных";
        var vb = value.HasValue ? TrendBrushes.Ink : TrendBrushes.Muted;
        if (_valueText != vt) { _valueText = vt; OnPropertyChanged(nameof(ValueText)); }
        if (!ReferenceEquals(_valueBrush, vb)) { _valueBrush = vb; OnPropertyChanged(nameof(ValueBrush)); }
        if (_noteText != note) { _noteText = note; OnPropertyChanged(nameof(NoteText)); OnPropertyChanged(nameof(HasNote)); }
        if (!ReferenceEquals(_noteBrush, noteBrush)) { _noteBrush = noteBrush; OnPropertyChanged(nameof(NoteBrush)); }
    }
}

public sealed record TrendCsvData(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows);

/// <summary>
/// Состояние страницы «Тренды»: контекст запроса (теги/роли/период/окно операции), список тегов
/// с видимостью и осью, прочитанные серии, сообщения об ошибках, readout курсора, таблица значений,
/// CSV и фоновое чтение из PI с прогрессом/отменой.
/// </summary>
public sealed class TrendsViewModel : ObservableObject
{
    private const string RoleSource = "источник";
    private const string RoleReceiver = "приёмник";
    private const string RoleRelated = "связанный";
    public const double TimeColumnWidth = 154;
    public const double TagColumnMinWidth = 200;
    // Таблица теперь во всю ширину страницы (панель тегов сверху): при 2–4 тегах
    // колонки растягиваются на всё свободное место, а не оставляют пустую правую часть.
    public const double TagColumnMaxWidth = 900;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly MainViewModel _main;
    private readonly List<TrendTagVm> _tags = new();
    private readonly Dictionary<string, PiSeries> _series = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<TrendTagVm> _filteredTags = new();
    private readonly ObservableCollection<TrendMessageVm> _messages = new();
    private readonly ObservableCollection<TrendTableColumnVm> _tableColumns = new();
    private readonly ObservableCollection<TrendTableRowVm> _tableRows = new();
    private readonly ObservableCollection<TrendReadoutItemVm> _readoutItems = new();

    private DataSnapshot? _snapshot;
    private TrendRequest? _request;
    private bool _hasRequest;
    private bool _initializing;
    private int _appliedSerial = int.MinValue;
    private int _requestVersion;

    private TrendChartMode _mode = TrendChartMode.Combined;
    private DateTime _fullFrom = DateTime.Today.AddHours(11);
    private DateTime _fullTo = DateTime.Today.AddHours(15);
    private DateTime? _windowStart;
    private DateTime? _windowEnd;
    private bool _windowOpen;

    private string? _providerName;
    private string? _providerLog;
    private string? _providerError;
    private string? _unexpectedError;

    private CancellationTokenSource? _cts;
    private int _readVersion;
    private bool _isBusy;
    private bool _cancelRequested;
    private double _progressValue;
    private string _progressText = "";

    private string _searchText = "";
    private bool _hasMessages;
    private string _readButtonText = "Читать из PI";
    private string _readButtonToolTip = "";
    private bool _canRead;
    private bool _canCancel;
    private bool _canExportCsv;

    private string _titleText = "";
    private string _contextText = "";
    private string _contextToolTip = "";
    private string _emptyTitle = "Постройте тренд по тегам операции";
    private string _emptyBody = "";
    private bool _hasCurrentOperation;
    private bool _hasMarkedOperations;
    private int _markedCount;
    private string _markedButtonText = "Отмеченные";
    private string _markedEmptyButtonText = "Теги отмеченных";
    private bool _showHeaderCurrentOp;
    private bool _showHeaderMarked;
    private bool _showEmptyNoActionsHint = true;

    private string _providerLine = "";
    private string _providerToolTip = "";
    private IBrush _providerBrush = TrendBrushes.Soft;

    private string _zoomText = "";
    private string _zoomToolTip = "";
    private bool _isZoomed;

    private bool _hasCursor;
    private string _cursorTimeText = "";

    private double _tableWidth = TimeColumnWidth + TagColumnMinWidth;
    private double _tableFillWidth;
    private bool _hasTable;
    private string _tableHint = "";
    private string _tableSummary = "";

    public TrendsViewModel(MainViewModel main)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _snapshot = main.Snapshot;
        main.TrendRequested += OnTrendRequested;
        main.PageChanged += OnPageChanged;
        main.DataChanged += OnDataChanged;
        main.SettingsChanged += OnSettingsChanged;
        main.SelectionChanged += OnSelectionChanged;
        main.MarksChanged += OnMarksChanged;
        RefreshAvailability();
        UpdateEmptyTexts();
        UpdateProviderProperties();
        TryAdoptPendingTrend();
    }

    // ------------------------------------------------------------------ события для страницы

    /// <summary>Запрос применён/сброшен (в т.ч. при смене набора данных) — странице нужно обновить раскладку.</summary>
    public event Action? RequestChanged;

    /// <summary>Изменилось что-либо, влияющее на график/легенду/высоту: видимость, ось, серии, режим, окно, busy.</summary>
    public event Action? ChartInvalidated;

    // ------------------------------------------------------------------ свойства для биндингов

    public bool HasRequest => _hasRequest;
    public bool IsEmptyState => !_hasRequest;
    public bool IsDemo => _main.IsDemo;
    public int RequestVersion => _requestVersion;
    public bool HasWindow => _windowStart is not null && _windowEnd is not null;
    public IReadOnlyList<TrendTagVm> Tags => _tags;

    public DateTime FullFrom => _fullFrom;
    public DateTime FullTo => _fullTo;
    public DateTime? WindowStart => _windowStart;
    public DateTime? WindowEnd => _windowEnd;
    public bool WindowIsOpen => _windowOpen;

    public string TitleText => _titleText;
    public string ContextText => _contextText;
    public string ContextToolTip => _contextToolTip;
    public string EmptyTitle => _emptyTitle;
    public string EmptyBody => _emptyBody;

    public bool HasCurrentOperation => _hasCurrentOperation;
    public bool HasMarkedOperations => _hasMarkedOperations;
    public int MarkedCount => _markedCount;
    public string MarkedButtonText => _markedButtonText;
    public string MarkedEmptyButtonText => _markedEmptyButtonText;
    public bool ShowHeaderCurrentOp => _showHeaderCurrentOp;
    public bool ShowHeaderMarked => _showHeaderMarked;
    public bool ShowEmptyNoActionsHint => _showEmptyNoActionsHint;

    public TrendChartMode Mode => _mode;
    public bool IsCombined => _mode == TrendChartMode.Combined;
    public bool IsPanels => _mode == TrendChartMode.Panels;
    public string ModeHint => _mode == TrendChartMode.Combined
        ? "Совмещённый режим: одна ось X, слева и справа — независимые шкалы Y. Ось серии переключается кнопками «Л»/«П» в списке тегов."
        : "Режим панелей: у каждого видимого тега своя панель и шкала Y, общая ось X и синхронное перекрестие.";

    public bool IsBusy => _isBusy;
    public bool CanRead => _canRead;
    public bool CanCancel => _canCancel;
    public double ProgressValue => _progressValue;
    public string ProgressText => _progressText;
    public bool HasProgressText => _progressText.Length > 0;
    public string ReadButtonText => _readButtonText;
    public string ReadButtonToolTip => _readButtonToolTip;
    public bool CanExportCsv => _canExportCsv;

    public string TagsHeader => $"ТЕГИ ({_tags.Count})";
    public string VisibleSummary => _tags.Count == 0 ? "" : $"видно {_tags.Count(t => t.IsVisible)} из {_tags.Count}";
    public int VisibleTagCount => _tags.Count(t => t.IsVisible);
    public string TagsSummaryText
    {
        get
        {
            if (_tags.Count == 0) return "";
            var visible = _tags.Where(t => t.IsVisible).ToList();
            if (visible.Count == 0) return "Нет видимых тегов — включите теги в панели сверху.";
            var loaded = visible.Count(IsLoadedOk);
            return $"Видимо: {visible.Count} из {_tags.Count} · загружено: {loaded}";
        }
    }

    public ObservableCollection<TrendTagVm> FilteredTags => _filteredTags;
    public bool HasFilteredTags => _filteredTags.Count > 0;
    public bool NoFilteredTags => _filteredTags.Count == 0 && _tags.Count > 0;
    public string FilteredEmptyText => "Теги не найдены — измените запрос поиска.";

    public string SearchText
    {
        get => _searchText;
        set
        {
            var next = value ?? "";
            if (!SetProperty(ref _searchText, next)) return;
            RebuildFilteredTags();
        }
    }

    public string ProviderLine => _providerLine;
    public string ProviderToolTip => _providerToolTip;
    public IBrush ProviderBrush => _providerBrush;

    public ObservableCollection<TrendMessageVm> Messages => _messages;
    public bool HasMessages => _hasMessages;

    public string ZoomText => _zoomText;
    public string ZoomToolTip => _zoomToolTip;
    public bool IsZoomed => _isZoomed;

    public bool HasCursor => _hasCursor;
    public bool NoCursor => !_hasCursor;
    public string CursorTimeText => _cursorTimeText;
    public ObservableCollection<TrendReadoutItemVm> ReadoutItems => _readoutItems;

    public ObservableCollection<TrendTableColumnVm> TableColumns => _tableColumns;
    public ObservableCollection<TrendTableRowVm> TableRows => _tableRows;
    public double TableWidth => _tableWidth;
    public bool HasTable => _hasTable;
    public bool NoTable => !_hasTable;
    public string TableHint => _tableHint;
    public string TableSummary => _tableSummary;

    // ------------------------------------------------------------------ обработка событий MainViewModel

    private void OnTrendRequested()
    {
        TryAdoptPendingTrend();
        RefreshAvailability();
    }

    private void OnPageChanged()
    {
        if (_main.CurrentPage == AppPage.Trends) TryAdoptPendingTrend();
        RefreshAvailability();
    }

    private void OnSelectionChanged() => RefreshAvailability();

    private void OnMarksChanged() => RefreshAvailability();

    private void TryAdoptPendingTrend()
    {
        var pending = _main.PendingTrend;
        var serial = _main.TrendSerial;
        if (pending is null || serial == _appliedSerial) return;
        _appliedSerial = serial;
        ApplyRequest(pending);
    }

    private void OnDataChanged()
    {
        var snap = _main.Snapshot;
        if (!ReferenceEquals(snap, _snapshot))
        {
            _snapshot = snap;
            if (_request is not null || _tags.Count > 0)
            {
                // Новый набор данных: прежний запрос (другая смена/файл/демо) больше не актуален.
                _appliedSerial = _main.TrendSerial;
                ClearToEmptyState();
            }
            OnPropertyChanged(nameof(IsDemo));
            UpdateProviderProperties();
        }
        RefreshAvailability();
    }

    private void OnSettingsChanged()
    {
        // Сервер PI/параметры чтения могли измениться: прочитанные серии сбрасываются.
        CancelActiveRead();
        _series.Clear();
        _providerName = null;
        _providerLog = null;
        _providerError = null;
        _unexpectedError = null;
        foreach (var t in _tags) t.ResetState();
        ClearCursorState();
        UpdateProviderProperties();
        RefreshReadButton();
        RebuildMessages();
        RebuildTable();
        RaiseCounts();
        if (_hasRequest)
        {
            StartAutoRead();
            RaiseChartInvalidated();
        }
        else
        {
            RaiseChartInvalidated();
        }
    }

    private void RefreshAvailability()
    {
        var row = _main.SelectedRow ?? _main.LastSelectedRow;
        var hasOp = row is not null;
        var marked = _main.MarkedOperations().Count;
        var hasMarked = marked > 0;
        SetProp(ref _hasCurrentOperation, hasOp, nameof(HasCurrentOperation));
        SetProp(ref _hasMarkedOperations, hasMarked, nameof(HasMarkedOperations));
        SetProp(ref _markedCount, marked, nameof(MarkedCount));
        SetProp(ref _markedButtonText, hasMarked ? $"Отмеченные ({marked})" : "Отмеченные", nameof(MarkedButtonText));
        SetProp(ref _markedEmptyButtonText, hasMarked ? $"Теги отмеченных ({marked})" : "Теги отмеченных", nameof(MarkedEmptyButtonText));
        SetProp(ref _showHeaderCurrentOp, _hasRequest && hasOp, nameof(ShowHeaderCurrentOp));
        SetProp(ref _showHeaderMarked, _hasRequest && hasMarked, nameof(ShowHeaderMarked));
        SetProp(ref _showEmptyNoActionsHint, !hasOp && !hasMarked, nameof(ShowEmptyNoActionsHint));
    }

    // ------------------------------------------------------------------ применение запроса

    private void ApplyRequest(TrendRequest request)
    {
        CancelActiveRead();
        _initializing = true;
        try
        {
            _unexpectedError = null;
            _providerError = null;
            _providerLog = null;
            _providerName = null;
            _request = request;
            _requestVersion++;
            _tags.Clear();
            _series.Clear();
            _filteredTags.Clear();
            _readoutItems.Clear();

            var from = request.From;
            var to = request.To;
            if (to <= from) to = from.AddHours(1);
            _fullFrom = from;
            _fullTo = to;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int leftCount = 0, rightCount = 0;
            foreach (var item in request.Tags ?? Array.Empty<TrendTagRequest>())
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Tag)) continue;
                var tag = item.Tag.Trim();
                if (!seen.Add(tag)) continue;
                var role = NormalizeRole(item.Role);
                TrendAxis axis;
                if (role == RoleReceiver)
                {
                    axis = TrendAxis.Right;
                    rightCount++;
                }
                else if (role == RoleRelated)
                {
                    if (leftCount <= rightCount) { axis = TrendAxis.Left; leftCount++; }
                    else { axis = TrendAxis.Right; rightCount++; }
                }
                else
                {
                    axis = TrendAxis.Left;
                    leftCount++;
                }
                _tags.Add(new TrendTagVm(tag, role, Palette.SeriesColor(_tags.Count), axis, OnTagChanged));
            }

            ApplyDefaultVisibility();
            _windowStart = null;
            _windowEnd = null;
            _windowOpen = false;
            ResolveOperationWindow();
            ClearCursorState();
        }
        finally
        {
            _initializing = false;
        }

        _hasRequest = _tags.Count > 0;
        foreach (var t in _tags) t.CanChangeAxis = _mode == TrendChartMode.Combined;

        OnPropertyChanged(nameof(HasRequest));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(IsDemo));
        UpdateEmptyTexts();
        UpdateTitleProperties();
        UpdateProviderProperties();
        if (_searchText.Length > 0)
        {
            _searchText = "";
            OnPropertyChanged(nameof(SearchText));
        }
        RebuildFilteredTags();
        RefreshAvailability();
        RefreshReadButton();
        RebuildMessages();
        RebuildTable();
        RaiseCounts();
        OnPropertyChanged(nameof(TagsSummaryText));
        RequestChanged?.Invoke();
        if (_hasRequest) StartAutoRead();
        RaiseChartInvalidated();
    }

    private void ClearToEmptyState()
    {
        CancelActiveRead();
        _initializing = true;
        try
        {
            _request = null;
            _requestVersion++;
            _tags.Clear();
            _series.Clear();
            _filteredTags.Clear();
            _readoutItems.Clear();
            _windowStart = null;
            _windowEnd = null;
            _windowOpen = false;
            _providerName = null;
            _providerLog = null;
            _providerError = null;
            _unexpectedError = null;
            _hasRequest = false;
            if (_searchText.Length > 0)
            {
                _searchText = "";
                OnPropertyChanged(nameof(SearchText));
            }
        }
        finally
        {
            _initializing = false;
        }
        ClearCursorState();
        RebuildMessages();
        _tableColumns.Clear();
        _tableRows.Clear();
        _tableWidth = TimeColumnWidth + TagColumnMinWidth;
        _tableSummary = "";
        _tableHint = "";
        OnPropertyChanged(nameof(TableWidth));
        OnPropertyChanged(nameof(TableSummary));
        OnPropertyChanged(nameof(TableHint));
        if (_hasTable) { _hasTable = false; OnPropertyChanged(nameof(HasTable)); OnPropertyChanged(nameof(NoTable)); }
        OnPropertyChanged(nameof(HasRequest));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(IsDemo));
        UpdateEmptyTexts();
        UpdateTitleProperties();
        UpdateProviderProperties();
        RefreshAvailability();
        RefreshReadButton();
        RaiseCounts();
        RequestChanged?.Invoke();
        RaiseChartInvalidated();
    }

    private static string NormalizeRole(string? role)
    {
        var r = (role ?? "").Trim().ToLowerInvariant().Replace('ё', 'е');
        if (r.Length == 0) return "";
        if (r is "источник" or "source" or "src") return RoleSource;
        if (r is "приемник" or "receiver" or "dst") return RoleReceiver;
        if (r is "связанный" or "related") return RoleRelated;
        return r;
    }

    private void ApplyDefaultVisibility()
    {
        foreach (var t in _tags) t.SetVisibleSilently(false);
        var related = _tags.Where(t => t.Role == RoleRelated).ToList();
        var direct = _tags.Where(t => t.Role != RoleRelated).ToList();
        if (related.Count > 0)
        {
            var directShown = direct.Take(4).ToList();
            foreach (var t in directShown) t.SetVisibleSilently(true);
            var room = Math.Max(0, 4 - directShown.Count);
            foreach (var t in related.Take(Math.Min(2, room))) t.SetVisibleSilently(true);
        }
        else if (_tags.Count <= 4)
        {
            foreach (var t in _tags) t.SetVisibleSilently(true);
        }
        else
        {
            foreach (var t in _tags.Take(3)) t.SetVisibleSilently(true);
        }
    }

    private void ResolveOperationWindow()
    {
        _windowStart = null;
        _windowEnd = null;
        _windowOpen = false;
        if (_request is null || string.IsNullOrWhiteSpace(_request.OperationKey)) return;
        var key = _request.OperationKey!;
        Operation? op = null;
        foreach (var row in _main.Operations)
            if (row.Key == key) { op = row.Operation; break; }
        if (op is null)
        {
            foreach (var candidate in _main.Snapshot.Operations)
                if (candidate.Key == key) { op = candidate; break; }
        }
        if (op is null) return;
        var loadedAt = _main.Snapshot.LoadedAt;
        var start = op.Start > DateTime.MinValue ? op.Start : loadedAt;
        var end = op.End ?? loadedAt;
        if (end <= start) return;
        _windowStart = start;
        _windowEnd = end;
        _windowOpen = op.End is null;
    }

    private void UpdateTitleProperties()
    {
        var title = _request?.Title?.Trim() ?? "";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_request?.Subtitle)) parts.Add(_request!.Subtitle!.Trim());
        if (_windowStart is { } ws && _windowEnd is { } we)
        {
            parts.Add("окно операции: " + FormatMoment(ws, _fullFrom) + " — " + FormatMoment(we, _fullFrom) +
                      (_windowOpen ? " (не закрыта; конец — время разбора)" : ""));
        }
        var context = parts.Count > 0 ? string.Join(" · ", parts) : (_hasRequest ? $"тегов в запросе: {_tags.Count}" : "");
        var tip = context;
        if (_hasRequest) tip += $"\nПериод тренда: {_fullFrom:dd.MM.yyyy HH:mm} — {_fullTo:dd.MM.yyyy HH:mm}";
        SetProp(ref _titleText, title, nameof(TitleText));
        SetProp(ref _contextText, context, nameof(ContextText));
        SetProp(ref _contextToolTip, tip, nameof(ContextToolTip));
    }

    private static string FormatMoment(DateTime time, DateTime referenceDate) =>
        time.Date == referenceDate.Date ? time.ToString("HH:mm:ss", Ru) : time.ToString("dd.MM HH:mm:ss", Ru);

    private void UpdateEmptyTexts()
    {
        string title, body;
        if (_request is not null && _tags.Count == 0)
        {
            title = "В запросе нет тегов";
            body = "У выбранной операции не заполнены теги источника и приёмника. Откройте другую операцию в инспекторе или отметьте операции с тегами в таблице — тренд построится по их тегам.";
        }
        else
        {
            title = "Постройте тренд по тегам операции";
            body = "Откройте операцию в инспекторе и нажмите «Тренд» — теги источника и приёмника подставятся автоматически. Или отметьте операции в таблице и постройте общий тренд по отмеченным: в панели тегов сверху можно включить нужные теги, назначить ось и прочитать все архивные значения за период.";
        }
        SetProp(ref _emptyTitle, title, nameof(EmptyTitle));
        SetProp(ref _emptyBody, body, nameof(EmptyBody));
    }

    private void ClearCursorState()
    {
        _readoutItems.Clear();
        if (_hasCursor) { _hasCursor = false; OnPropertyChanged(nameof(HasCursor)); OnPropertyChanged(nameof(NoCursor)); }
        if (_cursorTimeText.Length > 0) { _cursorTimeText = ""; OnPropertyChanged(nameof(CursorTimeText)); }
    }

    // ------------------------------------------------------------------ действия пользователя

    public void OpenCurrentOperation()
    {
        var row = _main.SelectedRow ?? _main.LastSelectedRow;
        if (row is null)
        {
        _main.SetStatus("Тренд: операция не выбрана — выберите операцию в «Операциях».");
            return;
        }
        try
        {
            _main.OpenTrend(_main.CreateTrendForOperation(row));
        }
        catch (Exception ex)
        {
            AppLog.Error("Open trend for current operation", ex);
            _main.SetStatus("Не удалось открыть тренд: " + ex.GetBaseException().Message);
        }
    }

    public void OpenMarkedOperations()
    {
        try
        {
            var req = _main.CreateTrendForMarked();
            if (req is null)
            {
                _main.SetStatus("Тренд: нет отмеченных операций в текущем периоде — отметьте операции в таблице.");
                return;
            }
            _main.OpenTrend(req);
        }
        catch (Exception ex)
        {
            AppLog.Error("Open trend for marked operations", ex);
            _main.SetStatus("Не удалось открыть тренд по отмеченным: " + ex.GetBaseException().Message);
        }
    }

    public void GoToOperations()
    {
        try { _main.Navigate(AppPage.Operations); }
        catch (Exception ex) { AppLog.Error("Navigate to Operations", ex); }
    }

    public void SetMode(TrendChartMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        foreach (var t in _tags) t.CanChangeAxis = mode == TrendChartMode.Combined;
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsCombined));
        OnPropertyChanged(nameof(IsPanels));
        OnPropertyChanged(nameof(ModeHint));
        RaiseChartInvalidated();
    }

    public void SetTagAxis(TrendTagVm tag, TrendAxis axis)
    {
        if (tag is null || _mode != TrendChartMode.Combined) return;
        tag.Axis = axis;
    }

    public void OnlyTag(TrendTagVm tag)
    {
        if (tag is null || !_tags.Contains(tag)) return;
        _initializing = true;
        try
        {
            foreach (var t in _tags) t.SetVisibleSilently(ReferenceEquals(t, tag));
        }
        finally
        {
            _initializing = false;
        }
        HandleVisibilityBulkChanged();
    }

    public void ShowAllTags()
    {
        if (_tags.Count == 0) return;
        _initializing = true;
        try
        {
            foreach (var t in _tags) t.SetVisibleSilently(true);
        }
        finally
        {
            _initializing = false;
        }
        HandleVisibilityBulkChanged();
    }

    public void HideAllTags()
    {
        if (_tags.Count == 0) return;
        _initializing = true;
        try
        {
            foreach (var t in _tags) t.SetVisibleSilently(false);
        }
        finally
        {
            _initializing = false;
        }
        HandleVisibilityBulkChanged();
    }

    private void HandleVisibilityBulkChanged()
    {
        RefreshReadButton();
        RebuildTable();
        RaiseCounts();
        RaiseChartInvalidated();
    }

    private void OnTagChanged(TrendTagVm tag, TrendTagChange change)
    {
        if (_initializing) return;
        if (change == TrendTagChange.Axis)
        {
            RaiseChartInvalidated();
            return;
        }
        RefreshReadButton();
        RebuildTable();
        RaiseCounts();
        RaiseChartInvalidated();
    }

    public void CancelRead()
    {
        if (!_isBusy || _cancelRequested) return;
        _cancelRequested = true;
        OnPropertyChanged(nameof(CanCancel));
        _main.SetStatus("Тренд: отмена чтения из PI…");
        SetProp(ref _progressText, "Отмена чтения…", nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgressText));
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { AppLog.Warn("Trend cancel: " + ex.Message); }
    }

    /// <summary>Кнопка «Читать из PI / Дочитать / Обновить»: догружает новые и ошибочные видимые теги либо перечитывает все видимые.</summary>
    public async Task ReadVisibleAsync()
    {
        if (_isBusy || !_hasRequest) return;
        var visible = _tags.Where(t => t.IsVisible).ToList();
        if (visible.Count == 0)
        {
            _main.SetStatus("Тренд: нет видимых тегов для чтения — включите теги в панели тегов сверху.");
            return;
        }
        var pending = visible.Where(t => !IsLoadedOk(t)).ToList();
        // Сначала ещё не пробовали читать теги, потом уже ошибочные: при >24 видимых тегах
        // ошибки первых 24 не должны навсегда занимать все слоты лимита.
        var targets = pending.Count > 0
            ? pending.OrderBy(t => t.WasAttempted ? 1 : 0).ToList()
            : visible;
        await ReadAsync(targets);
    }

    private bool IsLoadedOk(TrendTagVm tag) => tag.IsLoaded && string.IsNullOrWhiteSpace(tag.Error);

    private void StartAutoRead()
    {
        var visible = _tags.Where(t => t.IsVisible).ToList();
        if (visible.Count == 0) return;
        _ = ReadAsync(visible);
    }

    private async Task ReadAsync(IReadOnlyList<TrendTagVm> targets)
    {
        var version = ++_readVersion;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _cancelRequested = false;

        try
        {
            var ordered = targets.Distinct().Where(t => _tags.Contains(t))
                .OrderBy(t => t.WasAttempted ? 1 : 0)
                .ThenBy(t => _tags.IndexOf(t))
                .ToList();
            foreach (var t in _tags) t.SetOverLimit(false);
            var readable = ordered.Take(PiReadingService.MaxTrendTags).ToList();
            var over = ordered.Skip(PiReadingService.MaxTrendTags).ToList();
            foreach (var t in over) t.SetOverLimit(true);
            if (readable.Count == 0)
            {
                if (over.Count > 0)
                {
                    RebuildMessages();
                    RefreshReadButton();
                    RaiseCounts();
                    RaiseChartInvalidated();
                }
                return;
            }

            _isBusy = true;
            _unexpectedError = null;
            _progressValue = 0;
            _progressText = $"Чтение из PI: 0 из {readable.Count} {TrendTagVm.Plural(readable.Count, "тега", "тегов", "тегов")}…";
            // Для повторного чтения старые серии не стираем до получения результата: при отмене/ошибке они остаются.
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanCancel));
            OnPropertyChanged(nameof(ProgressValue));
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(HasProgressText));
            RefreshReadButton();
            RebuildMessages();
            RebuildTable();
            RaiseCounts();
            RaiseChartInvalidated();
            _main.SetStatus($"Тренд: чтение {readable.Count} {TrendTagVm.Plural(readable.Count, "тега", "тегов", "тегов")} из PI…");

            var tagNames = readable.Select(t => t.Tag).ToList();
            var progress = new Progress<PiProgress>(p =>
            {
                if (version != _readVersion || !_isBusy) return;
                _progressValue = p.Total > 0 ? Math.Clamp((double)p.Completed / p.Total, 0, 1) : 0;
                var current = string.IsNullOrWhiteSpace(p.CurrentTag) ? "" : " · " + TrendChart.ShortTag(p.CurrentTag, 28);
                _progressText = $"Прочитано {Math.Min(p.Completed, p.Total)} из {p.Total}{current}";
                OnPropertyChanged(nameof(ProgressValue));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(HasProgressText));
            });

            PiTrendResult result;
            try
            {
                // Все архивные записи тегов за период тренда (без равномерной сетки и лимита 120 точек).
                result = await _main.Pi.ReadTrendAllAsync(tagNames, _fullFrom, _fullTo, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                if (version == _readVersion)
                {
                    _main.SetStatus("Тренд: чтение из PI отменено.");
                    _progressText = "Чтение отменено.";
                    OnPropertyChanged(nameof(ProgressText));
                    OnPropertyChanged(nameof(HasProgressText));
                }
                return;
            }

            if (version != _readVersion) return;
            ApplyReadResult(result, readable);
        }
        catch (Exception ex)
        {
            if (version == _readVersion)
            {
                _unexpectedError = "Не удалось прочитать тренд: " + Describe(ex);
                AppLog.Error("Trend read failed", ex);
                RebuildMessages();
                _main.SetStatus("Тренд: ошибка чтения — " + Describe(ex));
            }
        }
        finally
        {
            if (version == _readVersion)
            {
                var wasCancelled = _cancelRequested;
                _isBusy = false;
                _cancelRequested = false;
                if (wasCancelled)
                {
                    // Отмена не должна оставлять пометки «не обновлён» на уже загруженных тегах.
                    foreach (var t in _tags) t.SetOverLimit(false);
                    RebuildMessages();
                }
                _progressValue = 0;
                _progressText = "";
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(ProgressValue));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(HasProgressText));
                RefreshReadButton();
                RebuildTable();
                RaiseCounts();
                RaiseChartInvalidated();
            }
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
        }
    }

    private void ApplyReadResult(PiTrendResult? result, IReadOnlyList<TrendTagVm> readable)
    {
        if (result is null)
        {
            _unexpectedError = "PI вернул пустой результат чтения.";
            RebuildMessages();
            return;
        }

        if (result.Provider is null)
        {
            var log = (result.ProviderLog ?? "").Trim();
            _providerError = string.IsNullOrWhiteSpace(log) ? "провайдер PI недоступен" : log;
            _providerName = null;
            _providerLog = null;
            _main.SetStatus("Тренд: PI недоступен — " + _providerError);
            UpdateProviderProperties();
            RefreshReadButton();
            RebuildMessages();
            RebuildTable();
            RaiseCounts();
            RaiseChartInvalidated();
            return;
        }

        _providerName = result.Provider;
        _providerLog = string.IsNullOrWhiteSpace(result.ProviderLog) ? null : result.ProviderLog.Trim();
        _providerError = null;

        var byTag = new Dictionary<string, PiSeries>(StringComparer.OrdinalIgnoreCase);
        foreach (var series in result.Series)
            if (!string.IsNullOrWhiteSpace(series.Tag)) byTag[series.Tag.Trim()] = series;

        var ok = 0;
        var errors = 0;
        foreach (var t in readable)
        {
            if (byTag.TryGetValue(t.Tag, out var series))
            {
                _series[t.Tag] = series;
                t.SetLoaded(series);
                if (string.IsNullOrWhiteSpace(series.Error)) ok++;
                else errors++;
            }
            else
            {
                _series.Remove(t.Tag);
                t.SetError("PI не вернул серию по этому тегу");
                errors++;
            }
        }

        UpdateProviderProperties();
        RefreshReadButton();
        RebuildMessages();
        RebuildTable();
        RaiseCounts();

        var status = $"Тренд: прочитано тегов {ok} из {readable.Count}, значений {result.ValueCount}";
        if (errors > 0) status += $", с ошибками {errors}";
        if (!string.IsNullOrWhiteSpace(_providerName)) status += $" · {_providerName}";
        _main.SetStatus(status + ".");
        RaiseChartInvalidated();
    }

    private static string Describe(Exception ex)
    {
        var b = ex.GetBaseException();
        return string.IsNullOrWhiteSpace(b.Message) ? b.GetType().Name : b.Message;
    }

    // ------------------------------------------------------------------ данные для графика

    /// <summary>Сформировать серии для TrendChart из текущего состояния (включая скрытые — с флагом Visible).</summary>
    public IReadOnlyList<TrendSeriesData> BuildChartSeries()
    {
        var list = new List<TrendSeriesData>(_tags.Count);
        foreach (var t in _tags)
        {
            _series.TryGetValue(t.Tag, out var ps);
            list.Add(new TrendSeriesData
            {
                Tag = t.Tag,
                Color = t.Color,
                Axis = t.Axis,
                Visible = t.IsVisible,
                Points = (IReadOnlyList<PiPoint>?)ps?.Points ?? Array.Empty<PiPoint>(),
                Loaded = ps is not null,
                Error = ps?.Error ?? t.Error,
                Kind = TagSemantics.Infer(t.Tag)
            });
        }
        return list;
    }

    /// <summary>Подсказка для пустого состояния графика (когда нет видимых серий с данными).</summary>
    public string BuildEmptyHint()
    {
        var visible = _tags.Where(t => t.IsVisible).ToList();
        if (visible.Count == 0) return "Нет выбранных тегов.\nВключите теги в панели тегов сверху — график построится по видимым тегам.";
        if (_providerError is not null) return "PI недоступен.\nПричина — в блоке замечаний под графиком; проверьте сервер PI в «Настройках».";
        if (_unexpectedError is not null) return "Не удалось прочитать тренд.\nПодробности — в блоке замечаний под графиком.";
        if (_isBusy) return "Чтение значений из PI…\nГрафик появится после первых прочитанных тегов.";
        if (visible.Any(t => _series.TryGetValue(t.Tag, out var s) && s.HasValues))
            return "Нет значений в выбранном окне.\nСбросьте масштаб или измените окно.";
        if (visible.Any(t => !string.IsNullOrWhiteSpace(t.Error) || (_series.TryGetValue(t.Tag, out var s) && !string.IsNullOrWhiteSpace(s.Error))))
            return "Не удалось получить значения.\nПричины — в блоке замечаний и в панели тегов сверху.";
        if (visible.Any(IsLoadedOk))
            return "По видимым тегам нет значений за выбранный период.\nПроверьте теги или откройте другой период.";
        return "Значения ещё не прочитаны.\nНажмите «Читать из PI» в панели тегов сверху — график построится по видимым тегам.";
    }

    // ------------------------------------------------------------------ readout курсора

    /// <summary>Применить снимок перекрестия от TrendChart к внешней панели readout.</summary>
    public void ApplyCursor(TrendCursorReadout? readout)
    {
        if (readout is null)
        {
            if (_readoutItems.Count > 0) _readoutItems.Clear();
            if (_hasCursor) { _hasCursor = false; OnPropertyChanged(nameof(HasCursor)); OnPropertyChanged(nameof(NoCursor)); }
            if (_cursorTimeText.Length > 0) { _cursorTimeText = ""; OnPropertyChanged(nameof(CursorTimeText)); }
            return;
        }

        if (!_hasCursor) { _hasCursor = true; OnPropertyChanged(nameof(HasCursor)); OnPropertyChanged(nameof(NoCursor)); }
        var timeText = readout.Time.ToString("dd.MM.yyyy HH:mm:ss", Ru);
        if (timeText != _cursorTimeText) { _cursorTimeText = timeText; OnPropertyChanged(nameof(CursorTimeText)); }

        var same = _readoutItems.Count == readout.Values.Count;
        if (same)
        {
            for (var i = 0; i < readout.Values.Count; i++)
            {
                if (_readoutItems[i].Tag.Equals(readout.Values[i].Tag, StringComparison.OrdinalIgnoreCase)) continue;
                same = false;
                break;
            }
        }
        if (!same)
        {
            _readoutItems.Clear();
            foreach (var v in readout.Values) _readoutItems.Add(new TrendReadoutItemVm(v.Tag, v.Color));
        }
        for (var i = 0; i < readout.Values.Count; i++)
        {
            var v = readout.Values[i];
            var note = TrendChart.DescribeNote(v);
            IBrush brush;
            if (note.Length == 0) brush = TrendBrushes.Muted;
            else if (note.Contains("устар.", StringComparison.Ordinal)) brush = TrendBrushes.Danger;
            else if (note.Contains("сброс", StringComparison.Ordinal)) brush = TrendBrushes.AmberText;
            else brush = TrendBrushes.Muted;
            _readoutItems[i].Update(v, note, brush);
        }
    }

    // ------------------------------------------------------------------ масштаб

    /// <summary>Обновить подписи масштаба по текущему окну графика.</summary>
    public void SetZoomState(DateTime viewFrom, DateTime viewTo, DateTime fullFrom, DateTime fullTo)
    {
        var zoomed = viewFrom != fullFrom || viewTo != fullTo;
        string text, tip;
        if (zoomed)
        {
            text = $"Окно: {ShortRange(viewFrom, viewTo, fullFrom, fullTo)} · из {ShortRange(fullFrom, fullTo, fullFrom, fullTo)}";
            tip = $"Видимое окно: {viewFrom:dd.MM.yyyy HH:mm:ss} — {viewTo:dd.MM.yyyy HH:mm:ss}\nВесь период: {fullFrom:dd.MM.yyyy HH:mm:ss} — {fullTo:dd.MM.yyyy HH:mm:ss}\nКолесо — масштаб, правая кнопка мыши — сдвиг, двойной клик — сброс.";
        }
        else
        {
            text = $"Весь период: {ShortRange(fullFrom, fullTo, fullFrom, fullTo)}";
            tip = $"Период тренда: {fullFrom:dd.MM.yyyy HH:mm} — {fullTo:dd.MM.yyyy HH:mm}\nКолесо — масштаб, левая кнопка с протяжкой — зум по области, правая кнопка — сдвиг, двойной клик — сброс.";
        }
        SetProp(ref _zoomText, text, nameof(ZoomText));
        SetProp(ref _zoomToolTip, tip, nameof(ZoomToolTip));
        if (zoomed != _isZoomed) { _isZoomed = zoomed; OnPropertyChanged(nameof(IsZoomed)); }
    }

    private static string ShortRange(DateTime from, DateTime to, DateTime fullFrom, DateTime fullTo)
    {
        if (fullFrom.Date == fullTo.Date) return $"{from:HH:mm} — {to:HH:mm}";
        if (from.Date == to.Date) return $"{from:dd.MM HH:mm} — {to:HH:mm}";
        return $"{from:dd.MM HH:mm} — {to:dd.MM HH:mm}";
    }

    // ------------------------------------------------------------------ сообщения/провайдер/счётчики

    private void UpdateProviderProperties()
    {
        var isDemo = _main.IsDemo;
        string line;
        string tip;
        var isError = false;
        if (_providerError is not null)
        {
            line = "PI недоступен";
            tip = _providerError;
            isError = true;
        }
        else if (isDemo)
        {
            line = "Демо-PI · синтетический архив";
            tip = _providerLog ?? "Демонстрационный провайдер PI: значения читаются из встроенного детерминированного архива, сетевые запросы не выполняются.";
        }
        else
        {
            var server = _main.Settings.PiServer;
            var name = string.IsNullOrWhiteSpace(_providerName) ? "PI" : _providerName!;
            line = string.IsNullOrWhiteSpace(server) ? name : $"{name} · сервер {server}";
            tip = _providerLog ?? (string.IsNullOrWhiteSpace(server)
                ? "Сервер PI не задан в настройках."
                : $"Сервер PI: {server}. Чтение выполняется по нажатию «Читать из PI».");
        }
        SetProp(ref _providerLine, line, nameof(ProviderLine));
        SetProp(ref _providerToolTip, tip, nameof(ProviderToolTip));
        var brush = isError ? TrendBrushes.Danger : TrendBrushes.Soft;
        if (!ReferenceEquals(_providerBrush, brush)) { _providerBrush = brush; OnPropertyChanged(nameof(ProviderBrush)); }
    }

    private void RebuildMessages()
    {
        var items = new List<TrendMessageVm>();
        if (!string.IsNullOrWhiteSpace(_providerError))
        {
            items.Add(TrendMessageVm.Error("PI недоступен: " + _providerError,
                "Не удалось создать читатель PI: " + _providerError + "\nПроверьте сервер PI в «Настройках» и доступность PI Collective."));
        }
        if (!string.IsNullOrWhiteSpace(_unexpectedError))
            items.Add(TrendMessageVm.Error(_unexpectedError!, _unexpectedError!));

        var errored = _tags.Where(t => !string.IsNullOrWhiteSpace(t.Error)).ToList();
        foreach (var t in errored.Take(10))
        {
            items.Add(TrendMessageVm.Error(
                $"Тег {TrendChart.ShortTag(t.Tag, 34)}: {t.Error}",
                $"Тег {t.Tag}\n{t.Error}"));
        }
        if (errored.Count > 10)
            items.Add(TrendMessageVm.Error($"… ещё {errored.Count - 10} ошибок чтения — подробности в панели тегов сверху.", ""));

        var over = _tags.Where(t => t.OverLimit).ToList();
        if (over.Count > 0)
        {
            var shown = string.Join(", ", over.Take(4).Select(t => TrendChart.ShortTag(t.Tag, 28)));
            var notRefreshed = over.Count(t => string.IsNullOrWhiteSpace(t.Error) && t.IsLoaded && t.HasValues);
            var withErrors = over.Count(t => !string.IsNullOrWhiteSpace(t.Error));
            var neverRead = over.Count - notRefreshed - withErrors;
            var parts = new List<string>();
            if (neverRead > 0) parts.Add($"не прочитаны ({neverRead})");
            if (withErrors > 0) parts.Add($"с ошибками, не перечитаны ({withErrors})");
            if (notRefreshed > 0) parts.Add($"не обновлены ({notRefreshed}), показаны прежние значения");
            items.Add(TrendMessageVm.Warning(
                $"PI читает не более {PiReadingService.MaxTrendTags} тегов за один запрос. Вне лимита: {string.Join("; ", parts)} — {shown}{(over.Count > 4 ? " …" : "")}. Нажмите «Дочитать из PI».",
                string.Join("\n", over.Select(t => t.Tag))));
        }

        if (_providerError is null && !string.IsNullOrWhiteSpace(_providerLog))
            items.Add(TrendMessageVm.Info("Провайдер PI: " + _providerLog, _providerLog));

        _messages.Clear();
        foreach (var i in items) _messages.Add(i);
        var has = _messages.Count > 0;
        if (has != _hasMessages) { _hasMessages = has; OnPropertyChanged(nameof(HasMessages)); }
    }

    private void RefreshReadButton()
    {
        var visible = _tags.Where(t => t.IsVisible).ToList();
        var anyLoaded = visible.Any(IsLoadedOk);
        var pending = visible.Count(t => !IsLoadedOk(t));
        string text;
        if (visible.Count == 0) text = "Читать из PI";
        else if (!anyLoaded) text = pending > 0 ? $"Читать из PI ({pending})" : "Читать из PI";
        else if (pending > 0) text = $"Дочитать из PI ({pending})";
        else text = "Обновить из PI";

        string tip;
        if (visible.Count == 0) tip = "Включите хотя бы один тег в панели тегов сверху.";
        else if (pending > 0 && anyLoaded) tip = "Будут прочитаны только новые и ошибочные видимые теги; уже загруженные не перечитываются.";
        else if (anyLoaded) tip = "Перечитать все видимые теги из PI — все архивные записи за период тренда.";
        else tip = "Прочитать все архивные записи видимых тегов за период тренда.";

        SetProp(ref _readButtonText, text, nameof(ReadButtonText));
        SetProp(ref _readButtonToolTip, tip, nameof(ReadButtonToolTip));
        var canRead = !_isBusy && visible.Count > 0;
        if (canRead != _canRead) { _canRead = canRead; OnPropertyChanged(nameof(CanRead)); }
        var canCancel = _isBusy && !_cancelRequested;
        if (canCancel != _canCancel) { _canCancel = canCancel; OnPropertyChanged(nameof(CanCancel)); }
        var canExport = _tags.Any(t => t.IsVisible && _series.TryGetValue(t.Tag, out var s) && s.HasValues);
        if (canExport != _canExportCsv) { _canExportCsv = canExport; OnPropertyChanged(nameof(CanExportCsv)); }
        OnPropertyChanged(nameof(TagsSummaryText));
        OnPropertyChanged(nameof(ZoomText));
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(TagsHeader));
        OnPropertyChanged(nameof(VisibleSummary));
        OnPropertyChanged(nameof(TagsSummaryText));
        OnPropertyChanged(nameof(VisibleTagCount));
        RefreshReadButton();
    }

    private void RaiseChartInvalidated()
    {
        try { ChartInvalidated?.Invoke(); }
        catch (Exception ex) { AppLog.Error("Trend chart refresh", ex); }
    }

    private void RebuildFilteredTags()
    {
        var q = _searchText.Trim();
        _filteredTags.Clear();
        foreach (var t in _tags)
        {
            if (q.Length == 0 || t.Tag.Contains(q, StringComparison.OrdinalIgnoreCase) || t.RoleLabel.Contains(q, StringComparison.OrdinalIgnoreCase))
                _filteredTags.Add(t);
        }
        OnPropertyChanged(nameof(HasFilteredTags));
        OnPropertyChanged(nameof(NoFilteredTags));
    }

    private void CancelActiveRead()
    {
        _readVersion++;
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch { /* отмена не должна мешать смене контекста */ }
        _cancelRequested = false;
        if (_isBusy)
        {
            _isBusy = false;
            OnPropertyChanged(nameof(IsBusy));
        }
        if (_canCancel) { _canCancel = false; OnPropertyChanged(nameof(CanCancel)); }
        if (_progressValue != 0) { _progressValue = 0; OnPropertyChanged(nameof(ProgressValue)); }
        if (_progressText.Length > 0)
        {
            _progressText = "";
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(HasProgressText));
        }
    }

    // ------------------------------------------------------------------ таблица значений / CSV

    /// <summary>
    /// Ширина области таблицы (обновляется страницей при изменении размеров): колонки тегов
    /// растягиваются на свободное место карточки, но не уже 200 px; при нехватке места — горизонтальный скролл.
    /// </summary>
    public void SetTableFillWidth(double width)
    {
        if (!double.IsFinite(width) || width < 100) return;
        width = Math.Floor(width);
        if (Math.Abs(width - _tableFillWidth) < 1) return;
        var oldTagWidth = ComputeTagColumnWidth(_tableColumns.Count);
        _tableFillWidth = width;
        var newTagWidth = ComputeTagColumnWidth(_tableColumns.Count);
        if (_tableColumns.Count == 0 || Math.Abs(oldTagWidth - newTagWidth) < 0.5) return;
        RebuildTable();
    }

    private double ComputeTagColumnWidth(int columnCount)
    {
        if (columnCount <= 0 || _tableFillWidth <= 0) return TagColumnMinWidth;
        // 14 px запаса — под вертикальную полосу прокрутки внутри таблицы.
        var usable = _tableFillWidth - TimeColumnWidth - 14;
        if (usable <= 0) return TagColumnMinWidth;
        var per = usable / columnCount;
        if (per <= TagColumnMinWidth) return TagColumnMinWidth;
        if (per >= TagColumnMaxWidth) return TagColumnMaxWidth;
        return Math.Floor(per);
    }

    private void RebuildTable()
    {
        _tableColumns.Clear();
        _tableRows.Clear();
        var total = TimeColumnWidth;
        var cols = new List<(TrendTagVm Tag, PiSeries Series)>();
        foreach (var t in _tags)
        {
            if (!t.IsVisible) continue;
            if (!_series.TryGetValue(t.Tag, out var s) || !s.HasValues) continue;
            cols.Add((t, s));
        }
        var tagWidth = ComputeTagColumnWidth(cols.Count);
        foreach (var (tag, _) in cols)
        {
            _tableColumns.Add(new TrendTableColumnVm(tag.Tag, TrendChart.ShortTag(tag.Tag, 26), tag.ColorBrush, tagWidth));
            total += tagWidth;
        }

        if (cols.Count > 0)
        {
            // Все архивные записи видимых тегов: строки — объединение их моментов времени.
            // В ячейке — последняя архивная запись тега не позже этого момента (как в readout
            // под графиком); так таблица не превращается в «ёлочку» из прочерков, когда
            // архивы разных тегов записаны в разные секунды.
            var points = cols.Select(c => c.Series.Points.OrderBy(p => p.RequestedAt).ToList()).ToList();
            var times = points.SelectMany(ps => ps.Select(p => p.RequestedAt)).Distinct().OrderBy(t => t).ToList();
            var indexes = new int[cols.Count];
            Array.Fill(indexes, -1);
            var staleAfter = TimeSpan.FromMinutes(Math.Max(1, _main.StaleAfterMinutes));
            for (var r = 0; r < times.Count; r++)
            {
                var time = times[r];
                var cells = new List<TrendTableCellVm>(cols.Count);
                for (var ci = 0; ci < cols.Count; ci++)
                {
                    var (tag, _) = cols[ci];
                    var tagPoints = points[ci];
                    while (indexes[ci] + 1 < tagPoints.Count && tagPoints[indexes[ci] + 1].RequestedAt <= time)
                        indexes[ci]++;
                    PiPoint? match = indexes[ci] >= 0 ? tagPoints[indexes[ci]] : null;
                    var has = match is { Value: { } mv } && double.IsFinite(mv);
                    var text = has ? Num.Mass(match!.Value) : "—";
                    string tip;
                    if (match is null)
                    {
                        tip = $"{tag.Tag}\n{time:dd.MM.yyyy HH:mm:ss}\nархивных записей к этому моменту ещё нет";
                    }
                    else if (!has)
                    {
                        tip = $"{tag.Tag}\n{time:dd.MM.yyyy HH:mm:ss}\nнет значения (null)";
                    }
                    else
                    {
                        tip = $"{tag.Tag}\n{time:dd.MM.yyyy HH:mm:ss}\n{Num.Mass(match.Value)} т";
                        if (match.RequestedAt != time)
                        {
                            tip += $"\nпоследняя архивная запись: {match.RequestedAt:dd.MM.yyyy HH:mm:ss}";
                        }
                        if (match.Timestamp is { } actual && (actual - match.RequestedAt).Duration() > TimeSpan.FromSeconds(1))
                        {
                            tip += $"\nфакт. время архива: {actual:dd.MM.yyyy HH:mm:ss}";
                            if (match.RequestedAt - actual > staleAfter) tip += " (устарело)";
                        }
                    }
                    cells.Add(new TrendTableCellVm(text, has ? TrendBrushes.Ink : TrendBrushes.Faint, tip, tagWidth));
                }
                var timeText = time.ToString("dd.MM.yyyy HH:mm:ss", Ru);
                _tableRows.Add(new TrendTableRowVm(timeText, "Момент архивной записи: " + timeText, cells, r % 2 == 0 ? TrendBrushes.RowEven : TrendBrushes.RowOdd));
            }
        }

        if (Math.Abs(total - _tableWidth) > 0.01) { _tableWidth = total; OnPropertyChanged(nameof(TableWidth)); }
        var hasTable = cols.Count > 0;
        if (hasTable != _hasTable)
        {
            _hasTable = hasTable;
            OnPropertyChanged(nameof(HasTable));
            OnPropertyChanged(nameof(NoTable));
        }
        string summary;
        if (hasTable)
        {
            var count = cols.Count;
            summary = $"{_tableRows.Count} {TrendTagVm.Plural(_tableRows.Count, "момент", "момента", "моментов")} · {count} {TrendTagVm.Plural(count, "тег", "тега", "тегов")}";
        }
        else summary = "";
        SetProp(ref _tableSummary, summary, nameof(TableSummary));
        var hint = hasTable ? "" : BuildNoTableHint();
        SetProp(ref _tableHint, hint, nameof(TableHint));
    }

    private string BuildNoTableHint()
    {
        var visible = _tags.Where(t => t.IsVisible).ToList();
        if (visible.Count == 0) return "Нет видимых тегов — включите теги в панели сверху.";
        if (_isBusy) return "Чтение значений из PI…";
        if (visible.Any(t => _series.TryGetValue(t.Tag, out var s) && s.HasValues))
            return "Нет значений по видимым тегам.";
        if (visible.Any(t => !string.IsNullOrWhiteSpace(t.Error)))
            return "Не удалось прочитать значения — подробности в замечаниях выше и в панели тегов сверху.";
        if (visible.Any(IsLoadedOk))
            return "По видимым тегам нет значений за выбранный период.";
        return "Значения ещё не прочитаны. Нажмите «Читать из PI» в панели тегов сверху — таблица заполнится по видимым тегам.";
    }

    /// <summary>Wide-CSV: «Время;тег1;тег2;…» по видимым загруженным тегам с данными. null — экспортировать нечего.</summary>
    public TrendCsvData? BuildCsv()
    {
        var cols = new List<(TrendTagVm Tag, PiSeries Series)>();
        foreach (var t in _tags)
        {
            if (!t.IsVisible) continue;
            if (!_series.TryGetValue(t.Tag, out var s) || !s.HasValues) continue;
            cols.Add((t, s));
        }
        if (cols.Count == 0) return null;
        // Как и в таблице: все моменты архивных записей видимых тегов; значение тега —
        // последняя архивная запись не позже момента (полный архив не теряется).
        var points = cols.Select(c => c.Series.Points.OrderBy(p => p.RequestedAt).ToList()).ToList();
        var times = points.SelectMany(ps => ps.Select(p => p.RequestedAt)).Distinct().OrderBy(t => t).ToList();
        var indexes = new int[cols.Count];
        Array.Fill(indexes, -1);
        var headers = new List<string>(cols.Count + 1) { "Время" };
        headers.AddRange(cols.Select(c => c.Tag.Tag));
        var rows = new List<IReadOnlyList<string?>>(times.Count);
        foreach (var time in times)
        {
            var row = new string?[cols.Count + 1];
            row[0] = Csv.Date(time);
            for (var i = 0; i < cols.Count; i++)
            {
                var tagPoints = points[i];
                while (indexes[i] + 1 < tagPoints.Count && tagPoints[indexes[i] + 1].RequestedAt <= time)
                    indexes[i]++;
                PiPoint? match = indexes[i] >= 0 ? tagPoints[indexes[i]] : null;
                row[i + 1] = match is null ? "" : Csv.Number(match.Value);
            }
            rows.Add(row);
        }
        return new TrendCsvData(headers, rows);
    }

    // ------------------------------------------------------------------ служебное

    private void SetProp<T>(ref T field, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(propertyName);
    }
}
