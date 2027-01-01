using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using OpsVizRework.Controls;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Graph;
using OpsVizRework.Core.Models;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

/// <summary>
/// Страница «Схема потоков»: интерактивная карта объектов и перекачек с фильтром
/// продукта, поиском, группировкой, подписями, подсветкой цепочки, скрытием объектов
/// и overlay-карточкой выбранного объекта/связи. Клик по операции открывает разбор
/// в инспекторе справа.
/// </summary>
public partial class SchemaPage : UserControl
{
    private const int MaxOverlayOps = 60;
    private const string AllProductsLabel = "Все продукты";
    /// <summary>Сколько продуктов показывать в легенде по умолчанию; остальные — в выпадающем списке.</summary>
    private const int LegendTopProducts = 4;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly FontFamily NumFont = new("Bahnschrift");

    private static readonly ImmutableSolidColorBrush InkBrush = new(GraphPalette.Ink);
    private static readonly ImmutableSolidColorBrush InkSoftBrush = new(GraphPalette.InkSoft);
    private static readonly ImmutableSolidColorBrush MutedBrush = new(GraphPalette.Muted);
    private static readonly ImmutableSolidColorBrush FaintBrush = new(Color.Parse("#93A1AE"));
    private static readonly ImmutableSolidColorBrush AccentDarkBrush = new(GraphPalette.AccentDark);
    private static readonly ImmutableSolidColorBrush DangerBrush = new(GraphPalette.Danger);
    private static readonly ImmutableSolidColorBrush WarningBrush = new(GraphPalette.Warning);
    private static readonly ImmutableSolidColorBrush SuccessBrush = new(GraphPalette.Success);
    private static readonly ImmutableSolidColorBrush InfoBrush = new(GraphPalette.Info);
    private static readonly ImmutableSolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly ImmutableSolidColorBrush SurfaceAltBrush = new(Color.Parse("#F7F9FB"));
    private static readonly ImmutableSolidColorBrush BorderSoftBrush = new(Color.Parse("#E8EDF2"));
    private static readonly ImmutableSolidColorBrush CardStroke = new(Color.Parse("#E1E7ED"));

    private readonly MainViewModel _vm;
    private FlowGraph? _graph;
    private DataSnapshot? _builtSnapshot;
    private TopLevel? _topLevel;
    private string _graphKey = "";
    private int _dataVersion;
    private string? _productFilter;
    private string _searchText = "";
    private string? _selectedNodeName;
    private string? _selectedEdgeSrc;
    private string? _selectedEdgeDst;
    private bool _syncing;
    private bool _suppressOverlayAfterFocus;
    private int _searchCount;
    private readonly Dictionary<string, OperationRow> _rowsByKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selectedOpKeys = new(StringComparer.Ordinal);
    private bool _ctrlOnLastOpRowPress;

    public SchemaPage(MainViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        InitializeComponent();

        AttachedToVisualTree += (_, _) => OnAttachedToTree();
        DetachedFromVisualTree += (_, _) => OnDetachedFromTree();

        CanvasView.NodeSelected += OnNodeSelected;
        CanvasView.EdgeSelected += OnEdgeSelected;
        CanvasView.SelectionCleared += OnCanvasSelectionCleared;
        CanvasView.HideRequested += OnHideRequested;
        CanvasView.OnlyRequested += OnOnlyRequested;
        CanvasView.FocusRequested += OnFocusRequested;
        CanvasView.ShowAllRequested += OnShowAllRequested;
        CanvasView.OperationActivated += OnOperationActivated;
        CanvasView.ViewChanged += UpdateZoomLabel;

        _vm.DataChanged += OnVmDataChanged;
        _vm.SettingsChanged += OnVmSettingsChanged;
        _vm.MarksChanged += OnVmMarksChanged;
        _vm.SelectionChanged += OnVmSelectionChanged;
        _vm.PageChanged += OnVmPageChanged;
        _vm.SchemaFocusRequested += OnSchemaFocusRequested;
    }

    // ================= привязка к дереву и события VM =================

    private void OnAttachedToTree()
    {
        if (_topLevel is not null) _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        try
        {
            ApplyVmState(newData: !ReferenceEquals(_builtSnapshot, _vm.Snapshot));
            if (_vm.PendingSchemaOperationKey is not null)
                Dispatcher.UIThread.Post(FocusPendingOperation, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            Report("Не удалось построить схему", ex);
        }
    }

    private void OnDetachedFromTree()
    {
        if (_topLevel is not null) _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _topLevel = null;
    }

    private void OnVmDataChanged()
    {
        if (_syncing) return;
        try
        {
            ApplyVmState(newData: !ReferenceEquals(_builtSnapshot, _vm.Snapshot));
        }
        catch (Exception ex)
        {
            Report("Не удалось обновить схему", ex);
        }
    }

    private void OnVmSettingsChanged()
    {
        if (_syncing) return;
        try
        {
            ApplyVmState(newData: !ReferenceEquals(_builtSnapshot, _vm.Snapshot));
        }
        catch (Exception ex)
        {
            Report("Не удалось применить настройки схемы", ex);
        }
    }

    private void OnVmMarksChanged()
    {
        try
        {
            CanvasView.SetMarks(BuildMarks());
            if (OverlayPanel.IsVisible) RefreshOverlay();
        }
        catch (Exception ex)
        {
            Report("Не удалось обновить отметки на схеме", ex);
        }
    }

    private void OnVmSelectionChanged()
    {
        try
        {
            // Глобальный выбор операции изменился вне карточки схемы (например, в таблице
            // «Операций») — старый мультивыбор операций на схеме больше не актуален.
            if (_selectedOpKeys.Count > 0 &&
                (_vm.SelectedRow is null || !_selectedOpKeys.Contains(_vm.SelectedRow.Key)))
                _selectedOpKeys.Clear();
            UpdateActiveOperations();
            if (OverlayPanel.IsVisible) RefreshOverlay();
        }
        catch (Exception ex)
        {
            Report("Не удалось обновить выбранную операцию", ex);
        }
    }

    private void OnVmPageChanged()
    {
        if (_vm.CurrentPage != AppPage.Schema) return;
        try
        {
            ApplyVmState(newData: !ReferenceEquals(_builtSnapshot, _vm.Snapshot));
            if (_vm.PendingSchemaOperationKey is not null)
                Dispatcher.UIThread.Post(FocusPendingOperation, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            Report("Не удалось обновить схему", ex);
        }
    }

    /// <summary>Фокус в поле поиска (Ctrl+F из MainWindow).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ================= состояние и перестроение =================

    private void ResetForNewData()
    {
        _dataVersion++;
        _productFilter = null;
        _selectedNodeName = null;
        _selectedEdgeSrc = null;
        _selectedEdgeDst = null;
        _searchText = "";
        _searchCount = 0;
        _selectedOpKeys.Clear();
        _syncing = true;
        try
        {
            if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
        }
        finally
        {
            _syncing = false;
        }
        SearchInfo.IsVisible = false;
        OverlayPanel.IsVisible = false;
        CanvasView.ClearSelection();
    }

    private void ApplyVmState(bool newData)
    {
        if (_syncing) return;
        if (newData) ResetForNewData();

        SyncProducts();
        var key = BuildGraphKey();
        if (_graph is null || !string.Equals(key, _graphKey, StringComparison.Ordinal))
        {
            _graphKey = key;
            _builtSnapshot = _vm.Snapshot;
            BuildGraph();
        }
        else
        {
            CanvasView.SetOptions(_vm.Settings.ShowEdgeLabels, _vm.Settings.ChainHighlight);
            UpdateToggles();
            UpdateHiddenButton();
            UpdateHeader();
            UpdateEmptyState();
            if (OverlayPanel.IsVisible) RefreshOverlay();
        }
    }

    private string HiddenKey()
    {
        if (_vm.HiddenObjects.Count == 0) return "\u0001";
        return string.Join("\u0002", _vm.HiddenObjects.OrderBy(h => h, StringComparer.OrdinalIgnoreCase));
    }

    private string BuildGraphKey() =>
        string.Join("|",
            _dataVersion.ToString(Ru),
            _vm.Settings.GroupParallel ? "g1" : "g0",
            _vm.ThresholdPct.ToString("R", CultureInfo.InvariantCulture),
            _productFilter ?? "\u0001all",
            HiddenKey());

    private void SyncProducts()
    {
        if (_productFilter is not null && !_vm.Products.Contains(_productFilter, StringComparer.OrdinalIgnoreCase))
            _productFilter = null;
        var items = new List<string> { AllProductsLabel };
        items.AddRange(_vm.Products);
        var index = 0;
        if (_productFilter is not null)
        {
            var found = items.FindIndex(i => string.Equals(i, _productFilter, StringComparison.OrdinalIgnoreCase));
            if (found > 0) index = found;
            else _productFilter = null;
        }
        _syncing = true;
        try
        {
            ProductCombo.ItemsSource = items;
            ProductCombo.SelectedIndex = index;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void BuildGraph()
    {
        var graph = FlowGraph.Build(
            _vm.Operations.Select(r => r.Operation),
            new GraphOptions
            {
                GroupParallel = _vm.Settings.GroupParallel,
                ProductFilter = _productFilter,
                Hidden = _vm.HiddenObjects,
                ThresholdPct = _vm.ThresholdPct
            });
        _graph = graph;
        _builtSnapshot = _vm.Snapshot;

        _rowsByKey.Clear();
        foreach (var row in _vm.Operations) _rowsByKey[row.Key] = row;

        CanvasView.SetGraph(graph);
        CanvasView.SetHiddenCount(_vm.HiddenCount);
        CanvasView.SetOptions(_vm.Settings.ShowEdgeLabels, _vm.Settings.ChainHighlight);
        CanvasView.SetMarks(BuildMarks());
        _searchCount = CanvasView.HighlightSearch(_searchText);
        UpdateSearchInfo(_searchCount, CanvasView.CurrentMatchIndex);
        UpdateActiveOperations();

        RestoreSelection();
        UpdateToggles();
        UpdateHiddenButton();
        UpdateHeader();
        UpdateLegend();
        UpdateEmptyState();
        UpdateZoomLabel();
    }

    private void RestoreSelection()
    {
        FlowNode? node = null;
        FlowEdge? edge = null;
        if (_selectedNodeName is not null)
        {
            node = _graph?.FindNode(_selectedNodeName);
            if (node is null) _selectedNodeName = null;
        }
        else if (_selectedEdgeSrc is not null && _selectedEdgeDst is not null)
        {
            edge = _graph?.FindEdge(_selectedEdgeSrc, _selectedEdgeDst);
            if (edge is null)
            {
                _selectedEdgeSrc = null;
                _selectedEdgeDst = null;
            }
        }
        CanvasView.SetSelection(node, edge);
        if (_suppressOverlayAfterFocus)
        {
            // Двойной клик — это переход по цепочке: не заслоняем схему карточкой,
            // чтобы соседние объекты оставались доступны для следующего шага.
            OverlayPanel.IsVisible = false;
        }
        else if (node is not null) ShowNodeOverlay(node);
        else if (edge is not null) ShowEdgeOverlay(edge);
        else
        {
            _selectedNodeName = null;
            _selectedEdgeSrc = null;
            _selectedEdgeDst = null;
            _selectedOpKeys.Clear();
            OverlayPanel.IsVisible = false;
        }
    }

    private void RefreshOverlay()
    {
        if (_selectedNodeName is not null)
        {
            var node = _graph?.FindNode(_selectedNodeName);
            if (node is not null)
            {
                ShowNodeOverlay(node);
                return;
            }
            _selectedNodeName = null;
        }
        if (_selectedEdgeSrc is not null && _selectedEdgeDst is not null)
        {
            var edge = _graph?.FindEdge(_selectedEdgeSrc, _selectedEdgeDst);
            if (edge is not null)
            {
                ShowEdgeOverlay(edge);
                return;
            }
            _selectedEdgeSrc = null;
            _selectedEdgeDst = null;
        }
        OverlayPanel.IsVisible = false;
    }

    private Dictionary<string, int> BuildMarks()
    {
        var marks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in _vm.Operations)
            if (row.Mark >= 0) marks[row.Key] = row.Mark;
        return marks;
    }

    // ================= обработчики выбора на схеме =================

    private void OnNodeSelected(FlowNode node)
    {
        _selectedNodeName = node.Name;
        _selectedEdgeSrc = null;
        _selectedEdgeDst = null;
        _selectedOpKeys.Clear();
        UpdateActiveOperations();
        try
        {
            ShowNodeOverlay(node);
        }
        catch (Exception ex)
        {
            Report("Не удалось показать объект", ex);
        }
    }

    private void OnEdgeSelected(FlowEdge edge)
    {
        _selectedNodeName = null;
        _selectedEdgeSrc = edge.Src.Name;
        _selectedEdgeDst = edge.Dst.Name;
        _selectedOpKeys.Clear();
        UpdateActiveOperations();
        try
        {
            ShowEdgeOverlay(edge);
        }
        catch (Exception ex)
        {
            Report("Не удалось показать связь", ex);
        }
    }

    private void OnCanvasSelectionCleared()
    {
        _selectedNodeName = null;
        _selectedEdgeSrc = null;
        _selectedEdgeDst = null;
        _selectedOpKeys.Clear();
        UpdateActiveOperations();
        OverlayPanel.IsVisible = false;
    }

    private void OnOperationActivated(FlowEdge edge, Operation operation) => SelectOperation(operation);

    /// <summary>
    /// Подсветить на схеме выбранные операции: при мультивыборе (Ctrl) — все выбранные,
    /// иначе — операцию, выбранную в общем состоянии (как раньше).
    /// </summary>
    private void UpdateActiveOperations()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (_selectedOpKeys.Count > 0) keys.UnionWith(_selectedOpKeys);
        else if (_vm.SelectedRow is { } row) keys.Add(row.Key);
        try { CanvasView.SetActiveOperations(keys); }
        catch (Exception ex) { Report("Не удалось подсветить операции на схеме", ex); }
    }

    private bool IsOperationRowSelected(OperationRow row) =>
        _selectedOpKeys.Count > 0
            ? _selectedOpKeys.Contains(row.Key)
            : ReferenceEquals(_vm.SelectedRow, row);

    /// <summary>Клик по операции в карточке: обычный — открыть разбор, Ctrl — добавить/убрать из выбора.</summary>
    private void SelectOperationRow(OperationRow row, bool ctrl)
    {
        try
        {
            if (!ctrl)
            {
                _selectedOpKeys.Clear();
                _selectedOpKeys.Add(row.Key);
                UpdateActiveOperations();
                _vm.SelectOperation(row);
                RefreshOverlay();
                return;
            }

            if (_selectedOpKeys.Contains(row.Key))
            {
                _selectedOpKeys.Remove(row.Key);
                if (_selectedOpKeys.Count == 0)
                {
                    _vm.SelectOperation(null);
                }
                else if (_vm.SelectedRow is null || !_selectedOpKeys.Contains(_vm.SelectedRow.Key))
                {
                    var replacement = _vm.Operations.FirstOrDefault(r => _selectedOpKeys.Contains(r.Key));
                    _vm.SelectOperation(replacement);
                }
            }
            else
            {
                _selectedOpKeys.Add(row.Key);
                _vm.SelectOperation(row);
            }
            UpdateActiveOperations();
            RefreshOverlay();
            var count = _selectedOpKeys.Count;
            _vm.SetStatus(count > 0
                ? $"На схеме выбрано операций: {count}. Ctrl+клик — добавить/убрать, обычный клик — открыть разбор."
                : "Выбор операций на схеме снят.");
        }
        catch (Exception ex)
        {
            Report("Не удалось выбрать операцию на схеме", ex);
        }
    }

    private void SelectOperation(Operation operation)
    {
        try
        {
            if (_rowsByKey.TryGetValue(operation.Key, out var row))
            {
                _selectedOpKeys.Clear();
                _selectedOpKeys.Add(row.Key);
                _vm.SelectOperation(row);
                UpdateActiveOperations();
                RefreshOverlay();
                return;
            }
            var fallback = _vm.Operations.FirstOrDefault(r => string.Equals(r.Key, operation.Key, StringComparison.Ordinal));
            if (fallback is not null)
            {
                _selectedOpKeys.Clear();
                _selectedOpKeys.Add(fallback.Key);
                _vm.SelectOperation(fallback);
                UpdateActiveOperations();
                RefreshOverlay();
            }
            else
            {
                _vm.SetStatus("Операция не найдена в текущей выборке периода.");
            }
        }
        catch (Exception ex)
        {
            Report("Не удалось открыть разбор операции", ex);
        }
    }

    private void OnSchemaFocusRequested()
    {
        if (_vm.CurrentPage != AppPage.Schema) return;
        Dispatcher.UIThread.Post(FocusPendingOperation, DispatcherPriority.Background);
    }

    /// <summary>Переход из таблицы «Операций» по двойному клику: показать операцию на схеме.</summary>
    private void FocusPendingOperation()
    {
        if (_vm.CurrentPage != AppPage.Schema) return;
        var key = _vm.TakePendingSchemaOperationKey();
        if (string.IsNullOrEmpty(key)) return;
        try
        {
            var edge = FindEdgeForOperation(key!);
            if (edge is null && (_productFilter is not null || _vm.HiddenObjects.Count > 0))
            {
                // Операция могла быть скрыта фильтром продукта или скрытыми объектами —
                // показываем её: сбрасываем только эти ограничения схемы.
                _productFilter = null;
                _vm.ClearHiddenObjects();
                ApplyVmState(newData: false);
                edge = FindEdgeForOperation(key!);
            }
            if (edge is null)
            {
                _vm.SetStatus("Операция не найдена на схеме — возможно, она не попала в текущую группировку.");
                return;
            }

            CanvasView.SelectEdge(edge, center: true);
            _selectedOpKeys.Clear();
            _selectedOpKeys.Add(key!);
            UpdateActiveOperations();
            RefreshOverlay();
            var row = _rowsByKey.TryGetValue(key!, out var found) ? found : null;
            _vm.SetStatus(row is null
                ? $"Схема: показана связь {edge.Src.Name} → {edge.Dst.Name}."
                : $"Схема: операция {row.RouteText} · связь {edge.Src.Name} → {edge.Dst.Name} выделена.");
        }
        catch (Exception ex)
        {
            Report("Не удалось показать операцию на схеме", ex);
        }
    }

    private FlowEdge? FindEdgeForOperation(string key) =>
        _graph?.Edges.FirstOrDefault(e => e.Ops.Any(op => string.Equals(op.Key, key, StringComparison.Ordinal)));

    // ================= контекстные действия =================

    private HashSet<string> AllObjectNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _vm.Operations)
        {
            var src = row.Operation.SourceName?.Trim();
            var dst = row.Operation.ReceiverName?.Trim();
            if (!string.IsNullOrEmpty(src)) set.Add(src!);
            if (!string.IsNullOrEmpty(dst)) set.Add(dst!);
        }
        return set;
    }

    private void OnHideRequested(FlowNode node)
    {
        try
        {
            var next = _vm.HiddenObjects.Append(node.Name).ToList();
            _vm.SetHiddenObjects(next);
            if (string.Equals(_selectedNodeName, node.Name, StringComparison.OrdinalIgnoreCase))
            {
                _selectedNodeName = null;
                _selectedEdgeSrc = null;
                _selectedEdgeDst = null;
                OverlayPanel.IsVisible = false;
            }
            ApplyVmState(newData: false);
            _vm.SetStatus($"Объект «{node.Name}» скрыт. Скрыто объектов: {_vm.HiddenCount}.");
        }
        catch (Exception ex)
        {
            Report("Не удалось скрыть объект", ex);
        }
    }

    private void OnOnlyRequested(FlowNode node, bool chain)
    {
        try
        {
            var all = AllObjectNames();
            HashSet<string> keep;
            if (chain)
            {
                // Цепочку считаем по полному графу (без скрытых), а не по текущему
                // срезу после фокуса/скрытия — иначе «тупик» после первого перехода.
                keep = GraphNavigation.ChainNames(
                    _vm.Operations.Select(r => r.Operation), node.Name, _productFilter,
                    _vm.Settings.GroupParallel, _vm.ThresholdPct);
            }
            else
            {
                keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { node.Name };
            }
            var hidden = all.Where(n => !keep.Contains(n)).ToList();
            _vm.SetHiddenObjects(hidden);
            _selectedNodeName = node.Name;
            _selectedEdgeSrc = null;
            _selectedEdgeDst = null;
            ApplyVmState(newData: false);
            _vm.SetStatus(chain
                ? $"Показана только цепочка объекта «{node.Name}»: объектов {keep.Count}, скрыто {_vm.HiddenCount}."
                : $"Показан только объект «{node.Name}»; скрыто объектов: {_vm.HiddenCount}.");
        }
        catch (Exception ex)
        {
            Report("Не удалось ограничить схему", ex);
        }
    }

    private void OnFocusRequested(FlowNode node)
    {
        try
        {
            var all = AllObjectNames();
            // Соседей ищем в ПОЛНОМ графе (без учёта текущих скрытий): так после
            // двойного клика по соседу раскрываются его соседи, и по цепочке можно
            // идти дальше сколько угодно, а не упираться в первый же «тупик».
            var keepNames = GraphNavigation.NeighborhoodNames(
                _vm.Operations.Select(r => r.Operation), node.Name, _productFilter,
                _vm.Settings.GroupParallel, _vm.ThresholdPct);
            var keepCount = keepNames.Count;
            _vm.SetHiddenObjects(all.Where(n => !keepNames.Contains(n)).ToList());
            _selectedNodeName = node.Name;
            _selectedEdgeSrc = null;
            _selectedEdgeDst = null;
            OverlayPanel.IsVisible = false;
            _suppressOverlayAfterFocus = true;
            try
            {
                ApplyVmState(newData: false);
            }
            finally
            {
                _suppressOverlayAfterFocus = false;
            }
            _vm.SetStatus($"Показаны объект «{node.Name}» и его соседи по потоку: объектов {keepCount}, скрыто {_vm.HiddenCount}. Дважды щёлкните по соседнему объекту, чтобы продолжить по цепочке; одинарный клик — карточка объекта.");
        }
        catch (Exception ex)
        {
            Report("Не удалось сфокусироваться на объекте", ex);
        }
    }

    private void OnShowAllRequested() => ShowAllHidden();

    private void ShowAllHidden()
    {
        try
        {
            if (_vm.HiddenObjects.Count == 0) return;
            var was = _vm.HiddenCount;
            _vm.ClearHiddenObjects();
            ApplyVmState(newData: false);
            _vm.SetStatus($"Скрытые объекты снова показаны (было скрыто: {was}).");
        }
        catch (Exception ex)
        {
            Report("Не удалось показать скрытые объекты", ex);
        }
    }

    // ================= панель инструментов =================

    private void ToggleSetting(Action<AppSettings> mutate)
    {
        try
        {
            var next = _vm.CloneSettings();
            mutate(next);
            _vm.UpdateSettings(next);
        }
        catch (Exception ex)
        {
            Report("Не удалось изменить настройки схемы", ex);
        }
    }

    private void GroupButton_Click(object? sender, RoutedEventArgs e) =>
        ToggleSetting(s => s.GroupParallel = !s.GroupParallel);

    private void LabelsButton_Click(object? sender, RoutedEventArgs e) =>
        ToggleSetting(s => s.ShowEdgeLabels = !s.ShowEdgeLabels);

    private void ChainButton_Click(object? sender, RoutedEventArgs e) =>
        ToggleSetting(s => s.ChainHighlight = !s.ChainHighlight);

    private void ProductCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        try
        {
            var index = ProductCombo.SelectedIndex;
            _productFilter = index <= 0 ? null : ProductCombo.SelectedItem as string;
            ApplyVmState(newData: false);
        }
        catch (Exception ex)
        {
            Report("Не удалось применить фильтр продукта", ex);
        }
    }

    private void Fit_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            CanvasView.Fit();
        }
        catch (Exception ex)
        {
            Report("Не удалось вписать схему", ex);
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => CanvasView.ZoomBy(1.22);
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => CanvasView.ZoomBy(1 / 1.22);
    private void ShowHidden_Click(object? sender, RoutedEventArgs e) => ShowAllHidden();

    private void Reset_Click(object? sender, RoutedEventArgs e) => ResetLayout();

    /// <summary>
    /// Кнопка «Сбросить» на схеме: вернуть перетащенные элементы на исходные места
    /// и вписать схему в окно. Выделение, поиск и фильтры не трогаются (снять выбор
    /// можно кликом по фону или Esc).
    /// </summary>
    private void ResetLayout()
    {
        try
        {
            var moved = CanvasView.ResetNodePositions();
            _vm.SetStatus(moved
                ? "Положение элементов схемы сброшено, схема вписана в окно."
                : "Элементы схемы уже на исходных местах; схема вписана в окно.");
        }
        catch (Exception ex)
        {
            Report("Не удалось сбросить положение элементов схемы", ex);
        }
    }

    /// <summary>Полный сброс фильтров, поиска и режимов схемы (кнопка в пустом состоянии).</summary>
    private void ResetFiltersAndModes()
    {
        try
        {
            _productFilter = null;
            _searchText = "";
            _searchCount = 0;
            _selectedNodeName = null;
            _selectedEdgeSrc = null;
            _selectedEdgeDst = null;
            _selectedOpKeys.Clear();
            _syncing = true;
            try
            {
                if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
            }
            finally
            {
                _syncing = false;
            }
            SearchInfo.IsVisible = false;
            OverlayPanel.IsVisible = false;
            CanvasView.ClearSelection();
            CanvasView.HighlightSearch("");
            UpdateActiveOperations();

            var next = _vm.CloneSettings();
            if (next.GroupParallel) next.GroupParallel = false;
            if (!next.ShowEdgeLabels) next.ShowEdgeLabels = true;
            if (!next.ChainHighlight) next.ChainHighlight = true;
            _vm.UpdateSettings(next);
            ApplyVmState(newData: false);
            CanvasView.Fit();
            _vm.SetStatus("Фильтры схемы сброшены" + (_vm.HiddenCount > 0 ? $"; скрытые объекты не изменялись (скрыто: {_vm.HiddenCount})." : "."));
        }
        catch (Exception ex)
        {
            Report("Не удалось сбросить фильтры схемы", ex);
        }
    }

    private void UpdateToggles()
    {
        GroupButton.Classes.Set("active", _vm.Settings.GroupParallel);
        LabelsButton.Classes.Set("active", _vm.Settings.ShowEdgeLabels);
        ChainButton.Classes.Set("active", _vm.Settings.ChainHighlight);
    }

    private void UpdateHiddenButton()
    {
        var hidden = _vm.HiddenCount;
        HiddenButton.IsVisible = hidden > 0;
        HiddenButtonText.Text = $"Показать скрытые ({hidden})";
        CanvasView.SetHiddenCount(hidden);
    }

    private void UpdateZoomLabel()
    {
        try
        {
            ZoomLabel.Text = Math.Round(CanvasView.Scale * 100, MidpointRounding.AwayFromZero).ToString("0", Ru) + "%";
        }
        catch
        {
            // индикатор масштаба не критичен
        }
    }

    // ================= поиск =================

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        try
        {
            _searchText = SearchBox.Text ?? "";
            ApplySearchHighlight();
        }
        catch (Exception ex)
        {
            Report("Не удалось выполнить поиск", ex);
        }
    }

    private void ApplySearchHighlight()
    {
        if (_graph is null)
        {
            SearchInfo.IsVisible = false;
            return;
        }
        _searchCount = CanvasView.HighlightSearch(_searchText);
        UpdateSearchInfo(_searchCount, CanvasView.CurrentMatchIndex);
    }

    private void UpdateSearchInfo(int count, int currentIndex)
    {
        if (string.IsNullOrWhiteSpace(_searchText))
        {
            SearchInfo.IsVisible = false;
            SearchInfo.Text = "";
            return;
        }
        SearchInfo.IsVisible = true;
        if (count <= 0)
        {
            SearchInfo.Text = "Ничего не найдено";
            SearchInfo.Foreground = DangerBrush;
            return;
        }
        if (currentIndex >= 0)
        {
            SearchInfo.Text = $"{currentIndex + 1} из {count}";
            SearchInfo.Foreground = AccentDarkBrush;
        }
        else
        {
            SearchInfo.Text = $"{count} {Plural(count, "совпадение", "совпадения", "совпадений")}";
            SearchInfo.Foreground = AccentDarkBrush;
        }
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SelectFirstSearchMatch();
        }
        else if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                e.Handled = true;
                ClearSearch();
            }
        }
    }

    private void SelectFirstSearchMatch()
    {
        try
        {
            if (_graph is null || string.IsNullOrWhiteSpace(_searchText)) return;
            var index = CanvasView.SelectFirstMatch();
            UpdateSearchInfo(CanvasView.SearchMatchCount, index);
            if (index < 0) _vm.SetStatus($"Объект по запросу «{_searchText.Trim()}» не найден.");
        }
        catch (Exception ex)
        {
            Report("Не удалось выбрать результат поиска", ex);
        }
    }

    private void SelectNextSearchMatch()
    {
        try
        {
            if (_graph is null || string.IsNullOrWhiteSpace(_searchText)) return;
            var index = CanvasView.SelectNextMatch();
            UpdateSearchInfo(CanvasView.SearchMatchCount, index);
            if (index < 0) _vm.SetStatus($"Объект по запросу «{_searchText.Trim()}» не найден.");
        }
        catch (Exception ex)
        {
            Report("Не удалось выбрать результат поиска", ex);
        }
    }

    private void ClearSearch()
    {
        _syncing = true;
        try
        {
            SearchBox.Text = "";
        }
        finally
        {
            _syncing = false;
        }
        _searchText = "";
        _searchCount = 0;
        if (_graph is not null) CanvasView.HighlightSearch("");
        SearchInfo.IsVisible = false;
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm.CurrentPage != AppPage.Schema) return;
        if (e.Key == Key.F3)
        {
            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                e.Handled = true;
                SelectNextSearchMatch();
            }
        }
        else if (e.Key is Key.W or Key.A or Key.S or Key.D)
        {
            // WASD — сдвиг схемы без мыши, чтобы не задеть узлы/связи и ничего не выделить случайно.
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt) ||
                e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                return;
            var focused = _topLevel?.FocusManager?.GetFocusedElement();
            if (focused is TextBox or ComboBox) return;
            const double step = 70;
            var dx = e.Key == Key.A ? step : e.Key == Key.D ? -step : 0;
            var dy = e.Key == Key.W ? step : e.Key == Key.S ? -step : 0;
            CanvasView.PanBy(dx, dy);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (OverlayPanel.IsVisible)
            {
                e.Handled = true;
                CloseOverlay();
            }
            else if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                e.Handled = true;
                ClearSearch();
            }
        }
    }

    // ================= заголовок, легенда, пустые состояния =================

    private void UpdateHeader()
    {
        if (_graph is null || _graph.Nodes.Count == 0)
        {
        SubtitleText.Text = "Объекты учёта (резервуары и установки) и потоки массы за выбранный период";
            AttentionPill.IsVisible = false;
            return;
        }

        var parts = new List<string>
        {
            $"{_graph.Nodes.Count} {Plural(_graph.Nodes.Count, "объект", "объекта", "объектов")}",
            $"{_graph.Edges.Count} {Plural(_graph.Edges.Count, "связь", "связи", "связей")}",
            $"{_graph.OperationCount} {Plural(_graph.OperationCount, "операция", "операции", "операций")}"
        };
        if (!string.IsNullOrWhiteSpace(_productFilter)) parts.Add($"продукт: {_productFilter}");
        if (_vm.HiddenCount > 0) parts.Add($"скрыто объектов: {_vm.HiddenCount}");
        SubtitleText.Text = string.Join(" · ", parts);

        // Схема — только объекты и потоки; сводок «требуют внимания/критично/разбаланс» здесь нет.
        AttentionPill.IsVisible = false;
    }

    private void UpdateLegend()
    {
        LegendPanel.Children.Clear();
        if (_graph is null || _graph.Nodes.Count == 0)
        {
            LegendStrip.IsVisible = false;
            return;
        }
        LegendStrip.IsVisible = true;

        // Продукты — по убыванию суммарной массы на схеме. В легенде по умолчанию только
        // самые крупные (иначе на большой выгрузке список продуктов занимает пол-экрана
        // и отбирает место у самой схемы). Полный список — по кнопке «Ещё N продуктов».
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in _graph.Edges)
            foreach (var kv in edge.Products)
                totals[kv.Key] = totals.TryGetValue(kv.Key, out var m) ? m + kv.Value : kv.Value;
        var allProducts = totals
            .OrderByDescending(k => k.Value)
            .ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (Name: kv.Key, Mass: kv.Value))
            .ToList();
        foreach (var product in allProducts.Take(LegendTopProducts))
        {
            var swatch = new Border
            {
                Width = 18,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = GraphPalette.ProductBrush(product.Name),
                VerticalAlignment = VerticalAlignment.Center
            };
            var item = LegendItem(swatch, product.Name, InkSoftBrush);
            ToolTip.SetTip(item, $"{product.Name} — {product.Mass.ToString("N1", Ru)} т");
            LegendPanel.Children.Add(item);
        }
        var hiddenProducts = allProducts.Count - LegendTopProducts;
        if (hiddenProducts > 0)
        {
            var more = new Button
            {
                Content = $"Ещё {hiddenProducts} {Plural(hiddenProducts, "продукт", "продукта", "продуктов")} ▾",
                Classes = { "legend-more" }
            };
            ToolTip.SetTip(more, "Открыть полный список продуктов на схеме");
            more.Flyout = new Flyout { Content = BuildProductListFlyout(allProducts) };
            LegendPanel.Children.Add(more);
        }

        var kinds = _graph.Nodes.Select(n => n.Kind).Distinct().OrderBy(k => (int)k).ToList();
        if (kinds.Count > 0) LegendPanel.Children.Add(LegendSeparator());
        if (kinds.Count > 0) LegendPanel.Children.Add(LegendItem(null, "тип объекта:", MutedBrush));
        foreach (var kind in kinds)
        {
            var chip = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(5),
                Background = GraphPalette.KindSoftBrush(kind),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = kind.Letter(),
                    FontFamily = UiFont,
                    FontSize = 9,
                    FontWeight = FontWeight.Bold,
                    Foreground = GraphPalette.KindBrush(kind),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            LegendPanel.Children.Add(LegendItem(chip, kind.Label(), InkSoftBrush));
        }

        LegendPanel.Children.Add(LegendSeparator());
        LegendPanel.Children.Add(LegendItem(null, "толщина линии — масса", MutedBrush));
        if (_graph.Edges.Any(e => e.IsBack)) LegendPanel.Children.Add(LegendItem(DashSample(), "возвратный поток", MutedBrush));
    }

    /// <summary>Содержимое выпадающего списка «Ещё N продуктов»: все продукты с цветом и суммарной массой.</summary>
    private static Control BuildProductListFlyout(IReadOnlyList<(string Name, double Mass)> products)
    {
        var list = new StackPanel { Spacing = 1 };
        foreach (var product in products)
        {
            var swatch = new Border
            {
                Width = 18,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = GraphPalette.ProductBrush(product.Name),
                VerticalAlignment = VerticalAlignment.Center
            };
            var name = new TextBlock
            {
                Text = product.Name,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = InkBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320,
                VerticalAlignment = VerticalAlignment.Center
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 3, 0, 3)
            };
            row.Children.Add(swatch);
            row.Children.Add(name);
            ToolTip.SetTip(row, $"{product.Name} — {product.Mass.ToString("N1", Ru)} т");
            list.Children.Add(row);
        }

        var body = new StackPanel { Spacing = 0 };
        body.Children.Add(new TextBlock
        {
            Text = $"Продукты на схеме · {products.Count}",
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = MutedBrush,
            Margin = new Thickness(0, 0, 0, 6)
        });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 300,
            Content = list
        });
        return new Border
        {
            Width = 380,
            Padding = new Thickness(12, 10, 12, 10),
            Background = WhiteBrush,
            BorderBrush = CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = body
        };
    }

    private static Control LegendItem(Control? swatch, string text, IBrush foreground)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 14, 1)
        };
        if (swatch is not null) panel.Children.Add(swatch);
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private static Control LegendSeparator() => new Border
    {
        Width = 1,
        Height = 14,
        Background = CardStroke,
        Margin = new Thickness(0, 0, 14, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Control DotSample(Color color) => new Border
    {
        Width = 8,
        Height = 8,
        CornerRadius = new CornerRadius(4),
        Background = new ImmutableSolidColorBrush(color),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Control DashSample()
    {
        try
        {
            return new Line
            {
                StartPoint = new Point(0, 4),
                EndPoint = new Point(18, 4),
                Stroke = new ImmutableSolidColorBrush(GraphPalette.Muted),
                StrokeThickness = 1.8,
                StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 2.4, 2.0 },
                Width = 18,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        catch
        {
            return new TextBlock { Text = "┄", FontSize = 13, Foreground = MutedBrush, VerticalAlignment = VerticalAlignment.Center };
        }
    }

    private void UpdateEmptyState()
    {
        var empty = _graph is null || _graph.Nodes.Count == 0;
        ZoomPanel.IsVisible = !empty;
        if (!empty)
        {
            EmptyPanel.IsVisible = false;
            return;
        }

        EmptyPanel.IsVisible = true;
        var noData = _vm.IsEmpty || _vm.Operations.Count == 0;
        if (noData)
        {
            EmptyTitle.Text = "Схема потоков появится после загрузки операций";
        EmptyText.Text = "Загрузите операции за выбранный период из базы, откройте Excel/CSV или включите демо-набор — объекты и связи построятся автоматически.";
            EmptyLoadActions.IsVisible = true;
            EmptyFilterActions.IsVisible = false;
            return;
        }

        EmptyTitle.Text = "По текущему фильтру объектов нет";
        var reasons = new List<string>();
        if (!string.IsNullOrWhiteSpace(_productFilter)) reasons.Add($"продукт «{_productFilter}»");
        if (_vm.HiddenCount > 0) reasons.Add($"скрыто объектов: {_vm.HiddenCount}");
        EmptyText.Text = reasons.Count > 0
            ? "На схеме ничего не осталось: " + string.Join(" · ", reasons) + ". Сбросьте фильтр или верните скрытые объекты."
            : "Для выбранных условий не осталось операций. Сбросьте фильтры.";
        EmptyLoadActions.IsVisible = false;
        EmptyFilterActions.IsVisible = true;
        var canReset = !string.IsNullOrWhiteSpace(_productFilter) || !string.IsNullOrWhiteSpace(_searchText);
        EmptyResetButton.IsVisible = canReset || _vm.HiddenCount == 0;
        EmptyShowHiddenButton.IsVisible = _vm.HiddenCount > 0;
        EmptyShowHiddenButton.Content = _vm.HiddenCount > 0 ? $"Показать скрытые ({_vm.HiddenCount})" : "Показать скрытые";
    }

    private async void EmptyDemo_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.LoadDemoAsync();
            if (_vm.CurrentPage != AppPage.Schema) _vm.Navigate(AppPage.Schema);
        }
        catch (Exception ex)
        {
            Report("Не удалось загрузить демо-набор", ex);
        }
    }

    private async void EmptyDb_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.LoadFromDatabaseAsync();
            if (_vm.CurrentPage != AppPage.Schema) _vm.Navigate(AppPage.Schema);
        }
        catch (Exception ex)
        {
            Report("Не удалось загрузить операции из базы", ex);
        }
    }

    private async void EmptyFile_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await Dialogs.PickOperationsFileAsync(TopLevel.GetTopLevel(this));
            if (path is null) return;
            await _vm.LoadFileAsync(path);
            if (_vm.CurrentPage != AppPage.Schema) _vm.Navigate(AppPage.Schema);
        }
        catch (Exception ex)
        {
            Report("Не удалось открыть файл", ex);
        }
    }

    private void EmptyReset_Click(object? sender, RoutedEventArgs e) => ResetFiltersAndModes();

    // ================= overlay выбранного объекта/связи =================

    private void OverlayClose_Click(object? sender, RoutedEventArgs e) => CloseOverlay();

    private void CloseOverlay()
    {
        _selectedNodeName = null;
        _selectedEdgeSrc = null;
        _selectedEdgeDst = null;
        _selectedOpKeys.Clear();
        OverlayPanel.IsVisible = false;
        CanvasView.ClearSelection();
        UpdateActiveOperations();
    }

    private void ShowNodeOverlay(FlowNode node)
    {
        OverlayPanel.IsVisible = true;
        var kindColor = GraphPalette.KindBrush(node.Kind);
        var kindSoft = GraphPalette.KindSoftBrush(node.Kind);
        OverlayStripe.Background = kindColor;
        OverlayIcon.Background = kindSoft;
        OverlayIconText.Text = node.Kind.Letter();
        OverlayIconText.Foreground = kindColor;
        // «Объект» — общее слово для любого узла (резервуар, установка, линия).
        // В шапке карточки явно пишем тип объекта, чтобы не путать его с «объектом вообще».
        OverlayEyebrow.Text = "ТИП ОБЪЕКТА: " + node.Kind.Label().ToUpperInvariant();
        OverlayTitle.Text = node.Name;
        var role = node.IsSource ? "источник потока"
            : node.IsSink ? "приёмник потока"
            : node.In.Count > 0 && node.Out.Count > 0 ? "транзитный узел"
            : "узел схемы";
        OverlaySubtitle.Text = $"{role} · операций: {node.Operations.Count}";

        BuildStats(
            ("приход", TonsShort(node.InMass), null),
            ("расход", TonsShort(node.OutMass), null),
            ("операций", node.Operations.Count.ToString(Ru), null));

        OverlayChips.Children.Clear();
        OverlayChips.IsVisible = false;

        OverlayOpsHeader.Text = "ОПЕРАЦИИ ОБЪЕКТА" + (node.Operations.Count > 0 ? " · " + node.Operations.Count : "");
        OverlayOpsHint.Text = "клик — разбор · Ctrl+клик — несколько";
        BuildOperationsPanel(node.Operations);
    }

    private void ShowEdgeOverlay(FlowEdge edge)
    {
        OverlayPanel.IsVisible = true;
        var productBrush = GraphPalette.ProductBrush(edge.MainProduct);
        OverlayStripe.Background = productBrush;
        OverlayIcon.Background = productBrush;
        OverlayIconText.Text = "→";
        OverlayIconText.Foreground = WhiteBrush;
        OverlayEyebrow.Text = edge.IsBack ? "СВЯЗЬ · ВОЗВРАТНЫЙ ПОТОК" : "СВЯЗЬ · ПОТОК";
        OverlayTitle.Text = $"{edge.Src.Name} → {edge.Dst.Name}";
        OverlaySubtitle.Text = (edge.IsBack ? "Обратная связь (цикл), пунктир" : "Направление потока: источник → приёмник")
                               + (edge.Count > 1 ? $" · параллельных операций: {edge.Count}" : "");

        BuildStats(
            ("масса", TonsShort(edge.Mass), edge.Count > 1 ? $"средняя {TonsShort(edge.Mass / edge.Count)}" : "за операцию"),
            ("операций", edge.Count.ToString(Ru), null));

        OverlayChips.Children.Clear();
        foreach (var kv in edge.Products.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            AddProductChip(kv.Key, TonsShort(kv.Value));
        OverlayChips.IsVisible = OverlayChips.Children.Count > 0;

        OverlayOpsHeader.Text = "ОПЕРАЦИИ СВЯЗИ" + (edge.Ops.Count > 0 ? " · " + edge.Ops.Count : "");
        OverlayOpsHint.Text = "клик — разбор · Ctrl+клик — несколько";
        BuildOperationsPanel(edge.Ops);
    }

    private void BuildStats(params (string Label, string Value, string? Sub)[] items)
    {
        OverlayStats.Children.Clear();
        for (var i = 0; i < items.Length && i < 3; i++)
        {
            var item = items[i];
            var panel = new StackPanel { Spacing = 0 };
            panel.Children.Add(new TextBlock
            {
                Text = item.Label.ToUpperInvariant(),
                FontFamily = UiFont,
                FontSize = 9.2,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = 0.5,
                Foreground = MutedBrush
            });
            panel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(item.Value) ? "—" : item.Value,
                FontFamily = NumFont,
                FontSize = 15.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = InkBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            });
            if (!string.IsNullOrEmpty(item.Sub))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = item.Sub,
                    FontFamily = UiFont,
                    FontSize = 9.8,
                    Foreground = MutedBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            Grid.SetColumn(panel, i);
            panel.Margin = i < 2 ? new Thickness(0, 0, 8, 0) : new Thickness(0);
            OverlayStats.Children.Add(panel);
        }
    }

    private void AddProductChip(string product, string? massText = null)
    {
        var color = GraphPalette.ProductColor(product);
        var text = string.IsNullOrEmpty(massText) ? product : $"{product} · {massText}";
        var chip = new Border
        {
            Background = GraphPalette.ProductSoftBrush(product),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 3, 8, 3),
            Margin = new Thickness(0, 0, 5, 4),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new Border
                    {
                        Width = 7,
                        Height = 7,
                        CornerRadius = new CornerRadius(3.5),
                        Background = new ImmutableSolidColorBrush(color),
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = text,
                        FontFamily = UiFont,
                        FontSize = 10.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = new ImmutableSolidColorBrush(Color.Parse("#2B3B4A")),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        OverlayChips.Children.Add(chip);
    }

    private void AddStatusChips(int critical, int warning, int manual, int open)
    {
        if (critical > 0) AddStatusChip($"критично: {critical}", GraphPalette.Danger, GraphPalette.DangerSoft);
        if (warning > 0) AddStatusChip($"разбаланс: {warning}", GraphPalette.Warning, GraphPalette.WarningSoft);
        if (manual > 0) AddStatusChip($"ручной ввод: {manual}", GraphPalette.Info, GraphPalette.InfoSoft);
        if (open > 0) AddStatusChip($"не закрыто: {open}", GraphPalette.Info, GraphPalette.InfoSoft);
    }

    private void AddStatusChip(string text, Color foreground, Color background)
    {
        OverlayChips.Children.Add(new Border
        {
            Background = new ImmutableSolidColorBrush(background),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 5, 4),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new ImmutableSolidColorBrush(foreground)
            }
        });
    }

    private void BuildOperationsPanel(IReadOnlyList<Operation> operations)
    {
        OverlayOpsPanel.Children.Clear();
        var shown = 0;
        foreach (var op in operations)
        {
            if (shown >= MaxOverlayOps) break;
            if (!_rowsByKey.TryGetValue(op.Key, out var row)) continue;
            OverlayOpsPanel.Children.Add(BuildOperationRow(row));
            shown++;
        }
        if (shown == 0)
        {
            OverlayOpsPanel.Children.Add(new TextBlock
            {
                Text = "В текущем фильтре у этого элемента нет операций.",
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = MutedBrush,
                Margin = new Thickness(7, 4, 7, 6),
                TextWrapping = TextWrapping.Wrap
            });
        }
        if (operations.Count > shown)
        {
            OverlayMore.IsVisible = true;
            OverlayMoreText.Text = $"Показаны первые {shown} из {operations.Count} операций. Сузьте фильтр продукта или выберите объект/связь с меньшим числом операций.";
        }
        else
        {
            OverlayMore.IsVisible = false;
        }
    }

    private Button BuildOperationRow(OperationRow row)
    {
        var btn = new Button { Classes = { "op-row" } };
        if (IsOperationRowSelected(row)) btn.Classes.Add("selected");
        // Модификатор Ctrl нужен в момент нажатия: в Click он уже не приходит.
        btn.PointerPressed += (_, e) =>
        {
            _ctrlOnLastOpRowPress = e.GetCurrentPoint(btn).Properties.IsLeftButtonPressed &&
                                    e.KeyModifiers.HasFlag(KeyModifiers.Control);
        };
        // Выбор откладываем до завершения клика: обработчик перестраивает список overlay
        // и открывает инспектор, нельзя менять визуальное дерево внутри события кнопки.
        btn.Click += (_, _) =>
        {
            var ctrl = _ctrlOnLastOpRowPress;
            _ctrlOnLastOpRowPress = false;
            Dispatcher.UIThread.Post(() => SelectOperationRow(row, ctrl));
        };

        var markName = row.IsMarked ? Palette.Marks[Math.Clamp(row.Mark, 0, Palette.MarkCount - 1)].Name : "";
        ToolTip.SetTip(btn,
            $"{row.RouteText}\n{row.StartFullText} — {row.EndFullText} · {row.ProductText}\nМассы: {row.MassPairText}" +
            (row.IsMarked ? $"\nОтметка: {markName}" : ""));

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("4,*,Auto") };

        // Цветная полоса продукта.
        var bar = new Border
        {
            Width = 3.5,
            CornerRadius = new CornerRadius(2),
            Background = GraphPalette.ProductBrush(FlowGraph.ProductOf(row.Operation)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 3, 0, 3)
        };
        Grid.SetColumn(bar, 0);
        root.Children.Add(bar);

        var content = new StackPanel { Spacing = 2, Margin = new Thickness(9, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var top = new WrapPanel { Orientation = Orientation.Horizontal };

        top.Children.Add(new TextBlock
        {
            Text = TimeRangeText(row),
            FontFamily = MonoFont,
            FontSize = 10.5,
            Foreground = InkSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });

        if (row.IsMarked)
        {
            var dot = new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(4.5),
                Background = GraphPalette.MarkDotBrush(row.Mark),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            ToolTip.SetTip(dot, "Отметка: " + markName);
            top.Children.Add(dot);
        }

        content.Children.Add(top);
        content.Children.Add(new TextBlock
        {
            Text = row.RouteText,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = InkSoftBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 15
        });
        Grid.SetColumn(content, 1);
        root.Children.Add(content);

        var mass = new TextBlock
        {
            Text = MassText(row),
            FontFamily = NumFont,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = InkBrush,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(1, 1, 1, 0)
        };
        Grid.SetColumn(mass, 2);
        root.Children.Add(mass);

        btn.Content = root;
        return btn;
    }

    // ================= форматирование =================

    private static string TimeRangeText(OperationRow row)
    {
        var op = row.Operation;
        if (op.Start <= DateTime.MinValue) return "—";
        if (op.End is not { } end) return op.Start.ToString("HH:mm", Ru) + "–…";
        if (end.Date == op.Start.Date)
            return op.Start.ToString("HH:mm", Ru) + "–" + end.ToString("HH:mm", Ru);
        return op.Start.ToString("dd.MM HH:mm", Ru) + "–" + end.ToString("dd.MM HH:mm", Ru);
    }

    private static string MassText(OperationRow row)
    {
        var s = row.Operation.SourceMass;
        var r = row.Operation.ReceiverMass;
        if (s.HasValue && r.HasValue)
        {
            if (Math.Abs(s.Value - r.Value) < 0.0005) return TonsShort(s.Value);
            return TonsShort(s.Value) + " / " + TonsShort(r.Value);
        }
        if (s.HasValue) return TonsShort(s.Value);
        if (r.HasValue) return TonsShort(r.Value);
        return "—";
    }

    private static string TonsShort(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) value = 0;
        if (value >= 10000) return Num.Short(value / 1000, "0.##") + " тыс. т";
        return Num.Short(value, "0.##") + " т";
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var n10 = n % 10;
        var n100 = n % 100;
        if (n10 == 1 && n100 != 11) return one;
        if (n10 >= 2 && n10 <= 4 && (n100 < 12 || n100 > 14)) return few;
        return many;
    }

    private void Report(string title, Exception ex)
    {
        try
        {
            AppLog.Error(title, ex);
            _vm.SetStatus(title + ": " + ex.GetBaseException().Message);
        }
        catch
        {
            // страница не должна падать из-за отчёта об ошибке
        }
    }
}
