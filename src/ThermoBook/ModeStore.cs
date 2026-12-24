using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Estado de energia que a interface mostra: modo atual (null = Personalizado), turbo/limite e segundo plano.</summary>
/// <param name="Auto">O modo atual é o que o modo automático quer (fase 13).</param>
/// <param name="BackgroundUntilUtc">Horário limite (UTC) do modo segundo plano; null quando desligado ou indefinido.</param>
/// <param name="BackgroundKeepScreenOn">Indica se a tela está travada ligada enquanto o modo segundo plano está ativo.</param>
/// <param name="BackgroundAutoLease">Indica se o modo segundo plano atual é mantido automaticamente por um processo.</param>
/// <param name="BackgroundAutoProcess">Nome do processo que acionou o lease automático de segundo plano.</param>
/// <param name="Clamshell">Indica se o modo tampa fechada automático está ativo (monitor externo na tomada).</param>
/// <param name="AutoState">Estado detalhado do modo automático (desligado, ativo ou substituído manualmente).</param>
/// <param name="AutoReason">Motivo formatado em português da regra atual do modo automático, quando houver.</param>
/// <param name="AutoWantedMode">Modo de energia desejado pela regra atual do modo automático, quando houver.</param>
internal readonly record struct ModeState(
    PowerMode? Mode,
    uint Turbo,
    uint Limit,
    bool Background,
    bool Auto = false,
    DateTime? BackgroundUntilUtc = null,
    bool BackgroundKeepScreenOn = false,
    bool BackgroundAutoLease = false,
    string? BackgroundAutoProcess = null,
    bool Clamshell = false,
    AutoModeState AutoState = AutoModeState.Disabled,
    string? AutoReason = null,
    PowerMode? AutoWantedMode = null);

/// <summary>
/// Único lugar do estado do modo. Só o <c>TrayApp</c> lê o sistema e grava aqui; bandeja, pílula, painel rápido e painel completo
/// apenas assinam <see cref="Changed"/>. O evento só dispara quando algo mudou.
/// </summary>
internal sealed class ModeStore
{
    public ModeState? State { get; private set; }

    public event Action<ModeState>? Changed;

    /// <returns>true se o estado mudou (e o evento foi disparado).</returns>
    public bool Set(ModeState state)
    {
        if (State == state) return false;
        State = state;
        Changed?.Invoke(state);
        return true;
    }
}
