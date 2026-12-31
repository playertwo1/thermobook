using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThermoBook.Services;

/// <summary>Perfil personalizado salvo pelo usuário com nome único, Turbo Boost (0..4) e limite máximo da CPU (50..100).</summary>
internal sealed record CustomPowerProfile(string Name, uint Turbo, uint CpuMax);

/// <summary>Subconjunto portável das preferências do usuário exportado e importado entre instalações e dispositivos.</summary>
internal sealed record PortableSettings(
    string? Profile = null,
    List<CustomPowerProfile>? CustomProfiles = null,
    AutoRules? Auto = null,
    string Hotkey = HotkeyService.Default,
    string CycleModeHotkey = HotkeyService.DefaultCycleMode,
    string QuickPanelHotkey = HotkeyService.DefaultQuickPanel,
    string CycleModeBackwardHotkey = "",
    string TogglePillHotkey = "",
    string TogglePillClickThroughHotkey = "",
    string ToggleBackgroundHotkey = "",
    string ModeEconomiaHotkey = "",
    string ModeFrioHotkey = "",
    string ModeEficienciaHotkey = "",
    string ModeEquilibradoHotkey = "",
    string ModeAltoHotkey = "",
    string ModeMaximoHotkey = "",
    bool ShowPill = true,
    List<string>? PillMetrics = null,
    bool PillLockPosition = false,
    bool PillClickThrough = false,
    int PillOpacityPercent = SettingsStore.MaxPillOpacityPercent,
    bool ShowModeOsd = true,
    double AlertCelsius = SettingsStore.DefaultAlertCelsius,
    int AlertSeconds = 30,
    bool AutoCool = false,
    bool AutoRefreshRate = false,
    bool AutoBrightness = false,
    int AutoBrightnessBattery = DisplayService.DefaultBatteryBrightnessPercent,
    int AutoBrightnessAc = DisplayService.DefaultAcBrightnessPercent,
    bool AutoClamshell = false,
    bool History = true,
    bool CheckUpdates = true,
    bool UpdateBeta = false,
    bool BackgroundKeepScreenOn = false,
    double? GpuAlertCelsius = null,
    int? RamAlertPercent = null,
    int? LowBatteryAlertPercent = null,
    string? NetworkAdapter = null,
    int SensorPollIntervalMs = SettingsStore.DefaultSensorPollIntervalMs);

/// <summary>Envelope versionado de backup portável das configurações do ThermoBook.</summary>
internal sealed record PortableSettingsBackup(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("exportedAtUtc")] DateTime ExportedAtUtc,
    [property: JsonPropertyName("settings")] PortableSettings Settings);

/// <param name="Profile">Perfil reaplicado ao iniciar; null quando a última escolha foi uma combinação personalizada não salva.</param>
/// <param name="AlertCelsius">Avisa quando a temperatura passar disto...</param>
/// <param name="AlertSeconds">...por este tempo seguido.</param>
/// <param name="AutoCool">No aviso, troca sozinho para o perfil Frio.</param>
/// <param name="Hotkey">Atalho global para desligar a tela, ex.: "Ctrl+Alt+Shift+D". Vazio desliga o atalho.</param>
/// <param name="BackgroundPlans">Modo segundo plano ligado quando não vazio: por plano (GUID), os valores originais de tampa/suspensão/hibernação.</param>
/// <param name="PillMonitor">Monitor (nome do dispositivo + resolução) onde a pílula ficou por último.</param>
/// <param name="PillPositions">Posição da pílula por monitor.</param>
/// <param name="ShowPill">Mostra a pílula flutuante (ligada por padrão).</param>
/// <param name="TweakBackup">Valores anteriores dos ajustes de HKCU da otimização (null = não existia), para o Desfazer.</param>
/// <param name="Auto">Modo automático por regra; null = nunca configurado (desligado, a interface mostra <see cref="AutoRules.Default"/>).</param>
/// <param name="CleanupAuto">Horário da limpeza agendada que o usuário pediu (a tarefa está no Agendador); null = desligada.</param>
/// <param name="History">Grava o histórico em CSV (um arquivo por dia, 30 dias) em %AppData%\ThermoBook\historico.</param>
/// <param name="CheckUpdates">Procura versão nova na Release ao abrir e uma vez por dia. Desligado: nenhuma chamada de rede.</param>
/// <param name="UpdateBeta">A procura também considera pré-lançamentos.</param>
/// <param name="LastUpdateCheck">Quando a procura rodou pela última vez (uma por dia).</param>
/// <param name="NotifiedVersion">Tag da versão já avisada por balão (avisa uma vez por versão).</param>
/// <param name="CycleModeHotkey">Atalho global para alternar entre os modos de energia, ex.: "Ctrl+Alt+Shift+M". Vazio desliga o atalho.</param>
/// <param name="QuickPanelHotkey">Atalho global para abrir ou fechar o painel rápido, ex.: "Ctrl+Alt+Shift+P". Vazio desliga o atalho.</param>
/// <param name="BackgroundUntilUtc">Horário limite (UTC) do modo segundo plano; null = indefinido (sem prazo).</param>
/// <param name="ShowModeOsd">Mostra o aviso temporário na tela ao trocar de modo por atalho ou modo automático (ligado por padrão).</param>
/// <param name="AutoRefreshRate">Alterna automaticamente a taxa de atualização da tela (60 Hz na bateria, máxima na tomada).</param>
/// <param name="CustomProfiles">Perfis personalizados salvos pelo usuário (nome, Turbo Boost e limite máximo da CPU).</param>
/// <param name="AutoClamshell">Ativa o modo tampa fechada automaticamente quando há monitor externo ativo e o notebook está na tomada.</param>
/// <param name="ClamshellPlans">Snapshot isolado do modo tampa fechada: por plano (GUID), o valor AC original da ação da tampa.</param>
/// <param name="BackgroundKeepScreenOn">Mantém a tela ligada via SetThreadExecutionState enquanto o modo segundo plano estiver ativo.</param>
/// <param name="BackgroundIsAutoLease">Indica que a sessão atual de segundo plano foi ativada automaticamente por regra de processo.</param>
/// <param name="AutoBrightness">Ajusta automaticamente o brilho do painel interno via WMI ao alternar entre bateria e tomada.</param>
/// <param name="AutoBrightnessBattery">Percentual de brilho alvo na bateria (0 a 100).</param>
/// <param name="AutoBrightnessAc">Percentual de brilho alvo na tomada (0 a 100).</param>
/// <param name="PillMetrics">IDs dos indicadores exibidos na pílula em ordem fixa; null = padrão de 6 indicadores.</param>
/// <param name="PillLockPosition">Trava a posição da pílula para impedir arraste acidental (cliques continuam funcionando).</param>
/// <param name="PillClickThrough">Faz cliques e interações do mouse atravessarem a pílula.</param>
/// <param name="PillOpacityPercent">Opacidade da pílula flutuante em porcentagem (40 a 100).</param>
/// <param name="CycleModeBackwardHotkey">Atalho global opcional para alternar para o modo de energia anterior.</param>
/// <param name="TogglePillHotkey">Atalho global opcional para mostrar ou ocultar a pílula flutuante.</param>
/// <param name="TogglePillClickThroughHotkey">Atalho global opcional para alternar o click-through da pílula.</param>
/// <param name="ToggleBackgroundHotkey">Atalho global opcional para ligar ou desligar o modo segundo plano.</param>
/// <param name="ModeEconomiaHotkey">Atalho global opcional para ativar diretamente o modo Economia.</param>
/// <param name="ModeFrioHotkey">Atalho global opcional para ativar diretamente o modo Frio.</param>
/// <param name="ModeEficienciaHotkey">Atalho global opcional para ativar diretamente o modo Eficiência.</param>
/// <param name="ModeEquilibradoHotkey">Atalho global opcional para ativar diretamente o modo Equilibrado.</param>
/// <param name="ModeAltoHotkey">Atalho global opcional para ativar diretamente o modo Alto.</param>
/// <param name="ModeMaximoHotkey">Atalho global opcional para ativar diretamente o modo Máximo.</param>
/// <param name="GpuAlertCelsius">Limite opcional de temperatura da GPU NVIDIA em °C para alerta e cor de aviso; null = desativado.</param>
/// <param name="RamAlertPercent">Limite opcional de uso de RAM em % para alerta e cor de aviso; null = desativado.</param>
/// <param name="LowBatteryAlertPercent">Limite opcional de bateria baixa em % (fora da tomada) para alerta e cor de aviso; null = desativado.</param>
/// <param name="NetworkAdapter">Nome do adaptador de rede fixado pelo usuário; null = automático (soma todos os adaptadores físicos ativos).</param>
/// <param name="SensorPollIntervalMs">Intervalo de leitura ativa dos sensores em milissegundos (200 a 30000 ms; padrão 1000 ms).</param>
internal sealed record Settings(string? Profile = null, double AlertCelsius = SettingsStore.DefaultAlertCelsius, int AlertSeconds = 30, bool AutoCool = false, string Hotkey = HotkeyService.Default,
    Dictionary<string, Dictionary<string, PairValue>>? BackgroundPlans = null,
    string? PillMonitor = null, Dictionary<string, PillPosition>? PillPositions = null,
    bool ShowPill = true, Dictionary<string, int?>? TweakBackup = null, AutoRules? Auto = null,
    CleanupSchedule? CleanupAuto = null, bool History = true,
    bool CheckUpdates = true, bool UpdateBeta = false, DateTime? LastUpdateCheck = null, string? NotifiedVersion = null,
    string CycleModeHotkey = HotkeyService.DefaultCycleMode, string QuickPanelHotkey = HotkeyService.DefaultQuickPanel,
    DateTime? BackgroundUntilUtc = null, bool ShowModeOsd = true, bool AutoRefreshRate = false,
    List<CustomPowerProfile>? CustomProfiles = null,
    bool AutoClamshell = false, Dictionary<string, uint>? ClamshellPlans = null,
    bool BackgroundKeepScreenOn = false, bool BackgroundIsAutoLease = false,
    bool AutoBrightness = false,
    int AutoBrightnessBattery = DisplayService.DefaultBatteryBrightnessPercent,
    int AutoBrightnessAc = DisplayService.DefaultAcBrightnessPercent,
    List<string>? PillMetrics = null,
    bool PillLockPosition = false,
    bool PillClickThrough = false,
    int PillOpacityPercent = SettingsStore.MaxPillOpacityPercent,
    string CycleModeBackwardHotkey = "",
    string TogglePillHotkey = "",
    string TogglePillClickThroughHotkey = "",
    string ToggleBackgroundHotkey = "",
    string ModeEconomiaHotkey = "",
    string ModeFrioHotkey = "",
    string ModeEficienciaHotkey = "",
    string ModeEquilibradoHotkey = "",
    string ModeAltoHotkey = "",
    string ModeMaximoHotkey = "",
    double? GpuAlertCelsius = null,
    int? RamAlertPercent = null,
    int? LowBatteryAlertPercent = null,
    string? NetworkAdapter = null,
    int SensorPollIntervalMs = SettingsStore.DefaultSensorPollIntervalMs);

/// <summary>Guarda as configurações em %AppData%\ThermoBook\settings.json.</summary>
internal sealed class SettingsStore(string path)
{
    internal const int CurrentBackupSchemaVersion = 1;
    internal const double DefaultAlertCelsius = 90;
    internal const double MinAlertCelsius = 60;
    internal const double MaxAlertCelsius = 105;
    internal const double DefaultGpuAlertCelsius = 85;
    internal const double MinGpuAlertCelsius = 60;
    internal const double MaxGpuAlertCelsius = 105;
    internal const int DefaultRamAlertPercent = 90;
    internal const int MinRamAlertPercent = 50;
    internal const int MaxRamAlertPercent = 99;
    internal const int DefaultLowBatteryAlertPercent = 20;
    internal const int MinLowBatteryAlertPercent = 5;
    internal const int MaxLowBatteryAlertPercent = 50;
    internal const int MinAlertSeconds = 5;
    internal const int MaxAlertSeconds = 600;
    internal const int MinPillOpacityPercent = 40;
    internal const int MaxPillOpacityPercent = 100;
    internal const int DefaultSensorPollIntervalMs = 1000;
    internal const int MinSensorPollIntervalMs = 200;
    internal const int MaxSensorPollIntervalMs = 30000;

    internal static int ClampSensorPollIntervalMs(int ms) =>
        Math.Clamp(ms, MinSensorPollIntervalMs, MaxSensorPollIntervalMs);

    internal static int ClampPillOpacity(int percent) =>
        Math.Clamp(percent, MinPillOpacityPercent, MaxPillOpacityPercent);

    internal static double? ClampGpuAlertCelsius(double? celsius) =>
        celsius is { } c && double.IsFinite(c) ? Math.Clamp(c, MinGpuAlertCelsius, MaxGpuAlertCelsius) : null;

    internal static int? ClampRamAlertPercent(int? percent) =>
        percent is { } p ? Math.Clamp(p, MinRamAlertPercent, MaxRamAlertPercent) : null;

    internal static int? ClampLowBatteryAlertPercent(int? percent) =>
        percent is { } p ? Math.Clamp(p, MinLowBatteryAlertPercent, MaxLowBatteryAlertPercent) : null;

    internal static string? NormalizeNetworkAdapter(string? adapter) =>
        NetworkSensor.NormalizeAdapterName(adapter);

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermoBook", "settings.json");

    public Settings Load()
    {
        if (!File.Exists(path))
            return new();

        try
        {
            var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
            if (loaded is not null)
            {
                int clampedOpacity = ClampPillOpacity(loaded.PillOpacityPercent);
                double? clampedGpu = ClampGpuAlertCelsius(loaded.GpuAlertCelsius);
                int? clampedRam = ClampRamAlertPercent(loaded.RamAlertPercent);
                int? clampedBattery = ClampLowBatteryAlertPercent(loaded.LowBatteryAlertPercent);
                string? normalizedNetwork = NormalizeNetworkAdapter(loaded.NetworkAdapter);
                int clampedPollMs = ClampSensorPollIntervalMs(loaded.SensorPollIntervalMs);
                var result = clampedOpacity == loaded.PillOpacityPercent
                    && clampedGpu == loaded.GpuAlertCelsius
                    && clampedRam == loaded.RamAlertPercent
                    && clampedBattery == loaded.LowBatteryAlertPercent
                    && string.Equals(normalizedNetwork, loaded.NetworkAdapter, StringComparison.Ordinal)
                    && clampedPollMs == loaded.SensorPollIntervalMs
                    ? loaded
                    : loaded with
                    {
                        PillOpacityPercent = clampedOpacity,
                        GpuAlertCelsius = clampedGpu,
                        RamAlertPercent = clampedRam,
                        LowBatteryAlertPercent = clampedBattery,
                        NetworkAdapter = normalizedNetwork,
                        SensorPollIntervalMs = clampedPollMs,
                    };
                if (result.Auto is { } loadedAuto)
                {
                    int clampedIdle = AutoMode.ClampIdleMinutes(loadedAuto.IdleMinutes);
                    if (clampedIdle != loadedAuto.IdleMinutes)
                        result = result with { Auto = loadedAuto with { IdleMinutes = clampedIdle } };
                }
                return result;
            }

            TryBackupCorruptFile();
            return new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            TryBackupCorruptFile();
            return new(); // arquivo corrompido ou ilegível: preserva cópia .bak e volta ao padrão em vez de travar a inicialização
        }
    }

    public void Save(Settings settings) =>
        WriteAtomic(path, JsonSerializer.Serialize(settings, IndentedJson));

    /// <summary>Extrai apenas os campos portáveis de <see cref="Settings"/>, excluindo snapshots e metadados locais.</summary>
    internal static PortableSettings ToPortable(Settings settings) => new(
        Profile: settings.Profile,
        CustomProfiles: settings.CustomProfiles,
        Auto: settings.Auto,
        Hotkey: settings.Hotkey,
        CycleModeHotkey: settings.CycleModeHotkey,
        QuickPanelHotkey: settings.QuickPanelHotkey,
        CycleModeBackwardHotkey: settings.CycleModeBackwardHotkey,
        TogglePillHotkey: settings.TogglePillHotkey,
        TogglePillClickThroughHotkey: settings.TogglePillClickThroughHotkey,
        ToggleBackgroundHotkey: settings.ToggleBackgroundHotkey,
        ModeEconomiaHotkey: settings.ModeEconomiaHotkey,
        ModeFrioHotkey: settings.ModeFrioHotkey,
        ModeEficienciaHotkey: settings.ModeEficienciaHotkey,
        ModeEquilibradoHotkey: settings.ModeEquilibradoHotkey,
        ModeAltoHotkey: settings.ModeAltoHotkey,
        ModeMaximoHotkey: settings.ModeMaximoHotkey,
        ShowPill: settings.ShowPill,
        PillMetrics: settings.PillMetrics is null ? null : ThermoBook.PillMetrics.NormalizeToIds(settings.PillMetrics),
        PillLockPosition: settings.PillLockPosition,
        PillClickThrough: settings.PillClickThrough,
        PillOpacityPercent: ClampPillOpacity(settings.PillOpacityPercent),
        ShowModeOsd: settings.ShowModeOsd,
        AlertCelsius: settings.AlertCelsius,
        AlertSeconds: settings.AlertSeconds,
        AutoCool: settings.AutoCool,
        AutoRefreshRate: settings.AutoRefreshRate,
        AutoBrightness: settings.AutoBrightness,
        AutoBrightnessBattery: settings.AutoBrightnessBattery,
        AutoBrightnessAc: settings.AutoBrightnessAc,
        AutoClamshell: settings.AutoClamshell,
        History: settings.History,
        CheckUpdates: settings.CheckUpdates,
        UpdateBeta: settings.UpdateBeta,
        BackgroundKeepScreenOn: settings.BackgroundKeepScreenOn,
        GpuAlertCelsius: ClampGpuAlertCelsius(settings.GpuAlertCelsius),
        RamAlertPercent: ClampRamAlertPercent(settings.RamAlertPercent),
        LowBatteryAlertPercent: ClampLowBatteryAlertPercent(settings.LowBatteryAlertPercent),
        NetworkAdapter: NormalizeNetworkAdapter(settings.NetworkAdapter),
        SensorPollIntervalMs: ClampSensorPollIntervalMs(settings.SensorPollIntervalMs));

    /// <summary>Cria o envelope versionado de backup portável com metadados de versão e data UTC.</summary>
    internal static PortableSettingsBackup CreatePortableBackup(Settings settings, string appVersion, DateTime? exportedAtUtc = null)
    {
        string cleanVersion = string.IsNullOrWhiteSpace(appVersion)
            ? "0.0.0"
            : AppVersion.Parse(appVersion)?.ToString() ?? appVersion.Trim();
        DateTime utc = exportedAtUtc.HasValue
            ? DateTime.SpecifyKind(exportedAtUtc.Value.ToUniversalTime(), DateTimeKind.Utc)
            : DateTime.UtcNow;
        return new PortableSettingsBackup(CurrentBackupSchemaVersion, cleanVersion, utc, ToPortable(settings));
    }

    /// <summary>Serializa o backup portável em JSON UTF-8 indentado.</summary>
    internal static string SerializePortableBackup(Settings settings, string appVersion, DateTime? exportedAtUtc = null) =>
        JsonSerializer.Serialize(CreatePortableBackup(settings, appVersion, exportedAtUtc), IndentedJson);

    /// <summary>Exporta as configurações portáveis em JSON formatado usando gravação atômica.</summary>
    internal static void ExportPortable(string exportPath, Settings settings, string appVersion, DateTime? exportedAtUtc = null) =>
        WriteAtomic(exportPath, SerializePortableBackup(settings, appVersion, exportedAtUtc));

    /// <summary>Valida e analisa o JSON de um arquivo de backup portável.</summary>
    internal static bool TryParsePortableBackup(string json, out PortableSettingsBackup? backup, out string? error)
    {
        backup = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "O arquivo de backup está vazio ou inválido.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "O arquivo selecionado não contém um backup válido do ThermoBook.";
                return false;
            }

            if (!TryGetPropertyIgnoreCase(root, "schemaVersion", out var versionProp)
                || versionProp.ValueKind != JsonValueKind.Number
                || !versionProp.TryGetInt32(out int schemaVersion)
                || schemaVersion < 1)
            {
                error = "O arquivo não é um backup válido do ThermoBook (versão do formato ausente ou inválida).";
                return false;
            }

            if (schemaVersion > CurrentBackupSchemaVersion)
            {
                error = $"Este backup usa um formato mais recente (v{schemaVersion}) não suportado por esta versão do ThermoBook.";
                return false;
            }

            if (!TryGetPropertyIgnoreCase(root, "settings", out var settingsProp)
                || settingsProp.ValueKind != JsonValueKind.Object)
            {
                error = "O arquivo de backup não contém a seção de configurações.";
                return false;
            }

            var portable = JsonSerializer.Deserialize<PortableSettings>(settingsProp.GetRawText(), CaseInsensitiveJson);
            if (portable is null)
            {
                error = "O arquivo de backup não contém configurações válidas.";
                return false;
            }

            string appVersion = TryGetPropertyIgnoreCase(root, "appVersion", out var appVersionProp)
                && appVersionProp.ValueKind == JsonValueKind.String
                ? appVersionProp.GetString() ?? ""
                : "";

            DateTime exportedAtUtc = TryGetPropertyIgnoreCase(root, "exportedAtUtc", out var exportedProp)
                && exportedProp.ValueKind == JsonValueKind.String
                && exportedProp.TryGetDateTime(out var parsedUtc)
                ? DateTime.SpecifyKind(parsedUtc.ToUniversalTime(), DateTimeKind.Utc)
                : DateTime.UtcNow;

            backup = new PortableSettingsBackup(schemaVersion, appVersion, exportedAtUtc, portable);
            error = null;
            return true;
        }
        catch (JsonException)
        {
            error = "O arquivo selecionado não contém um JSON válido.";
            return false;
        }
    }

    /// <summary>Normaliza e higieniza os valores importados antes de aplicá-los ao estado local.</summary>
    internal static PortableSettings SanitizePortableSettings(PortableSettings raw)
    {
        var normalizedProfiles = PowerService.NormalizeCustomProfiles(raw.CustomProfiles);
        List<CustomPowerProfile>? customProfiles = normalizedProfiles.Count > 0 ? normalizedProfiles : null;

        string? profile = string.IsNullOrWhiteSpace(raw.Profile)
            ? null
            : PowerService.ModeByName(raw.Profile, customProfiles)?.Name;

        AutoRules? auto = null;
        if (raw.Auto is { } rawAuto)
        {
            string? onBattery = string.IsNullOrWhiteSpace(rawAuto.OnBattery)
                ? null
                : PowerService.ModeByName(rawAuto.OnBattery, customProfiles)?.Name;
            string? onAc = string.IsNullOrWhiteSpace(rawAuto.OnAc)
                ? null
                : PowerService.ModeByName(rawAuto.OnAc, customProfiles)?.Name;
            string? onFullscreen = string.IsNullOrWhiteSpace(rawAuto.OnFullscreen)
                ? null
                : PowerService.ModeByName(rawAuto.OnFullscreen, customProfiles)?.Name;
            string? onExternalDisplay = string.IsNullOrWhiteSpace(rawAuto.OnExternalDisplay)
                ? null
                : PowerService.ModeByName(rawAuto.OnExternalDisplay, customProfiles)?.Name;
            string? onSessionLock = string.IsNullOrWhiteSpace(rawAuto.OnSessionLock)
                ? null
                : PowerService.ModeByName(rawAuto.OnSessionLock, customProfiles)?.Name;
            string? onIdle = string.IsNullOrWhiteSpace(rawAuto.OnIdle)
                ? null
                : PowerService.ModeByName(rawAuto.OnIdle, customProfiles)?.Name;
            int idleMinutes = AutoMode.ClampIdleMinutes(rawAuto.IdleMinutes);
            string? onSchedule = string.IsNullOrWhiteSpace(rawAuto.OnSchedule)
                ? null
                : PowerService.ModeByName(rawAuto.OnSchedule, customProfiles)?.Name;
            string scheduleStart = AutoMode.NormalizeScheduleTime(rawAuto.ScheduleStart) ?? AutoMode.DefaultScheduleStart;
            string scheduleEnd = AutoMode.NormalizeScheduleTime(rawAuto.ScheduleEnd) ?? AutoMode.DefaultScheduleEnd;
            List<DayOfWeek>? scheduleDays = AutoMode.NormalizeScheduleDays(rawAuto.ScheduleDays);

            List<ProgramRule>? programs = rawAuto.Programs is null
                ? null
                : rawAuto.Programs
                    .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Process))
                    .Select(p =>
                    {
                        string process = p.Process.Trim();
                        string? mode = string.IsNullOrWhiteSpace(p.Mode)
                            ? null
                            : PowerService.ModeByName(p.Mode, customProfiles)?.Name;
                        bool keepScreenOn = p.KeepAwake && p.KeepScreenOn;
                        string? refreshRate = AutoMode.NormalizeRefreshRateTarget(p.RefreshRate);
                        return new ProgramRule(process, mode, p.KeepAwake, keepScreenOn, refreshRate);
                    })
                    .Where(p => p.Mode is not null || p.KeepAwake || p.RefreshRate is not null)
                    .ToList();

            auto = new AutoRules(rawAuto.Enabled, onBattery, onAc, programs, onFullscreen, onExternalDisplay,
                onSessionLock, onIdle, idleMinutes, onSchedule, scheduleStart, scheduleEnd, scheduleDays);
        }

        double alertCelsius = double.IsFinite(raw.AlertCelsius)
            ? Math.Clamp(raw.AlertCelsius, MinAlertCelsius, MaxAlertCelsius)
            : DefaultAlertCelsius;
        int alertSeconds = Math.Clamp(raw.AlertSeconds, MinAlertSeconds, MaxAlertSeconds);
        double? gpuAlertCelsius = ClampGpuAlertCelsius(raw.GpuAlertCelsius);
        int? ramAlertPercent = ClampRamAlertPercent(raw.RamAlertPercent);
        int? lowBatteryAlertPercent = ClampLowBatteryAlertPercent(raw.LowBatteryAlertPercent);
        int autoBrightnessBattery = DisplayService.ClampBrightness(raw.AutoBrightnessBattery);
        int autoBrightnessAc = DisplayService.ClampBrightness(raw.AutoBrightnessAc);
        int pillOpacityPercent = ClampPillOpacity(raw.PillOpacityPercent);
        List<string>? pillMetrics = raw.PillMetrics is null ? null : ThermoBook.PillMetrics.NormalizeToIds(raw.PillMetrics);

        return new PortableSettings(
            Profile: profile,
            CustomProfiles: customProfiles,
            Auto: auto,
            Hotkey: raw.Hotkey?.Trim() ?? "",
            CycleModeHotkey: raw.CycleModeHotkey?.Trim() ?? "",
            QuickPanelHotkey: raw.QuickPanelHotkey?.Trim() ?? "",
            CycleModeBackwardHotkey: raw.CycleModeBackwardHotkey?.Trim() ?? "",
            TogglePillHotkey: raw.TogglePillHotkey?.Trim() ?? "",
            TogglePillClickThroughHotkey: raw.TogglePillClickThroughHotkey?.Trim() ?? "",
            ToggleBackgroundHotkey: raw.ToggleBackgroundHotkey?.Trim() ?? "",
            ModeEconomiaHotkey: raw.ModeEconomiaHotkey?.Trim() ?? "",
            ModeFrioHotkey: raw.ModeFrioHotkey?.Trim() ?? "",
            ModeEficienciaHotkey: raw.ModeEficienciaHotkey?.Trim() ?? "",
            ModeEquilibradoHotkey: raw.ModeEquilibradoHotkey?.Trim() ?? "",
            ModeAltoHotkey: raw.ModeAltoHotkey?.Trim() ?? "",
            ModeMaximoHotkey: raw.ModeMaximoHotkey?.Trim() ?? "",
            ShowPill: raw.ShowPill,
            PillMetrics: pillMetrics,
            PillLockPosition: raw.PillLockPosition,
            PillClickThrough: raw.PillClickThrough,
            PillOpacityPercent: pillOpacityPercent,
            ShowModeOsd: raw.ShowModeOsd,
            AlertCelsius: alertCelsius,
            AlertSeconds: alertSeconds,
            AutoCool: raw.AutoCool,
            AutoRefreshRate: raw.AutoRefreshRate,
            AutoBrightness: raw.AutoBrightness,
            AutoBrightnessBattery: autoBrightnessBattery,
            AutoBrightnessAc: autoBrightnessAc,
            AutoClamshell: raw.AutoClamshell,
            History: raw.History,
            CheckUpdates: raw.CheckUpdates,
            UpdateBeta: raw.UpdateBeta,
            BackgroundKeepScreenOn: raw.BackgroundKeepScreenOn,
            GpuAlertCelsius: gpuAlertCelsius,
            RamAlertPercent: ramAlertPercent,
            LowBatteryAlertPercent: lowBatteryAlertPercent,
            NetworkAdapter: NormalizeNetworkAdapter(raw.NetworkAdapter),
            SensorPollIntervalMs: ClampSensorPollIntervalMs(raw.SensorPollIntervalMs));
    }

    /// <summary>Aplica as configurações portáveis higienizadas preservando todos os snapshots e campos locais da máquina.</summary>
    internal static Settings MergePortableSettings(Settings current, PortableSettings imported)
    {
        var clean = SanitizePortableSettings(imported);
        return current with
        {
            Profile = clean.Profile,
            CustomProfiles = clean.CustomProfiles,
            Auto = clean.Auto,
            Hotkey = clean.Hotkey,
            CycleModeHotkey = clean.CycleModeHotkey,
            QuickPanelHotkey = clean.QuickPanelHotkey,
            CycleModeBackwardHotkey = clean.CycleModeBackwardHotkey,
            TogglePillHotkey = clean.TogglePillHotkey,
            TogglePillClickThroughHotkey = clean.TogglePillClickThroughHotkey,
            ToggleBackgroundHotkey = clean.ToggleBackgroundHotkey,
            ModeEconomiaHotkey = clean.ModeEconomiaHotkey,
            ModeFrioHotkey = clean.ModeFrioHotkey,
            ModeEficienciaHotkey = clean.ModeEficienciaHotkey,
            ModeEquilibradoHotkey = clean.ModeEquilibradoHotkey,
            ModeAltoHotkey = clean.ModeAltoHotkey,
            ModeMaximoHotkey = clean.ModeMaximoHotkey,
            ShowPill = clean.ShowPill,
            PillMetrics = clean.PillMetrics,
            PillLockPosition = clean.PillLockPosition,
            PillClickThrough = clean.PillClickThrough,
            PillOpacityPercent = clean.PillOpacityPercent,
            ShowModeOsd = clean.ShowModeOsd,
            AlertCelsius = clean.AlertCelsius,
            AlertSeconds = clean.AlertSeconds,
            AutoCool = clean.AutoCool,
            AutoRefreshRate = clean.AutoRefreshRate,
            AutoBrightness = clean.AutoBrightness,
            AutoBrightnessBattery = clean.AutoBrightnessBattery,
            AutoBrightnessAc = clean.AutoBrightnessAc,
            AutoClamshell = clean.AutoClamshell,
            History = clean.History,
            CheckUpdates = clean.CheckUpdates,
            UpdateBeta = clean.UpdateBeta,
            BackgroundKeepScreenOn = clean.BackgroundKeepScreenOn,
            GpuAlertCelsius = clean.GpuAlertCelsius,
            RamAlertPercent = clean.RamAlertPercent,
            LowBatteryAlertPercent = clean.LowBatteryAlertPercent,
            NetworkAdapter = clean.NetworkAdapter,
            SensorPollIntervalMs = clean.SensorPollIntervalMs,
        };
    }

    /// <summary>Lê, valida e mescla um arquivo de backup portável sobre as configurações atuais.</summary>
    internal static bool TryImportPortableFile(string importPath, Settings current, out Settings merged, out string? error)
    {
        merged = current;
        string json;
        try
        {
            json = File.ReadAllText(importPath, Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"Não consegui ler o arquivo de backup: {e.Message}";
            return false;
        }

        if (!TryParsePortableBackup(json, out var backup, out error) || backup is null)
            return false;

        merged = MergePortableSettings(current, backup.Settings);
        error = null;
        return true;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (!File.Exists(path)) return;
            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string backupPath = $"{path}.corrupt.{timestamp}.bak";
            if (File.Exists(backupPath))
                backupPath = $"{path}.corrupt.{timestamp}-{Guid.NewGuid():N}.bak";
            File.Copy(path, backupPath, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // melhor esforço: não impede a recuperação para padrões se o arquivo estiver bloqueado ou sem permissão
        }
    }

    /// <summary>Grava o texto em arquivo temporário na mesma pasta, descarrega em disco e substitui o destino de forma atômica.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(Encoding.UTF8.GetBytes(content));
                fs.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
