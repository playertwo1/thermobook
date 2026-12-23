using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Telemetria estruturada de bateria coletada em segundo plano (IOCTLs Win32 com fallback em PowerStatus).</summary>
internal sealed record BatteryTelemetry(
    bool HasBattery,
    double Percent,
    bool Plugged,
    bool Charging,
    int SecondsLeft,
    double? PowerWatts = null,
    double? RemainingWh = null,
    double? FullChargedWh = null,
    double? DesignWh = null,
    double? HealthPercent = null,
    uint? CycleCount = null);

/// <summary>Propriedades estáticas retornadas por <c>IOCTL_BATTERY_QUERY_INFORMATION</c> (<c>BatteryInformation</c>).</summary>
internal readonly record struct BatteryStaticInfo(
    uint Capabilities,
    uint DesignedCapacity,
    uint FullChargedCapacity,
    uint CycleCount);

/// <summary>Estado dinâmico retornado por <c>IOCTL_BATTERY_QUERY_STATUS</c>.</summary>
internal readonly record struct BatteryDynamicStatus(
    uint PowerState,
    uint Capacity,
    uint Voltage,
    int Rate);

/// <summary>Leitura básica de fallback obtida de <c>SystemInformation.PowerStatus</c>.</summary>
internal readonly record struct SystemPowerFallback(
    bool HasBattery,
    double Percent,
    bool Plugged,
    bool Charging,
    int SecondsLeft);

/// <summary>Handle aberto de um dispositivo de bateria para consultas IOCTL sem privilégios de administrador.</summary>
internal interface IBatteryDevice : IDisposable
{
    bool TryQueryTag(out uint tag);
    bool TryQueryInformation(uint tag, out BatteryStaticInfo info);
    bool TryQueryStatus(uint tag, out BatteryDynamicStatus status);
}

/// <summary>Isola chamadas nativas Win32 de enumeração e IOCTL de bateria para permitir testes determinísticos.</summary>
internal interface IBatteryApi
{
    IReadOnlyList<string> EnumerateBatteryDevices();
    IBatteryDevice? OpenDevice(string devicePath);
    SystemPowerFallback ReadSystemPowerStatus();
}

/// <summary>
/// Lê telemetria de bateria (potência em W, capacidade em Wh, saúde e ciclos) via IOCTLs padrão do Windows
/// (<c>SetupDi*</c> + <c>DeviceIoControl</c>), sem administrador nem driver de kernel.
/// Propriedades estáticas ficam em cache por <c>BatteryTag</c>; erros nativos nunca sobem e degradam para <c>PowerStatus</c>.
/// </summary>
internal sealed class BatterySensor
{
    internal const uint BatteryTagInvalid = 0;
    internal const uint BatteryUnknownCapacity = 0xFFFFFFFF;
    internal const int BatteryUnknownRate = unchecked((int)0x80000000);
    internal const uint BatteryCapacityRelative = 0x40000000;

    internal const uint BatteryPowerOnLine = 0x00000001;
    internal const uint BatteryDischarging = 0x00000002;
    internal const uint BatteryCharging = 0x00000004;

    internal static readonly TimeSpan DefaultStaticRefreshInterval = TimeSpan.FromMinutes(5);

    private readonly record struct CachedStatic(uint Tag, BatteryStaticInfo Info, DateTime RefreshedUtc);

    private readonly object _gate = new();
    private readonly IBatteryApi _api;
    private readonly TimeSpan _staticRefreshInterval;
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<string, CachedStatic> _staticCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string>? _cachedPaths;
    private long _cacheGeneration;
    private long _observedGeneration;

    public BatterySensor() : this(Win32BatteryApi.Instance, DefaultStaticRefreshInterval, () => DateTime.UtcNow) { }

    internal BatterySensor(IBatteryApi api, TimeSpan? staticRefreshInterval = null, Func<DateTime>? utcNow = null)
    {
        _api = api;
        _staticRefreshInterval = staticRefreshInterval ?? DefaultStaticRefreshInterval;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Marca o cache de caminhos de dispositivos e propriedades estáticas como inválido sem bloquear a thread da UI.</summary>
    public void InvalidateDeviceCache() => Interlocked.Increment(ref _cacheGeneration);

    /// <summary>Coleta uma leitura completa de bateria. Nunca lança exceções nativas.</summary>
    public BatteryTelemetry Read()
    {
        lock (_gate)
        {
            long generation = Volatile.Read(ref _cacheGeneration);
            if (generation != _observedGeneration)
            {
                _cachedPaths = null;
                _staticCache.Clear();
                _observedGeneration = generation;
            }

            var fallback = ReadFallbackSafe();
            if (!fallback.HasBattery)
            {
                _cachedPaths = null;
                _staticCache.Clear();
                return FromFallback(fallback);
            }

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    bool usedCached = _cachedPaths is not null;
                    var paths = _cachedPaths ?? _api.EnumerateBatteryDevices();
                    if (paths.Count == 0)
                    {
                        _cachedPaths = null;
                        _staticCache.Clear();
                        return FromFallback(fallback);
                    }

                    if (!usedCached)
                        _cachedPaths = paths;

                    PruneStaleCache(paths);
                    var nowUtc = _utcNow();

                    int presentCount = 0;
                    bool anyDeviceError = false;
                    bool anyPlugged = false;
                    bool anyCharging = false;
                    bool anyPowerState = false;

                    double sumRemainingMwh = 0;
                    bool anyRemaining = false;
                    bool allRemainingValid = true;

                    double sumFullMwh = 0;
                    bool anyFull = false;

                    double sumDesignMwh = 0;
                    bool anyDesign = false;

                    double sumRateMw = 0;
                    bool anyRate = false;

                    uint maxCycles = 0;

                    foreach (var path in paths)
                    {
                        using var device = _api.OpenDevice(path);
                        if (device is null)
                        {
                            anyDeviceError = true;
                            continue;
                        }
                        if (!device.TryQueryTag(out uint tag) || tag == BatteryTagInvalid)
                        {
                            anyDeviceError = true;
                            continue;
                        }

                        BatteryStaticInfo? staticInfo = GetOrRefreshStaticInfo(path, tag, device, nowUtc);
                        bool hasStatus = device.TryQueryStatus(tag, out var status);
                        if (!hasStatus && staticInfo is null) continue;

                        presentCount++;

                        bool relativeUnits = staticInfo is { } si && (si.Capabilities & BatteryCapacityRelative) != 0;

                        if (staticInfo is { } info)
                        {
                            if (!relativeUnits)
                            {
                                if (info.FullChargedCapacity is > 0 and not BatteryUnknownCapacity)
                                {
                                    sumFullMwh += info.FullChargedCapacity;
                                    anyFull = true;
                                }
                                if (info.DesignedCapacity is > 0 and not BatteryUnknownCapacity)
                                {
                                    sumDesignMwh += info.DesignedCapacity;
                                    anyDesign = true;
                                }
                            }

                            if (info.CycleCount > maxCycles)
                                maxCycles = info.CycleCount;
                        }

                        if (hasStatus)
                        {
                            anyPowerState = true;
                            if ((status.PowerState & BatteryPowerOnLine) != 0) anyPlugged = true;
                            if ((status.PowerState & BatteryCharging) != 0) anyCharging = true;

                            if (!relativeUnits)
                            {
                                if (status.Capacity != BatteryUnknownCapacity)
                                {
                                    sumRemainingMwh += status.Capacity;
                                    anyRemaining = true;
                                }
                                else
                                {
                                    allRemainingValid = false;
                                }

                                if (status.Rate != BatteryUnknownRate)
                                {
                                    sumRateMw += NormalizeRateSign(status.Rate, status.PowerState);
                                    anyRate = true;
                                }
                            }
                            else
                            {
                                allRemainingValid = false;
                            }
                        }
                        else
                        {
                            allRemainingValid = false;
                        }
                    }

                    if ((anyDeviceError || presentCount == 0) && usedCached && attempt == 0)
                    {
                        _cachedPaths = null;
                        _staticCache.Clear();
                        continue;
                    }

                    if (presentCount == 0)
                    {
                        _cachedPaths = null;
                        _staticCache.Clear();
                        return FromFallback(fallback);
                    }

                    if (anyDeviceError)
                        _cachedPaths = null;

                    double? remainingWh = anyRemaining && allRemainingValid ? sumRemainingMwh / 1000.0 : null;
                    double? fullWh = anyFull && sumFullMwh > 0 ? sumFullMwh / 1000.0 : null;
                    double? designWh = anyDesign && sumDesignMwh > 0 ? sumDesignMwh / 1000.0 : null;
                    double? healthPct = fullWh is > 0 && designWh is > 0
                        ? Math.Clamp(fullWh.Value / designWh.Value * 100.0, 0.0, 100.0)
                        : null;
                    double? powerWatts = anyRate ? sumRateMw / 1000.0 : null;
                    uint? cycles = maxCycles > 0 ? maxCycles : null;

                    double percent = fallback.HasBattery && double.IsFinite(fallback.Percent)
                        ? fallback.Percent
                        : remainingWh is { } rem && fullWh is > 0
                            ? Math.Round(Math.Clamp(rem / fullWh.Value * 100.0, 0.0, 100.0))
                            : double.NaN;

                    bool plugged = anyPowerState ? (anyPlugged || fallback.Plugged) : fallback.Plugged;
                    bool charging = anyPowerState ? anyCharging : fallback.Charging;

                    return new BatteryTelemetry(
                        HasBattery: true,
                        Percent: percent,
                        Plugged: plugged,
                        Charging: charging,
                        SecondsLeft: fallback.SecondsLeft,
                        PowerWatts: powerWatts,
                        RemainingWh: remainingWh,
                        FullChargedWh: fullWh,
                        DesignWh: designWh,
                        HealthPercent: healthPct,
                        CycleCount: cycles);
                }

                return FromFallback(fallback);
            }
            catch
            {
                _cachedPaths = null;
                _staticCache.Clear();
                return FromFallback(fallback);
            }
        }
    }

    /// <summary>Normaliza o sinal da taxa (mW) quando o firmware reporta valor positivo durante descarga ou negativo durante carga.</summary>
    internal static int NormalizeRateSign(int rawRate, uint powerState)
    {
        if (rawRate == 0 || rawRate == BatteryUnknownRate) return rawRate;
        bool discharging = (powerState & BatteryDischarging) != 0;
        bool charging = (powerState & BatteryCharging) != 0;
        if (discharging && !charging && rawRate > 0) return -rawRate;
        if (charging && !discharging && rawRate < 0) return -rawRate;
        return rawRate;
    }

    private BatteryStaticInfo? GetOrRefreshStaticInfo(string path, uint tag, IBatteryDevice device, DateTime nowUtc)
    {
        bool hasCached = _staticCache.TryGetValue(path, out var cached);
        bool tagMatches = hasCached && cached.Tag == tag;
        bool fresh = tagMatches && nowUtc - cached.RefreshedUtc < _staticRefreshInterval;
        if (fresh) return cached.Info;

        if (device.TryQueryInformation(tag, out var info))
        {
            _staticCache[path] = new CachedStatic(tag, info, nowUtc);
            return info;
        }

        return tagMatches ? cached.Info : null;
    }

    private void PruneStaleCache(IReadOnlyList<string> activePaths)
    {
        if (_staticCache.Count == 0) return;
        List<string>? toRemove = null;
        foreach (var key in _staticCache.Keys)
        {
            bool stillPresent = false;
            for (int i = 0; i < activePaths.Count; i++)
            {
                if (string.Equals(activePaths[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    stillPresent = true;
                    break;
                }
            }
            if (!stillPresent)
            {
                toRemove ??= [];
                toRemove.Add(key);
            }
        }
        if (toRemove is null) return;
        foreach (var key in toRemove) _staticCache.Remove(key);
    }

    private SystemPowerFallback ReadFallbackSafe()
    {
        try
        {
            return _api.ReadSystemPowerStatus();
        }
        catch
        {
            return new SystemPowerFallback(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1);
        }
    }

    private static BatteryTelemetry FromFallback(SystemPowerFallback fallback) => new(
        HasBattery: fallback.HasBattery,
        Percent: fallback.HasBattery ? fallback.Percent : double.NaN,
        Plugged: fallback.Plugged,
        Charging: fallback.Charging,
        SecondsLeft: fallback.SecondsLeft);
}

/// <summary>Formatação em português do Brasil para cartão do Monitor, flyout e tooltip da bandeja.</summary>
internal static class BatteryFormatter
{
    /// <summary>Formata potência em Watts com sinal (+ carregando, - descarregando, sem "-0,0 W").</summary>
    public static string FormatWatts(double watts)
    {
        double rounded = Math.Round(watts, 1);
        if (rounded == 0) return $"{0.0:0.0} W";
        return rounded > 0 ? $"+{rounded:0.0} W" : $"{rounded:0.0} W";
    }

    /// <summary>Formata potência em Watts inteiros com sinal (+ carregando, - descarregando, sem "-0 W") para o tooltip da bandeja.</summary>
    public static string FormatWholeWatts(double watts)
    {
        double rounded = Math.Round(watts, 0);
        if (rounded == 0) return "0 W";
        return rounded > 0 ? $"+{rounded:0} W" : $"{rounded:0} W";
    }

    /// <summary>Formata o detalhe completo do cartão Bateria no Monitor.</summary>
    public static string FormatMonitorDetail(BatteryTelemetry battery)
    {
        if (!battery.HasBattery) return "Sem bateria";

        var parts = new List<string>(5)
        {
            MainForm.BatteryText(battery.Plugged, battery.Charging, battery.SecondsLeft)
        };

        if (battery.PowerWatts is { } watts && double.IsFinite(watts))
            parts.Add(FormatWatts(watts));

        if (battery.RemainingWh is { } rem && double.IsFinite(rem) &&
            battery.FullChargedWh is { } full && double.IsFinite(full) && full > 0)
            parts.Add($"{rem:0.0}/{full:0.0} Wh");
        else if (battery.RemainingWh is { } remOnly && double.IsFinite(remOnly))
            parts.Add($"{remOnly:0.0} Wh");
        else if (battery.FullChargedWh is { } fullOnly && double.IsFinite(fullOnly) && fullOnly > 0)
            parts.Add($"{fullOnly:0.0} Wh");

        if (battery.HealthPercent is { } health && double.IsFinite(health))
            parts.Add($"Saúde {health:0}%");

        if (battery.CycleCount is > 0 and { } cycles)
            parts.Add(cycles == 1 ? "1 ciclo" : $"{cycles} ciclos");

        return string.Join(" · ", parts);
    }

    /// <summary>Formata a linha concisa de bateria para o flyout (cabe em 380 px lógicos).</summary>
    public static string FormatFlyoutLine(BatteryTelemetry battery)
    {
        string pct = double.IsFinite(battery.Percent) ? $"{battery.Percent:0}%" : "–";
        var parts = new List<string>(3) { $"Bateria: {pct}" };

        if (battery.PowerWatts is { } watts && double.IsFinite(watts))
            parts.Add(FormatWatts(watts));

        if (battery.HealthPercent is { } health && double.IsFinite(health))
            parts.Add($"saúde {health:0}%");

        return string.Join(" · ", parts);
    }

    /// <summary>Formata o trecho compacto de bateria para o tooltip da bandeja (limite de 127 caracteres).</summary>
    public static string FormatTraySegment(BatteryTelemetry battery)
    {
        string pct = double.IsFinite(battery.Percent) ? $"{battery.Percent:0}%" : "--";
        return battery.PowerWatts is { } watts && double.IsFinite(watts)
            ? $"Bateria {pct} ({FormatWholeWatts(watts)})"
            : $"Bateria {pct}";
    }
}

/// <summary>Implementação Win32 sem privilégios elevados usando SetupAPI e DeviceIoControl.</summary>
internal sealed partial class Win32BatteryApi : IBatteryApi
{
    public static readonly Win32BatteryApi Instance = new();

    private static readonly Guid GuidDevInterfaceBattery =
        new(0x72631e54, 0x78a4, 0x11d0, 0xbc, 0xf7, 0x00, 0xaa, 0x00, 0xb7, 0xb3, 0x2a);

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorNoMoreItems = 259;

    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;

    private const uint IoctlBatteryQueryTag = 0x00294040;
    private const uint IoctlBatteryQueryInformation = 0x00294044;
    private const uint IoctlBatteryQueryStatus = 0x0029404C;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    private Win32BatteryApi() { }

    public IReadOnlyList<string> EnumerateBatteryDevices()
    {
        var guid = GuidDevInterfaceBattery;
        IntPtr devInfo = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == InvalidHandleValue)
            return [];

        var paths = new List<string>();
        try
        {
            for (uint index = 0; ; index++)
            {
                var ifaceData = new SpDeviceInterfaceData { CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, index, ref ifaceData))
                {
                    if (Marshal.GetLastWin32Error() == ErrorNoMoreItems) break;
                    break;
                }

                uint requiredSize = 0;
                SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, IntPtr.Zero, 0, ref requiredSize, IntPtr.Zero);
                if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || requiredSize <= 4)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // Em SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize = 8 em x64 e 6 em x86; DevicePath começa no offset 4.
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, detailBuf, requiredSize, ref requiredSize, IntPtr.Zero))
                    {
                        string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                        if (!string.IsNullOrWhiteSpace(path))
                            paths.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        return paths;
    }

    public IBatteryDevice? OpenDevice(string devicePath)
    {
        IntPtr handle = CreateFileW(
            devicePath,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == InvalidHandleValue)
            return null;

        return new Win32BatteryDevice(handle);
    }

    public SystemPowerFallback ReadSystemPowerStatus()
    {
        var power = SystemInformation.PowerStatus;
        bool hasBattery = !power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);
        return new SystemPowerFallback(
            HasBattery: hasBattery,
            Percent: hasBattery ? Math.Round(power.BatteryLifePercent * 100) : double.NaN,
            Plugged: power.PowerLineStatus == PowerLineStatus.Online,
            Charging: power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging),
            SecondsLeft: power.BatteryLifeRemaining);
    }

    private sealed class Win32BatteryDevice(IntPtr handle) : IBatteryDevice
    {
        private IntPtr _handle = handle;

        public unsafe bool TryQueryTag(out uint tag)
        {
            uint wait = 0;
            uint result = 0;
            bool ok = DeviceIoControl(
                _handle,
                IoctlBatteryQueryTag,
                &wait, sizeof(uint),
                &result, sizeof(uint),
                out _,
                IntPtr.Zero);
            tag = ok ? result : BatterySensor.BatteryTagInvalid;
            return ok && tag != BatterySensor.BatteryTagInvalid;
        }

        public unsafe bool TryQueryInformation(uint tag, out BatteryStaticInfo info)
        {
            var query = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0, AtRate = 0 };
            NativeBatteryInformation nativeInfo = default;
            bool ok = DeviceIoControl(
                _handle,
                IoctlBatteryQueryInformation,
                &query, sizeof(BatteryQueryInformation),
                &nativeInfo, sizeof(NativeBatteryInformation),
                out _,
                IntPtr.Zero);

            info = ok
                ? new BatteryStaticInfo(
                    nativeInfo.Capabilities,
                    nativeInfo.DesignedCapacity,
                    nativeInfo.FullChargedCapacity,
                    nativeInfo.CycleCount)
                : default;
            return ok;
        }

        public unsafe bool TryQueryStatus(uint tag, out BatteryDynamicStatus status)
        {
            var wait = new BatteryWaitStatus { BatteryTag = tag };
            NativeBatteryStatus nativeStatus = default;
            bool ok = DeviceIoControl(
                _handle,
                IoctlBatteryQueryStatus,
                &wait, sizeof(BatteryWaitStatus),
                &nativeStatus, sizeof(NativeBatteryStatus),
                out _,
                IntPtr.Zero);

            status = ok
                ? new BatteryDynamicStatus(
                    nativeStatus.PowerState,
                    nativeStatus.Capacity,
                    nativeStatus.Voltage,
                    nativeStatus.Rate)
                : default;
            return ok;
        }

        public void Dispose()
        {
            IntPtr h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (h != IntPtr.Zero && h != InvalidHandleValue)
                CloseHandle(h);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint CbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQueryInformation
    {
        public uint BatteryTag;
        public uint InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBatteryInformation
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved0;
        public byte Reserved1;
        public byte Reserved2;
        public uint Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryWaitStatus
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBatteryStatus
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize,
        ref uint requiredSize, IntPtr deviceInfoData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(
        IntPtr device, uint ioControlCode,
        void* inBuffer, int inBufferSize,
        void* outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
