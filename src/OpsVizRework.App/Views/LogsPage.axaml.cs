using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using OpsVizRework.Core.Logs;
using OpsVizRework.Services;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

/// <summary>
/// Вкладка «Логи»: список файлов журналов из папки (по умолчанию \\pioms\Log — log, log.txt,
/// log.txt.N…), просмотр содержимого выбранного файла и поиск по всем файлам (например, по UID
/// операции). Клик по результату открывает файл и прокручивает к найденной строке.
/// </summary>
public partial class LogsPage : UserControl
{
    private const string DefaultSearchHint = "Введите запрос и нажмите «Найти» (или Enter). Ищет по последним файлам: число — в поле «Файлов:», по умолчанию 1.";

    private static readonly IBrush MatchLineBrush = new SolidColorBrush(Color.Parse("#FFF7D6"));
    private static readonly IBrush TargetLineBrush = new SolidColorBrush(Color.Parse("#FFE08A"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Palette.Muted);
    private static readonly IBrush InkSoftBrush = new SolidColorBrush(Palette.InkSoft);
    private static readonly IBrush DangerBrush = new SolidColorBrush(Palette.Danger);

    private readonly MainViewModel _main;
    private readonly ObservableCollection<LogFileItem> _files = new();
    private readonly ObservableCollection<LogResultItem> _results = new();

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _openCts;
    private LogFileItem? _currentFile;
    private string _currentDirectory = "";
    private string _lastQuery = "";
    private bool _suppressFileSelection;
    private bool _suppressResultSelection;
    private bool _loadingDirectory;
    private bool _searching;
    private bool _initialized;
    private bool _syncingLimit;
    private int _openVersion;

    public LogsPage(MainViewModel vm)
    {
        _main = vm ?? throw new ArgumentNullException(nameof(vm));
        InitializeComponent();
        FileList.ItemsSource = _files;
        ResultsList.ItemsSource = _results;
        PathBox.Text = _main.LogsDirectory;
        _syncingLimit = true;
        try { FileLimitBox.Value = Math.Clamp(_main.LogsSearchFileLimit, 1, 100_000); }
        finally { _syncingLimit = false; }
        AttachedToVisualTree += (_, _) => EnsureLoaded();
    }

    /// <summary>Ctrl+F на вкладке «Логи» — фокус в поиск по содержимому.</summary>
    public void FocusSearch()
    {
        try
        {
            if (SearchBox.IsEffectivelyVisible)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            else
            {
                PathBox.Focus();
                PathBox.SelectAll();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Logs focus search", ex);
        }
    }

    private void EnsureLoaded()
    {
        if (_main.CurrentPage != AppPage.Logs || _loadingDirectory) return;
        _ = OpenDirectoryAsync(PathBox.Text, keepCurrentFile: _initialized);
    }

    // ------------------------------------------------------------------ папка и список файлов

    private async Task OpenDirectoryAsync(string? rawPath, bool keepCurrentFile)
    {
        if (_loadingDirectory) return;
        var dir = (rawPath ?? "").Trim().Trim('"');
        if (dir.Length == 0)
        {
            DirectoryStatusText.Foreground = DangerBrush;
            DirectoryStatusText.Text = "Укажите папку с логами.";
            return;
        }

        _loadingDirectory = true;
        UpdateButtons();
        DirectoryStatusText.Foreground = MutedBrush;
        DirectoryStatusText.Text = "Чтение списка файлов…";
        try
        {
            var infos = await Task.Run(() => LogFiles.List(dir));
            _currentDirectory = dir;
            PathBox.Text = dir;
            _main.SetLogsDirectory(dir);
            ClearSearchState(reloadFile: false);

            var previousName = keepCurrentFile ? _currentFile?.Info.Name : null;
            var items = infos.Select(i => new LogFileItem(i)).ToList();
            _suppressFileSelection = true;
            try
            {
                _files.Clear();
                foreach (var item in items) _files.Add(item);
            }
            finally
            {
                _suppressFileSelection = false;
            }

            FilesSummaryText.Text = items.Count == 0 ? "файлов нет" : $"{items.Count} {Plural(items.Count, "файл", "файла", "файлов")}";
            FilesEmptyText.IsVisible = items.Count == 0;
            FilesEmptyText.Text = "В папке нет файлов.";
            DirectoryStatusText.Text = $"Папка: {dir} · файлов: {items.Count}";
            _main.SetStatus($"Логи: {dir} — файлов {items.Count}.");

            if (items.Count == 0)
            {
                _currentFile = null;
                ClearViewer("В папке нет файлов.");
                _initialized = true;
                return;
            }

            var target = previousName is not null ? _files.FirstOrDefault(f => f.Info.Name == previousName) : null;
            target ??= _files[0];
            _suppressFileSelection = true;
            try { FileList.SelectedItem = target; }
            finally { _suppressFileSelection = false; }
            await OpenFileAsync(target, null);
            _initialized = true;
        }
        catch (Exception ex)
        {
            ClearSearchState(reloadFile: false);
            _currentFile = null;
            _currentDirectory = "";
            _files.Clear();
            FilesSummaryText.Text = "—";
            FilesEmptyText.IsVisible = true;
            FilesEmptyText.Text = "Папка недоступна.";
            DirectoryStatusText.Foreground = DangerBrush;
            DirectoryStatusText.Text = "Не удалось открыть папку: " + ex.GetBaseException().Message;
            _main.SetStatus("Логи: " + ex.GetBaseException().Message);
            ClearViewer("Файлы не загружены.");
        }
        finally
        {
            _loadingDirectory = false;
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        var busy = _loadingDirectory || _searching;
        RefreshButton.IsEnabled = !busy;
        SearchButton.IsEnabled = !busy && _files.Count > 0;
        ClearSearchButton.IsEnabled = !_loadingDirectory;
    }

    private async void ApplyPath_Click(object? sender, RoutedEventArgs e) =>
        await OpenDirectoryAsync(PathBox.Text, keepCurrentFile: false);

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var picked = await Dialogs.PickFolderAsync(TopLevel.GetTopLevel(this), "Выбрать папку с логами", PathBox.Text);
            if (string.IsNullOrWhiteSpace(picked)) return;
            PathBox.Text = picked;
            await OpenDirectoryAsync(picked, keepCurrentFile: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("Logs browse folder", ex);
            DirectoryStatusText.Foreground = DangerBrush;
            DirectoryStatusText.Text = "Не удалось выбрать папку: " + ex.GetBaseException().Message;
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        var dir = _currentDirectory.Length > 0 ? _currentDirectory : PathBox.Text;
        await OpenDirectoryAsync(dir, keepCurrentFile: true);
    }

    private void PathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = OpenDirectoryAsync(PathBox.Text, keepCurrentFile: false);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PathBox.Text = _currentDirectory.Length > 0 ? _currentDirectory : _main.LogsDirectory;
        }
    }

    private void FileList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFileSelection || _loadingDirectory) return;
        if (FileList.SelectedItem is LogFileItem item) _ = OpenFileAsync(item, null);
    }

    private async void ResultsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressResultSelection) return;
        if (ResultsList.SelectedItem is not LogResultItem result) return;
        await OpenResultAsync(result);
    }

    private async Task OpenResultAsync(LogResultItem result)
    {
        var file = _files.FirstOrDefault(f => string.Equals(f.Info.FullPath, result.FullPath, StringComparison.OrdinalIgnoreCase))
                   ?? _files.FirstOrDefault(f => string.Equals(f.Info.Name, result.FileName, StringComparison.OrdinalIgnoreCase));
        if (file is null) return;
        _suppressFileSelection = true;
        try { FileList.SelectedItem = file; }
        finally { _suppressFileSelection = false; }
        await OpenFileAsync(file, result.LineNumber);
    }

    // ------------------------------------------------------------------ просмотр файла

    private void ClearViewer(string message)
    {
        _openCts?.Cancel();
        LineList.ItemsSource = null;
        LineList.IsVisible = false;
        ViewerEmptyText.Text = message;
        ViewerEmptyText.IsVisible = true;
        FileTitleText.Text = _currentFile is not null ? _currentFile.Name : "Файл не выбран";
        FileMetaText.Text = _currentFile is not null ? $"{_currentFile.ModifiedText} · {_currentFile.SizeText}" : "";
    }

    private async Task OpenFileAsync(LogFileItem item, int? targetLine)
    {
        _openCts?.Cancel();
        _openCts?.Dispose();
        _openCts = new CancellationTokenSource();
        var token = _openCts.Token;
        var version = ++_openVersion;
        _currentFile = item;
        FileTitleText.Text = item.Name;
        FileMetaText.Text = $"{item.ModifiedText} · {item.SizeText} · загрузка…";
        ViewerEmptyText.IsVisible = false;
        ViewerEmptyText.Text = "Выберите файл слева, чтобы посмотреть его содержимое.";
        LineList.IsVisible = false;

        try
        {
            var path = item.Info.FullPath;
            var (text, encoding) = await Task.Run(() =>
            {
                var content = LogFiles.ReadAllText(path, out var enc);
                return (content, enc);
            }, token);
            if (token.IsCancellationRequested || version != _openVersion) return;

            var lines = LogFiles.SplitLines(text);
            var tokens = _lastQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var items = new List<LogLineItem>(lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var isMatch = tokens.Length > 0 && tokens.All(t => line.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
                var isTarget = targetLine.HasValue && i + 1 == targetLine.Value;
                var background = isTarget ? TargetLineBrush : isMatch ? MatchLineBrush : Brushes.Transparent;
                items.Add(new LogLineItem
                {
                    Number = i + 1,
                    NumberText = (i + 1).ToString(CultureInfo.InvariantCulture),
                    Text = line,
                    Background = background
                });
            }

            if (token.IsCancellationRequested || version != _openVersion) return;
            LineList.ItemsSource = items;
            FileMetaText.Text = $"{item.ModifiedText} · {item.SizeText} · {encoding} · строк: {items.Count}";
            ViewerEmptyText.IsVisible = items.Count == 0;
            ViewerEmptyText.Text = "Файл пуст.";
            LineList.IsVisible = items.Count > 0;
            if (items.Count == 0) return;

            var targetIndex = targetLine is > 0 && targetLine <= items.Count ? targetLine.Value - 1 : -1;
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested || version != _openVersion) return;
                try
                {
                    if (targetIndex >= 0)
                    {
                        LineList.SelectedIndex = targetIndex;
                        LineList.ScrollIntoView(targetIndex);
                    }
                    else
                    {
                        LineList.SelectedIndex = -1;
                        LineList.ScrollIntoView(0);
                    }
                }
                catch
                {
                    // прокрутка не критична
                }
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
            // файл переключили, пока он читался
        }
        catch (Exception ex)
        {
            if (version != _openVersion) return;
            LineList.IsVisible = false;
            LineList.ItemsSource = null;
            ViewerEmptyText.Text = "Не удалось прочитать файл: " + ex.GetBaseException().Message;
            ViewerEmptyText.IsVisible = true;
            FileMetaText.Text = $"{item.ModifiedText} · {item.SizeText}";
        }
    }

    // ------------------------------------------------------------------ поиск по содержимому

    private async void Search_Click(object? sender, RoutedEventArgs e) => await RunSearchAsync();

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = RunSearchAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_searching)
            {
                try { _searchCts?.Cancel(); } catch { /* уже завершён */ }
            }
            else if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                ClearSearch();
            }
        }
    }

    private void ClearSearch_Click(object? sender, RoutedEventArgs e) => ClearSearch();

    private void ClearSearch()
    {
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
        ClearSearchState(reloadFile: true);
    }

    private void ClearSearchState(bool reloadFile)
    {
        try { _searchCts?.Cancel(); } catch { /* уже завершён */ }
        _searchCts?.Dispose();
        _searchCts = null;
        _searching = false;
        _lastQuery = "";
        _suppressResultSelection = true;
        try
        {
            _results.Clear();
            ResultsList.SelectedItem = null;
        }
        finally
        {
            _suppressResultSelection = false;
        }
        ResultsCard.IsVisible = false;
        ResultsEmptyText.IsVisible = false;
        ResultsList.IsVisible = false;
        ResultsSummaryText.Text = "";
        foreach (var f in _files) f.MatchCount = 0;
        SearchStatusText.Foreground = MutedBrush;
        SearchStatusText.Text = DefaultSearchHint;
        UpdateButtons();
        if (reloadFile && _currentFile is not null) _ = OpenFileAsync(_currentFile, null);
    }

    private void FileLimitBox_ValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_syncingLimit) return;
        var value = FileLimitBox.Value.HasValue
            ? (int)Math.Clamp(FileLimitBox.Value.Value, 1, 100_000)
            : _main.LogsSearchFileLimit;
        _main.SetLogsSearchFileLimit(value);
    }

    private int GetFileLimit()
    {
        if (FileLimitBox.Value.HasValue)
            return (int)Math.Clamp(FileLimitBox.Value.Value, 1, 100_000);
        return Math.Clamp(_main.LogsSearchFileLimit, 1, 100_000);
    }

    private async Task RunSearchAsync()
    {
        var query = (SearchBox.Text ?? "").Trim();
        if (query.Length == 0)
        {
            ClearSearch();
            return;
        }
        if (_files.Count == 0)
        {
            SearchStatusText.Foreground = DangerBrush;
            SearchStatusText.Text = "Нет файлов для поиска — откройте папку с логами.";
            return;
        }

        try { _searchCts?.Cancel(); } catch { /* уже завершён */ }
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var cts = _searchCts;
        var token = cts.Token;

        _searching = true;
        _lastQuery = query;
        UpdateButtons();
        ResultsCard.IsVisible = true;
        _suppressResultSelection = true;
        try
        {
            _results.Clear();
            ResultsList.SelectedItem = null;
        }
        finally
        {
            _suppressResultSelection = false;
        }
        ResultsEmptyText.IsVisible = false;
        ResultsList.IsVisible = false;
        ResultsSummaryText.Text = "";
        SearchStatusText.Foreground = MutedBrush;
        SearchStatusText.Text = "Поиск по файлам…";
        foreach (var f in _files) f.MatchCount = 0;

        try
        {
            var allFiles = _files.ToList();
            var limit = GetFileLimit();
            var candidates = allFiles.Take(limit).ToList();
            var files = candidates.Select(f => f.Info).ToList();
            var totalFiles = allFiles.Count;
            var result = await Task.Run(() => LogFiles.Search(files, query, LogFiles.DefaultMaxMatches, token,
                (done, total) => Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested && _searching)
                        SearchStatusText.Text = $"Поиск… обработано файлов: {done} из {total}";
                })), token);
            if (token.IsCancellationRequested) return;

            var byFile = result.Matches
                .GroupBy(m => m.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var f in _files) f.MatchCount = byFile.TryGetValue(f.Info.FullPath, out var count) ? count : 0;

            _suppressResultSelection = true;
            try
            {
                foreach (var match in result.Matches)
                {
                    _results.Add(new LogResultItem
                    {
                        FileName = match.FileName,
                        FullPath = match.FullPath,
                        LineNumber = match.LineNumber,
                        Text = match.Line
                    });
                }
            }
            finally
            {
                _suppressResultSelection = false;
            }

            var matchedText = $"{result.Matches.Count} {Plural(result.Matches.Count, "совпадение", "совпадения", "совпадений")}" +
                              (result.Truncated ? $" (показаны первые {result.Matches.Count})" : "") +
                              $" · проверено файлов: {result.FilesScanned} из {totalFiles}" +
                              (candidates.Count < totalFiles ? $" (последние {candidates.Count})" : "") +
                              $" · с совпадениями: {result.MatchedFiles}";
            ResultsSummaryText.Text = matchedText;
            ResultsEmptyText.Text = result.Matches.Count == 0
                ? (result.SkippedFiles > 0 ? "Ничего не найдено (часть файлов не удалось прочитать)." : "Ничего не найдено.")
                : "";
            ResultsEmptyText.IsVisible = result.Matches.Count == 0;
            ResultsList.IsVisible = result.Matches.Count > 0;
            SearchStatusText.Foreground = result.Matches.Count > 0 ? InkSoftBrush : MutedBrush;
            SearchStatusText.Text = result.Matches.Count > 0
                ? $"Найдено совпадений: {result.Matches.Count}{(result.Truncated ? " (достигнут лимит)" : "")}. Проверено файлов: {result.FilesScanned} из {totalFiles}{(candidates.Count < totalFiles ? $" (последние {candidates.Count})" : "")}. Нажмите на результат, чтобы открыть файл на этой строке."
                : $"Ничего не найдено. Проверено файлов: {result.FilesScanned} из {totalFiles}{(candidates.Count < totalFiles ? $" (последние {candidates.Count})" : "")}. Измените запрос, увеличьте число файлов или проверьте папку.";
            _main.SetStatus(result.Matches.Count > 0
                ? $"Логи: поиск «{query}» — совпадений {result.Matches.Count}."
                : $"Логи: поиск «{query}» — ничего не найдено.");

            if (result.Matches.Count > 0)
            {
                _suppressResultSelection = true;
                try { ResultsList.SelectedIndex = 0; }
                finally { _suppressResultSelection = false; }
                await OpenResultAsync(_results[0]);
            }
        }
        catch (OperationCanceledException)
        {
            SearchStatusText.Foreground = MutedBrush;
            SearchStatusText.Text = "Поиск отменён.";
        }
        catch (Exception ex)
        {
            SearchStatusText.Foreground = DangerBrush;
            SearchStatusText.Text = "Ошибка поиска: " + ex.GetBaseException().Message;
        }
        finally
        {
            _searching = false;
            UpdateButtons();
        }
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var mod100 = Math.Abs(n) % 100;
        var mod10 = mod100 % 10;
        if (mod100 is >= 11 and <= 14) return many;
        if (mod10 == 1) return one;
        if (mod10 is >= 2 and <= 4) return few;
        return many;
    }
}
