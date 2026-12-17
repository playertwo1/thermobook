namespace ThermoBook;

/// <summary>Despacho seguro de ações para a thread da interface sem falhar durante o encerramento ou descarte.</summary>
internal static class UiDispatch
{
    /// <summary>
    /// Enfileira <paramref name="action"/> na thread de <paramref name="control"/> via <see cref="Control.BeginInvoke(Action)"/>,
    /// ignorando o envio quando <paramref name="shouldSkip"/> retorna <see langword="true"/>, o controle foi descartado,
    /// não possui handle criado ou lança exceção de encerramento (<see cref="ObjectDisposedException"/> / <see cref="InvalidOperationException"/>).
    /// </summary>
    public static void Post(this Control control, Action action, Func<bool>? shouldSkip = null)
    {
        if (shouldSkip?.Invoke() == true || control.IsDisposed || !control.IsHandleCreated) return;
        try
        {
            control.BeginInvoke(() =>
            {
                if (shouldSkip?.Invoke() == true || control.IsDisposed) return;
                action();
            });
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // O controle já foi descartado ou perdeu o handle durante o despacho.
        }
    }
}
