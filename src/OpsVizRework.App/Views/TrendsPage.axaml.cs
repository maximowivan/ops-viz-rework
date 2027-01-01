using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using OpsVizRework.Controls;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Pi;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class TrendsPage : UserControl
{
    private static readonly FontFamily MonoFamily = FontFamily.Parse("Cascadia Mono, Consolas, monospace");
    private static readonly IBrush AccentSoftBrush = new SolidColorBrush(Color.Parse("#E2F4F4"));
    private static readonly IBrush AccentDarkBrush = new SolidColorBrush(Color.Parse("#086F73"));
    private static readonly IBrush InkSoftBrush = new SolidColorBrush(Color.Parse("#35485A"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#6B7A89"));
    private static readonly IBrush AmberTextBrush = new SolidColorBrush(Color.Parse("#B45309"));
    private readonly MainViewModel _main;
    private readonly TrendsViewModel _vm;
    private int _syncedRequestVersion = int.MinValue;
    private TopLevel? _topLevel;
    private bool _tagsCollapsed;
    private bool _chartCollapsed;
    private bool _tableCollapsed;
    private bool _chartMax;
    private bool _tableMax;

    public TrendsPage(MainViewModel vm)
    {
        _main = vm ?? throw new ArgumentNullException(nameof(vm));
        _vm = new TrendsViewModel(vm);
        InitializeComponent();
        DataContext = _vm;

        _vm.RequestChanged += OnRequestChanged;
        _vm.ChartInvalidated += OnChartInvalidated;
        Chart.ViewChanged += OnChartViewChanged;
        Chart.CursorChanged += OnChartCursorChanged;
        TableViewport.SizeChanged += (_, _) => UpdateTableFill();
        MainAreaHost.SizeChanged += (_, _) => UpdateMaxSize();
        _main.PageChanged += OnMainPageChanged;
        AttachedToVisualTree += (_, _) =>
        {
            _topLevel = TopLevel.GetTopLevel(this);
            _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _topLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        };

        UpdateLayoutState();
        SyncChart();
    }

    /// <summary>Ctrl+F на странице тренда — фокус в поиск по тегам.</summary>
    public void FocusSearch()
    {
        if (!_vm.HasRequest) return;
        try
        {
            TagSearchBox.Focus();
            TagSearchBox.SelectAll();
        }
        catch (Exception ex)
        {
            AppLog.Error("Trends focus search", ex);
        }
    }

    // ------------------------------------------------------------------ синхронизация с графиком

    private void OnRequestChanged()
    {
        try
        {
            UpdateLayoutState();
            if (_vm.HasRequest)
            {
                try { ChartScroll.Offset = new Vector(0, 0); }
                catch { /* прокрутка не критична */ }
            }
            SyncChart();
        }
        catch (Exception ex)
        {
            AppLog.Error("Trends request changed", ex);
        }
    }

    private void OnChartInvalidated()
    {
        try { SyncChart(); }
        catch (Exception ex) { AppLog.Error("Trends chart invalidated", ex); }
    }

    private void OnChartViewChanged()
    {
        try { UpdateZoomInfo(); }
        catch (Exception ex) { AppLog.Error("Trends view changed", ex); }
    }

    private void OnChartCursorChanged(TrendCursorReadout? readout)
    {
        try { _vm.ApplyCursor(readout); }
        catch (Exception ex) { AppLog.Error("Trends cursor", ex); }
    }

    private void UpdateLayoutState()
    {
        if (!_vm.HasRequest)
        {
            _chartMax = false;
            _tableMax = false;
        }
        ApplyLayoutState();
    }

    /// <summary>
    /// Раскладка страницы трендов: обычный вид, развёрнутый график/таблица на всю страницу
    /// (Esc возвращает обычный вид) и свёрнутые панели тегов/графика/таблицы.
    /// </summary>
    private void ApplyLayoutState()
    {
        var has = _vm.HasRequest;
        EmptyCard.IsVisible = !has;
        MainAreaHost.Margin = new Thickness(0);
        if (!has)
        {
            PageHeader.IsVisible = true;
            SidebarCard.IsVisible = false;
            TagsCollapsedBar.IsVisible = false;
            ChartScroll.IsVisible = false;
            return;
        }

        var maximized = _chartMax || _tableMax;
        PageHeader.IsVisible = !maximized;
        ChartScroll.IsVisible = true;
        MessagesCard.IsVisible = !maximized;

        if (maximized)
        {
            try { ChartScroll.Offset = new Vector(0, 0); }
            catch { /* прокрутка не критична */ }
            SidebarCard.IsVisible = false;
            TagsCollapsedBar.IsVisible = false;
            ChartCard.IsVisible = _chartMax;
            TableCard.IsVisible = _tableMax;
            ChartBody.IsVisible = true;
            TableBody.IsVisible = true;
            if (_chartMax)
            {
                ChartCollapsedLabel.IsVisible = false;
                LegendPanel.IsVisible = true;
                ChartCollapseButton.IsVisible = false;
                ChartMaxButton.Content = "Восстановить (Esc)";
                ToolTip.SetTip(ChartMaxButton, "Вернуть обычный вид (Esc)");
            }
            else
            {
                TableCollapseButton.IsVisible = false;
                TableMaxButton.Content = "Восстановить (Esc)";
                ToolTip.SetTip(TableMaxButton, "Вернуть обычный вид (Esc)");
            }
            UpdateMaxSize();
            return;
        }

        SidebarCard.IsVisible = !_tagsCollapsed;
        TagsCollapsedBar.IsVisible = _tagsCollapsed;
        ChartCard.IsVisible = true;
        TableCard.IsVisible = true;
        ChartBody.IsVisible = !_chartCollapsed;
        TableBody.IsVisible = !_tableCollapsed;
        // В свёрнутом виде вместо легенды показываем заголовок «График» — иначе они накладываются.
        LegendPanel.IsVisible = !_chartCollapsed;
        ChartCollapsedLabel.IsVisible = _chartCollapsed;
        ChartCollapseButton.IsVisible = true;
        TableCollapseButton.IsVisible = true;
        ChartMaxButton.IsVisible = true;
        TableMaxButton.IsVisible = true;
        ChartCollapseButton.Content = _chartCollapsed ? "Развернуть" : "Свернуть";
        ToolTip.SetTip(ChartCollapseButton, _chartCollapsed ? "Показать график" : "Свернуть график, оставив только заголовок");
        ChartMaxButton.Content = "На весь экран";
        ToolTip.SetTip(ChartMaxButton, "Развернуть график на всю страницу; Esc — вернуть обычный вид");
        TableCollapseButton.Content = _tableCollapsed ? "Развернуть" : "Свернуть";
        ToolTip.SetTip(TableCollapseButton, _tableCollapsed ? "Показать таблицу значений" : "Свернуть таблицу значений, оставив только заголовок");
        TableMaxButton.Content = "На весь экран";
        ToolTip.SetTip(TableMaxButton, "Развернуть таблицу значений на всю страницу; Esc — вернуть обычный вид");
        ValuesList.Height = 170;
        UpdateChartHeight();
    }

    private void UpdateMaxSize()
    {
        if (!_chartMax && !_tableMax) return;
        try
        {
            var avail = MainAreaHost.Bounds.Height;
            if (avail <= 10) return;
            if (_chartMax)
            {
                var h = Math.Max(220, avail - 118);
                if (double.IsNaN(Chart.Height) || Math.Abs(Chart.Height - h) > 0.5) Chart.Height = h;
            }
            else if (_tableMax)
            {
                var h = Math.Max(150, avail - 100);
                if (Math.Abs(ValuesList.Height - h) > 0.5) ValuesList.Height = h;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Trends maximize layout", ex);
        }
    }

    private void OnMainPageChanged()
    {
        if (_main.CurrentPage == AppPage.Trends || (!_chartMax && !_tableMax)) return;
        _chartMax = false;
        _tableMax = false;
        ApplyLayoutState();
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (_main.CurrentPage != AppPage.Trends) return;
        if (e.Key == Key.Escape && (_chartMax || _tableMax))
        {
            e.Handled = true;
            _chartMax = false;
            _tableMax = false;
            ApplyLayoutState();
        }
    }

    private void SyncChart()
    {
        var resetView = _syncedRequestVersion != _vm.RequestVersion;
        _syncedRequestVersion = _vm.RequestVersion;

        Chart.SetMode(_vm.Mode);
        Chart.StaleAfter = TimeSpan.FromMinutes(Math.Max(1, _main.StaleAfterMinutes));
        Chart.SetOperationWindow(_vm.WindowStart, _vm.WindowEnd);
        Chart.EmptyHint = _vm.BuildEmptyHint();
        Chart.SetData(_vm.BuildChartSeries(), _vm.FullFrom, _vm.FullTo, resetView);
        UpdateChartHeight();
        RebuildLegend();
        UpdateZoomInfo();
    }

    private void UpdateChartHeight()
    {
        if (_chartMax)
        {
            UpdateMaxSize();
            return;
        }
        var height = TrendChart.ComputeHeight(_vm.Mode, _vm.VisibleTagCount);
        if (double.IsNaN(Chart.Height) || Math.Abs(Chart.Height - height) > 0.5)
            Chart.Height = height;
    }

    private void UpdateZoomInfo()
    {
        try { _vm.SetZoomState(Chart.ViewFrom, Chart.ViewTo, Chart.FullFrom, Chart.FullTo); }
        catch (Exception ex) { AppLog.Error("Trends zoom info", ex); }
    }

    /// <summary>Таблица значений растягивается на ширину карточки (колонки тегов — «звёздами» с минимумом 200 px).</summary>
    private void UpdateTableFill()
    {
        try
        {
            var width = TableViewport.Bounds.Width;
            if (width > 100) _vm.SetTableFillWidth(width);
        }
        catch (Exception ex)
        {
            AppLog.Error("Trends table fill", ex);
        }
    }

    private void RebuildLegend()
    {
        LegendPanel.Children.Clear();
        var visible = _vm.Tags.Where(t => t.IsVisible).ToList();
        if (visible.Count == 0)
        {
            LegendPanel.Children.Add(new TextBlock
            {
                Text = "Нет видимых тегов — включите теги в панели тегов сверху",
                FontSize = 11.5,
                Foreground = MutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 2, 8, 2)
            });
            return;
        }

        foreach (var tag in visible)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 12, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            item.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = tag.ColorBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });
            var name = new TextBlock
            {
                Text = TrendChart.ShortTag(tag.Tag, 34),
                FontFamily = MonoFamily,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = InkSoftBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(name, tag.TagToolTip);
            item.Children.Add(name);

            if (tag.RoleLabel.Length > 0)
            {
                item.Children.Add(new TextBlock
                {
                    Text = tag.RoleLabel,
                    FontSize = 10,
                    Foreground = MutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 1, 0, 0)
                });
            }

            if (_vm.Mode == TrendChartMode.Combined)
            {
                var pill = new Border
                {
                    Background = tag.IsLeftAxis ? AccentSoftBrush : new SolidColorBrush(Color.Parse("#EEF2F6")),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 0, 4, 1),
                    Margin = new Thickness(5, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = tag.AxisLabel,
                        FontSize = 9.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = tag.IsLeftAxis ? AccentDarkBrush : InkSoftBrush
                    }
                };
                ToolTip.SetTip(pill, tag.IsLeftAxis ? "Левая ось Y" : "Правая ось Y");
                item.Children.Add(pill);
            }

            LegendPanel.Children.Add(item);
        }

        var resets = Chart.Resets;
        if (resets.Count > 0)
        {
            var hint = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            hint.Children.Add(new TextBlock { Text = "▲", FontSize = 9, Foreground = AmberTextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 4, 0) });
            hint.Children.Add(new TextBlock { Text = "сброс сумматора", FontSize = 10.5, Foreground = AmberTextBrush, VerticalAlignment = VerticalAlignment.Center });
            ToolTip.SetTip(hint, "Янтарный треугольник у нижней границы графика — резкое падение суточного сумматора (значение упало более чем вдвое). Наведите на треугольник, чтобы увидеть значения до и после сброса.");
            LegendPanel.Children.Add(hint);
        }
    }

    // ------------------------------------------------------------------ обработчики кнопок

    private void CollapseTags_Click(object? sender, RoutedEventArgs e)
    {
        _tagsCollapsed = true;
        ApplyLayoutState();
    }

    private void ExpandTags_Click(object? sender, RoutedEventArgs e)
    {
        _tagsCollapsed = false;
        ApplyLayoutState();
    }

    private void ChartCollapse_Click(object? sender, RoutedEventArgs e)
    {
        _chartCollapsed = !_chartCollapsed;
        ApplyLayoutState();
    }

    private void ChartMax_Click(object? sender, RoutedEventArgs e)
    {
        _chartCollapsed = false;
        _tableMax = false;
        _chartMax = !_chartMax;
        ApplyLayoutState();
    }

    private void TableCollapse_Click(object? sender, RoutedEventArgs e)
    {
        _tableCollapsed = !_tableCollapsed;
        ApplyLayoutState();
    }

    private void TableMax_Click(object? sender, RoutedEventArgs e)
    {
        _tableCollapsed = false;
        _chartMax = false;
        _tableMax = !_tableMax;
        ApplyLayoutState();
    }

    private void ShowAllTags_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.ShowAllTags(); }
        catch (Exception ex) { AppLog.Error("Trends show all tags", ex); }
    }

    private void HideAllTags_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.HideAllTags(); }
        catch (Exception ex) { AppLog.Error("Trends hide all tags", ex); }
    }

    private void OnlyTag_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Control { DataContext: TrendTagVm tag }) _vm.OnlyTag(tag);
        }
        catch (Exception ex) { AppLog.Error("Trends only tag", ex); }
    }

    private void AxisLeft_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Control { DataContext: TrendTagVm tag }) _vm.SetTagAxis(tag, TrendAxis.Left);
        }
        catch (Exception ex) { AppLog.Error("Trends axis left", ex); }
    }

    private void AxisRight_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Control { DataContext: TrendTagVm tag }) _vm.SetTagAxis(tag, TrendAxis.Right);
        }
        catch (Exception ex) { AppLog.Error("Trends axis right", ex); }
    }

    private async void Read_Click(object? sender, RoutedEventArgs e)
    {
        try { await _vm.ReadVisibleAsync(); }
        catch (Exception ex)
        {
            AppLog.Error("Trends read click", ex);
            _main.SetStatus("Тренд: не удалось запустить чтение — " + ex.GetBaseException().Message);
        }
    }

    private void CancelRead_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.CancelRead(); }
        catch (Exception ex) { AppLog.Error("Trends cancel read", ex); }
    }

    private void ModeCombined_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.SetMode(TrendChartMode.Combined); }
        catch (Exception ex) { AppLog.Error("Trends combined mode", ex); }
    }

    private void ModePanels_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.SetMode(TrendChartMode.Panels); }
        catch (Exception ex) { AppLog.Error("Trends panels mode", ex); }
    }

    private void ResetZoom_Click(object? sender, RoutedEventArgs e)
    {
        try { Chart.ResetZoom(); }
        catch (Exception ex) { AppLog.Error("Trends reset zoom", ex); }
    }

    private void OpenCurrentOperation_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.OpenCurrentOperation(); }
        catch (Exception ex) { AppLog.Error("Trends open current operation", ex); }
    }

    private void OpenMarked_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.OpenMarkedOperations(); }
        catch (Exception ex) { AppLog.Error("Trends open marked", ex); }
    }

    private void GoOperations_Click(object? sender, RoutedEventArgs e)
    {
        try { _vm.GoToOperations(); }
        catch (Exception ex) { AppLog.Error("Trends go operations", ex); }
    }

    private async void Csv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var csv = _vm.BuildCsv();
            if (csv is null)
            {
                _main.SetStatus("Тренд: нечего сохранять — нет видимых загруженных тегов с данными. Прочитайте теги из PI.");
                return;
            }
            var top = TopLevel.GetTopLevel(this);
            var name = $"trend_{DateTime.Now:yyyy-MM-dd_HHmm}.csv";
            var path = await Dialogs.PickCsvSaveAsync(top, name);
            if (string.IsNullOrWhiteSpace(path)) return;
            Csv.Write(path, csv.Headers, csv.Rows);
            _main.SetStatus($"Тренд: CSV сохранён — {path} (тегов {csv.Headers.Count - 1}, строк {csv.Rows.Count}).");
        }
        catch (Exception ex)
        {
            AppLog.Error("Trends CSV export", ex);
            _main.SetStatus("Не удалось сохранить CSV тренда: " + ex.GetBaseException().Message);
        }
    }
}
