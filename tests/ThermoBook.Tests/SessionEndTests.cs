using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ThermoBook.Tests;

/// <summary>O instalador (Restart Manager) e o Windows pedem o encerramento com WM_QUERYENDSESSION e WM_ENDSESSION.</summary>
public class SessionEndTests
{
    private const uint WM_CLOSE = 0x10, WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;
    private const nint ENDSESSION_CLOSEAPP = 1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    private static void WithPanel(Action<MainForm, Func<int>> test) => RunSta(() =>
    {
        using var panel = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        int exits = 0;
        // Descartar o painel dentro do fechamento é o que o ExitThreadCore faz de verdade.
        TrayApp.ExitWhenPanelCloses(panel, () => { exits++; panel.Dispose(); });
        _ = panel.Handle; // escondido, como na bandeja
        test(panel, () => exits);
    });

    [Fact]
    public void Pedido_do_instalador_encerra_o_app_mesmo_com_o_painel_escondido() => WithPanel((panel, exits) =>
    {
        nint handle = panel.Handle;
        Assert.Equal(1, SendMessage(handle, WM_QUERYENDSESSION, 0, ENDSESSION_CLOSEAPP));
        Assert.Equal(0, exits()); // só a pergunta: ainda pode ser cancelado
        SendMessage(handle, WM_ENDSESSION, 1, ENDSESSION_CLOSEAPP);
        Assert.Equal(1, exits());
    });

    [Fact]
    public void Encerramento_cancelado_mantem_o_app_aberto() => WithPanel((panel, exits) =>
    {
        SendMessage(panel.Handle, WM_QUERYENDSESSION, 0, ENDSESSION_CLOSEAPP);
        SendMessage(panel.Handle, WM_ENDSESSION, 0, ENDSESSION_CLOSEAPP);
        Assert.Equal(0, exits());
        Assert.False(panel.IsDisposed);
    });

    [Fact]
    public void Fechar_a_janela_so_esconde_o_painel() => WithPanel((panel, exits) =>
    {
        SendMessage(panel.Handle, WM_CLOSE, 0, 0);
        Assert.Equal(0, exits());
        Assert.False(panel.IsDisposed);
    });

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
