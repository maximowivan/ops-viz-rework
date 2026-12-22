using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpsVizRework.Core.Export;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

/// <summary>
/// Правая карточка «Разбор операции». Вся логика состояния — в
/// <see cref="InspectorViewModel"/>; здесь только системные действия (буфер обмена,
/// диалоги сохранения) и прокрутка карточки наверх при смене операции.
/// </summary>
public partial class InspectorView : UserControl
{
    private readonly MainViewModel _vm;
    private readonly InspectorViewModel _inspector;

    public InspectorView(MainViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        InitializeComponent();
        _inspector = new InspectorViewModel(vm);
        DataContext = _inspector;
        _inspector.ScrollToTopRequested += () =>
        {
            try
            {
                this.FindControl<ScrollViewer>("InspectorScroll")?.SetCurrentValue(ScrollViewer.OffsetProperty, new Vector(0, 0));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Inspector: не удалось прокрутить карточку наверх — " + ex.GetBaseException().Message);
            }
        };
    }

    // ---------------------------------------------------------------- закрытие и действия

    private void Close_Click(object? sender, RoutedEventArgs e) => _vm.SelectOperation(null);

    private async void ReadPi_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _inspector.ReadPiAsync();
        }
        catch (Exception ex)
        {
            // ReadPiAsync перехватывает всё сам; это лишь страховка от неожиданного сбоя обработчика.
            AppLog.Error("Inspector: ReadPi_Click", ex);
            _inspector.ShowError("Не удалось выполнить чтение PI: " + ex.GetBaseException().Message);
        }
    }

    private void CancelPi_Click(object? sender, RoutedEventArgs e) => _inspector.CancelPiRead();

    private void Trend_Click(object? sender, RoutedEventArgs e) => _inspector.OpenCurrentTrend(false);

    private void RelatedTrend_Click(object? sender, RoutedEventArgs e) => _inspector.OpenCurrentTrend(true);

    private void BannerClose_Click(object? sender, RoutedEventArgs e) => _inspector.DismissBanner();

    // ---------------------------------------------------------------- копирование

    private async void CopyUid_Click(object? sender, RoutedEventArgs e)
    {
        if (!_inspector.HasUid) return;
        var uid = _inspector.UidText;
        await CopyTextAsync(uid, "UID скопирован в буфер обмена", $"UID операции {uid} скопирован в буфер обмена.");
    }

    private async void CopyTag_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SideCard side || string.IsNullOrWhiteSpace(side.TagText)) return;
        var tag = side.TagText;
        await CopyTextAsync(tag, "Тег скопирован в буфер обмена", $"Тег «{tag}» скопирован в буфер обмена.");
    }

    private async void CopyReport_Click(object? sender, RoutedEventArgs e)
    {
        _inspector.DismissBanner();
        var markdown = _inspector.BuildReportMarkdown();
        if (string.IsNullOrEmpty(markdown)) return;
        await CopyTextAsync(markdown, "Разбор скопирован в буфер обмена (Markdown)", "Разбор операции скопирован в буфер обмена — можно вставлять в заявку.");
    }

    private async Task CopyTextAsync(string text, string toast, string status)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                _inspector.ShowError("Буфер обмена недоступен в этой системе.");
                return;
            }
            await clipboard.SetTextAsync(text);
            _inspector.DismissBanner();
            _inspector.Notify(toast);
            _vm.SetStatus(status);
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: не удалось скопировать в буфер обмена", ex);
            _inspector.ShowError("Не удалось скопировать в буфер обмена: " + ex.GetBaseException().Message);
            _vm.SetStatus("Ошибка копирования в буфер обмена: " + ex.GetBaseException().Message);
        }
    }

    // ---------------------------------------------------------------- сохранение файлов

    private async void SaveReport_Click(object? sender, RoutedEventArgs e)
    {
        _inspector.DismissBanner();
        try
        {
            var markdown = _inspector.BuildReportMarkdown();
            if (string.IsNullOrEmpty(markdown)) return;
            var path = await Dialogs.PickMarkdownSaveAsync(TopLevel.GetTopLevel(this), _inspector.SuggestedReportName);
            if (string.IsNullOrWhiteSpace(path)) return;
            await File.WriteAllTextAsync(path, markdown, new UTF8Encoding(false));
            _inspector.Notify("Отчёт .md сохранён");
            _vm.SetStatus("Отчёт .md сохранён: " + path);
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: не удалось сохранить отчёт .md", ex);
            _inspector.ShowError("Не удалось сохранить отчёт .md: " + ex.GetBaseException().Message);
            _vm.SetStatus("Ошибка сохранения отчёта: " + ex.GetBaseException().Message);
        }
    }

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e)
    {
        _inspector.DismissBanner();
        var row = _inspector.CurrentRow;
        if (row is null) return;
        try
        {
            var path = await Dialogs.PickCsvSaveAsync(TopLevel.GetTopLevel(this), _inspector.SuggestedCsvName);
            if (string.IsNullOrWhiteSpace(path)) return;
            OperationsCsv.Write(path, new[] { row.Operation });
            _inspector.Notify("CSV операции сохранён");
            _vm.SetStatus("CSV операции сохранён: " + path);
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: не удалось сохранить CSV операции", ex);
            _inspector.ShowError("Не удалось сохранить CSV операции: " + ex.GetBaseException().Message);
            _vm.SetStatus("Ошибка экспорта CSV: " + ex.GetBaseException().Message);
        }
    }

    // ---------------------------------------------------------------- подсказки, связи, аудит

    private void SuggestionTrend_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InspectorSuggestionItem item)
            _inspector.OpenTrendForSuggestion(item);
    }

    private void RelatedOp_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InspectorRelatedOpItem item)
            _inspector.SelectRelatedOperation(item);
    }

    private void ShowInOperations_Click(object? sender, RoutedEventArgs e) => _inspector.ShowInOperations();

    private void ToggleRelated_Click(object? sender, RoutedEventArgs e) => _inspector.ToggleRelated();

    private void MoreTags_Click(object? sender, RoutedEventArgs e) => _inspector.ShowAllRelatedTags();

    private void MoreOps_Click(object? sender, RoutedEventArgs e) => _inspector.ShowAllRelatedOps();

    private async void AuditAction_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _inspector.LoadAuditAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Inspector: AuditAction_Click", ex);
            _inspector.ShowError("Не удалось загрузить аудит: " + ex.GetBaseException().Message);
        }
    }
}
