using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>
/// Mantém a tela ligada durante o modo segundo plano via <c>SetThreadExecutionState</c> (<c>kernel32.dll</c>),
/// sem alterar o plano de energia do Windows. Deve ser chamado exclusivamente na thread da interface (UI)
/// para que a liberação (<c>ES_CONTINUOUS</c>) limpe sempre o estado da mesma thread.
/// </summary>
internal sealed partial class KeepAwakeLock
{
    internal const uint ES_CONTINUOUS = 0x80000000;
    internal const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private readonly Func<uint, uint> _setExecutionState;
    private bool _holdingDisplayLock;

    public KeepAwakeLock(Func<uint, uint>? setExecutionState = null) =>
        _setExecutionState = setExecutionState ?? SetThreadExecutionState;

    /// <summary>Indica se o bloqueio de tela ligada (<c>ES_DISPLAY_REQUIRED</c>) está ativo nesta thread.</summary>
    public bool IsHoldingDisplayLock => _holdingDisplayLock;

    /// <summary>
    /// Sincroniza o estado de execução da thread com o desejo atual de manter a tela ligada.
    /// Só chama a API do Windows quando há transição ou quando <paramref name="force"/> é verdadeiro.
    /// </summary>
    public bool Sync(bool keepDisplayOn, bool force = false)
    {
        if (!force && keepDisplayOn == _holdingDisplayLock)
            return true;

        uint flags = keepDisplayOn
            ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED
            : ES_CONTINUOUS;

        uint previous = _setExecutionState(flags);
        if (previous == 0)
            return false;

        _holdingDisplayLock = keepDisplayOn;
        return true;
    }

    /// <summary>Libera o bloqueio de tela ligada (usado ao desligar segundo plano, ao desligar a tela manualmente e ao sair do app).</summary>
    public void Release()
    {
        if (!_holdingDisplayLock)
            return;

        _ = _setExecutionState(ES_CONTINUOUS);
        _holdingDisplayLock = false;
    }

    [LibraryImport("kernel32.dll", SetLastError = false)]
    private static partial uint SetThreadExecutionState(uint esFlags);
}
