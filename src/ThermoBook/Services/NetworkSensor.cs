using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Telemetria de rede coletada em segundo plano via IP Helper API (GetIfTable2), sem administrador.</summary>
internal sealed record NetworkTelemetry(
    bool Available,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    string? AdapterName,
    IReadOnlyList<string>? AvailableAdapters = null)
{
    public double TotalBytesPerSec =>
        (double.IsFinite(DownloadBytesPerSec) ? Math.Max(0, DownloadBytesPerSec) : 0)
        + (double.IsFinite(UploadBytesPerSec) ? Math.Max(0, UploadBytesPerSec) : 0);

    public static NetworkTelemetry Unavailable(IReadOnlyList<string>? adapters = null) =>
        new(Available: false, DownloadBytesPerSec: double.NaN, UploadBytesPerSec: double.NaN, AdapterName: null, AvailableAdapters: adapters);
}

/// <summary>Amostra bruta de uma interface retornada por <c>GetIfTable2</c>.</summary>
internal readonly record struct NetworkInterfaceSample(
    string Name,
    string Description,
    uint IfType,
    bool IsOperational,
    bool IsHardwareInterface,
    bool IsFilterInterface,
    ulong InOctets,
    ulong OutOctets);

/// <summary>Isola chamadas nativas Win32 do IP Helper API (<c>iphlpapi.dll</c>) para permitir testes determinísticos.</summary>
internal interface INetworkApi
{
    IReadOnlyList<NetworkInterfaceSample> ReadInterfaces();
}

/// <summary>
/// Calcula taxas de download e upload em bytes/s usando contadores de 64 bits do Windows IP Helper API (<c>GetIfTable2</c>),
/// filtrando loopback, túneis e filtros virtuais por padrão, com proteção contra reset de contador e suspensão.
/// </summary>
internal sealed class NetworkSensor
{
    internal const uint IfTypeSoftwareLoopback = 24;
    internal const uint IfTypeTunnel = 131;
    internal static readonly TimeSpan DefaultMaxGap = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly INetworkApi _api;
    private readonly Func<double> _monotonicSeconds;
    private readonly TimeSpan _maxGap;

    private string? _selectedAdapter;
    private string? _baselineKey;
    private ulong _prevInOctets;
    private ulong _prevOutOctets;
    private double _prevTimestampSec;
    private bool _hasBaseline;

    public NetworkSensor() : this(Win32NetworkApi.Instance, () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, DefaultMaxGap) { }

    internal NetworkSensor(INetworkApi api, Func<double>? monotonicSeconds = null, TimeSpan? maxGap = null)
    {
        _api = api;
        _monotonicSeconds = monotonicSeconds ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        _maxGap = maxGap ?? DefaultMaxGap;
    }

    /// <summary>Nome do adaptador fixado pelo usuário, ou null/vazio para agregação automática dos adaptadores físicos ativos.</summary>
    public string? SelectedAdapter
    {
        get { lock (_gate) return _selectedAdapter; }
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            lock (_gate)
            {
                if (string.Equals(_selectedAdapter, normalized, StringComparison.OrdinalIgnoreCase))
                    return;
                _selectedAdapter = normalized;
                ResetBaselineUnlocked();
            }
        }
    }

    /// <summary>Indica se a interface deve ser considerada no modo automático (física, ativa, não loopback, não túnel, não filtro).</summary>
    internal static bool IsEligiblePhysicalAdapter(NetworkInterfaceSample iface) =>
        iface.IsOperational
        && iface.IsHardwareInterface
        && !iface.IsFilterInterface
        && iface.IfType != IfTypeSoftwareLoopback
        && iface.IfType != IfTypeTunnel
        && !string.IsNullOrWhiteSpace(iface.Name);

    /// <summary>Coleta uma leitura de rede. Nunca lança exceções nativas.</summary>
    public NetworkTelemetry Read()
    {
        lock (_gate)
        {
            IReadOnlyList<NetworkInterfaceSample> all;
            try
            {
                all = _api.ReadInterfaces();
            }
            catch
            {
                ResetBaselineUnlocked();
                return NetworkTelemetry.Unavailable();
            }

            var eligible = new List<NetworkInterfaceSample>();
            var adapterNames = new List<string>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < all.Count; i++)
            {
                var iface = all[i];
                if (!IsEligiblePhysicalAdapter(iface)) continue;
                eligible.Add(iface);
                string cleanName = iface.Name.Trim();
                if (seenNames.Add(cleanName))
                    adapterNames.Add(cleanName);
            }
            adapterNames.Sort(StringComparer.CurrentCultureIgnoreCase);

            List<NetworkInterfaceSample> active;
            string adapterLabel;
            string baselineKey;

            if (_selectedAdapter is { } pinned)
            {
                active = [];
                for (int i = 0; i < eligible.Count; i++)
                {
                    if (string.Equals(eligible[i].Name.Trim(), pinned, StringComparison.OrdinalIgnoreCase))
                        active.Add(eligible[i]);
                }
                if (active.Count > 0)
                {
                    adapterLabel = active[0].Name.Trim();
                    baselineKey = $"pinned:{adapterLabel.ToUpperInvariant()}";
                }
                else if (eligible.Count > 0)
                {
                    active = eligible;
                    adapterLabel = adapterNames.Count == 1 ? adapterNames[0] : $"{adapterNames.Count} adaptadores";
                    baselineKey = "auto:" + string.Join("|", adapterNames.Select(n => n.ToUpperInvariant()));
                }
                else
                {
                    ResetBaselineUnlocked();
                    return NetworkTelemetry.Unavailable(adapterNames);
                }
            }
            else
            {
                if (eligible.Count == 0)
                {
                    ResetBaselineUnlocked();
                    return NetworkTelemetry.Unavailable(adapterNames);
                }
                active = eligible;
                adapterLabel = adapterNames.Count == 1 ? adapterNames[0] : $"{adapterNames.Count} adaptadores";
                baselineKey = "auto:" + string.Join("|", adapterNames.Select(n => n.ToUpperInvariant()));
            }

            ulong totalIn = 0;
            ulong totalOut = 0;
            for (int i = 0; i < active.Count; i++)
            {
                totalIn += active[i].InOctets;
                totalOut += active[i].OutOctets;
            }

            double nowSec = _monotonicSeconds();
            if (!_hasBaseline || !string.Equals(_baselineKey, baselineKey, StringComparison.Ordinal))
            {
                SetBaselineUnlocked(baselineKey, totalIn, totalOut, nowSec);
                return new NetworkTelemetry(true, 0, 0, adapterLabel, adapterNames);
            }

            double dt = nowSec - _prevTimestampSec;
            if (!double.IsFinite(dt) || dt <= 0 || dt > _maxGap.TotalSeconds)
            {
                SetBaselineUnlocked(baselineKey, totalIn, totalOut, nowSec);
                return new NetworkTelemetry(true, 0, 0, adapterLabel, adapterNames);
            }

            double downBps = totalIn >= _prevInOctets ? (totalIn - _prevInOctets) / dt : 0;
            double upBps = totalOut >= _prevOutOctets ? (totalOut - _prevOutOctets) / dt : 0;
            SetBaselineUnlocked(baselineKey, totalIn, totalOut, nowSec);

            return new NetworkTelemetry(true, downBps, upBps, adapterLabel, adapterNames);
        }
    }

    private void SetBaselineUnlocked(string key, ulong inOctets, ulong outOctets, double timestampSec)
    {
        _baselineKey = key;
        _prevInOctets = inOctets;
        _prevOutOctets = outOctets;
        _prevTimestampSec = timestampSec;
        _hasBaseline = true;
    }

    private void ResetBaselineUnlocked()
    {
        _baselineKey = null;
        _prevInOctets = 0;
        _prevOutOctets = 0;
        _prevTimestampSec = 0;
        _hasBaseline = false;
    }
}

/// <summary>Formatação em português do Brasil das taxas de rede para pílula, flyout, cartão do Monitor e diagnóstico.</summary>
internal static class NetworkFormatter
{
    public static string FormatRate(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0) return "–";
        if (bytesPerSec >= 1024d * 1024d * 1024d)
            return $"{bytesPerSec / (1024d * 1024d * 1024d):0.0} GB/s";
        if (bytesPerSec >= 1024d * 1024d)
            return $"{bytesPerSec / (1024d * 1024d):0.0} MB/s";
        return $"{bytesPerSec / 1024d:0} KB/s";
    }

    /// <summary>Formata taxa compacta para caber em 40 px lógicos na pílula (ex.: ↓12M, ↑450K, ↓0K).</summary>
    public static string FormatCompactPill(string arrow, double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0) return "–";
        if (bytesPerSec >= 1024d * 1024d * 1024d)
        {
            double gb = bytesPerSec / (1024d * 1024d * 1024d);
            return gb >= 10 ? $"{arrow}{gb:0}G" : $"{arrow}{gb:0.0}G";
        }
        if (bytesPerSec >= 1024d * 1024d)
        {
            double mb = bytesPerSec / (1024d * 1024d);
            return mb >= 10 ? $"{arrow}{mb:0}M" : $"{arrow}{mb:0.0}M";
        }
        double kb = Math.Round(bytesPerSec / 1024d);
        if (kb >= 1000) return $"{arrow}1,0M";
        return $"{arrow}{kb.ToString("0", CultureInfo.CurrentCulture)}K";
    }

    public static string FormatFlyoutLine(NetworkTelemetry? net)
    {
        if (net is not { Available: true })
            return "Rede: indisponível";
        string adapterSuffix = string.IsNullOrWhiteSpace(net.AdapterName) ? "" : $" · {net.AdapterName}";
        return $"Rede: ↓ {FormatRate(net.DownloadBytesPerSec)} · ↑ {FormatRate(net.UploadBytesPerSec)}{adapterSuffix}";
    }

    public static string FormatMonitorValue(NetworkTelemetry? net) =>
        net is { Available: true } ? FormatRate(net.TotalBytesPerSec) : "--";

    public static string FormatMonitorDetail(NetworkTelemetry? net)
    {
        if (net is not { Available: true })
            return "Sem adaptador ativo";
        string adapterSuffix = string.IsNullOrWhiteSpace(net.AdapterName) ? "" : $" · {net.AdapterName}";
        return $"↓ {FormatRate(net.DownloadBytesPerSec)}   ↑ {FormatRate(net.UploadBytesPerSec)}{adapterSuffix}";
    }

    public static string FormatDiagnosticLine(NetworkTelemetry net) =>
        net.Available
            ? $"Rede: download {FormatRate(net.DownloadBytesPerSec)} | upload {FormatRate(net.UploadBytesPerSec)}{(string.IsNullOrWhiteSpace(net.AdapterName) ? "" : $" | {net.AdapterName}")}"
            : "Rede: indisponivel";
}

/// <summary>Implementação Win32 sem privilégios elevados usando IP Helper API (<c>GetIfTable2</c> / <c>FreeMibTable</c>).</summary>
internal sealed partial class Win32NetworkApi : INetworkApi
{
    public static readonly Win32NetworkApi Instance = new();

    private const uint IfOperStatusUp = 1;
    private const byte FlagHardwareInterface = 0x01;
    private const byte FlagFilterInterface = 0x02;

    // Layout oficial de MIB_IF_ROW2 (netioapi.h): 1352 bytes em x64 e x86.
    private const int MibIfTable2EntriesOffset = 8; // uint NumEntries + 4 bytes de alinhamento para ULONG64 InterfaceLuid
    private const int MibIfRow2Size = 1352;
    private const int OffsetAlias = 28; // wchar_t[257]
    private const int OffsetDescription = 542; // wchar_t[257]
    private const int OffsetType = 1128; // uint
    private const int OffsetFlags = 1152; // byte (bitfield)
    private const int OffsetOperStatus = 1156; // uint
    private const int OffsetInOctets = 1208; // ulong
    private const int OffsetOutOctets = 1280; // ulong
    private const int MaxStringChars = 257;

    private Win32NetworkApi() { }

    public unsafe IReadOnlyList<NetworkInterfaceSample> ReadInterfaces()
    {
        if (GetIfTable2(out IntPtr tablePtr) != 0 || tablePtr == IntPtr.Zero)
            return [];

        try
        {
            uint count = *(uint*)tablePtr;
            if (count == 0) return [];

            var result = new List<NetworkInterfaceSample>((int)Math.Min(count, 256));
            byte* rowBase = (byte*)tablePtr + MibIfTable2EntriesOffset;

            for (uint i = 0; i < count; i++)
            {
                byte* row = rowBase + (nuint)i * MibIfRow2Size;
                string alias = ReadFixedUnicodeString((char*)(row + OffsetAlias), MaxStringChars);
                string desc = ReadFixedUnicodeString((char*)(row + OffsetDescription), MaxStringChars);
                uint ifType = *(uint*)(row + OffsetType);
                byte flags = *(row + OffsetFlags);
                uint operStatus = *(uint*)(row + OffsetOperStatus);
                ulong inOctets = *(ulong*)(row + OffsetInOctets);
                ulong outOctets = *(ulong*)(row + OffsetOutOctets);

                string name = !string.IsNullOrWhiteSpace(alias) ? alias : desc;
                result.Add(new NetworkInterfaceSample(
                    Name: name,
                    Description: desc,
                    IfType: ifType,
                    IsOperational: operStatus == IfOperStatusUp,
                    IsHardwareInterface: (flags & FlagHardwareInterface) != 0,
                    IsFilterInterface: (flags & FlagFilterInterface) != 0,
                    InOctets: inOctets,
                    OutOctets: outOctets));
            }

            return result;
        }
        finally
        {
            FreeMibTable(tablePtr);
        }
    }

    private static unsafe string ReadFixedUnicodeString(char* ptr, int maxChars)
    {
        int len = 0;
        while (len < maxChars && ptr[len] != '\0') len++;
        return len == 0 ? string.Empty : new string(ptr, 0, len);
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out IntPtr table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(IntPtr memory);
}
