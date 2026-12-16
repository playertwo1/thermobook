using System.Diagnostics;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Ícone na bandeja com a temperatura, menu de perfis, painel e alerta de temperatura.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string SamsungSettingsPackage = "SAMSUNGELECTRONICSCO.LTD.SamsungSettings1.5_3c1yjt4zspk6g";

    private readonly SettingsStore _store;
    private volatile Settings _settings;
    private readonly SensorService _sensors = new();
    private readonly StartupService _startup = new();
    private TempAlert _alert;
    private readonly MainForm _panel;
    private readonly SettingsPage _settingsPage;
    private readonly ToolStripMenuItem _pillItem, _startupItem, _autoCoolItem, _autoModeItem;
    private readonly RegisteredWaitHandle _openPanelWait;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly Font _menuBoldFont;
    private readonly ToolStripMenuItem _status;
    private readonly Dictionary<PowerMode, ToolStripMenuItem> _profileItems = [];
    private readonly ToolStripMenuItem _background;
    private readonly PillForm _pill = new();
    private readonly PillFlyout _flyout;
    private readonly QuickPanel _quick;
    private readonly ModeStore _modeState = new();
    private bool _fullscreenApp;
    private readonly PlanWatcher _planWatcher;
    private readonly HotkeyWindow _hotkeyWindow;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = SensorService.ActivePollIntervalMs };
    private Icon _icon;
    private double? _shownTemp;
    private string? _shownStatus;
    private string? _shownTip;
    private string _profileLabel = "?";
    private uint? _turbo;
    private readonly UiTickScheduler _tickScheduler = new(Environment.TickCount64);
    private bool _menuOpen;
    private bool _alertBalloonShown; // o clique no balão só troca de perfil se o balão for o do alerta
    private readonly AutoMode _auto = new();
    private readonly System.Threading.Timer _processTimer;
    private bool _processTimerActive;
    private UpdateInfo? _update;
    private ToolStripMenuItem _updateItem = null!;
    private System.Threading.Timer _updateTimer = null!;
    private Task _updateCheckTask = Task.CompletedTask;
    private bool _updateBalloonShown, _installing;
    private readonly HistoryWriter _history = new(HistoryWriter.DefaultDir);
    private readonly CancellationTokenSource _shutdown = new();
    private int _exiting;
    private Snapshot? _lastPushedSnapshot;
    private string? _lastSensorError;
    private volatile string _modeName = "";
    private DateTime _pruned;
    private volatile IReadOnlySet<string> _running = AutoMode.EmptyProcessSet; // nomes normalizados dos processos abertos, lidos a cada 5 s fora da thread da interface

    private bool IsExiting => Volatile.Read(ref _exiting) != 0;

    public TrayApp(SettingsStore store, WaitHandle openPanelSignal, bool showPanel)
    {
        _store = store;
        _settings = store.Load();
        _alert = new TempAlert(_settings.AlertCelsius, TimeSpan.FromSeconds(_settings.AlertSeconds));

        Action? openFan = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", SamsungSettingsPackage))
            ? () => Process.Start("explorer.exe", $@"shell:AppsFolder\{SamsungSettingsPackage}!App")
            : null;
        var tools = new ToolsPage(new(_settings.TweakBackup ?? []), b => SaveSettings(_settings with { TweakBackup = b }),
            getSchedule: () => _settings.CleanupAuto, setSchedule: s => SaveSettings(_settings with { CleanupAuto = s }));
        _settingsPage = new SettingsPage(ChangeSettings, SetStartup, () => _ = InstallUpdateAsync());
        _panel = new MainForm(m => ApplyMode(m), (turbo, limit) => ApplyPower(turbo, limit), openFan, tools, _settingsPage);
        _panel.MonitorVisibilityChanged += SyncSensorPolling;
        _ = _panel.Handle; // cria a janela (escondida) para o BeginInvoke do sinal de outra instância
        _openPanelWait = ThreadPool.RegisterWaitForSingleObject(openPanelSignal,
            (_, _) => PostToUi(() => ShowPanel()), null, Timeout.Infinite, executeOnlyOnce: false);

        Theme.StyleMenu(_menu);
        _status = new ToolStripMenuItem("Lendo sensores...") { Enabled = false };
        _menu.Items.Add(_status);
        _menu.Items.Add(new ToolStripSeparator());
        _menuBoldFont = new Font(_menu.Font, FontStyle.Bold);
        _menu.Items.Add(new ToolStripMenuItem("Abrir painel", null, (_, _) => ShowPanel()) { Font = _menuBoldFont });
        _menu.Items.Add(new ToolStripSeparator());
        foreach (var p in PowerService.Modes)
        {
            var item = new ToolStripMenuItem(p.Name, null, (_, _) => ApplyMode(p)) { ToolTipText = p.Description };
            _profileItems[p] = item;
            _menu.Items.Add(item);
        }
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Desligar a tela", null, (_, _) => DisplayService.TurnOff())
            { ToolTipText = "Desliga o monitor sem suspender o PC. Mexer o mouse religa." });
        _menu.Items.Add(new ToolStripMenuItem("Ferramentas...", null, (_, _) => ShowPanel(PanelTab.Tools))
            { ToolTipText = "Limpeza e otimização do Windows (abre o painel na aba Ferramentas)." });
        _flyout = new PillFlyout(_pill);
        _flyout.ActivityChanged += SyncSensorPolling;
        _quick = new QuickPanel(m => ApplyMode(m), ToggleBackground, DisplayService.TurnOff, () => ShowPanel(), () => ShowPanel(PanelTab.Tools));
        _quick.DpiChanged += (_, _) => { if (_quick.Visible) PositionQuickPanel(); };
        _pill.Clicked += ToggleQuickPanel;
        _pill.Restore(_settings.PillMonitor, _settings.PillPositions);
        _pill.PlacementChanged += (key, pos) =>
            SaveSettings(_settings with { PillMonitor = key, PillPositions = new(_settings.PillPositions ?? []) { [key] = pos } });
        _pillItem = new ToolStripMenuItem("Mostrar pílula") { CheckOnClick = true };
        _pillItem.Click += (_, _) => ChangeSettings(s => s with { ShowPill = _pillItem.Checked });
        _menu.Items.Add(_pillItem);
        _pill.ContextMenuStrip = _menu; // botão direito na pílula abre o mesmo menu da bandeja
        _background = new ToolStripMenuItem("Modo segundo plano", null, (_, _) => ToggleBackground())
        {
            Checked = BackgroundMode.IsOn(_settings),
            ToolTipText = "Tampa fechada e inatividade não suspendem o PC. Ao desligar, volta ao que estava antes.",
        };
        _menu.Items.Add(_background);
        _autoModeItem = new ToolStripMenuItem("Modo automático") { CheckOnClick = true, ToolTipText = "Troca o modo pela tomada/bateria e por programas abertos (regras em Configurações)." };
        _autoModeItem.Click += (_, _) => ChangeSettings(s => s with { Auto = (s.Auto ?? AutoRules.Default) with { Enabled = _autoModeItem.Checked } });
        _menu.Items.Add(_autoModeItem);
        _updateItem = new ToolStripMenuItem("Atualizar", null, (_, _) => _ = InstallUpdateAsync()) { Visible = false, Font = _menuBoldFont };
        _menu.Items.Add(_updateItem);
        if (openFan is not null)
            _menu.Items.Add("Ventoinha (Configurações Samsung)...", null, (_, _) => openFan());

        _startupItem = new ToolStripMenuItem("Iniciar com o Windows") { CheckOnClick = true };
        _startupItem.Click += (_, _) => SetStartup(_startupItem.Checked);
        _menu.Items.Add(_startupItem);

        _autoCoolItem = new ToolStripMenuItem { CheckOnClick = true };
        _autoCoolItem.Click += (_, _) => ChangeSettings(s => s with { AutoCool = _autoCoolItem.Checked });
        _menu.Items.Add(_autoCoolItem);
        SyncSettingsViews();
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Sair", null, (_, _) => ExitThread());
        _menu.ShowItemToolTips = true;
        _menu.Opening += (_, _) =>
        {
            if (IsExiting || _panel.IsDisposed) return;
            _menuOpen = true;
            RefreshPowerState();
            SyncSensorPolling();
        };
        _menu.Closed += (_, _) =>
        {
            if (IsExiting || _panel.IsDisposed) return;
            _menuOpen = false;
            SyncSensorPolling();
        };

        _icon = TrayIconRenderer.Render(null, IconSize, BackgroundMode.IsOn(_settings));
        _tray = new NotifyIcon { Icon = _icon, Text = "ThermoBook", ContextMenuStrip = _menu, Visible = true };
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowPanel();
        };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_alertBalloonShown) ApplyMode(Cold);
            else if (_updateBalloonShown) _ = InstallUpdateAsync();
        };

        _modeState.Changed += OnModeStateChanged; // antes da primeira leitura: todas as janelas recebem o estado inicial
        ReapplySavedProfile();
        if (BackgroundMode.IsOn(_settings)) ApplyBackground(); // continua ligado depois de fechar o app ou reiniciar o PC
        _planWatcher = new PlanWatcher(OnPlanChanged);
        _hotkeyWindow = new HotkeyWindow(DisplayService.TurnOff);
        if (!_hotkeyWindow.Register(_settings.Hotkey))
            ShowError($"Não consegui registrar o atalho {_settings.Hotkey} (já em uso ou inválido). O ThermoBook segue sem ele.");
        RefreshPowerState(syncControls: true);
        _sensors.SnapshotUpdated += RecordHistory;
        UpdatePillVisibility();
        _processTimerActive = BackgroundTimers.ShouldPollProcesses(_settings);
        var (procDue, procPeriod) = BackgroundTimers.Schedule(_processTimerActive, 0, BackgroundTimers.ProcessPollPeriodMs);
        _processTimer = new System.Threading.Timer(_ => PollProcesses(), null, procDue, procPeriod);
        // Primeira procura 30 s depois de abrir (não disputa a partida); depois confere de hora em hora se já passou um dia.
        _updateTimer = new System.Threading.Timer(_ => StartUpdateCheck(), null, 30_000, 3_600_000);
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        if (showPanel) ShowPanel();
        SyncSensorPolling();
    }

    private bool IsAnyUiVisible =>
        (_panel.Visible && _panel.WindowState != FormWindowState.Minimized) || _pill.Visible || _flyout.IsActive || _menuOpen;

    private SensorDemand CurrentSensorDemand =>
        SensorService.ComputeDemand(_panel.IsMonitorVisible, _pill.Visible, _flyout.IsActive)
        | (_menuOpen ? SensorDemand.ActiveCadence : SensorDemand.None);

    private void SyncSensorPolling()
    {
        if (IsExiting) return;
        var demand = CurrentSensorDemand;
        _sensors.SetDemand(demand);
        int interval = SensorService.PollIntervalMs(IsAnyUiVisible || demand.HasFlag(SensorDemand.ActiveCadence));
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private static int IconSize => SystemInformation.SmallIconSize.Width;

    private static PowerMode Cold => PowerService.ModeByName("Frio")!;

    private void PostToUi(Action action)
    {
        if (IsExiting || _panel.IsDisposed || !_panel.IsHandleCreated) return;
        try
        {
            _panel.BeginInvoke(() =>
            {
                if (IsExiting || _panel.IsDisposed) return;
                action();
            });
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // O app já está encerrando ou o painel foi descartado.
        }
    }

    /// <param name="tab">null mantém a aba em que o painel estava.</param>
    private void ShowPanel(PanelTab? tab = null)
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (tab is { } t) _panel.ShowTab(t);
        if (_panel.Tab == PanelTab.Monitor)
            _sensors.SetDemand(SensorService.ComputeDemand(monitorVisible: true, _pill.Visible, _flyout.IsActive));
        RefreshPowerState(syncControls: true);
        _panel.Show();
        if (_panel.WindowState == FormWindowState.Minimized) _panel.WindowState = FormWindowState.Normal;
        _panel.RefreshMonitor();
        _panel.Activate();
        SyncSensorPolling();
    }

    /// <summary>Outro programa trocou o plano de energia: o modo salvo é gravado no plano novo.</summary>
    private void OnPlanChanged()
    {
        ReapplySavedProfile();
        if (BackgroundMode.IsOn(_settings)) ApplyBackground();
        RefreshPowerState(syncControls: true);
    }

    /// <summary>Liga no plano ativo (guarda o snapshot dele se ainda não houver).</summary>
    private void ApplyBackground()
    {
        try
        {
            _settings = BackgroundMode.Enable(_settings, PowerService.ActivePlan(), PowerService.ReadPlan, PowerService.WritePlan, SaveSettings);
            PowerService.Commit();
        }
        catch (Exception ex) { ShowError($"Não consegui ligar o modo segundo plano: {ex.Message}"); }
    }

    private void ToggleBackground()
    {
        try
        {
            if (BackgroundMode.IsOn(_settings))
            {
                _settings = BackgroundMode.Disable(_settings, PowerService.WritePlan, SaveSettings);
                PowerService.Commit();
            }
            else ApplyBackground();
        }
        catch (Exception ex) { ShowError($"Não consegui mudar o modo segundo plano: {ex.Message}"); }
        RefreshPowerState(); // publica o novo estado a todas as janelas na hora, sem esperar a leitura de sensores
        UpdateIcon(force: true);
    }

    private void ReapplySavedProfile()
    {
        var saved = PowerService.ModeByName(_settings.Profile);
        if (saved is null || PowerService.Current() == saved) return;
        try { PowerService.Apply(saved); }
        catch (Exception ex) { ShowError($"Não consegui reaplicar o perfil {saved.Name}: {ex.Message}"); }
    }

    private bool ApplyMode(PowerMode mode) => Apply(mode.Name, () => PowerService.Apply(mode), mode.Name);

    /// <summary>Combinação personalizada (painel): não é reaplicada ao iniciar.</summary>
    private bool ApplyPower(uint turbo, uint limit) => Apply("personalizado", () => PowerService.Apply(turbo, limit), null);

    private bool Apply(string label, Action apply, string? saveAs)
    {
        bool ok = true;
        try
        {
            apply();
            SaveSettings(_settings with { Profile = saveAs });
        }
        catch (Exception ex)
        {
            ShowError($"Não consegui aplicar o modo {label}: {ex.Message}");
            ok = false;
        }
        RefreshPowerState(syncControls: true);
        UpdateIcon(force: true);
        return ok;
    }

    /// <summary>Única porta para mudar configurações (aba Configurações e menu da bandeja). Devolve o erro para mostrar, ou null.</summary>
    private string? ChangeSettings(Func<Settings, Settings> edit)
    {
        var next = edit(_settings);
        string? error = null;
        if (next.Hotkey != _settings.Hotkey && !_hotkeyWindow.Register(next.Hotkey))
        {
            error = $"Não consegui registrar {next.Hotkey} (já em uso por outro programa). Ficou o atalho anterior.";
            _hotkeyWindow.Register(_settings.Hotkey);
            next = next with { Hotkey = _settings.Hotkey };
        }
        if (next.AlertCelsius != _settings.AlertCelsius || next.AlertSeconds != _settings.AlertSeconds)
            _alert = new TempAlert(next.AlertCelsius, TimeSpan.FromSeconds(next.AlertSeconds));
        SaveSettings(next);
        SyncBackgroundTimers();
        UpdatePillVisibility();
        SyncSettingsViews();
        return error;
    }

    private void SyncBackgroundTimers()
    {
        if (IsExiting) return;
        bool pollProcesses = BackgroundTimers.ShouldPollProcesses(_settings);
        if (BackgroundTimers.Apply(_processTimer, ref _processTimerActive, pollProcesses, 0, BackgroundTimers.ProcessPollPeriodMs) && !pollProcesses)
            _running = AutoMode.EmptyProcessSet;
    }

    private void SetStartup(bool on)
    {
        try { _startup.Set(on, Environment.ProcessPath!); }
        catch (Exception ex) { ShowError($"Não consegui mudar a inicialização: {ex.Message}"); }
        SyncSettingsViews();
    }

    /// <summary>Menu da bandeja e aba Configurações mostram o que está salvo.</summary>
    private void SyncSettingsViews()
    {
        bool startup = _startup.IsEnabled;
        _pillItem.Checked = _settings.ShowPill;
        _startupItem.Checked = startup;
        _autoCoolItem.Checked = _settings.AutoCool;
        _autoModeItem.Checked = _settings.Auto is { Enabled: true };
        if (_updateItem is not null) ShowUpdate(); // ligar/desligar a procura esconde ou mostra o aviso na hora
        _autoCoolItem.Text = $"Trocar para Frio acima de {_settings.AlertCelsius:0} °C";
        _autoCoolItem.ToolTipText = $"Quando passar de {_settings.AlertCelsius:0} °C por {_settings.AlertSeconds} s, desliga o turbo sozinho.";
        _settingsPage.Show(_settings, startup);
    }

    private void SaveSettings(Settings settings)
    {
        _settings = settings;
        try { _store.Save(settings); }
        catch (Exception ex) { ShowError($"Não consegui salvar as configurações: {ex.Message}"); }
    }

    /// <summary>Única leitura do sistema para a interface: lê o plano ativo e publica em <see cref="_modeState"/>.</summary>
    private void RefreshPowerState(bool syncControls = false)
    {
        _tickScheduler.MarkPowerRefreshed(Environment.TickCount64);
        try
        {
            var power = PowerService.ReadCurrentState();
            _modeState.Set(new ModeState(power.Mode, power.Turbo, power.Limit, BackgroundMode.IsOn(_settings), power.Mode is not null && power.Mode == _auto.Wanted));
            // Sem mudança o evento não dispara; ao abrir o painel ou depois de aplicar, os controles precisam acompanhar mesmo assim.
            if (syncControls) _panel.ShowPower(power.Turbo, power.Limit, power.Mode, true);
        }
        catch (Exception ex)
        {
            _profileLabel = "erro ao ler energia";
            _turbo = null;
            Debug.WriteLine(ex);
        }
    }

    /// <summary>Todas as janelas que mostram o modo ou o segundo plano são atualizadas aqui, e só aqui.</summary>
    private void OnModeStateChanged(ModeState s)
    {
        foreach (var (p, item) in _profileItems) item.Checked = p == s.Mode;
        _background.Checked = s.Background;
        _profileLabel = (s.Mode?.Name ?? $"Personalizado (turbo {PowerService.TurboNames.GetValueOrDefault(s.Turbo, s.Turbo.ToString())}, {s.Limit}%)")
            + (s.Auto ? " · automático" : "");
        _turbo = s.Turbo;
        _modeName = s.Mode?.Name ?? "Personalizado";
        _panel.ShowPower(s.Turbo, s.Limit, s.Mode, syncControls: false);
        _pill.SetMode(s.Mode, s.Background, s.Auto);
        _quick.SetState(s.Mode, s.Background, s.Auto);
    }

    /// <summary>Thread do timer: inicia a procura de atualização e guarda a tarefa ativa para drenagem no encerramento.</summary>
    private void StartUpdateCheck()
    {
        if (IsExiting) return;
        if (!Volatile.Read(ref _updateCheckTask).IsCompleted) return;
        Volatile.Write(ref _updateCheckTask, CheckForUpdateAsync());
    }

    /// <summary>Thread do timer: procura versão nova se ligado e se já passou um dia; o resultado volta para a interface.</summary>
    private Task CheckForUpdateAsync() => RunUpdateCheckAsync(
        () => IsExiting,
        _shutdown,
        () => _settings,
        () => _installing,
        (s, token) => UpdateService.CheckAsync(Application.ProductVersion, s.UpdateBeta, cancel: token),
        info => PostToUi(() => OnUpdateChecked(info)));

    /// <summary>Executa a procura de atualização respeitando o encerramento e tolerando descarte do <see cref="CancellationTokenSource"/>.</summary>
    internal static async Task RunUpdateCheckAsync(
        Func<bool> isExiting,
        CancellationTokenSource shutdown,
        Func<Settings> getSettings,
        Func<bool> isInstalling,
        Func<Settings, CancellationToken, Task<UpdateInfo?>> checkAsync,
        Action<UpdateInfo?> onChecked,
        DateTime? now = null)
    {
        if (isExiting()) return;
        CancellationToken token = default;
        try
        {
            token = shutdown.Token;
            var s = getSettings();
            if (!s.CheckUpdates || isInstalling() || !UpdateService.Due(s.LastUpdateCheck, now ?? DateTime.Now)) return;
            var info = await checkAsync(s, token).ConfigureAwait(false);
            if (isExiting() || token.IsCancellationRequested) return;
            onChecked(info);
        }
        catch (ObjectDisposedException) when (isExiting()) { }
        catch (OperationCanceledException) when (isExiting() || token.IsCancellationRequested) { }
        catch (Exception ex) { Debug.WriteLine(ex); } // nunca derruba o app
    }

    /// <summary>Aguarda uma tarefa de fundo concluir dentro do orçamento limite do encerramento.</summary>
    internal static bool WaitTask(Task? task, int timeoutMs = BackgroundTimers.ShutdownDrainTimeoutMs)
    {
        if (task is null || task.IsCompleted) return true;
        try
        {
            return task.Wait(Math.Max(0, timeoutMs));
        }
        catch (AggregateException)
        {
            return true; // a tarefa terminou com cancelamento ou falha
        }
    }

    /// <summary>Só descarta o <see cref="CancellationTokenSource"/> se nenhuma rotina assíncrona ainda puder ler o token.</summary>
    internal static bool ShouldDisposeShutdown(bool timersDrained, bool updateCheckDrained, bool installing) =>
        timersDrained && updateCheckDrained && !installing;

    private void OnUpdateChecked(UpdateInfo? info)
    {
        if (IsExiting || _panel.IsDisposed) return;
        _update = info;
        var next = _settings with { LastUpdateCheck = DateTime.Now };
        bool notify = info is not null && info.Tag != next.NotifiedVersion;
        if (notify) next = next with { NotifiedVersion = info!.Tag };
        SaveSettings(next);
        ShowUpdate();
        if (!notify || IsExiting) return;
        _alertBalloonShown = false;
        _updateBalloonShown = true;
        _tray.ShowBalloonTip(10_000, "ThermoBook: atualização disponível", $"A versão {info!.Version} saiu. Clique aqui para atualizar.", ToolTipIcon.Info);
    }

    /// <summary>Menu e aba Configurações mostram a versão nova (ou nada, se a procura está desligada).</summary>
    private void ShowUpdate()
    {
        var info = _settings.CheckUpdates ? _update : null;
        _updateItem.Visible = info is not null;
        if (info is not null) _updateItem.Text = $"Atualizar para a versão {info.Version}...";
        _settingsPage.ShowUpdate(info);
    }

    private async Task InstallUpdateAsync()
    {
        if (IsExiting || _panel.IsDisposed || _update is not { } info || _installing) return;
        if (MessageBox.Show($"Instalar o ThermoBook {info.Version} agora?\n\nO app baixa o instalador, confere o SHA-256 e fecha para atualizar; depois volta sozinho. Suas configurações ficam.",
                "ThermoBook", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        if (IsExiting || _panel.IsDisposed) return;
        var token = _shutdown.Token;
        _installing = true;
        _updateItem.Enabled = false;
        _tray.ShowBalloonTip(5000, "ThermoBook", "Baixando a atualização...", ToolTipIcon.Info);
        _updateBalloonShown = false;
        var result = await UpdateInstaller.DownloadAsync(info, UpdateInstaller.DefaultDir, cancel: token);
        if (IsExiting || token.IsCancellationRequested || _panel.IsDisposed)
        {
            _installing = false;
            return;
        }
        if (result.Path is { } path && UpdateInstaller.Start(path))
        {
            ExitThread(); // o instalador abre o app de novo no fim
            return;
        }
        ShowError(result.Error ?? "Não consegui iniciar o instalador.");
        _installing = false;
        _updateItem.Enabled = true;
    }

    /// <summary>Thread de sensores (nunca a da interface): soma cada leitura nova ao minuto e grava quando ele fecha.</summary>
    private void RecordHistory(Snapshot s)
    {
        if (IsExiting) return;
        try
        {
            if (!_settings.History) return;
            var now = DateTime.Now;
            if (_pruned != now.Date) { _pruned = now.Date; _history.Prune(now); }
            _history.Add(now, HistorySample.From(s, _modeName));
        }
        catch (Exception ex) { Debug.WriteLine(ex); } // exceção na gravação não derruba o loop de sensores
    }

    /// <summary>Thread do timer: só lista processos se alguma regra de programa estiver valendo.</summary>
    private void PollProcesses()
    {
        if (IsExiting) return;
        try
        {
            if (_settings.Auto is not { Enabled: true, Programs.Count: > 0 }) { _running = AutoMode.EmptyProcessSet; return; }
            var processes = Process.GetProcesses();
            try { _running = AutoMode.NormalizeSet(processes.Select(p => p.ProcessName)); }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch (Exception ex) { Debug.WriteLine(ex); } // exceção no timer derrubaria o app
    }

    /// <summary>Aplica o modo que as regras pedem, só quando o pedido muda (troca manual vale até lá).</summary>
    private void RunAutoMode()
    {
        if (_settings.Auto is not { Enabled: true })
        {
            if (_auto.Reset()) RefreshPowerState(); // limpa o selo "automático" uma única vez ao desligar
            return;
        }
        // Unknown (desktop sem bateria) conta como tomada.
        bool onAc = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;
        bool hot = _settings.AutoCool && _alert.Active;
        var before = _auto.Wanted;
        var mode = _auto.Decide(_settings.Auto, onAc, hot, _running);
        if (mode is not null && _modeState.State?.Mode != mode) ApplyMode(mode);
        else if (_auto.Wanted != before) RefreshPowerState(); // só o selo "automático" muda
    }

    /// <summary>Pílula visível se o usuário quer e nenhum app em tela cheia (jogo, vídeo, apresentação) está na frente.</summary>
    private void UpdatePillVisibility()
    {
        if (!_settings.ShowPill)
        {
            _fullscreenApp = false;
            if (_pill.Visible)
            {
                _pill.Hide();
                SyncSensorPolling();
            }
            return;
        }
        _tickScheduler.MarkFullscreenChecked(Environment.TickCount64);
        _fullscreenApp = FullscreenGuard.IsFullscreenAppActive();
        bool show = !_fullscreenApp;
        if (show == _pill.Visible) return;
        if (show)
        {
            if (!IsAnyUiVisible) RefreshPowerState();
            _sensors.SetDemand(SensorService.ComputeDemand(_panel.IsMonitorVisible, pillVisible: true, _flyout.IsActive)
                | (_menuOpen ? SensorDemand.ActiveCadence : SensorDemand.None));
            if (_sensors.Latest is { } s) _pill.Push(s);
            _pill.Show();
        }
        else _pill.Hide();
        SyncSensorPolling();
    }

    private void ToggleQuickPanel()
    {
        if (_quick.Visible) { _quick.Hide(); return; }
        PositionQuickPanel();
        _quick.Show();
        PositionQuickPanel();
        _quick.Activate();
        _quick.FocusActiveMode();
    }

    /// <summary>Posiciona o painel rápido no DPI do monitor da pílula, antes e depois de exibir ou mudar de DPI.</summary>
    private void PositionQuickPanel()
    {
        _quick.PerformLayout();
        float k = _pill.DeviceDpi / 96f;
        var area = Screen.FromControl(_pill).WorkingArea;
        var size = FlyoutPlacement.ScaleSizeForDpi(_quick.Size, _quick.DeviceDpi, _pill.DeviceDpi);
        _quick.Location = FlyoutPlacement.Place(_pill.Bounds, _pill.PillOrientation, size, area, (int)Math.Round(8 * k));
    }

    private void OnTick()
    {
        if (IsExiting || _panel.IsDisposed) return;
        long nowMs = Environment.TickCount64;
        if (_tickScheduler.ShouldCheckFullscreen(_settings.ShowPill, nowMs)) UpdatePillVisibility();
        SyncSensorPolling();
        // Só atualiza o que é mostrado quando alguma janela está visível; a reaplicação vem do PlanWatcher.
        if (_tickScheduler.ShouldRefreshPower(IsAnyUiVisible, nowMs)) RefreshPowerState();
        RunAutoMode();

        var error = _sensors.LastError;
        _panel.SetSensorError(error);

        var s = _sensors.Latest;
        bool errorChanged = !string.Equals(error, _lastSensorError, StringComparison.Ordinal);
        if (s is null)
        {
            if (errorChanged)
            {
                _lastSensorError = error;
                UpdateIcon(force: false, snapshot: null);
            }
            _flyout.UpdateError(error);
            return;
        }
        if (!ReferenceEquals(s, _lastPushedSnapshot) || errorChanged)
        {
            bool snapshotChanged = !ReferenceEquals(s, _lastPushedSnapshot);
            _lastPushedSnapshot = s;
            _lastSensorError = error;
            UpdateIcon(force: false, s);
            if (snapshotChanged) _panel.Push(s);
        }
        if (_pill.Visible) _pill.Push(s);
        _flyout.Update(s, error);
        if (s.TempMax is { } temp && _alert.Check(temp, DateTime.Now)) OnOverheat(temp);
    }

    private void OnOverheat(double celsius)
    {
        string text = $"Está em {celsius:0} °C há mais de {_settings.AlertSeconds} s.";
        bool turboOn = _turbo is > 0; // Frio e Silencioso já estão com o turbo desligado
        _alertBalloonShown = false;
        if (turboOn && _settings.AutoCool && ApplyMode(Cold))
            text += " Troquei para o perfil Frio.";
        else if (turboOn)
        {
            text += " Clique aqui para trocar para o perfil Frio.";
            _alertBalloonShown = true;
        }
        _tray.ShowBalloonTip(10_000, "ThermoBook: temperatura alta", text, ToolTipIcon.Warning);
    }

    private void UpdateIcon(bool force, Snapshot? snapshot = null)
    {
        var s = snapshot ?? _sensors.Latest;
        var error = _sensors.LastError;

        double? temp = s?.TempMax is { } t ? Math.Round(t) : null;
        if (force || temp != _shownTemp)
        {
            var old = _icon;
            _icon = TrayIconRenderer.Render(temp, IconSize, BackgroundMode.IsOn(_settings));
            _tray.Icon = _icon;
            old.Dispose();
            _shownTemp = temp;
        }

        var (statusChanged, summary, tipChanged, tip) = PrepareTrayText(s, _profileLabel, error, ref _shownStatus, ref _shownTip);
        if (statusChanged) _status.Text = summary;
        if (tipChanged) _tray.Text = tip;
    }

    /// <summary>Formata o status e o tooltip da bandeja (limitado a 127 caracteres) cobrindo sensores ausentes/erros WMI e indica o que mudou em relação ao que já está exibido.</summary>
    internal static (bool StatusChanged, string Summary, bool TipChanged, string Tip) PrepareTrayText(
        Snapshot? s, string profileLabel, string? sensorError,
        ref string? shownStatus, ref string? shownTip)
    {
        var (summary, tip) = FormatTrayStatus(s, profileLabel, sensorError);

        bool statusChanged = !string.Equals(shownStatus, summary, StringComparison.Ordinal);
        if (statusChanged) shownStatus = summary;

        bool tipChanged = !string.Equals(shownTip, tip, StringComparison.Ordinal);
        if (tipChanged) shownTip = tip;

        return (statusChanged, summary, tipChanged, tip);
    }

    /// <summary>Formata o status e o tooltip da bandeja (limitado a 127 caracteres) e indica o que mudou em relação ao que já está exibido.</summary>
    internal static (bool StatusChanged, string Summary, bool TipChanged, string Tip) PrepareTrayText(
        double temp, double cpuUse, double gpuUse, double ramPercent, string profileLabel,
        ref string? shownStatus, ref string? shownTip)
    {
        string summary = $"{temp:0} °C · CPU {cpuUse:0}% · GPU {gpuUse:0}% · RAM {ramPercent:0}%";
        string tip = $"ThermoBook - {temp:0} °C\nCPU {cpuUse:0}% · GPU {gpuUse:0}% · RAM {ramPercent:0}%\nPerfil: {profileLabel}";
        if (tip.Length > 127) tip = tip[..127]; // limite do Windows para o tooltip

        bool statusChanged = !string.Equals(shownStatus, summary, StringComparison.Ordinal);
        if (statusChanged) shownStatus = summary;

        bool tipChanged = !string.Equals(shownTip, tip, StringComparison.Ordinal);
        if (tipChanged) shownTip = tip;

        return (statusChanged, summary, tipChanged, tip);
    }

    /// <summary>Monta o resumo do menu e o tooltip da bandeja (máx. 127 caracteres), cobrindo sensores ausentes e erros WMI.</summary>
    internal static (string StatusText, string TooltipText) FormatTrayStatus(Snapshot? s, string profileLabel, string? sensorError)
    {
        bool hasError = !string.IsNullOrWhiteSpace(sensorError);
        string status, tip;

        if (s is null)
        {
            if (hasError)
            {
                status = "Erro ao ler sensores (WMI)";
                tip = $"ThermoBook - Erro nos sensores\n{sensorError!.Trim()}\nPerfil: {profileLabel}";
            }
            else
            {
                status = "Lendo sensores...";
                tip = "ThermoBook";
            }
        }
        else
        {
            string tempText = s.TempMax is { } t ? $"{Math.Round(t):0} °C" : "--";
            string ramText = s.RamPercent is { } r ? $"{r:0}%" : "--";
            string summary = $"{tempText} · CPU {s.CpuUse:0}% · GPU {s.Gpu:0}% · RAM {ramText}";
            status = hasError ? $"{summary} · Erro WMI" : summary;
            tip = hasError
                ? $"ThermoBook - {tempText}\nCPU {s.CpuUse:0}% · GPU {s.Gpu:0}% · RAM {ramText}\nAviso: erro nos sensores\nPerfil: {profileLabel}"
                : $"ThermoBook - {tempText}\nCPU {s.CpuUse:0}% · GPU {s.Gpu:0}% · RAM {ramText}\nPerfil: {profileLabel}";
        }

        if (tip.Length > 127) tip = tip[..127]; // limite do Windows para o tooltip
        return (status, tip);
    }

    private void ShowError(string message)
    {
        if (IsExiting || _panel.IsDisposed) return;
        _alertBalloonShown = false;
        _updateBalloonShown = false;
        _tray.ShowBalloonTip(5000, "ThermoBook", message, ToolTipIcon.Error);
    }

    protected override void ExitThreadCore()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0)
        {
            base.ExitThreadCore();
            return;
        }

        _shutdown.Cancel();
        _timer.Stop();
        _timer.Dispose();
        _sensors.SnapshotUpdated -= RecordHistory;
        _sensors.Dispose(); // encerra a thread de sensores antes de dar Flush no histórico
        var drainSw = Stopwatch.StartNew();
        bool timersDrained = BackgroundTimers.DrainAll(
            timers: [_processTimer, _updateTimer],
            waitHandles: [_openPanelWait],
            totalTimeoutMs: BackgroundTimers.ShutdownDrainTimeoutMs);
        int remainingMs = (int)Math.Max(0, BackgroundTimers.ShutdownDrainTimeoutMs - drainSw.ElapsedMilliseconds);
        bool updateCheckDrained = WaitTask(Volatile.Read(ref _updateCheckTask), remainingMs);
        _history.Flush(); // o minuto em andamento não se perde ao sair
        _planWatcher.Dispose();
        _hotkeyWindow.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _panel.Dispose();
        _quick.Dispose();
        _flyout.Dispose();
        _pill.Dispose();
        _menu.Dispose();
        _menuBoldFont.Dispose();
        _icon.Dispose();
        if (ShouldDisposeShutdown(timersDrained, updateCheckDrained, _installing))
            _shutdown.Dispose();
        base.ExitThreadCore();
    }

    /// <summary>Janela invisível que recebe o aviso de troca do plano de energia ativo.</summary>
    private sealed class PlanWatcher : NativeWindow, IDisposable
    {
        private const int WM_POWERBROADCAST = 0x218, PBT_POWERSETTINGCHANGE = 0x8013;
        private readonly Action _onChange;
        private readonly IntPtr _registration;
        private Guid _plan = PowerService.ActivePlan();

        public PlanWatcher(Action onChange)
        {
            _onChange = onChange;
            CreateHandle(new CreateParams());
            _registration = PowerService.RegisterPlanChange(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE)
            {
                // Só reage a troca de plano de verdade: o aviso também chega ao registrar e quando o próprio app reativa o plano (Commit), o que daria laço.
                var plan = PowerService.ActivePlan();
                if (plan != _plan) { _plan = plan; _onChange(); }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_registration != IntPtr.Zero) PowerService.UnregisterPlanChange(_registration);
            DestroyHandle();
        }
    }

    /// <summary>Janela invisível que recebe WM_HOTKEY do atalho de desligar a tela.</summary>
    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WM_HOTKEY = 0x0312, Id = 1;
        private readonly Action _onPressed;
        private bool _registered;

        public HotkeyWindow(Action onPressed)
        {
            _onPressed = onPressed;
            CreateHandle(new CreateParams());
        }

        /// <summary>Troca o atalho (solta o anterior). Vazio só solta e conta como sucesso.</summary>
        public bool Register(string text)
        {
            if (_registered) HotkeyService.Unregister(Handle, Id);
            _registered = false;
            return string.IsNullOrWhiteSpace(text) || (_registered = HotkeyService.Register(Handle, Id, text));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && (int)m.WParam == Id) _onPressed();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_registered) HotkeyService.Unregister(Handle, Id);
            DestroyHandle();
        }
    }
}
