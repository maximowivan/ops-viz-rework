using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

/// <summary>
/// «Сводка по смене»: 5 кликабельных KPI-карточек, очередь разбора с фильтрами-чипами
/// и приветственный экран, пока данные не загружены. Страница читает общее состояние
/// из MainViewModel и не хранит собственных копий данных.
/// </summary>
public partial class OverviewPage : UserControl
{
    private readonly MainViewModel _vm;
    private readonly OverviewViewModel _ovm;

    private static readonly IBrush DangerBrush = new SolidColorBrush(Palette.Danger);
    private static readonly IBrush WarningBrush = new SolidColorBrush(Palette.Warning);
    private static readonly IBrush SuccessBrush = new SolidColorBrush(Palette.Success);
    private static readonly IBrush InfoBrush = new SolidColorBrush(Palette.Info);
    private static readonly IBrush AccentBrush = new SolidColorBrush(Palette.Accent);
    private static readonly IBrush MutedBrush = new SolidColorBrush(Palette.Muted);
    private static readonly IBrush InkBrush = new SolidColorBrush(Palette.Ink);
    private static readonly IBrush InkSoftBrush = new SolidColorBrush(Palette.InkSoft);
    private static readonly IBrush SoftDanger = new SolidColorBrush(Palette.DangerSoft);
    private static readonly IBrush SoftWarning = new SolidColorBrush(Palette.WarningSoft);
    private static readonly IBrush SoftSuccess = new SolidColorBrush(Palette.SuccessSoft);
    private static readonly IBrush SoftInfo = new SolidColorBrush(Palette.InfoSoft);
    private static readonly IBrush SoftAccent = new SolidColorBrush(Palette.AccentSoft);
    private static readonly IBrush SoftMuted = new SolidColorBrush(Palette.SurfaceMuted);
    private static readonly IBrush DemoBack = new SolidColorBrush(Color.Parse("#FFF4DC"));
    private static readonly IBrush DemoBorder = new SolidColorBrush(Color.Parse("#F1D9A6"));
    private static readonly IBrush DemoInk = new SolidColorBrush(Color.Parse("#855600"));
    private static readonly IBrush DemoDot = new SolidColorBrush(Color.Parse("#D97706"));
    private static readonly IBrush SuccessBorder = new SolidColorBrush(Color.Parse("#B7E1CD"));
    private static readonly IBrush InfoBorder = new SolidColorBrush(Color.Parse("#C7D7F3"));

    public OverviewPage(MainViewModel vm)
    {
        _vm = vm;
        _ovm = new OverviewViewModel(vm);
        InitializeComponent();
        DataContext = _ovm;

        _ovm.Changed += OnOverviewChanged;
        _vm.SelectionChanged += OnSelectionChanged;
        _vm.PageChanged += OnPageChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        Loaded += (_, _) => UpdateGlobalStatus();

        RenderAll();
    }

    // ------------------------------------------------------------------ события VM

    private void OnOverviewChanged()
    {
        RenderAll();
        ScrollToSelected();
        UpdateGlobalStatus();
    }

    private void OnSelectionChanged() => ScrollToSelected();

    private void OnPageChanged()
    {
        if (_vm.CurrentPage != AppPage.Overview) return;
        RenderAll();
        ScrollQueueToTop();
        ScrollToSelected();
        UpdateGlobalStatus();
    }

    /// <summary>Краткая сводка в глобальной статус-строке при показе обзора (чтобы не оставался текст другой страницы).</summary>
    private void UpdateGlobalStatus()
    {
        if (_vm.CurrentPage != AppPage.Overview || _vm.IsBusy) return;
        if (_vm.IsEmpty)
        {
        _vm.SetStatus("Выбранный период: данные ещё не загружены — загрузите операции из базы, откройте файл или демо-набор.");
            return;
        }
        _vm.SetStatus(_ovm.AttentionCount > 0
            ? $"Обзор периода: операций — {_ovm.TotalCount}, требуют разбора — {_ovm.AttentionCount}."
            : $"Обзор периода: операций — {_ovm.TotalCount}, явных проблем нет.");
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsBusy)) UpdateWelcomeState();
    }

    // ------------------------------------------------------------------ отрисовка

    private void RenderAll()
    {
        var hasSnapshot = !_vm.IsEmpty;
        DataRoot.IsVisible = hasSnapshot;
        WelcomeRoot.IsVisible = !hasSnapshot;
        RenderHeader(hasSnapshot);
        UpdateWelcomeState();
        if (!hasSnapshot) return;
        RenderKpis();
        RenderChips();
        RenderQueueState();
    }

    private void RenderHeader(bool hasSnapshot)
    {
        if (!hasSnapshot)
        {
            HeaderSubtitle.Text = "Данные ещё не загружены — выберите источник ниже.";
            HeaderNote.IsVisible = false;
            return;
        }

        HeaderSubtitle.Text = $"Период: {_vm.PeriodText}   ·   Источник: {_vm.SourceTitle}";
        HeaderNote.IsVisible = true;
        var loaded = _vm.Snapshot.LoadedAt;
        if (_vm.IsDemo)
        {
            HeaderNote.Background = DemoBack;
            HeaderNote.BorderBrush = DemoBorder;
            HeaderNoteDot.Fill = DemoDot;
            HeaderNoteText.Foreground = DemoInk;
            HeaderNoteText.Text = "Демо-набор · синтетические данные";
            ToolTip.SetTip(HeaderNote, "Демо-набор: операции и значения PI синтетические, не данные предприятия");
        }
        else if (_vm.IsDatabase)
        {
            HeaderNote.Background = SoftSuccess;
            HeaderNote.BorderBrush = SuccessBorder;
            HeaderNoteDot.Fill = SuccessBrush;
            HeaderNoteText.Foreground = SuccessBrush;
            HeaderNoteText.Text = $"I-OMS · обновлено в {loaded:HH:mm}";
            ToolTip.SetTip(HeaderNote, "Операции загружены из I-OMS (oms.Transfer, только чтение)");
        }
        else
        {
            HeaderNote.Background = SoftInfo;
            HeaderNote.BorderBrush = InfoBorder;
            HeaderNoteDot.Fill = InfoBrush;
            HeaderNoteText.Foreground = InfoBrush;
            HeaderNoteText.Text = $"Файл · загружено в {loaded:HH:mm}";
            ToolTip.SetTip(HeaderNote, "Операции загружены из файла Excel/CSV");
        }
    }

    private void RenderKpis()
    {
        var threshold = Num.Short(_ovm.ThresholdPct);

        // 1. Операций
        KpiOpsValue.Text = _ovm.TotalCount.ToString();
        KpiOpsValue.Foreground = InkBrush;
        SetTile(KpiOpsTile, KpiOpsIcon, SoftAccent, AccentBrush, "IconList");
        KpiOpsCaption.Text = "за выбранный период";

        // 2. Требуют разбора
        KpiAttentionValue.Text = _ovm.AttentionCount.ToString();
        if (_ovm.AttentionCount > 0)
        {
            KpiAttentionValue.Foreground = DangerBrush;
            SetTile(KpiAttentionTile, KpiAttentionIcon, SoftDanger, DangerBrush, "IconAlert");
            KpiAttentionCaption.Text = _ovm.CriticalMassCount > 0 ? $"критичных: {_ovm.CriticalMassCount}" : "смотрите очередь";
            KpiAttentionCaption.Foreground = MutedBrush;
        }
        else
        {
            KpiAttentionValue.Foreground = SuccessBrush;
            SetTile(KpiAttentionTile, KpiAttentionIcon, SoftSuccess, SuccessBrush, "IconCheckCircle");
            KpiAttentionCaption.Text = "очередь пуста";
            KpiAttentionCaption.Foreground = SuccessBrush;
        }

        // 3. Нули и нет массы
        KpiZeroValue.Text = _ovm.CriticalMassCount.ToString();
        if (_ovm.CriticalMassCount > 0)
        {
            KpiZeroValue.Foreground = DangerBrush;
            SetTile(KpiZeroTile, KpiZeroIcon, SoftDanger, DangerBrush, "IconAlert");
            KpiZeroCaption.Text = "нулевая или пустая масса";
            KpiZeroCaption.Foreground = MutedBrush;
        }
        else
        {
            KpiZeroValue.Foreground = SuccessBrush;
            SetTile(KpiZeroTile, KpiZeroIcon, SoftSuccess, SuccessBrush, "IconCheckCircle");
            KpiZeroCaption.Text = "не обнаружено";
            KpiZeroCaption.Foreground = SuccessBrush;
        }

        // 4. Разбаланс > допуска
        KpiImbalanceValue.Text = _ovm.ImbalanceCount.ToString();
        if (_ovm.ImbalanceCount > 0)
        {
            KpiImbalanceValue.Foreground = WarningBrush;
            SetTile(KpiImbalanceTile, KpiImbalanceIcon, SoftWarning, WarningBrush, "IconAlert");
            KpiImbalanceCaption.Text = $"допуск {threshold}%";
            KpiImbalanceCaption.Foreground = MutedBrush;
        }
        else
        {
            KpiImbalanceValue.Foreground = SuccessBrush;
            SetTile(KpiImbalanceTile, KpiImbalanceIcon, SoftSuccess, SuccessBrush, "IconCheckCircle");
            KpiImbalanceCaption.Text = $"в пределах допуска {threshold}%";
            KpiImbalanceCaption.Foreground = SuccessBrush;
        }

        // 5. Ручной ввод (+ мелко «не закрыты: N»)
        KpiManualValue.Text = _ovm.ManualCount.ToString();
        if (_ovm.ManualCount > 0)
        {
            KpiManualValue.Foreground = InfoBrush;
            SetTile(KpiManualTile, KpiManualIcon, SoftInfo, InfoBrush, "IconInfo");
        }
        else
        {
            KpiManualValue.Foreground = InkSoftBrush;
            SetTile(KpiManualTile, KpiManualIcon, SoftMuted, MutedBrush, "IconInfo");
        }
        KpiManualCaption.Text = $"не закрыты: {_ovm.OpenCount}";
        KpiManualCaption.Foreground = _ovm.OpenCount > 0 ? InfoBrush : MutedBrush;
        KpiManualCaption.FontWeight = _ovm.OpenCount > 0 ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private void RenderChips()
    {
        var filter = _ovm.Filter;
        CardOps.Classes.Set("active", filter == QueueFilter.All);
        CardAttention.Classes.Set("active", filter == QueueFilter.Attention);
        CardZero.Classes.Set("active", filter == QueueFilter.ZeroMissing);
        CardImbalance.Classes.Set("active", filter == QueueFilter.Imbalance);
        CardManual.Classes.Set("active", filter == QueueFilter.Manual);

        ChipAttentionCount.Text = _ovm.AttentionCount.ToString();
        ChipZeroCount.Text = _ovm.CriticalMassCount.ToString();
        ChipImbalanceCount.Text = _ovm.ImbalanceCount.ToString();
        ChipManualCount.Text = _ovm.ManualCount.ToString();
        ChipOpenCount.Text = _ovm.OpenCount.ToString();
        ChipAllCount.Text = _ovm.TotalCount.ToString();

        ChipAttention.Classes.Set("active", filter == QueueFilter.Attention);
        ChipZero.Classes.Set("active", filter == QueueFilter.ZeroMissing);
        ChipImbalance.Classes.Set("active", filter == QueueFilter.Imbalance);
        ChipManual.Classes.Set("active", filter == QueueFilter.Manual);
        ChipOpen.Classes.Set("active", filter == QueueFilter.Open);
        ChipAll.Classes.Set("active", filter == QueueFilter.All);

        QueueCountBadge.Text = _ovm.Rows.Count.ToString();
        QueueHint.Text = filter switch
        {
            QueueFilter.Attention => "сначала критичные",
            QueueFilter.ZeroMissing => "нули и отсутствующие массы",
            QueueFilter.Imbalance => $"выше допуска {Num.Short(_ovm.ThresholdPct)}%",
            QueueFilter.Manual => "ручной ввод массы",
            QueueFilter.Open => "без времени окончания",
            _ => "все операции периода"
        };
    }

    private void RenderQueueState()
    {
        var hasRows = _ovm.Rows.Count > 0;
        QueueScroll.IsVisible = hasRows;
        QueueEmpty.IsVisible = !hasRows;
        QueueFooter.IsVisible = hasRows;
        if (hasRows) return;

        var threshold = Num.Short(_ovm.ThresholdPct);
        if (_ovm.TotalCount == 0)
        {
            SetEmpty(false, "IconList", "В выбранном периоде операций нет",
                "Измените период в верхней панели или загрузите данные за другой период — очередь появится автоматически.", null, null);
            return;
        }

        var filter = _ovm.Filter;
        if (filter == QueueFilter.Attention)
        {
            var notes = new List<string>();
            if (_ovm.ManualCount > 0) notes.Add($"ручной ввод — {_ovm.ManualCount}");
            if (_ovm.OpenCount > 0) notes.Add($"не закрыты — {_ovm.OpenCount}");
            var tail = notes.Count > 0 ? $" Есть заметки: {string.Join(", ", notes)}." : "";
            SetEmpty(true, "IconCheckCircle", "Явных проблем нет",
                $"За выбранный период не найдено операций с нулевой или отсутствующей массой и разбалансом выше допуска {threshold}%.{tail}",
                "Показать все операции", "all");
            return;
        }

        string title;
        string desc;
        switch (filter)
        {
            case QueueFilter.ZeroMissing:
                title = "Нулей и операций без массы нет";
                desc = "За выбранный период у всех операций заполнены обе массы, и ни одна из них не равна нулю.";
                break;
            case QueueFilter.Imbalance:
                title = "Разбаланса выше допуска нет";
                desc = $"Расхождение масс по всем операциям периода — в пределах допуска {threshold}%.";
                break;
            case QueueFilter.Manual:
                title = "Операций с ручным вводом нет";
                desc = "Ни одна масса за период не задавалась вручную — используются только приборные значения.";
                break;
            case QueueFilter.Open:
                title = "Незакрытых операций нет";
                desc = "У всех операций за период заполнено время окончания.";
                break;
            default:
                title = "В очереди нет операций";
                desc = "Измените фильтр очереди, чтобы увидеть другие операции периода.";
                break;
        }
        var hasProblems = _ovm.AttentionCount > 0;
        SetEmpty(true, "IconCheckCircle", title, desc,
            hasProblems ? "Показать все проблемы" : "Показать все операции",
            hasProblems ? "attention" : "all");
    }

    private void SetEmpty(bool successTone, string iconKey, string title, string description, string? buttonText, string? buttonTag)
    {
        QueueEmptyIconTile.Background = successTone ? SoftSuccess : SoftMuted;
        QueueEmptyIcon.Foreground = successTone ? SuccessBrush : MutedBrush;
        QueueEmptyIcon.Data = Icon(iconKey);
        QueueEmptyTitle.Text = title;
        QueueEmptyText.Text = description;
        QueueEmptyButton.IsVisible = !string.IsNullOrEmpty(buttonText);
        QueueEmptyButtonText.Text = buttonText ?? "";
        QueueEmptyButton.Tag = buttonTag;
    }

    private void SetTile(Border tile, PathIcon icon, IBrush soft, IBrush strong, string iconKey)
    {
        tile.Background = soft;
        icon.Foreground = strong;
        icon.Data = Icon(iconKey);
    }

    /// <summary>Иконка из App-ресурсов (страница может ещё не быть в дереве при первом рендере).</summary>
    private static Geometry Icon(string key) =>
        Application.Current is { } app && app.TryFindResource(key, out var value) && value is Geometry geometry
            ? geometry
            : new StreamGeometry();

    private void UpdateWelcomeState()
    {
        if (WelcomeRoot is null) return;
        var enabled = !_vm.IsBusy;
        WelcomeFromDbButton.IsEnabled = enabled;
        WelcomeOpenFileButton.IsEnabled = enabled;
        WelcomeDemoButton.IsEnabled = enabled;
    }

    private void ScrollQueueToTop()
    {
        if (QueueScroll.Offset.Y > 0.5) QueueScroll.Offset = new Vector(0, 0);
    }

    private void ScrollToSelected()
    {
        if (!DataRoot.IsVisible) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm.SelectedRow is not { } selected || !DataRoot.IsVisible) return;
            var button = QueueList.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => ReferenceEquals(b.DataContext, selected));
            button?.BringIntoView();
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ обработчики

    private void Kpi_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<QueueFilter>(tag, out var filter)) return;
        _ovm.SetFilter(filter);
    }

    private void Chip_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<QueueFilter>(tag, out var filter)) return;
        _ovm.SetFilter(filter);
    }

    private void QueueEmptyButton_Click(object? sender, RoutedEventArgs e)
    {
        var filter = (QueueEmptyButton.Tag as string) switch
        {
            "all" => QueueFilter.All,
            "attention" => QueueFilter.Attention,
            _ => QueueFilter.Attention
        };
        _ovm.SetFilter(filter);
    }

    private void QueueRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OperationRow row }) _vm.SelectOperation(row);
    }

    private void OpenTable_Click(object? sender, RoutedEventArgs e) => _vm.Navigate(AppPage.Operations);

    private async void WelcomeFromDb_Click(object? sender, RoutedEventArgs e) => await SafeAsync(() => _vm.LoadFromDatabaseAsync());

    private async void WelcomeDemo_Click(object? sender, RoutedEventArgs e) => await SafeAsync(() => _vm.LoadDemoAsync());

    private async void WelcomeOpenFile_Click(object? sender, RoutedEventArgs e)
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
            AppLog.Error("OverviewPage action", ex);
            _vm.SetStatus("Ошибка: " + ex.GetBaseException().Message);
        }
    }
}
