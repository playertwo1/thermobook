using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class BackgroundTimersTests
{
    [Fact]
    public void Politica_pausa_timers_quando_recursos_estao_desligados()
    {
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: null)));
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: false, Programs: [new("ffmpeg", "Frio")]))));
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: true, Programs: []))));
        Assert.True(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: true, Programs: [new("ffmpeg", "Frio")]))));

        Assert.Equal((Timeout.Infinite, Timeout.Infinite), BackgroundTimers.Schedule(false, 0, 5000));
        Assert.Equal((0, 5000), BackgroundTimers.Schedule(true, 0, 5000));
        Assert.Equal((Timeout.Infinite, Timeout.Infinite), BackgroundTimers.Schedule(false, 1000, 1000));
        Assert.Equal((1000, 1000), BackgroundTimers.Schedule(true, 1000, 1000));
    }

    [Fact]
    public void Apply_pausa_e_retoma_timer_real_somente_quando_estado_muda()
    {
        int ticks = 0;
        using var fired = new ManualResetEventSlim(false);
        bool active = false;
        var (due, period) = BackgroundTimers.Schedule(active, 0, 25);
        using var timer = new System.Threading.Timer(_ =>
        {
            Interlocked.Increment(ref ticks);
            fired.Set();
        }, null, due, period);

        Thread.Sleep(60);
        Assert.Equal(0, Volatile.Read(ref ticks));

        Assert.False(BackgroundTimers.Apply(timer, ref active, enabled: false, 0, 25));
        Assert.True(BackgroundTimers.Apply(timer, ref active, enabled: true, 0, 25));
        Assert.True(fired.Wait(10_000)); // folga para runner de CI com thread pool ocupado
        Assert.True(Volatile.Read(ref ticks) >= 1);

        Assert.True(BackgroundTimers.Apply(timer, ref active, enabled: false, 0, 25));
        Thread.Sleep(40);
        int pausedCount = Volatile.Read(ref ticks);
        Thread.Sleep(80);
        Assert.Equal(pausedCount, Volatile.Read(ref ticks));
    }

    [Fact]
    public async Task DrainAll_drena_timer_de_historico_antes_do_Flush_sem_gravacoes_tardias()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "drain-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var history = new HistoryWriter(dir);
            var sampleTime = new DateTime(2026, 11, 18, 12, 30, 0);
            int exiting = 0;
            int busy = 0;
            int writesAfterFlush = 0;
            int flushed = 0;
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            using var drainStarted = new ManualResetEventSlim(false);

            var timer = new System.Threading.Timer(_ =>
            {
                if (Volatile.Read(ref exiting) != 0) return;
                if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
                try
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(15));
                    if (Volatile.Read(ref flushed) != 0)
                        Interlocked.Increment(ref writesAfterFlush);
                    history.Add(sampleTime, new HistorySample(65, 30, 15, double.NaN, 50, "Eficiência"));
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
            }, null, 0, 10);

            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

                // Inicia a drenagem em thread dedicada enquanto o callback ainda está em execução;
                // evita starvation do thread pool no CI e garante que ela só termina após o callback concluir.
                Interlocked.Exchange(ref exiting, 1);
                var drainTask = Task.Factory.StartNew(() =>
                {
                    drainStarted.Set();
                    return BackgroundTimers.DrainAll([timer], [], totalTimeoutMs: 10_000);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
                Thread.Sleep(50);
                Assert.False(drainTask.IsCompleted);

                release.Set();
                Assert.True(await drainTask.WaitAsync(TimeSpan.FromSeconds(10)));

                Interlocked.Exchange(ref flushed, 1);
                history.Flush();
                Thread.Sleep(60);

                Assert.Equal(0, Volatile.Read(ref writesAfterFlush));
                var lines = File.ReadAllLines(history.PathFor(sampleTime));
                Assert.Equal(2, lines.Length); // cabeçalho + 1 minuto fechado no Flush
                Assert.StartsWith("2026-11-18 12:30;65,0;", lines[1]);
            }
            finally
            {
                release.Set();
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task DrainAll_drena_wait_handle_e_respeita_orcamento_quando_callback_trava()
    {
        using var signal = new AutoResetEvent(false);
        using var waitEntered = new ManualResetEventSlim(false);
        using var waitRelease = new ManualResetEventSlim(false);
        using var drainStarted = new ManualResetEventSlim(false);
        var registered = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            waitEntered.Set();
            waitRelease.Wait(TimeSpan.FromSeconds(15));
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        try
        {
            signal.Set();
            Assert.True(waitEntered.Wait(TimeSpan.FromSeconds(10)));

            // Thread dedicada + espera síncrona: evita que starvation do thread pool no CI
            // atrase a retomada de Task.Delay além do orçamento do DrainAll.
            var drainOkTask = Task.Factory.StartNew(() =>
            {
                drainStarted.Set();
                return BackgroundTimers.DrainAll([], [registered], totalTimeoutMs: 10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(40);
            Assert.False(drainOkTask.IsCompleted);
            waitRelease.Set();
            Assert.True(await drainOkTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            waitRelease.Set();
        }

        // Callback travado além do orçamento retorna false dentro do limite sem travar nem lançar exceção ao terminar depois.
        using var stuckEntered = new ManualResetEventSlim(false);
        using var stuckRelease = new ManualResetEventSlim(false);
        var stuckTimer = new System.Threading.Timer(_ =>
        {
            stuckEntered.Set();
            stuckRelease.Wait(TimeSpan.FromSeconds(15));
        }, null, 0, Timeout.Infinite);

        try
        {
            Assert.True(stuckEntered.Wait(TimeSpan.FromSeconds(10)));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool drained = BackgroundTimers.DrainAll([stuckTimer], [], totalTimeoutMs: 120);
            sw.Stop();

            Assert.False(drained);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"DrainAll ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            stuckRelease.Set();
        }
    }

    [Fact]
    public void UiTickScheduler_bloqueia_polls_ocultos_e_usa_tempo_decorrido()
    {
        var scheduler = new UiTickScheduler(initialTickMs: 1000);

        // Oculto: nunca dispara RefreshPowerState nem FullscreenGuard com ShowPill = false.
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: false, nowMs: 1000 + 60_000));
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 1000 + 60_000));

        // Visível: RefreshPowerState respeita 5000 ms por tempo decorrido e MarkPowerRefreshed reinicia a janela.
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 5999));
        Assert.True(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 6000));
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 10999));
        scheduler.MarkPowerRefreshed(nowMs: 8000);
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 12999));
        Assert.True(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 13000));

        // ShowPill = true: FullscreenGuard respeita 2000 ms tanto em ticks de 1000 ms quanto de 2000 ms.
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 2000));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 3000));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 5000));
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 6000));
    }

    [Fact]
    public async Task DrainAll_drena_timers_restantes_sem_timer_de_historico()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var drainStarted = new ManualResetEventSlim(false);
        var processTimer = new System.Threading.Timer(_ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        }, null, 0, Timeout.Infinite);
        var updateTimer = new System.Threading.Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);

        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var drainTask = Task.Factory.StartNew(() =>
            {
                drainStarted.Set();
                return BackgroundTimers.DrainAll([processTimer, updateTimer], [], totalTimeoutMs: 10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(40);
            Assert.False(drainTask.IsCompleted);
            release.Set();
            Assert.True(await drainTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task RunUpdateCheckAsync_cancela_no_encerramento_e_drena_sem_notificar_nem_lancar()
    {
        using var shutdown = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(false);
        int exiting = 0;
        int notified = 0;

        var checkTask = TrayApp.RunUpdateCheckAsync(
            isExiting: () => Volatile.Read(ref exiting) != 0,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: async (_, token) =>
            {
                started.Set();
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                return UpdateCheckResult.UpToDate();
            },
            onChecked: _ => Interlocked.Increment(ref notified));

        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

        Interlocked.Exchange(ref exiting, 1);
        shutdown.Cancel();

        Assert.True(TrayApp.WaitTask(checkTask, 10_000));
        await checkTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, Volatile.Read(ref notified));
    }

    [Fact]
    public async Task RunUpdateCheckAsync_tolera_shutdown_ja_descartado_ao_sair()
    {
        var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        shutdown.Dispose();

        // Simula a corrida: passa pelo primeiro isExiting() como falso e, ao ler shutdown.Token, já está saindo.
        int checks = 0;
        int calledCheck = 0;
        int notified = 0;

        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => Interlocked.Increment(ref checks) > 1,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: (_, _) =>
            {
                Interlocked.Increment(ref calledCheck);
                return Task.FromResult(UpdateCheckResult.UpToDate());
            },
            onChecked: _ => Interlocked.Increment(ref notified));

        Assert.Equal(0, calledCheck);
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task RunUpdateCheckAsync_manual_ignora_cooldown_e_CheckUpdates_desligado_e_sinaliza_checking()
    {
        using var shutdown = new CancellationTokenSource();
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var recente = new Settings(CheckUpdates: false, LastUpdateCheck: agora.AddMinutes(-5));
        int checking = 0, chamou = 0;
        UpdateCheckResult? recebido = null;

        // Automático com CheckUpdates = false não faz chamada de rede.
        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => false,
            shutdown: shutdown,
            getSettings: () => recente,
            isInstalling: () => false,
            checkAsync: (_, _) => { chamou++; return Task.FromResult(UpdateCheckResult.UpToDate()); },
            onChecked: r => recebido = r,
            now: agora,
            manual: false,
            onChecking: () => checking++);
        Assert.Equal(0, checking);
        Assert.Equal(0, chamou);
        Assert.Null(recebido);

        // Manual ignora CheckUpdates = false e cooldown de 24 h.
        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => false,
            shutdown: shutdown,
            getSettings: () => recente,
            isInstalling: () => false,
            checkAsync: (_, _) => { chamou++; return Task.FromResult(UpdateCheckResult.UpToDate()); },
            onChecked: r => recebido = r,
            now: agora,
            manual: true,
            onChecking: () => checking++);
        Assert.Equal(1, checking);
        Assert.Equal(1, chamou);
        Assert.Equal(UpdateCheckStatus.UpToDate, recebido?.Status);
    }

    [Fact]
    public void ApplyUpdateCheckResult_preserva_LastUpdateCheck_em_falha_e_atualiza_em_sucesso()
    {
        var anterior = new DateTime(2026, 11, 17, 10, 0, 0);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var settings = new Settings(CheckUpdates: true, LastUpdateCheck: anterior);

        var falha = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Failed("Sem conexão."), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.False(falha.SettingsChanged);
        Assert.Equal(anterior, falha.NextSettings.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.CheckFailed, falha.UiState.Kind);
        Assert.Equal("Sem conexão.", falha.UiState.Error);
        Assert.False(falha.NotifyBalloon);

        var emDia = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.UpToDate(), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.True(emDia.SettingsChanged);
        Assert.Equal(agora, emDia.NextSettings.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.UpToDate, emDia.UiState.Kind);
        Assert.Equal(agora, emDia.UiState.CheckedAt);
        Assert.Null(emDia.NextUpdate);

        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", "ThermoBook-Setup-0.3.0.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.3.0");
        var disponivel = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Available(info), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.True(disponivel.SettingsChanged);
        Assert.Equal(agora, disponivel.NextSettings.LastUpdateCheck);
        Assert.Equal("v0.3.0", disponivel.NextSettings.NotifiedVersion);
        Assert.Equal(UpdateUiKind.Available, disponivel.UiState.Kind);
        Assert.Equal(info, disponivel.NextUpdate);
        Assert.True(disponivel.NotifyBalloon);

        var falhaComUpdateConhecido = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Failed("Sem conexão."), agora, "0.2.0", manual: true, currentUpdate: info);
        Assert.False(falhaComUpdateConhecido.SettingsChanged);
        Assert.Equal(anterior, falhaComUpdateConhecido.NextSettings.LastUpdateCheck);
        Assert.Equal(info, falhaComUpdateConhecido.NextUpdate);
        Assert.Equal(UpdateUiKind.CheckFailed, falhaComUpdateConhecido.UiState.Kind);
        Assert.Equal("Sem conexão.", falhaComUpdateConhecido.UiState.Error);
        Assert.Equal(info, falhaComUpdateConhecido.UiState.Info);
        Assert.False(falhaComUpdateConhecido.NotifyBalloon);
    }

    [Fact]
    public void PrepareUpdateSettingsChange_limpa_LastUpdateCheck_e_cache_e_dispara_verificacao_ao_alternar()
    {
        var quando = new DateTime(2026, 11, 18, 10, 0, 0);
        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", "ThermoBook-Setup-0.3.0.exe", 10, null, "x");
        var ligado = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: quando);

        // Desligar CheckUpdates limpa LastUpdateCheck e cache, mostra Disabled e não chama rede.
        var desligou = TrayApp.PrepareUpdateSettingsChange(ligado, ligado with { CheckUpdates = false }, installing: false, info, UpdateUiState.Available(info));
        Assert.Null(desligou.AdjustedNext.LastUpdateCheck);
        Assert.Null(desligou.NextUpdate);
        Assert.Equal(UpdateUiKind.Disabled, desligou.NextUiState.Kind);
        Assert.False(desligou.TriggerCheck);

        // Ligar CheckUpdates limpa LastUpdateCheck e dispara nova verificação.
        var desligado = new Settings(CheckUpdates: false, UpdateBeta: false, LastUpdateCheck: quando);
        var religou = TrayApp.PrepareUpdateSettingsChange(desligado, desligado with { CheckUpdates = true }, installing: false, null, UpdateUiState.Disabled());
        Assert.Null(religou.AdjustedNext.LastUpdateCheck);
        Assert.True(religou.TriggerCheck);

        // Alternar UpdateBeta com CheckUpdates ligado limpa cache e dispara verificação.
        var trocouCanal = TrayApp.PrepareUpdateSettingsChange(ligado, ligado with { UpdateBeta = true }, installing: false, info, UpdateUiState.Available(info));
        Assert.Null(trocouCanal.AdjustedNext.LastUpdateCheck);
        Assert.Null(trocouCanal.NextUpdate);
        Assert.True(trocouCanal.TriggerCheck);

        // Alternar UpdateBeta com CheckUpdates desligado não dispara chamada de rede.
        var betaDesligado = TrayApp.PrepareUpdateSettingsChange(desligado, desligado with { UpdateBeta = true }, installing: false, null, UpdateUiState.Disabled());
        Assert.Null(betaDesligado.AdjustedNext.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.Disabled, betaDesligado.NextUiState.Kind);
        Assert.False(betaDesligado.TriggerCheck);
    }

    private sealed class UpdateCheckTestState
    {
        public readonly object Lock = new();
        public Task ActiveTask = Task.CompletedTask;
        public long Generation;
        public CancellationTokenSource? ActiveCts;
    }

    [Fact]
    public async Task UpdateCheck_desligar_CheckUpdates_no_meio_cancela_verificacao_e_preserva_estado_Disabled()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        int onCheckedCalls = 0;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        bool startedFirst = TrayApp.TryStartUpdateCheck(
            state.Lock,
            ref state.ActiveTask,
            ref state.Generation,
            ref state.ActiveCts,
            isBlocked: () => false,
            supersede: false,
            startCheck: (gen, checkCts) => RunTrackedAsync(
                state,
                checkCts,
                () => TrayApp.RunUpdateCheckAsync(
                    isExiting: () => false,
                    shutdown: shutdown,
                    getSettings: () => settings,
                    isInstalling: () => false,
                    checkAsync: async (_, token) =>
                    {
                        started.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            canceled.TrySetResult();
                            throw;
                        }
                        return UpdateCheckResult.UpToDate();
                    },
                    onChecked: _ => Interlocked.Increment(ref onCheckedCalls),
                    manual: false,
                    checkToken: checkCts.Token)));

        Assert.True(startedFirst);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Usuário desliga CheckUpdates enquanto a requisição está em andamento.
        long invalidatedGen = TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { CheckUpdates = false }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await state.ActiveTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, invalidatedGen);
        Assert.Null(state.ActiveCts);
        Assert.Equal(0, Volatile.Read(ref onCheckedCalls));
        Assert.False(change.TriggerCheck);
        Assert.Equal(UpdateUiKind.Disabled, uiState.Kind);
        Assert.Null(currentUpdate);
        Assert.Null(settings.LastUpdateCheck);
    }

    [Fact]
    public async Task UpdateCheck_alternar_UpdateBeta_no_meio_cancela_anterior_e_executa_nova_verificacao()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        var betaInfo = new UpdateInfo(AppVersion.Parse("0.4.0-beta.1")!, "v0.4.0-beta.1",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0-beta.1/ThermoBook-Setup-0.4.0-beta.1.exe",
            "ThermoBook-Setup-0.4.0-beta.1.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0-beta.1");

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedBetaFlags = new List<bool>();

        Task StartCheck(bool manual, long gen, CancellationTokenSource checkCts) => RunTrackedAsync(
            state,
            checkCts,
            () => TrayApp.RunUpdateCheckAsync(
                isExiting: () => false,
                shutdown: shutdown,
                getSettings: () => settings,
                isInstalling: () => false,
                checkAsync: async (s, token) =>
                {
                    lock (checkedBetaFlags) checkedBetaFlags.Add(s.UpdateBeta);
                    if (!s.UpdateBeta)
                    {
                        firstStarted.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            firstCanceled.TrySetResult();
                            throw;
                        }
                    }
                    return UpdateCheckResult.Available(betaInfo);
                },
                onChecked: result =>
                {
                    if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                    var applied = TrayApp.ApplyUpdateCheckResult(settings, result, new DateTime(2026, 11, 18, 12, 0, 0), "0.3.0", manual, currentUpdate);
                    currentUpdate = applied.NextUpdate;
                    uiState = applied.UiState;
                    if (applied.SettingsChanged) settings = applied.NextSettings;
                },
                manual: manual,
                checkToken: checkCts.Token));

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        var firstTask = state.ActiveTask;
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Usuário liga UpdateBeta no meio da busca estável: invalida a anterior e dispara nova com supersede.
        TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { UpdateBeta = true }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;
        Assert.True(change.TriggerCheck);

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: true, (g, c) => StartCheck(false, g, c)));
        var secondTask = state.ActiveTask;

        await firstCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([false, true], checkedBetaFlags);
        Assert.Equal(UpdateUiKind.Available, uiState.Kind);
        Assert.Equal(betaInfo, currentUpdate);
        Assert.NotNull(settings.LastUpdateCheck);
        Assert.Null(state.ActiveCts);
    }

    [Fact]
    public async Task UpdateCheck_manual_substitui_automatica_em_andamento_enquanto_timer_nao_sobrepoe()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        var autoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var autoCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var appliedResults = new List<(bool Manual, UpdateCheckStatus Status)>();

        Task StartCheck(bool manual, long gen, CancellationTokenSource checkCts) => RunTrackedAsync(
            state,
            checkCts,
            () => TrayApp.RunUpdateCheckAsync(
                isExiting: () => false,
                shutdown: shutdown,
                getSettings: () => settings,
                isInstalling: () => false,
                checkAsync: async (_, token) =>
                {
                    if (!manual)
                    {
                        autoStarted.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            autoCanceled.TrySetResult();
                            throw;
                        }
                    }
                    return UpdateCheckResult.UpToDate();
                },
                onChecked: result =>
                {
                    if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                    appliedResults.Add((manual, result.Status));
                },
                manual: manual,
                checkToken: checkCts.Token));

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        var autoTask = state.ActiveTask;
        long genAfterAuto = Interlocked.Read(ref state.Generation);
        await autoStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Timer horário (supersede: false) não interrompe nem avança geração enquanto uma busca está rodando.
        Assert.False(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        Assert.Equal(genAfterAuto, Interlocked.Read(ref state.Generation));

        // Clique manual (supersede: true) cancela a busca automática e conclui imediatamente.
        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: true, (g, c) => StartCheck(true, g, c)));
        var manualTask = state.ActiveTask;

        await autoCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(autoTask, manualTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(appliedResults);
        Assert.Equal((true, UpdateCheckStatus.UpToDate), appliedResults[0]);
        Assert.Null(state.ActiveCts);
    }

    [Fact]
    public async Task UpdateCheck_ignora_callbacks_enfileirados_antes_do_cancelamento()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        bool balloonShown = false;
        var uiQueue = new List<Action>();

        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");

        // Simula uma verificação que enfileira OnUpdateChecking e OnUpdateChecked na UI antes de ser invalidada.
        Assert.True(TrayApp.TryStartUpdateCheck(
            state.Lock,
            ref state.ActiveTask,
            ref state.Generation,
            ref state.ActiveCts,
            isBlocked: () => false,
            supersede: false,
            startCheck: (gen, checkCts) => RunTrackedAsync(
                state,
                checkCts,
                () => TrayApp.RunUpdateCheckAsync(
                    isExiting: () => false,
                    shutdown: shutdown,
                    getSettings: () => settings,
                    isInstalling: () => false,
                    checkAsync: (_, _) => Task.FromResult(UpdateCheckResult.Available(info)),
                    onChecking: () => uiQueue.Add(() =>
                    {
                        if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                        uiState = UpdateUiState.Checking();
                    }),
                    onChecked: result => uiQueue.Add(() =>
                    {
                        if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                        var applied = TrayApp.ApplyUpdateCheckResult(settings, result, new DateTime(2026, 11, 18, 12, 0, 0), "0.3.0", manual: false, currentUpdate);
                        currentUpdate = applied.NextUpdate;
                        uiState = applied.UiState;
                        if (applied.SettingsChanged) settings = applied.NextSettings;
                        if (applied.NotifyBalloon) balloonShown = true;
                    }),
                    manual: false,
                    checkToken: checkCts.Token))));

        await state.ActiveTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, uiQueue.Count);

        // Antes dos callbacks rodarem na thread da UI, o usuário desliga CheckUpdates.
        TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { CheckUpdates = false }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;

        // Agora a fila da UI drena os callbacks obsoletos: ambos devem ser descartados pela geração.
        foreach (var callback in uiQueue) callback();

        Assert.Equal(UpdateUiKind.Disabled, uiState.Kind);
        Assert.Null(currentUpdate);
        Assert.Null(settings.LastUpdateCheck);
        Assert.False(balloonShown);
    }

    [Fact]
    public async Task RunUpdateCheckAsync_tolera_shutdown_descartado_com_checkToken_ativo()
    {
        var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        shutdown.Dispose();
        using var checkCts = new CancellationTokenSource();

        int checks = 0;
        int calledCheck = 0;

        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => Interlocked.Increment(ref checks) > 1,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: (_, _) =>
            {
                Interlocked.Increment(ref calledCheck);
                return Task.FromResult(UpdateCheckResult.UpToDate());
            },
            onChecked: _ => { },
            checkToken: checkCts.Token);

        Assert.Equal(0, calledCheck);
    }

    private static async Task RunTrackedAsync(
        UpdateCheckTestState state,
        CancellationTokenSource checkCts,
        Func<Task> body)
    {
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            TrayApp.ReleaseUpdateCheckCts(state.Lock, ref state.ActiveCts, checkCts);
        }
    }

    [Fact]
    public void InitialUpdateState_mostra_Idle_antes_da_primeira_verificacao_e_Disabled_quando_desligado()
    {
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.Equal(UpdateUiKind.Idle, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: null), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.Idle, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: agora.AddDays(-2)), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.UpToDate, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: agora.AddHours(-2)), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.Disabled, TrayApp.InitialUpdateState(new Settings(CheckUpdates: false, LastUpdateCheck: null), agora, "0.2.0").Kind);
    }

    [Fact]
    public void WaitTask_e_ShouldDisposeShutdown_respeitam_orcamento_e_instalacao_ativa()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool drained = TrayApp.WaitTask(tcs.Task, timeoutMs: 80);
        sw.Stop();

        Assert.False(drained);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"WaitTask ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");

        tcs.SetResult();
        Assert.True(TrayApp.WaitTask(tcs.Task, timeoutMs: 2000));

        Assert.True(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: false, updateCheckDrained: true, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: false, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: false));
    }

    [Fact]
    public async Task RunInstallUpdateAsync_bloqueia_reentrancia_na_confirmacao_e_preserva_update_nas_configuracoes()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        bool installing = false;
        int confirmCalls = 0, downloadCalls = 0;
        List<bool> refreshStates = [];
        UpdateInfo? updateAfterSettingsChange = null;

        await TrayApp.RunInstallUpdateAsync(
            info,
            isExiting: () => false,
            getInstalling: () => installing,
            setInstalling: v => installing = v,
            refreshUi: () => refreshStates.Add(installing),
            confirm: () =>
            {
                confirmCalls++;
                Assert.True(installing);

                // Tentativa reentrante enquanto o diálogo modal está aberto retorna imediatamente.
                var reentrant = TrayApp.RunInstallUpdateAsync(
                    info,
                    isExiting: () => false,
                    getInstalling: () => installing,
                    setInstalling: v => installing = v,
                    refreshUi: () => refreshStates.Add(installing),
                    confirm: () => { confirmCalls++; return true; },
                    getShutdownToken: () => CancellationToken.None,
                    onDownloadStart: () => { },
                    downloadAsync: (_, _) => { downloadCalls++; return Task.FromResult(new DownloadResult(null, "erro")); },
                    startInstaller: _ => true,
                    onExit: () => { },
                    onError: _ => { });
                Assert.True(reentrant.IsCompletedSuccessfully);

                // Troca de configurações durante a confirmação observa installing == true e preserva _update.
                var prev = new Settings(CheckUpdates: true, UpdateBeta: false);
                var change = TrayApp.PrepareUpdateSettingsChange(prev, prev with { CheckUpdates = false }, installing, info, UpdateUiState.Available(info));
                updateAfterSettingsChange = change.NextUpdate;

                return false; // usuário cancela o diálogo
            },
            getShutdownToken: () => CancellationToken.None,
            onDownloadStart: () => { },
            downloadAsync: (_, _) => { downloadCalls++; return Task.FromResult(new DownloadResult(null, "erro")); },
            startInstaller: _ => true,
            onExit: () => { },
            onError: _ => { });

        Assert.Equal(1, confirmCalls);
        Assert.Equal(0, downloadCalls);
        Assert.Same(info, updateAfterSettingsChange);
        Assert.False(installing);
        Assert.Equal([true, false], refreshStates);
    }

    [Fact]
    public async Task RunInstallUpdateAsync_drena_no_encerramento_e_permite_descartar_shutdown()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var shutdown = new CancellationTokenSource();
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool exiting = false, installing = false, onExitCalled = false, onErrorCalled = false;

        var installTask = TrayApp.RunInstallUpdateAsync(
            info,
            isExiting: () => exiting,
            getInstalling: () => installing,
            setInstalling: v => installing = v,
            refreshUi: () => { },
            confirm: () => true,
            getShutdownToken: () => shutdown.Token,
            onDownloadStart: () => { },
            downloadAsync: async (_, token) =>
            {
                downloadStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new DownloadResult(null, "cancelado");
            },
            startInstaller: _ => true,
            onExit: () => onExitCalled = true,
            onError: _ => onErrorCalled = true);

        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        exiting = true;
        shutdown.Cancel();

        bool installDrained = TrayApp.WaitTask(installTask, BackgroundTimers.ShutdownDrainTimeoutMs);
        Assert.True(installDrained);
        Assert.True(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: installDrained));
        Assert.False(installing);
        Assert.False(onExitCalled);
        Assert.False(onErrorCalled);
    }

    [Fact]
    public void SettingsPage_ShowUpdate_desabilita_e_reabilita_botoes_conforme_installing()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var pagina = new SettingsPage(_ => null, _ => { });

        pagina.ShowUpdate(UpdateUiState.Available(info), installing: true);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.False(pagina.CheckNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.Available(info), installing: false);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.True(pagina.CheckNow.Enabled);
    }

    [Fact]
    public void SettingsPage_ShowUpdate_usa_fallbacks_e_mantem_progresso_visivel_em_downloading()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var pagina = new SettingsPage(_ => null, _ => { });

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.Available));
        Assert.Equal("Nova versão disponível.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.False(pagina.UpdateProgress.Visible);
        Assert.Equal(0, pagina.UpdateProgress.Percent);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.CheckFailed, Error: "   "));
        Assert.Equal("Não foi possível verificar atualizações.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.InstallFailed, Error: "\t "));
        Assert.Equal("Não foi possível instalar a atualização.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.Downloading, ProgressPercent: 25));
        Assert.Equal("Baixando atualização... 25%", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(25, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 25%...", pagina.UpdateNow.Text);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        int visibleChanges = 0;
        pagina.UpdateProgress.VisibleChanged += (_, _) => visibleChanges++;
        pagina.ShowUpdate(UpdateUiState.Downloading(info, 80));
        Assert.Equal(0, visibleChanges);
        Assert.Equal("Versão 0.4.0 disponível · Baixando atualização... 80%", pagina.UpdateStatus.Text);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(80, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 80%...", pagina.UpdateNow.Text);

        // Valor desconhecido não lança exceção nem altera os controles atuais.
        pagina.ShowUpdate(new UpdateUiState((UpdateUiKind)999));
        Assert.Equal("Versão 0.4.0 disponível · Baixando atualização... 80%", pagina.UpdateStatus.Text);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(80, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 80%...", pagina.UpdateNow.Text);
    }
}
