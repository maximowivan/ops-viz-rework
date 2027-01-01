using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OpsVizRework.Core.Config;
using OpsVizRework.Core.Models;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class MainWindow : Window
{
    public static MainWindow? Current { get; private set; }

    private readonly MainViewModel _vm = new();
    private readonly OperationsPage _operations;
    private readonly SchemaPage _schema;
    private readonly TrendsPage _trends;
    private readonly LogsPage _logs;
    private readonly InspectorView _inspector;
    private Window? _helpWindow;
    private AuditWindow? _auditWindow;

    public MainWindow()
    {
        InitializeComponent();
        Current = this;
        DataContext = _vm;

        _operations = new OperationsPage(_vm);
        _schema = new SchemaPage(_vm);
        _trends = new TrendsPage(_vm);
        _logs = new LogsPage(_vm);
        _inspector = new InspectorView(_vm);
        InspectorContent.Content = _inspector;

        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.StatusText):
                    StatusLabel.Text = _vm.StatusText;
                    break;
                case nameof(MainViewModel.IsBusy):
                    BusyBar.IsVisible = _vm.IsBusy;
                    RefreshDbButton.IsEnabled = !_vm.IsBusy;
                    OpenFileButton.IsEnabled = !_vm.IsBusy;
                    DemoButton.IsEnabled = !_vm.IsBusy;
                    BusyBar.IsIndeterminate = _vm.IsBusy;
                    break;
                case nameof(MainViewModel.IsInspectorVisible):
                    UpdateInspectorVisibility();
                    break;
                case nameof(MainViewModel.Settings):
                case nameof(MainViewModel.Snapshot):
                case nameof(MainViewModel.IsDemo):
                    UpdateHeader();
                    break;
                case nameof(MainViewModel.PeriodText):
                    PeriodLabel.Text = _vm.PeriodText;
                    break;
            }
        };
        _vm.PageChanged += ShowCurrentPage;
        _vm.DataChanged += UpdateHeader;
        _vm.ErrorOccurred += async (title, details) =>
        {
            try
            {
                var dialog = new ErrorDialog(title, details);
                await dialog.ShowDialog(this);
            }
            catch (Exception ex)
            {
                AppLog.Error("ErrorDialog", ex);
            }
        };

        KeyDown += OnGlobalKeyDown;
        Opened += async (_, _) =>
        {
            AppLog.Info("MainWindow opened");
            ShowCurrentPage();
            UpdateHeader();
            if (AppOptions.StartWithDemo)
            {
                await _vm.LoadDemoAsync();
                return;
            }
            var last = _vm.Settings.LastFilePath;
            if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
            {
                await _vm.LoadFileAsync(last);
            }
            else
            {
                _vm.SetStatus("Готово. Загрузите операции из базы, откройте файл или демо-набор.");
            }
        };
        Closing += (_, _) => AppLog.Info("MainWindow closing");
    }

    private void ShowCurrentPage()
    {
        switch (_vm.CurrentPage)
        {
            case AppPage.Operations:
                PageHost.Content = _operations;
                break;
            case AppPage.Schema:
                PageHost.Content = _schema;
                break;
            case AppPage.Trends:
                PageHost.Content = _trends;
                break;
            case AppPage.Logs:
                PageHost.Content = _logs;
                break;
        }
        NavOperations.Classes.Set("active", _vm.CurrentPage == AppPage.Operations);
        NavSchema.Classes.Set("active", _vm.CurrentPage == AppPage.Schema);
        NavTrends.Classes.Set("active", _vm.CurrentPage == AppPage.Trends);
        NavLogs.Classes.Set("active", _vm.CurrentPage == AppPage.Logs);
        UpdateInspectorVisibility();
    }

    private void UpdateInspectorVisibility()
    {
        InspectorHost.IsVisible = _vm.IsInspectorVisible;
    }

    private void UpdateHeader()
    {
        PeriodLabel.Text = _vm.PeriodText;
        SourceLabel.Text = _vm.SourceTitle;
        SourceSubtitle.Text = _vm.SourceSubtitle;
        DemoBadge.IsVisible = _vm.IsDemo;
        SourceDot.Fill = _vm.IsDemo
            ? Avalonia.Media.Brush.Parse("#F2B441")
            : _vm.IsDatabase
                ? Avalonia.Media.Brush.Parse("#4ED6B8")
                : _vm.IsFile
                    ? Avalonia.Media.Brush.Parse("#7FB7FF")
                    : Avalonia.Media.Brush.Parse("#7A8B99");
        Title = _vm.IsDemo ? "OperationOMSViewer — демо-набор" : "OperationOMSViewer — разбор операций";
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            _ = _vm.LoadFromDatabaseAsync();
        }
        else if (e.Key == Key.O && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = OpenFileAsync();
        }
        else if (e.Key == Key.F1)
        {
            e.Handled = true;
            OpenHelp();
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            FocusSearch();
        }
    }

    private void FocusSearch()
    {
        if (_vm.CurrentPage == AppPage.Operations) _operations.FocusSearch();
        else if (_vm.CurrentPage == AppPage.Schema) _schema.FocusSearch();
        else if (_vm.CurrentPage == AppPage.Trends) _trends.FocusSearch();
        else if (_vm.CurrentPage == AppPage.Logs) _logs.FocusSearch();
    }

    private void NavOperations_Click(object? sender, RoutedEventArgs e) => _vm.Navigate(AppPage.Operations);
    private void NavSchema_Click(object? sender, RoutedEventArgs e) => _vm.Navigate(AppPage.Schema);
    private void NavTrends_Click(object? sender, RoutedEventArgs e) => _vm.Navigate(AppPage.Trends);
    private void NavLogs_Click(object? sender, RoutedEventArgs e) => _vm.Navigate(AppPage.Logs);

    private void PrevDay_Click(object? sender, RoutedEventArgs e) => _vm.ShiftPeriod(-1);
    private void NextDay_Click(object? sender, RoutedEventArgs e) => _vm.ShiftPeriod(1);
    private void Today_Click(object? sender, RoutedEventArgs e) => _vm.SetCurrentOperationalDay();

    private async void Period_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new PeriodDialog(_vm.Period);
            var result = await dialog.ShowDialog<DateRange?>(this);
            if (result is { } range) _vm.ApplyPeriod(range);
        }
        catch (Exception ex)
        {
            AppLog.Error("Period dialog", ex);
        }
    }

    private async void RefreshDb_Click(object? sender, RoutedEventArgs e) => await _vm.LoadFromDatabaseAsync();

    private async void OpenFile_Click(object? sender, RoutedEventArgs e) => await OpenFileAsync();

    private async Task OpenFileAsync()
    {
        var path = await Dialogs.PickOperationsFileAsync(TopLevel.GetTopLevel(this));
        if (path is not null) await _vm.LoadFileAsync(path);
    }

    private async void Demo_Click(object? sender, RoutedEventArgs e) => await _vm.LoadDemoAsync();

    private void Settings_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var window = new SettingsWindow(_vm);
            window.Show(this);
            window.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("Settings window", ex);
        }
    }

    private void Help_Click(object? sender, RoutedEventArgs e) => OpenHelp();

    private void OpenHelp()
    {
        if (_helpWindow is not null)
        {
            _helpWindow.Activate();
            return;
        }
        _helpWindow = new HelpWindow();
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        _helpWindow.Show(this);
        _helpWindow.Activate();
    }

    /// <summary>Батч-аудит по отмеченным операциям (вызывается со страницы «Операции»).</summary>
    public async Task ShowAuditForMarkedAsync()
    {
        var marked = _vm.MarkedOperations();
        if (marked.Count == 0)
        {
            _vm.SetStatus("Нет отмеченных операций: отметьте операции в таблице.");
            return;
        }
        if (_auditWindow is not null)
        {
            _auditWindow.Activate();
            return;
        }
        _auditWindow = new AuditWindow();
        _auditWindow.Closed += (_, _) => _auditWindow = null;
        _auditWindow.Show(this);
        _auditWindow.SetLoading(marked.Count);
        try
        {
            var entries = await _vm.LoadAuditForMarkedAsync();
            _auditWindow.SetEntries(entries, marked);
        }
        catch (Exception ex)
        {
            _auditWindow.SetError(ex.GetBaseException().Message);
        }
    }
}
