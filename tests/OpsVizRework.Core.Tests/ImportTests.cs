using System.Data;
using System.Text.RegularExpressions;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

public class TransferQuerySqlTests
{
    private static readonly Regex MutatingKeyword = new(
        @"\b(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|EXEC|EXECUTE|TRUNCATE|CREATE|GRANT|REVOKE|INTO|SP_)\w*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string Squash(string sql) => Regex.Replace(sql.Trim(), @"\s+", " ");

    [Fact]
    public void Operations_sql_is_exact_legacy_select()
    {
        const string expected =
            "SELECT oms.Transfer.TransferUID, oms.Transfer.StartTime, oms.Transfer.EndTime, " +
            "ObjectSource.ObjectName AS SourceName, ObjectDestination.ObjectName AS DestinationName, " +
            "ProductSource.ProductName AS SourceProduct, ProductDestination.ProductName AS DestProduct, " +
            "oms.Transfer.SourceFlow, oms.Transfer.DestFlow, " +
            "oms.Transfer.SourceMass, oms.Transfer.DestinationMass, oms.Transfer.ShiftMasses, " +
            "oms.Transfer.SourceTagMass, oms.Transfer.DestTagMass, " +
            "oms.Transfer.SourceMassManualInput, oms.Transfer.DestinationMassManualInput " +
            "FROM oms.Transfer " +
            "INNER JOIN oms.Object AS ObjectSource ON oms.Transfer.SourceUID = ObjectSource.ObjectUID " +
            "INNER JOIN oms.Object AS ObjectDestination ON oms.Transfer.DestinationUID = ObjectDestination.ObjectUID " +
            "LEFT OUTER JOIN oms.Product AS ProductDestination ON oms.Transfer.DestProductUID = ProductDestination.ProductUID " +
            "LEFT OUTER JOIN oms.Product AS ProductSource ON oms.Transfer.SourceProductUID = ProductSource.ProductUID " +
            "WHERE (ObjectSource.ObjectName <> ObjectDestination.ObjectName) " +
            "AND oms.Transfer.StartTime >= @startTime AND oms.Transfer.StartTime <= @endTime " +
            "AND (oms.Transfer.EndTime <= @endTime OR oms.Transfer.EndTime IS NULL) " +
            "ORDER BY oms.Transfer.StartTime, oms.Transfer.EndTime";

        Assert.Equal(expected, Squash(TransferQuery.Sql));
    }

    [Fact]
    public void Operations_sql_is_select_only_single_statement()
    {
        var sql = TransferQuery.Sql.Trim();
        Assert.StartsWith("SELECT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(';', sql);
        Assert.DoesNotMatch(MutatingKeyword, sql);
    }

    [Fact]
    public void OleDb_sql_replaces_named_parameters_with_positional_placeholders_and_matches_parameter_count()
    {
        var sql = OleDbTransferLoader.BuildOleDbSql();
        Assert.DoesNotContain("@startTime", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@endTime", sql, StringComparison.OrdinalIgnoreCase);
        // @endTime в проверенном SQL встречается дважды, поэтому позиционных «?» три.
        Assert.Equal(OleDbTransferLoader.OleDbParameterCount, sql.Count(c => c == '?'));
        Assert.Equal(3, sql.Count(c => c == '?'));
        Assert.Contains("oms.Transfer.StartTime >= ?", sql);
        Assert.Contains("oms.Transfer.StartTime <= ?", sql);
        Assert.Contains("oms.Transfer.EndTime <= ?", sql);
        Assert.StartsWith("SELECT ", sql.Trim(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(MutatingKeyword, sql);
        // SQL остаётся тем же проверенным SELECT, меняются только параметры.
        Assert.Equal(Squash(TransferQuery.Sql).Replace("@startTime", "?").Replace("@endTime", "?"), Squash(sql));
    }
}

public class ConnectionStringTests
{
    [Fact]
    public void Default_matches_legacy_and_has_encrypt_off_and_trusted_certificate()
    {
        var cs = SqlTransferLoader.DefaultConnectionString;
        Assert.Equal(
            "Data Source=PISQL3;Initial Catalog=iomsdb;Integrated Security=SSPI;Encrypt=False;TrustServerCertificate=True",
            cs);
        Assert.Contains("PISQL3", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("iomsdb", cs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Normalize_strips_oledb_provider_and_adds_security_keys()
    {
        var cs = SqlTransferLoader.NormalizeConnectionString(
            "Provider=SQLOLEDB;Data Source=PISQL3;Initial Catalog=iomsdb;Integrated Security=SSPI");
        Assert.DoesNotContain("Provider", cs, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Data Source=PISQL3", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Encrypt=False", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TrustServerCertificate=True", cs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Normalize_strips_provider_in_the_middle_and_keeps_other_keys()
    {
        var cs = SqlTransferLoader.NormalizeConnectionString(
            "Data Source=SERVER;Provider=MSOLEDBSQL;Initial Catalog=db;Integrated Security=SSPI");
        Assert.DoesNotContain("Provider", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Data Source=SERVER", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Initial Catalog=db", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Integrated Security=SSPI", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Encrypt=False", cs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Normalize_adds_both_security_keys_when_missing()
    {
        var cs = SqlTransferLoader.NormalizeConnectionString("Data Source=SERVER;Initial Catalog=db;Integrated Security=SSPI");
        Assert.Contains("Encrypt=False", cs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TrustServerCertificate=True", cs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Normalize_keeps_explicit_security_settings()
    {
        var cs = SqlTransferLoader.NormalizeConnectionString(
            "Data Source=SERVER;Initial Catalog=db;Encrypt=True;TrustServerCertificate=False");
        Assert.Contains("Encrypt=True", cs);
        Assert.Contains("TrustServerCertificate=False", cs);
        Assert.DoesNotContain("Encrypt=False", cs);
        Assert.DoesNotContain("TrustServerCertificate=True", cs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_empty_or_missing_returns_default(string? raw)
    {
        Assert.Equal(SqlTransferLoader.DefaultConnectionString, SqlTransferLoader.NormalizeConnectionString(raw));
    }

    [Fact]
    public void OleDb_string_is_built_from_sqlclient_string_without_sqlclient_security_keys()
    {
        var oledb = SqlTransferLoader.BuildOleDbConnectionString(
            "Data Source=PISQL3;Initial Catalog=iomsdb;Integrated Security=SSPI;Encrypt=False;TrustServerCertificate=True");
        Assert.StartsWith("Provider=SQLOLEDB;", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Data Source=PISQL3", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Initial Catalog=iomsdb", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Integrated Security=SSPI", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Encrypt", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TrustServerCertificate", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Connect Timeout=", oledb, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OleDb_string_uses_sql_credentials_and_custom_timeout_when_not_integrated()
    {
        var oledb = SqlTransferLoader.BuildOleDbConnectionString(
            "Data Source=SERVER;Initial Catalog=db;User ID=reader;Password=not-a-real-secret;Connect Timeout=7");
        Assert.Contains("Provider=SQLOLEDB;", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("User ID=reader", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Password=not-a-real-secret", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Connect Timeout=7", oledb, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Integrated Security", oledb, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DatabaseLoadException_lists_both_attempts()
    {
        var attempts = new[] { "1) SqlClient: нет связи", "2) OLE DB (SQLOLEDB): провайдер не найден" };
        var ex = new DatabaseLoadException(attempts);
        Assert.Same(attempts, ex.Attempts);
        Assert.Contains("Не удалось загрузить операции из базы", ex.Message);
        Assert.Contains("1) SqlClient: нет связи", ex.Message);
        Assert.Contains("2) OLE DB (SQLOLEDB): провайдер не найден", ex.Message);
    }

    [Fact]
    public void Load_wraps_both_failed_attempts_without_touching_network()
    {
        // Некорректный Connect Timeout валит обе попытки ещё до обращения к серверу:
        // SqlClient — при разборе строки, OLE DB — при построении строки подключения.
        // Так проверяем контракт DatabaseLoadException без живого SQL Server.
        var ex = Assert.Throws<DatabaseLoadException>(() =>
            SqlTransferLoader.Load(
                new DateRange(new DateTime(2026, 12, 7, 12, 0, 1), new DateTime(2026, 12, 8, 12, 0, 1)),
                "Data Source=PISQL3;Initial Catalog=iomsdb;Integrated Security=SSPI;Connect Timeout=not-a-number"));

        Assert.Equal(2, ex.Attempts.Count);
        Assert.StartsWith("1) SqlClient:", ex.Attempts[0]);
        Assert.StartsWith("2) OLE DB (SQLOLEDB):", ex.Attempts[1]);
        Assert.Contains(ex.Attempts[0], ex.Message);
        Assert.Contains(ex.Attempts[1], ex.Message);
    }
}

public class TransferMappingTests
{
    private static readonly DateTime Start = new(2026, 9, 30, 12, 1, 0);
    private static readonly DateTime End = new(2026, 9, 30, 16, 0, 0);

    private static DataTable NewTable()
    {
        var table = new DataTable();
        foreach (var name in new[]
                 {
                     "TransferUID", "StartTime", "EndTime", "SourceName", "DestinationName",
                     "SourceProduct", "DestProduct", "SourceFlow", "DestFlow",
                     "SourceMass", "DestinationMass", "ShiftMasses",
                     "SourceTagMass", "DestTagMass", "SourceMassManualInput", "DestinationMassManualInput"
                 })
            table.Columns.Add(name, typeof(object));
        return table;
    }

    private sealed class RowBuilder
    {
        private readonly DataRow _row;

        public RowBuilder(DataTable table)
        {
            _row = table.NewRow();
            _row["TransferUID"] = "uid-1";
            _row["StartTime"] = Start;
            _row["EndTime"] = End;
            _row["SourceName"] = "Цех 1.Резервуар 1";
            _row["DestinationName"] = "Цех 2.Установка";
            _row["SourceProduct"] = "Бензин";
            _row["DestProduct"] = "Бензин";
            _row["SourceFlow"] = DBNull.Value;
            _row["DestFlow"] = DBNull.Value;
            _row["SourceMass"] = 100.25;
            _row["DestinationMass"] = 100.25;
            _row["ShiftMasses"] = DBNull.Value;
            _row["SourceTagMass"] = "TAG:SRC:1";
            _row["DestTagMass"] = "TAG:DST:1";
            _row["SourceMassManualInput"] = DBNull.Value;
            _row["DestinationMassManualInput"] = DBNull.Value;
        }

        public RowBuilder Set(string column, object? value)
        {
            _row[column] = value ?? DBNull.Value;
            return this;
        }

        public void AddTo(DataTable table) => table.Rows.Add(_row);
    }

    private static List<Operation> ReadAll(DataTable table)
    {
        using var reader = table.CreateDataReader();
        return TransferQuery.MapAll(reader);
    }

    private static List<Operation> ReadAll(DataTable table, CancellationToken ct)
    {
        using var reader = table.CreateDataReader();
        return TransferQuery.MapAll(reader, ct);
    }

    [Fact]
    public void Map_normal_row_cleans_strings_combines_flow_and_sets_measured_masses()
    {
        var table = NewTable();
        new RowBuilder(table)
            .Set("TransferUID", "  {11111111-1111-1111-1111-111111111111}  ")
            .Set("SourceName", "  Цех 1.Резервуар 1  ")
            .Set("DestinationName", " Цех 2.Установка ")
            .Set("SourceProduct", " Бензин ")
            .Set("SourceFlow", " Перекачка ")
            .Set("DestProduct", "")
            .Set("DestFlow", " Приём ")
            .Set("SourceMass", 100.5)
            .Set("DestinationMass", 101.25)
            .Set("SourceTagMass", "  TAG:SRC:1  ")
            .Set("DestTagMass", "   ")
            .Set("ShiftMasses", "  1: 100,5  ")
            .AddTo(table);

        var operation = Assert.Single(ReadAll(table));
        Assert.Equal("Цех 1.Резервуар 1", operation.SourceName);
        Assert.Equal("Цех 2.Установка", operation.ReceiverName);
        Assert.Equal(Start, operation.Start);
        Assert.Equal(End, operation.End);
        Assert.Equal("Бензин. Перекачка", operation.SourceProduct);
        Assert.Equal("Приём", operation.ReceiverProduct);
        Assert.Equal(100.5, operation.SourceMeasuredMass);
        Assert.Equal(101.25, operation.ReceiverMeasuredMass);
        Assert.Equal(100.5, operation.SourceMass);
        Assert.Equal(101.25, operation.ReceiverMass);
        Assert.Null(operation.ManualSourceMass);
        Assert.Null(operation.ManualReceiverMass);
        Assert.False(operation.HasManualInput);
        Assert.Equal("{11111111-1111-1111-1111-111111111111}", operation.Uid);
        Assert.Equal("TAG:SRC:1", operation.SourceTag);
        Assert.Null(operation.ReceiverTag);
        Assert.Equal("1: 100,5", operation.ShiftMasses);
        Assert.Equal(1, operation.RowNumber);
    }

    [Theory]
    [InlineData("Бензин", "Перекачка", "Бензин. Перекачка")]
    [InlineData("", "Приём", "Приём")]
    [InlineData("Бензин", "", "Бензин")]
    [InlineData("", "", null)]
    [InlineData("   ", "   ", null)]
    [InlineData(" Бензин ", " Перекачка ", "Бензин. Перекачка")]
    [InlineData("Бензин", null, "Бензин")]
    public void Product_combines_name_and_flow_like_legacy(string? product, string? flow, string? expected)
    {
        Assert.Equal(expected, TransferQuery.CombineProduct(product, flow));
    }

    [Fact]
    public void Negative_measured_mass_is_missing_and_zero_is_preserved()
    {
        var table = NewTable();
        new RowBuilder(table).Set("SourceMass", -1.0).Set("DestinationMass", 0.0).AddTo(table);
        new RowBuilder(table).Set("SourceMass", -0.01).Set("DestinationMass", -5.0).AddTo(table);
        new RowBuilder(table).Set("SourceMass", 45.0).Set("DestinationMass", -2.0).AddTo(table);

        var ops = ReadAll(table);
        Assert.Equal(3, ops.Count);

        Assert.Null(ops[0].SourceMeasuredMass);
        Assert.Null(ops[0].SourceMass);
        Assert.Equal(0.0, ops[0].ReceiverMeasuredMass);
        Assert.Equal(0.0, ops[0].ReceiverMass);
        Assert.Null(ops[0].ManualSourceMass);
        Assert.Null(ops[0].ManualReceiverMass);
        Assert.False(ops[0].HasManualInput);

        Assert.Null(ops[1].SourceMeasuredMass);
        Assert.Null(ops[1].ReceiverMeasuredMass);
        Assert.Null(ops[1].SourceMass);
        Assert.Null(ops[1].ReceiverMass);

        Assert.Equal(45.0, ops[2].SourceMeasuredMass);
        Assert.Equal(45.0, ops[2].SourceMass);
        Assert.Null(ops[2].ReceiverMeasuredMass);
        Assert.Null(ops[2].ReceiverMass);
        Assert.True(ops[2].NoData);
    }

    [Fact]
    public void Manual_input_only_applies_when_positive_and_keeps_measured_separate()
    {
        var table = NewTable();
        // -1 / 0 — ввода нет; приборные массы остаются как есть.
        new RowBuilder(table)
            .Set("SourceMass", 70.0).Set("DestinationMass", 70.0)
            .Set("SourceMassManualInput", -1.0).Set("DestinationMassManualInput", 0.0)
            .AddTo(table);
        // Положительный ручной ввод заменяет эффективную массу, приборная сохраняется.
        new RowBuilder(table)
            .Set("SourceMass", 65.0).Set("DestinationMass", 60.0)
            .Set("SourceMassManualInput", 70.0).Set("DestinationMassManualInput", 75.0)
            .AddTo(table);
        // Приборная отрицательная + ручной ввод > 0: measured = null, effective = manual.
        new RowBuilder(table)
            .Set("SourceMass", -1.0).Set("DestinationMass", -2.0)
            .Set("SourceMassManualInput", 80.0).Set("DestinationMassManualInput", 90.0)
            .AddTo(table);

        var ops = ReadAll(table);
        Assert.Equal(3, ops.Count);

        Assert.Null(ops[0].ManualSourceMass);
        Assert.Null(ops[0].ManualReceiverMass);
        Assert.False(ops[0].HasManualInput);
        Assert.Equal(70.0, ops[0].SourceMeasuredMass);
        Assert.Equal(70.0, ops[0].SourceMass);
        Assert.Equal(70.0, ops[0].ReceiverMass);

        Assert.Equal(70.0, ops[1].ManualSourceMass);
        Assert.Equal(75.0, ops[1].ManualReceiverMass);
        Assert.Equal(70.0, ops[1].AppliedManualSourceMass);
        Assert.Equal(75.0, ops[1].AppliedManualReceiverMass);
        Assert.True(ops[1].HasManualSource);
        Assert.True(ops[1].HasManualReceiver);
        Assert.Equal(65.0, ops[1].SourceMeasuredMass);
        Assert.Equal(60.0, ops[1].ReceiverMeasuredMass);
        Assert.Equal(70.0, ops[1].SourceMass);
        Assert.Equal(75.0, ops[1].ReceiverMass);

        Assert.Null(ops[2].SourceMeasuredMass);
        Assert.Null(ops[2].ReceiverMeasuredMass);
        Assert.Equal(80.0, ops[2].ManualSourceMass);
        Assert.Equal(90.0, ops[2].ManualReceiverMass);
        Assert.Equal(80.0, ops[2].SourceMass);
        Assert.Equal(90.0, ops[2].ReceiverMass);
    }

    [Fact]
    public void Blank_names_are_skipped_and_row_numbers_stay_contiguous()
    {
        var table = NewTable();
        new RowBuilder(table).Set("SourceName", "Объект А").Set("DestinationName", "Объект Б").AddTo(table);
        new RowBuilder(table).Set("SourceName", "   ").Set("DestinationName", "Объект В").AddTo(table);
        new RowBuilder(table).Set("SourceName", "Объект Г").Set("DestinationName", DBNull.Value).AddTo(table);
        new RowBuilder(table).Set("SourceName", DBNull.Value).Set("DestinationName", DBNull.Value).AddTo(table);
        new RowBuilder(table).Set("SourceName", "Объект Д").Set("DestinationName", "Объект Е").AddTo(table);
        new RowBuilder(table).Set("SourceName", "Объект Ж").Set("DestinationName", "Объект З").AddTo(table);

        var ops = ReadAll(table);
        Assert.Equal(3, ops.Count);
        Assert.Equal(new[] { "Объект А", "Объект Д", "Объект Ж" }, ops.Select(o => o.SourceName));
        Assert.Equal(new[] { 1, 2, 3 }, ops.Select(o => o.RowNumber));
    }

    [Fact]
    public void Map_returns_null_for_blank_names()
    {
        var table = NewTable();
        new RowBuilder(table).Set("SourceName", "").Set("DestinationName", "Объект Б").AddTo(table);
        new RowBuilder(table).Set("SourceName", "Объект А").Set("DestinationName", "  ").AddTo(table);
        using var reader = table.CreateDataReader();
        while (reader.Read()) Assert.Null(TransferQuery.Map(reader));
    }

    [Fact]
    public void Missing_start_becomes_min_value_and_missing_end_means_open()
    {
        var table = NewTable();
        new RowBuilder(table).Set("StartTime", DBNull.Value).Set("EndTime", DBNull.Value).AddTo(table);
        new RowBuilder(table).Set("StartTime", Start).Set("EndTime", DBNull.Value).AddTo(table);
        new RowBuilder(table).Set("StartTime", Start).Set("EndTime", End).AddTo(table);

        var ops = ReadAll(table);
        Assert.Equal(DateTime.MinValue, ops[0].Start);
        Assert.Null(ops[0].End);
        Assert.True(ops[0].IsOpen);
        Assert.Equal(Start, ops[1].Start);
        Assert.Null(ops[1].End);
        Assert.False(ops[2].IsOpen);
        Assert.Equal(End, ops[2].End);
    }

    [Fact]
    public void String_numbers_and_nulls_in_sql_rows_are_parsed()
    {
        var table = NewTable();
        new RowBuilder(table)
            .Set("SourceMass", "100,5").Set("DestinationMass", "1 234,5")
            .Set("SourceMassManualInput", "75,25").Set("DestinationMassManualInput", "-1")
            .AddTo(table);
        new RowBuilder(table).Set("SourceMass", DBNull.Value).Set("DestinationMass", DBNull.Value).AddTo(table);

        var ops = ReadAll(table);
        Assert.Equal(100.5, ops[0].SourceMeasuredMass);
        Assert.Equal(1234.5, ops[0].ReceiverMeasuredMass);
        Assert.Equal(75.25, ops[0].ManualSourceMass);
        Assert.Null(ops[0].ManualReceiverMass);
        Assert.Equal(75.25, ops[0].SourceMass);
        Assert.Equal(1234.5, ops[0].ReceiverMass);
        Assert.Null(ops[1].SourceMeasuredMass);
        Assert.Null(ops[1].ReceiverMeasuredMass);
        Assert.Null(ops[1].SourceMass);
        Assert.Null(ops[1].ReceiverMass);
    }

    [Fact]
    public void Map_uses_explicit_row_number_and_defaults_to_one()
    {
        var table = NewTable();
        new RowBuilder(table).AddTo(table);
        new RowBuilder(table).AddTo(table);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        Assert.Equal(1, TransferQuery.Map(reader)!.RowNumber);
        Assert.Equal(7, TransferQuery.Map(reader, 7)!.RowNumber);
    }

    [Fact]
    public void Map_produces_effective_masses_via_model_and_delta_percentages()
    {
        var table = NewTable();
        new RowBuilder(table).Set("SourceMass", 210.0).Set("DestinationMass", 196.0).AddTo(table);
        var op = Assert.Single(ReadAll(table));
        Assert.Equal(210.0, op.SourceMass);
        Assert.Equal(196.0, op.ReceiverMass);
        Assert.Equal(-14.0, op.Delta);
        Assert.Equal(14.0 / 210.0 * 100.0, op.DeltaPct!.Value, 9);
    }

    [Fact]
    public void MapAll_honors_cancellation()
    {
        var table = NewTable();
        new RowBuilder(table).AddTo(table);
        new RowBuilder(table).AddTo(table);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ReadAll(table, cts.Token));
    }
}

public class AuditLoaderTests
{
    private static readonly Regex MutatingKeyword = new(
        @"\b(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|EXEC|EXECUTE|TRUNCATE|CREATE|GRANT|REVOKE|INTO|SP_)\w*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact]
    public void Audit_chunk_size_is_300_as_legacy()
    {
        Assert.Equal(300, AuditLoader.ChunkSize);
    }

    [Fact]
    public void SqlClient_audit_sql_uses_try_convert_with_named_parameters()
    {
        var sql = AuditLoader.BuildAuditSql(3);
        Assert.StartsWith("SELECT ", sql.Trim(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TRY_CONVERT(uniqueidentifier, @id0)", sql);
        Assert.Contains("TRY_CONVERT(uniqueidentifier, @id1)", sql);
        Assert.Contains("TRY_CONVERT(uniqueidentifier, @id2)", sql);
        Assert.Contains(
            "WHERE [TransferId] IN (TRY_CONVERT(uniqueidentifier, @id0), TRY_CONVERT(uniqueidentifier, @id1), TRY_CONVERT(uniqueidentifier, @id2))",
            sql);
        Assert.DoesNotContain("?", sql);
        Assert.Contains("[iomsdb].[oms].[Audit]", sql);
        Assert.Contains("CAST([Changeset] AS varchar(max)) AS [Changeset]", sql);
        Assert.Contains("ORDER BY [ActionTime]", sql);
        Assert.DoesNotContain(';', sql);
        Assert.DoesNotMatch(MutatingKeyword, sql);
    }

    [Fact]
    public void OleDb_audit_sql_uses_positional_try_convert_placeholders()
    {
        var sql = AuditLoader.BuildAuditSql(2, oleDb: true);
        Assert.StartsWith("SELECT ", sql.Trim(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, Regex.Matches(sql, @"TRY_CONVERT\(uniqueidentifier, \?\)").Count);
        Assert.Equal(2, sql.Count(c => c == '?'));
        Assert.DoesNotContain("@id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[iomsdb].[oms].[Audit]", sql);
        Assert.DoesNotContain(';', sql);
        Assert.DoesNotMatch(MutatingKeyword, sql);
    }

    [Fact]
    public void BuildAuditSql_rejects_non_positive_parameter_count()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AuditLoader.BuildAuditSql(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AuditLoader.BuildAuditSql(-1, oleDb: true));
    }

    [Fact]
    public void NormalizeUids_trims_drops_empty_and_dedupes_case_insensitively()
    {
        var uids = AuditLoader.NormalizeUids(new[] { " {A} ", "{a}", "", "   ", null, "{B}", "{b}", "{C}", "{c}" });
        Assert.Equal(new[] { "{A}", "{B}", "{C}" }, uids);
    }

    [Fact]
    public void Load_with_no_uids_returns_empty_without_connecting()
    {
        const string bogus = "Data Source=PISQL3;Connect Timeout=not-a-number";
        Assert.Empty(AuditLoader.Load(Array.Empty<string>(), bogus));
        Assert.Empty(AuditLoader.Load(new[] { "", "   ", null! }, bogus));
    }
}
