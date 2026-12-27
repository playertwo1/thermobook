using System.Management;
using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Informações de brilho do painel interno lidas via WMI (<c>WmiMonitorBrightness</c>).</summary>
internal readonly record struct BrightnessInfo(int CurrentPercent, IReadOnlyList<int> SupportedLevels)
{
    /// <summary>Indica se o monitor expõe ao menos um nível de brilho suportado via WMI.</summary>
    public bool IsSupported => SupportedLevels.Count > 0;
}

/// <summary>Resultado de uma tentativa de ajuste de brilho do painel interno via WMI.</summary>
internal readonly record struct BrightnessChangeResult(
    bool Succeeded,
    bool Changed,
    int AppliedPercent,
    bool Supported = true,
    string? Error = null,
    BrightnessInfo? Info = null);

/// <summary>Informações de taxa de atualização suportadas no monitor principal para a resolução atual.</summary>
internal readonly record struct RefreshRateInfo(
    int CurrentHz,
    int LowHz,
    int HighHz,
    IReadOnlyList<int> SupportedRates,
    string? TopologyKey = null)
{
    /// <summary>Indica se o monitor suporta ao menos duas taxas distintas (baixa e alta) na resolução atual.</summary>
    public bool CanToggle => HighHz > LowHz;

    /// <summary>Próxima taxa ao alternar manualmente: sobe para a máxima se estiver na baixa (ou abaixo), senão cai para a baixa.</summary>
    public int ToggleTarget => CurrentHz <= LowHz ? HighHz : LowHz;
}

/// <summary>Resultado de uma tentativa de troca de taxa de atualização.</summary>
internal readonly record struct RefreshRateChangeResult(bool Succeeded, bool Changed, int AppliedHz, string? Error = null);

/// <summary>Tecnologia de saída de vídeo reportada por <c>QueryDisplayConfig</c> (<c>DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY</c>).</summary>
internal enum DisplayOutputTechnology : uint
{
    Other = 0xFFFFFFFF,
    Hd15 = 0,
    SVideo = 1,
    CompositeVideo = 2,
    ComponentVideo = 3,
    Dvi = 4,
    Hdmi = 5,
    Lvds = 6,
    DJpn = 8,
    Sdi = 9,
    DisplayPortExternal = 10,
    DisplayPortEmbedded = 11,
    UdiExternal = 12,
    UdiEmbedded = 13,
    SdtvDongle = 14,
    Miracast = 15,
    IndirectWired = 16,
    IndirectVirtual = 17,
    Internal = 0x80000000,
}

/// <summary>Resumo de um alvo de vídeo retornado por <c>QueryDisplayConfig</c> para classificação de monitor externo.</summary>
internal readonly record struct DisplayTargetInfo(
    bool IsActive,
    bool TargetAvailable,
    DisplayOutputTechnology OutputTechnology,
    string? FriendlyName = null);

/// <summary>Controle da tela: desligar o monitor, detectar monitor externo e ler/alternar a taxa de atualização do monitor principal.</summary>
internal static partial class DisplayService
{
    internal const int DelayMs = 500; // o soltar do clique/tecla não pode religar a tela na hora
    internal const int PreferredLowHz = 60;
    internal const int MinBrightnessPercent = 0;
    internal const int MaxBrightnessPercent = 100;
    internal const int DefaultBatteryBrightnessPercent = 40;
    internal const int DefaultAcBrightnessPercent = 80;
    private const string WmiNamespace = @"root\wmi";
    private const string BrightnessQuery = "SELECT CurrentBrightness, Level FROM WmiMonitorBrightness";
    private const string BrightnessMethodsQuery = "SELECT * FROM WmiMonitorBrightnessMethods";
    private const uint BrightnessTimeoutSeconds = 1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int ERROR_SUCCESS = 0;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);
    private const uint WM_SYSCOMMAND = 0x0112;
    private static readonly IntPtr SC_MONITORPOWER = new(0xF170), MonitorOff = new(2);

    private const uint ENUM_CURRENT_SETTINGS = unchecked((uint)-1);
    private const uint DM_DISPLAYORIENTATION = 0x00000080;
    private const uint DM_BITSPERPEL = 0x00040000;
    private const uint DM_PELSWIDTH = 0x00080000;
    private const uint DM_PELSHEIGHT = 0x00100000;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint CDS_TEST = 0x00000002;
    private const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;
    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
    internal const int DISP_CHANGE_SUCCESSFUL = 0;
    internal const int DISP_CHANGE_RESTART = 1;
    internal const int DISP_CHANGE_FAILED = -1;
    internal const int DISP_CHANGE_BADMODE = -2;
    internal const int DISP_CHANGE_NOTUPDATED = -3;
    internal const int DISP_CHANGE_BADFLAGS = -4;
    internal const int DISP_CHANGE_BADPARAM = -5;
    internal const int DISP_CHANGE_BADDUALVIEW = -6;

    /// <summary>Não bloqueia a interface: espera o atraso numa tarefa e posta a mensagem.</summary>
    public static void TurnOff() => Task.Run(async () =>
    {
        await Task.Delay(DelayMs);
        // PostMessage e não SendMessage: SendMessage trava esperando janela que não responde.
        PostMessage(HwndBroadcast, WM_SYSCOMMAND, SC_MONITORPOWER, MonitorOff);
    });

    /// <summary>Calcula as taxas baixa (60 Hz ou a menor >= 60 Hz) e alta (máxima) a partir das taxas suportadas.</summary>
    public static RefreshRateInfo? SelectRates(int currentHz, IEnumerable<int> supportedRates)
    {
        SortedSet<int> unique = [];
        foreach (int rate in supportedRates)
        {
            if (rate > 1) unique.Add(rate);
        }
        if (currentHz > 1) unique.Add(currentHz);
        if (unique.Count == 0) return null;

        int[] sorted = [.. unique];
        int effectiveCurrent = currentHz > 1 ? currentHz : sorted[0];
        int lowHz = sorted[0];
        if (unique.Contains(PreferredLowHz))
        {
            lowHz = PreferredLowHz;
        }
        else
        {
            foreach (int rate in sorted)
            {
                if (rate >= PreferredLowHz)
                {
                    lowHz = rate;
                    break;
                }
            }
        }
        int highHz = sorted[^1];
        return new RefreshRateInfo(effectiveCurrent, lowHz, highHz, sorted);
    }

    /// <summary>
    /// Monta a chave de topologia do monitor principal (identidade do dispositivo, resolução ativa e taxas suportadas).
    /// Não inclui a taxa atual para que trocas manuais no mesmo monitor não pareçam troca de topologia.
    /// </summary>
    internal static string BuildTopologyKey(string? deviceIdentity, int width, int height, IEnumerable<int> supportedRates)
    {
        SortedSet<int> unique = [];
        foreach (int rate in supportedRates)
        {
            if (rate > 1) unique.Add(rate);
        }
        string device = string.IsNullOrWhiteSpace(deviceIdentity) ? "primary" : deviceIdentity.Trim();
        return $"{device}|{width}x{height}|{string.Join(',', unique)}";
    }

    /// <summary>Combina o nome do adaptador primário e o identificador do monitor ativo em uma identidade estável.</summary>
    internal static string FormatPrimaryDeviceIdentity(string? adapterName, string? monitorId)
    {
        string adapter = adapterName?.Trim() ?? "";
        string monitor = monitorId?.Trim() ?? "";
        if (adapter.Length > 0 && monitor.Length > 0) return $"{adapter}|{monitor}";
        if (monitor.Length > 0) return monitor;
        if (adapter.Length > 0) return adapter;
        return "primary";
    }

    /// <summary>Lê o modo atual e enumera todas as taxas suportadas na mesma resolução e profundidade de cor do monitor principal.</summary>
    public static RefreshRateInfo? QueryPrimary()
    {
        var current = CreateDevMode();
        if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref current) || current.dmDisplayFrequency <= 1)
            return null;

        List<int> rates = [(int)current.dmDisplayFrequency];
        bool matchOrientation = (current.dmFields & DM_DISPLAYORIENTATION) != 0;
        for (uint modeNum = 0; ; modeNum++)
        {
            var mode = CreateDevMode();
            if (!EnumDisplaySettingsW(null, modeNum, ref mode))
                break;

            if (mode.dmPelsWidth != current.dmPelsWidth
                || mode.dmPelsHeight != current.dmPelsHeight
                || mode.dmBitsPerPel != current.dmBitsPerPel)
                continue;

            if (matchOrientation
                && (mode.dmFields & DM_DISPLAYORIENTATION) != 0
                && mode.dmDisplayOrientation != current.dmDisplayOrientation)
                continue;

            if (mode.dmDisplayFrequency > 1)
                rates.Add((int)mode.dmDisplayFrequency);
        }

        if (SelectRates((int)current.dmDisplayFrequency, rates) is not { } selected)
            return null;

        string deviceIdentity = QueryPrimaryDeviceIdentity();
        string topologyKey = BuildTopologyKey(
            deviceIdentity,
            (int)current.dmPelsWidth,
            (int)current.dmPelsHeight,
            selected.SupportedRates);
        return selected with { TopologyKey = topologyKey };
    }

    private static unsafe string QueryPrimaryDeviceIdentity()
    {
        string? adapterName = null;
        for (uint i = 0; ; i++)
        {
            var adapter = CreateDisplayDevice();
            if (!EnumDisplayDevicesW(null, i, ref adapter, 0))
                break;
            if ((adapter.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) == 0)
                continue;
            adapterName = ReadFixedString(adapter.DeviceName, 32);
            break;
        }

        string? monitorId = null;
        if (!string.IsNullOrWhiteSpace(adapterName))
        {
            string? fallbackMonitor = null;
            for (uint i = 0; ; i++)
            {
                var monitor = CreateDisplayDevice();
                if (!EnumDisplayDevicesW(adapterName, i, ref monitor, 0))
                    break;
                string id = ReadFixedString(monitor.DeviceID, 128);
                if (id.Length == 0) id = ReadFixedString(monitor.DeviceName, 32);
                if (id.Length == 0) continue;

                if ((monitor.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0)
                {
                    monitorId = id;
                    break;
                }
                fallbackMonitor ??= id;
            }
            monitorId ??= fallbackMonitor;
        }

        if (string.IsNullOrWhiteSpace(adapterName))
            adapterName = Screen.PrimaryScreen?.DeviceName;

        return FormatPrimaryDeviceIdentity(adapterName, monitorId);
    }

    private static unsafe string ReadFixedString(ushort* buffer, int maxLength)
    {
        int length = 0;
        while (length < maxLength && buffer[length] != 0)
            length++;
        return length == 0 ? "" : new string((char*)buffer, 0, length).Trim();
    }

    /// <summary>Altera a taxa de atualização do monitor principal preservando resolução, orientação e profundidade de cor.</summary>
    public static RefreshRateChangeResult SetRefreshRate(int targetHz)
    {
        if (targetHz <= 1)
            return new RefreshRateChangeResult(false, false, 0, "Taxa de atualização inválida.");

        var current = CreateDevMode();
        if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref current) || current.dmDisplayFrequency <= 1)
            return new RefreshRateChangeResult(false, false, 0, "Não consegui ler o modo atual do monitor.");

        var next = current;
        next.dmDisplayFrequency = (uint)targetHz;
        next.dmFields = DM_DISPLAYFREQUENCY
            | DM_PELSWIDTH
            | DM_PELSHEIGHT
            | DM_BITSPERPEL
            | (current.dmFields & DM_DISPLAYORIENTATION);

        return ApplyRefreshRateCore(
            targetHz,
            readCurrentHz: () => (int)current.dmDisplayFrequency,
            testMode: _ => ChangeDisplaySettingsW(ref next, CDS_TEST),
            applyMode: _ => ChangeDisplaySettingsW(ref next, 0));
    }

    /// <summary>Lógica pura de troca de taxa: evita troca redundante, valida com CDS_TEST e só aplica se o teste passar.</summary>
    internal static RefreshRateChangeResult ApplyRefreshRateCore(
        int targetHz,
        Func<int?> readCurrentHz,
        Func<int, int> testMode,
        Func<int, int> applyMode)
    {
        if (targetHz <= 1)
            return new RefreshRateChangeResult(false, false, 0, "Taxa de atualização inválida.");

        int? currentHz = readCurrentHz();
        if (currentHz is not { } current || current <= 1)
            return new RefreshRateChangeResult(false, false, 0, "Não consegui ler a taxa de atualização atual do monitor.");

        if (current == targetHz)
            return new RefreshRateChangeResult(true, false, current);

        int testResult = testMode(targetHz);
        if (testResult != DISP_CHANGE_SUCCESSFUL)
            return new RefreshRateChangeResult(false, false, current,
                $"Não consegui validar {targetHz} Hz no monitor ({FormatChangeError(testResult)}).");

        int applyResult = applyMode(targetHz);
        if (applyResult != DISP_CHANGE_SUCCESSFUL)
            return new RefreshRateChangeResult(false, false, current,
                $"Não consegui mudar o monitor para {targetHz} Hz ({FormatChangeError(applyResult)}).");

        return new RefreshRateChangeResult(true, true, targetHz);
    }

    internal static string FormatChangeError(int code) => code switch
    {
        DISP_CHANGE_RESTART => "exige reinicialização",
        DISP_CHANGE_BADMODE => "modo não suportado",
        DISP_CHANGE_NOTUPDATED => "configuração não gravada",
        DISP_CHANGE_BADFLAGS => "parâmetro de sinalização inválido",
        DISP_CHANGE_BADPARAM => "parâmetro inválido",
        DISP_CHANGE_BADDUALVIEW => "incompatível com DualView",
        DISP_CHANGE_FAILED => "o driver de vídeo recusou a mudança",
        _ => $"código {code}",
    };

    /// <summary>Limita o brilho alvo ao intervalo válido de 0% a 100%.</summary>
    public static int ClampBrightness(int percent) => Math.Clamp(percent, MinBrightnessPercent, MaxBrightnessPercent);

    /// <summary>Formata a nota de status do brilho automático em português do Brasil.</summary>
    internal static string FormatBrightnessStatus(BrightnessInfo? info, int batteryPercent, int acPercent, bool probed = true)
    {
        int bat = ClampBrightness(batteryPercent);
        int ac = ClampBrightness(acPercent);
        if (!probed)
            return $"Ajusta o brilho do painel interno via WMI ({bat}% na bateria e {ac}% na tomada). Mudanças manuais valem até a próxima troca de energia.";
        if (info is not { IsSupported: true } brightness)
            return "Este monitor não expõe controle de brilho via WMI (disponível apenas para o painel interno de notebooks). Nenhuma alteração será feita.";
        return $"Painel interno atual: {brightness.CurrentPercent}% (aplica {bat}% na bateria e {ac}% na tomada). Mudanças manuais valem até a próxima troca de energia.";
    }

    /// <summary>Seleciona o nível suportado pelo painel interno mais próximo do percentual desejado.</summary>
    internal static int ResolveSupportedLevel(int targetPercent, IReadOnlyList<int> supportedLevels)
    {
        int clamped = ClampBrightness(targetPercent);
        if (supportedLevels.Count == 0)
            return clamped;

        int closest = supportedLevels[0];
        int minDistance = Math.Abs(closest - clamped);
        for (int i = 1; i < supportedLevels.Count; i++)
        {
            int level = supportedLevels[i];
            int distance = Math.Abs(level - clamped);
            if (distance < minDistance)
            {
                closest = level;
                minDistance = distance;
            }
        }
        return closest;
    }

    /// <summary>Monta <see cref="BrightnessInfo"/> validado a partir dos valores crus retornados pelo WMI; retorna null se sem níveis suportados.</summary>
    internal static BrightnessInfo? ParseBrightnessInfo(int? currentLevel, IEnumerable<byte>? supportedLevels)
    {
        if (supportedLevels is null)
            return null;

        SortedSet<int> unique = [];
        foreach (byte level in supportedLevels)
        {
            if (level <= MaxBrightnessPercent)
                unique.Add(level);
        }
        if (unique.Count == 0)
            return null;

        int[] sorted = [.. unique];
        int current = currentLevel is { } cur ? ClampBrightness(cur) : sorted[0];
        return new BrightnessInfo(current, sorted);
    }

    /// <summary>Lê o brilho atual e os níveis suportados do painel interno via WMI (<c>root\wmi\WmiMonitorBrightness</c>), sem administrador.</summary>
    public static BrightnessInfo? QueryBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(WmiNamespace, BrightnessQuery);
            using var results = searcher.Get();
            foreach (ManagementBaseObject raw in results)
            {
                using (raw)
                {
                    int? current = raw["CurrentBrightness"] is not null
                        ? Convert.ToInt32(raw["CurrentBrightness"], System.Globalization.CultureInfo.InvariantCulture)
                        : null;
                    byte[]? levels = raw["Level"] as byte[];
                    if (ParseBrightnessInfo(current, levels) is { } info)
                        return info;
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Aplica o brilho alvo (0..100%) ao painel interno via WMI (<c>WmiMonitorBrightnessMethods.WmiSetBrightness</c>), sem administrador.</summary>
    public static BrightnessChangeResult SetBrightness(int targetPercent) =>
        ApplyBrightnessCore(targetPercent, QueryBrightness, InvokeWmiSetBrightness);

    /// <summary>Lógica pura de ajuste de brilho: valida suporte, limita 0..100%, evita escrita redundante e trata falha de WMI.</summary>
    internal static BrightnessChangeResult ApplyBrightnessCore(
        int targetPercent,
        Func<BrightnessInfo?> queryBrightness,
        Func<byte, bool> setWmiBrightness)
    {
        int clamped = ClampBrightness(targetPercent);
        if (queryBrightness() is not { IsSupported: true } brightness)
            return new BrightnessChangeResult(Succeeded: false, Changed: false, AppliedPercent: 0, Supported: false, Info: null);

        int resolved = ResolveSupportedLevel(clamped, brightness.SupportedLevels);
        if (brightness.CurrentPercent == resolved)
            return new BrightnessChangeResult(Succeeded: true, Changed: false, AppliedPercent: resolved, Supported: true, Info: brightness);

        if (!setWmiBrightness((byte)resolved))
            return new BrightnessChangeResult(
                Succeeded: false,
                Changed: false,
                AppliedPercent: brightness.CurrentPercent,
                Supported: true,
                Error: "Não consegui ajustar o brilho do painel interno via WMI.",
                Info: brightness);

        return new BrightnessChangeResult(
            Succeeded: true,
            Changed: true,
            AppliedPercent: resolved,
            Supported: true,
            Info: brightness with { CurrentPercent = resolved });
    }

    private static bool InvokeWmiSetBrightness(byte level)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(WmiNamespace, BrightnessMethodsQuery);
            using var results = searcher.Get();
            bool applied = false;
            foreach (ManagementBaseObject raw in results)
            {
                using (raw)
                {
                    if (raw is not ManagementObject obj)
                        continue;
                    obj.InvokeMethod("WmiSetBrightness", [BrightnessTimeoutSeconds, level]);
                    applied = true;
                }
            }
            return applied;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Indica se a tecnologia de saída corresponde ao painel interno embutido do notebook.</summary>
    internal static bool IsInternalTechnology(DisplayOutputTechnology technology) => technology is
        DisplayOutputTechnology.Internal
        or DisplayOutputTechnology.Lvds
        or DisplayOutputTechnology.DisplayPortEmbedded
        or DisplayOutputTechnology.UdiEmbedded;

    /// <summary>Indica se um alvo de vídeo representa um monitor externo físico ativo e disponível.</summary>
    internal static bool IsExternalTarget(DisplayTargetInfo target) =>
        target.IsActive
        && target.TargetAvailable
        && !IsInternalTechnology(target.OutputTechnology)
        && target.OutputTechnology is not (DisplayOutputTechnology.Other or DisplayOutputTechnology.IndirectVirtual);

    /// <summary>Lógica pura: retorna true somente se houver ao menos um monitor externo ativo na lista de alvos.</summary>
    internal static bool HasExternalDisplay(IEnumerable<DisplayTargetInfo> targets)
    {
        foreach (var target in targets)
        {
            if (IsExternalTarget(target)) return true;
        }
        return false;
    }

    /// <summary>Detecta se há ao menos um monitor externo ativo usando <c>QueryDisplayConfig</c> e <c>DisplayConfigGetDeviceInfo</c> (sem administrador).</summary>
    public static bool HasExternalDisplay() => HasExternalDisplay(QueryActiveDisplayTargets());

    /// <summary>Enumera os alvos de vídeo ativos via <c>QueryDisplayConfig</c> (<c>QDC_ONLY_ACTIVE_PATHS</c>).</summary>
    internal static unsafe List<DisplayTargetInfo> QueryActiveDisplayTargets()
    {
        List<DisplayTargetInfo> result = [];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int sizeErr = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
            if (sizeErr != ERROR_SUCCESS || pathCount == 0)
                return result;

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[Math.Max(1u, modeCount)];
            int queryErr;
            fixed (DisplayConfigPathInfo* pPaths = paths)
            fixed (DisplayConfigModeInfo* pModes = modes)
            {
                queryErr = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, pPaths, ref modeCount, pModes, IntPtr.Zero);
            }

            if (queryErr == ERROR_INSUFFICIENT_BUFFER)
                continue;
            if (queryErr != ERROR_SUCCESS)
                return result;

            int count = (int)Math.Min(pathCount, (uint)paths.Length);
            for (int i = 0; i < count; i++)
            {
                var path = paths[i];
                bool active = (path.Flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
                bool available = path.TargetInfo.TargetAvailable != 0;
                var tech = (DisplayOutputTechnology)path.TargetInfo.OutputTechnology;
                string? friendlyName = null;

                var deviceName = new DisplayConfigTargetDeviceName
                {
                    Header = new DisplayConfigDeviceInfoHeader
                    {
                        Type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        Size = (uint)Marshal.SizeOf<DisplayConfigTargetDeviceName>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };

                if (DisplayConfigGetDeviceInfo(ref deviceName) == ERROR_SUCCESS)
                {
                    tech = (DisplayOutputTechnology)deviceName.OutputTechnology;
                    friendlyName = ReadFixedUtf16(deviceName.MonitorFriendlyDeviceName, 64);
                }

                result.Add(new DisplayTargetInfo(active, available, tech, friendlyName));
            }
            return result;
        }
        return result;
    }

    private static unsafe string? ReadFixedUtf16(ushort* buffer, int maxChars)
    {
        int len = 0;
        while (len < maxChars && buffer[len] != 0) len++;
        return len == 0 ? null : new string((char*)buffer, 0, len);
    }

    private static DevModeW CreateDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };

    private static DisplayDeviceW CreateDisplayDevice() => new() { cb = (uint)Marshal.SizeOf<DisplayDeviceW>() };

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DisplayDeviceW
    {
        public uint cb;
        public fixed ushort DeviceName[32];
        public fixed ushort DeviceString[128];
        public uint StateFlags;
        public fixed ushort DeviceID[128];
        public fixed ushort DeviceKey[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigRational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public DisplayConfigRational RefreshRate;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo SourceInfo;
        public DisplayConfigPathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DisplayConfigModeInfo
    {
        public uint InfoType;
        public uint Id;
        public Luid AdapterId;
        public fixed byte ModeData[48];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigDeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DisplayConfigTargetDeviceName
    {
        public DisplayConfigDeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        public fixed ushort MonitorFriendlyDeviceName[64];
        public fixed ushort MonitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DevModeW
    {
        public fixed ushort dmDeviceName[32];
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        public fixed ushort dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplaySettingsW(string? lpszDeviceName, uint iModeNum, ref DevModeW lpDevMode);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DisplayDeviceW lpDisplayDevice, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "ChangeDisplaySettingsW")]
    private static partial int ChangeDisplaySettingsW(ref DevModeW lpDevMode, uint dwFlags);

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [LibraryImport("user32.dll")]
    private static unsafe partial int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        DisplayConfigPathInfo* pathArray,
        ref uint numModeInfoArrayElements,
        DisplayConfigModeInfo* modeInfoArray,
        IntPtr currentTopologyId);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);
}
