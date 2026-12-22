using OpsVizRework.Core.Import;

namespace OpsVizRework.Core.Tests;

public class ExcelReaderTests
{
    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "data", name);

    private static string Legacy => FixturePath("operations-sample.xlsx");
    private static string Edge => FixturePath("operations-rework.xlsx");
    private static string Shift => FixturePath("operations-shift.xlsx");

    // ------------------------------------------------------------------ legacy

    [Fact]
    public void Reads_legacy_fixture_with_three_operations_and_row_numbers()
    {
        var operations = ExcelOperationsReader.Read(Legacy);

        Assert.Equal(3, operations.Count);
        Assert.Equal(new[] { 1, 2, 3 }, operations.Select(o => o.RowNumber));
    }

    [Fact]
    public void Legacy_first_row_maps_measured_masses_products_tags_and_uid()
    {
        var first = ExcelOperationsReader.Read(Legacy)[0];

        Assert.Equal("Цех 1.Резервуар 1", first.SourceName);
        Assert.Equal("Цех 2.Установка", first.ReceiverName);
        Assert.Equal(new DateTime(2026, 9, 30, 12, 1, 0), first.Start);
        Assert.Equal(new DateTime(2026, 9, 30, 16, 0, 0), first.End);
        Assert.Equal(100.5, first.SourceMeasuredMass);
        Assert.Equal(101.25, first.ReceiverMeasuredMass);
        Assert.Equal(100.5, first.SourceMass);
        Assert.Equal(101.25, first.ReceiverMass);
        Assert.Null(first.ManualSourceMass);
        Assert.Null(first.ManualReceiverMass);
        Assert.False(first.HasManualInput);
        Assert.Equal("Бензин", first.SourceProduct);
        Assert.Equal("Бензин", first.ReceiverProduct);
        Assert.Equal("TAG:SRC:1", first.SourceTag);
        Assert.Equal("TAG:DST:1", first.ReceiverTag);
        Assert.Equal("{11111111-1111-1111-1111-111111111111}", first.Uid);
        Assert.Null(first.ShiftMasses);
        Assert.False(first.IsOpen);
        Assert.Equal(1, first.RowNumber);
    }

    [Fact]
    public void Legacy_open_operation_has_no_end_and_manual_overrides_empty_measured()
    {
        var open = ExcelOperationsReader.Read(Legacy)[1];

        Assert.Equal("Цех 2.Установка", open.SourceName);
        Assert.Equal("Цех 3.Парк", open.ReceiverName);
        Assert.Equal(new DateTime(2026, 9, 30, 16, 30, 0), open.Start);
        Assert.Null(open.End);
        Assert.True(open.IsOpen);
        Assert.Equal(50.0, open.SourceMeasuredMass);
        Assert.Equal(50.0, open.SourceMass);
        Assert.Null(open.ReceiverMeasuredMass); // приборной массы не было
        Assert.Equal(52.5, open.ManualReceiverMass); // ручной ввод применён
        Assert.Null(open.ManualSourceMass);
        Assert.Equal(52.5, open.ReceiverMass);
        Assert.True(open.HasManualReceiver);
        Assert.True(open.HasManualInput);
        Assert.False(open.NoData);
        Assert.Equal("TAG:DST:1", open.SourceTag);
        Assert.Equal("TAG:SRC:2", open.ReceiverTag);
        Assert.Equal("{22222222-2222-2222-2222-222222222222}", open.Uid);
        Assert.Equal(2, open.RowNumber);
    }

    [Fact]
    public void Legacy_third_row_keeps_measured_masses_shift_masses_and_simple_uid()
    {
        var third = ExcelOperationsReader.Read(Legacy)[2];

        Assert.Equal("Цех 4.Парк", third.SourceName);
        Assert.Equal("Цех 1.Резервуар 1", third.ReceiverName);
        Assert.Equal(new DateTime(2026, 10, 1, 8, 0, 0), third.Start);
        Assert.Equal(new DateTime(2026, 10, 1, 9, 0, 0), third.End);
        Assert.Equal(7.75, third.SourceMeasuredMass);
        Assert.Equal(7.9, third.ReceiverMeasuredMass);
        Assert.Equal(7.75, third.SourceMass);
        Assert.Equal(7.9, third.ReceiverMass);
        Assert.Equal("Дизель", third.SourceProduct);
        Assert.Equal("Дизель", third.ReceiverProduct);
        Assert.Equal("uid-3", third.Uid);
        Assert.Equal("TAG:SRC:4", third.SourceTag);
        Assert.Equal("TAG:SRC:1", third.ReceiverTag);
        Assert.Equal("1: 7.75", third.ShiftMasses);
        Assert.Equal(3, third.RowNumber);
    }

    [Fact]
    public void Legacy_missing_sheet_throws_clear_error()
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            ExcelOperationsReader.Read(Legacy, sheetName: "НетТакого"));
        Assert.Contains("НетТакого", exception.Message);
        Assert.Contains("operations-sample.xlsx", exception.Message);
    }

    [Fact]
    public void Sheet_name_lookup_is_normalized_case_and_punctuation_insensitive()
    {
        Assert.Equal(3, ExcelOperationsReader.Read(Legacy, "операции").Count);
        Assert.Equal(3, ExcelOperationsReader.Read(Legacy, " ОПЕРАЦИИ ").Count);
    }

    [Fact]
    public void Missing_file_throws_file_not_found()
    {
        var path = Path.Combine(Path.GetTempPath(), "opsviz-missing-" + Guid.NewGuid() + ".xlsx");
        Assert.Throws<FileNotFoundException>(() => ExcelOperationsReader.Read(path));
    }

    [Fact]
    public void Xlsm_extension_is_read_through_the_same_openxml_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "opsviz-rework-" + Guid.NewGuid() + ".xlsm");
        try
        {
            File.Copy(Legacy, path);
            var operations = ExcelOperationsReader.Read(path);
            Assert.Equal(3, operations.Count);
            Assert.Equal("Цех 1.Резервуар 1", operations[0].SourceName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ------------------------------------------------------------------ edge fixture

    [Fact]
    public void Edge_fixture_finds_header_below_service_rows_and_skips_service_rows()
    {
        var ops = ExcelOperationsReader.Read(Edge);

        // 9 отображённых строк; «Итого», «Всего», пустые и неполные строки пропущены.
        Assert.Equal(9, ops.Count);
        Assert.Equal(Enumerable.Range(1, 9), ops.Select(o => o.RowNumber));
        Assert.DoesNotContain(ops, o => o.SourceName.Contains("Итого", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ops, o => o.SourceName.Contains("Всего", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ops, o => o.SourceName.Contains("Только", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Edge_row1_trims_names_and_reads_numeric_masses_dates_and_optional_fields()
    {
        var op = ExcelOperationsReader.Read(Edge)[0];
        Assert.Equal("ДЕМО:Резервуар 201 (бензин)", op.SourceName);
        Assert.Equal("ДЕМО:Установка 301 (бензин)", op.ReceiverName);
        Assert.Equal(new DateTime(2026, 12, 7, 13, 0, 0), op.Start);
        Assert.Equal(new DateTime(2026, 12, 7, 14, 0, 0), op.End);
        Assert.Equal("Бензин", op.SourceProduct);
        Assert.Equal("Бензин", op.ReceiverProduct);
        Assert.Equal(123.456, op.SourceMeasuredMass);
        Assert.Equal(123.456, op.ReceiverMeasuredMass);
        Assert.Equal(123.456, op.SourceMass);
        Assert.Equal(123.456, op.ReceiverMass);
        Assert.Null(op.ManualSourceMass);
        Assert.Null(op.ManualReceiverMass);
        Assert.Equal("DEMO:201:M_R5:L", op.SourceTag);
        Assert.Equal("DEMO:301:Q_BENZIN_IN_SUM:T", op.ReceiverTag);
        Assert.Equal("{AAAAAAAA-0000-4000-8000-000000000001}", op.Uid);
        Assert.Equal("1: 123,456", op.ShiftMasses);
        Assert.Equal(1, op.RowNumber);
    }

    [Fact]
    public void Edge_row2_negative_measured_is_null_zero_preserved_positive_manual_applied()
    {
        var op = ExcelOperationsReader.Read(Edge)[1];
        Assert.Equal("ДЕМО:Резервуар 202 (дизель)", op.SourceName);
        Assert.Null(op.SourceMeasuredMass); // -1 → нет данных
        Assert.Equal(0.0, op.ReceiverMeasuredMass); // 0 — валидный ноль
        Assert.Equal(50.25, op.ManualSourceMass);
        Assert.Null(op.ManualReceiverMass); // 0 — не применяется
        Assert.Equal(50.25, op.SourceMass);
        Assert.Equal(0.0, op.ReceiverMass);
        Assert.True(op.HasManualSource);
        Assert.False(op.HasManualReceiver);
        Assert.Equal(new DateTime(2026, 12, 7, 15, 0, 0), op.End);
        Assert.Equal("DEMO:202:M_R5:L", op.SourceTag);
        Assert.Equal("DEMO:302:Q_DIESEL_IN_SUM:T", op.ReceiverTag);
        Assert.Equal(2, op.RowNumber);
    }

    [Fact]
    public void Edge_row3_both_negative_and_negative_manual_become_null_open_operation()
    {
        var op = ExcelOperationsReader.Read(Edge)[2];
        Assert.Null(op.SourceMeasuredMass);
        Assert.Null(op.ReceiverMeasuredMass);
        Assert.Null(op.ManualSourceMass); // -1 — не применяется
        Assert.Null(op.ManualReceiverMass);
        Assert.Null(op.SourceMass);
        Assert.Null(op.ReceiverMass);
        Assert.Null(op.End);
        Assert.True(op.IsOpen);
        Assert.False(op.HasManualInput);
        Assert.True(op.NoData);
        Assert.Equal(new DateTime(2026, 12, 7, 15, 0, 0), op.Start);
        Assert.Equal(3, op.RowNumber);
    }

    [Fact]
    public void Edge_row4_parses_string_numbers_with_spaces_comma_and_tonnes_suffix()
    {
        var op = ExcelOperationsReader.Read(Edge)[3];
        Assert.Equal("ДЕМО:Резервуар 204 (тяжёлый бензин)", op.SourceName);
        Assert.Equal("ДЕМО:Установка 304 (тяжёлый бензин)", op.ReceiverName);
        Assert.Equal("Тяжёлый бензин", op.SourceProduct);
        Assert.Equal("Тяжёлый бензин", op.ReceiverProduct);
        Assert.Equal(1234.5, op.SourceMeasuredMass);
        Assert.Equal(1234.5, op.ReceiverMeasuredMass);
        Assert.Equal(1234.5, op.SourceMass);
        Assert.Equal(1234.5, op.ReceiverMass);
        Assert.Null(op.ManualSourceMass); // "0"
        Assert.Null(op.ManualReceiverMass); // " -1 "
        Assert.Equal("DEMO:204:M_R5:L", op.SourceTag);
        Assert.Equal("DEMO:304:Q_HEAVYBENZIN_IN_SUM:T", op.ReceiverTag);
        Assert.Equal(4, op.RowNumber);
    }

    [Fact]
    public void Edge_row5_parses_ru_and_iso_date_strings_and_comma_masses()
    {
        var op = ExcelOperationsReader.Read(Edge)[4];
        Assert.Equal(new DateTime(2026, 12, 7, 12, 30, 0), op.Start);
        Assert.Equal(new DateTime(2026, 12, 7, 14, 45, 0), op.End);
        Assert.Equal(100.5, op.SourceMeasuredMass);
        Assert.Equal(100.5, op.ReceiverMeasuredMass);
        Assert.Null(op.ManualSourceMass);
        Assert.Null(op.ManualReceiverMass);
        Assert.Equal(5, op.RowNumber);
    }

    [Fact]
    public void Edge_row6_parses_invariant_and_ru_number_strings()
    {
        var op = ExcelOperationsReader.Read(Edge)[5];
        Assert.Equal(2.5, op.SourceMeasuredMass);
        Assert.Equal(3.25, op.ReceiverMeasuredMass);
        Assert.Equal(2.5, op.SourceMass);
        Assert.Equal(3.25, op.ReceiverMass);
        Assert.Null(op.ManualSourceMass); // пробельная строка
        Assert.Null(op.ManualReceiverMass);
        Assert.Equal(6, op.RowNumber);
    }

    [Fact]
    public void Edge_row7_empty_optional_columns_become_null()
    {
        var op = ExcelOperationsReader.Read(Edge)[6];
        Assert.Equal("ДЕМО:Резервуар 207 (бензин)", op.SourceName);
        Assert.Null(op.SourceProduct);
        Assert.Null(op.ReceiverProduct);
        Assert.Null(op.Uid);
        Assert.Null(op.SourceTag);
        Assert.Null(op.ReceiverTag);
        Assert.Null(op.ShiftMasses);
        Assert.Equal(10.0, op.SourceMeasuredMass);
        Assert.Equal(10.0, op.ReceiverMeasuredMass);
        Assert.Equal(7, op.RowNumber);
    }

    [Fact]
    public void Edge_row8_zero_source_preserved_and_non_positive_manuals_ignored()
    {
        var op = ExcelOperationsReader.Read(Edge)[7];
        Assert.Equal("ДЕМО:Резервуар 208 (бензин)", op.SourceName);
        Assert.Equal(0.0, op.SourceMeasuredMass);
        Assert.Equal(0.0, op.SourceMass);
        Assert.Equal(5.5, op.ReceiverMeasuredMass);
        Assert.Equal(5.5, op.ReceiverMass);
        Assert.Null(op.ManualSourceMass); // 0
        Assert.Null(op.ManualReceiverMass); // -1
        Assert.False(op.HasManualInput);
        Assert.Equal(8, op.RowNumber); // служебные строки не сдвинули нумерацию
    }

    [Fact]
    public void Edge_row9_manual_receiver_overrides_missing_measured_without_touching_source()
    {
        var op = ExcelOperationsReader.Read(Edge)[8];
        Assert.Equal("ДЕМО:Резервуар 209 (дизель)", op.SourceName);
        Assert.Equal("ДЕМО:Установка 309 (дизель)", op.ReceiverName);
        Assert.Equal(80.0, op.SourceMeasuredMass);
        Assert.Equal(80.0, op.SourceMass);
        Assert.Null(op.ManualSourceMass);
        Assert.Null(op.ReceiverMeasuredMass); // -1 → нет приборной массы
        Assert.Equal(70.25, op.ManualReceiverMass);
        Assert.Equal(70.25, op.ReceiverMass);
        Assert.True(op.HasManualReceiver);
        Assert.False(op.HasManualSource);
        Assert.Equal(new DateTime(2026, 12, 8, 0, 0, 0), op.Start);
        Assert.Equal(new DateTime(2026, 12, 8, 1, 0, 0), op.End);
        Assert.Equal(9, op.RowNumber);
    }

    [Fact]
    public void Deep_sheet_finds_header_in_row_55_and_reads_long_manual_headers()
    {
        var ops = ExcelOperationsReader.Read(Edge, "Операции_глубоко");
        var op = Assert.Single(ops);
        Assert.Equal(1, op.RowNumber);
        Assert.Equal("ДЕМО:Глубокий резервуар", op.SourceName);
        Assert.Equal("ДЕМО:Глубокая установка", op.ReceiverName);
        Assert.Equal(11.0, op.SourceMeasuredMass);
        Assert.Equal(22.0, op.ReceiverMeasuredMass);
        Assert.Equal(3.5, op.ManualSourceMass); // «Ручной ввод массы источника» = "3,5"
        Assert.Null(op.ManualReceiverMass);
        Assert.Equal(3.5, op.SourceMass); // ручной ввод заменяет приборную
        Assert.Equal(22.0, op.ReceiverMass);
        Assert.Equal("DEMO:DEEP:M_R5:L", op.SourceTag);
        Assert.Equal("DEMO:DEEP:Q_OUT_SUM:T", op.ReceiverTag);
    }

    [Fact]
    public void Deep_sheet_lookup_ignores_spaces_and_case_in_sheet_name()
    {
        var ops = ExcelOperationsReader.Read(Edge, "операции глубоко");
        Assert.Single(ops);
        Assert.Equal("ДЕМО:Глубокий резервуар", ops[0].SourceName);
    }

    [Fact]
    public void Sheet_with_header_beyond_search_limit_throws_clear_error()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ExcelOperationsReader.Read(Edge, "Операции_поздно"));
        Assert.Contains("заголовков", ex.Message);
        Assert.Contains("Операции_поздно", ex.Message);
    }

    // ------------------------------------------------------------------ bulk 414 fixture

    [Fact]
    public void Shift_fixture_reads_all_414_mapped_operations_with_contiguous_row_numbers()
    {
        var ops = ExcelOperationsReader.Read(Shift);

        Assert.Equal(414, ops.Count);
        Assert.Equal(Enumerable.Range(1, 414), ops.Select(o => o.RowNumber));
        Assert.DoesNotContain(ops, o => o.SourceName == "Итого");
        Assert.DoesNotContain(ops, o => string.IsNullOrWhiteSpace(o.SourceName) || string.IsNullOrWhiteSpace(o.ReceiverName));
        Assert.Equal(414, ops.Select(o => o.Uid).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Shift_fixture_first_and_last_rows_match_generator_formula()
    {
        var ops = ExcelOperationsReader.Read(Shift);

        var first = ops[0];
        Assert.Equal("Цех 2.Резервуар 101", first.SourceName);
        Assert.Equal("Цех 3.Установка 201", first.ReceiverName);
        Assert.Equal(new DateTime(2026, 12, 7, 12, 2, 0), first.Start);
        Assert.Equal(new DateTime(2026, 12, 7, 12, 32, 0), first.End);
        Assert.Equal("Дизель", first.SourceProduct);
        Assert.Equal(57.1, first.SourceMeasuredMass);
        Assert.Equal(57.1, first.ReceiverMeasuredMass);
        Assert.Equal(57.1, first.SourceMass);
        Assert.Equal(57.1, first.ReceiverMass);
        Assert.Equal("{BBBBBBBB-0000-4000-8000-000000000001}", first.Uid);
        Assert.Equal("DEMO:BULK001:M_R5:L", first.SourceTag);
        Assert.Equal("DEMO:BULK001:Q_OUT_SUM:T", first.ReceiverTag);

        var last = ops[413];
        Assert.Equal(414, last.RowNumber);
        Assert.Equal("Цех 5.Резервуар 514", last.SourceName);
        Assert.Equal("Цех 1.Установка 201", last.ReceiverName);
        Assert.Equal(new DateTime(2026, 12, 8, 1, 48, 0), last.Start);
        Assert.Equal(new DateTime(2026, 12, 8, 2, 18, 0), last.End);
        Assert.Equal("Бензин", last.SourceProduct); // 414 % 3 == 0
        Assert.Equal(98.4, last.SourceMeasuredMass);
        Assert.Equal(98.4, last.ReceiverMeasuredMass);
        Assert.Equal("{BBBBBBBB-0000-4000-8000-000000000414}", last.Uid);
        Assert.Equal("DEMO:BULK414:M_R5:L", last.SourceTag);
        Assert.Equal("DEMO:BULK414:Q_OUT_SUM:T", last.ReceiverTag);
    }

    [Fact]
    public void Shift_fixture_products_mix_and_manual_columns_absent_mean_no_manual()
    {
        var ops = ExcelOperationsReader.Read(Shift);

        Assert.Equal(138, ops.Count(o => o.SourceProduct == "Бензин"));
        Assert.Equal(138, ops.Count(o => o.SourceProduct == "Дизель"));
        Assert.Equal(138, ops.Count(o => o.SourceProduct == "Тяжёлый бензин"));
        Assert.All(ops, o =>
        {
            Assert.Equal(o.SourceProduct, o.ReceiverProduct);
            Assert.Null(o.ManualSourceMass);
            Assert.Null(o.ManualReceiverMass);
            Assert.False(o.HasManualInput);
            Assert.Equal(o.SourceMeasuredMass, o.ReceiverMeasuredMass);
            Assert.True(o.SourceMass > 0);
            Assert.True(o.End > o.Start);
        });
        Assert.All(ops, o => Assert.Null(o.ShiftMasses));
    }
}

public class ExcelParsingHelpersTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("-", null)]
    [InlineData("—", null)]
    [InlineData("–", null)]
    [InlineData("abc", null)]
    [InlineData("#Н/Д", null)]
    [InlineData("100,5", 100.5)]
    [InlineData("100.5", 100.5)]
    [InlineData("100", 100.0)]
    [InlineData("0", 0.0)]
    [InlineData("-1", -1.0)]
    [InlineData("-12,5", -12.5)]
    [InlineData("−12,5", -12.5)] // U+2212
    [InlineData("1 234,5", 1234.5)]
    [InlineData("1\u00A0234,5", 1234.5)]
    [InlineData("1 234,5 т", 1234.5)]
    [InlineData("1 234,5т", 1234.5)]
    [InlineData("1 234,5 т.", 1234.5)]
    [InlineData("100 т", 100.0)]
    [InlineData("1,234.5", 1234.5)]
    [InlineData("1.234,5", 1234.5)]
    [InlineData("1.234.567", 1234567.0)]
    [InlineData("1,234,567.89", 1234567.89)]
    [InlineData("7,75", 7.75)]
    public void ToDouble_parses_numbers_strings_and_missing_markers(string? raw, double? expected)
    {
        var actual = ExcelOperationsReader.ToDouble(raw);
        if (expected is null) Assert.Null(actual);
        else Assert.Equal(expected.Value, actual!.Value, 9);
    }

    [Fact]
    public void ToDouble_handles_numeric_types_zero_and_nan()
    {
        Assert.Equal(100.5, ExcelOperationsReader.ToDouble(100.5));
        Assert.Equal(10.0, ExcelOperationsReader.ToDouble(10));
        Assert.Equal(10.0, ExcelOperationsReader.ToDouble(10L));
        Assert.Equal(10.0, ExcelOperationsReader.ToDouble((short)10));
        Assert.Equal(10.0, ExcelOperationsReader.ToDouble(10m));
        Assert.Equal(10.5f, ExcelOperationsReader.ToDouble(10.5f));
        Assert.Equal(0.0, ExcelOperationsReader.ToDouble(0));
        Assert.Null(ExcelOperationsReader.ToDouble(double.NaN));
        Assert.Null(ExcelOperationsReader.ToDouble(double.PositiveInfinity));
        Assert.Null(ExcelOperationsReader.ToDouble(DBNull.Value));
    }

    [Fact]
    public void ToDate_passes_datetime_through()
    {
        var value = new DateTime(2026, 9, 30, 12, 1, 0);
        Assert.Equal(value, ExcelOperationsReader.ToDate(value));
    }

    [Fact]
    public void ToDate_converts_oa_numbers_and_oa_strings()
    {
        var expected = new DateTime(2026, 9, 30, 12, 0, 0);
        var oa = expected.ToOADate();
        Assert.Equal(expected, ExcelOperationsReader.ToDate(oa));
        Assert.Equal(expected, ExcelOperationsReader.ToDate((float)oa));
        Assert.Equal(expected, ExcelOperationsReader.ToDate((decimal)oa));
        Assert.Equal(expected, ExcelOperationsReader.ToDate(oa.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(expected, ExcelOperationsReader.ToDate(new DateTime(2026, 9, 30).ToOADate().ToString("0") + ",5"));
    }

    [Theory]
    [InlineData("30.09.2026 12:01", 2026, 9, 30, 12, 1, 0)]
    [InlineData("30.09.2026 12:01:05", 2026, 9, 30, 12, 1, 5)]
    [InlineData("2026-09-30T12:01:00", 2026, 9, 30, 12, 1, 0)]
    [InlineData("2026-09-30 12:01:00", 2026, 9, 30, 12, 1, 0)]
    [InlineData("30.09.2026", 2026, 9, 30, 0, 0, 0)]
    public void ToDate_parses_ru_and_invariant_strings(string raw, int y, int mo, int d, int h, int mi, int s)
    {
        Assert.Equal(new DateTime(y, mo, d, h, mi, s), ExcelOperationsReader.ToDate(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("не дата")]
    [InlineData("#Н/Д")]
    public void ToDate_returns_null_for_empty_or_invalid(string? raw)
    {
        Assert.Null(ExcelOperationsReader.ToDate(raw));
    }

    [Fact]
    public void ToDate_null_and_dbnull_return_null()
    {
        Assert.Null(ExcelOperationsReader.ToDate(null));
        Assert.Null(ExcelOperationsReader.ToDate(DBNull.Value));
    }

    [Theory]
    [InlineData(-1.0, null)]
    [InlineData(-0.001, null)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.001, 0.001)]
    [InlineData(58.5, 58.5)]
    public void Measured_mass_sanitizer_keeps_zero_and_drops_negatives(double raw, double? expected)
    {
        Assert.Equal(expected, ExcelOperationsReader.SanitizeMass(raw));
        Assert.Equal(expected, TransferQuery.SanitizeMeasured(raw));
    }

    [Fact]
    public void Measured_mass_sanitizer_drops_null_nan_and_infinity()
    {
        Assert.Null(ExcelOperationsReader.SanitizeMass(null));
        Assert.Null(ExcelOperationsReader.SanitizeMass(double.NaN));
        Assert.Null(ExcelOperationsReader.SanitizeMass(double.PositiveInfinity));
        Assert.Null(TransferQuery.SanitizeMeasured(null));
        Assert.Null(TransferQuery.SanitizeMeasured(double.NegativeInfinity));
    }

    [Theory]
    [InlineData(-1.0, null)]
    [InlineData(0.0, null)]
    [InlineData(0.0001, 0.0001)]
    [InlineData(75.0, 75.0)]
    public void Positive_manual_mass_only_accepts_positive(double raw, double? expected)
    {
        Assert.Equal(expected, ExcelOperationsReader.PositiveMass(raw));
        Assert.Equal(expected, TransferQuery.PositiveMass(raw));
    }

    [Fact]
    public void Positive_manual_mass_rejects_null_nan_and_infinity()
    {
        Assert.Null(ExcelOperationsReader.PositiveMass(null));
        Assert.Null(ExcelOperationsReader.PositiveMass(double.NaN));
        Assert.Null(ExcelOperationsReader.PositiveMass(double.PositiveInfinity));
    }

    [Theory]
    [InlineData("Название приёмника", "названиеприемника")]
    [InlineData("  Ручной ввод массы (ист.) ", "ручнойвводмассыист")]
    [InlineData("UID операции", "uidоперации")]
    [InlineData("Ёлка-Ёж 42", "елкаеж42")]
    [InlineData(null, "")]
    public void Normalize_header_folds_yo_case_and_punctuation(string? raw, string expected)
    {
        Assert.Equal(expected, ExcelOperationsReader.Normalize(raw));
    }
}
