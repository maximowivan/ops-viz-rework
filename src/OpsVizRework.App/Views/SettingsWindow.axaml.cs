using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Pi;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;

    public SettingsWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        LoadFields(_vm.CloneSettings());
        DataDirText.Text = "Папка данных: " + AppPaths.DataDirectory;
    }

    private void LoadFields(AppSettings s)
    {
        ThresholdBox.Text = s.DivergenceThresholdPct.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"));
        StaleBox.Text = s.StaleAfterMinutes.ToString(CultureInfo.InvariantCulture);
        PiServerBox.Text = s.PiServer;
        ConnectionBox.Text = s.ConnectionString ?? "";
        GroupParallelCheck.IsChecked = s.GroupParallel;
        ShowLabelsCheck.IsChecked = s.ShowEdgeLabels;
        ChainHighlightCheck.IsChecked = s.ChainHighlight;
        ErrorText.IsVisible = false;
    }

    private static double? ParseDouble(string? text)
    {
        var t = (text ?? "").Trim().Replace(" ", "").Replace("\u00A0", "");
        if (t.Length == 0) return null;
        if (double.TryParse(t, NumberStyles.Any, CultureInfo.GetCultureInfo("ru-RU"), out var v)) return v;
        if (double.TryParse(t.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
        return null;
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        var threshold = ParseDouble(ThresholdBox.Text);
        if (threshold is null || threshold < 0 || threshold > 1000)
        {
            ShowError("Допуск укажите числом от 0 до 1000 (например, 5 или 5,5).");
            return;
        }
        if (!int.TryParse((StaleBox.Text ?? "").Trim(), out var stale) || stale < 1 || stale > 1440)
        {
            ShowError("Устаревание укажите целым числом минут от 1 до 1440.");
            return;
        }
        var pi = (PiServerBox.Text ?? "").Trim();
        if (pi.Length == 0)
        {
            ShowError("Укажите сервер PI (например, 10.1.1.30).");
            return;
        }
        var cs = (ConnectionBox.Text ?? "").Trim();
        var updated = _vm.CloneSettings();
        updated.DivergenceThresholdPct = threshold.Value;
        updated.StaleAfterMinutes = stale;
        updated.PiServer = pi;
        updated.ConnectionString = cs.Length == 0 ? null : cs;
        updated.GroupParallel = GroupParallelCheck.IsChecked == true;
        updated.ShowEdgeLabels = ShowLabelsCheck.IsChecked == true;
        updated.ChainHighlight = ChainHighlightCheck.IsChecked == true;
        _vm.UpdateSettings(updated);
        Close();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    private void ResetDefaults_Click(object? sender, RoutedEventArgs e)
    {
        ThresholdBox.Text = AppSettings.DefaultThresholdPct.ToString(CultureInfo.GetCultureInfo("ru-RU"));
        StaleBox.Text = AppSettings.DefaultStaleMinutes.ToString(CultureInfo.InvariantCulture);
        PiServerBox.Text = "10.1.1.30";
        ConnectionBox.Text = "";
        GroupParallelCheck.IsChecked = false;
        ShowLabelsCheck.IsChecked = true;
        ChainHighlightCheck.IsChecked = true;
        ErrorText.IsVisible = false;
    }

    private async void TestDb_Click(object? sender, RoutedEventArgs e)
    {
        TestDbButton.IsEnabled = false;
        DbStatusText.Text = "Проверяю…";
        try
        {
            var effective = _vm.Settings.ResolveConnectionString(out var source);
            var fromSqlFile = source.StartsWith("sql.txt", StringComparison.Ordinal);
            var raw = fromSqlFile ? effective : (ConnectionBox.Text ?? "").Trim();
            if (raw.Length == 0) raw = SqlTransferLoader.DefaultConnectionString;
            var normalized = SqlTransferLoader.NormalizeConnectionString(raw);
            var result = await Task.Run(() =>
            {
                var sb = new StringBuilder();
                var ok = false;
                try
                {
                    SqlTransferLoader.TestConnection(normalized);
                    sb.Append("SqlClient: OK");
                    try
                    {
                        var ver = SqlTransferLoader.QueryServerVersion(normalized).Replace(Environment.NewLine, " ").Trim();
                        if (ver.Length > 0) sb.Append(" (").Append(ver.Length > 70 ? ver[..70] + "…" : ver).Append(')');
                    }
                    catch { /* версия не критична */ }
                    ok = true;
                }
                catch (Exception ex)
                {
                    sb.Append("SqlClient: ").Append(ex.GetBaseException().Message);
                }
                try
                {
                    SqlTransferLoader.TestOleDbConnection(normalized);
                    sb.Append(" · OLE DB: OK");
                    ok = true;
                }
                catch (Exception ex)
                {
                    sb.Append(" · OLE DB: ").Append(ex.GetBaseException().Message);
                }
                return (ok, sb.ToString());
            });
            DbStatusText.Text = result.Item2 + (fromSqlFile ? " · используется " + source : "");
            DbStatusText.Foreground = result.ok
                ? new Avalonia.Media.SolidColorBrush(Palette.Success)
                : new Avalonia.Media.SolidColorBrush(Palette.Danger);
        }
        catch (Exception ex)
        {
            DbStatusText.Text = "Ошибка проверки: " + ex.Message;
        }
        finally
        {
            TestDbButton.IsEnabled = true;
        }
    }

    private async void TestPi_Click(object? sender, RoutedEventArgs e)
    {
        TestPiButton.IsEnabled = false;
        PiStatusText.Text = "Проверяю PI…";
        try
        {
            var server = (PiServerBox.Text ?? "").Trim();
            if (server.Length == 0) server = "10.1.1.30";
            var text = await Task.Run(() => PiAccess.Probe(server));
            PiStatusText.Text = text.Replace(Environment.NewLine, " ").Trim();
        }
        catch (Exception ex)
        {
            PiStatusText.Text = "Ошибка проверки PI: " + ex.GetBaseException().Message;
        }
        finally
        {
            TestPiButton.IsEnabled = true;
        }
    }

    private async void Diagnostics_Click(object? sender, RoutedEventArgs e)
    {
        DiagnosticsButton.IsEnabled = false;
        try
        {
            var path = await Task.Run(() => AppDiagnostics.SaveReport());
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
            var dialog = new ErrorDialog("Диагностика сохранена", "Файл: " + path + Environment.NewLine + Environment.NewLine + text);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось собрать диагностику: " + ex.Message);
        }
        finally
        {
            DiagnosticsButton.IsEnabled = true;
        }
    }

    private void OpenData_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", AppPaths.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("Не удалось открыть папку данных: " + ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
