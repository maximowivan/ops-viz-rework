using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

public class TagGraphTests
{
    private static readonly DateTime Base = new(2026, 12, 22, 8, 0, 0);

    private static Operation Op(int row, string source, string receiver, string? sourceTag, string? receiverTag, int startMinutes = 0) => new()
    {
        RowNumber = row,
        SourceName = source,
        ReceiverName = receiver,
        SourceTag = sourceTag,
        ReceiverTag = receiverTag,
        Start = Base.AddMinutes(startMinutes),
        End = Base.AddMinutes(startMinutes + 30),
        SourceMeasuredMass = 100,
        ReceiverMeasuredMass = 100
    };

    private static Operation Target(string source = "Резервуар 1", string receiver = "Узел A", string? sourceTag = "T1", string? receiverTag = null)
        => new()
        {
            RowNumber = 1,
            SourceName = source,
            ReceiverName = receiver,
            SourceTag = sourceTag,
            ReceiverTag = receiverTag,
            Start = Base,
            End = Base.AddMinutes(30),
            SourceMeasuredMass = 100,
            ReceiverMeasuredMass = 100
        };

    [Fact]
    public void Chain_related_tags_have_depth_order_and_reasons_and_related_ops_show_shared_tags()
    {
        // Цепочка T1 —(Узел A → Узел B)— T2 —(Узел B → Узел C)— T3 —(Узел C → Узел D)— T4.
        var target = Op(1, "Резервуар 1", "Линия 1", "T1", null, 0);
        var opA = Op(2, "Узел A", "Узел B", "T1", "T2", 60);
        var opB = Op(3, "Узел B", "Узел C", "T2", "T3", 120);
        var opC = Op(4, "Узел C", "Узел D", "T3", "T4", 180);
        var all = new[] { target, opA, opB, opC };

        var context = TagGraph.BuildContext(target, all); // maxDepth = 2 по умолчанию

        Assert.Equal(new[] { "T2", "T3" }, context.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { 1, 2 }, context.RelatedTags.Select(t => t.Depth));
        Assert.Equal("через операцию «Узел A → Узел B»", context.RelatedTags[0].Reason);
        Assert.Equal("через 2 операции (последняя — «Узел B → Узел C»)", context.RelatedTags[1].Reason);

        // Прямые теги цели (T1) в связанных тегах не повторяются; T4 за пределами глубины 2.
        Assert.DoesNotContain(context.RelatedTags, t => t.Tag == "T1" || t.Tag == "T4");

        // Связанные операции: opA использует прямой T1 → глубина 1; opB использует T2 (глубина 1) → 2;
        // opC использует T3 (глубина 2) → 3. Сама цель исключена.
        Assert.Equal(3, context.RelatedOperations.Count);
        Assert.Same(opA, context.RelatedOperations[0].Operation);
        Assert.Same(opB, context.RelatedOperations[1].Operation);
        Assert.Same(opC, context.RelatedOperations[2].Operation);
        Assert.Equal(new[] { 1, 2, 3 }, context.RelatedOperations.Select(r => r.Depth));
        Assert.Equal(new[] { "T1", "T2" }, context.RelatedOperations[0].SharedTags);
        Assert.Equal(new[] { "T2", "T3" }, context.RelatedOperations[1].SharedTags);
        Assert.Equal(new[] { "T3" }, context.RelatedOperations[2].SharedTags);
        Assert.DoesNotContain(context.RelatedOperations, r => ReferenceEquals(r.Operation, target));
        Assert.Empty(context.Suggestions);
    }

    [Fact]
    public void Cycle_is_safe_and_direct_tags_stay_out_of_related_tags()
    {
        // Цикл T1→T2→T3→T1; цель уже имеет T1, поэтому T1 не должен попасть в связанные.
        // T3 также соединён с T1 напрямую операцией op4, поэтому его глубина — 1, а не 2.
        var target = Op(1, "Резервуар 1", "Линия 1", "T1", null, 0);
        var op2 = Op(2, "Узел A", "Узел B", "T1", "T2", 60);
        var op3 = Op(3, "Узел B", "Узел C", "T2", "T3", 120);
        var op4 = Op(4, "Узел C", "Резервуар 1", "T3", "T1", 180);

        var context = TagGraph.BuildContext(target, new[] { target, op2, op3, op4 }, maxDepth: 10);

        Assert.Equal(new[] { "T2", "T3" }, context.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { 1, 1 }, context.RelatedTags.Select(t => t.Depth));

        // op2 использует T1 и T2 → глубина 1; op4 использует T3 (глубина 1) и T1 (глубина 0) → глубина 1;
        // op3 использует T2 и T3 (обе глубины 1) → глубина 2. Внутри глубины 1 — по времени начала.
        Assert.Equal(3, context.RelatedOperations.Count);
        Assert.Same(op2, context.RelatedOperations[0].Operation);
        Assert.Same(op4, context.RelatedOperations[1].Operation);
        Assert.Same(op3, context.RelatedOperations[2].Operation);
        Assert.Equal(new[] { 1, 1, 2 }, context.RelatedOperations.Select(r => r.Depth));
        Assert.Equal(new[] { "T1", "T3" }, context.RelatedOperations[1].SharedTags);
        Assert.Equal(new[] { "T2", "T3" }, context.RelatedOperations[2].SharedTags);
        // Никаких повторов и зацикливания.
        Assert.Equal(3, context.RelatedOperations.Count);
        Assert.Empty(context.Suggestions);
    }

    [Fact]
    public void MaxDepth_limits_reachable_tags_and_operations_using_them()
    {
        var target = Op(1, "Резервуар 1", "Узел A", "T1", null, 0);
        var opA = Op(2, "Узел A", "Узел B", "T1", "T2", 60);
        var opB = Op(3, "Узел B", "Узел C", "T2", "T3", 120);
        var all = new[] { target, opA, opB };

        var depth1 = TagGraph.BuildContext(target, all, maxDepth: 1);
        // T3 на глубине 2 уже не обнаруживается; opB использует обнаруженный T2 → глубина 2.
        Assert.Equal(new[] { "T2" }, depth1.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { 1, 2 }, depth1.RelatedOperations.Select(r => r.Depth));
        Assert.Equal(new[] { "T2" }, depth1.RelatedOperations[1].SharedTags);

        var depth0 = TagGraph.BuildContext(target, all, maxDepth: 0);
        Assert.Empty(depth0.RelatedTags);
        Assert.Single(depth0.RelatedOperations);
        Assert.Same(opA, depth0.RelatedOperations[0].Operation);
        Assert.Equal(1, depth0.RelatedOperations[0].Depth);

        // Отрицательная глубина трактуется как 0.
        var negative = TagGraph.BuildContext(target, all, maxDepth: -3);
        Assert.Empty(negative.RelatedTags);
        Assert.Single(negative.RelatedOperations);
    }

    [Fact]
    public void Related_tags_and_operations_are_capped()
    {
        var target = Op(1, "Резервуар 1", "Узел A", "T1", null, 0);
        var opA = Op(2, "Узел A", "Узел B", "T1", "T2", 60);
        var opB = Op(3, "Узел B", "Узел C", "T2", "T3", 120);
        var opC = Op(4, "Узел C", "Узел D", "T3", "T4", 180);
        var opD = Op(5, "Узел D", "Узел E", "T4", "T5", 240);
        var all = new[] { target, opA, opB, opC, opD };

        var full = TagGraph.BuildContext(target, all, maxDepth: 5);
        Assert.Equal(new[] { "T2", "T3", "T4", "T5" }, full.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { 1, 2, 3, 4 }, full.RelatedTags.Select(t => t.Depth));
        Assert.Equal(4, full.RelatedOperations.Count);

        var tagsCapped = TagGraph.BuildContext(target, all, maxDepth: 5, maxRelatedTags: 1, maxRelatedOps: 12);
        Assert.Equal(new[] { "T2" }, tagsCapped.RelatedTags.Select(t => t.Tag));
        // Ограничение вывода связанных тегов не сужает граф для связанных операций.
        Assert.Equal(new[] { 1, 2, 3, 4 }, tagsCapped.RelatedOperations.Select(r => r.Depth));

        var opsCapped = TagGraph.BuildContext(target, all, maxDepth: 5, maxRelatedTags: 16, maxRelatedOps: 2);
        Assert.Equal(new[] { opA, opB }, opsCapped.RelatedOperations.Select(r => r.Operation));
        Assert.Equal(4, opsCapped.RelatedTags.Count);
    }

    [Fact]
    public void Zero_caps_produce_empty_context()
    {
        var target = Op(1, "Резервуар 1", "Линия 1", "T1", null, 0);
        var other = Op(2, "Узел A", "Узел B", "T1", "T2", 60);

        var context = TagGraph.BuildContext(target, new[] { target, other }, maxDepth: 2, maxRelatedTags: 0, maxRelatedOps: 0);

        Assert.Same(TagContext.Empty, context);
        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
        Assert.Empty(context.Suggestions);
    }

    [Fact]
    public void Related_operations_are_sorted_by_depth_then_start()
    {
        var target = Op(1, "Резервуар 1", "Узел A", "T1", null, 0);
        var opA = Op(2, "A1", "A2", "T1", "T2", 120);        // 10:00, глубина 1
        var opB = Op(3, "B1", "B2", "T1", "T3", 60);         // 09:00, глубина 1
        var opC = Op(4, "C1", "C2", "T2", "T4", 30);         // 08:30, использует T2 (глубина 1) → глубина 2
        var opD = Op(5, "D1", "D2", "T1", "T5", 90);         // 09:30, глубина 1
        var all = new[] { target, opA, opB, opC, opD };

        var context = TagGraph.BuildContext(target, all);

        // Теги: глубина 1 — T2, T3, T5 (по алфавиту), затем T4 (глубина 2).
        Assert.Equal(new[] { "T2", "T3", "T5", "T4" }, context.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { 1, 1, 1, 2 }, context.RelatedTags.Select(t => t.Depth));

        // Операции: глубина 1 по времени начала (09:00, 09:30, 10:00), затем глубина 2.
        Assert.Equal(new[] { opB, opD, opA, opC }, context.RelatedOperations.Select(r => r.Operation));
        Assert.Equal(new[] { 1, 1, 1, 2 }, context.RelatedOperations.Select(r => r.Depth));
        Assert.Equal(new[] { "T2", "T4" }, context.RelatedOperations[3].SharedTags);
    }

    [Fact]
    public void Target_is_excluded_by_reference_uid_and_row_number()
    {
        var target = Op(7, "Резервуар 1", "Узел A", "T1", "T2", 0) with { Uid = "UID-7" };
        // Копии цели с другим номером строки/UID не должны добавлять связи TX/TY.
        var sameUid = target with { RowNumber = 0, Uid = "uid-7", SourceTag = "T1", ReceiverTag = "TX" };
        var sameRow = target with { Uid = "UID-OTHER", SourceTag = "T1", ReceiverTag = "TY" };
        var other = Op(8, "Узел A", "Узел B", "T2", "T3", 60);
        var all = new[] { target, sameUid, sameRow, other };

        var context = TagGraph.BuildContext(target, all);

        Assert.Equal(new[] { "T3" }, context.RelatedTags.Select(t => t.Tag));
        var related = Assert.Single(context.RelatedOperations);
        Assert.Same(other, related.Operation);
        Assert.Equal(1, related.Depth);
        Assert.Equal(new[] { "T2", "T3" }, related.SharedTags);
        Assert.DoesNotContain(context.RelatedOperations, r => ReferenceEquals(r.Operation, target) || r.Operation.Uid == "UID-7");

        // Даже если цели нет в all, копия с тем же UID/номером строки не становится «другой» операцией.
        var withoutTarget = TagGraph.BuildContext(target, new[] { sameUid, sameRow, other });
        Assert.Equal(new[] { "T3" }, withoutTarget.RelatedTags.Select(t => t.Tag));
        Assert.Single(withoutTarget.RelatedOperations);
    }

    [Fact]
    public void Tag_matching_ignores_case_and_outer_whitespace()
    {
        var target = Op(1, "Резервуар 1", "Линия 1", " t1 ", "   ", 0);
        var other = Op(2, "Узел A", "Узел B", "T1", " T2 ", 60);
        // Операция, где один и тот же тег стоит с обеих сторон, не создаёт новых тегов.
        var self = Op(3, "Узел B", "Узел C", "t1", "T1", 120);

        var context = TagGraph.BuildContext(target, new[] { target, other, self });

        Assert.Equal(new[] { "T2" }, context.RelatedTags.Select(t => t.Tag));
        Assert.Equal(1, context.RelatedTags[0].Depth);
        Assert.Equal("через операцию «Узел A → Узел B»", context.RelatedTags[0].Reason);

        // T2 взят из операции other в обрезанном виде; T1 — прямой тег цели (в написании цели «t1»).
        Assert.Equal(new[] { other, self }, context.RelatedOperations.Select(r => r.Operation));
        Assert.Equal(new[] { "t1", "T2" }, context.RelatedOperations[0].SharedTags);
        Assert.Equal(new[] { "t1" }, context.RelatedOperations[1].SharedTags);
        Assert.Equal(new[] { 1, 1 }, context.RelatedOperations.Select(r => r.Depth));
        Assert.Empty(context.Suggestions);
    }

    [Fact]
    public void No_connections_returns_TagContext_Empty()
    {
        var target = Target();
        var unrelated = Op(2, "Другой резервуар", "Другой узел", "T8", "T9", 60);

        var context = TagGraph.BuildContext(target, new[] { target, unrelated });

        Assert.Same(TagContext.Empty, context);
        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
        Assert.Empty(context.Suggestions);

        // Пустой список all и цель без тегов тоже дают пустой контекст.
        Assert.Same(TagContext.Empty, TagGraph.BuildContext(target, Array.Empty<Operation>()));
        Assert.Same(TagContext.Empty, TagGraph.BuildContext(Target(sourceTag: null), new[] { unrelated }));
    }

    [Fact]
    public void Suggestion_for_missing_receiver_from_virtual_line_seen_as_source_and_receiver()
    {
        var target = new Operation
        {
            RowNumber = 10,
            SourceName = "Установка 5",
            ReceiverName = "Виртуальная линия 12",
            SourceTag = "T_SRC",
            ReceiverTag = null,
            Start = Base.AddHours(1),
            End = Base.AddHours(2),
            SourceMeasuredMass = 100,
            ReceiverMeasuredMass = 100
        };
        // Виртуальная линия как источник: её тег — VL12_OUT (другая роль для стороны «приёмник»).
        var asSource = Op(11, "Виртуальная линия 12", "Резервуар 9", "VL12_OUT", "T_TANK", 180);
        // Виртуальная линия как приёмник: её тег — VL12_IN (та же роль).
        var asReceiver = Op(12, "Резервуар 3", "Виртуальная линия 12", "T_IN", "VL12_IN", 240);
        // Операция с тем же объектом-приёмником, но без тега приёмника — кандидата не даёт.
        var noTag = Op(13, "Резервуар 4", "Виртуальная линия 12", "T_IN2", null, 300);

        var context = TagGraph.BuildContext(target, new[] { target, asSource, asReceiver, noTag });

        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
        Assert.Equal(2, context.Suggestions.Count);
        Assert.All(context.Suggestions, s => Assert.Equal(Side.Receiver, s.Side));
        Assert.Equal("в других операциях объекта «Виртуальная линия 12»", context.Suggestions[0].Reason);

        // Сначала та же роль (линия — приёмник, её тег приёмника), затем другая роль.
        Assert.Equal("VL12_IN", context.Suggestions[0].Tag);
        Assert.Equal("VL12_OUT", context.Suggestions[1].Tag);
        Assert.Equal(1, context.Suggestions[0].Occurrences);
        Assert.Equal(1, context.Suggestions[1].Occurrences);

        // Теги второй стороны / чужих объектов не подмешиваются.
        Assert.DoesNotContain(context.Suggestions, s => s.Tag is "T_SRC" or "T_TANK" or "T_IN" or "T_IN2");
    }

    [Fact]
    public void Suggestion_for_missing_source_from_object_seen_as_receiver_and_source()
    {
        var target = new Operation
        {
            RowNumber = 20,
            SourceName = "Виртуальная линия 12",
            ReceiverName = "Резервуар 9",
            SourceTag = null,
            ReceiverTag = "T_DST",
            Start = Base.AddHours(1),
            End = Base.AddHours(2),
            SourceMeasuredMass = 100,
            ReceiverMeasuredMass = 100
        };
        var asSource = Op(21, "Виртуальная линия 12", "Резервуар 4", "VL12_OUT", "T_OUT", 180);
        var asReceiver = Op(22, "Резервуар 3", "Виртуальная линия 12", "T_IN", "VL12_IN", 240);

        var context = TagGraph.BuildContext(target, new[] { target, asSource, asReceiver });

        Assert.Equal(2, context.Suggestions.Count);
        Assert.All(context.Suggestions, s => Assert.Equal(Side.Source, s.Side));
        Assert.Equal(new[] { "VL12_OUT", "VL12_IN" }, context.Suggestions.Select(s => s.Tag)); // та же роль первой
        Assert.All(context.Suggestions, s => Assert.Equal("в других операциях объекта «Виртуальная линия 12»", s.Reason));
        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
    }

    [Fact]
    public void Suggestions_prefer_same_role_then_count_and_take_top_three()
    {
        var target = new Operation
        {
            RowNumber = 30,
            SourceName = "Установка A",
            ReceiverName = "Резервуар B",
            SourceTag = null,
            ReceiverTag = "T_KEEP",
            Start = Base,
            End = Base.AddMinutes(30),
            SourceMeasuredMass = 100,
            ReceiverMeasuredMass = 100
        };
        var ops = new List<Operation> { target };
        // Та же роль: объект — источник. T_POP встречается 3 раза, T_ALPHA и T_BETA — по разу.
        ops.Add(Op(31, "Установка A", "Резервуар 1", "T_POP", "X1", 60));
        ops.Add(Op(32, "Установка A", "Резервуар 2", "T_POP", "X2", 70));
        ops.Add(Op(33, "Установка A", "Резервуар 3", "T_POP", "X3", 80));
        ops.Add(Op(34, "Установка A", "Резервуар 4", "T_ALPHA", "X4", 90));
        ops.Add(Op(35, "Установка A", "Резервуар 5", "T_BETA", "X5", 100));
        // Другая роль: объект — приёмник, его тег приёмника T_CROSS встречается 3 раза.
        ops.Add(Op(36, "Резервуар 6", "Установка A", "Y1", "T_CROSS", 110));
        ops.Add(Op(37, "Резервуар 7", "Установка A", "Y2", "T_CROSS", 120));
        ops.Add(Op(38, "Резервуар 8", "Установка A", "Y3", "T_CROSS", 130));
        // Чужой объект не должен давать подсказок.
        ops.Add(Op(39, "Другой объект", "Резервуар 10", "T_FOREIGN", "T_FOREIGN2", 140));

        var context = TagGraph.BuildContext(target, ops);

        Assert.Equal(3, context.Suggestions.Count);
        Assert.All(context.Suggestions, s => Assert.Equal(Side.Source, s.Side));
        // Та же роль важнее количества: T_CROSS (3 вхождения, но другая роль) не попадает в топ-3.
        Assert.Equal(new[] { "T_POP", "T_ALPHA", "T_BETA" }, context.Suggestions.Select(s => s.Tag));
        Assert.Equal(new[] { 3, 1, 1 }, context.Suggestions.Select(s => s.Occurrences));
        Assert.DoesNotContain(context.Suggestions, s => s.Tag == "T_CROSS" || s.Tag.StartsWith("T_FOREIGN", StringComparison.Ordinal));
        // Подсказок для приёмника нет: его тег указан.
        Assert.DoesNotContain(context.Suggestions, s => s.Side == Side.Receiver);
        // T_KEEP нигде больше не встречается — связанных тегов и операций нет.
        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
    }

    [Fact]
    public void Suggestions_are_grouped_source_then_receiver_when_both_sides_missing()
    {
        var target = new Operation
        {
            RowNumber = 40,
            SourceName = "Объект A",
            ReceiverName = "Объект B",
            SourceTag = null,
            ReceiverTag = null,
            Start = Base,
            End = Base.AddMinutes(30),
            SourceMeasuredMass = 100,
            ReceiverMeasuredMass = 100
        };
        var other1 = Op(41, "Объект A", "Куда-то", "T_A", "X_A", 60);
        var other2 = Op(42, "Откуда-то", "Объект B", "X_B", "T_B", 120);

        var context = TagGraph.BuildContext(target, new[] { target, other1, other2 });

        Assert.Equal(2, context.Suggestions.Count);
        Assert.Equal(Side.Source, context.Suggestions[0].Side);
        Assert.Equal("T_A", context.Suggestions[0].Tag);
        Assert.Equal(Side.Receiver, context.Suggestions[1].Side);
        Assert.Equal("T_B", context.Suggestions[1].Tag);
        Assert.Equal("в других операциях объекта «Объект A»", context.Suggestions[0].Reason);
        Assert.Equal("в других операциях объекта «Объект B»", context.Suggestions[1].Reason);
        // Прямых тегов у цели нет, общих тегов с другими операциями тоже — связей нет.
        Assert.Empty(context.RelatedTags);
        Assert.Empty(context.RelatedOperations);
    }

    [Fact]
    public void Suggestions_skip_blank_object_names_and_present_tags()
    {
        // Пустое имя объекта не с чем сопоставлять — подсказки не строятся даже при совпадении пустых имён.
        var blankObject = new Operation
        {
            RowNumber = 50,
            SourceName = "   ",
            ReceiverName = "Резервуар 1",
            SourceTag = null,
            ReceiverTag = "T_R",
            Start = Base,
            End = Base.AddMinutes(30)
        };
        var blankOther = Op(51, "", "Резервуар 1", "T_EMPTY", "T_R", 60);
        var blankContext = TagGraph.BuildContext(blankObject, new[] { blankObject, blankOther });
        // ReceiverTag указан, а SourceName пуст → подсказок нет; общий T_R даёт связь через операцию,
        // а T_EMPTY обнаруживается как связанный тег глубины 1.
        Assert.Empty(blankContext.Suggestions);
        Assert.Equal(new[] { "T_EMPTY" }, blankContext.RelatedTags.Select(t => t.Tag));
        Assert.Equal(new[] { "T_R", "T_EMPTY" }, blankContext.RelatedOperations.Single().SharedTags);

        // Оба тега указаны — подсказок нет, даже если у тех же объектов есть другие теги.
        var tagged = Op(60, "Установка A", "Резервуар B", "T1", "T2", 0);
        var other = Op(61, "Установка A", "Резервуар C", "T3", "T4", 60);
        var taggedContext = TagGraph.BuildContext(tagged, new[] { tagged, other });
        Assert.Empty(taggedContext.Suggestions);
        Assert.Same(TagContext.Empty, taggedContext);
    }
}
