using System.Management;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class DefenderStatusTests
{
    private sealed class TempRegistryRoot : IDisposable
    {
        private readonly string _subKeyPath = $@"Software\ThermoBookTest\Defender_{Guid.NewGuid():N}";
        public RegistryKey Key { get; }

        public TempRegistryRoot() => Key = Registry.CurrentUser.CreateSubKey(_subKeyPath);

        public void Dispose()
        {
            Key.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_subKeyPath, throwOnMissingSubKey: false);
        }
    }

    private static readonly BloatApp[] Apps = [new("A", "App A", "A_1"), new("B", "App B", "B_1")];

    // Um caso por exceção: num laço, o 2º ToolsPage nasceria numa thread do pool, o WinForms instalaria
    // o seu SynchronizationContext sem message loop e o await nunca voltaria.
    [Theory]
    [InlineData(typeof(COMException), "WMI COM 0x80041003")]
    [InlineData(typeof(UnauthorizedAccessException), "Acesso negado ao Defender")]
    [InlineData(typeof(ManagementException), "Falha WMI")]
    public async Task DefenderStatus_propaga_erros_COM_e_acesso_para_retry_da_ToolsPage(Type tipo, string mensagem)
    {
        var erro = (Exception)Activator.CreateInstance(tipo, mensagem)!;

        var lancada = Assert.Throws(erro.GetType(), () => Tweaks.DefenderStatus(() => throw erro));
        Assert.Same(erro, lancada);

        using var raiz = new TempRegistryRoot();
        int chamadas = 0;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => Apps,
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => Tweaks.DefenderStatus(() =>
                ++chamadas == 1 ? throw erro : [(true, true, "20261115070530.000000+000")]),
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.StartsWith("Defender: não foi possível verificar o status (", tela.DefenderLabel.Text);
        Assert.Contains(ToolsPage.FormatLoadErrorReason(erro), tela.DefenderLabel.Text);
        Assert.DoesNotContain(erro.Message, tela.DefenderLabel.Text);
        Assert.Contains(erro.Message, tela.GetToolTip(tela.DefenderLabel));
        Assert.Equal(Theme.TempHot, tela.DefenderLabel.ForeColor);
        Assert.True(tela.RetryDefenderButton.Visible);
        Assert.True(tela.RetryDefenderButton.Enabled);
        Assert.Contains(tela.RetryDefenderButton, tela.BottomBar.Controls.Cast<Control>());
        Assert.Equal(Apps.Length, tela.AppBoxes.Count);

        tela.RetryDefenderButton.PerformClick();
        await tela.DefenderLoadTask;

        Assert.Contains("Defender ativo, proteção em tempo real ligada.", tela.DefenderLabel.Text);
        Assert.Contains("Assinaturas de ", tela.DefenderLabel.Text);
        Assert.Equal("", tela.GetToolTip(tela.DefenderLabel));
        Assert.Equal(Theme.Muted, tela.DefenderLabel.ForeColor);
        Assert.False(tela.RetryDefenderButton.Visible);
        Assert.DoesNotContain(tela.RetryDefenderButton, tela.BottomBar.Controls.Cast<Control>());
    }

    [Fact]
    public async Task DefenderStatus_sem_linhas_mostra_fallback_neutro_sem_retry_na_ToolsPage()
    {
        using var raiz = new TempRegistryRoot();
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => Apps,
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => Tweaks.DefenderStatus(() => []),
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.Equal("Defender: não consegui ler o status (outro antivírus instalado?).", tela.DefenderLabel.Text);
        Assert.Equal(Theme.Muted, tela.DefenderLabel.ForeColor);
        Assert.False(tela.RetryDefenderButton.Visible);
        Assert.False(tela.RetryDefenderButton.Enabled);
        Assert.DoesNotContain(tela.RetryDefenderButton, tela.BottomBar.Controls.Cast<Control>());
    }
}
