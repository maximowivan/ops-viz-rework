namespace OpsVizRework.ViewModels;

public enum AppPage
{
    Overview,
    Operations,
    Schema,
    Trends
}

/// <summary>Тег, который нужно показать на тренде, и его роль в контексте.</summary>
public sealed record TrendTagRequest(string Tag, string Role);

/// <summary>
/// Запрос на открытие тренда из инспектора, таблицы операций или схемы.
/// TrendsPage забирает его через MainViewModel.PendingTrend / событие TrendRequested.
/// </summary>
public sealed record TrendRequest(
    IReadOnlyList<TrendTagRequest> Tags,
    DateTime From,
    DateTime To,
    string Title,
    string? OperationKey = null,
    string? Subtitle = null);

