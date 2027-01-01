using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Graph;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Controls;

/// <summary>
/// Цвета схемы потоков: стабильные различимые цвета продуктов, цвета типов объектов,
/// семантика важности и отметок. Не зависит от Palette.ProductBrush (там хеш даёт
/// совпадение для «Бензин» и «Дизель»); внутри схемы и легенды используется этот класс.
/// </summary>
public static class GraphPalette
{
    public static readonly Color Accent = Color.Parse("#0B8A8F");
    public static readonly Color AccentDark = Color.Parse("#086F73");
    public static readonly Color Ink = Color.Parse("#14212B");
    public static readonly Color InkSoft = Color.Parse("#35485A");
    public static readonly Color Muted = Color.Parse("#6B7A89");
    public static readonly Color Faint = Color.Parse("#93A1AE");
    public static readonly Color Danger = Color.Parse("#C93636");
    public static readonly Color DangerSoft = Color.Parse("#FDECEB");
    public static readonly Color Warning = Color.Parse("#B86E00");
    public static readonly Color WarningSoft = Color.Parse("#FFF4E0");
    public static readonly Color Success = Color.Parse("#157A54");
    public static readonly Color SuccessSoft = Color.Parse("#E5F6EE");
    public static readonly Color Info = Color.Parse("#2E5FB2");
    public static readonly Color InfoSoft = Color.Parse("#EAF0FB");

    // Палитра продуктов: контрастные, различимые на светлом фоне.
    private static readonly Color[] ProductPalette =
    {
        Color.Parse("#0B8A8F"), // бирюзовый
        Color.Parse("#D97706"), // янтарный
        Color.Parse("#7C3AED"), // фиолетовый
        Color.Parse("#2563EB"), // синий
        Color.Parse("#15803D"), // зелёный
        Color.Parse("#BE185D"), // малиновый
        Color.Parse("#C2410C"), // терракотовый
        Color.Parse("#0369A1"), // морской
        Color.Parse("#4D7C0F"), // оливковый
        Color.Parse("#A21CAF"), // пурпурный
        Color.Parse("#0F766E"), // тёмно-бирюзовый
        Color.Parse("#475569")  // графитовый
    };

    private static readonly object Sync = new();
    private static readonly Dictionary<string, Color> ProductColorCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, IBrush> ProductBrushCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Цвет продукта: узнаваемые цвета для бензина/дизеля/тяжёлого бензина, иначе стабильный хеш.</summary>
    public static Color ProductColor(string? product)
    {
        var key = string.IsNullOrWhiteSpace(product) ? "—" : product.Trim();
        lock (Sync)
        {
            if (ProductColorCache.TryGetValue(key, out var cached)) return cached;
            var lower = key.ToLowerInvariant().Replace('ё', 'е');
            int index;
            if (lower == "—") index = ProductPalette.Length - 1;
            else if (lower.Contains("тяж", StringComparison.Ordinal) && lower.Contains("бензин", StringComparison.Ordinal)) index = 2;
            else if (lower.Contains("дизел", StringComparison.Ordinal)) index = 1;
            else if (lower.Contains("бензин", StringComparison.Ordinal)) index = 0;
            else
            {
                var hash = 2166136261u;
                foreach (var ch in lower)
                {
                    hash ^= ch;
                    hash *= 16777619u;
                }
                index = (int)(hash % (uint)ProductPalette.Length);
            }
            var color = ProductPalette[index];
            ProductColorCache[key] = color;
            return color;
        }
    }

    public static IBrush ProductBrush(string? product)
    {
        var key = string.IsNullOrWhiteSpace(product) ? "—" : product.Trim();
        lock (Sync)
        {
            if (ProductBrushCache.TryGetValue(key, out var cached)) return cached;
            var brush = new ImmutableSolidColorBrush(ProductColor(key));
            ProductBrushCache[key] = brush;
            return brush;
        }
    }

    /// <summary>Мягкий фон для продукта (для чипов/плашек).</summary>
    public static IBrush ProductSoftBrush(string? product)
    {
        var c = ProductColor(product);
        return new ImmutableSolidColorBrush(Color.FromArgb(0x1F, c.R, c.G, c.B));
    }

    public static Color KindColor(GraphObjectKind kind) => kind switch
    {
        GraphObjectKind.Tank => Color.Parse("#2B6C8F"),
        _ => Color.Parse("#5B6B7C")
    };

    public static Color KindSoftColor(GraphObjectKind kind) => kind switch
    {
        GraphObjectKind.Tank => Color.Parse("#E5F0F5"),
        _ => Color.Parse("#ECF0F3")
    };

    public static IBrush KindBrush(GraphObjectKind kind) => new ImmutableSolidColorBrush(KindColor(kind));
    public static IBrush KindSoftBrush(GraphObjectKind kind) => new ImmutableSolidColorBrush(KindSoftColor(kind));

    /// <summary>Насыщенная заливка карточки в режиме обзора (когда подписи не помещаются).</summary>
    public static Color KindDenseColor(GraphObjectKind kind) => kind switch
    {
        GraphObjectKind.Tank => Color.Parse("#B7D3E2"),
        _ => Color.Parse("#CBD3DB")
    };

    public static IBrush KindDenseBrush(GraphObjectKind kind) => new ImmutableSolidColorBrush(KindDenseColor(kind));

    /// <summary>Насыщенный цвет отметки для точек на схеме (пастельные цвета окна таблицы слишком бледные).</summary>
    public static Color MarkDotColor(int mark) => mark switch
    {
        0 => Color.Parse("#E0A800"), // жёлтый
        1 => Color.Parse("#1FA855"), // зелёный
        2 => Color.Parse("#1C86DE"), // голубой
        3 => Color.Parse("#E23D8A"), // розовый
        4 => Color.Parse("#E0761A"), // оранжевый
        5 => Color.Parse("#7C5CE0"), // сиреневый
        _ => Color.Parse("#94A3B8")
    };

    public static IBrush MarkDotBrush(int mark) => new ImmutableSolidColorBrush(MarkDotColor(mark));

    public static Color SeverityColor(bool critical, bool warning, bool info, bool success) =>
        critical ? Danger : warning ? Warning : info ? Info : Success;

    public static Color SeveritySoftColor(bool critical, bool warning, bool info, bool success) =>
        critical ? DangerSoft : warning ? WarningSoft : info ? InfoSoft : SuccessSoft;
}

/// <summary>
/// Интерактивная схема потоков: тёмные насыщенные линии на светлом «чертёжном» фоне,
/// карточки объектов с типом, массами и счётчиками проблем, подписи масс, подсветка
/// цепочки, поиск, зум колесом к курсору, пан перетаскиванием фона, перетаскивание
/// узлов, контекстные действия по правому клику. Своя отрисовка через DrawingContext.
/// </summary>
public sealed class GraphView : Control
{
    private const double MinScale = 0.015;
    private const double MaxScale = 3.6;
    private const double MaxFitScale = 1.4;
    private const double LabelMinScale = 0.48;
    private const double TextMinScale = 0.42;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly Typeface Regular = new(FontFamily.Parse("Segoe UI"), FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface SemiBold = new(FontFamily.Parse("Segoe UI"), FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Bold = new(FontFamily.Parse("Segoe UI"), FontStyle.Normal, FontWeight.Bold);

    private static readonly Color CanvasFillColor = Color.Parse("#F7FAFC");
    private static readonly ImmutableSolidColorBrush CanvasFill = new(CanvasFillColor);
    private static readonly ImmutableSolidColorBrush DotBrush = new(Color.Parse("#D9E2EB"));
    private static readonly ImmutableSolidColorBrush InkBrush = new(GraphPalette.Ink);
    private static readonly ImmutableSolidColorBrush InkSoftBrush = new(GraphPalette.InkSoft);
    private static readonly ImmutableSolidColorBrush MutedBrush = new(GraphPalette.Muted);
    private static readonly ImmutableSolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly ImmutableSolidColorBrush ShadowBrush = new(Color.FromArgb(0x16, 0x0C, 0x1B, 0x29));
    private static readonly ImmutableSolidColorBrush LabelFill = new(Color.FromArgb(0xF4, 0xFF, 0xFF, 0xFF));
    private static readonly ImmutableSolidColorBrush NodeFill = new(Color.Parse("#FFFFFF"));
    private static readonly ImmutableSolidColorBrush CriticalPillBrush = new(GraphPalette.Danger);
    private static readonly ImmutableSolidColorBrush WarningPillBrush = new(GraphPalette.Warning);
    private static readonly ImmutableSolidColorBrush AccentBrush = new(GraphPalette.Accent);

    private static readonly IPen NodeBorderPen = MakePen(new ImmutableSolidColorBrush(Color.Parse("#D3DDE7")), 1.0, false, false);
    private static readonly IPen NodeHoverPen = MakePen(new ImmutableSolidColorBrush(Color.Parse("#8FA6BA")), 1.7, false, false);
    private static readonly IPen NodeSelectedPen = MakePen(AccentBrush, 2.2, false, false);
    private static readonly IPen NodeSelectedHaloPen = MakePen(new ImmutableSolidColorBrush(Color.FromArgb(0x45, 0x0B, 0x8A, 0x8F)), 4.0, false, true);
    private static readonly IPen SearchRingPen = MakePen(AccentBrush, 1.8, true, true);
    private static readonly IPen SearchCurrentPen = MakePen(AccentBrush, 2.4, false, true);
    private static readonly IPen PillBorderPen = MakePen(WhiteBrush, 1.5, false, false);
    private static readonly IPen MarkDotPen = MakePen(WhiteBrush, 1.4, false, true);

    private readonly IPen[] _densePens = new IPen[4];
    private readonly IPen[] _denseSelectedPens = new IPen[4];
    private double DensePenScale { get; set; } = -1;

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly IReadOnlyDictionary<string, int> EmptyMarks = new Dictionary<string, int>();

    private sealed class NodeVisual
    {
        public required FormattedText[] NameLines { get; init; }
        public required FormattedText Stats { get; init; }
        public required FormattedText Letter { get; init; }
        public required double TextOffsetX { get; init; }
    }

    private sealed class EdgeVisual
    {
        public required Geometry Curve { get; init; }
        public required Geometry Arrow { get; init; }
        public required IPen Pen { get; init; }
        public required IPen StrongPen { get; init; }
        public required FormattedText Label { get; init; }
        public required IBrush Brush { get; init; }
        public Rect LabelRect { get; set; }
        public bool LabelVisible { get; set; }
    }

    private FlowGraph? _graph;
    private FlowNode? _selectedNode;
    private FlowEdge? _selectedEdge;
    private FlowNode? _hoverNode;
    private FlowEdge? _hoverEdge;
    private FlowNode? _dragNode;
    private readonly HashSet<string> _activeOperationKeys = new(StringComparer.Ordinal);
    private readonly HashSet<FlowEdge> _activeEdges = new();
    private readonly Dictionary<FlowNode, (double X, double Y)> _defaultPositions = new();

    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;
    private bool _needsFit = true;
    private bool _autoFit = true;

    private Point _dragStart;
    private double _dragOriginX;
    private double _dragOriginY;

    private bool _downOnBackground;
    private bool _panning;
    private Point _downPoint;
    private Point _panStart;

    private string _searchText = "";
    private readonly HashSet<FlowNode> _searchMatches = new();
    private readonly List<FlowNode> _searchOrder = new();
    private int _searchIndex = -1;

    private int _hiddenCount;
    private IReadOnlyDictionary<string, int> _marks = EmptyMarks;
    private readonly Dictionary<FlowNode, List<int>> _nodeMarks = new();
    private readonly Dictionary<FlowEdge, List<int>> _edgeMarks = new();
    private readonly Dictionary<FlowNode, NodeVisual> _nodeVisuals = new();
    private readonly Dictionary<FlowEdge, EdgeVisual> _edgeVisuals = new();
    private bool _labelsReady;

    public bool ShowLabels { get; private set; } = true;
    public bool ChainHighlight { get; private set; } = true;

    public FlowGraph? Graph => _graph;
    public FlowNode? SelectedNode => _selectedNode;
    public FlowEdge? SelectedEdge => _selectedEdge;
    public double Scale => _scale;
    public int SearchMatchCount => _searchMatches.Count;
    public int CurrentMatchIndex => _searchIndex;

    /// <summary>Пользователь выбрал объект (клик, поиск, программно через события).</summary>
    public event Action<FlowNode>? NodeSelected;

    /// <summary>Пользователь выбрал связь.</summary>
    public event Action<FlowEdge>? EdgeSelected;

    /// <summary>Клик по пустому фону снял выделение.</summary>
    public event Action? SelectionCleared;

    /// <summary>ПКМ → «Спрятать объект».</summary>
    public event Action<FlowNode>? HideRequested;

    /// <summary>ПКМ → «Только этот объект» (chain=false) или «Только цепочка» (chain=true).</summary>
    public event Action<FlowNode, bool>? OnlyRequested;

    /// <summary>Двойной клик по объекту или ПКМ → «Показать объект со связями».</summary>
    public event Action<FlowNode>? FocusRequested;

    /// <summary>ПКМ → «Показать скрытые».</summary>
    public event Action? ShowAllRequested;

    /// <summary>Двойной клик по связи: открыть разбор операции (первая операция связи).</summary>
    public event Action<FlowEdge, Operation>? OperationActivated;

    /// <summary>Изменился масштаб/сдвиг/вписано в окно — для индикатора масштаба.</summary>
    public event Action? ViewChanged;

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetEdgeMode(this, EdgeMode.Antialias);
        SizeChanged += (_, _) =>
        {
            if (_needsFit || _autoFit) Fit();
        };
    }

    // ================= публичное API =================

    public void SetGraph(FlowGraph? graph)
    {
        _graph = graph;
        _defaultPositions.Clear();
        if (graph is not null)
            foreach (var node in graph.Nodes) _defaultPositions[node] = (node.X, node.Y);
        _selectedNode = null;
        _selectedEdge = null;
        _hoverNode = null;
        _hoverEdge = null;
        _dragNode = null;
        _searchMatches.Clear();
        _searchOrder.Clear();
        _searchIndex = -1;
        _nodeVisuals.Clear();
        _edgeVisuals.Clear();
        _labelsReady = false;
        _needsFit = true;
        _autoFit = true;
        ToolTip.SetTip(this, null);
        Cursor = null;
        RebuildMarkCache();
        RebuildActiveEdges();
        Fit();
        InvalidateVisual();
    }

    public void SetOptions(bool showLabels, bool chainHighlight)
    {
        ShowLabels = showLabels;
        ChainHighlight = chainHighlight;
        InvalidateVisual();
    }

    public void SetSelection(FlowNode? node, FlowEdge? edge)
    {
        if (ReferenceEquals(_selectedNode, node) && ReferenceEquals(_selectedEdge, edge)) return;
        _selectedNode = node;
        _selectedEdge = edge;
        InvalidateVisual();
    }

    /// <summary>Выбрать объект программно (как кликом), при необходимости центрировать и показать карточку через событие.</summary>
    public void SelectNode(FlowNode node, bool center = false)
    {
        if (_graph is null || !_graph.Nodes.Contains(node)) return;
        _selectedNode = node;
        _selectedEdge = null;
        if (center) CenterOnNodeInternal(node, readableZoom: true);
        InvalidateVisual();
        NodeSelected?.Invoke(node);
    }

    /// <summary>Выбрать связь программно (как кликом) и показать карточку через событие.</summary>
    public void SelectEdge(FlowEdge edge, bool center = false)
    {
        if (_graph is null || !_graph.Edges.Contains(edge)) return;
        _selectedNode = null;
        _selectedEdge = edge;
        if (center) CenterOnEdgeInternal(edge);
        InvalidateVisual();
        EdgeSelected?.Invoke(edge);
    }

    /// <summary>Сдвинуть видимую область схемы (WASD/программно), не меняя выделение.</summary>
    public void PanBy(double dx, double dy)
    {
        if (_graph is null || _graph.Nodes.Count == 0) return;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return;
        _offsetX += dx;
        _offsetY += dy;
        _autoFit = false;
        _needsFit = false;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Вернуть перетащенные узлы на исходные места раскладки и вписать схему в окно.</summary>
    public bool ResetNodePositions()
    {
        if (_graph is null || _graph.Nodes.Count == 0)
        {
            Fit();
            return false;
        }
        var changed = false;
        foreach (var node in _graph.Nodes)
        {
            if (!_defaultPositions.TryGetValue(node, out var pos)) continue;
            if (Math.Abs(node.X - pos.X) < 1e-6 && Math.Abs(node.Y - pos.Y) < 1e-6) continue;
            node.X = pos.X;
            node.Y = pos.Y;
            changed = true;
        }
        _graph.Reroute();
        InvalidateAfterReroute();
        Fit();
        return changed;
    }

    /// <summary>Снять выделение без события SelectionCleared (например, при закрытии карточки).</summary>
    public void ClearSelection()
    {
        if (_selectedNode is null && _selectedEdge is null) return;
        _selectedNode = null;
        _selectedEdge = null;
        InvalidateVisual();
    }

    /// <summary>Отметки операций: ключ операции (Operation.Key) → индекс цвета отметки 0..5.</summary>
    public void SetMarks(IReadOnlyDictionary<string, int>? marks)
    {
        _marks = marks ?? EmptyMarks;
        RebuildMarkCache();
        InvalidateVisual();
    }

    /// <summary>Операция, выбранная в VM (подсвечивает своё ребро, если на схеме есть выделение).</summary>
    public void SetActiveOperation(Operation? operation)
    {
        SetActiveOperations(operation is null ? Array.Empty<string>() : new[] { operation.Key });
    }

    /// <summary>Несколько выбранных операций (Ctrl-выбор в карточке) — подсвечиваются все их рёбра.</summary>
    public void SetActiveOperations(IEnumerable<string>? keys)
    {
        var next = new HashSet<string>(StringComparer.Ordinal);
        if (keys is not null)
            foreach (var key in keys)
                if (!string.IsNullOrEmpty(key)) next.Add(key);
        if (next.SetEquals(_activeOperationKeys)) return;
        _activeOperationKeys.Clear();
        foreach (var key in next) _activeOperationKeys.Add(key);
        RebuildActiveEdges();
        InvalidateVisual();
    }

    public void SetHiddenCount(int count)
    {
        _hiddenCount = Math.Max(0, count);
    }

    /// <summary>Вписать всю схему в видимую область. Возвращает установленный масштаб.</summary>
    public double Fit()
    {
        if (_graph is null || _graph.Nodes.Count == 0 || Bounds.Width < 20 || Bounds.Height < 20)
        {
            _needsFit = _graph is not null && _graph.Nodes.Count > 0;
            _autoFit = true;
            InvalidateVisual();
            return _scale;
        }

        var b = _graph.Bounds;
        if (b.Width <= 0 || b.Height <= 0) return _scale;
        const double inset = 14;
        var availW = Math.Max(10, Bounds.Width - inset * 2);
        var availH = Math.Max(10, Bounds.Height - inset * 2);
        var fit = Math.Min(availW / b.Width, availH / b.Height);
        _scale = Math.Clamp(fit, MinScale, MaxFitScale);
        _offsetX = inset + (availW - b.Width * _scale) / 2 - b.X * _scale;
        _offsetY = inset + (availH - b.Height * _scale) / 2 - b.Y * _scale;
        _needsFit = false;
        _autoFit = true;
        InvalidateVisual();
        ViewChanged?.Invoke();
        return _scale;
    }

    public void ResetZoom() => Fit();

    public void ZoomBy(double factor)
    {
        if (_graph is null || _graph.Nodes.Count == 0) return;
        ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);
    }

    /// <summary>Центрировать объект с комфортным масштабом (для поиска).</summary>
    public void CenterOnNode(FlowNode node)
    {
        CenterOnNodeInternal(node, readableZoom: true);
    }

    /// <summary>Подсветить совпадения по имени объекта. Возвращает число совпадений.</summary>
    public int HighlightSearch(string? text)
    {
        _searchText = text?.Trim() ?? "";
        _searchMatches.Clear();
        _searchOrder.Clear();
        _searchIndex = -1;
        if (_graph is not null && _searchText.Length > 0)
        {
            var tokens = _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var node in _graph.Nodes
                         .Where(n => tokens.All(t => n.Name.Contains(t, StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
            {
                _searchMatches.Add(node);
                _searchOrder.Add(node);
            }
        }
        InvalidateVisual();
        return _searchMatches.Count;
    }

    /// <summary>Выбрать первый результат поиска, показать карточку и центрировать. Возвращает индекс или -1.</summary>
    public int SelectFirstMatch()
    {
        _searchIndex = -1;
        return SelectNextMatch();
    }

    /// <summary>Выбрать следующий результат поиска (по кругу), показать карточку и центрировать. Возвращает индекс или -1.</summary>
    public int SelectNextMatch()
    {
        if (_searchOrder.Count == 0) return -1;
        _searchIndex = (_searchIndex + 1) % _searchOrder.Count;
        var node = _searchOrder[_searchIndex];
        SelectNode(node, center: true);
        return _searchIndex;
    }

    // ================= ввод =================

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_graph is null || _graph.Nodes.Count == 0) return;
        var point = e.GetPosition(this);
        var content = ToContent(point);
        var props = e.GetCurrentPoint(this).Properties;

        if (props.IsRightButtonPressed)
        {
            ShowContextMenu(HitNode(content));
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed) return;
        Focus();
        _downPoint = point;

        var hit = HitNode(content);
        if (hit is not null)
        {
            _dragNode = hit;
            _dragStart = content;
            _dragOriginX = hit.X;
            _dragOriginY = hit.Y;
            _downOnBackground = false;
            _panning = false;
            _selectedNode = hit;
            _selectedEdge = null;
            _hoverNode = hit;
            _hoverEdge = null;
            InvalidateVisual();
            NodeSelected?.Invoke(hit);
            if (e.ClickCount >= 2) FocusRequested?.Invoke(hit);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        var edge = HitEdge(content);
        if (edge is not null)
        {
            _selectedNode = null;
            _selectedEdge = edge;
            _hoverNode = null;
            _hoverEdge = edge;
            _dragNode = null;
            _downOnBackground = false;
            _panning = false;
            InvalidateVisual();
            EdgeSelected?.Invoke(edge);
            if (e.ClickCount >= 2 && edge.Ops.Count > 0) OperationActivated?.Invoke(edge, edge.Ops[0]);
            e.Handled = true;
            return;
        }

        _downOnBackground = true;
        _panning = false;
        _panStart = point;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_graph is null || _graph.Nodes.Count == 0) return;
        var point = e.GetPosition(this);
        var content = ToContent(point);
        var props = e.GetCurrentPoint(this).Properties;

        if (_dragNode is not null && props.IsLeftButtonPressed)
        {
            var dx = content.X - _dragStart.X;
            var dy = content.Y - _dragStart.Y;
            if (Math.Abs(dx * _scale) + Math.Abs(dy * _scale) < 3) return;
            _dragNode.X = _dragOriginX + dx;
            _dragNode.Y = _dragOriginY + dy;
            _graph.Reroute();
            InvalidateAfterReroute();
            _autoFit = false;
            _needsFit = false;
            e.Handled = true;
            return;
        }

        if (_downOnBackground && props.IsLeftButtonPressed)
        {
            if (!_panning)
            {
                if (Math.Abs(point.X - _downPoint.X) + Math.Abs(point.Y - _downPoint.Y) < 3) return;
                _panning = true;
                _autoFit = false;
                _needsFit = false;
            }
            _offsetX += point.X - _panStart.X;
            _offsetY += point.Y - _panStart.Y;
            _panStart = point;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var node = HitNode(content);
        FlowEdge? edge = node is null ? HitEdge(content) : null;
        if (!ReferenceEquals(node, _hoverNode) || !ReferenceEquals(edge, _hoverEdge))
        {
            _hoverNode = node;
            _hoverEdge = edge;
            Cursor = node is not null || edge is not null ? HandCursor : null;
            UpdateTooltip(node, edge);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var wasBackground = _downOnBackground;
        var panned = _panning;
        _dragNode = null;
        _downOnBackground = false;
        _panning = false;
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);

        if (wasBackground && !panned && (_selectedNode is not null || _selectedEdge is not null))
        {
            _selectedNode = null;
            _selectedEdge = null;
            InvalidateVisual();
            SelectionCleared?.Invoke();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragNode = null;
        _downOnBackground = false;
        _panning = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_graph is null || _graph.Nodes.Count == 0) return;
        ZoomAt(e.GetPosition(this), e.Delta.Y > 0 ? 1.14 : 1 / 1.14);
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverNode is null && _hoverEdge is null) return;
        _hoverNode = null;
        _hoverEdge = null;
        Cursor = null;
        ToolTip.SetTip(this, null);
        InvalidateVisual();
    }

    private void ZoomAt(Point anchor, double factor)
    {
        if (_graph is null || _graph.Nodes.Count == 0) return;
        var content = ToContent(anchor);
        var next = Math.Clamp(_scale * factor, MinScale, MaxScale);
        if (Math.Abs(next - _scale) < 1e-9) return;
        _scale = next;
        _offsetX = anchor.X - content.X * _scale;
        _offsetY = anchor.Y - content.Y * _scale;
        _autoFit = false;
        _needsFit = false;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void CenterOnNodeInternal(FlowNode node, bool readableZoom)
    {
        if (Bounds.Width < 20 || Bounds.Height < 20) return;
        if (readableZoom && _scale < 0.72) _scale = 1.0;
        else if (readableZoom) _scale = Math.Min(_scale, 1.4);
        _offsetX = Bounds.Width / 2 - (node.X + node.W / 2) * _scale;
        _offsetY = Bounds.Height / 2 - (node.Y + node.H / 2) * _scale;
        _autoFit = false;
        _needsFit = false;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Показать связь (операцию) в центре видимой области с читаемым масштабом.</summary>
    private void CenterOnEdgeInternal(FlowEdge edge)
    {
        if (Bounds.Width < 20 || Bounds.Height < 20) return;
        var samples = edge.Samples;
        double minX, minY, maxX, maxY;
        if (samples.Length > 0)
        {
            minX = samples.Min(p => p.X);
            maxX = samples.Max(p => p.X);
            minY = samples.Min(p => p.Y);
            maxY = samples.Max(p => p.Y);
        }
        else
        {
            minX = Math.Min(edge.Src.X, edge.Dst.X);
            maxX = Math.Max(edge.Src.X + edge.Src.W, edge.Dst.X + edge.Dst.W);
            minY = Math.Min(edge.Src.Y, edge.Dst.Y);
            maxY = Math.Max(edge.Src.Y + edge.Src.H, edge.Dst.Y + edge.Dst.H);
        }
        var w = Math.Max(1, maxX - minX);
        var h = Math.Max(1, maxY - minY);
        if (_scale < 0.72) _scale = 1.0;
        var fit = Math.Min((Bounds.Width - 140) / w, (Bounds.Height - 120) / h);
        if (fit < _scale) _scale = Math.Clamp(fit, MinScale, MaxScale);
        _offsetX = Bounds.Width / 2 - (minX + maxX) / 2 * _scale;
        _offsetY = Bounds.Height / 2 - (minY + maxY) / 2 * _scale;
        _autoFit = false;
        _needsFit = false;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private Point ToContent(Point screen) => new((screen.X - _offsetX) / _scale, (screen.Y - _offsetY) / _scale);

    private FlowNode? HitNode(Point content)
    {
        if (_graph is null) return null;
        for (var i = _graph.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _graph.Nodes[i];
            if (content.X >= n.X && content.X <= n.X + n.W && content.Y >= n.Y && content.Y <= n.Y + n.H) return n;
        }
        return null;
    }

    private FlowEdge? HitEdge(Point content)
    {
        if (_graph is null) return null;
        FlowEdge? best = null;
        var bestDistance = double.MaxValue;
        foreach (var edge in _graph.Edges)
        {
            var samples = edge.Samples;
            if (samples.Length < 2) continue;
            var limit = edge.Thickness * 0.5 + 5.5 / _scale;
            for (var i = 1; i < samples.Length; i++)
            {
                var d = DistanceToSegment(content, samples[i - 1].X, samples[i - 1].Y, samples[i].X, samples[i].Y);
                if (d <= limit && d < bestDistance)
                {
                    bestDistance = d;
                    best = edge;
                }
            }
        }
        return best;
    }

    private static double DistanceToSegment(Point p, double ax, double ay, double bx, double by)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Math.Sqrt((p.X - ax) * (p.X - ax) + (p.Y - ay) * (p.Y - ay));
        var t = Math.Clamp(((p.X - ax) * dx + (p.Y - ay) * dy) / lenSq, 0, 1);
        var x = ax + t * dx;
        var y = ay + t * dy;
        return Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
    }

    private void UpdateTooltip(FlowNode? node, FlowEdge? edge)
    {
        if (node is not null)
        {
            var text = node.Name + "\n" + node.Kind.Label() + " · операций: " + node.Operations.Count;
            ToolTip.SetTip(this, text);
        }
        else if (edge is not null)
        {
            var text = edge.Src.Name + " → " + edge.Dst.Name + "\n" + edge.MainProduct + " · " + TonsShort(edge.Mass) + " · операций: " + edge.Count;
            if (edge.IsBack) text += " · возвратный поток";
            ToolTip.SetTip(this, text);
        }
        else
        {
            ToolTip.SetTip(this, null);
        }
    }

    private void ShowContextMenu(FlowNode? node)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        if (node is not null)
        {
            var focus = new MenuItem { Header = "Показать объект со связями" };
            focus.Click += (_, _) => FocusRequested?.Invoke(node);
            var only = new MenuItem { Header = "Только этот объект" };
            only.Click += (_, _) => OnlyRequested?.Invoke(node, false);
            var chain = new MenuItem { Header = "Только цепочка объекта" };
            chain.Click += (_, _) => OnlyRequested?.Invoke(node, true);
            menu.Items.Add(focus);
            menu.Items.Add(only);
            menu.Items.Add(chain);
            menu.Items.Add(new Separator());
            var hide = new MenuItem { Header = "Спрятать объект" };
            hide.Click += (_, _) => HideRequested?.Invoke(node);
            menu.Items.Add(hide);
            var show = new MenuItem { Header = _hiddenCount > 0 ? $"Показать скрытые ({_hiddenCount})" : "Показать скрытые объекты", IsEnabled = _hiddenCount > 0 };
            show.Click += (_, _) => ShowAllRequested?.Invoke();
            menu.Items.Add(show);
        }
        else
        {
            var fit = new MenuItem { Header = "Вписать схему в окно" };
            fit.Click += (_, _) => Fit();
            menu.Items.Add(fit);
            var show = new MenuItem { Header = _hiddenCount > 0 ? $"Показать скрытые ({_hiddenCount})" : "Показать скрытые объекты", IsEnabled = _hiddenCount > 0 };
            show.Click += (_, _) => ShowAllRequested?.Invoke();
            menu.Items.Add(show);
        }
        menu.Open(this);
    }

    // ================= кеши и состояние =================

    private void InvalidateAfterReroute()
    {
        _edgeVisuals.Clear();
        _labelsReady = false;
        InvalidateVisual();
    }

    private void RebuildMarkCache()
    {
        _nodeMarks.Clear();
        _edgeMarks.Clear();
        if (_graph is null || _marks.Count == 0) return;
        foreach (var node in _graph.Nodes)
        {
            List<int>? list = null;
            foreach (var op in node.Operations)
            {
                if (!_marks.TryGetValue(op.Key, out var mark) || mark < 0) continue;
                list ??= new List<int>();
                if (!list.Contains(mark)) list.Add(mark);
            }
            if (list is { Count: > 0 }) _nodeMarks[node] = list;
        }
        foreach (var edge in _graph.Edges)
        {
            List<int>? list = null;
            foreach (var op in edge.Ops)
            {
                if (!_marks.TryGetValue(op.Key, out var mark) || mark < 0) continue;
                list ??= new List<int>();
                if (!list.Contains(mark)) list.Add(mark);
            }
            if (list is { Count: > 0 }) _edgeMarks[edge] = list;
        }
    }

    private void RebuildActiveEdges()
    {
        _activeEdges.Clear();
        if (_activeOperationKeys.Count == 0 || _graph is null) return;
        foreach (var edge in _graph.Edges)
        {
            foreach (var op in edge.Ops)
            {
                if (_activeOperationKeys.Contains(op.Key))
                {
                    _activeEdges.Add(edge);
                    break;
                }
            }
        }
    }

    // ================= отрисовка =================

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        DrawBackground(context, width, height);
        if (_graph is null || _graph.Nodes.Count == 0) return;

        EnsureEdgeVisuals();

        HashSet<FlowNode>? hiNodes = null;
        HashSet<FlowEdge>? hiEdges = null;
        var hasSelection = _selectedNode is not null || _selectedEdge is not null;

        if (_selectedEdge is not null)
        {
            hiEdges = new HashSet<FlowEdge> { _selectedEdge };
            hiNodes = new HashSet<FlowNode> { _selectedEdge.Src, _selectedEdge.Dst };
            if (ChainHighlight)
            {
                foreach (var e in _graph.ChainEdges(_selectedEdge.Dst, true, false)) { hiEdges.Add(e); hiNodes.Add(e.Src); hiNodes.Add(e.Dst); }
                foreach (var e in _graph.ChainEdges(_selectedEdge.Src, false, true)) { hiEdges.Add(e); hiNodes.Add(e.Src); hiNodes.Add(e.Dst); }
            }
        }
        else if (_selectedNode is not null)
        {
            hiNodes = new HashSet<FlowNode> { _selectedNode };
            hiEdges = ChainHighlight
                ? _graph.ChainEdges(_selectedNode, true, true)
                : new HashSet<FlowEdge>(_selectedNode.In.Concat(_selectedNode.Out));
            foreach (var e in hiEdges) { hiNodes.Add(e.Src); hiNodes.Add(e.Dst); }
        }

        if (hasSelection && _activeEdges.Count > 0)
        {
            hiEdges ??= new HashSet<FlowEdge>();
            hiNodes ??= new HashSet<FlowNode>();
            foreach (var e in _activeEdges)
            {
                hiEdges.Add(e);
                hiNodes.Add(e.Src);
                hiNodes.Add(e.Dst);
            }
        }

        var showText = _scale >= TextMinScale;
        using (context.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offsetX, _offsetY)))
        {
            DrawEdges(context, hiEdges, hasSelection);
            if (ShowLabels && _scale >= LabelMinScale) DrawEdgeLabels(context, hiEdges, hasSelection);
            foreach (var node in _graph.Nodes)
            {
                var on = hiNodes is null || hiNodes.Contains(node);
                DrawNode(context, node, on, showText, ReferenceEquals(node, _selectedNode), ReferenceEquals(node, _hoverNode));
            }
        }

        // Экранные оверлеи: кольца поиска и бейджи проблем/отметок — читаемы при любом масштабе.
        DrawSearchRings(context);
        foreach (var node in _graph.Nodes)
        {
            var on = hiNodes is null || hiNodes.Contains(node);
            DrawNodeBadges(context, node, on ? 1.0 : 0.32, showText);
        }
    }

    private void DrawBackground(DrawingContext context, double width, double height)
    {
        context.DrawRectangle(CanvasFill, null, new Rect(0, 0, width, height));
        const double spacing = 26;
        var startX = ((_offsetX % spacing) + spacing) % spacing;
        var startY = ((_offsetY % spacing) + spacing) % spacing;
        for (var y = startY; y < height; y += spacing)
            for (var x = startX; x < width; x += spacing)
                context.DrawEllipse(DotBrush, null, new Point(x, y), 1.05, 1.05);
    }

    private void EnsureEdgeVisuals()
    {
        if (_graph is null) return;
        if (_edgeVisuals.Count == _graph.Edges.Count) return;
        _edgeVisuals.Clear();
        _labelsReady = false;
        foreach (var edge in _graph.Edges)
        {
            var curve = BuildCurveGeometry(edge.Samples);
            var arrow = BuildArrowGeometry(edge);
            var brush = GraphPalette.ProductBrush(edge.MainProduct);
            var labelText = TonsShort(edge.Mass) + (edge.Count > 1 ? " ×" + edge.Count : "");
            var label = new FormattedText(labelText, Ru, FlowDirection.LeftToRight, SemiBold, 10.2, InkSoftBrush);
            _edgeVisuals[edge] = new EdgeVisual
            {
                Curve = curve,
                Arrow = arrow,
                Pen = MakePen(brush, edge.Thickness, edge.IsBack, true),
                StrongPen = MakePen(brush, edge.Thickness + (edge.IsBack ? 1.2 : 1.7), edge.IsBack, true),
                Label = label,
                Brush = brush
            };
        }
    }

    private static Geometry BuildCurveGeometry(GraphPoint[] samples)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        if (samples.Length == 0) return geometry;
        ctx.BeginFigure(new Point(samples[0].X, samples[0].Y), false);
        for (var i = 1; i < samples.Length; i++) ctx.LineTo(new Point(samples[i].X, samples[i].Y));
        ctx.EndFigure(false);
        return geometry;
    }

    private static Geometry BuildArrowGeometry(FlowEdge edge)
    {
        var geometry = new StreamGeometry();
        var samples = edge.Samples;
        if (samples.Length < 2) return geometry;
        var tip = samples[^1];
        var prev = samples[^2];
        var dx = tip.X - prev.X;
        var dy = tip.Y - prev.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return geometry;
        dx /= len;
        dy /= len;
        var px = -dy;
        var py = dx;
        var l = Math.Clamp(7.5 + edge.Thickness * 0.45, 7.5, 13.5);
        var w = l * 0.46;
        // Наконечник чуть отступает от конца кривой, чтобы не заходить на карточку.
        var tipX = tip.X - dx * 1.2;
        var tipY = tip.Y - dy * 1.2;
        var bx = tipX - dx * l;
        var by = tipY - dy * l;
        using var ctx = geometry.Open();
        ctx.BeginFigure(new Point(tipX, tipY), true);
        ctx.LineTo(new Point(bx + px * w, by + py * w));
        ctx.LineTo(new Point(bx - px * w, by - py * w));
        ctx.EndFigure(true);
        return geometry;
    }

    private void DrawEdges(DrawingContext context, HashSet<FlowEdge>? highlight, bool hasSelection)
    {
        if (_graph is null) return;
        foreach (var edge in _graph.Edges)
        {
            if (!_edgeVisuals.TryGetValue(edge, out var v)) continue;
            var inHi = highlight is null || highlight.Contains(edge);
            var isHover = ReferenceEquals(edge, _hoverEdge);
            var isSelected = ReferenceEquals(edge, _selectedEdge);
            var isActive = hasSelection && _activeEdges.Contains(edge);

            double opacity;
            IPen pen;
            if (highlight is null)
            {
                pen = isHover || isSelected || isActive ? v.StrongPen : v.Pen;
                opacity = isHover || isSelected || isActive ? 1.0 : 0.86;
            }
            else if (inHi)
            {
                pen = isHover || isSelected || isActive ? v.StrongPen : v.Pen;
                opacity = 0.97;
            }
            else
            {
                pen = v.Pen;
                opacity = 0.085;
            }

            using (context.PushOpacity(opacity))
            {
                context.DrawGeometry(null, pen, v.Curve);
                context.DrawGeometry(v.Brush, null, v.Arrow);
            }
        }
    }

    private void EnsureLabels()
    {
        if (_labelsReady || _graph is null) return;
        _labelsReady = true;
        var placed = new List<Rect>();
        var nodeRects = new List<Rect>(_graph.Nodes.Count);
        foreach (var n in _graph.Nodes) nodeRects.Add(new Rect(n.X - 5, n.Y - 5, n.W + 10, n.H + 10));

        double[] candidates = { 0.5, 0.42, 0.58, 0.35, 0.65, 0.28, 0.72, 0.22, 0.78, 0.85, 0.15, 0.9, 0.1, 0.94 };
        foreach (var edge in _graph.Edges)
        {
            if (!_edgeVisuals.TryGetValue(edge, out var v) || edge.Samples.Length < 2) continue;
            v.LabelVisible = false;
            var w = v.Label.Width + 12;
            var h = v.Label.Height + 4;
            foreach (var t in candidates)
            {
                var p = PointAt(edge.Samples, t);
                var baseOffset = edge.Thickness * 0.5 + 5 + h * 0.5;
                // Сначала над линией, затем под ней; при занятом месте пробуем другие точки кривой.
                for (var side = -1; side <= 1; side += 2)
                {
                    var cy = p.Y + side * baseOffset;
                    var r = new Rect(p.X - w * 0.5, cy - h * 0.5, w, h);
                    if (IntersectsAny(r, nodeRects) || IntersectsAny(r, placed)) continue;
                    v.LabelRect = r;
                    v.LabelVisible = true;
                    placed.Add(Grow(r, 3, 2));
                    goto placedLabel;
                }
            }
        placedLabel: ;
        }
    }

    private static Rect Grow(Rect rect, double dx, double dy) =>
        new(rect.X - dx, rect.Y - dy, rect.Width + dx * 2, rect.Height + dy * 2);

    private static GraphPoint PointAt(GraphPoint[] samples, double t)
    {
        var f = Math.Clamp(t, 0, 1) * (samples.Length - 1);
        var i = (int)Math.Floor(f);
        if (i >= samples.Length - 1) return samples[^1];
        var frac = f - i;
        var a = samples[i];
        var b = samples[i + 1];
        return new GraphPoint(a.X + (b.X - a.X) * frac, a.Y + (b.Y - a.Y) * frac);
    }

    private static bool IntersectsAny(Rect rect, List<Rect> others)
    {
        for (var i = 0; i < others.Count; i++)
        {
            var o = others[i];
            if (rect.X < o.Right && o.X < rect.Right && rect.Y < o.Bottom && o.Y < rect.Bottom) return true;
        }
        return false;
    }

    private void DrawEdgeLabels(DrawingContext context, HashSet<FlowEdge>? highlight, bool hasSelection)
    {
        if (_graph is null) return;
        EnsureLabels();
        foreach (var edge in _graph.Edges)
        {
            if (!_edgeVisuals.TryGetValue(edge, out var v)) continue;
            if (!v.LabelVisible) continue;
            var inHi = highlight is null || highlight.Contains(edge);
            var isSelected = ReferenceEquals(edge, _selectedEdge);
            var isHover = ReferenceEquals(edge, _hoverEdge);
            var isActive = hasSelection && _activeEdges.Contains(edge);
            if (hasSelection && !inHi && !isSelected && !isHover && !isActive) continue;

            var opacity = highlight is null || inHi ? 1.0 : 0.16;
            using (context.PushOpacity(opacity))
            {
                var r = v.LabelRect;
                var borderPen = MakePen(v.Brush, isSelected || isHover ? 1.6 : 1.0, false, false);
                context.DrawRectangle(LabelFill, borderPen, r, 7, 7);
                context.DrawText(v.Label, new Point(r.X + 6, r.Y + 2));
                if (_edgeMarks.TryGetValue(edge, out var marks) && marks.Count > 0)
                {
                    var count = Math.Min(marks.Count, 3);
                    for (var k = 0; k < count; k++)
                    {
                        var cx = r.Right - 4 - k * 8;
                        var cy = r.Y + 3;
                        context.DrawEllipse(GraphPalette.MarkDotBrush(marks[k]), null, new Point(cx, cy), 3.4, 3.4);
                    }
                }
            }
        }
    }

    private void DrawNode(DrawingContext context, FlowNode node, bool on, bool showText, bool selected, bool hovered)
    {
        var v = GetNodeVisual(node);
        var rect = new Rect(node.X, node.Y, node.W, node.H);
        using (context.PushOpacity(on ? 1.0 : 0.2))
        {
            if (!showText)
            {
                // Режим обзора: подписи не помещаются — рисуем цветные карточки-блоки по типу объекта.
                EnsureDensePens();
                var radius = Math.Min(10, node.H * 0.28);
                context.DrawRectangle(ShadowBrush, null, new Rect(rect.X, rect.Y + 2.0, rect.Width, rect.Height), radius, radius);
                var idx = (int)node.Kind;
                var pen = selected ? _denseSelectedPens[idx] : _densePens[idx];
                context.DrawRectangle(GraphPalette.KindDenseBrush(node.Kind), pen, rect, radius, radius);
                if (hovered)
                    context.DrawRectangle(null, hovered && selected ? _denseSelectedPens[idx] : _densePens[idx], rect, radius, radius);
                return;
            }

            context.DrawRectangle(ShadowBrush, null, new Rect(rect.X, rect.Y + 2.4, rect.Width, rect.Height), 10, 10);
            if (selected) context.DrawRectangle(null, NodeSelectedHaloPen, Grow(rect, 2.6, 2.6), 12, 12);
            var border = selected ? NodeSelectedPen : hovered ? NodeHoverPen : NodeBorderPen;
            context.DrawRectangle(NodeFill, border, rect, 10, 10);

            var kindColor = GraphPalette.KindBrush(node.Kind);
            var kindSoft = GraphPalette.KindSoftBrush(node.Kind);
            // Цветная полоса типа слева.
            context.DrawRectangle(kindColor, null, new Rect(node.X + 4, node.Y + 12, 3.6, node.H - 24), 1.8, 1.8);

            // Круглая «иконка» с буквой типа.
            var ic = new Point(node.X + 23.5, node.Y + node.H / 2);
            context.DrawEllipse(kindSoft, null, ic, 10.5, 10.5);
            context.DrawText(v.Letter, new Point(ic.X - v.Letter.Width / 2, ic.Y - v.Letter.Height / 2));

            var textLeft = node.X + v.TextOffsetX;
            var contentH = v.NameLines.Length * 14.5 + 3 + v.Stats.Height;
            var top = node.Y + Math.Max(4, (node.H - contentH) / 2);
            for (var i = 0; i < v.NameLines.Length; i++)
                context.DrawText(v.NameLines[i], new Point(textLeft, top + i * 14.5));
            context.DrawText(v.Stats, new Point(textLeft, top + v.NameLines.Length * 14.5 + 3));
        }
    }

    private void EnsureDensePens()
    {
        if (Math.Abs(DensePenScale - _scale) < 1e-6) return;
        DensePenScale = _scale;
        for (var i = 0; i < 2; i++)
        {
            var kind = (GraphObjectKind)i;
            _densePens[i] = MakePen(GraphPalette.KindBrush(kind), Math.Max(1.0, 1.25 / _scale), false, true);
            _denseSelectedPens[i] = MakePen(GraphPalette.KindBrush(kind), Math.Max(2.2, 2.4 / _scale), false, true);
        }
    }

    private void DrawSearchRings(DrawingContext context)
    {
        if (_searchMatches.Count == 0 || _graph is null) return;
        for (var i = 0; i < _searchOrder.Count; i++)
        {
            var node = _searchOrder[i];
            if (!_graph.Nodes.Contains(node)) continue;
            var sx = node.X * _scale + _offsetX;
            var sy = node.Y * _scale + _offsetY;
            var sw = node.W * _scale;
            var sh = node.H * _scale;
            var r = new Rect(sx - 4, sy - 4, sw + 8, sh + 8);
            var current = i == _searchIndex;
            using (context.PushOpacity(current ? 1.0 : 0.8))
                context.DrawRectangle(null, current ? SearchCurrentPen : SearchRingPen, r, 12, 12);
        }
    }

    private void DrawNodeBadges(DrawingContext context, FlowNode node, double opacity, bool showText)
    {
        var hasMarks = _nodeMarks.TryGetValue(node, out var marks) && marks.Count > 0;
        // Пометки проблем (критично/разбаланс) на схеме не рисуем — только отметки пользователя.
        if (!hasMarks || marks is null) return;

        var sx = node.X * _scale + _offsetX;
        var sy = node.Y * _scale + _offsetY;
        var sw = node.W * _scale;
        var right = sx + sw - 1;
        var top = Math.Max(sy - 3, 2);

        using (context.PushOpacity(opacity))
        {
            if (_scale < 0.4)
            {
                // Компактный обзор: вместо крупных плашек — цветные точки, чтобы не перекрывать соседей.
                var cx = right - 3;
                var cy = top + 4;
                var count = Math.Min(marks.Count, 4);
                for (var k = 0; k < count; k++)
                {
                    context.DrawEllipse(GraphPalette.MarkDotBrush(marks[k]), PillBorderPen, new Point(cx, cy), 3.8, 3.8);
                    cx -= 8.4;
                }
                return;
            }

            var markCount = Math.Min(marks.Count, 4);
            for (var k = 0; k < markCount; k++)
            {
                var cx = right - 5;
                var cy = top + 8;
                context.DrawEllipse(GraphPalette.MarkDotBrush(marks[k]), MarkDotPen, new Point(cx, cy), 4.8, 4.8);
                right -= 10;
            }
        }
    }

    /// <summary>Рисует круглую плашку-счётчик справа налево; возвращает новую правую границу.</summary>
    private static double DrawCountPill(DrawingContext context, double right, double top, int count, IBrush brush, string prefix)
    {
        var text = (prefix.Length > 0 ? prefix + " " : "") + count.ToString(Ru);
        var ft = new FormattedText(text, Ru, FlowDirection.LeftToRight, Bold, 9.5, WhiteBrush);
        var h = 17.0;
        var w = Math.Max(h, ft.Width + 11);
        var r = new Rect(right - w, top, w, h);
        context.DrawRectangle(brush, PillBorderPen, r, h / 2, h / 2);
        context.DrawText(ft, new Point(r.X + (w - ft.Width) / 2, r.Y + (h - ft.Height) / 2));
        return r.X - 4;
    }

    // ================= текст =================

    private NodeVisual GetNodeVisual(FlowNode node)
    {
        if (_nodeVisuals.TryGetValue(node, out var cached)) return cached;

        const double textOffset = 40;
        const double nameSize = 12.0;
        const double statsSize = 10.0;
        var maxTextWidth = Math.Max(30, node.W - textOffset - 10);
        var lines = WrapLines(node.Name, SemiBold, nameSize, maxTextWidth, 2);
        var nameFts = new FormattedText[lines.Count];
        for (var i = 0; i < lines.Count; i++)
            nameFts[i] = new FormattedText(lines[i], Ru, FlowDirection.LeftToRight, SemiBold, nameSize, InkBrush);
        var statsText = Ellipsize(StatsText(node), Regular, statsSize, maxTextWidth);
        var stats = new FormattedText(statsText, Ru, FlowDirection.LeftToRight, Regular, statsSize, MutedBrush);
        var letter = new FormattedText(node.Kind.Letter(), Ru, FlowDirection.LeftToRight, Bold, 11.2, GraphPalette.KindBrush(node.Kind));
        var visual = new NodeVisual { NameLines = nameFts, Stats = stats, Letter = letter, TextOffsetX = textOffset };
        _nodeVisuals[node] = visual;
        return visual;
    }

    private static string StatsText(FlowNode node)
    {
        if (node.In.Count == 0 && node.Out.Count > 0) return "расход " + TonsShort(node.OutMass);
        if (node.Out.Count == 0 && node.In.Count > 0) return "приход " + TonsShort(node.InMass);
        if (node.In.Count == 0 && node.Out.Count == 0) return "нет операций";
        return "приход " + TonsShort(node.InMass) + " · расход " + TonsShort(node.OutMass);
    }

    private static List<string> WrapLines(string text, Typeface typeface, double fontSize, double maxWidth, int maxLines)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length == 0 || MeasureWidth(candidate, typeface, fontSize) <= maxWidth)
                current = candidate;
            else
            {
                lines.Add(current);
                current = word;
            }
        }
        if (current.Length > 0) lines.Add(current);
        if (lines.Count == 0) lines.Add(text);

        if (lines.Count > maxLines)
        {
            var last = string.Join(" ", lines.Skip(maxLines - 1));
            lines = lines.Take(maxLines - 1).ToList();
            lines.Add(last);
        }
        for (var i = 0; i < lines.Count; i++) lines[i] = Ellipsize(lines[i], typeface, fontSize, maxWidth);
        return lines;
    }

    private static string Ellipsize(string text, Typeface typeface, double fontSize, double maxWidth)
    {
        if (MeasureWidth(text, typeface, fontSize) <= maxWidth) return text;
        var end = text.Length;
        while (end > 1 && MeasureWidth(text.Substring(0, end).TrimEnd() + "…", typeface, fontSize) > maxWidth) end--;
        return text.Substring(0, end).TrimEnd() + "…";
    }

    private static double MeasureWidth(string text, Typeface typeface, double fontSize)
    {
        if (text.Length == 0) return 0;
        var ft = new FormattedText(text, Ru, FlowDirection.LeftToRight, typeface, fontSize, InkBrush);
        return ft.Width;
    }

    private static string TonsShort(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) value = 0;
        if (value >= 10000) return Num.Short(value / 1000, "0.##") + " тыс. т";
        return Num.Short(value, "0.##") + " т";
    }

    private static Pen MakePen(IBrush brush, double thickness, bool dashed, bool round)
    {
        var pen = new Pen(brush, thickness)
        {
            LineCap = round ? PenLineCap.Round : PenLineCap.Flat,
            LineJoin = PenLineJoin.Round
        };
        if (dashed) pen.DashStyle = new DashStyle(new double[] { 4.2, 3.0 }, 0);
        return pen;
    }
}
