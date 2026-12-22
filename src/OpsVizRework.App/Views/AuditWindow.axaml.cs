using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public sealed class AuditDisplayRow
{
    public string TimeText { get; init; } = "";
    public string OperationText { get; init; } = "";
    public string ActionType { get; init; } = "";
    public string UserName { get; init; } = "";
    public string ObjectId { get; init; } = "";
    public string Changeset { get; init; } = "";
    public string TransferId { get; init; } = "";
    public DateTime? ActionTime { get; init; }
}

public partial class AuditWindow : Window
{
    private List<AuditDisplayRow> _rows = new();
    private List<AuditEntry> _entries = new();

    public AuditWindow()
    {
        InitializeComponent();
        Grid.ItemsSource = _rows;
    }

    public void SetLoading(int markedCount)
    {
        HintText.Text = $"Загрузка журнала iomsdb.oms.Audit по {markedCount} отмеченным операциям…";
        ErrorBanner.IsVisible = false;
        CopyButton.IsEnabled = false;
        CsvButton.IsEnabled = false;
        SummaryText.Text = "";
        _rows = new List<AuditDisplayRow>();
        Grid.ItemsSource = _rows;
    }

    public void SetEntries(IReadOnlyList<AuditEntry> entries, IReadOnlyList<OperationRow> marked)
    {
        _entries = entries.ToList();
        var byUid = new Dictionary<string, OperationRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in marked)
        {
            var uid = row.Operation.Uid?.Trim('{', '}');
            if (!string.IsNullOrWhiteSpace(uid)) byUid[uid] = row;
        }
        _rows = entries.Select(e =>
        {
            var key = e.TransferId?.Trim('{', '}') ?? "";
            byUid.TryGetValue(key, out var op);
            return new AuditDisplayRow
            {
                TimeText = e.ActionTime?.ToString("dd.MM.yyyy HH:mm:ss") ?? "—",
                OperationText = op is null ? "" : $"{op.SourceName} → {op.ReceiverName}",
                ActionType = e.ActionType,
                UserName = e.UserName,
                ObjectId = e.ObjectId,
                Changeset = e.Changeset,
                TransferId = e.TransferId ?? "",
                ActionTime = e.ActionTime
            };
        }).ToList();
        Grid.ItemsSource = _rows;
        HintText.Text = $"Отмеченных операций: {marked.Count}; записей аудита: {entries.Count}. Показаны все поля oms.Audit; Changeset — внутреннее содержимое изменения.";
        SummaryText.Text = entries.Count == 0
            ? "Записей нет: операции никто не менял после создания (или для них не ведётся аудит)."
            : $"Записей: {entries.Count}. Если операцию не меняли — записей не будет.";
        CopyButton.IsEnabled = entries.Count > 0;
        CsvButton.IsEnabled = entries.Count > 0;
    }

    public void SetError(string message)
    {
        HintText.Text = "Не удалось загрузить аудит.";
        ErrorBanner.IsVisible = true;
        ErrorText.Text = message + "\n\nНужны права на чтение iomsdb.oms.Audit и доступ к базе I-OMS. Для файла/демо UID берутся из операций.";
        SummaryText.Text = "";
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join('\t', new[] { "Время", "Операция", "Действие", "Пользователь", "Объект", "Changeset", "UID" }));
            foreach (var r in _rows)
                sb.AppendLine(string.Join('\t', new[] { r.TimeText, r.OperationText, r.ActionType, r.UserName, r.ObjectId, r.Changeset, r.TransferId }.Select(Clean)));
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(sb.ToString());
                CopyButton.Content = "Скопировано";
            }
        }
        catch (Exception ex)
        {
            SetError("Не удалось скопировать: " + ex.Message);
        }
    }

    private async void Csv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await Dialogs.PickCsvSaveAsync(TopLevel.GetTopLevel(this), "audit_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") + ".csv");
            if (path is null) return;
            var headers = new[] { "TransferId", "ActionTime", "ActionType", "UserName", "ObjectId", "Changeset", "Operation" };
            var rows = new List<IReadOnlyList<string?>>();
            foreach (var r in _rows)
                rows.Add(new string?[] { r.TransferId, r.ActionTime?.ToString("dd.MM.yyyy HH:mm:ss"), r.ActionType, r.UserName, r.ObjectId, r.Changeset, r.OperationText });
            Csv.Write(path, headers, rows);
            HintText.Text = "Сохранено: " + path;
        }
        catch (Exception ex)
        {
            SetError("Не удалось сохранить CSV: " + ex.Message);
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private static string Clean(string? value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
