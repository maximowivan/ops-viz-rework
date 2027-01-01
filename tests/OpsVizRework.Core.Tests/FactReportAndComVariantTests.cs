using System.Reflection;
using System.Runtime.InteropServices;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Tests;

/// <summary>Фактический отчёт без вердиктов и корректная упаковка BSTR для COM-вызовов PI.</summary>
public class FactReportAndComVariantTests
{
    [Fact]
    public void Fact_markdown_has_only_facts_without_verdict_or_findings()
    {
        var at = new DateTime(2026, 12, 26, 12, 0, 0);
        var op = new Operation
        {
            SourceName = "Установка 1", ReceiverName = "Резервуар 1",
            Start = at, End = at.AddHours(1),
            SourceMeasuredMass = 0, ReceiverMeasuredMass = 0,
            SourceTag = "Q_SRC_SUM:T", ReceiverTag = "Q_DST_SUM:T",
            Uid = "UID-1", RowNumber = 1
        };
        var assessment = IssueAnalyzer.Analyze(op, 5.0);
        var diag = DiagnosisBuilder.Build(op, assessment, readings: null, tagContext: TagContext.Empty, processedAt: at.AddHours(2));
        var md = ReportBuilder.BuildFactMarkdown(diag, "PI");
        Assert.StartsWith("# Операция:", md);
        Assert.Contains("## Массы", md);
        Assert.Contains("## Теги и PI", md);
        Assert.DoesNotContain("Вердикт", md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("## Выводы", md);
        Assert.DoesNotContain("## Что проверить", md);
        Assert.DoesNotContain("Следующий шаг", md);
        Assert.DoesNotContain("рекоменд", md, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Com_variant_writer_puts_bstr_pointer_at_variant_value_offset()
    {
        // Регрессия: раньше VT_BSTR писался без указателя (нулевой BSTR), из-за чего
        // RecordedValues получал пустую строку и возвращал DISP_E_TYPEMISMATCH.
        var asm = typeof(PiReadingService).Assembly;
        var type = asm.GetType("OpsVizRework.Core.Pi.PiSdkComPiReader", throwOnError: true)!;
        var method = type.GetMethod("WriteVariant", BindingFlags.NonPublic | BindingFlags.Static)!;
        var mem = Marshal.AllocHGlobal(IntPtr.Size == 8 ? 24 : 16);
        var text = "26.12.2026 12:00:00";
        var bstr = Marshal.StringToBSTR(text);
        try
        {
            method.Invoke(null, new object?[] { mem, (short)8, 0.0, 0, bstr });
            Assert.Equal((short)8, Marshal.ReadInt16(mem, 0));
            var ptr = IntPtr.Size == 8 ? Marshal.ReadIntPtr(mem, 8) : new IntPtr(Marshal.ReadInt32(mem, 8));
            Assert.Equal(bstr, ptr);
            Assert.Equal(text, Marshal.PtrToStringBSTR(ptr));
        }
        finally
        {
            Marshal.FreeBSTR(bstr);
            Marshal.FreeHGlobal(mem);
        }
    }

    [Fact]
    public void Pi_com_vtable_slots_match_Interop_pisdk()
    {
        // PI SDK COM: раннее связывание через vtable — рабочий путь на рабочем ПК (ArcValue
        // с 2.1.4; с 3.4.3 — ещё и RecordedValues/PIValues). Порядок объявления методов в
        // ComImport-интерфейсе задаёт слоты vtable, поэтому его нельзя менять произвольно.
        // _PIData (Interop.PISDK 1.1): 0–11 — свойства, 12 ArcValue, 13 CreateDigitalState,
        // 14 CreateSystemState, 15 InterpolatedValues, 16 PlotValues, 17 RecordedValues.
        var asm = typeof(PiReadingService).Assembly;
        var readerType = asm.GetType("OpsVizRework.Core.Pi.PiSdkComPiReader", throwOnError: true)!;

        var dataType = readerType.GetNestedType("IPIDataVtable", BindingFlags.NonPublic | BindingFlags.Public)!;
        var dataMethods = dataType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(m => m.MetadataToken).Select(m => m.Name).ToArray();
        Assert.Equal(12, Array.IndexOf(dataMethods, "ArcValue"));       // _PIData index 12
        Assert.Equal(17, Array.IndexOf(dataMethods, "RecordedValues")); // _PIData index 17
        var recorded = dataType.GetMethod("RecordedValues")!;
        Assert.Equal(new[] { "startTime", "endTime", "boundaryType", "filterExp", "showFiltered", "asynchStatus" },
            recorded.GetParameters().Select(p => p.Name).ToArray());

        // _PIValues (Interop.PISDK): 0 get_Count, 1 get_Item(Int32 key).
        var valuesType = readerType.GetNestedType("IPIValuesVtable", BindingFlags.NonPublic | BindingFlags.Public)!;
        var valueMethods = valuesType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(m => m.MetadataToken).Select(m => m.Name).ToArray();
        Assert.Equal(new[] { "Count", "Item" }, valueMethods);
    }
}
