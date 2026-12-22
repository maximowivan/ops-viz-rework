using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Core.Models;

namespace OpsVizRework.ViewModels;

/// <summary>Фильтр по статусу на странице «Операции».</summary>
public enum OperationsStatusFilter
{
    All,
    Attention,
    ZeroMissing,
    Imbalance,
    Manual,
    Open,
    Marked
}

/// <summary>
/// Состояние страницы «Операции смены»: поиск, фильтр по статусу и продукту,
/// отфильтрованная коллекция для DataGrid и счётчики. Сортировку выполняет сам
/// DataGrid (SortMemberPath), коллекция <see cref="View"/> при этом не подменяется —
/// меняется только её содержимое, поэтому выбранная сортировка сохраняется.
/// </summary>
public sealed class OperationsViewModel : ObservableObject
{
    public const string AllProducts = "Все продукты";

    private readonly MainViewModel _vm;
    private readonly List<OperationRow> _baseRows = new();
    private string _search = "";
    private OperationsStatusFilter _status = OperationsStatusFilter.All;
    private string _selectedProduct = AllProducts;
    private bool _updatingOptions;

    public OperationsViewModel(MainViewModel vm)
    {
        _vm = vm;
        _vm.DataChanged += OnDataChanged;
        _vm.MarksChanged += OnMarksChanged;
        RebuildProducts();
        ApplyFilters(raiseChanged: false);
    }

    /// <summary>Отфильтрованные строки в порядке, который задаёт DataGrid (или исходный порядок по времени начала).</summary>
    public ObservableCollection<OperationRow> View { get; } = new();
    public ObservableCollection<string> ProductChoices { get; } = new();

    public string Search => _search;
    public OperationsStatusFilter Status => _status;
    public string SelectedProduct
    {
        get => _selectedProduct;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? AllProducts : value!;
            if (_selectedProduct == next) return;
            _selectedProduct = next;
            OnPropertyChanged();
            if (!_updatingOptions) ApplyFilters();
        }
    }

    public int TotalCount { get; private set; }
    public int ShownCount { get; private set; }
    /// <summary>Отмечено операций в текущем периоде (сколько попадёт в батч-действия).</summary>
    public int MarkedCount { get; private set; }
    /// <summary>Есть ли вообще отметки среди загруженных строк (для «Снять отметки»).</summary>
    public bool AnyMarks { get; private set; }

    // Счётчики чипов под текущим поиском/продуктом.
    public int CountAll { get; private set; }
    public int CountAttention { get; private set; }
    public int CountZeroMissing { get; private set; }
    public int CountImbalance { get; private set; }
    public int CountManual { get; private set; }
    public int CountOpen { get; private set; }
    public int CountMarked { get; private set; }

    public bool HasActiveFilters =>
        _search.Length > 0 || _status != OperationsStatusFilter.All || !string.Equals(_selectedProduct, AllProducts, StringComparison.Ordinal);

    /// <summary>Есть ли операции в текущем периоде (не пустой ли снимок).</summary>
    public bool HasPeriodOperations => TotalCount > 0;

    /// <summary>Состояние пересчитано: пора обновить счётчики, чипы, пустые состояния и кнопки.</summary>
    public event Action? StateChanged;

    public void SetSearch(string? text)
    {
        var next = (text ?? "").Trim();
        if (_search == next) return;
        _search = next;
        OnPropertyChanged(nameof(Search));
        ApplyFilters();
    }

    public void SetStatus(OperationsStatusFilter status)
    {
        if (_status == status) return;
        _status = status;
        ApplyFilters();
    }

    public void ResetFilters()
    {
        _search = "";
        _status = OperationsStatusFilter.All;
        _updatingOptions = true;
        _selectedProduct = AllProducts;
        _updatingOptions = false;
        OnPropertyChanged(nameof(Search));
        OnPropertyChanged(nameof(SelectedProduct));
        ApplyFilters();
    }

    private void OnDataChanged()
    {
        RebuildProducts();
        ApplyFilters();
    }

    private void OnMarksChanged()
    {
        if (_status == OperationsStatusFilter.Marked)
        {
            ApplyFilters();
            return;
        }
        UpdateMarkCounts();
        StateChanged?.Invoke();
    }

    private void RebuildProducts()
    {
        var previous = _selectedProduct;
        _updatingOptions = true;
        ProductChoices.Clear();
        ProductChoices.Add(AllProducts);
        foreach (var product in _vm.Products) ProductChoices.Add(product);
        _selectedProduct = previous != AllProducts && ProductChoices.Contains(previous) ? previous : AllProducts;
        _updatingOptions = false;
        OnPropertyChanged(nameof(SelectedProduct));
    }

    private void ApplyFilters(bool raiseChanged = true)
    {
        _baseRows.Clear();
        foreach (var row in _vm.Operations)
        {
            if (!MatchesProduct(row)) continue;
            if (!MatchesSearch(row)) continue;
            _baseRows.Add(row);
        }

        CountAll = _baseRows.Count;
        CountAttention = _baseRows.Count(r => r.IsAttention);
        CountZeroMissing = _baseRows.Count(r => r.HasMissing || r.HasZero);
        CountImbalance = _baseRows.Count(r => r.HasImbalance);
        CountManual = _baseRows.Count(r => r.HasManual);
        CountOpen = _baseRows.Count(r => r.IsOpen);
        CountMarked = _baseRows.Count(r => r.IsMarked);

        IEnumerable<OperationRow> filtered = _status switch
        {
            OperationsStatusFilter.Attention => _baseRows.Where(r => r.IsAttention),
            OperationsStatusFilter.ZeroMissing => _baseRows.Where(r => r.HasMissing || r.HasZero),
            OperationsStatusFilter.Imbalance => _baseRows.Where(r => r.HasImbalance),
            OperationsStatusFilter.Manual => _baseRows.Where(r => r.HasManual),
            OperationsStatusFilter.Open => _baseRows.Where(r => r.IsOpen),
            OperationsStatusFilter.Marked => _baseRows.Where(r => r.IsMarked),
            _ => _baseRows
        };

        var rows = filtered as IList<OperationRow> ?? filtered.ToList();
        View.Clear();
        foreach (var row in rows) View.Add(row);
        ShownCount = rows.Count;
        TotalCount = _vm.Operations.Count;
        UpdateMarkCounts();
        if (raiseChanged) StateChanged?.Invoke();
    }

    private void UpdateMarkCounts()
    {
        CountMarked = _baseRows.Count(r => r.IsMarked);
        MarkedCount = _vm.MarkedOperations().Count;
        AnyMarks = _vm.MarkedCount > 0;
    }

    private bool MatchesProduct(OperationRow row)
    {
        if (string.Equals(_selectedProduct, AllProducts, StringComparison.Ordinal)) return true;
        var product = _selectedProduct.Trim();
        return string.Equals(row.Operation.SourceProduct?.Trim(), product, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(row.Operation.ReceiverProduct?.Trim(), product, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesSearch(OperationRow row)
    {
        if (_search.Length == 0) return true;
        var haystack = Normalize(row.SearchText);
        foreach (var token in _search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!haystack.Contains(Normalize(token), StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static string Normalize(string text) => text.Replace('ё', 'е').Replace('Ё', 'Е');
}

/// <summary>Фон кнопки-отметки: пастельный цвет выбранной отметки; без отметки — прозрачный.</summary>
public sealed class MarkFillConverter : IValueConverter
{
    public static readonly MarkFillConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && i >= 0 && i < Palette.MarkCount
            ? new SolidColorBrush(Palette.MarkColor(i))
            : Brushes.Transparent;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Кольцо кнопки-отметки: у выбранного цвета — его тёмный оттенок, у пустого — светло-серый.</summary>
public sealed class MarkRingConverter : IValueConverter
{
    public static readonly MarkRingConverter Instance = new();
    private static readonly IBrush Empty = new SolidColorBrush(Color.Parse("#C5D0DA"));
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && i >= 0 && i < Palette.MarkCount
            ? new SolidColorBrush(Palette.MarkForeground(i))
            : Empty;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
