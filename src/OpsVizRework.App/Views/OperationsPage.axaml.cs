using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Models;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

/// <summary>
/// «Операции смены»: полная таблица операций периода с поиском, фильтрами по статусу
/// и продукту, сортировкой, цветными отметками, копированием (TSV/ячейка/строка),
/// экспортом CSV и батч-действиями по отмеченным (тренд, DataLink CSV, аудит).
/// </summary>
public partial class OperationsPage : UserControl
{
    private enum StatusKind { Info, Success, Warning, Error }

    private const string HintText = "Ctrl+C — копировать выделенные строки в Excel (TSV) · правый клик по строке — меню";

    private readonly MainViewModel _vm;
    private readonly OperationsViewModel _ovm;
    private readonly DispatcherTimer _searchTimer;

    private bool _suppressSearch;
    private bool _syncingGrid;
    private bool _syncingFromGrid;
    private bool _syncingProductChoice;

    private OperationRow? _contextRow;
    private string? _contextColumnKey;
    private ContextMenu? _contextMenu;
    private MenuItem? _contextMarkMenu;
    private MenuItem? _contextUnmarkItem;
    private MenuItem? _contextCopyCellItem;

    private static readonly IBrush SelectedRowBrush = new SolidColorBrush(Palette.AccentSoft);
    private static readonly IBrush CriticalRowBrush = new SolidColorBrush(Color.Parse("#FFF5F4"));
    private static readonly IBrush WarningRowBrush = new SolidColorBrush(Color.Parse("#FFF9EE"));
    private static readonly IBrush SuccessBrush = new SolidColorBrush(Palette.Success);
    private static readonly IBrush WarningBrush = new SolidColorBrush(Palette.Warning);
    private static readonly IBrush DangerBrush = new SolidColorBrush(Palette.Danger);
    private static readonly IBrush MutedBrush = new SolidColorBrush(Palette.Muted);
    private static readonly IBrush InkSoftBrush = new SolidColorBrush(Palette.InkSoft);
    private static readonly IBrush SoftDanger = new SolidColorBrush(Palette.DangerSoft);
    private static readonly IBrush SoftSuccess = new SolidColorBrush(Palette.SuccessSoft);
    private static readonly IBrush SoftMuted = new SolidColorBrush(Palette.SurfaceMuted);

    private static readonly string[] TsvHeaders =
    {
        "Название источника", "Название приёмника", "Время начала", "Время конца",
        "Продукт по источнику", "Продукт по приёмнику", "Источник", "Приемник",
        "UID операции", "Тег источника", "Тег приемника",
        "Ручной ввод массы (ист.)", "Ручной ввод массы (пр.)", "Массы по сменам"
    };

    public OperationsPage(MainViewModel vm)
    {
        _vm = vm;
        _ovm = new OperationsViewModel(vm);
        InitializeComponent();
        DataContext = _ovm;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            FlushSearch();
        };

        OpsGrid.LoadingRow += OnGridLoadingRow;
        OpsGrid.SelectionChanged += OnGridSelectionChanged;
        OpsGrid.KeyDown += OnGridKeyDown;
        OpsGrid.AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _contextMenu = BuildContextMenu();
        OpsGrid.ContextMenu = _contextMenu;

        _ovm.StateChanged += OnStateChanged;
        _vm.SelectionChanged += OnVmSelectionChanged;
        _vm.PageChanged += OnPageChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;

        UpdateUi();
    }

    /// <summary>Фокус в поле поиска (Ctrl+F с главного окна).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ------------------------------------------------------------------ состояние UI

    private void OnStateChanged()
    {
        UpdateUi();
        RestoreGridSelection(scroll: false);
        if (_vm.CurrentPage == AppPage.Operations) UpdateGlobalStatus();
    }

    /// <summary>Краткая сводка в глобальной статус-строке, чтобы после перехода со страницы трендов не оставался чужой текст.</summary>
    private void UpdateGlobalStatus()
    {
        if (_vm.IsEmpty)
        {
        _vm.SetStatus("Операции периода: данные ещё не загружены — загрузите операции из базы, откройте файл или демо-набор.");
            return;
        }
        if (_ovm.TotalCount == 0)
        {
        _vm.SetStatus($"Операции периода: за выбранный период {_vm.PeriodText} операций нет.");
            return;
        }
        var attention = _ovm.CountAttention;
        var text = _ovm.ShownCount == _ovm.TotalCount
            ? $"Операции периода: показано {_ovm.TotalCount}, отмечено {_ovm.MarkedCount}, требуют внимания {attention}."
            : $"Операции периода: показано {_ovm.ShownCount} из {_ovm.TotalCount}, отмечено {_ovm.MarkedCount}, требуют внимания {attention}.";
        _vm.SetStatus(text);
    }

    private void OnVmSelectionChanged()
    {
        if (_syncingFromGrid) return;
        if (_vm.CurrentPage != AppPage.Operations) return;
        RestoreGridSelection(scroll: true);
    }

    private void OnPageChanged()
    {
        if (_vm.CurrentPage != AppPage.Operations) return;
        // Даём MainWindow вставить страницу в дерево, затем восстанавливаем выделение и прокручиваем к нему.
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm.CurrentPage != AppPage.Operations) return;
            UpdateUi();
            RestoreGridSelection(scroll: true);
            UpdateRealizedRowVisuals();
            UpdateGlobalStatus();
        }, DispatcherPriority.Background);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsBusy)) UpdateBusyState();
    }

    private void UpdateBusyState()
    {
        var enabled = !_vm.IsBusy;
        EmptyFromDbButton.IsEnabled = enabled;
        EmptyOpenFileButton.IsEnabled = enabled;
        EmptyDemoButton.IsEnabled = enabled;
    }

    private void UpdateUi()
    {
        var total = _ovm.TotalCount;
        var shown = _ovm.ShownCount;
        var hasPeriodOps = total > 0;

        CounterBadge.Text = $"{shown} из {total}";
        CounterBadgeBox.IsVisible = hasPeriodOps;
        FiltersRow.IsVisible = hasPeriodOps;
        SearchPanel.IsVisible = hasPeriodOps;

        // Чипы статусов и их счётчики (под текущим поиском/продуктом).
        ChipAllCount.Text = _ovm.CountAll.ToString();
        ChipAttentionCount.Text = _ovm.CountAttention.ToString();
        ChipZeroCount.Text = _ovm.CountZeroMissing.ToString();
        ChipImbalanceCount.Text = _ovm.CountImbalance.ToString();
        ChipManualCount.Text = _ovm.CountManual.ToString();
        ChipOpenCount.Text = _ovm.CountOpen.ToString();
        ChipMarkedCount.Text = _ovm.CountMarked.ToString();

        var status = _ovm.Status;
        ChipAll.Classes.Set("active", status == OperationsStatusFilter.All);
        ChipAttention.Classes.Set("active", status == OperationsStatusFilter.Attention);
        ChipZero.Classes.Set("active", status == OperationsStatusFilter.ZeroMissing);
        ChipImbalance.Classes.Set("active", status == OperationsStatusFilter.Imbalance);
        ChipManual.Classes.Set("active", status == OperationsStatusFilter.Manual);
        ChipOpen.Classes.Set("active", status == OperationsStatusFilter.Open);
        ChipMarked.Classes.Set("active", status == OperationsStatusFilter.Marked);
        SetEnabled(ResetFiltersButton, _ovm.HasActiveFilters);

        // Шапка таблицы.
        TableSummaryText.Text = $"{shown} из {total} · отмечено {_ovm.MarkedCount}";
        var hasMarked = _ovm.MarkedCount > 0;
        SetEnabled(TrendMarkedButton, hasMarked);
        SetEnabled(DataLinkButton, hasMarked);
        SetEnabled(AuditButton, hasMarked);
        SetEnabled(ClearMarksButton, _ovm.AnyMarks);
        SetEnabled(CopyButton, shown > 0);
        SetEnabled(ExportCsvButton, shown > 0);

        // Таблица или пустое состояние.
        var hasRows = shown > 0 && hasPeriodOps;
        OpsGrid.IsVisible = hasRows;
        EmptyPanel.IsVisible = !hasRows;
        TableToolbar.IsVisible = hasRows;
        TableFooter.IsVisible = hasRows;
        EmptyActions.IsVisible = false;
        if (!hasRows) RenderEmptyState();
        UpdateBusyState();
        SyncProductChoice();
    }

    /// <summary>
    /// После загрузки/смены данных ComboBox продуктов может остаться без выбранного
    /// элемента (коллекция ProductChoices пересобирается): принудительно показываем
    /// текущий выбор из VM, чтобы фильтр не выглядел пустым.
    /// </summary>
    private void SyncProductChoice()
    {
        if (_syncingProductChoice) return;
        _syncingProductChoice = true;
        try
        {
            var target = _ovm.SelectedProduct;
            var index = -1;
            for (var i = 0; i < _ovm.ProductChoices.Count; i++)
            {
                if (string.Equals(_ovm.ProductChoices[i], target, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }
            if (index >= 0 && ProductCombo.SelectedIndex != index) ProductCombo.SelectedIndex = index;
        }
        finally
        {
            _syncingProductChoice = false;
        }
    }

    private static void SetEnabled(Button button, bool enabled)
    {
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1.0 : 0.48;
    }

    private void RenderEmptyState()
    {
        if (_vm.IsEmpty)
        {
            SetEmpty(false, "IconList", "Операции ещё не загружены",
                "Загрузите операции из I-OMS, откройте выгрузку Excel/CSV или посмотрите демо-набор — здесь появится таблица операций с поиском, отметками и экспортом.");
            EmptyResetButton.IsVisible = false;
            EmptyFromDbButton.IsVisible = true;
            EmptyOpenFileButton.IsVisible = true;
            EmptyDemoButton.IsVisible = true;
            EmptyActions.IsVisible = true;
            return;
        }

        if (_ovm.TotalCount == 0)
        {
            SetEmpty(false, "IconCalendar", "В выбранном периоде операций нет",
                $"За период {_vm.PeriodText} операций не найдено. Измените период в верхней панели или загрузите данные за другой период.");
            return;
        }

        // В периоде операции есть, но фильтры ничего не оставили.
        if (_ovm.CountAll == 0)
        {
            var bits = new List<string>();
            if (!string.IsNullOrWhiteSpace(_ovm.Search)) bits.Add($"запрос «{_ovm.Search}»");
            if (!string.Equals(_ovm.SelectedProduct, OperationsViewModel.AllProducts, StringComparison.Ordinal)) bits.Add($"продукт «{_ovm.SelectedProduct}»");
            var scope = bits.Count > 0 ? $"По {string.Join(" и ", bits)}" : "По текущему запросу";
            SetEmpty(false, "IconSearch", "Ничего не найдено",
                $"{scope} операций не найдено. Измените запрос или сбросьте фильтры — всего за период {_ovm.TotalCount} операций.");
            EmptyResetButton.IsVisible = true;
            EmptyActions.IsVisible = true;
            return;
        }

        if (_ovm.Status == OperationsStatusFilter.Attention)
        {
            var notes = new List<string>();
            if (_ovm.CountManual > 0) notes.Add($"ручной ввод — {_ovm.CountManual}");
            if (_ovm.CountOpen > 0) notes.Add($"не закрыты — {_ovm.CountOpen}");
            var tail = notes.Count > 0 ? $" Есть заметки: {string.Join(", ", notes)}." : "";
            SetEmpty(true, "IconCheckCircle", "Явных проблем нет",
                $"Среди найденных операций нет нулевых или отсутствующих масс и разбаланса выше допуска {Core.Formatting.Num.Short(_vm.ThresholdPct)}%.{tail}");
            EmptyResetButton.IsVisible = true;
            EmptyActions.IsVisible = true;
            return;
        }

        if (_ovm.Status == OperationsStatusFilter.Marked)
        {
            SetEmpty(false, "IconEye", "Отмеченных операций нет",
                "Отметьте операции цветом в первом столбце таблицы — они появятся здесь и попадут в тренд, DataLink и аудит по отмеченным.");
            EmptyResetButton.IsVisible = true;
            EmptyActions.IsVisible = true;
            return;
        }

        var threshold = Core.Formatting.Num.Short(_vm.ThresholdPct);
        var (title, text) = _ovm.Status switch
        {
            OperationsStatusFilter.ZeroMissing => ("Нулей и операций без массы нет", "Среди найденных операций у всех заполнены обе массы, и ни одна из них не равна нулю."),
            OperationsStatusFilter.Imbalance => ("Разбаланса выше допуска нет", $"Расхождение масс по найденным операциям — в пределах допуска {threshold}%."),
            OperationsStatusFilter.Manual => ("Операций с ручным вводом нет", "Среди найденных операций массы не задавались вручную — используются только приборные значения."),
            OperationsStatusFilter.Open => ("Незакрытых операций нет", "У всех найденных операций заполнено время окончания."),
            _ => ("В выборке нет операций", "Измените фильтры или сбросьте их, чтобы увидеть все операции периода.")
        };
        SetEmpty(true, "IconCheckCircle", title, text);
        EmptyResetButton.IsVisible = true;
        EmptyActions.IsVisible = true;
    }

    private void SetEmpty(bool successTone, string iconKey, string title, string text)
    {
        EmptyIconTile.Background = successTone ? SoftSuccess : SoftMuted;
        EmptyIcon.Foreground = successTone ? SuccessBrush : MutedBrush;
        EmptyIcon.Data = Icon(iconKey);
        EmptyTitle.Text = title;
        EmptyText.Text = text;
        EmptyResetButton.IsVisible = false;
        EmptyFromDbButton.IsVisible = false;
        EmptyOpenFileButton.IsVisible = false;
        EmptyDemoButton.IsVisible = false;
    }

    /// <summary>Иконка из App-ресурсов (страница может ещё не быть в дереве при первом рендере).</summary>
    private static Geometry Icon(string key) =>
        Application.Current is { } app && app.TryFindResource(key, out var value) && value is Geometry geometry
            ? geometry
            : new StreamGeometry();

    // ------------------------------------------------------------------ выделение и строки DataGrid

    private void RestoreGridSelection(bool scroll)
    {
        if (_syncingGrid) return;
        var selected = _vm.SelectedRow;
        _syncingGrid = true;
        try
        {
            if (selected is not null && _ovm.View.Contains(selected))
            {
                if (!OpsGrid.SelectedItems.Contains(selected))
                {
                    OpsGrid.SelectedItems.Clear();
                    OpsGrid.SelectedItems.Add(selected);
                }
                OpsGrid.SelectedItem = selected;
                if (scroll) OpsGrid.ScrollIntoView(selected, null);
            }
            else if (OpsGrid.SelectedItems.Count > 0)
            {
                OpsGrid.SelectedItems.Clear();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("OperationsPage restore selection", ex);
        }
        finally
        {
            _syncingGrid = false;
        }
        UpdateRealizedRowVisuals();
    }

    private void SetVmSelectionFromGrid(OperationRow row)
    {
        _syncingFromGrid = true;
        try
        {
            _vm.SelectOperation(row);
        }
        finally
        {
            _syncingFromGrid = false;
        }
        UpdateRealizedRowVisuals();
    }

    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingGrid) return;
        if (OpsGrid.SelectedItems.Count == 1 && OpsGrid.SelectedItems[0] is OperationRow row && !ReferenceEquals(row, _vm.SelectedRow))
        {
            _syncingFromGrid = true;
            try
            {
                _vm.SelectOperation(row);
            }
            finally
            {
                _syncingFromGrid = false;
            }
        }
        UpdateRealizedRowVisuals();
    }

    private void OnGridLoadingRow(object? sender, DataGridRowEventArgs e) => ApplyRowVisual(e.Row);

    private void ApplyRowVisual(DataGridRow row)
    {
        if (row.DataContext is not OperationRow item)
        {
            row.ClearValue(DataGridRow.BackgroundProperty);
            return;
        }
        // Простая таблица: без цветных подложек по важности — только выделенная строка.
        IBrush? brush = OpsGrid.SelectedItems.Contains(item) ? SelectedRowBrush : null;
        if (brush is null) row.ClearValue(DataGridRow.BackgroundProperty);
        else row.Background = brush;
    }

    private void UpdateRealizedRowVisuals()
    {
        foreach (var row in OpsGrid.GetVisualDescendants().OfType<DataGridRow>()) ApplyRowVisual(row);
    }

    // ------------------------------------------------------------------ поиск

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        SearchClearButton.IsVisible = !string.IsNullOrEmpty(SearchBox.Text);
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void SearchBox_GotFocus(object? sender, GotFocusEventArgs e) => SearchBorder.Classes.Set("focused", true);

    private void SearchBox_LostFocus(object? sender, RoutedEventArgs e) => SearchBorder.Classes.Set("focused", false);

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _searchTimer.Stop();
            FlushSearch();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(SearchBox.Text)) ClearSearch();
            else OpsGrid.Focus();
        }
    }

    private void SearchClear_Click(object? sender, RoutedEventArgs e) => ClearSearch();

    private void FlushSearch()
    {
        if (_suppressSearch) return;
        var text = SearchBox.Text ?? "";
        SearchClearButton.IsVisible = text.Length > 0;
        if (!string.Equals(text.Trim(), _ovm.Search, StringComparison.Ordinal))
        {
            ResetPageStatus();
            _ovm.SetSearch(text);
        }
    }

    private void ClearSearch()
    {
        _searchTimer.Stop();
        _suppressSearch = true;
        SearchBox.Text = "";
        _suppressSearch = false;
        SearchClearButton.IsVisible = false;
        ResetPageStatus();
        _ovm.SetSearch("");
        SearchBox.Focus();
    }

    private void ResetAll()
    {
        _searchTimer.Stop();
        _suppressSearch = true;
        SearchBox.Text = "";
        _suppressSearch = false;
        SearchClearButton.IsVisible = false;
        SearchBorder.Classes.Set("focused", SearchBox.IsFocused);
        ResetPageStatus();
        _ovm.ResetFilters();
    }

    private void Chip_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<OperationsStatusFilter>(tag, out var filter)) return;
        _searchTimer.Stop();
        FlushSearch();
        ResetPageStatus();
        _ovm.SetStatus(filter);
        ScrollGridToTop();
    }

    private void ResetFilters_Click(object? sender, RoutedEventArgs e) => ResetAll();

    private void EmptyReset_Click(object? sender, RoutedEventArgs e) => ResetAll();

    private void ScrollGridToTop()
    {
        try
        {
            var scroll = OpsGrid.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll is not null) scroll.Offset = new Vector(0, 0);
        }
        catch
        {
            // прокрутка — не критично
        }
    }

    // ------------------------------------------------------------------ отметки

    private void MarkButton_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: OperationRow row }) return;
        _vm.CycleMark(row);
        if (row.IsMarked && row.Mark >= 0 && row.Mark < Palette.MarkCount)
            SetPageStatus($"Отметка «{Palette.Marks[row.Mark].Name}»: {row.RouteText}", StatusKind.Info);
        else
            SetPageStatus($"Отметка снята: {row.RouteText}", StatusKind.Info);
    }

    private void ClearMarks_Click(object? sender, RoutedEventArgs e)
    {
        _vm.ClearMarks();
        SetPageStatus("Все цветные отметки сняты.", StatusKind.Info);
        _vm.SetStatus("Отметки сняты.");
    }

    // ------------------------------------------------------------------ клавиатура и правый клик

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = CopySelectedAsync();
        }
        else if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            OpsGrid.SelectAll();
            UpdateRealizedRowVisuals();
            var count = OpsGrid.SelectedItems.Count;
            if (count > 0) SetPageStatus($"Выделено строк: {count}. Ctrl+C — копировать в Excel (TSV с заголовками).", StatusKind.Info);
        }
    }

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(OpsGrid).Properties;
        var row = RowUnderPointer(e);
        if (props.IsRightButtonPressed)
        {
            if (row?.DataContext is OperationRow r)
            {
                _contextRow = r;
                _contextColumnKey = ColumnKeyUnderPointer(e);
                // Правый клик по невыделенной строке — выделяем только её (как в Excel).
                _syncingGrid = true;
                try
                {
                    if (!OpsGrid.SelectedItems.Contains(r))
                    {
                        OpsGrid.SelectedItems.Clear();
                        OpsGrid.SelectedItems.Add(r);
                        OpsGrid.SelectedItem = r;
                    }
                }
                finally
                {
                    _syncingGrid = false;
                }
                SetVmSelectionFromGrid(r);
            }
            else
            {
                _contextRow = null;
                _contextColumnKey = null;
            }
            return;
        }

        if (props.IsLeftButtonPressed && row?.DataContext is OperationRow leftRow)
        {
            // Синхронизируем инспектор сразу; DataGrid сам обновит выделение (в т.ч. Ctrl/Shift).
            SetVmSelectionFromGrid(leftRow);
        }
    }

    private static DataGridRow? RowUnderPointer(PointerPressedEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault();

    private static string? ColumnKeyUnderPointer(PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source) return null;
        foreach (var control in source.GetSelfAndVisualAncestors().OfType<Control>())
        {
            if (control.Tag is string key && !string.IsNullOrEmpty(key)) return key;
            if (control is DataGridCell cell)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var colProp = typeof(DataGridCell).GetProperty("Column", flags) ?? typeof(DataGridCell).GetProperty("OwningColumn", flags);
                var column = colProp?.GetValue(cell);
                var header = column?.GetType().GetProperty("Header", flags)?.GetValue(column) as string;
                if (!string.IsNullOrEmpty(header)) return HeaderToKey(header);
            }
        }
        return null;
    }

    private static string? HeaderToKey(string header) => header switch
    {
        "Название источника" => "sourceName",
        "Название приёмника" => "receiverName",
        "Время начала" => "start",
        "Время конца" => "end",
        "Продукт по источнику" => "sourceProduct",
        "Продукт по приёмнику" => "receiverProduct",
        "Источник" => "src",
        "Приемник" => "rcv",
        "UID операции" => "uid",
        "Тег источника" => "sourceTag",
        "Тег приемника" => "receiverTag",
        "Ручной ввод массы (ист.)" => "manualSource",
        "Ручной ввод массы (пр.)" => "manualReceiver",
        "Массы по сменам" => "shiftMasses",
        _ => null
    };

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Открыть разбор" };
        open.Click += (_, _) =>
        {
            if (_contextRow is { } r) SetVmSelectionFromGrid(r);
        };

        _contextCopyCellItem = new MenuItem { Header = "Копировать ячейку" };
        _contextCopyCellItem.Click += async (_, _) => await CopyContextCellAsync();

        var copyRow = new MenuItem { Header = "Копировать строку (TSV)" };
        copyRow.Click += async (_, _) => await CopyContextRowAsync();

        var copySelected = new MenuItem { Header = "Копировать выделенные (TSV)" };
        copySelected.Click += async (_, _) => await CopySelectedAsync();

        _contextMarkMenu = new MenuItem { Header = "Отметить цветом" };
        _contextUnmarkItem = new MenuItem { Header = "Снять отметку" };
        _contextUnmarkItem.Click += (_, _) => ApplyContextMark(-1);

        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(_contextCopyCellItem);
        menu.Items.Add(copyRow);
        menu.Items.Add(copySelected);
        menu.Items.Add(new Separator());
        menu.Items.Add(_contextMarkMenu);
        menu.Items.Add(_contextUnmarkItem);

        menu.Opening += (_, e) =>
        {
            if (_contextRow is null && _vm.SelectedRow is { } sel && _ovm.View.Contains(sel))
            {
                _contextRow = sel;
                _contextColumnKey = null;
            }
            if (_contextRow is null || !_ovm.View.Contains(_contextRow))
            {
                e.Cancel = true;
                return;
            }
            RefreshContextMenu();
        };
        menu.Closed += (_, _) =>
        {
            _contextRow = null;
            _contextColumnKey = null;
        };
        return menu;
    }

    private void RefreshContextMenu()
    {
        if (_contextMarkMenu is null) return;
        var row = _contextRow ?? _vm.SelectedRow;
        _contextMarkMenu.Items.Clear();
        for (var i = 0; i < Palette.MarkCount; i++)
        {
            var color = i;
            var isCurrent = row is not null && row.Mark == i;
            var item = new MenuItem
            {
                Header = isCurrent ? Palette.Marks[i].Name + "  ✓" : Palette.Marks[i].Name,
                Icon = new Border
                {
                    Width = 11,
                    Height = 11,
                    CornerRadius = new CornerRadius(5.5),
                    Background = new SolidColorBrush(Palette.MarkColor(i)),
                    BorderBrush = new SolidColorBrush(Palette.MarkForeground(i)),
                    BorderThickness = new Thickness(1)
                }
            };
            item.Click += (_, _) => ApplyContextMark(color);
            _contextMarkMenu.Items.Add(item);
        }
        if (_contextUnmarkItem is not null) _contextUnmarkItem.IsEnabled = row?.IsMarked == true;
        if (_contextCopyCellItem is not null) _contextCopyCellItem.IsEnabled = _contextColumnKey is not null;
    }

    private IReadOnlyList<OperationRow> ContextTargets()
    {
        var selected = SelectedRowsInViewOrder();
        if (_contextRow is { } ctx)
        {
            if (selected.Count > 1 && selected.Contains(ctx)) return selected;
            return new[] { ctx };
        }
        return selected;
    }

    private void ApplyContextMark(int color)
    {
        var targets = ContextTargets();
        if (targets.Count == 0)
        {
            SetPageStatus("Нет строк для отметки.", StatusKind.Warning);
            return;
        }
        var changed = 0;
        foreach (var row in targets)
        {
            if (row.Mark == color) continue;
            _vm.SetMark(row, color);
            changed++;
        }
        if (color < 0)
        {
            SetPageStatus(changed > 0 ? $"Снята отметка: операций — {changed}." : "У выбранных операций не было отметок.", StatusKind.Info);
        }
        else
        {
            var name = color >= 0 && color < Palette.MarkCount ? Palette.Marks[color].Name : "";
            SetPageStatus(changed > 0 ? $"Отмечено цветом «{name}»: операций — {changed}." : $"Цвет «{name}» уже установлен.", StatusKind.Info);
        }
    }

    // ------------------------------------------------------------------ копирование

    private List<OperationRow> SelectedRowsInViewOrder() =>
        _ovm.View.Where(r => OpsGrid.SelectedItems.Contains(r)).ToList();

    private async Task CopySelectedAsync()
    {
        var rows = SelectedRowsInViewOrder();
        if (rows.Count == 0 && _vm.SelectedRow is { } selected && _ovm.View.Contains(selected)) rows.Add(selected);
        if (rows.Count == 0)
        {
            SetPageStatus("Ничего не выделено: выберите строку (Ctrl/Shift — несколько) или нажмите Ctrl+A.", StatusKind.Warning);
            return;
        }
        var text = BuildTsv(rows, includeHeader: true);
        if (!await SetClipboardAsync(text)) return;
        SetPageStatus($"Скопировано строк: {rows.Count} (TSV с заголовками) — вставьте в Excel.", StatusKind.Success);
        _vm.SetStatus($"Скопировано в буфер обмена: строк — {rows.Count} (TSV для Excel).");
    }

    private async Task CopyContextRowAsync()
    {
        var row = _contextRow ?? _vm.SelectedRow;
        if (row is null)
        {
            SetPageStatus("Строка не выбрана.", StatusKind.Warning);
            return;
        }
        if (!await SetClipboardAsync(BuildTsv(new[] { row }, includeHeader: false))) return;
        SetPageStatus($"Скопирована строка: {row.RouteText} (TSV, без заголовков).", StatusKind.Success);
        _vm.SetStatus($"Строка операции скопирована в буфер: {row.RouteText}.");
    }

    private async Task CopyContextCellAsync()
    {
        var row = _contextRow ?? _vm.SelectedRow;
        if (row is null || _contextColumnKey is null)
        {
            SetPageStatus("Не удалось определить ячейку — используйте «Копировать строку».", StatusKind.Warning);
            return;
        }
        var text = CellText(row, _contextColumnKey) ?? "";
        if (!await SetClipboardAsync(text)) return;
        var preview = text.Length > 56 ? text[..56] + "…" : text;
        SetPageStatus($"Скопирована ячейка: {preview}", StatusKind.Success);
        _vm.SetStatus("Ячейка таблицы скопирована в буфер обмена.");
    }

    private async Task<bool> SetClipboardAsync(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                SetPageStatus("Буфер обмена недоступен.", StatusKind.Error);
                return false;
            }
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Clipboard set failed", ex);
            SetPageStatus("Не удалось скопировать: " + ex.GetBaseException().Message, StatusKind.Error);
            return false;
        }
    }

    private static string BuildTsv(IReadOnlyList<OperationRow> rows, bool includeHeader)
    {
        var sb = new StringBuilder();
        if (includeHeader) sb.AppendLine(string.Join('\t', TsvHeaders));
        foreach (var r in rows)
        {
            var op = r.Operation;
            var values = new[]
            {
                r.SourceName,
                r.ReceiverName,
                op.Start == DateTime.MinValue ? "" : op.Start.ToString("dd.MM.yyyy HH:mm:ss"),
                op.End?.ToString("dd.MM.yyyy HH:mm:ss") ?? "",
                r.SourceProductText,
                r.ReceiverProductText,
                Csv.Number(op.SourceMass),
                Csv.Number(op.ReceiverMass),
                r.UidText,
                r.SourceTagText,
                r.ReceiverTagText,
                r.SourceManualText,
                r.ReceiverManualText,
                r.ShiftMassesText
            };
            sb.AppendLine(string.Join('\t', values.Select(CleanTsv)));
        }
        return sb.ToString();
    }

    private static string CleanTsv(string? value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private static string? CellText(OperationRow row, string columnKey)
    {
        var op = row.Operation;
        return columnKey switch
        {
            "sourceName" => row.SourceName,
            "receiverName" => row.ReceiverName,
            "start" => op.Start == DateTime.MinValue ? "" : row.StartFullText,
            "end" => op.End?.ToString("dd.MM.yyyy HH:mm:ss") ?? "",
            "sourceProduct" => row.SourceProductText,
            "receiverProduct" => row.ReceiverProductText,
            "src" => Csv.Number(op.SourceMass),
            "rcv" => Csv.Number(op.ReceiverMass),
            "uid" => row.UidText,
            "sourceTag" => row.SourceTagText,
            "receiverTag" => row.ReceiverTagText,
            "manualSource" => row.SourceManualText,
            "manualReceiver" => row.ReceiverManualText,
            "shiftMasses" => row.ShiftMassesText,
            _ => null
        };
    }

    // ------------------------------------------------------------------ экспорт и батч-действия

    private async void CopySelected_Click(object? sender, RoutedEventArgs e) => await CopySelectedAsync();

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var rows = _ovm.View.ToList();
            if (rows.Count == 0)
            {
                SetPageStatus("Нет операций для экспорта — измените фильтры.", StatusKind.Warning);
                return;
            }
            var path = await Dialogs.PickCsvSaveAsync(TopLevel.GetTopLevel(this), $"ops_{DateTime.Now:yyyy-MM-dd_HHmm}.csv");
            if (path is null) return;
            var operations = rows.Select(r => r.Operation).ToList();
            await Task.Run(() => OperationsCsv.Write(path, operations));
            var name = Path.GetFileName(path);
            SetPageStatus($"CSV сохранён: операций — {rows.Count}, 14 колонок → {name}", StatusKind.Success);
            _vm.SetStatus($"Экспорт CSV: сохранено операций — {rows.Count} ({path}).");
        }
        catch (Exception ex)
        {
            AppLog.Error("Export operations CSV failed", ex);
            var message = "Ошибка экспорта CSV: " + ex.GetBaseException().Message;
            SetPageStatus(message, StatusKind.Error);
            _vm.SetStatus(message);
        }
    }

    private async void DataLink_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var marked = _vm.MarkedOperations();
            if (marked.Count == 0)
            {
                SetPageStatus("Нет отмеченных операций — отметьте строки в таблице.", StatusKind.Warning);
                return;
            }
            var path = await Dialogs.PickCsvSaveAsync(TopLevel.GetTopLevel(this), $"datalink_{DateTime.Now:yyyy-MM-dd_HHmm}.csv");
            if (path is null) return;
            var markedOps = marked.Select(r => r.Operation).ToList();
            var allOps = _vm.Operations.Select(r => r.Operation).ToList();
            var processedAt = _vm.Snapshot.LoadedAt;
            var result = await Task.Run(() =>
            {
                var samples = DataLinkCollector.Collect(markedOps, allOps, processedAt);
                DataLinkCsv.Write(path, samples);
                var rows = samples.Sum(s => Math.Max(1, s.Times.Count));
                return (Tags: samples.Count, Rows: rows);
            });
            var name = Path.GetFileName(path);
            SetPageStatus($"DataLink CSV сохранён: тегов — {result.Tags}, строк — {result.Rows} → {name}", StatusKind.Success);
            _vm.SetStatus($"DataLink CSV: отмеченных операций — {marked.Count}, тегов — {result.Tags}, строк — {result.Rows} ({path}).");
        }
        catch (Exception ex)
        {
            AppLog.Error("DataLink CSV export failed", ex);
            var message = "Ошибка DataLink CSV: " + ex.GetBaseException().Message;
            SetPageStatus(message, StatusKind.Error);
            _vm.SetStatus(message);
        }
    }

    private void TrendMarked_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var marked = _vm.MarkedOperations();
            if (marked.Count == 0)
            {
                SetPageStatus("Нет отмеченных операций — отметьте строки в таблице.", StatusKind.Warning);
                return;
            }
            var request = _vm.CreateTrendForMarked();
            if (request is null)
            {
                SetPageStatus("Не удалось сформировать запрос тренда по отмеченным.", StatusKind.Warning);
                return;
            }
            if (request.Tags.Count == 0)
            {
                var text = "У отмеченных операций нет тегов — строить тренд не по чему.";
                SetPageStatus(text, StatusKind.Warning);
                _vm.SetStatus("Тренд по отмеченным: " + text);
                return;
            }
            _vm.SetStatus($"Тренд по отмеченным: операций — {marked.Count}, тегов — {request.Tags.Count}.");
            _vm.OpenTrend(request);
        }
        catch (Exception ex)
        {
            AppLog.Error("Trend for marked failed", ex);
            var message = "Ошибка формирования тренда: " + ex.GetBaseException().Message;
            SetPageStatus(message, StatusKind.Error);
            _vm.SetStatus(message);
        }
    }

    private async void AuditMarked_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var marked = _vm.MarkedOperations();
            if (marked.Count == 0)
            {
                SetPageStatus("Нет отмеченных операций — отметьте строки в таблице.", StatusKind.Warning);
                return;
            }
            if (MainWindow.Current is not { } main)
            {
                SetPageStatus("Окно аудита недоступно.", StatusKind.Warning);
                return;
            }
            _vm.SetStatus($"Аудит отмеченных: запрос журнала I-OMS по операциям — {marked.Count}…");
            await main.ShowAuditForMarkedAsync();
            SetPageStatus($"Аудит отмеченных открыт в отдельном окне: операций — {marked.Count}.", StatusKind.Info);
            _vm.SetStatus($"Аудит отмеченных открыт в отдельном окне: операций — {marked.Count}.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Audit for marked failed", ex);
            var message = "Ошибка аудита: " + ex.GetBaseException().Message;
            SetPageStatus(message, StatusKind.Error);
            _vm.SetStatus(message);
        }
    }

    private async void EmptyFromDb_Click(object? sender, RoutedEventArgs e) => await SafeAsync(() => _vm.LoadFromDatabaseAsync());

    private async void EmptyDemo_Click(object? sender, RoutedEventArgs e) => await SafeAsync(() => _vm.LoadDemoAsync());

    private async void EmptyOpenFile_Click(object? sender, RoutedEventArgs e)
    {
        await SafeAsync(async () =>
        {
            var path = await Dialogs.PickOperationsFileAsync(TopLevel.GetTopLevel(this));
            if (path is not null) await _vm.LoadFileAsync(path);
        });
    }

    private async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            AppLog.Error("OperationsPage action", ex);
            var message = "Ошибка: " + ex.GetBaseException().Message;
            SetPageStatus(message, StatusKind.Error);
            _vm.SetStatus(message);
        }
    }

    // ------------------------------------------------------------------ статус страницы

    private void ResetPageStatus() => SetPageStatus(HintText, StatusKind.Info);

    private void SetPageStatus(string text, StatusKind kind)
    {
        PageStatusText.Text = text;
        PageStatusText.Foreground = kind switch
        {
            StatusKind.Success => SuccessBrush,
            StatusKind.Warning => WarningBrush,
            StatusKind.Error => DangerBrush,
            _ => MutedBrush
        };
        ToolTip.SetTip(PageStatusText, text);
    }
}
