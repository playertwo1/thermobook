using System.Globalization;
using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Telemetria de rede coletada em segundo plano via IP Helper API (<c>GetIfTable2</c>), sem privilégios de administrador.</summary>
internal sealed record NetworkTelemetry(
    bool IsAvailable,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    string? AdapterName = null)
{
    public static readonly NetworkTelemetry Unavailable = new(false, double.NaN, double.NaN, null);
}

/// <summary>Amostra bruta de uma interface de rede retornada por <c>MIB_IF_ROW2</c>.</summary>
internal readonly record struct NetworkInterfaceSample(
    ulong InterfaceLuid,
    string Alias,
    string Description,
    uint Type,
    uint TunnelType,
    byte InterfaceAndOperStatusFlags,
    uint OperStatus,
    ulong InOctets,
    ulong OutOctets);

/// <summary>Isola chamadas nativas da IP Helper API (<c>iphlpapi.dll</c>) para permitir testes determinísticos.</summary>
internal interface INetworkApi
{
    IReadOnlyList<NetworkInterfaceSample> ReadInterfaces();
}

/// <summary>
/// Coleta contadores de 64 bits de download e upload via <c>GetIfTable2</c>/<c>FreeMibTable</c> (<c>iphlpapi.dll</c>),
/// filtrando loopback, túneis e camadas de filtro NDIS por padrão, com cálculo monotônico protegido contra reinícios
/// de contador e lacunas de suspensão/hibernação.
/// </summary>
internal sealed class NetworkSensor
{
    internal const uint IfTypeSoftwareLoopback = 24;
    internal const uint IfTypeTunnel = 131;
    internal const uint TunnelTypeNone = 0;
    internal const uint IfOperStatusUp = 1;

    internal const byte FlagHardwareInterface = 0x01;
    internal const byte FlagFilterInterface = 0x02;
    internal const byte FlagConnectorPresent = 0x04;
    internal const byte FlagNotMediaConnected = 0x10;

    /// <summary>Intervalo máximo entre duas leituras consecutivas antes de reiniciar a linha de base (ex.: suspensão/pausa).</summary>
    internal const long MaxDeltaMs = 10_000;

    private readonly record struct CounterBaseline(ulong InOctets, ulong OutOctets, long TimestampMs);

    private readonly object _gate = new();
    private readonly INetworkApi _api;
    private readonly Func<long> _timestampMs;
    private readonly Dictionary<ulong, CounterBaseline> _baselines = [];
    private readonly HashSet<ulong> _presentLuidsBuffer = [];
    private readonly List<NetworkInterfaceSample> _activeBuffer = [];
    private readonly List<ulong> _staleLuidsBuffer = [];
    private string? _preferredAdapter;

    public NetworkSensor() : this(Win32NetworkApi.Instance, static () => Environment.TickCount64) { }

    internal NetworkSensor(INetworkApi api, Func<long>? timestampMs = null)
    {
        _api = api;
        _timestampMs = timestampMs ?? (static () => Environment.TickCount64);
    }

    /// <summary>Adaptador selecionado pelo usuário; <c>null</c> agrega todos os adaptadores físicos ativos.</summary>
    public string? PreferredAdapter
    {
        get
        {
            lock (_gate) return _preferredAdapter;
        }
    }

    /// <summary>Define o adaptador preferido (<c>null</c> = Automático) e reinicia a linha de base quando o alvo muda.</summary>
    public void SetPreferredAdapter(string? adapterName)
    {
        string? normalized = NormalizeAdapterName(adapterName);
        lock (_gate)
        {
            if (string.Equals(_preferredAdapter, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _preferredAdapter = normalized;
            _baselines.Clear();
        }
    }

    /// <summary>Lista os nomes amigáveis dos adaptadores físicos elegíveis disponíveis no sistema.</summary>
    public IReadOnlyList<string> ListAdapters()
    {
        var interfaces = ReadInterfacesSafe();
        if (interfaces.Count == 0) return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        for (int i = 0; i < interfaces.Count; i++)
        {
            var iface = interfaces[i];
            if (!IsEligiblePhysicalAdapter(iface)) continue;
            string name = ResolveDisplayName(iface);
            if (name.Length > 0 && seen.Add(name))
                names.Add(name);
        }

        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names;
    }

    /// <summary>Coleta uma leitura de velocidade de rede em bytes/s. Nunca lança exceções nativas.</summary>
    public NetworkTelemetry Read()
    {
        var interfaces = ReadInterfacesSafe(); // fora do lock: a interface não espera a API ao trocar de adaptador
        lock (_gate)
        {
            if (interfaces.Count == 0)
            {
                _baselines.Clear();
                return NetworkTelemetry.Unavailable;
            }

            long nowMs = _timestampMs();
            string? preferred = _preferredAdapter;

            _presentLuidsBuffer.Clear();
            _activeBuffer.Clear();
            try
            {
                for (int i = 0; i < interfaces.Count; i++)
                {
                    var iface = interfaces[i];
                    if (!IsEligiblePhysicalAdapter(iface)) continue;
                    if (preferred is not null && !MatchesPreferredAdapter(iface, preferred)) continue;

                    _presentLuidsBuffer.Add(iface.InterfaceLuid);

                    if (!IsOperational(iface)) continue;
                    _activeBuffer.Add(iface);
                }

                PruneBaselines(_presentLuidsBuffer);

                if (_activeBuffer.Count == 0)
                    return NetworkTelemetry.Unavailable;

                double totalDownload = 0;
                double totalUpload = 0;
                string? busiestName = null;
                double busiestRate = -1;

                for (int i = 0; i < _activeBuffer.Count; i++)
                {
                    var iface = _activeBuffer[i];
                    double downRate = 0;
                    double upRate = 0;

                    if (_baselines.TryGetValue(iface.InterfaceLuid, out var prev))
                    {
                        long dtMs = nowMs - prev.TimestampMs;
                        if (dtMs is > 0 and <= MaxDeltaMs)
                        {
                            ulong deltaIn = iface.InOctets >= prev.InOctets ? iface.InOctets - prev.InOctets : 0;
                            ulong deltaOut = iface.OutOctets >= prev.OutOctets ? iface.OutOctets - prev.OutOctets : 0;
                            double seconds = dtMs / 1000.0;
                            downRate = deltaIn / seconds;
                            upRate = deltaOut / seconds;
                        }
                    }

                    _baselines[iface.InterfaceLuid] = new CounterBaseline(iface.InOctets, iface.OutOctets, nowMs);

                    totalDownload += downRate;
                    totalUpload += upRate;

                    double ifaceTotal = downRate + upRate;
                    if (ifaceTotal > busiestRate)
                    {
                        busiestRate = ifaceTotal;
                        busiestName = ResolveDisplayName(iface);
                    }
                }

                string? adapterLabel = BuildAdapterLabel(_activeBuffer, preferred, busiestName, busiestRate);
                return new NetworkTelemetry(
                    IsAvailable: true,
                    DownloadBytesPerSec: totalDownload,
                    UploadBytesPerSec: totalUpload,
                    AdapterName: adapterLabel);
            }
            finally
            {
                _activeBuffer.Clear();
                _presentLuidsBuffer.Clear();
            }
        }
    }

    internal static bool IsEligiblePhysicalAdapter(uint type, uint tunnelType, byte interfaceAndOperStatusFlags)
    {
        if (type is IfTypeSoftwareLoopback or IfTypeTunnel)
            return false;
        if (tunnelType != TunnelTypeNone)
            return false;
        if ((interfaceAndOperStatusFlags & FlagHardwareInterface) == 0)
            return false;
        if ((interfaceAndOperStatusFlags & FlagFilterInterface) != 0)
            return false;
        return true;
    }

    internal static bool IsEligiblePhysicalAdapter(NetworkInterfaceSample iface) =>
        IsEligiblePhysicalAdapter(iface.Type, iface.TunnelType, iface.InterfaceAndOperStatusFlags);

    internal static bool IsOperational(NetworkInterfaceSample iface) =>
        iface.OperStatus == IfOperStatusUp && (iface.InterfaceAndOperStatusFlags & FlagNotMediaConnected) == 0;

    internal static string? NormalizeAdapterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();
        return string.Equals(trimmed, NetworkFormatter.AutomaticAdapterLabel, StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    private static bool MatchesPreferredAdapter(NetworkInterfaceSample iface, string preferred) =>
        string.Equals(iface.Alias.Trim(), preferred, StringComparison.OrdinalIgnoreCase)
        || string.Equals(iface.Description.Trim(), preferred, StringComparison.OrdinalIgnoreCase);

    private static string ResolveDisplayName(NetworkInterfaceSample iface)
    {
        if (!string.IsNullOrWhiteSpace(iface.Alias)) return iface.Alias.Trim();
        if (!string.IsNullOrWhiteSpace(iface.Description)) return iface.Description.Trim();
        return string.Empty;
    }

    private static string? BuildAdapterLabel(
        List<NetworkInterfaceSample> active,
        string? preferred,
        string? busiestName,
        double busiestRate)
    {
        if (active.Count == 0) return null;
        if (active.Count == 1)
        {
            string name = ResolveDisplayName(active[0]);
            return name.Length > 0 ? name : preferred;
        }

        if (busiestRate > 0 && !string.IsNullOrWhiteSpace(busiestName))
            return $"{busiestName} (+{active.Count - 1})";

        string first = ResolveDisplayName(active[0]);
        if (active.Count == 2)
        {
            string second = ResolveDisplayName(active[1]);
            if (first.Length > 0 && second.Length > 0)
                return $"{first} + {second}";
        }

        return first.Length > 0 ? $"{first} (+{active.Count - 1})" : $"{active.Count} adaptadores";
    }

    private void PruneBaselines(HashSet<ulong> presentLuids)
    {
        if (_baselines.Count == 0) return;
        if (presentLuids.Count == 0)
        {
            _baselines.Clear();
            return;
        }

        _staleLuidsBuffer.Clear();
        foreach (var luid in _baselines.Keys)
        {
            if (!presentLuids.Contains(luid))
                _staleLuidsBuffer.Add(luid);
        }

        for (int i = 0; i < _staleLuidsBuffer.Count; i++)
            _baselines.Remove(_staleLuidsBuffer[i]);
        _staleLuidsBuffer.Clear();
    }

    private IReadOnlyList<NetworkInterfaceSample> ReadInterfacesSafe()
    {
        try
        {
            return _api.ReadInterfaces();
        }
        catch
        {
            return [];
        }
    }
}

/// <summary>Formatação em português do Brasil (pt-BR) para velocidades de rede na pílula, flyout e aba Monitor.</summary>
internal static class NetworkFormatter
{
    public const string AutomaticAdapterLabel = "Automático";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const double BytesPerKb = 1024.0;
    private const double BytesPerMb = 1024.0 * 1024.0;
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;

    /// <summary>Formata taxa de transferência em KB/s, MB/s ou GB/s com separador decimal pt-BR.</summary>
    public static string FormatRate(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0) return "–";
        if (bytesPerSec >= BytesPerGb)
            return string.Format(PtBr, "{0:0.0} GB/s", bytesPerSec / BytesPerGb);
        if (bytesPerSec >= BytesPerMb)
            return string.Format(PtBr, "{0:0.0} MB/s", bytesPerSec / BytesPerMb);
        return string.Format(PtBr, "{0:0} KB/s", bytesPerSec / BytesPerKb);
    }

    /// <summary>Formata rótulo curto do eixo Y para gráficos autoescalados de rede (ex.: 0 KB/s, 500 KB/s, 1 MB/s).</summary>
    public static string FormatAxisRate(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0) return "0 KB/s";
        if (bytesPerSec >= BytesPerGb)
            return string.Format(PtBr, "{0:0.#} GB/s", bytesPerSec / BytesPerGb);
        if (bytesPerSec >= BytesPerMb)
            return string.Format(PtBr, "{0:0.#} MB/s", bytesPerSec / BytesPerMb);
        return string.Format(PtBr, "{0:0} KB/s", bytesPerSec / BytesPerKb);
    }

    /// <summary>Formata taxa ultracompacta para a pílula de 40 px (ex.: 0K, 850K, 1,2M, 12M, 1,2G).</summary>
    public static string FormatCompactPillRate(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0) return "–";
        if (bytesPerSec >= BytesPerGb)
        {
            double gb = bytesPerSec / BytesPerGb;
            return gb >= 10 ? string.Format(PtBr, "{0:0}G", gb) : string.Format(PtBr, "{0:0.0}G", gb);
        }
        if (bytesPerSec >= BytesPerMb)
        {
            double mb = bytesPerSec / BytesPerMb;
            return mb >= 10 ? string.Format(PtBr, "{0:0}M", mb) : string.Format(PtBr, "{0:0.0}M", mb);
        }
        double kb = bytesPerSec / BytesPerKb;
        if (kb >= 999.5)
            return string.Format(PtBr, "{0:0.0}M", bytesPerSec / BytesPerMb);
        return string.Format(PtBr, "{0:0}K", kb);
    }

    /// <summary>Formata a linha de rede para o flyout (ex.: <c>Rede: ↓ 12,4 MB/s · ↑ 1,2 MB/s · Wi-Fi</c>).</summary>
    public static string FormatFlyoutLine(NetworkTelemetry? network)
    {
        if (network is not { IsAvailable: true } net
            || !double.IsFinite(net.DownloadBytesPerSec)
            || !double.IsFinite(net.UploadBytesPerSec))
        {
            return "Rede: indisponível";
        }

        string down = FormatRate(net.DownloadBytesPerSec);
        string up = FormatRate(net.UploadBytesPerSec);
        return string.IsNullOrWhiteSpace(net.AdapterName)
            ? $"Rede: ↓ {down} · ↑ {up}"
            : $"Rede: ↓ {down} · ↑ {up} · {net.AdapterName}";
    }

    /// <summary>Formata a linha de detalhe do cartão Rede no Monitor.</summary>
    public static string FormatMonitorDetail(NetworkTelemetry? network)
    {
        if (network is not { IsAvailable: true } net
            || !double.IsFinite(net.DownloadBytesPerSec)
            || !double.IsFinite(net.UploadBytesPerSec))
        {
            return "Rede indisponível";
        }

        string down = FormatRate(net.DownloadBytesPerSec);
        string up = FormatRate(net.UploadBytesPerSec);
        return string.IsNullOrWhiteSpace(net.AdapterName)
            ? $"↓ {down} · ↑ {up}"
            : $"↓ {down} · ↑ {up} · {net.AdapterName}";
    }

    /// <summary>Formata o texto completo lido por leitores de tela para o indicador de rede na pílula.</summary>
    public static string FormatAccessiblePillText(NetworkTelemetry? network)
    {
        if (network is not { IsAvailable: true } net
            || !double.IsFinite(net.DownloadBytesPerSec)
            || !double.IsFinite(net.UploadBytesPerSec))
        {
            return "Rede: indisponível";
        }

        string down = FormatRate(net.DownloadBytesPerSec);
        string up = FormatRate(net.UploadBytesPerSec);
        return string.IsNullOrWhiteSpace(net.AdapterName)
            ? $"Rede: download {down}, upload {up}"
            : $"Rede: download {down}, upload {up}, {net.AdapterName}";
    }
}

/// <summary>Implementação Win32 sem privilégios elevados usando <c>GetIfTable2</c> e <c>FreeMibTable</c> em <c>iphlpapi.dll</c>.</summary>
internal sealed partial class Win32NetworkApi : INetworkApi
{
    public static readonly Win32NetworkApi Instance = new();

    private const int IfMaxStringSize = 256;
    private const int IfMaxPhysAddressLength = 32;
    private const uint InitialAdapterCapacity = 8;
    private const uint NoError = 0;

    private Win32NetworkApi() { }

    public unsafe IReadOnlyList<NetworkInterfaceSample> ReadInterfaces()
    {
        uint status = GetIfTable2(out IntPtr tablePtr);
        if (status != NoError || tablePtr == IntPtr.Zero)
            return [];

        try
        {
            uint count = (uint)Marshal.ReadInt32(tablePtr);
            if (count == 0) return [];

            // Em MIB_IF_TABLE2: NumEntries (ULONG, 4 bytes) + 4 bytes de padding para alinhar MIB_IF_ROW2 em 8 bytes.
            int rowSize = sizeof(MibIfRow2);
            byte* rowsBase = (byte*)tablePtr + 8;
            var list = new List<NetworkInterfaceSample>((int)Math.Min(count, InitialAdapterCapacity));

            for (uint i = 0; i < count; i++)
            {
                MibIfRow2* row = (MibIfRow2*)(rowsBase + (long)i * rowSize);
                if (!NetworkSensor.IsEligiblePhysicalAdapter(row->Type, row->TunnelType, row->InterfaceAndOperStatusFlags))
                    continue;

                string alias = ReadFixedUtf16(row->Alias, IfMaxStringSize + 1);
                string description = ReadFixedUtf16(row->Description, IfMaxStringSize + 1);
                list.Add(new NetworkInterfaceSample(
                    InterfaceLuid: row->InterfaceLuid,
                    Alias: alias,
                    Description: description,
                    Type: row->Type,
                    TunnelType: row->TunnelType,
                    InterfaceAndOperStatusFlags: row->InterfaceAndOperStatusFlags,
                    OperStatus: row->OperStatus,
                    InOctets: row->InOctets,
                    OutOctets: row->OutOctets));
            }

            return list;
        }
        finally
        {
            FreeMibTable(tablePtr);
        }
    }

    private static unsafe string ReadFixedUtf16(char* buffer, int maxChars)
    {
        int len = 0;
        while (len < maxChars && buffer[len] != '\0')
            len++;
        return len == 0 ? string.Empty : new string(buffer, 0, len);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        public fixed char Alias[IfMaxStringSize + 1];
        public fixed char Description[IfMaxStringSize + 1];
        public uint PhysicalAddressLength;
        public fixed byte PhysicalAddress[IfMaxPhysAddressLength];
        public fixed byte PermanentPhysicalAddress[IfMaxPhysAddressLength];
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out IntPtr table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(IntPtr memory);
}
