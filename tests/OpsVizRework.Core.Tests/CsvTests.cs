using System.Text;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

public class CsvPrimitivesTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData("line1\r\nline2", "\"line1\r\nline2\"")]
    [InlineData("a;b\"c\nd", "\"a;b\"\"c\nd\"")]
    [InlineData("100,5", "100,5")]
    [InlineData("Цех 1.Резервуар", "Цех 1.Резервуар")]
    public void Escape_quotes_only_when_needed_and_doubles_quotes(string? raw, string expected)
    {
        Assert.Equal(expected, Csv.Escape(raw));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(100.5, "100,5")]
    [InlineData(101.25, "101,25")]
    [InlineData(0.0, "0")]
    [InlineData(-12.5, "-12,5")]
    [InlineData(7.75, "7,75")]
    [InlineData(1234.5, "1234,5")]
    [InlineData(1234.5678, "1234,568")]
    [InlineData(0.0004, "0")]
    public void Number_formats_with_russian_decimal_comma_and_up_to_three_decimals(double? value, string expected)
    {
        Assert.Equal(expected, Csv.Number(value));
    }

    [Fact]
    public void Number_returns_empty_for_nan_and_infinity()
    {
        Assert.Equal("", Csv.Number(double.NaN));
        Assert.Equal("", Csv.Number(double.PositiveInfinity));
        Assert.Equal("", Csv.Number(double.NegativeInfinity));
    }

    [Fact]
    public void Date_and_time_format_like_legacy_export()
    {
        var moment = new DateTime(2026, 9, 30, 16, 5, 9);
        Assert.Equal("30.09.2026 16:05:09", Csv.Date(moment));
        Assert.Equal("16:05:09", Csv.Time(moment));
        Assert.Equal("", Csv.Date(null));
        Assert.Equal("", Csv.Time(null));
        Assert.Equal("07.12.2026 00:00:00", Csv.Date(new DateTime(2026, 12, 7)));
    }

    [Fact]
    public void Write_emits_utf8_bom_semicolon_and_escaped_fields_and_Parse_roundtrips_them()
    {
        var path = TempPath();
        try
        {
            var headers = new[] { "A", "B", "C" };
            var rows = new List<IReadOnlyList<string?>>
            {
                new string?[] { "x;y", "say \"hi\"", "line1\nline2" },
                new string?[] { "", null, "plain" },
                new string?[] { "last", "", "" }
            };
            Csv.Write(path, headers, rows);

            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 3);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]); // UTF-8 BOM
            var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.StartsWith("A;B;C", text);
            Assert.Contains("\"x;y\";\"say \"\"hi\"\"\";\"line1\nline2\"", text);
            Assert.Contains(";;plain", text);
            Assert.DoesNotContain("\r", text.Replace("\r\n", "")); // нет «голых» CR: только CRLF-разделители строк

            var parsed = Csv.ReadRows(path);
            Assert.Equal(4, parsed.Count);
            Assert.Equal(headers, parsed[0]);
            Assert.Equal(new[] { "x;y", "say \"hi\"", "line1\nline2" }, parsed[1]);
            Assert.Equal(new[] { "", "", "plain" }, parsed[2]);
            Assert.Equal(new[] { "last", "", "" }, parsed[3]);
        }
        finally
        {
            Delete(path);
        }
    }

    [Fact]
    public void Parse_handles_bom_crlf_lf_cr_blank_lines_trailing_semicolon_and_quoted_newlines()
    {
        const string raw =
            "\uFEFFA;B;C\r\n" +
            "1;\"x;y\";\"say \"\"hi\"\"\"\r\n" +
            "\r\n" +
            "2;\"line1\nline2\";\"\"\n" +
            "3;\"cr\rinside\";\r" +
            "4;last;\r\n";

        var rows = Csv.Parse(raw);

        Assert.Equal(5, rows.Count);
        Assert.Equal(new[] { "A", "B", "C" }, rows[0]);
        Assert.Equal(new[] { "1", "x;y", "say \"hi\"" }, rows[1]);
        Assert.Equal(new[] { "2", "line1\nline2", "" }, rows[2]);
        Assert.Equal(new[] { "3", "cr\rinside", "" }, rows[3]);
        Assert.Equal(new[] { "4", "last", "" }, rows[4]);
    }

    [Fact]
    public void Parse_handles_empty_input_semicolons_only_and_no_trailing_newline()
    {
        Assert.Empty(Csv.Parse(""));
        Assert.Empty(Csv.Parse(null));
        Assert.Empty(Csv.Parse("\r\n\n\r\n"));

        var separatorsOnly = Csv.Parse(";;;");
        var row = Assert.Single(separatorsOnly);
        Assert.Equal(new[] { "", "", "", "" }, row);

        var noTrailingNewline = Csv.Parse("a;b\r\nc;d");
        Assert.Equal(2, noTrailingNewline.Count);
        Assert.Equal(new[] { "c", "d" }, noTrailingNewline[1]);

        var quotedEmpty = Csv.Parse("\"\"");
        Assert.Equal(new[] { "" }, Assert.Single(quotedEmpty));
    }

    [Fact]
    public void Write_with_no_rows_writes_header_only()
    {
        var path = TempPath();
        try
        {
            Csv.Write(path, new[] { "Тег", "Момент времени", "Цепочка" }, Array.Empty<IReadOnlyList<string?>>());
            var parsed = Csv.ReadRows(path);
            Assert.Equal(new[] { "Тег", "Момент времени", "Цепочка" }, Assert.Single(parsed));
        }
        finally
        {
            Delete(path);
        }
    }

    internal static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "opsviz-rework-" + Guid.NewGuid().ToString("N") + ".csv");

    internal static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}

public class OperationsCsvTests
{
    private static readonly string[] ExpectedHeaders =
    {
        "Название источника", "Название приемника", "Время начала", "Время конца",
        "Продукт по источнику", "Продукт по приёмнику", "Источник", "Приемник",
        "UID операции", "Тег источника", "Тег приемника",
        "Ручной ввод массы (ист.)", "Ручной ввод массы (пр.)", "Массы по сменам"
    };

    [Fact]
    public void Headers_match_legacy_fourteen_columns_exactly()
    {
        Assert.Equal(14, OperationsCsv.Headers.Length);
        Assert.Equal(ExpectedHeaders, OperationsCsv.Headers);
    }

    [Fact]
    public void Roundtrip_keeps_normal_values_quoted_semicolons_quotes_newlines_and_nulls()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var source = new List<Operation>
            {
                new()
                {
                    SourceName = "Цех 1;Резервуар \"А\"", ReceiverName = "Цех 2.Установка\n(вторая линия)",
                    Start = new DateTime(2026, 9, 30, 12, 1, 0), End = new DateTime(2026, 9, 30, 16, 0, 0),
                    SourceProduct = "Бензин", ReceiverProduct = "Бензин; прямогонный",
                    SourceMeasuredMass = 100.5, ReceiverMeasuredMass = 101.25,
                    Uid = "{11111111-1111-1111-1111-111111111111}",
                    SourceTag = "TAG:1", ReceiverTag = "TAG:2",
                    ShiftMasses = "1: 100,5; 2: 0,75"
                },
                new()
                {
                    SourceName = "Цех 2.Установка", ReceiverName = "Цех 3.Парк",
                    Start = new DateTime(2026, 9, 30, 16, 30, 0), End = null,
                    SourceProduct = "Дизель", ReceiverProduct = "Дизель",
                    SourceMeasuredMass = 50, ReceiverMeasuredMass = null,
                    Uid = null, SourceTag = "TAG:DST:1", ReceiverTag = "TAG:SRC:2"
                },
                new()
                {
                    SourceName = "Цех 4.Парк", ReceiverName = "Цех 1.Резервуар 1",
                    Start = new DateTime(2026, 10, 1, 8, 0, 0), End = new DateTime(2026, 10, 1, 9, 0, 0),
                    SourceMeasuredMass = 0, ReceiverMeasuredMass = 0
                }
            };

            OperationsCsv.Write(path, source);

            // BOM + заголовки + экранирование.
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
            var rawRows = Csv.ReadRows(path);
            Assert.Equal(4, rawRows.Count);
            Assert.Equal(ExpectedHeaders, rawRows[0]);
            // Заголовок без лишних кавычек (в нём нет ; и ").
            Assert.Equal(string.Join(';', ExpectedHeaders), string.Join(';', rawRows[0]));
            // Первая строка данных: поля с ; кавычками и переводом строки — в кавычках.
            Assert.Equal("Цех 1;Резервуар \"А\"", rawRows[1][0]);
            Assert.Equal("Цех 2.Установка\n(вторая линия)", rawRows[1][1]);
            Assert.Equal("30.09.2026 12:01:00", rawRows[1][2]);
            Assert.Equal("30.09.2026 16:00:00", rawRows[1][3]);
            Assert.Equal("100,5", rawRows[1][6]);
            Assert.Equal("101,25", rawRows[1][7]);
            Assert.Equal("1: 100,5; 2: 0,75", rawRows[1][13]);
            // Вторая строка: конец пуст, ручной ввод пуст.
            Assert.Equal("", rawRows[2][3]);
            Assert.Equal("50", rawRows[2][6]);
            Assert.Equal("", rawRows[2][7]);
            Assert.Equal("", rawRows[2][11]);
            Assert.Equal("", rawRows[2][12]);

            var loaded = OperationsCsv.Read(path);
            Assert.Equal(3, loaded.Count);
            Assert.Equal(new[] { 1, 2, 3 }, loaded.Select(o => o.RowNumber));

            var first = loaded[0];
            Assert.Equal(source[0].SourceName, first.SourceName);
            Assert.Equal(source[0].ReceiverName, first.ReceiverName);
            Assert.Equal(source[0].Start, first.Start);
            Assert.Equal(source[0].End, first.End);
            Assert.Equal("Бензин", first.SourceProduct);
            Assert.Equal("Бензин; прямогонный", first.ReceiverProduct);
            Assert.Equal(100.5, first.SourceMeasuredMass);
            Assert.Equal(101.25, first.ReceiverMeasuredMass);
            Assert.Equal(100.5, first.SourceMass);
            Assert.Equal(101.25, first.ReceiverMass);
            Assert.Null(first.ManualSourceMass);
            Assert.Null(first.ManualReceiverMass);
            Assert.False(first.HasManualInput);
            Assert.Equal(source[0].Uid, first.Uid);
            Assert.Equal("TAG:1", first.SourceTag);
            Assert.Equal("TAG:2", first.ReceiverTag);
            Assert.Equal("1: 100,5; 2: 0,75", first.ShiftMasses);

            var second = loaded[1];
            Assert.Equal(new DateTime(2026, 9, 30, 16, 30, 0), second.Start);
            Assert.Null(second.End);
            Assert.True(second.IsOpen);
            Assert.Equal("Дизель", second.SourceProduct);
            Assert.Equal(50.0, second.SourceMeasuredMass);
            Assert.Null(second.ReceiverMeasuredMass);
            Assert.Equal(50.0, second.SourceMass);
            Assert.Null(second.ReceiverMass);
            Assert.Null(second.Uid);
            Assert.Equal("TAG:DST:1", second.SourceTag);
            Assert.Equal("TAG:SRC:2", second.ReceiverTag);
            Assert.Null(second.ShiftMasses);

            var third = loaded[2];
            Assert.Equal(new DateTime(2026, 10, 1, 8, 0, 0), third.Start);
            Assert.Equal(new DateTime(2026, 10, 1, 9, 0, 0), third.End);
            Assert.Equal(0.0, third.SourceMeasuredMass);
            Assert.Equal(0.0, third.ReceiverMeasuredMass);
            Assert.Equal(0.0, third.SourceMass);
            Assert.Equal(0.0, third.ReceiverMass);
            Assert.Null(third.SourceProduct);
            Assert.Null(third.ReceiverProduct);
            Assert.Null(third.Uid);
            Assert.Null(third.SourceTag);
            Assert.Null(third.ReceiverTag);
            Assert.Null(third.ShiftMasses);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Write_puts_effective_masses_in_mass_columns_and_only_applied_manual_in_manual_columns()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var ops = new List<Operation>
            {
                // Ручной ввод применён к приёмнику: эффективные 75 / 75, приборные 75 / 70.
                new()
                {
                    SourceName = "ДЕМО:Ист", ReceiverName = "ДЕМО:Пр",
                    Start = new DateTime(2026, 12, 7, 16, 30, 0), End = new DateTime(2026, 12, 7, 17, 20, 0),
                    SourceMeasuredMass = 75, ReceiverMeasuredMass = 70,
                    ManualSourceMass = null, ManualReceiverMass = 75
                },
                // Незаявленный ручной ввод (-1 / 0) не применён: в CSV ручные колонки пусты.
                new()
                {
                    SourceName = "ДЕМО:Ист2", ReceiverName = "ДЕМО:Пр2",
                    Start = new DateTime(2026, 12, 7, 18, 0, 0), End = new DateTime(2026, 12, 7, 19, 0, 0),
                    SourceMeasuredMass = 40, ReceiverMeasuredMass = 41,
                    ManualSourceMass = -1, ManualReceiverMass = 0
                },
                // Ручной ввод применён к обеим сторонам.
                new()
                {
                    SourceName = "ДЕМО:Ист3", ReceiverName = "ДЕМО:Пр3",
                    Start = new DateTime(2026, 12, 7, 20, 0, 0), End = new DateTime(2026, 12, 7, 21, 0, 0),
                    SourceMeasuredMass = 10, ReceiverMeasuredMass = 20,
                    ManualSourceMass = 12, ManualReceiverMass = 25
                }
            };

            OperationsCsv.Write(path, ops);
            var rows = Csv.ReadRows(path);

            // Строка 1: массы = эффективные 75/75; ручной ввод только у приёмника.
            Assert.Equal("75", rows[1][6]);
            Assert.Equal("75", rows[1][7]);
            Assert.Equal("", rows[1][11]);
            Assert.Equal("75", rows[1][12]);
            // Строка 2: массы = приборные 40/41; ручные колонки пусты.
            Assert.Equal("40", rows[2][6]);
            Assert.Equal("41", rows[2][7]);
            Assert.Equal("", rows[2][11]);
            Assert.Equal("", rows[2][12]);
            // Строка 3: эффективные 12/25; ручные 12/25.
            Assert.Equal("12", rows[3][6]);
            Assert.Equal("25", rows[3][7]);
            Assert.Equal("12", rows[3][11]);
            Assert.Equal("25", rows[3][12]);

            var loaded = OperationsCsv.Read(path);
            Assert.Equal(3, loaded.Count);

            Assert.Equal(75.0, loaded[0].SourceMeasuredMass);
            Assert.Null(loaded[0].ReceiverMeasuredMass); // при ручном вводе приборная масса из CSV неизвестна
            Assert.Null(loaded[0].ManualSourceMass);
            Assert.Equal(75.0, loaded[0].ManualReceiverMass);
            Assert.Equal(75.0, loaded[0].SourceMass);
            Assert.Equal(75.0, loaded[0].ReceiverMass);
            Assert.True(loaded[0].HasManualReceiver);
            Assert.False(loaded[0].HasManualSource);

            Assert.Equal(40.0, loaded[1].SourceMeasuredMass);
            Assert.Equal(41.0, loaded[1].ReceiverMeasuredMass);
            Assert.Null(loaded[1].ManualSourceMass);
            Assert.Null(loaded[1].ManualReceiverMass);
            Assert.False(loaded[1].HasManualInput);
            Assert.Equal(40.0, loaded[1].SourceMass);
            Assert.Equal(41.0, loaded[1].ReceiverMass);

            Assert.Null(loaded[2].SourceMeasuredMass);
            Assert.Null(loaded[2].ReceiverMeasuredMass);
            Assert.Equal(12.0, loaded[2].ManualSourceMass);
            Assert.Equal(25.0, loaded[2].ManualReceiverMass);
            Assert.Equal(12.0, loaded[2].SourceMass);
            Assert.Equal(25.0, loaded[2].ReceiverMass);
            Assert.True(loaded[2].HasManualSource);
            Assert.True(loaded[2].HasManualReceiver);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Read_treats_manual_positive_as_override_and_leaves_measured_unknown()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var text =
                string.Join(';', ExpectedHeaders) + "\r\n" +
                "ДЕМО:Ист;ДЕМО:Пр;07.12.2026 12:00:00;07.12.2026 13:00:00;Бензин;Бензин;70;60;uid-1;T1;T2;75;0;\r\n" +
                "ДЕМО:Ист;ДЕМО:Пр;07.12.2026 13:00:00;07.12.2026 14:00:00;Бензин;Бензин;80;70;uid-2;T1;T2;;65;\r\n";
            File.WriteAllText(path, text, new UTF8Encoding(true));

            var ops = OperationsCsv.Read(path);
            Assert.Equal(2, ops.Count);

            // Ручной ввод источника 75 перекрывает колонку массы 70; measured неизвестна → null.
            Assert.Null(ops[0].SourceMeasuredMass);
            Assert.Equal(75.0, ops[0].ManualSourceMass);
            Assert.Equal(75.0, ops[0].SourceMass);
            Assert.Equal(60.0, ops[0].ReceiverMeasuredMass);
            Assert.Null(ops[0].ManualReceiverMass);
            Assert.Equal(60.0, ops[0].ReceiverMass);
            Assert.True(ops[0].HasManualSource);
            Assert.False(ops[0].HasManualReceiver);

            // Ручной ввод приёмника 65 перекрывает 70; measured приёмника неизвестна → null; источник 80 как есть.
            Assert.Equal(80.0, ops[1].SourceMeasuredMass);
            Assert.Equal(80.0, ops[1].SourceMass);
            Assert.Null(ops[1].ManualSourceMass);
            Assert.Null(ops[1].ReceiverMeasuredMass);
            Assert.Equal(65.0, ops[1].ManualReceiverMass);
            Assert.Equal(65.0, ops[1].ReceiverMass);
            Assert.True(ops[1].HasManualReceiver);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Read_skips_empty_service_and_incomplete_rows_and_keeps_zero_masses()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var text =
                string.Join(';', ExpectedHeaders) + "\r\n" +
                "ДЕМО:А;ДЕМО:Б;07.12.2026 12:00:00;07.12.2026 13:00:00;Бензин;Бензин;10;10;uid-1;T1;T2;;;\r\n" +
                "Итого;Итого;;;;;;;;100;100;;;;;\r\n" +
                ";;;;;;10;10;;;;;\r\n" +
                "ДЕМО:Только источник;;;;;;;;10;10;;;;;\r\n" +
                ";ДЕМО:Только приёмник;;;;;10;10;;;;;\r\n" +
                "Всего;Всего;;;;;;;;1;2;;;;;\r\n" +
                "ДЕМО:В;ДЕМО:Г;07.12.2026 13:00:00;;Дизель;Дизель;0;5;uid-2;T3;T4;;;\r\n";
            File.WriteAllText(path, text, new UTF8Encoding(false));

            var ops = OperationsCsv.Read(path);
            Assert.Equal(2, ops.Count);
            Assert.Equal(new[] { 1, 2 }, ops.Select(o => o.RowNumber));
            Assert.Equal("ДЕМО:А", ops[0].SourceName);
            Assert.Equal(10.0, ops[0].SourceMass);
            Assert.Equal("ДЕМО:В", ops[1].SourceName);
            Assert.Null(ops[1].End);
            Assert.True(ops[1].IsOpen);
            Assert.Equal(new DateTime(2026, 12, 7, 13, 0, 0), ops[1].Start);
            Assert.Equal(0.0, ops[1].SourceMeasuredMass); // ноль сохранён
            Assert.Equal(0.0, ops[1].SourceMass);
            Assert.Equal(5.0, ops[1].ReceiverMeasuredMass);
            Assert.Equal(5.0, ops[1].ReceiverMass);
            Assert.Equal("Дизель", ops[1].SourceProduct);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Read_accepts_excel_sep_line_bom_and_long_manual_header_aliases()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var headers =
                "Название источника;Название приёмника;Время начала;Время конца;Продукт по источнику;Продукт по приёмнику;" +
                "Источник;Приёмник;UID операции;Тег источника;Тег приёмника;Ручной ввод массы источника;Ручной ввод массы приёмника;Массы по сменам";
            var text =
                "sep=;\r\n" + headers + "\r\n" +
                "ДЕМО:Ист;ДЕМО:Пр;07.12.2026 12:00:00;07.12.2026 13:00:00;Бензин;Бензин;11;22;uid-1;T1;T2;3,5;;\r\n";
            File.WriteAllText(path, text, new UTF8Encoding(true));

            var op = Assert.Single(OperationsCsv.Read(path));
            Assert.Equal(1, op.RowNumber);
            Assert.Equal("ДЕМО:Ист", op.SourceName);
            Assert.Equal("ДЕМО:Пр", op.ReceiverName);
            // Колонка массы в CSV — эффективная; при ручном вводе 3,5 приборная масса неизвестна → null.
            Assert.Null(op.SourceMeasuredMass);
            Assert.Equal(3.5, op.ManualSourceMass);
            Assert.Equal(3.5, op.SourceMass);
            Assert.Equal(22.0, op.ReceiverMeasuredMass);
            Assert.Null(op.ManualReceiverMass);
            Assert.Equal(22.0, op.ReceiverMass);
            Assert.Equal("Бензин", op.SourceProduct);
            Assert.Equal("Бензин", op.ReceiverProduct);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Read_returns_empty_for_empty_file_or_header_only()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            File.WriteAllText(path, "", new UTF8Encoding(false));
            Assert.Empty(OperationsCsv.Read(path));

            File.WriteAllText(path, string.Join(';', ExpectedHeaders), new UTF8Encoding(false));
            Assert.Empty(OperationsCsv.Read(path));
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Theory]
    [InlineData("Название источника;Название приемника;Источник;Приемник\r\nА;Б;1;1\r\n", "Время начала")]
    [InlineData("A;B;C\r\n1;2;3\r\n", "Название источника")]
    public void Read_throws_clear_error_when_required_columns_are_missing(string content, string expectedMention)
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            File.WriteAllText(path, content, new UTF8Encoding(false));
            var ex = Assert.Throws<InvalidDataException>(() => OperationsCsv.Read(path));
            Assert.Contains("обязательные колонки", ex.Message);
            Assert.Contains(expectedMention, ex.Message);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void Write_rounds_masses_to_three_decimals_and_blanks_negative_measured_and_Read_sanitizes_raw_minus()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var ops = new List<Operation>
            {
                new()
                {
                    SourceName = "ДЕМО:А", ReceiverName = "ДЕМО:Б",
                    Start = new DateTime(2026, 12, 7, 12, 0, 0), End = new DateTime(2026, 12, 7, 13, 0, 0),
                    SourceMeasuredMass = 1234.5678, ReceiverMeasuredMass = 0.0004
                },
                new()
                {
                    SourceName = "ДЕМО:В", ReceiverName = "ДЕМО:Г",
                    Start = new DateTime(2026, 12, 7, 13, 0, 0), End = new DateTime(2026, 12, 7, 14, 0, 0),
                    SourceMeasuredMass = -5, ReceiverMeasuredMass = 10
                }
            };
            OperationsCsv.Write(path, ops);
            var rows = Csv.ReadRows(path);
            Assert.Equal("1234,568", rows[1][6]);
            Assert.Equal("0", rows[1][7]);
            // Модель Operation трактует отрицательную приборную массу как «нет данных»
            // даже при прямой конструкции: эффективная масса null → колонка пустая.
            Assert.Equal("", rows[2][6]);
            Assert.Equal("10", rows[2][7]);

            var loaded = OperationsCsv.Read(path);
            Assert.Equal(1234.568, loaded[0].SourceMeasuredMass);
            Assert.Equal(1234.568, loaded[0].SourceMass);
            Assert.Equal(0.0, loaded[0].ReceiverMeasuredMass);
            Assert.Equal(0.0, loaded[0].ReceiverMass);
            Assert.Null(loaded[1].SourceMeasuredMass); // отрицательная приборная масса = нет данных
            Assert.Null(loaded[1].SourceMass);
            Assert.Equal(10.0, loaded[1].ReceiverMass);

            // Внешний CSV может содержать отрицательную приборную массу числом:
            // OperationsCsv.Read санирует её в null (ноль при этом сохраняется).
            var raw =
                string.Join(';', ExpectedHeaders) + "\r\n" +
                "ДЕМО:В;ДЕМО:Г;07.12.2026 13:00:00;07.12.2026 14:00:00;Дизель;Дизель;-5;0;uid-neg;T1;T2;;;\r\n";
            File.WriteAllText(path, raw, new UTF8Encoding(true));
            var rawLoaded = Assert.Single(OperationsCsv.Read(path));
            Assert.Null(rawLoaded.SourceMeasuredMass);
            Assert.Null(rawLoaded.SourceMass);
            Assert.Equal(0.0, rawLoaded.ReceiverMeasuredMass); // ноль — валидный ноль
            Assert.Equal(0.0, rawLoaded.ReceiverMass);
            Assert.True(rawLoaded.NoData);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }

    [Fact]
    public void WriteAudit_writes_headers_dates_and_escaped_changesets()
    {
        var path = CsvPrimitivesTests.TempPath();
        try
        {
            var entries = new List<AuditEntry>
            {
                new("uid-1", new DateTime(2026, 12, 7, 17, 17, 1), "Ручной ввод массы", "ДЕМО:Мастер смены", "uid-1",
                    "Изменено: \"приёмник\"; 70 → 75"),
                new("uid-2", null, "Создание операции", "ДЕМО:Оператор", "uid-2", "Строка\nперенос")
            };

            OperationsCsv.WriteAudit(path, entries);

            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
            var rows = Csv.ReadRows(path);
            Assert.Equal(3, rows.Count);
            Assert.Equal(new[] { "TransferId", "ActionTime", "ActionType", "UserName", "ObjectId", "Changeset" }, rows[0]);
            Assert.Equal(new[] { "uid-1", "07.12.2026 17:17:01", "Ручной ввод массы", "ДЕМО:Мастер смены", "uid-1", "Изменено: \"приёмник\"; 70 → 75" }, rows[1]);
            Assert.Equal(new[] { "uid-2", "", "Создание операции", "ДЕМО:Оператор", "uid-2", "Строка\nперенос" }, rows[2]);
        }
        finally
        {
            CsvPrimitivesTests.Delete(path);
        }
    }
}
