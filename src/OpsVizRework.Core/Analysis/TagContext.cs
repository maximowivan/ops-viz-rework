using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Analysis;

/// <summary>Возможный тег для стороны операции, у которой тег не указан.</summary>
public sealed record TagSuggestion(
    string Tag,
    Side Side,
    string Reason,
    int Occurrences);

/// <summary>Тег, связанный с операцией через другие операции смены (не прямой тег операции).</summary>
public sealed record RelatedTag(
    string Tag,
    int Depth,
    string Reason);

/// <summary>Другая операция, связанная с выбранной общим тегом (напрямую или через цепочку).</summary>
public sealed record RelatedOperation(
    Operation Operation,
    int Depth,
    IReadOnlyList<string> SharedTags);

/// <summary>
/// Контекст связей тегов для выбранной операции: подсказки отсутствующих тегов,
/// связанные теги и связанные операции. Строится <see cref="TagGraph"/>.
/// </summary>
public sealed class TagContext
{
    public IReadOnlyList<TagSuggestion> Suggestions { get; init; } = Array.Empty<TagSuggestion>();
    public IReadOnlyList<RelatedTag> RelatedTags { get; init; } = Array.Empty<RelatedTag>();
    public IReadOnlyList<RelatedOperation> RelatedOperations { get; init; } = Array.Empty<RelatedOperation>();

    public static TagContext Empty { get; } = new();
}

