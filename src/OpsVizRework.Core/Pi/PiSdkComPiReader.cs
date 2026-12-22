using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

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
                         + (Environment.Is64BitProcess ? " (возможно, он только 32-битный — тогда нужна x86-сборка OpsVizRework)" : "");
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

    private const short VtEmpty = 0, VtNull = 1, VtI4 = 3, VtR8 = 5, VtDate = 7, VtBstr = 8, VtDispatch = 9, VtError = 10, VtUnknown = 13;
    private const int DispEParamNotFound = unchecked((int)0x80020004);
    private static int VariantSize => IntPtr.Size == 8 ? 24 : 16;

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
            case VtDispatch:
            case VtUnknown:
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
    // Слот 12 в vtable — ArcValue (после IUnknown и 12 методов свойств _PIData).
    // Методы-заглушки стоят только чтобы занять слоты; вызывается только ArcValue.
    [ComImport, Guid("1CB86961-CE23-11D2-BF1D-0060B0290178"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPIDataVtable
    {
        [PreserveSig] int Slot0(); [PreserveSig] int Slot1(); [PreserveSig] int Slot2(); [PreserveSig] int Slot3();
        [PreserveSig] int Slot4(); [PreserveSig] int Slot5(); [PreserveSig] int Slot6(); [PreserveSig] int Slot7();
        [PreserveSig] int Slot8(); [PreserveSig] int Slot9(); [PreserveSig] int Slot10(); [PreserveSig] int Slot11();
        [return: MarshalAs(UnmanagedType.Interface)]
        object ArcValue([In, MarshalAs(UnmanagedType.Struct)] object timeStamp, [In] int mode,
            [In, MarshalAs(UnmanagedType.Interface)] object? asynchStatus);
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
            dynamic points = _points;
            dynamic? point = points[tag];
            if (point is null) throw new PiException("тег не найден: " + tag);
            dynamic dataDynamic = point.Data;
            object data = (object)dataDynamic;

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
            if (value is null) throw new PiException("ArcValue вернул null");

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
}
