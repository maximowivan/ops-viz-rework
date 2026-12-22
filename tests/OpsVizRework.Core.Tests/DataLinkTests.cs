using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Export;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

public class DataLinkTests
{
    private static DateTime At(int hour, int minute = 0, int second = 0) => new(2026, 12, 22, hour, minute, second);

    private static Operation Op(int row, string? sourceTag, string? receiverTag, DateTime start, DateTime? end,
        string source = "Объект-A", string receiver = "Объект-B") => new()
    {
        RowNumber = row,
        SourceName = source,
        ReceiverName = receiver,
        SourceTag = sourceTag,
        ReceiverTag = receiverTag,
        Start = start,
        End = end,
        SourceMeasuredMass = 100,
        ReceiverMeasuredMass = 100
    };

    private static DataLinkSample Sample(IReadOnlyList<DataLinkSample> samples, string tag) =>
        samples.Single(s => string.Equals(s.Tag, tag, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Collect_walks_linked_tags_from_marked_operations_and_gathers_all_boundaries()
    {
        // T1 —(T1→T2)— T2 —(T2→T3)— T3 —(T3→T4)— T4; T9 — несвязанный тег.
        var op1 = Op(1, "T1", "T2", At(9), At(10));   // отмеченная
        var op2 = Op(2, "T2", "T3", At(11), At(12));
        var op3 = Op(3, "T3", "T4", At(13), At(14));
        var op4 = Op(4, "T9", null, At(15), At(16));
        var all = new[] { op1, op2, op3, op4 };

        var samples = DataLinkCollector.Collect(new[] { op1 }, all, At(16));

        Assert.Equal(new[] { "T1", "T2", "T3", "T4" }, samples.Select(s => s.Tag));

        // Оба тега отмеченной операции — начальные (глубина 0), поэтому их цепочки начинаются с себя.
        Assert.Equal(new[] { "T1" }, Sample(samples, "T1").Chain);
        Assert.Equal(new[] { "T2" }, Sample(samples, "T2").Chain);
        Assert.Equal(new[] { "T2", "T3" }, Sample(samples, "T3").Chain);
        Assert.Equal(new[] { "T2", "T3", "T4" }, Sample(samples, "T4").Chain);

        // Времена — начало и конец каждой операции, содержащей тег (без фильтра по периоду).
        Assert.Equal(new[] { At(9), At(10) }, Sample(samples, "T1").Times);
        Assert.Equal(new[] { At(9), At(10), At(11), At(12) }, Sample(samples, "T2").Times);
        Assert.Equal(new[] { At(11), At(12), At(13), At(14) }, Sample(samples, "T3").Times);
        Assert.Equal(new[] { At(13), At(14) }, Sample(samples, "T4").Times);
    }

    [Fact]
    public void MaxDepth_limits_discovered_tags_but_times_of_kept_tags_include_all_operations()
    {
        var op1 = Op(1, "T1", "T2", At(9), At(10));
        var op2 = Op(2, "T2", "T3", At(11), At(12));
        var op3 = Op(3, "T3", "T4", At(13), At(14));
        var all = new[] { op1, op2, op3 };

        var depth1 = DataLinkCollector.Collect(new[] { op1 }, all, At(16), maxDepth: 1);
        Assert.Equal(new[] { "T1", "T2", "T3" }, depth1.Select(s => s.Tag));
        Assert.Equal(new[] { "T2", "T3" }, Sample(depth1, "T3").Chain);
        // T3 остаётся в выборке и получает времена из ОБЕИХ операций с T3, включая op3 (T3→T4).
        Assert.Equal(new[] { At(11), At(12), At(13), At(14) }, Sample(depth1, "T3").Times);

        var depth0 = DataLinkCollector.Collect(new[] { op1 }, all, At(16), maxDepth: 0);
        Assert.Equal(new[] { "T1", "T2" }, depth0.Select(s => s.Tag));
        Assert.Equal(new[] { At(9), At(10), At(11), At(12) }, Sample(depth0, "T2").Times);

        var negative = DataLinkCollector.Collect(new[] { op1 }, all, At(16), maxDepth: -5);
        Assert.Equal(new[] { "T1", "T2" }, negative.Select(s => s.Tag));
    }

    [Fact]
    public void Open_operation_uses_processed_time_as_end()
    {
        var op = Op(1, "T1", null, At(9), null);
        var processedAt = At(15);

        var samples = DataLinkCollector.Collect(new[] { op }, new[] { op }, processedAt);

        var sample = Assert.Single(samples);
        Assert.Equal("T1", sample.Tag);
        Assert.Equal(new[] { At(9), processedAt }, sample.Times);
        Assert.Equal(new[] { "T1" }, sample.Chain);
    }

    [Fact]
    public void Shift_boundaries_are_normalized_and_next_day_times_are_kept()
    {
        // 08:01:00 → 08:00:01 тех же суток; 07:59:59 → 08:00:00 тех же суток (как в старом TagCollector/findrecursive).
        var op1 = Op(1, "T1", null, At(8, 1, 0), At(9));
        var lateEnd = new DateTime(2026, 12, 23, 7, 59, 59);
        var op2 = Op(2, "T1", null, At(10), lateEnd);
        var nextDayStart = new DateTime(2026, 12, 23, 9, 0, 0);
        var processedAt = new DateTime(2026, 12, 23, 15, 30, 0);
        var op3 = Op(3, "T1", null, nextDayStart, null);

        var samples = DataLinkCollector.Collect(new[] { op1 }, new[] { op1, op2, op3 }, processedAt);

        var sample = Assert.Single(samples);
        Assert.Equal(new[]
        {
            new DateTime(2026, 12, 22, 8, 0, 1),
            At(9),
            At(10),
            new DateTime(2026, 12, 23, 8, 0, 0),
            nextDayStart,
            processedAt
        }, sample.Times);
    }

    [Fact]
    public void NormalizeStart_and_NormalizeEnd_only_touch_exact_shift_boundaries()
    {
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 1), DataLinkCollector.NormalizeStart(new DateTime(2026, 12, 22, 8, 1, 0)));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 1, 1), DataLinkCollector.NormalizeStart(new DateTime(2026, 12, 22, 8, 1, 1)));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 1), DataLinkCollector.NormalizeStart(new DateTime(2026, 12, 22, 8, 0, 1)));

        Assert.Equal(new DateTime(2026, 12, 23, 8, 0, 0), DataLinkCollector.NormalizeEnd(new DateTime(2026, 12, 23, 7, 59, 59)));
        Assert.Equal(new DateTime(2026, 12, 23, 7, 59, 58), DataLinkCollector.NormalizeEnd(new DateTime(2026, 12, 23, 7, 59, 58)));
        Assert.Equal(new DateTime(2026, 12, 23, 8, 0, 0), DataLinkCollector.NormalizeEnd(new DateTime(2026, 12, 23, 8, 0, 0)));
    }

    [Fact]
    public void Times_are_not_filtered_by_any_period()
    {
        var op1 = Op(1, "T1", null, At(9), At(10));
        var farFutureStart = new DateTime(2027, 1, 15, 10, 0, 0);
        var op2 = Op(2, "T1", null, farFutureStart, farFutureStart.AddHours(1));

        var samples = DataLinkCollector.Collect(new[] { op1 }, new[] { op1, op2 }, At(16));

        var sample = Assert.Single(samples);
        Assert.Equal(new[] { At(9), At(10), farFutureStart, farFutureStart.AddHours(1) }, sample.Times);
    }

    [Fact]
    public void Cycles_duplicate_tags_and_duplicate_times_are_safe()
    {
        // A↔B, у отмеченной операции тег A указан с обеих сторон в разном регистре.
        var op1 = Op(1, "A", "a", At(9), At(10));
        var op2 = Op(2, "A", "B", At(10), At(12));
        var op3 = Op(3, "B", "A", At(13), At(14));
        var all = new[] { op1, op2, op3 };

        var samples = DataLinkCollector.Collect(new[] { op1 }, all, At(16));

        Assert.Equal(new[] { "A", "B" }, samples.Select(s => s.Tag));
        Assert.Equal(new[] { "A" }, Sample(samples, "A").Chain);
        Assert.Equal(new[] { "A", "B" }, Sample(samples, "B").Chain);
        // 10:00 встречается как конец op1 и начало op2 — в выборке один момент.
        Assert.Equal(new[] { At(9), At(10), At(12), At(13), At(14) }, Sample(samples, "A").Times);
        Assert.Equal(new[] { At(10), At(12), At(13), At(14) }, Sample(samples, "B").Times);
    }

    [Fact]
    public void Seed_tag_with_invalid_start_keeps_end_time()
    {
        var op = Op(1, "T1", null, DateTime.MinValue, null);
        var processedAt = At(15);

        var samples = DataLinkCollector.Collect(new[] { op }, new[] { op }, processedAt);

        var sample = Assert.Single(samples);
        Assert.Equal("T1", sample.Tag);
        Assert.Equal(new[] { processedAt }, sample.Times);
    }

    [Fact]
    public void MaxTags_keeps_seeds_first_then_bfs_discovery_order_and_outputs_sorted()
    {
        // Начальные теги: Z1, Z2. От Z1 находится A1, от Z2 — A2.
        var marked = Op(1, "Z1", "Z2", At(9), At(10));
        var fromZ1 = Op(2, "Z1", "A1", At(11), At(12));
        var fromZ2 = Op(3, "Z2", "A2", At(13), At(14));
        var all = new[] { marked, fromZ1, fromZ2 };

        var full = DataLinkCollector.Collect(new[] { marked }, all, At(16));
        Assert.Equal(new[] { "A1", "A2", "Z1", "Z2" }, full.Select(s => s.Tag));

        var three = DataLinkCollector.Collect(new[] { marked }, all, At(16), maxTags: 3);
        // Сохранены оба начальных тега и первый обнаруженный A1; вывод — по алфавиту.
        Assert.Equal(new[] { "A1", "Z1", "Z2" }, three.Select(s => s.Tag));
        Assert.Equal(new[] { "Z1", "A1" }, Sample(three, "A1").Chain);
        Assert.Equal(new[] { "Z2" }, Sample(three, "Z2").Chain);
        Assert.Equal(new[] { At(9), At(10), At(11), At(12) }, Sample(three, "Z1").Times);

        var two = DataLinkCollector.Collect(new[] { marked }, all, At(16), maxTags: 2);
        Assert.Equal(new[] { "Z1", "Z2" }, two.Select(s => s.Tag));

        var one = DataLinkCollector.Collect(new[] { marked }, all, At(16), maxTags: 1);
        Assert.Equal(new[] { "Z1" }, one.Select(s => s.Tag));

        Assert.Empty(DataLinkCollector.Collect(new[] { marked }, all, At(16), maxTags: 0));
        Assert.Empty(DataLinkCollector.Collect(new[] { marked }, all, At(16), maxTags: -3));
    }

    [Fact]
    public void Marked_operation_missing_from_all_is_still_used_for_seeds_edges_and_times()
    {
        var op1 = Op(1, "A", "B", At(9), At(10));   // отмеченная, но её нет в all
        var op2 = Op(2, "B", "C", At(11), At(12));

        var samples = DataLinkCollector.Collect(new[] { op1 }, new[] { op2 }, At(16));

        Assert.Equal(new[] { "A", "B", "C" }, samples.Select(s => s.Tag));
        Assert.Equal(new[] { "A" }, Sample(samples, "A").Chain);
        Assert.Equal(new[] { "B" }, Sample(samples, "B").Chain);
        Assert.Equal(new[] { "B", "C" }, Sample(samples, "C").Chain);
        Assert.Equal(new[] { At(9), At(10) }, Sample(samples, "A").Times);
        Assert.Equal(new[] { At(9), At(10), At(11), At(12) }, Sample(samples, "B").Times);
        Assert.Equal(new[] { At(11), At(12) }, Sample(samples, "C").Times);
    }

    [Fact]
    public void Empty_marked_or_untagged_marked_operations_return_empty()
    {
        var tagged = Op(1, "T1", "T2", At(9), At(10));
        Assert.Empty(DataLinkCollector.Collect(Array.Empty<Operation>(), new[] { tagged }, At(16)));

        var untagged = new Operation
        {
            RowNumber = 2, SourceName = "A", ReceiverName = "B",
            SourceTag = "  ", ReceiverTag = null,
            Start = At(9), End = At(10)
        };
        Assert.Empty(DataLinkCollector.Collect(new[] { untagged }, new[] { untagged, tagged }, At(16)));
    }

    [Fact]
    public void Csv_write_uses_headers_ddmmyyyy_time_and_arrow_chain()
    {
        var dir = Path.Combine(Path.GetTempPath(), "opsviz_datalink_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "datalink.csv");
            var samples = new[]
            {
                new DataLinkSample("T1", new[] { At(8, 0, 1), At(9) }, new[] { "T1" }),
                new DataLinkSample("T2", Array.Empty<DateTime>(), new[] { "T1", "T2" }),
                new DataLinkSample("T3;спец", new[] { new DateTime(2026, 12, 23, 8, 0, 0) }, new[] { "T1", "T3;спец" })
            };

            DataLinkCsv.Write(path, samples);

            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "CSV должен быть UTF-8 с BOM");

            var rows = Csv.ReadRows(path);
            Assert.Equal(new[] { "Тег", "Момент времени", "Цепочка" }, rows[0]);
            Assert.Equal(5, rows.Count);
            Assert.Equal(new[] { "T1", "22.12.2026 08:00:01", "T1" }, rows[1]);
            Assert.Equal(new[] { "T1", "22.12.2026 09:00:00", "T1" }, rows[2]);
            // Тег без моментов времени не теряется: одна строка с пустой ячейкой времени.
            Assert.Equal(new[] { "T2", "", "T1 → T2" }, rows[3]);
            // Точка с запятой в теге/цепочке экранируется общим CSV-писателем.
            Assert.Equal(new[] { "T3;спец", "23.12.2026 08:00:00", "T1 → T3;спец" }, rows[4]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Collect_then_write_produces_one_row_per_sample_and_time()
    {
        var dir = Path.Combine(Path.GetTempPath(), "opsviz_datalink_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var op1 = Op(1, "T1", "T2", At(9), At(10));
            var op2 = Op(2, "T2", "T3", At(11), At(12));
            var samples = DataLinkCollector.Collect(new[] { op1 }, new[] { op1, op2 }, At(16));
            var path = Path.Combine(dir, "datalink.csv");

            DataLinkCsv.Write(path, samples);

            var rows = Csv.ReadRows(path);
            var expected = new List<string[]>
            {
                new[] { "Тег", "Момент времени", "Цепочка" },
                new[] { "T1", "22.12.2026 09:00:00", "T1" },
                new[] { "T1", "22.12.2026 10:00:00", "T1" },
                new[] { "T2", "22.12.2026 09:00:00", "T2" },
                new[] { "T2", "22.12.2026 10:00:00", "T2" },
                new[] { "T2", "22.12.2026 11:00:00", "T2" },
                new[] { "T2", "22.12.2026 12:00:00", "T2" },
                new[] { "T3", "22.12.2026 11:00:00", "T2 → T3" },
                new[] { "T3", "22.12.2026 12:00:00", "T2 → T3" }
            };
            Assert.Equal(expected.Count, rows.Count);
            for (var i = 0; i < expected.Count; i++) Assert.Equal(expected[i], rows[i]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
