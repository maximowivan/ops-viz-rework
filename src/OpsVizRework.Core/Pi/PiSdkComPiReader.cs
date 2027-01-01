using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using OpsVizRework.Core.Config;

namespace OpsVizRework.Core.Pi;

/// <summary>
/// Чтение через PI SDK COM (PISDK.PISDK, как в макросах Excel: Servers → PIPoints → Data.ArcValue).
/// Вызовы идут через IDispatch (InvokeMember), а не dynamic: dynamic-биндер .NET не умеет
/// приводить DateTime к параметру ArcValue («Could not convert argument 0»).
///
/// Путь перенесён из v2.2.1 без изменения проверенной на рабочем ПК последовательности:
///   Servers[serverName] → PIPoints[tag].Data → раннее связывание через vtable _PIData
///   (IID 1CB86961-CE23-11D2-BF1D-0060B0290178, слот 12 = ArcValue(moment, rtAtOrBefore=1, null));
///   при null/исключении vtable — те же 12 попыток IDispatch::Invoke, что и в legacy.
/// Новое: из возвращённого PIValue дополнительно читается время архивной записи
/// (свойство TimeStamp, затем Timestamp); если его нет — ArchiveTime = null.
/// </summary>
internal sealed class PiSdkComPiReader : IPiPointReader
{
    // Поля намеренно удерживают RCW (pisdk/server), чтобы COM-объекты не были
    // освобождены сборщиком мусора, пока жив читатель, — как в legacy.
    private readonly object _pisdk;
    private readonly object _server;
    private readonly object _points;
    private readonly int _retrievalType;

    public string ProviderName => "PI SDK COM";

    private PiSdkComPiReader(object pisdk, object server, object points, int retrievalType)
    {
        _pisdk = pisdk;
        _server = server;
        _points = points;
        _retrievalType = retrievalType;
    }

    public static PiSdkComPiReader? TryCreate(string serverName, out string reason)
    {
        reason = "";
        try
        {
            var type = Type.GetTypeFromProgID("PISDK.PISDK");
            if (type is null)
            {
                reason = "PI SDK COM (PISDK.PISDK) не зарегистрирован"
                         + (Environment.Is64BitProcess ? " (возможно, он только 32-битный — тогда нужна x86-сборка OperationOMSViewer)" : "");
                return null;
            }

            dynamic pisdk = Activator.CreateInstance(type)!;
            dynamic servers = pisdk.Servers;
            dynamic server = servers[serverName];
            if (server is null)
            {
                reason = "сервер не найден в PI SDK: " + serverName;
                return null;
            }

            try
            {
                if (!(bool)server.Connected) server.Open();
            }
            catch
            {
                // ошибку подключения покажет чтение значения
            }

            dynamic points = server.PIPoints;
            return new PiSdkComPiReader((object)pisdk, (object)server, (object)points, PiSdkConstants.RtAtOrBefore());
        }
        catch (Exception ex)
        {
            reason = PiDiagnostics.Flatten(ex);
            return null;
        }
    }

    // --- прямой вызов IDispatch::Invoke (без dynamic/reflection quirks) ---
    [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDispatchRaw
    {
        [PreserveSig] int GetTypeInfoCount(out int pctinfo);
        [PreserveSig] int GetTypeInfo(int iTInfo, int lcid, out IntPtr ppTInfo);
        [PreserveSig] int GetIDsOfNames(ref Guid riid,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] rgszNames,
            int cNames, int lcid, out int rgDispId);
        [PreserveSig] int Invoke(int dispIdMember, ref Guid riid, int lcid, int wFlags,
            ref DispParams pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, out int puArgErr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispParams
    {
        public IntPtr rgvarg;
        public IntPtr rgdispidNamedArgs;
        public int cArgs;
        public int cNamedArgs;
    }

    private const short VtEmpty = 0, VtNull = 1, VtI4 = 3, VtR8 = 5, VtDate = 7, VtBstr = 8, VtDispatch = 9, VtError = 10, VtBool = 11, VtUnknown = 13;
    private static readonly object MissingArg = new();
    private const int DispEParamNotFound = unchecked((int)0x80020004);
    private const int DispEMemberNotFound = unchecked((int)0x80020003);
    private const int DispEException = unchecked((int)0x80020009);
    private static int VariantSize => IntPtr.Size == 8 ? 24 : 16;

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int VariantClear(IntPtr pvarg);

    private static void WriteVariant(IntPtr ptr, short vt, double d = 0, int i = 0, IntPtr? ptrValue = null)
    {
        for (var k = 0; k < VariantSize; k++) Marshal.WriteByte(ptr, k, 0);
        Marshal.WriteInt16(ptr, 0, vt);
        switch (vt)
        {
            case VtDate:
            case VtR8:
                Marshal.WriteInt64(ptr, 8, BitConverter.DoubleToInt64Bits(d));
                break;
            case VtI4:
            case VtError:
                Marshal.WriteInt32(ptr, 8, i);
                break;
            case VtBool:
                Marshal.WriteInt16(ptr, 8, (short)i);
                break;
            case VtDispatch:
            case VtUnknown:
            case VtBstr:
                if (IntPtr.Size == 8) Marshal.WriteIntPtr(ptr, 8, ptrValue ?? IntPtr.Zero);
                else Marshal.WriteInt32(ptr, 8, (ptrValue ?? IntPtr.Zero).ToInt32());
                break;
        }
    }

    private static string HrText(int hr)
    {
        try { return Marshal.GetExceptionForHR(hr)?.Message ?? $"0x{hr:X8}"; }
        catch { return $"0x{hr:X8}"; }
    }

    private object InvokeArcValue(object data, DateTime moment)
    {
        IDispatchRaw? dispatch = data as IDispatchRaw;
        if (dispatch is null)
        {
            try
            {
                var unk = Marshal.GetIUnknownForObject(data);
                try { dispatch = (IDispatchRaw)Marshal.GetTypedObjectForIUnknown(unk, typeof(IDispatchRaw)); }
                finally { Marshal.Release(unk); }
            }
            catch
            {
                throw new PiException("объект не поддерживает IDispatch");
            }
        }

        var iidNull = Guid.Empty;
        var hr = dispatch.GetIDsOfNames(ref iidNull, new[] { "ArcValue" }, 1, 0x0409, out var dispid);
        if (hr < 0) throw new PiException("GetIDsOfNames(ArcValue): " + HrText(hr));

        var timeText = moment.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        var oa = moment.ToOADate();
        // (тип времени, третий аргумент: MISSING / null / нет совсем)
        var attempts = new (short TimeVt, int Third)[]
        {
            (VtDate, 3),   // 3 = VT_DISPATCH nullptr (как asynchStatus=None в python-примерах)
            (VtDate, 0),   // 0 = DISP_E_PARAMNOTFOUND (missing)
            (VtDate, 1),   // 1 = VT_NULL
            (VtDate, 2),   // 2 = не передавать третий (2 аргумента)
            (VtBstr, 3),
            (VtBstr, 0),
            (VtBstr, 1),
            (VtBstr, 2),
            (VtR8, 3),
            (VtR8, 0),
            (VtR8, 1),
            (VtR8, 2),
        };

        var errors = new List<string>();
        foreach (var attempt in attempts)
        {
            IntPtr bstr = IntPtr.Zero, argsMem = IntPtr.Zero, resultMem = IntPtr.Zero, excepMem = IntPtr.Zero;
            try
            {
                var count = attempt.Third == 2 ? 2 : 3;
                argsMem = Marshal.AllocHGlobal(VariantSize * count);
                var idx = 0;
                if (attempt.Third == 0) WriteVariant(argsMem + idx++ * VariantSize, VtError, i: DispEParamNotFound);
                else if (attempt.Third == 1) WriteVariant(argsMem + idx++ * VariantSize, VtNull);
                else if (attempt.Third == 3) WriteVariant(argsMem + idx++ * VariantSize, VtDispatch, ptrValue: IntPtr.Zero);
                WriteVariant(argsMem + idx++ * VariantSize, VtI4, i: _retrievalType);

                if (attempt.TimeVt == VtBstr)
                {
                    bstr = Marshal.StringToBSTR(timeText);
                    WriteVariant(argsMem + idx * VariantSize, VtBstr, ptrValue: bstr);
                }
                else if (attempt.TimeVt == VtDate) WriteVariant(argsMem + idx * VariantSize, VtDate, d: oa);
                else WriteVariant(argsMem + idx * VariantSize, VtR8, d: oa);

                resultMem = Marshal.AllocHGlobal(VariantSize);
                for (var k = 0; k < VariantSize; k++) Marshal.WriteByte(resultMem, k, 0);
                excepMem = Marshal.AllocHGlobal(IntPtr.Size * 8);

                var dp = new DispParams { rgvarg = argsMem, rgdispidNamedArgs = IntPtr.Zero, cArgs = count, cNamedArgs = 0 };
                hr = dispatch.Invoke(dispid, ref iidNull, 0x0409, 1, ref dp, resultMem, excepMem, out var argErr);
                if (hr >= 0)
                {
                    var vt = Marshal.ReadInt16(resultMem, 0);
                    if (vt == VtEmpty || vt == VtNull) return null!;
                    var p = IntPtr.Size == 8 ? Marshal.ReadIntPtr(resultMem, 8) : new IntPtr(Marshal.ReadInt32(resultMem, 8));
                    if (p == IntPtr.Zero) return null!;
                    try { return Marshal.GetObjectForIUnknown(p); }
                    finally { Marshal.Release(p); }
                }
                var timeKind = attempt.TimeVt == VtBstr ? "str" : attempt.TimeVt == VtDate ? "date" : "r8";
                errors.Add($"{HrText(hr)} (argErr={argErr}, args={count}, time={timeKind}, third={attempt.Third})");
            }
            catch (Exception ex)
            {
                errors.Add(PiDiagnostics.Flatten(ex));
            }
            finally
            {
                if (bstr != IntPtr.Zero) Marshal.FreeBSTR(bstr);
                if (argsMem != IntPtr.Zero) Marshal.FreeHGlobal(argsMem);
                if (resultMem != IntPtr.Zero) Marshal.FreeHGlobal(resultMem);
                if (excepMem != IntPtr.Zero) Marshal.FreeHGlobal(excepMem);
            }
        }

        throw new PiException("ArcValue не вызвался: " + string.Join(" | ", errors.Distinct().Take(4)));
    }

    // --- раннее связывание через vtable интерфейса _PIData (IID из Interop.PISDK) ---
    // Порядок методов _PIData (Interop.PISDK 1.1): 0–11 — свойства, 12 — ArcValue,
    // 13 CreateDigitalState, 14 CreateSystemState, 15 InterpolatedValues, 16 PlotValues,
    // 17 RecordedValues. Методы-заглушки занимают слоты; вызываются ArcValue и RecordedValues.
    // IDispatch::Invoke у PI SDK на рабочем ПК ненадёжен: ArcValue в 2.1.2–2.1.3 и RecordedValues
    // в 3.4.2 давали DISP_E_TYPEMISMATCH (argErr=0) на все варианты аргументов. Рабочий путь —
    // раннее связывание через vtable, как у ArcValue с версии 2.1.4.
    [ComImport, Guid("1CB86961-CE23-11D2-BF1D-0060B0290178"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPIDataVtable
    {
        [PreserveSig] int Slot0(); [PreserveSig] int Slot1(); [PreserveSig] int Slot2(); [PreserveSig] int Slot3();
        [PreserveSig] int Slot4(); [PreserveSig] int Slot5(); [PreserveSig] int Slot6(); [PreserveSig] int Slot7();
        [PreserveSig] int Slot8(); [PreserveSig] int Slot9(); [PreserveSig] int Slot10(); [PreserveSig] int Slot11();
        [return: MarshalAs(UnmanagedType.Interface)]
        object ArcValue([In, MarshalAs(UnmanagedType.Struct)] object timeStamp, [In] int mode,
            [In, MarshalAs(UnmanagedType.Interface)] object? asynchStatus);
        [PreserveSig] int Slot13(); // CreateDigitalState
        [PreserveSig] int Slot14(); // CreateSystemState
        [PreserveSig] int Slot15(); // InterpolatedValues
        [PreserveSig] int Slot16(); // PlotValues
        // _PIData.RecordedValues(StartTime, EndTime, BoundaryType, [FilterExp], [ShowFiltered], [AsyncStatus]).
        // Типы — как в Interop.PISDK: StartTime/EndTime — VARIANT (Struct), BoundaryType и
        // ShowFiltered — enum (Int32), filterExp — BSTR, asynchStatus — интерфейс (null).
        [return: MarshalAs(UnmanagedType.Interface)]
        object RecordedValues(
            [In, MarshalAs(UnmanagedType.Struct)] object startTime,
            [In, MarshalAs(UnmanagedType.Struct)] object endTime,
            [In] int boundaryType,
            [In, MarshalAs(UnmanagedType.BStr)] string filterExp,
            [In] int showFiltered,
            [In, MarshalAs(UnmanagedType.Interface)] object? asynchStatus);
    }

    // _PIValues (IID из Interop.PISDK): 0 — get_Count, 1 — get_Item(Int32 key). RecordedValues
    // возвращает PIValues; Count/Item читаются напрямую через vtable, без IDispatch.
    [ComImport, Guid("F293A83A-D998-11D3-853F-00C04F45D1DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPIValuesVtable
    {
        int Count();
        [return: MarshalAs(UnmanagedType.Interface)]
        object Item([In] int key);
    }

    /// <summary>
    /// Прочитать значение тега на момент времени (последняя архивная запись не позднее moment)
    /// и фактическое время этой записи. Никогда не бросает исключений: ошибка тега/сервера
    /// возвращается в <see cref="PiReading.Error"/>.
    /// </summary>
    public PiReading ReadAt(string tag, DateTime moment)
    {
        var requestedTag = (tag ?? "").Trim();
        if (requestedTag.Length == 0)
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = "тег не задан" };

        try
        {
            var (value, archiveTime) = ReadCore(requestedTag, moment);
            return new PiReading
            {
                Tag = requestedTag,
                RequestedAt = moment,
                Value = value,
                ArchiveTime = archiveTime
            };
        }
        catch (PiException ex)
        {
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = "PI SDK COM: " + PiDiagnostics.Flatten(ex) };
        }
    }

    private (double? Value, DateTime? ArchiveTime) ReadCore(string tag, DateTime moment)
    {
        try
        {
            return ReadCoreFromData(ResolveData(tag), moment);
        }
        catch (Exception ex) when (ex is not PiException)
        {
            throw new PiException("PI SDK COM: " + PiDiagnostics.Flatten(ex), ex);
        }
    }

    private (double? Value, DateTime? ArchiveTime) ReadCoreFromData(object data, DateTime moment)
    {
        try
        {
            var value = ReadArcValueRaw(data, moment);

            // Значение — тем же способом, что и в проверенном legacy-пути:
            // InvokeMember("Value", GetProperty) на возвращённом PIValue.
            var number = PiDiagnostics.ReadNumericValue(value);

            // Время архивной записи: PIValue.TimeStamp, затем Timestamp. Если свойства нет,
            // оно null или не преобразуется — ArchiveTime = null (момент запроса не подставляем).
            var archiveTime = PiDiagnostics.ReadArchiveTime(value, "TimeStamp", "Timestamp");

            return (number, archiveTime);
        }
        catch (Exception ex) when (ex is not PiException)
        {
            throw new PiException("PI SDK COM: " + PiDiagnostics.Flatten(ex), ex);
        }
    }

    /// <summary>
    /// Сырой PIValue из <c>ArcValue</c>: сначала раннее связывание через vtable _PIData
    /// (слот 12; проверено на работе с 2.1.4), при неудаче — прежний перебор IDispatch.
    /// </summary>
    private object ReadArcValueRaw(object data, DateTime moment)
    {
        object? value = null;
        string? vtableError = null;
        try
        {
            value = ((IPIDataVtable)data).ArcValue(moment, _retrievalType, null);
        }
        catch (Exception ex)
        {
            vtableError = PiDiagnostics.Flatten(ex);
        }

        if (value is null)
        {
            try
            {
                value = InvokeArcValue(data, moment);
            }
            catch (PiException ex)
            {
                throw new PiException((vtableError is not null ? "vtable: " + vtableError + "; " : "") + ex.Message, ex);
            }
        }
        return value ?? throw new PiException("ArcValue вернул null");
    }

    /// <summary>
    /// Достать PIData тега так же, как в проверенном <see cref="ReadCore"/>:
    /// PIPoints → point = points[tag] → data = point.Data. Ошибки оборачиваются в PiException.
    /// </summary>
    private object ResolveData(string tag)
    {
        try
        {
            dynamic points = _points;
            dynamic? point = points[tag];
            if (point is null) throw new PiException("тег не найден: " + tag);
            dynamic dataDynamic = point.Data;
            object data = (object)dataDynamic;
            if (data is null) throw new PiException("PIData недоступен для тега: " + tag);
            return data;
        }
        catch (PiException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PiException("PI SDK COM: " + PiDiagnostics.Flatten(ex), ex);
        }
    }

    // ------------------------------------------------------------------ архивный диапазон

    /// <summary>
    /// Прочитать ВСЕ архивные записи тега за [from, to] через PI SDK COM:
    /// <c>PIData.RecordedValues(from, to, boundary...)</c> → коллекция PIValues.
    /// Вызов идёт сырым IDispatch::Invoke (dispId из GetIDsOfNames("RecordedValues")) с
    /// перебором осмысленных сигнатур: (from,to,boundary), (from,to), (from,to,boundary,null),
    /// (from,to,boundary,0); boundary — сначала значения enum PISDK.PIBoundaryTypeConstants
    /// (Outside, Inside, …), затем 1,2,0,3,4; время — VT_DATE (OA) и строка
    /// "dd.MM.yyyy HH:mm:ss". Первый успешный вызов, вернувший коллекцию (даже пустую),
    /// используется; если ни один не сработал — ошибка со списком попыток в PiSeries.Error.
    /// Коллекция обходится как IEnumerable, иначе Count + Item(i) через reflection, иначе
    /// сырой IDispatch (1-based, затем 0-based). Время архивной записи обязательно
    /// (TimeStamp/Timestamp), значение — ReadNumericValue; записи без времени/значения
    /// пропускаются. Результат отсортирован, без дублей, отфильтрован по [from, to].
    /// Никогда не бросает исключений: ошибка тега/сервера/метода — в PiSeries.Error.
    /// Если RecordedValues не сработал, используется запасной пошаговый обход через ArcValue
    /// (проверенный рабочий путь); ошибка обеих попыток возвращается в PiSeries.Error.
    /// </summary>
    public PiSeries ReadRange(string tag, DateTime from, DateTime to)
    {
        var requestedTag = (tag ?? "").Trim();
        if (requestedTag.Length == 0)
            return new PiSeries { Tag = requestedTag, Error = "тег не задан" };

        try
        {
            var data = ResolveData(requestedTag);
            string? recordedError = null;
            List<string>? recordedAttempts = null;
            List<object>? items = null;
            var missingTime = 0;
            var inRangeWithTime = 0;
            var missingValue = 0;
            var failed = 0;
            var extractionFailed = false;

            try
            {
                items = ReadRecordedValues(data, from, to, out recordedAttempts);
                var points = PiArchiveRange.ToPoints(
                    items, from, to, out missingTime, out inRangeWithTime, out missingValue, out failed);
                if (points.Count > 0)
                {
                    var series = new PiSeries { Tag = requestedTag };
                    series.Points.AddRange(points);
                    return series;
                }
                var emptyError = PiArchiveRange.BuildEmptyError(
                    items.Count, missingTime, inRangeWithTime, missingValue, failed);
                if (emptyError is null)
                    return new PiSeries { Tag = requestedTag }; // записей в диапазоне нет — не ошибка
                recordedError = "PI SDK COM: " + emptyError;
                extractionFailed = true;
            }
            catch (Exception ex)
            {
                recordedError = ex is PiException ? ex.Message : "PI SDK COM: " + PiDiagnostics.Flatten(ex);
            }

            // RecordedValues не сработал (на рабочем PI SDK 1.4.7 vtable вернул E_NOTIMPL):
            // запасной путь — пошаговый обход архива через проверенный ArcValue.
            object? sample = null;
            object? failedRaw = null;
            DateTime? failedAt = null;
            string? failedDetails = null;
            // Будущее время не запрашиваем: ArcValue на будущий момент может вернуть текущий
            // снапшот без времени архива. Для окна до now это ничего не меняет.
            var walkTo = to > DateTime.Now ? DateTime.Now : to;
            if (walkTo < from) walkTo = from;
            var walked = PiArcValueWalk.Collect(from, walkTo, moment =>
            {
                object raw;
                try
                {
                    raw = ReadArcValueRaw(data, moment);
                }
                catch (PiException ex)
                {
                    failedAt = moment;
                    failedDetails = ex.Message;
                    throw;
                }
                sample ??= raw;
                double? value = null;
                try { value = PiDiagnostics.ReadNumericValue(raw); }
                catch { value = null; }
                var archiveTime = PiDiagnostics.ReadArchiveTime(raw, "TimeStamp", "Timestamp");
                if (!archiveTime.HasValue && value.HasValue)
                {
                    failedAt = moment;
                    failedRaw = raw;
                    failedDetails = "Value " + DescribeComProperty(raw, "Value") +
                                    "; TimeStamp " + DescribeComProperty(raw, "TimeStamp") +
                                    "; Timestamp " + DescribeComProperty(raw, "Timestamp");
                }
                return (value, archiveTime);
            }, out var walkError);

            if (walkError.Length == 0)
            {
                var series = new PiSeries { Tag = requestedTag };
                series.Points.AddRange(walked);
                return series;
            }

            // Обе попытки не удались — только теперь пишем диагностику (append, чтобы не терять
            // секции других тегов: успешный тег больше не перезаписывает лог).
            if (recordedAttempts is not null)
                WriteRangeErrorLog(requestedTag, from, to, recordedAttempts);
            if (extractionFailed && items is not null)
                WriteExtractionErrorLog(requestedTag, from, to, items, missingTime, inRangeWithTime, missingValue, failed);
            AppendArcValueFallbackLog(requestedTag, from, to, walkError, failedAt, failedRaw ?? sample, failedDetails);

            return new PiSeries
            {
                Tag = requestedTag,
                Error = recordedError + " | Запасной обход через ArcValue: " + walkError +
                        (string.IsNullOrEmpty(failedDetails) ? "" : " [" + failedDetails + "]") +
                        " | Подробности: " + Path.Combine(AppPaths.DataDirectory, "pi-range-error.txt")
            };
        }
        catch (PiException ex)
        {
            return new PiSeries { Tag = requestedTag, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new PiSeries { Tag = requestedTag, Error = "PI SDK COM: " + PiDiagnostics.Flatten(ex) };
        }
    }

    private static List<object> ReadRecordedValues(object data, DateTime from, DateTime to, out List<string> errors)
    {
        errors = new List<string>();

        // 1. Основной путь — раннее связывание через vtable _PIData.RecordedValues: тот же
        //    механизм, которым на рабочем ПК читается ArcValue. IDispatch::Invoke у PI SDK
        //    возвращал DISP_E_TYPEMISMATCH на все аргументы, поэтому он только запасной.
        if (data is IPIDataVtable vtable)
        {
            foreach (var attempt in BuildRecordedValueVtableAttempts(from, to))
            {
                object? result;
                try
                {
                    result = vtable.RecordedValues(attempt.Start, attempt.End, attempt.Boundary, "", 0, null);
                }
                catch (Exception ex)
                {
                    errors.Add($"{attempt.Label}: {PiDiagnostics.Flatten(ex)}");
                    continue;
                }
                if (result is null)
                {
                    errors.Add($"{attempt.Label}: метод вернул null");
                    continue;
                }
                if (!TryEnumerateComValues(result, out var items, out var enumerateError))
                {
                    errors.Add($"{attempt.Label}: {enumerateError}");
                    continue;
                }
                return items;
            }
        }
        else
        {
            errors.Add("vtable _PIData.RecordedValues: объект не поддерживает интерфейс 1CB86961-CE23-11D2-BF1D-0060B0290178");
        }

        // 1b. Эксперимент: «прямой» порядок аргументов в rgvarg. Стандарт COM требует
        //     обратный порядок (и мы его используем ниже), но некоторые самодельные
        //     реализации IDispatch у PI SDK могут читать rgvarg[0] как первый аргумент —
        //     тогда argErr=0 на всех попытках объясняется именно этим. Недорогая проверка.
        foreach (var attempt in BuildForwardDispatchAttempts(from, to))
        {
            if (!TryInvokeDispatchMethod(data, "RecordedValues", attempt.Args, out var result, out var error, reverseArgs: false))
            {
                errors.Add($"{attempt.Label} [rgvarg forward]: {error}");
                continue;
            }
            if (result is null)
            {
                errors.Add($"{attempt.Label} [rgvarg forward]: метод вернул null");
                continue;
            }
            if (!TryEnumerateComValues(result, out var items, out var enumerateError))
            {
                errors.Add($"{attempt.Label} [rgvarg forward]: {enumerateError}");
                continue;
            }
            return items;
        }

        // 2. Запасной путь — прежний перебор через IDispatch (оставлен как в 3.4.2).
        foreach (var attempt in BuildRecordedValueAttempts(from, to))
        {
            if (!TryInvokeDispatchMethod(data, "RecordedValues", attempt.Args, out var result, out var error))
            {
                errors.Add($"{attempt.Label}: {error}");
                continue;
            }
            if (result is null)
            {
                errors.Add($"{attempt.Label}: метод вернул null");
                continue;
            }
            if (!TryEnumerateComValues(result, out var items, out var enumerateError))
            {
                errors.Add($"{attempt.Label}: {enumerateError}");
                continue;
            }
            return items;
        }
        throw new PiException("RecordedValues не вызвался: " + PiArchiveRange.Summarize(errors, 3));
    }

    /// <summary>
    /// Небольшой набор вызовов RecordedValues с аргументами в прямом порядке rgvarg
    /// (rgvarg[0] = StartTime) — проверка гипотезы о нестандартном IDispatch у PI SDK.
    /// </summary>
    private static List<(string Label, object?[] Args)> BuildForwardDispatchAttempts(DateTime from, DateTime to)
    {
        var now = DateTime.Now;
        var formats = new (string Label, Func<DateTime, object> Convert)[]
        {
            ("PI-relative *-Ns", t => PiRelative(t, now)),
            ("BSTR dd.MM.yyyy HH:mm:ss", t => t.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR yyyy-MM-dd HH:mm:ss", t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            ("DateTime", t => t),
        };
        var attempts = new List<(string Label, object?[] Args)>();
        foreach (var format in formats)
        {
            var start = format.Convert(from);
            var end = format.Convert(to);
            foreach (var boundary in new[] { 3, 1, 0, 2 })
            {
                attempts.Add(($"RecordedValues(from,to,{boundary},\"\",0,null); {format.Label}", new object?[] { start, end, boundary, "", 0, null }));
                attempts.Add(($"RecordedValues(from,to,{boundary}); {format.Label}", new object?[] { start, end, boundary }));
            }
        }
        return attempts;
    }

    /// <summary>
    /// Попытки вызова <c>_PIData.RecordedValues</c> через vtable (6 аргументов, как в Interop.PISDK):
    /// StartTime/EndTime — DateTime (VT_DATE, как рабочий ArcValue) или строки PI Time;
    /// BoundaryType — PIBoundaryTypeConstants: btAuto=3, btOutside=1, btInside=0, btInterp=2.
    /// Сначала все форматы времени с boundary 3 (Automatic), затем остальные boundary.
    /// Относительное PI Time «*-Ns» — последним: оно считается по часам сервера PI, поэтому
    /// при расхождении часов с клиентом может сдвинуть окно; включается в диапазон с запасом.
    /// </summary>
    private static List<(string Label, object Start, object End, int Boundary)> BuildRecordedValueVtableAttempts(DateTime from, DateTime to)
    {
        var now = DateTime.Now;
        var formats = new (string Label, Func<DateTime, object> From, Func<DateTime, object> To)[]
        {
            ("DateTime", t => t, t => t),
            ("BSTR dd.MM.yyyy HH:mm:ss", t => t.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                t => t.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR yyyy-MM-dd HH:mm:ss", t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR yyyy-MM-ddTHH:mm:ss", t => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                t => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            // Начало округляем вверх (раньше), конец — вниз (позже), чтобы не потерять крайние записи.
            ("PI-relative *-Ns", t => PiRelativeCeiling(t, now), t => PiRelativeFloor(t, now)),
        };
        var attempts = new List<(string Label, object Start, object End, int Boundary)>();
        foreach (var boundary in new[] { 3, 1, 0, 2 })
        {
            foreach (var format in formats)
            {
                attempts.Add((
                    $"vtable RecordedValues(from,to,{boundary},\"\",0,null); {format.Label}",
                    format.From(from), format.To(to), boundary));
            }
        }
        return attempts;
    }

    private static List<(string Label, object?[] Args)> BuildRecordedValueAttempts(DateTime from, DateTime to)
    {
        var boundaries = PiSdkConstants.BoundaryCandidates();
        var now = DateTime.Now;
        // VBA-пример OSIsoft передаёт время строками (BSTR): на рабочем PI SDK
        // RecordedValues принимает именно строки; VT_DATE даёт DISP_E_TYPEMISMATCH.
        // Дополнительно — относительное PI Time «*-Ns» от текущего момента, как в рабочем
        // примере `Data.RecordedValues('*-6h', '*', 3, "", 0, None)`.
        var formats = new (string Label, Func<DateTime, object> Convert)[]
        {
            ("PI-relative *-Ns", t => PiRelative(t, now)),
            ("BSTR dd.MM.yyyy HH:mm:ss", t => t.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR dd.MM.yyyy HH:mm", t => t.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)),
            ("BSTR yyyy-MM-dd HH:mm:ss", t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR yyyy-MM-ddTHH:mm:ss", t => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR MM/dd/yyyy HH:mm:ss", t => t.ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR dd-MMM-yyyy HH:mm:ss", t => t.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("BSTR dd/MM/yyyy HH:mm:ss", t => t.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
            ("VT_DATE", t => t),
        };
        var attempts = new List<(string Label, object?[] Args)>();
        foreach (var format in formats)
        {
            var start = format.Convert(from);
            var end = format.Convert(to);
            // Синтаксис PI SDK: RecordedValues StartTime, EndTime, BoundaryType,
            // [FilterExp], [ShowFiltered], [AsyncStatus]. VBA-пример OSIsoft:
            // myTag.Data.RecordedValues(startTime, endTime, btOutside).
            foreach (var boundary in boundaries)
            {
                attempts.Add(($"RecordedValues(from,to,{boundary}); {format.Label}", new object?[] { start, end, boundary }));
                // Полный набор аргументов с пропущенными необязательными (DISP_E_PARAMNOTFOUND).
                attempts.Add(($"RecordedValues(from,to,{boundary},missing,missing,missing); {format.Label}", new object?[] { start, end, boundary, MissingArg, MissingArg, MissingArg }));
                // Явные null/false для FilterExp/ShowFiltered/AsyncStatus.
                attempts.Add(($"RecordedValues(from,to,{boundary},\"\",0,null); {format.Label}", new object?[] { start, end, boundary, "", 0, null }));
                attempts.Add(($"RecordedValues(from,to,{boundary},\"\",0,missing); {format.Label}", new object?[] { start, end, boundary, "", 0, MissingArg }));
                attempts.Add(($"RecordedValues(from,to,{boundary},\"\",0); {format.Label}", new object?[] { start, end, boundary, "", 0 }));
                attempts.Add(($"RecordedValues(from,to,{boundary},null,false,null); {format.Label}", new object?[] { start, end, boundary, null, false, null }));
                attempts.Add(($"RecordedValues(from,to,{boundary},\"\",false,null); {format.Label}", new object?[] { start, end, boundary, "", false, null }));
                // Укороченные варианты (nullable optionals).
                attempts.Add(($"RecordedValues(from,to,{boundary},null); {format.Label}", new object?[] { start, end, boundary, null }));
                attempts.Add(($"RecordedValues(from,to,{boundary},null,false); {format.Label}", new object?[] { start, end, boundary, null, false }));
            }
            // Без boundary (на случай реализации с необязательным boundary).
            attempts.Add(($"RecordedValues(from,to); {format.Label}", new object?[] { start, end }));
            attempts.Add(($"RecordedValues(from,to,missing,missing,missing,missing); {format.Label}", new object?[] { start, end, MissingArg, MissingArg, MissingArg, MissingArg }));
        }
        return attempts;
    }

    /// <summary>Относительное время PI Time: смещение от текущего момента в секундах («*-123s»).</summary>
    private static string PiRelative(DateTime moment, DateTime now)
    {
        var seconds = (long)Math.Round((now - moment).TotalSeconds);
        return seconds >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"*-{seconds}s")
            : string.Create(CultureInfo.InvariantCulture, $"*+{-seconds}s");
    }

    /// <summary>Относительное PI Time для начала диапазона: секунды вверх (начало чуть раньше).</summary>
    private static string PiRelativeCeiling(DateTime moment, DateTime now)
    {
        var seconds = (long)Math.Ceiling((now - moment).TotalSeconds);
        return seconds >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"*-{seconds}s")
            : string.Create(CultureInfo.InvariantCulture, $"*+{-seconds}s");
    }

    /// <summary>Относительное PI Time для конца диапазона: секунды вниз (конец чуть позже).</summary>
    private static string PiRelativeFloor(DateTime moment, DateTime now)
    {
        var seconds = (long)Math.Floor((now - moment).TotalSeconds);
        return seconds >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"*-{seconds}s")
            : string.Create(CultureInfo.InvariantCulture, $"*+{-seconds}s");
    }

    private static void WriteRangeErrorLog(string tag, DateTime from, DateTime to, IReadOnlyList<string> errors)
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDirectory, "pi-range-error.txt");
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("========================================================");
            sb.AppendLine("--- RecordedValues не вызвался ---");
            sb.AppendLine($"Время: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine($"Тег: {tag}");
            sb.AppendLine($"Диапазон: {from:dd.MM.yyyy HH:mm:ss} — {to:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine($"Процесс: {(Environment.Is64BitProcess ? "64-бит" : "32-бит")}");
            foreach (var name in new[] { "PISDK", "PISDKCommon", "PISDKDlg", "Interop.PISDK" })
            {
                try
                {
                    var asm = Assembly.Load(name);
                    sb.AppendLine($"Сборка {name}: {asm.FullName}");
                }
                catch (Exception ex) { sb.AppendLine($"Сборка {name}: не загружена ({ex.GetType().Name})"); }
            }
            sb.AppendLine($"Попыток: {errors.Count}");
            foreach (var e in errors) sb.AppendLine("  " + e);
            File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // журнал диагностики не должен скрывать исходную ошибку
        }
    }

    private static void WriteExtractionErrorLog(
        string tag, DateTime from, DateTime to, IReadOnlyList<object> items,
        int missingTime, int inRangeWithTime, int missingValue, int failed)
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDirectory, "pi-range-error.txt");
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("========================================================");
            sb.AppendLine("--- RecordedValues вызвался, но записи не разобраны ---");
            sb.AppendLine($"Время: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine($"Тег: {tag}");
            sb.AppendLine($"Диапазон: {from:dd.MM.yyyy HH:mm:ss} — {to:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine($"Процесс: {(Environment.Is64BitProcess ? "64-бит" : "32-бит")}");
            sb.AppendLine("RecordedValues вызвался, но записи не разобраны:");
            sb.AppendLine($"  записей: {items.Count}; без времени: {missingTime}; со временем в диапазоне: {inRangeWithTime}; без значения: {missingValue}; ошибок чтения значения: {failed}");
            for (var i = 0; i < items.Count && i < 5; i++)
            {
                var item = items[i];
                sb.AppendLine($"Запись[{i}]: тип {item.GetType().FullName}");
                sb.AppendLine("  Value: " + DescribeComProperty(item, "Value"));
                sb.AppendLine("  TimeStamp: " + DescribeComProperty(item, "TimeStamp"));
                sb.AppendLine("  Timestamp: " + DescribeComProperty(item, "Timestamp"));
            }
            File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // журнал диагностики не должен скрывать исходную ошибку
        }
    }

    private static string DescribeComProperty(object target, string name)
    {
        try
        {
            var raw = target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);
            if (raw is null) return "null";
            var type = raw.GetType();
            var text = type.FullName ?? type.Name;
            if (raw is string s) text += $" \"{s}\"";
            else if (raw is IFormattable formattable) text += $" = {formattable.ToString(null, CultureInfo.InvariantCulture)}";
            if (type.FullName == "System.__ComObject")
            {
                foreach (var nested in new[] { "LocalDate", "UTCSeconds" })
                {
                    try
                    {
                        var v = type.InvokeMember(nested, BindingFlags.GetProperty, null, raw, null);
                        text += $"; {nested}={v?.GetType().Name}:{v}";
                    }
                    catch
                    {
                        text += $"; {nested}=нет";
                    }
                }
            }
            return text;
        }
        catch (Exception ex)
        {
            return "ошибка: " + PiDiagnostics.Flatten(ex.GetBaseException());
        }
    }

    /// <summary>
    /// Дописать в pi-range-error.txt итог запасного обхода ArcValue и (для диагностики)
    /// свойства PIValue: проблемного (на котором не прочиталось время) или первого полученного.
    /// </summary>
    private static void AppendArcValueFallbackLog(
        string tag, DateTime from, DateTime to, string error,
        DateTime? failedAt, object? raw, string? details)
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDirectory, "pi-range-error.txt");
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("========================================================");
            sb.AppendLine("--- Запасной обход через ArcValue ---");
            sb.AppendLine($"Время: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine($"Тег: {tag}");
            sb.AppendLine($"Диапазон: {from:dd.MM.yyyy HH:mm:ss} — {to:dd.MM.yyyy HH:mm:ss}");
            sb.AppendLine("Ошибка: " + error);
            if (failedAt.HasValue) sb.AppendLine($"Момент запроса ArcValue: {failedAt.Value:dd.MM.yyyy HH:mm:ss}");
            if (!string.IsNullOrEmpty(details)) sb.AppendLine("Детали: " + details);
            if (raw is not null)
            {
                sb.AppendLine($"PIValue: тип {raw.GetType().FullName}");
                sb.AppendLine("  Value: " + DescribeComProperty(raw, "Value"));
                sb.AppendLine("  TimeStamp: " + DescribeComProperty(raw, "TimeStamp"));
                sb.AppendLine("  Timestamp: " + DescribeComProperty(raw, "Timestamp"));
            }
            File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // журнал диагностики не должен скрывать исходную ошибку
        }
    }

    private static bool TryEnumerateComValues(object collection, out List<object> items, out string error)
    {
        error = "";
        // PI SDK: PIValues (IID F293A83A-…) — Count/Item напрямую через vtable _PIValues,
        // без IDispatch (он у PI SDK на рабочем ПК ненадёжен).
        if (TryEnumeratePiValuesVtable(collection, out items, out var vtableError))
            return true;

        if (PiArchiveRange.TryEnumerate(collection, out items, out error))
            return true;

        // Reflection не справился (например, RCW без IEnumerable/Item в метаданных) — сырой IDispatch.
        if (!TryReadComCount(collection, out var count))
        {
            if (string.IsNullOrEmpty(error)) error = "не удалось прочитать Count коллекции PIValues";
            if (vtableError.Length > 0) error = vtableError + "; " + error;
            return false;
        }
        if (count == 0)
        {
            items = new List<object>();
            error = "";
            return true;
        }

        List<object>? fallback = null;
        for (var baseIndex = 1; baseIndex >= 0; baseIndex--)
        {
            var candidate = new List<object>();
            var ok = true;
            for (var i = 0; i < count; i++)
            {
                if (!TryGetComItem(collection, baseIndex + i, out var item)) { ok = false; break; }
                if (item is not null) candidate.Add(item);
            }
            if (!ok) continue;
            if (candidate.Count == count) { items = candidate; error = ""; return true; }
            fallback ??= candidate;
        }
        if (fallback is not null) { items = fallback; error = ""; return true; }
        error = $"не удалось прочитать элементы PIValues через IDispatch (Count={count})";
        if (vtableError.Length > 0) error = vtableError + "; " + error;
        return false;
    }

    /// <summary>
    /// Перечислить PIValues через vtable _PIValues: Count (0) и Item(Int32 key) (1).
    /// Индексация в PI SDK — 1-based (как в VBA-коллекциях); на всякий случай перебираются
    /// обе базы. Если объект не PIValues (или не поддерживает интерфейс) — false с пустой
    /// ошибкой, и вызывающий пробует общие пути.
    /// </summary>
    private static bool TryEnumeratePiValuesVtable(object collection, out List<object> items, out string error)
    {
        items = new List<object>();
        error = "";
        IPIValuesVtable? values;
        try
        {
            values = collection as IPIValuesVtable;
        }
        catch (Exception ex)
        {
            error = "PIValues vtable: " + PiDiagnostics.Flatten(ex);
            return false;
        }
        if (values is null) return false;

        try
        {
            var count = values.Count();
            if (count < 0)
            {
                error = $"PIValues vtable: Count={count}";
                return false;
            }
            if (count == 0) return true;

            List<object>? fallback = null;
            for (var baseIndex = 1; baseIndex >= 0; baseIndex--)
            {
                var candidate = new List<object>();
                var ok = true;
                for (var i = 0; i < count; i++)
                {
                    object? item;
                    try { item = values.Item(baseIndex + i); }
                    catch { ok = false; break; }
                    if (item is not null) candidate.Add(item);
                }
                if (!ok) continue;
                if (candidate.Count == count) { items = candidate; error = ""; return true; }
                fallback ??= candidate;
            }
            if (fallback is not null) { items = fallback; error = ""; return true; }
            error = $"PIValues vtable: не удалось прочитать элементы (Count={count})";
            return false;
        }
        catch (Exception ex)
        {
            error = "PIValues vtable: " + PiDiagnostics.Flatten(ex);
            return false;
        }
    }

    private static bool TryReadComCount(object collection, out int count)
    {
        count = 0;
        foreach (var flags in new[] { 2, 3 })
        {
            if (!TryInvokeRaw(collection, "Count", Array.Empty<object?>(), flags, out var raw, out _, out _)) continue;
            if (raw is null) continue;
            try
            {
                var value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                if (value >= 0) { count = value; return true; }
            }
            catch
            {
                // пробуем следующий вариант
            }
        }
        return false;
    }

    private static bool TryGetComItem(object collection, int index, out object? item)
    {
        item = null;
        var args = new object?[] { index };
        foreach (var flags in new[] { 2, 3, 1 })
            if (TryInvokeRaw(collection, "Item", args, flags, out item, out _, out _))
                return true;
        return TryInvokeRaw(collection, "get_Item", args, 1, out item, out _, out _);
    }

    private static bool TryInvokeDispatchMethod(object target, string member, object?[] args, out object? result, out string error, bool reverseArgs = true)
    {
        // PI SDK — dual-интерфейс: пробуем и DISPATCH_METHOD (1), и combined (3).
        if (TryInvokeRaw(target, member, args, 1, out result, out error, out _, reverseArgs)) return true;
        var first = error;
        if (TryInvokeRaw(target, member, args, 3, out result, out error, out _, reverseArgs)) return true;
        error = "wFlags=1: " + first + "; wFlags=3: " + error;
        return false;
    }

    /// <summary>
    /// Сырой вызов IDispatch::Invoke по имени члена: аргументы пишутся в rgvarg в обратном
    /// порядке (как требует IDispatch), поддерживаются DateTime (VT_DATE/OA), string (VT_BSTR),
    /// int (VT_I4) и null (VT_NULL). Результат — RCW для VT_DISPATCH/VT_UNKNOWN, иначе
    /// Marshal.GetObjectForNativeVariant с VariantClear. Исключений не бросает.
    /// </summary>
    private static bool TryInvokeRaw(
        object target, string member, object?[] args, int wFlags,
        out object? result, out string error, out int hresult, bool reverseArgs = true)
    {
        result = null;
        error = "";
        hresult = 0;

        IDispatchRaw? dispatch;
        try
        {
            dispatch = target as IDispatchRaw;
            if (dispatch is null)
            {
                var unk = Marshal.GetIUnknownForObject(target);
                try { dispatch = (IDispatchRaw)Marshal.GetTypedObjectForIUnknown(unk, typeof(IDispatchRaw)); }
                finally { Marshal.Release(unk); }
            }
        }
        catch (Exception ex)
        {
            error = "объект не поддерживает IDispatch: " + PiDiagnostics.Flatten(ex);
            return false;
        }

        var iidNull = Guid.Empty;
        int dispid;
        try
        {
            var hrId = dispatch.GetIDsOfNames(ref iidNull, new[] { member }, 1, 0x0409, out dispid);
            if (hrId < 0)
            {
                hresult = hrId;
                error = $"GetIDsOfNames({member}): {HrText(hrId)}";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = $"GetIDsOfNames({member}): {PiDiagnostics.Flatten(ex)}";
            return false;
        }

        var bstrs = new List<IntPtr>();
        IntPtr argsMem = IntPtr.Zero, resultMem = IntPtr.Zero, excepMem = IntPtr.Zero;
        try
        {
            var count = args.Length;
            if (count > 0)
            {
                argsMem = Marshal.AllocHGlobal(VariantSize * count);
                for (var i = 0; i < count; i++)
                {
                    // IDispatch::Invoke по стандарту COM принимает rgvarg в обратном порядке:
                    // последний аргумент первым. reverseArgs=false — экспериментальный прямой порядок.
                    var arg = reverseArgs ? args[count - 1 - i] : args[i];
                    var ptr = argsMem + i * VariantSize;
                    switch (arg)
                    {
                        case null:
                            WriteVariant(ptr, VtNull);
                            break;
                        case var missing when ReferenceEquals(missing, MissingArg):
                            WriteVariant(ptr, VtError, i: DispEParamNotFound);
                            break;
                        case bool bv:
                            WriteVariant(ptr, VtBool, i: bv ? -1 : 0);
                            break;
                        case DateTime dt:
                            WriteVariant(ptr, VtDate, d: dt.ToOADate());
                            break;
                        case string s:
                            var bstr = Marshal.StringToBSTR(s);
                            bstrs.Add(bstr);
                            WriteVariant(ptr, VtBstr, ptrValue: bstr);
                            break;
                        case int iv:
                            WriteVariant(ptr, VtI4, i: iv);
                            break;
                        default:
                            error = "неподдерживаемый тип аргумента: " + arg.GetType().Name;
                            return false;
                    }
                }
            }

            resultMem = Marshal.AllocHGlobal(VariantSize);
            for (var k = 0; k < VariantSize; k++) Marshal.WriteByte(resultMem, k, 0);
            excepMem = Marshal.AllocHGlobal(IntPtr.Size * 8);
            for (var k = 0; k < IntPtr.Size * 8; k++) Marshal.WriteByte(excepMem, k, 0);

            var dp = new DispParams { rgvarg = argsMem, rgdispidNamedArgs = IntPtr.Zero, cArgs = count, cNamedArgs = 0 };
            var hr = dispatch.Invoke(dispid, ref iidNull, 0x0409, wFlags, ref dp, resultMem, excepMem, out var argErr);
            if (hr < 0)
            {
                hresult = hr;
                var extra = ExtractExceptionDescription(hr, excepMem);
                error = $"{HrText(hr)} (argErr={argErr}, args={count}, wFlags={wFlags})" + (extra.Length > 0 ? ": " + extra : "");
                return false;
            }

            var vt = Marshal.ReadInt16(resultMem, 0);
            if (vt == VtEmpty || vt == VtNull) { result = null; return true; }
            if (vt == VtDispatch || vt == VtUnknown)
            {
                var p = IntPtr.Size == 8 ? Marshal.ReadIntPtr(resultMem, 8) : new IntPtr(Marshal.ReadInt32(resultMem, 8));
                if (p == IntPtr.Zero) { result = null; return true; }
                try { result = Marshal.GetObjectForIUnknown(p); }
                finally { Marshal.Release(p); }
                return true;
            }
            if (vt == VtError)
            {
                var scode = Marshal.ReadInt32(resultMem, 8);
                hresult = scode;
                error = "результат VT_ERROR: " + HrText(scode);
                return false;
            }
            try
            {
                result = Marshal.GetObjectForNativeVariant(resultMem);
                VariantClear(resultMem);
                return true;
            }
            catch (Exception ex)
            {
                error = $"результат не преобразован (vt={vt}): {PiDiagnostics.Flatten(ex)}";
                result = null;
                return false;
            }
        }
        catch (Exception ex)
        {
            error = PiDiagnostics.Flatten(ex);
            return false;
        }
        finally
        {
            foreach (var bstr in bstrs)
            {
                try { Marshal.FreeBSTR(bstr); } catch { /* не критично */ }
            }
            if (argsMem != IntPtr.Zero) Marshal.FreeHGlobal(argsMem);
            if (resultMem != IntPtr.Zero) Marshal.FreeHGlobal(resultMem);
            if (excepMem != IntPtr.Zero) Marshal.FreeHGlobal(excepMem);
        }
    }

    private static string ExtractExceptionDescription(int hr, IntPtr excepMem)
    {
        if (hr != DispEException || excepMem == IntPtr.Zero) return "";
        try
        {
            // EXCEPINFO: bstrDescription на смещении 16 (x64) / 8 (x86).
            var offset = IntPtr.Size == 8 ? 16 : 8;
            var ptr = IntPtr.Size == 8 ? Marshal.ReadIntPtr(excepMem, offset) : new IntPtr(Marshal.ReadInt32(excepMem, offset));
            if (ptr == IntPtr.Zero) return "";
            var text = Marshal.PtrToStringBSTR(ptr) ?? "";
            try { Marshal.FreeBSTR(ptr); } catch { /* не критично */ }
            return text.Trim();
        }
        catch
        {
            return "";
        }
    }

    public void Dispose()
    {
        // COM-объекты освободит GC (как в legacy); поля _pisdk/_server/_points удерживают RCW.
    }
}

/// <summary>Константы PI SDK. rtAtOrBefore = 1 (проверено по Interop.PISDK: rtAtOrBefore=1, rtAtOrAfter=2).</summary>
internal static class PiSdkConstants
{
    public static int RtAtOrBefore()
    {
        try
        {
            var interop = Assembly.Load("PISDK");
            var enumType = interop.GetType("PISDK.RetrievalTypeConstants");
            if (enumType is not null && enumType.IsEnum)
            {
                var name = Enum.GetNames(enumType).FirstOrDefault(n => n.Equals("rtAtOrBefore", StringComparison.OrdinalIgnoreCase));
                if (name is not null) return Convert.ToInt32(Enum.Parse(enumType, name));
            }
        }
        catch
        {
            // interop-сборки нет — берём известное значение enum PI SDK
        }
        return 1;
    }

    /// <summary>
    /// Кандидаты значения enum PIBoundaryTypeConstants для <c>PIData.RecordedValues</c>.
    /// Если Interop-сборка PISDK доступна, сначала идут реальные значения enum по именам
    /// (Outside, затем Inside, затем остальные), затем известные 1, 2, 0, 3, 4 (1 — вероятный
    /// btOutside из VBA-примера; на всякий случай перебираются и соседние значения).
    /// </summary>
    public static IReadOnlyList<int> BoundaryCandidates()
    {
        var result = new List<int>();
        void Add(int value)
        {
            if (!result.Contains(value)) result.Add(value);
        }

        try
        {
            var interop = Assembly.Load("PISDK");
            var enumType = interop.GetType("PISDK.PIBoundaryTypeConstants");
            if (enumType is null || !enumType.IsEnum)
            {
                try
                {
                    enumType = interop.GetTypes().FirstOrDefault(t =>
                        t.IsEnum && t.Name.Contains("Boundary", StringComparison.OrdinalIgnoreCase));
                }
                catch (ReflectionTypeLoadException ex)
                {
                    enumType = ex.Types.Where(t => t is not null)
                        .FirstOrDefault(t => t!.IsEnum && t.Name.Contains("Boundary", StringComparison.OrdinalIgnoreCase));
                }
            }
            if (enumType is not null && enumType.IsEnum)
            {
                var names = Enum.GetNames(enumType);
                foreach (var needle in new[] { "outside", "inside" })
                {
                    foreach (var name in names.Where(n => n.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                        Add(Convert.ToInt32(Enum.Parse(enumType, name), CultureInfo.InvariantCulture));
                }
                foreach (var name in names)
                    Add(Convert.ToInt32(Enum.Parse(enumType, name), CultureInfo.InvariantCulture));
            }
        }
        catch
        {
            // interop-сборки нет — берём известные значения enum PI SDK
        }

        // 3 — BoundaryTypeConstants.Automatic из рабочего Python-примера
        // Data.RecordedValues('*-6h', '*', 3, "", 0, None); затем соседние значения и btOutside=1.
        foreach (var fallback in new[] { 3, 1, 2, 0, 4 }) Add(fallback);
        return result;
    }
}
