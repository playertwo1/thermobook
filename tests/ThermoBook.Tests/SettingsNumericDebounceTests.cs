using System.Reflection;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class SettingsNumericDebounceTests
{
    private static readonly MethodInfo OnLeaveMethod =
        typeof(Control).GetMethod("OnLeave", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void TriggerLeave(Control control) => OnLeaveMethod.Invoke(control, [EventArgs.Empty]);

    private static NumericUpDown ControlByName(SettingsPage page, string name) => name switch
    {
        nameof(SettingsPage.AlertCelsius) => page.AlertCelsius,
        nameof(SettingsPage.AlertSeconds) => page.AlertSeconds,
        nameof(SettingsPage.AutoBrightnessBattery) => page.AutoBrightnessBattery,
        nameof(SettingsPage.AutoBrightnessAc) => page.AutoBrightnessAc,
        nameof(SettingsPage.SensorPollIntervalMs) => page.SensorPollIntervalMs,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Fact]
    public void ApplyNumericEdits_atualiza_apenas_campos_informados()
    {
        var original = new Settings(
            ShowPill: false,
            AlertCelsius: 80,
            AlertSeconds: 15,
            AutoBrightness: true,
            AutoBrightnessBattery: 40,
            AutoBrightnessAc: 80);

        var partial = SettingsPage.ApplyNumericEdits(original, alertCelsius: 92, autoBrightnessAc: 65, sensorPollIntervalMs: 400);

        Assert.False(partial.ShowPill);
        Assert.Equal(92, partial.AlertCelsius);
        Assert.Equal(15, partial.AlertSeconds);
        Assert.True(partial.AutoBrightness);
        Assert.Equal(40, partial.AutoBrightnessBattery);
        Assert.Equal(65, partial.AutoBrightnessAc);
        Assert.Equal(400, partial.SensorPollIntervalMs);
        Assert.Equal(SettingsStore.MinSensorPollIntervalMs, SettingsPage.ApplyNumericEdits(original, sensorPollIntervalMs: 50).SensorPollIntervalMs);
        Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, SettingsPage.ApplyNumericEdits(original, sensorPollIntervalMs: 99999).SensorPollIntervalMs);
    }

    [Theory]
    [InlineData(nameof(SettingsPage.AlertCelsius), 60, 100, false)]
    [InlineData(nameof(SettingsPage.AlertSeconds), 10, 50, false)]
    [InlineData(nameof(SettingsPage.AutoBrightnessBattery), 40, 80, true)]
    [InlineData(nameof(SettingsPage.AutoBrightnessAc), 40, 80, true)]
    public void Rajada_de_40_passos_em_cada_controle_numerico_gera_apenas_um_salvamento_uma_sincronizacao_e_um_brilho(
        string controlName,
        int startValue,
        int endValue,
        bool expectsBrightnessWrite)
    {
        var current = new Settings(
            AlertCelsius: 60,
            AlertSeconds: 10,
            AutoBrightness: true,
            AutoBrightnessBattery: 40,
            AutoBrightnessAc: 40);
        int changeCalls = 0;
        int saveCalls = 0;
        int syncCalls = 0;
        int brightnessCalls = 0;
        var hotkeyStates = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>();

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                var previous = current;
                return TrayApp.ChangeSettingsCore(
                    previous,
                    edit,
                    (_, _) => true,
                    _ => true,
                    hotkeyStates,
                    installing: false,
                    currentUpdate: null,
                    currentUpdateState: UpdateUiState.Idle(),
                    trySave: next =>
                    {
                        saveCalls++;
                        current = next;
                        return true;
                    },
                    commitRuntime: (_, _, _, _) => { },
                    applyPostSave: (committed, _) =>
                    {
                        if (committed.AutoBrightness != previous.AutoBrightness
                            || committed.AutoBrightnessBattery != previous.AutoBrightnessBattery
                            || committed.AutoBrightnessAc != previous.AutoBrightnessAc)
                        {
                            brightnessCalls++;
                        }
                    },
                    syncViews: () =>
                    {
                        syncCalls++;
                        page!.Show(current, startup: false);
                    });
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        var control = ControlByName(page, controlName);
        Assert.Equal(startValue, (int)control.Value);

        for (int v = startValue + 1; v <= endValue; v++)
            control.Value = v;

        Assert.Equal(0, changeCalls);
        Assert.Equal(0, saveCalls);
        Assert.Equal(0, syncCalls);
        Assert.Equal(0, brightnessCalls);
        Assert.True(page.HasPendingNumericChanges);
        Assert.True(page.IsNumericDebounceTimerRunning);

        page.FlushNumericDebounceForTest();

        Assert.Equal(1, changeCalls);
        Assert.Equal(1, saveCalls);
        Assert.Equal(1, syncCalls);
        Assert.Equal(expectsBrightnessWrite ? 1 : 0, brightnessCalls);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
        Assert.Equal(endValue, (int)control.Value);
    }

    [Fact]
    public void Edicoes_em_multiplos_controles_numericos_sao_confirmadas_em_um_unico_lote()
    {
        var current = new Settings(AlertCelsius: 80, AlertSeconds: 20, AutoBrightnessBattery: 40, AutoBrightnessAc: 80);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 91;
        page.AlertSeconds.Value = 45;
        page.AutoBrightnessBattery.Value = 30;
        page.AutoBrightnessAc.Value = 85;

        Assert.Equal(0, changeCalls);
        Assert.True(page.HasPendingNumericChanges);

        page.FlushNumericDebounceForTest();

        Assert.Equal(1, changeCalls);
        Assert.Equal(91, current.AlertCelsius);
        Assert.Equal(45, current.AlertSeconds);
        Assert.Equal(30, current.AutoBrightnessBattery);
        Assert.Equal(85, current.AutoBrightnessAc);
        Assert.False(page.HasPendingNumericChanges);
    }

    [Fact]
    public void Previa_de_BrightnessStatus_atualiza_imediatamente_antes_do_debounce_e_resiste_a_ShowBrightnessStatus()
    {
        int changeCalls = 0;
        using var page = new SettingsPage(_ => { changeCalls++; return null; }, _ => { });
        page.Show(new Settings(AutoBrightnessBattery: 40, AutoBrightnessAc: 80), startup: false);

        page.AutoBrightnessBattery.Value = 35;
        page.AutoBrightnessAc.Value = 95;

        Assert.Equal(0, changeCalls);
        Assert.Contains("35%", page.BrightnessStatus.Text);
        Assert.Contains("95%", page.BrightnessStatus.Text);

        page.ShowBrightnessStatus(new BrightnessInfo(70, [0, 50, 70, 100]));

        Assert.Equal(0, changeCalls);
        Assert.Contains("70%", page.BrightnessStatus.Text);
        Assert.Contains("35%", page.BrightnessStatus.Text);
        Assert.Contains("95%", page.BrightnessStatus.Text);
    }

    [Fact]
    public void Controles_nao_numericos_continuam_imediatos_e_Show_preserva_edicao_numerica_pendente()
    {
        var current = new Settings(ShowPill: true, AlertCelsius: 80, AutoBrightnessBattery: 40, AutoBrightnessAc: 80);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 92;
        page.AutoBrightnessBattery.Value = 55;
        Assert.Equal(0, changeCalls);

        // Controle não-numérico dispara imediatamente e ressincroniza via Show sem apagar edições numéricas pendentes.
        page.Pill.Checked = false;

        Assert.Equal(1, changeCalls);
        Assert.False(current.ShowPill);
        Assert.Equal(80, current.AlertCelsius);
        Assert.Equal(40, current.AutoBrightnessBattery);
        Assert.Equal(92m, page.AlertCelsius.Value);
        Assert.Equal(55m, page.AutoBrightnessBattery.Value);
        Assert.Contains("55%", page.BrightnessStatus.Text);
        Assert.True(page.HasPendingNumericChanges);

        page.FlushNumericDebounceForTest();

        Assert.Equal(2, changeCalls);
        Assert.False(current.ShowPill);
        Assert.Equal(92, current.AlertCelsius);
        Assert.Equal(55, current.AutoBrightnessBattery);
        Assert.False(page.HasPendingNumericChanges);
    }

    [Theory]
    [InlineData(nameof(SettingsPage.AlertCelsius), 88)]
    [InlineData(nameof(SettingsPage.AlertSeconds), 35)]
    [InlineData(nameof(SettingsPage.AutoBrightnessBattery), 25)]
    [InlineData(nameof(SettingsPage.AutoBrightnessAc), 92)]
    public void Leave_do_controle_numerico_confirma_edicao_imediatamente(string controlName, int targetValue)
    {
        var current = new Settings(AlertCelsius: 80, AlertSeconds: 20, AutoBrightnessBattery: 40, AutoBrightnessAc: 80);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        var control = ControlByName(page, controlName);
        control.Value = targetValue;
        Assert.Equal(0, changeCalls);
        Assert.True(page.HasPendingNumericChanges);

        TriggerLeave(control);

        Assert.Equal(1, changeCalls);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
        Assert.Equal(targetValue, (int)control.Value);
    }

    [Fact]
    public void Ocultar_SettingsPage_confirma_edicoes_pendentes_imediatamente()
    {
        var current = new Settings(AlertCelsius: 80, AlertSeconds: 20);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 93;
        page.AlertSeconds.Value = 45;
        Assert.Equal(0, changeCalls);

        page.Visible = false;

        Assert.Equal(1, changeCalls);
        Assert.Equal(93, current.AlertCelsius);
        Assert.Equal(45, current.AlertSeconds);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
    }

    [Fact]
    public void ExportSettingsClick_confirma_edicoes_pendentes_antes_de_exportar()
    {
        var current = new Settings(AlertCelsius: 80, AutoBrightnessAc: 80);
        int changeCalls = 0;
        Settings? exportedSnapshot = null;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { },
            exportSettings: _ =>
            {
                exportedSnapshot = current;
                return new SettingsBackupResult(true, "Exportado.");
            },
            pickExportPath: () => "backup.json");
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 91;
        page.AutoBrightnessAc.Value = 72;
        Assert.Equal(0, changeCalls);

        page.ExportSettingsClick();

        Assert.Equal(1, changeCalls);
        Assert.NotNull(exportedSnapshot);
        Assert.Equal(91, exportedSnapshot!.AlertCelsius);
        Assert.Equal(72, exportedSnapshot.AutoBrightnessAc);
        Assert.False(page.HasPendingNumericChanges);
    }

    [Fact]
    public void ImportSettingsClick_descarta_edicoes_pendentes_e_impede_tick_tardio_de_sobrescrever_importacao()
    {
        var current = new Settings(AlertCelsius: 80, AutoBrightnessBattery: 40);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { },
            importSettings: _ =>
            {
                current = current with { AlertCelsius = 78, AutoBrightnessBattery = 50 };
                page!.Show(current, startup: false);
                return new SettingsImportResult(true, "Importado.");
            },
            pickImportPath: () => "backup.json");
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 99;
        page.AutoBrightnessBattery.Value = 15;
        Assert.True(page.HasPendingNumericChanges);
        Assert.True(page.IsNumericDebounceTimerRunning);

        page.ImportSettingsClick();

        Assert.Equal(0, changeCalls);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
        Assert.Equal(78m, page.AlertCelsius.Value);
        Assert.Equal(50m, page.AutoBrightnessBattery.Value);

        // Tick tardio não sobrescreve os valores importados.
        page.FlushNumericDebounceForTest();

        Assert.Equal(0, changeCalls);
        Assert.Equal(78, current.AlertCelsius);
        Assert.Equal(50, current.AutoBrightnessBattery);
    }

    [Fact]
    public void Dispose_confirma_edicoes_pendentes_descarta_timer_e_nao_lanca_ObjectDisposedException()
    {
        var current = new Settings(AlertCelsius: 80);
        int changeCalls = 0;

        var page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                return null;
            },
            _ => { });
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 88;
        Assert.Equal(0, changeCalls);
        Assert.True(page.IsNumericDebounceTimerRunning);

        page.Dispose();

        Assert.Equal(1, changeCalls);
        Assert.Equal(88, current.AlertCelsius);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);

        // Chamadas após Dispose não lançam ObjectDisposedException nem duplicam salvamentos.
        page.FlushNumericDebounceForTest();
        page.FlushPendingNumericChanges();
        page.CancelPendingNumericChanges();
        page.Dispose();

        Assert.Equal(1, changeCalls);
    }

    [Fact]
    public void Falha_ao_salvar_no_flush_reverte_controles_numericos_e_limpa_pendencia()
    {
        var current = new Settings(AlertCelsius: 85, AutoBrightnessBattery: 40, AutoBrightnessAc: 80);
        int saveAttempts = 0;
        var hotkeyStates = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>();

        SettingsPage? page = null;
        page = new SettingsPage(
            edit => TrayApp.ChangeSettingsCore(
                current,
                edit,
                (_, _) => true,
                _ => true,
                hotkeyStates,
                installing: false,
                currentUpdate: null,
                currentUpdateState: UpdateUiState.Idle(),
                trySave: _ =>
                {
                    saveAttempts++;
                    return false;
                },
                commitRuntime: (_, _, _, _) => { },
                applyPostSave: (_, _) => { },
                syncViews: () => page!.Show(current, startup: false)),
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        page.AlertCelsius.Value = 96;
        page.AutoBrightnessBattery.Value = 25;
        Assert.Contains("25%", page.BrightnessStatus.Text);

        page.FlushNumericDebounceForTest();

        Assert.Equal(1, saveAttempts);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
        Assert.Equal(85m, page.AlertCelsius.Value);
        Assert.Equal(40m, page.AutoBrightnessBattery.Value);
        Assert.Contains("40%", page.BrightnessStatus.Text);
    }

    [Fact]
    public void SensorPollIntervalMs_usa_debounce_salva_no_Leave_e_restaura_padrao_imediatamente()
    {
        var current = new Settings(SensorPollIntervalMs: 1000);
        int changeCalls = 0;

        SettingsPage? page = null;
        page = new SettingsPage(
            edit =>
            {
                changeCalls++;
                current = edit(current);
                page!.Show(current, startup: false);
                return null;
            },
            _ => { });
        using var _ = page;
        page.Show(current, startup: false);

        Assert.Equal(SettingsStore.MinSensorPollIntervalMs, (int)page.SensorPollIntervalMs.Minimum);
        Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, (int)page.SensorPollIntervalMs.Maximum);
        Assert.Equal(100m, page.SensorPollIntervalMs.Increment);
        Assert.Equal(1000m, page.SensorPollIntervalMs.Value);

        // Rajada de passos fica pendente no debounce e não perde o valor em Show().
        page.SensorPollIntervalMs.Value = 500;
        page.SensorPollIntervalMs.Value = 400;
        page.SensorPollIntervalMs.Value = 300;
        Assert.Equal(0, changeCalls);
        Assert.True(page.HasPendingNumericChanges);
        Assert.True(page.IsNumericDebounceTimerRunning);

        page.Show(current, startup: false);
        Assert.Equal(300m, page.SensorPollIntervalMs.Value);

        // Leave confirma imediatamente em uma única chamada.
        TriggerLeave(page.SensorPollIntervalMs);
        Assert.Equal(1, changeCalls);
        Assert.Equal(300, current.SensorPollIntervalMs);
        Assert.False(page.HasPendingNumericChanges);

        // Edição pendente cancelada pelo botão Padrão restaura 1000 ms imediatamente.
        page.SensorPollIntervalMs.Value = 2500;
        Assert.True(page.HasPendingNumericChanges);
        page.SensorPollIntervalReset.PerformClick();

        Assert.Equal(2, changeCalls);
        Assert.Equal(SettingsStore.DefaultSensorPollIntervalMs, current.SensorPollIntervalMs);
        Assert.Equal(1000m, page.SensorPollIntervalMs.Value);
        Assert.False(page.HasPendingNumericChanges);
        Assert.False(page.IsNumericDebounceTimerRunning);
    }
}
