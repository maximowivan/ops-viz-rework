using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Views;

public partial class PeriodDialog : Window
{
    public PeriodDialog() : this(OperationalDay.Current(DateTime.Now)) { }

    public PeriodDialog(DateRange current)
    {
        InitializeComponent();
        FromDate.SelectedDate = new DateTimeOffset(current.From.Date);
        ToDate.SelectedDate = new DateTimeOffset(current.To.Date);
        FromTime.Text = current.From.ToString("HH:mm");
        ToTime.Text = current.To.ToString("HH:mm");
    }

    private void PresetShift_Click(object? sender, RoutedEventArgs e)
    {
        var r = OperationalDay.Current(DateTime.Now);
        FromDate.SelectedDate = new DateTimeOffset(r.From.Date);
        ToDate.SelectedDate = new DateTimeOffset(r.To.Date);
        FromTime.Text = "12:00";
        ToTime.Text = "12:00";
    }

    private void PresetDay_Click(object? sender, RoutedEventArgs e)
    {
        var day = (FromDate.SelectedDate?.Date ?? DateTime.Today).Date;
        FromDate.SelectedDate = new DateTimeOffset(day);
        ToDate.SelectedDate = new DateTimeOffset(day.AddDays(1));
        FromTime.Text = "00:00";
        ToTime.Text = "00:00";
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        var fromDate = FromDate.SelectedDate?.Date;
        var toDate = ToDate.SelectedDate?.Date;
        if (fromDate is null || toDate is null)
        {
            ShowError("Укажите обе даты.");
            return;
        }
        if (!TryParseTime(FromTime.Text, out var fromTime) || !TryParseTime(ToTime.Text, out var toTime))
        {
            ShowError("Время укажите в формате ЧЧ:ММ, например 12:00.");
            return;
        }
        var from = fromDate.Value.Date + fromTime;
        var to = toDate.Value.Date + toTime;
        if (to <= from)
        {
            ShowError("Конец периода должен быть позже начала.");
            return;
        }
        Close(new DateRange(from, to));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        var value = (text ?? "").Trim().Replace('.', ':');
        if (value.Length == 0) return false;
        if (value.Length <= 2 && int.TryParse(value, out var hour) && hour is >= 0 and <= 23)
        {
            time = TimeSpan.FromHours(hour);
            return true;
        }
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        var s = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], out s)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59 || s is < 0 or > 59) return false;
        time = new TimeSpan(h, m, s);
        return true;
    }
}

