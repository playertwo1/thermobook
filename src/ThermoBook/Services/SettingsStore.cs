using System.Text;
using System.Text.Json;

namespace ThermoBook.Services;

/// <summary>Perfil personalizado salvo pelo usuário com nome único, Turbo Boost (0..4) e limite máximo da CPU (50..100).</summary>
internal sealed record CustomPowerProfile(string Name, uint Turbo, uint CpuMax);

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
/// <param name="AutoBrightness">Ajusta automaticamente o brilho do painel interno via WMI ao alternar entre bateria e tomada.</param>
/// <param name="AutoBrightnessBattery">Percentual de brilho alvo na bateria (0 a 100).</param>
/// <param name="AutoBrightnessAc">Percentual de brilho alvo na tomada (0 a 100).</param>
internal sealed record Settings(string? Profile = null, double AlertCelsius = 90, int AlertSeconds = 30, bool AutoCool = false, string Hotkey = HotkeyService.Default,
    Dictionary<string, Dictionary<string, PairValue>>? BackgroundPlans = null,
    string? PillMonitor = null, Dictionary<string, PillPosition>? PillPositions = null,
    bool ShowPill = true, Dictionary<string, int?>? TweakBackup = null, AutoRules? Auto = null,
    CleanupSchedule? CleanupAuto = null, bool History = true,
    bool CheckUpdates = true, bool UpdateBeta = false, DateTime? LastUpdateCheck = null, string? NotifiedVersion = null,
    string CycleModeHotkey = HotkeyService.DefaultCycleMode, string QuickPanelHotkey = HotkeyService.DefaultQuickPanel,
    DateTime? BackgroundUntilUtc = null, bool ShowModeOsd = true, bool AutoRefreshRate = false,
    List<CustomPowerProfile>? CustomProfiles = null,
    bool AutoClamshell = false, Dictionary<string, uint>? ClamshellPlans = null,
    bool BackgroundKeepScreenOn = false,
    bool AutoBrightness = false,
    int AutoBrightnessBattery = DisplayService.DefaultBatteryBrightnessPercent,
    int AutoBrightnessAc = DisplayService.DefaultAcBrightnessPercent);

/// <summary>Guarda as configurações em %AppData%\ThermoBook\settings.json.</summary>
internal sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermoBook", "settings.json");

    public Settings Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(); // arquivo corrompido ou ilegível: volta ao padrão em vez de travar a inicialização
        }
    }

    public void Save(Settings settings) =>
        WriteAtomic(path, JsonSerializer.Serialize(settings, IndentedJson));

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
