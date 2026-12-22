using OpsVizRework.Core.Analysis;

namespace OpsVizRework.Core.Export;

/// <summary>
/// Выгрузка собранных тегов для PI DataLink / PI SDK: колонки
/// «Тег», «Момент времени», «Цепочка» (как в прежнем отчёте «Теги по отмеченным»).
/// Формат файла — общий CSV для Excel: разделитель «;», UTF-8 с BOM, даты
/// dd.MM.yyyy HH:mm:ss, цепочка через « → ».
/// </summary>
public static class DataLinkCsv
{
    public static readonly string[] Headers = { "Тег", "Момент времени", "Цепочка" };

    /// <summary>
    /// Записать выборку DataLink в CSV. Тег без моментов времени даёт одну строку
    /// с пустой ячейкой времени — чтобы тег не потерялся в выгрузке.
    /// </summary>
    public static void Write(string path, IEnumerable<DataLinkSample> samples)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(samples);

        var rows = new List<IReadOnlyList<string?>>();
        foreach (var sample in samples)
        {
            var chain = string.Join(" → ", sample.Chain ?? Array.Empty<string>());
            var tag = sample.Tag ?? "";
            var times = sample.Times ?? Array.Empty<DateTime>();
            if (times.Count == 0)
            {
                rows.Add(new string?[] { tag, "", chain });
                continue;
            }
            foreach (var time in times)
                rows.Add(new string?[] { tag, Csv.Date(time), chain });
        }
        Csv.Write(path, Headers, rows);
    }
}
