using System.Globalization;
using System.Text;

namespace OpsVizRework.Core.Export;

/// <summary>
/// Выгрузка в CSV для Excel: разделитель «;», UTF-8 с BOM, дробь через запятую
/// (ru-RU). Экранирование полей с «;», кавычками и переводами строк — по RFC 4180.
/// </summary>
public static class Csv
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Пишет файл: первая строка — заголовки, далее строки. Кодировка UTF-8 с BOM.</summary>
    public static void Write(string path, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', headers.Select(Escape)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(';', row.Select(Escape)));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>Экранирует поле: кавычки удваиваются, всё поле берётся в кавычки при «;», «"», CR/LF.</summary>
    public static string Escape(string? value)
    {
        value ??= "";
        return value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    /// <summary>Число в Excel-виде: дробь через запятую, до трёх знаков, без лишних нулей. null → пусто.</summary>
    public static string Number(double? value) =>
        value is { } v && !double.IsNaN(v) && !double.IsInfinity(v) ? v.ToString("0.###", Ru) : "";

    /// <summary>Дата/время для CSV: dd.MM.yyyy HH:mm:ss; null → пусто.</summary>
    public static string Date(DateTime? value) =>
        value?.ToString("dd.MM.yyyy HH:mm:ss", Ru) ?? "";

    /// <summary>Время для CSV: HH:mm:ss; null → пусто.</summary>
    public static string Time(DateTime? value) =>
        value?.ToString("HH:mm:ss", Ru) ?? "";

    /// <summary>
    /// Разбор CSV с разделителем «;» (RFC 4180): кавычки, удвоенные кавычки,
    /// «;» и переводы строк внутри кавычек, CRLF/LF/CR, необязательный BOM.
    /// Полностью пустые строки пропускаются; строка из одних разделителей
    /// возвращается как набор пустых полей (её отфильтрует читатель операций).
    /// </summary>
    public static List<List<string>> Parse(string? text)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        var start = text[0] == '\uFEFF' ? 1 : 0;

        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldPending = false;

        void EndField()
        {
            row.Add(field.ToString());
            field.Clear();
            fieldPending = false;
        }

        void EndRow()
        {
            if (row.Count > 0 || field.Length > 0 || fieldPending)
            {
                row.Add(field.ToString());
                field.Clear();
                fieldPending = false;
                rows.Add(row);
                row = new List<string>();
            }
        }

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }

            if (c == '"' && field.Length == 0)
            {
                inQuotes = true;
                fieldPending = true;
            }
            else if (c == ';')
            {
                EndField();
                fieldPending = true; // «a;» — после разделителя есть пустое поле
            }
            else if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRow();
            }
            else if (c == '\n')
            {
                EndRow();
            }
            else
            {
                field.Append(c);
                fieldPending = true;
            }
        }

        if (row.Count > 0 || field.Length > 0 || fieldPending) EndRow();
        return rows;
    }

    /// <summary>Читает и разбирает CSV-файл (UTF-8, BOM допускается).</summary>
    public static List<List<string>> ReadRows(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }
}
