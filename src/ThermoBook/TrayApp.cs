using System.Diagnostics;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Tipo do balão ativo na bandeja para rotear cliques sem acionar ações antigas.</summary>
internal enum TrayBalloonKind
{
    None,
    OverheatAlert,
    GpuOverheatAlert,
    HighRamAlert,
    LowBatteryAlert,
    RuntimeError,
    UpdateAvailable,
    BackgroundPreExpiry,
    BackgroundExpired,
}

/// <summary>Estados visuais da seção de atualizações na aba Configurações.</summary>
internal enum UpdateUiKind
{
    Disabled,
    Idle,
    Checking,
    UpToDate,
    Available,
    CheckFailed,
    Downloading,
    InstallFailed,
}

/// <summary>Estado imutável exibido na seção de atualizações das Configurações.</summary>
internal sealed record UpdateUiState(
    UpdateUiKind Kind,
    UpdateInfo? Info = null,
    string? Error = null,
    DateTime? CheckedAt = null,
    int? ProgressPercent = null,
    string? CurrentVersion = null)
{
    public static UpdateUiState Disabled() => new(UpdateUiKind.Disabled);
    public static UpdateUiState Idle() => new(UpdateUiKind.Idle);
    public static UpdateUiState Checking() => new(UpdateUiKind.Checking);
    public static UpdateUiState UpToDate(DateTime? checkedAt = null, string? currentVersion = null) =>
        new(UpdateUiKind.UpToDate, CheckedAt: checkedAt, CurrentVersion: currentVersion);
    public static UpdateUiState Available(UpdateInfo info, DateTime? checkedAt = null) =>
        new(UpdateUiKind.Available, Info: info, CheckedAt: checkedAt);
    public static UpdateUiState CheckFailed(string error, UpdateInfo? info = null) =>
        new(UpdateUiKind.CheckFailed, Info: info, Error: error);
    public static UpdateUiState Downloading(UpdateInfo info, int percent) =>
        new(UpdateUiKind.Downloading, Info: info, ProgressPercent: Math.Clamp(percent, 0, 100));
    public static UpdateUiState InstallFailed(UpdateInfo info, string error) =>
        new(UpdateUiKind.InstallFailed, Info: info, Error: error);
}

/// <summary>Estado de registro de um atalho global no sistema.</summary>
internal enum HotkeyRegistrationStatus
{
    Active,
    Disabled,
    Conflict,
    Invalid,
}

/// <summary>Estado persistente por slot de atalho global (inclui motivo de conflito ou erro de validação).</summary>
internal readonly record struct HotkeySlotState(
    HotkeyRegistrationStatus Status,
    string? Message = null)
{
    public static HotkeySlotState Active() => new(HotkeyRegistrationStatus.Active);
    public static HotkeySlotState Disabled() => new(HotkeyRegistrationStatus.Disabled);
    public static HotkeySlotState Conflict(string message) => new(HotkeyRegistrationStatus.Conflict, message);
    public static HotkeySlotState Invalid(string message) => new(HotkeyRegistrationStatus.Invalid, message);
    public bool IsError => Status is HotkeyRegistrationStatus.Conflict or HotkeyRegistrationStatus.Invalid;
}

/// <summary>Ícone na bandeja com a temperatura, menu de perfis, painel e alerta de temperatura.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string SamsungSettingsPackage = "SAMSUNGELECTRONICSCO.LTD.SamsungSettings1.5_3c1yjt4zspk6g";
    private const string DisplayOffMenuTip = "Desliga o monitor sem suspender o PC. Mexer o mouse religa.";
    private const string QuickPanelMenuTip = "Abre ou fecha o painel rápido de modos e ações.";
    private const string PillMenuTip = "Mostra ou oculta a pílula flutuante de métricas.";
    private const string PillClickThroughMenuTip = "Cliques do mouse atravessam a pílula. Desmarque aqui no menu da bandeja para voltar ao normal.";
    private const string BackgroundMenuTip = "Tampa fechada e inatividade não suspendem o PC. Ao desligar, volta ao que estava antes.";
    internal static readonly int[] PillOpacityPresets = [100, 80, 60, 40];
    internal const int SuspendFlushTimeoutMs = 500;
    internal const long TrayTooltipMinIntervalMs = 5_000;

    internal struct TrayTooltipThrottleState
    {
        public string? ShownTip;
        public string? LastError;
        public double? LastTemp;
        public double? LastBatteryPercent;
        public bool LastClamshell;
        public bool LastUnreadRuntimeError;
        public long LastUpdateMs;
        public bool HasUpdated;
    }

    private readonly SettingsStore _store;
    private volatile Settings _settings;
    private readonly SensorService _sensors = new();
    private readonly StartupService _startup = new();
    private TempAlert _alert;
    private TempAlert? _gpuAlert;
    private TempAlert? _ramAlert;
    private TempAlert? _batteryAlert;
    private readonly MainForm _panel;
    private readonly SettingsPage _settingsPage;
    private readonly ToolStripMenuItem _pillItem, _pillLockItem, _pillClickThroughItem, _pillOpacityMenu, _pillMetricsMenu, _startupItem, _autoCoolItem, _autoModeItem, _autoRefreshRateItem, _autoBrightnessItem, _autoClamshellItem, _displayOffItem, _quickPanelItem;
    private readonly Dictionary<PillMetric, ToolStripMenuItem> _pillMetricItems = [];
    private readonly Dictionary<int, ToolStripMenuItem> _pillOpacityItems = [];
    private readonly ToolStripMenuItem _customProfilesMenu, _resumeAutoModeItem, _automationMenu, _preferencesMenu;
    private readonly RegisteredWaitHandle _openPanelWait;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly Font _menuBoldFont;
    private readonly ToolStripMenuItem _status;
    private readonly ToolStripSeparator _profileStartSeparator = new();
    private readonly Dictionary<PowerMode, ToolStripMenuItem> _profileItems = [];
    private readonly List<ToolStripMenuItem> _builtInProfileItems = [];
    private readonly List<ToolStripMenuItem> _customProfileItems = [];
    private readonly ToolStripMenuItem _background;
    private readonly BackgroundMenuItems _backgroundMenuItems;
    private readonly PillForm _pill = new();
    private readonly PillFlyout _flyout;
    private readonly QuickPanel _quick;
    private bool _quickOverPill, _positioningQuick;
    private readonly ModeToastForm _modeToast = new();
    private readonly ModeStore _modeState = new();
    private bool _fullscreenApp;
    private readonly SystemActivityMonitor _activityMonitor;
    private readonly HotkeyWindow _hotkeyWindow;
    private Dictionary<HotkeyAction, HotkeySlotState> _hotkeyStates = [];
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = SensorService.ActivePollIntervalMs };
    private readonly DisplaySyncDebouncer _displaySyncDebouncer;
    private readonly DisplayStateCache _displayCache = new();
    private readonly BrightnessWorkQueue _brightnessQueue;
    private volatile bool _settingsVisible;
    private Icon _icon;
    private double? _shownTemp;
    private bool _shownLidProtection;
    private double _shownAlertCelsius = SettingsStore.DefaultAlertCelsius;
    private string? _shownStatus;
    private TrayTooltipThrottleState _trayTipState;
    private string _profileLabel = "?";
    private uint? _turbo;
    private bool _powerReadFailed;
    private readonly UiTickScheduler _tickScheduler = new(Environment.TickCount64);
    private bool _menuOpen;
    private TrayBalloonKind _activeBalloon = TrayBalloonKind.None;
    private readonly AutoMode _auto = new();
    private readonly KeepAwakeLock _keepAwakeLock = new();
    private readonly BackgroundLeaseCoordinator _backgroundLease = new();
    private readonly IpcCommandServer _ipcServer;
    private bool _displayLockSuspendedForTurnOff;
    private readonly System.Threading.Timer _processTimer;
    private bool _processTimerActive;
    private readonly System.Threading.Timer _backgroundExpiryTimer;
    private readonly BackgroundAlertTracker _backgroundAlerts = new();
    private UpdateInfo? _update;
    private UpdateUiState _updateState = UpdateUiState.Idle();
    private ToolStripMenuItem _updateItem = null!;
    private System.Threading.Timer _updateTimer = null!;
    private readonly object _updateCheckLock = new();
    private Task _updateCheckTask = Task.CompletedTask;
    private long _updateCheckGeneration;
    private CancellationTokenSource? _updateCheckCts;
    private Task _installTask = Task.CompletedTask;
    private volatile bool _installing;
    private readonly HistoryWriter _history = new(HistoryWriter.DefaultDir);
    private readonly CancellationTokenSource _shutdown = new();
    private int _exiting;
    private Snapshot? _lastPushedSnapshot;
    private Snapshot? _lastPillSnapshot;
    private PillMetric[] _pillMetrics;
    private string? _lastSensorError;
    private RuntimeErrorState _runtimeError = RuntimeErrorState.Hidden;
    private volatile string _modeName = "";
    private DateTime _pruned;
    private volatile IReadOnlySet<string> _running = AutoMode.EmptyProcessSet; // nomes normalizados dos processos abertos, lidos a cada 5 s fora da thread da interface

    private bool IsExiting => Volatile.Read(ref _exiting) != 0;

    public TrayApp(SettingsStore store, WaitHandle openPanelSignal, bool showPanel)
    {
        AppLogger.Shared.Info("TrayApp", $"ThermoBook {Application.ProductVersion} iniciado.");
        _store = store;
        _settings = store.Load();
        _pillMetrics = PillMetrics.Resolve(_settings.PillMetrics);
        _alert = new TempAlert(_settings.AlertCelsius, TimeSpan.FromSeconds(_settings.AlertSeconds));
        _gpuAlert = CreateGpuAlert(_settings);
        _ramAlert = CreateRamAlert(_settings);
        _batteryAlert = CreateBatteryAlert(_settings);

        Action? openFan = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", SamsungSettingsPackage))
            ? () => Process.Start("explorer.exe", $@"shell:AppsFolder\{SamsungSettingsPackage}!App")
            : null;
        var tools = new ToolsPage(new(_settings.TweakBackup ?? []), b => PersistSettings(_settings with { TweakBackup = b }),
            getSchedule: () => _settings.CleanupAuto, setSchedule: s => TrySaveSettings(_settings with { CleanupAuto = s }));
        _settingsPage = new SettingsPage(
            edit => ChangeSettings(edit),
            SetStartup,
            StartInstallUpdate,
            () => StartUpdateCheck(manual: true, supersede: true),
            applyHotkey: (action, edit) => ChangeSettings(edit, action),
            onHotkeyCaptureChanged: OnHotkeyCaptureChanged,
            exportSettings: ExportSettingsToFile,
            importSettings: ImportSettingsFromFile,
            buildDiagnosticsReport: BuildDiagnosticsReportText,
            exportDiagnostics: ExportDiagnosticsToFile,
            openLogsFolder: OpenLogsFolder,
            reapplyDiagnosticsMode: ReapplyDiagnosticsMode);
        _sensors.SetNetworkAdapter(_settings.NetworkAdapter);
        _sensors.SetPollIntervalMs(_settings.SensorPollIntervalMs);
        _updateState = InitialUpdateState(_settings, DateTime.Now, Application.ProductVersion);
        _panel = new MainForm(
            m => ApplyMode(m),
            (turbo, limit) => ApplyPower(turbo, limit),
            openFan,
            tools,
            _settingsPage,
            enableBackground: duration => SetBackground(enable: true, duration),
            disableBackground: () => SetBackground(enable: false),
            turnOffDisplay: TurnOffDisplay,
            saveCustomProfile: SaveCustomProfile,
            deleteCustomProfile: DeleteCustomProfile,
            extendBackground: extra => ExtendBackground(extra),
            customBackground: () => ShowCustomBackgroundDialog(
                owner: _panel is { Visible: true } p && p.WindowState != FormWindowState.Minimized ? p : null,
                anchorWorkArea: _panel is { Visible: true } panel ? Screen.FromControl(panel).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea),
            toggleKeepScreenOn: ToggleKeepScreenOn,
            getCustomProfileAutoImpact: name => PowerService.GetCustomProfileAutoImpact(_settings, name),
            resumeAutoMode: ResumeAutoMode);
        _brightnessQueue = new BrightnessWorkQueue(
            setBrightness: DisplayService.SetBrightness,
            queryBrightness: DisplayService.QueryBrightness,
            showStatus: _settingsPage.ShowBrightnessStatus,
            isExiting: () => IsExiting,
            postToUi: PostToUi,
            canUpdateUi: () => !IsExiting && !_panel.IsDisposed,
            onError: error =>
            {
                Debug.WriteLine(error);
                AppLogger.Shared.Error("Brilho", error);
            },
            isSettingsVisibleBackground: () => _settingsVisible,
            isSettingsVisibleUi: () => !_panel.IsDisposed && _panel.IsSettingsVisible,
            resetAutoBrightness: () => _auto.ResetBrightness());
        ExitWhenPanelCloses(_panel, ExitThread);
        _panel.MonitorVisibilityChanged += SyncSensorPolling;
        _panel.SettingsVisibilityChanged += OnSettingsVisibilityChanged;
        _panel.RuntimeErrorDismissed += OnRuntimeErrorCleared;
        _panel.RuntimeErrorRetried += OnRuntimeErrorCleared;
        _history.WriteStatusChanged += OnHistoryWriteStatusChanged;
        _ = _panel.Handle; // cria a janela (escondida) para o BeginInvoke do sinal de outra instância
        _openPanelWait = ThreadPool.RegisterWaitForSingleObject(openPanelSignal,
            (_, _) => PostToUi(() => ShowPanel()), null, Timeout.Infinite, executeOnlyOnce: false);

        Theme.StyleMenu(_menu);
        _menuBoldFont = new Font(_menu.Font, FontStyle.Bold);

        // Grupo 1: status ao vivo
        _status = new ToolStripMenuItem("Lendo sensores...") { Enabled = false };
        _menu.Items.Add(_status);
        _menu.Items.Add(_profileStartSeparator);

        // Grupo 2: modos de energia (6 integrados + submenu de perfis personalizados + retomar automático)
        _customProfilesMenu = new ToolStripMenuItem("Perfis personalizados")
        {
            Visible = false,
            ToolTipText = "Perfis personalizados criados na aba Modos.",
        };
        StyleSubMenu(_customProfilesMenu);
        _resumeAutoModeItem = new ToolStripMenuItem("Retomar modo automático", null, (_, _) => ResumeAutoMode())
        {
            Visible = false,
            ToolTipText = "Volta imediatamente para o controle automático de energia.",
        };
        _menu.Items.Add(_customProfilesMenu);
        _menu.Items.Add(_resumeAutoModeItem);
        RebuildProfileMenu();

        // Grupo 3: ações diárias
        _menu.Items.Add(new ToolStripSeparator());
        _background = new ToolStripMenuItem("Modo segundo plano")
        {
            Checked = BackgroundMode.IsOn(_settings),
            ToolTipText = BackgroundMenuTip,
        };
        StyleSubMenu(_background);
        _backgroundMenuItems = new BackgroundMenuItems(
            _background.DropDownItems,
            duration => SetBackground(enable: true, duration),
            extra => ExtendBackground(extra),
            () => SetBackground(enable: false),
            includeOffWhenInactive: true,
            onCustomTimer: () => ShowCustomBackgroundDialog(owner: null, anchorWorkArea: Screen.FromPoint(Cursor.Position).WorkingArea),
            onToggleKeepScreenOn: ToggleKeepScreenOn);
        UpdateBackgroundMenu(BackgroundMode.IsOn(_settings), _settings.BackgroundUntilUtc);
        _menu.Items.Add(_background);

        _displayOffItem = new ToolStripMenuItem("Desligar a tela", null, (_, _) => TurnOffDisplay())
        { ToolTipText = DisplayOffMenuTip };
        _menu.Items.Add(_displayOffItem);

        // Grupo 4: submenus de Automação e Preferências
        _menu.Items.Add(new ToolStripSeparator());
        _autoModeItem = new ToolStripMenuItem("Modo automático") { CheckOnClick = true, ToolTipText = "Troca o modo pela tomada/bateria e por programas abertos (regras em Configurações)." };
        _autoModeItem.Click += (_, _) => ChangeSettings(s => s with { Auto = (s.Auto ?? AutoRules.Default) with { Enabled = _autoModeItem.Checked } });
        _autoCoolItem = new ToolStripMenuItem { CheckOnClick = true };
        _autoCoolItem.Click += (_, _) => ChangeSettings(s => s with { AutoCool = _autoCoolItem.Checked });
        _autoRefreshRateItem = new ToolStripMenuItem("Taxa da tela automática (60 Hz / máx.)")
        {
            CheckOnClick = true,
            ToolTipText = "Usa 60 Hz na bateria e a taxa máxima na tomada. Trocar à mão no painel rápido vale até a energia mudar.",
        };
        _autoRefreshRateItem.Click += (_, _) => ChangeSettings(s => s with { AutoRefreshRate = _autoRefreshRateItem.Checked });
        _autoBrightnessItem = new ToolStripMenuItem("Brilho automático da tela")
        {
            CheckOnClick = true,
            ToolTipText = "Ajusta o brilho do painel interno automaticamente na bateria e na tomada (valores em Configurações).",
        };
        _autoBrightnessItem.Click += (_, _) => ChangeSettings(s => s with { AutoBrightness = _autoBrightnessItem.Checked });
        _autoClamshellItem = new ToolStripMenuItem("Tampa fechada automática")
        {
            CheckOnClick = true,
            ToolTipText = "Com monitor externo na tomada, fechar a tampa não suspende o PC. Ao desconectar, restaura a ação anterior.",
        };
        _autoClamshellItem.Click += (_, _) => ChangeSettings(s => s with { AutoClamshell = _autoClamshellItem.Checked });
        _automationMenu = new ToolStripMenuItem("Automação")
        {
            ToolTipText = "Controles automáticos de modo, temperatura, taxa da tela, brilho e tampa fechada.",
        };
        StyleSubMenu(_automationMenu);
        _automationMenu.DropDownItems.AddRange([_autoModeItem, _autoCoolItem, _autoRefreshRateItem, _autoBrightnessItem, _autoClamshellItem]);
        _menu.Items.Add(_automationMenu);

        _quickPanelItem = new ToolStripMenuItem("Painel rápido", null, (_, _) => ToggleQuickPanel()) { ToolTipText = QuickPanelMenuTip };
        _pillItem = new ToolStripMenuItem("Mostrar pílula") { CheckOnClick = true, ToolTipText = PillMenuTip };
        _pillItem.Click += (_, _) => ChangeSettings(s => s with { ShowPill = _pillItem.Checked });
        _pillLockItem = new ToolStripMenuItem("Travar posição da pílula")
        {
            CheckOnClick = true,
            ToolTipText = "Impede arrastar a pílula acidentalmente; cliques continuam abrindo o painel rápido.",
        };
        _pillLockItem.Click += (_, _) => ChangeSettings(s => s with { PillLockPosition = _pillLockItem.Checked });
        _pillClickThroughItem = new ToolStripMenuItem("Ignorar cliques na pílula")
        {
            CheckOnClick = true,
            ToolTipText = PillClickThroughMenuTip,
        };
        _pillClickThroughItem.Click += (_, _) => ChangeSettings(s => s with { PillClickThrough = _pillClickThroughItem.Checked });
        _pillOpacityMenu = new ToolStripMenuItem("Opacidade da pílula")
        {
            ToolTipText = "Ajusta a opacidade da pílula flutuante (40% a 100%).",
        };
        StyleSubMenu(_pillOpacityMenu);
        BuildPillOpacityMenuCore(_pillOpacityMenu, _pillOpacityItems, SetPillOpacity);
        _pillMetricsMenu = new ToolStripMenuItem("Indicadores da pílula")
        {
            ToolTipText = "Escolhe quais indicadores aparecem na pílula flutuante.",
        };
        StyleSubMenu(_pillMetricsMenu);
        BuildPillMetricsMenuCore(_pillMetricsMenu, _pillMetricItems, TogglePillMetric);
        var toolsItem = new ToolStripMenuItem("Ferramentas...", null, (_, _) => ShowPanel(PanelTab.Tools))
        { ToolTipText = "Limpeza e otimização do Windows (abre o painel na aba Ferramentas)." };
        _startupItem = new ToolStripMenuItem("Iniciar com o Windows") { CheckOnClick = true };
        _startupItem.Click += (_, _) => SetStartup(_startupItem.Checked);
        _preferencesMenu = new ToolStripMenuItem("Preferências")
        {
            ToolTipText = "Painel rápido, pílula flutuante, ferramentas e inicialização.",
        };
        StyleSubMenu(_preferencesMenu);
        _preferencesMenu.DropDownItems.AddRange([_quickPanelItem, _pillItem, _pillLockItem, _pillClickThroughItem, _pillOpacityMenu, _pillMetricsMenu, toolsItem, _startupItem]);
        if (openFan is not null)
            _preferencesMenu.DropDownItems.Add(new ToolStripMenuItem("Ventoinha (Configurações Samsung)...", null, (_, _) => openFan()));
        _menu.Items.Add(_preferencesMenu);

        // Grupo 5: ciclo de vida do aplicativo
        _menu.Items.Add(new ToolStripSeparator());
        _updateItem = new ToolStripMenuItem("Atualizar", null, (_, _) => StartInstallUpdate()) { Visible = false, Font = _menuBoldFont };
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(new ToolStripMenuItem("Abrir painel", null, (_, _) => ShowPanel()) { Font = _menuBoldFont });
        _menu.Items.Add("Sair", null, (_, _) => ExitThread());

        _flyout = new PillFlyout(_pill);
        _flyout.ActivityChanged += SyncSensorPolling;
        _quick = new QuickPanel(m => ApplyMode(m), duration => SetBackground(enable: true, duration), () => SetBackground(enable: false),
            TurnOffDisplay, () => ShowPanel(), () => ShowPanel(PanelTab.Tools), ToggleRefreshRate, extra => ExtendBackground(extra),
            customBackground: () =>
            {
                var area = _quick is { Visible: true } quick ? Screen.FromControl(quick).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
                if (_quick is { Visible: true } q) q.Hide();
                ShowCustomBackgroundDialog(owner: null, anchorWorkArea: area);
            },
            toggleKeepScreenOn: ToggleKeepScreenOn,
            resumeAutoMode: ResumeAutoMode);
        _quick.DpiChanged += (_, _) => { if (_quick.Visible) PositionQuickPanel(); };
        _quick.VisibleChanged += OnQuickVisibilityChanged;
        _quick.SizeChanged += OnQuickSizeChanged;
        _pill.Clicked += ToggleQuickPanel;
        _pill.SetMetrics(_pillMetrics);
        _pill.LockPosition = _settings.PillLockPosition;
        _pill.ClickThrough = _settings.PillClickThrough;
        _pill.OpacityPercent = SettingsStore.ClampPillOpacity(_settings.PillOpacityPercent);
        ApplyMetricThresholds(_settings);
        _pill.Restore(_settings.PillMonitor, _settings.PillPositions);
        _pill.PlacementChanged += (key, pos) =>
            TrySaveSettings(_settings with { PillMonitor = key, PillPositions = new(_settings.PillPositions ?? []) { [key] = pos } });
        _pill.ContextMenuStrip = _menu; // botão direito na pílula abre o mesmo menu da bandeja
        SyncSettingsViews();
        _menu.ShowItemToolTips = true;
        _menu.Opening += (_, _) =>
        {
            if (IsExiting || _panel.IsDisposed) return;
            _menuOpen = true;
            if (SyncMenuStatus(_sensors.Latest, _sensors.LastError, ref _shownStatus, out string statusText, _runtimeError.IsUnread))
                _status.Text = statusText;
            if (!ExpireBackgroundIfDue())
                CheckBackgroundPreExpiry();
            UpdateBackgroundMenu(BackgroundMode.IsOn(_settings), _settings.BackgroundUntilUtc);
            RefreshPowerState();
            UpdateClamshellMenuText();
            SyncSensorPolling();
        };
        _menu.Closed += (_, _) =>
        {
            if (IsExiting || _panel.IsDisposed) return;
            _menuOpen = false;
            SyncSensorPolling();
        };

        _icon = TrayIconRenderer.Render(null, IconSize, BackgroundMode.IsOn(_settings), _settings.AlertCelsius);
        _shownAlertCelsius = _settings.AlertCelsius;
        _tray = new NotifyIcon { Icon = _icon, Text = "ThermoBook", ContextMenuStrip = _menu, Visible = true };
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowPanel();
        };
        _tray.BalloonTipClicked += (_, _) => OnBalloonTipClicked();
        _tray.BalloonTipClosed += (_, _) => OnBalloonTipClosed();

        _backgroundExpiryTimer = new System.Threading.Timer(_ => OnBackgroundExpiryTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _modeState.Changed += OnModeStateChanged; // antes da primeira leitura: todas as janelas recebem o estado inicial
        SyncCustomProfiles();
        ReapplySavedProfile();
        ReconcileStartupBackgroundCore(
            _settings,
            expireBackground: () => ExpireBackgroundIfDue(notify: false),
            disableStaleAutoLease: () => DisableBackground(),
            reapplyManualBackground: ReapplyBackground);
        EvaluateClamshell(notifyOsd: false, reapply: true);
        _hotkeyWindow = new HotkeyWindow(new Dictionary<HotkeyAction, Action>
        {
            [HotkeyAction.DisplayOff] = TurnOffDisplay,
            [HotkeyAction.CycleMode] = CyclePowerMode,
            [HotkeyAction.QuickPanel] = ToggleQuickPanel,
            [HotkeyAction.CycleModeBackward] = CyclePowerModeBackward,
            [HotkeyAction.TogglePill] = TogglePillVisibilityByHotkey,
            [HotkeyAction.TogglePillClickThrough] = TogglePillClickThroughByHotkey,
            [HotkeyAction.ToggleBackground] = ToggleBackgroundByHotkey,
            [HotkeyAction.ModeEconomia] = () => ApplyDirectPowerMode("Economia"),
            [HotkeyAction.ModeFrio] = () => ApplyDirectPowerMode("Frio"),
            [HotkeyAction.ModeEficiencia] = () => ApplyDirectPowerMode("Eficiência"),
            [HotkeyAction.ModeEquilibrado] = () => ApplyDirectPowerMode("Equilibrado"),
            [HotkeyAction.ModeAlto] = () => ApplyDirectPowerMode("Alto"),
            [HotkeyAction.ModeMaximo] = () => ApplyDirectPowerMode("Máximo"),
        });
        if (RegisterInitialHotkeys(_settings, _hotkeyWindow.Register, out _hotkeyStates) is { } hotkeyError)
            ShowError(CreateHotkeyRegistrationError(hotkeyError, RetryInitialHotkeys));
        SyncSettingsViews();
        RefreshPowerState(syncControls: true);
        RefreshDisplayState();
        _sensors.SnapshotUpdated += OnSensorSnapshot;
        _sensors.NetworkAdaptersListed += OnNetworkAdaptersListed;
        UpdatePillVisibility();
        _processTimerActive = BackgroundTimers.ShouldPollProcesses(_settings);
        var (procDue, procPeriod) = BackgroundTimers.Schedule(_processTimerActive, 0, BackgroundTimers.ProcessPollPeriodMs);
        _processTimer = new System.Threading.Timer(_ => PollProcesses(), null, procDue, procPeriod);
        // Primeira procura 30 s depois de abrir (não disputa a partida); depois confere de hora em hora se já passou um dia.
        _updateTimer = new System.Threading.Timer(_ => StartUpdateCheck(), null, 30_000, 3_600_000);
        _activityMonitor = new SystemActivityMonitor(OnPlanChanged, OnActivityModeChanged, OnPowerStatusChanged, OnSessionLockChanged);
        _displaySyncDebouncer = new DisplaySyncDebouncer(OnDisplayOrPowerDebounced, CanRunDisplayDebouncer);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Tick += (_, _) => OnTick();
        _ipcServer = new IpcCommandServer(HandleIpcRequestAsync);
        SyncKeepAwakeLock();
        if (showPanel) ShowPanel();
        SyncBackgroundTimers();
        SyncSensorPolling();
    }

    private SystemActivityMode ActivityMode => _activityMonitor?.Mode ?? SystemActivityMode.Active;

    private bool IsAnyUiVisible => ComputeAnyUiVisible(
        ActivityMode,
        _panel.Visible,
        _panel.WindowState,
        _pill.Visible,
        _flyout.IsActive,
        _menuOpen,
        _quick.Visible);

    /// <summary>Indica se alguma superfície visível do app exige cadência ativa enquanto o sistema está ativo.</summary>
    internal static bool ComputeAnyUiVisible(
        SystemActivityMode activityMode,
        bool panelVisible,
        FormWindowState panelWindowState,
        bool pillVisible,
        bool flyoutActive,
        bool menuOpen,
        bool quickVisible) =>
        activityMode == SystemActivityMode.Active
        && ((panelVisible && panelWindowState != FormWindowState.Minimized)
            || pillVisible
            || flyoutActive
            || menuOpen
            || quickVisible);

    private void OnQuickVisibilityChanged(object? sender, EventArgs e)
    {
        if (!_quick.Visible)
        {
            if (_quickOverPill) _flyout.CollapseFrom(_quick.ScreenBody); // antes de descobrir a pílula, para ela não piscar
            _quickOverPill = false;
            _pill.CoverByPanel(false);
        }
        SyncSensorPolling();
    }

    /// <summary>O painel rápido mudou de tamanho aberto (ex.: "Retomar automático" apareceu): continua preso à mesma borda.</summary>
    private void OnQuickSizeChanged(object? sender, EventArgs e)
    {
        if (!_quick.Visible || _positioningQuick) return;
        PositionQuickPanel();
    }

    private SensorDemand ComputeSensorDemand(bool monitorVisible, bool pillVisible, bool flyoutActive)
    {
        var metrics = _pillMetrics;
        return SensorService.ComputeDemand(
            monitorVisible,
            pillVisible,
            flyoutActive,
            pillShowsDisk: PillMetrics.Contains(metrics, PillMetric.Disk),
            pillShowsBattery: PillMetrics.Contains(metrics, PillMetric.Battery),
            gpuAlertEnabled: _settings.GpuAlertCelsius is not null,
            batteryAlertEnabled: _settings.LowBatteryAlertPercent is not null,
            pillShowsNetwork: PillMetrics.Contains(metrics, PillMetric.Network));
    }

    private SensorDemand CurrentSensorDemand =>
        ActivityMode != SystemActivityMode.Active
            ? SensorDemand.None
            : ComputeSensorDemand(_panel.IsMonitorVisible, _pill.Visible, _flyout.IsActive)
              | (_menuOpen ? SensorDemand.ActiveCadence : SensorDemand.None);

    private void SyncSensorPolling()
    {
        if (IsExiting) return;
        var mode = ActivityMode;
        var demand = CurrentSensorDemand;
        _sensors.SetDemand(demand);
        _sensors.SetPollIntervalMs(_settings.SensorPollIntervalMs);
        _sensors.SetPaused(SystemActivityPolicy.ShouldPauseSensors(_settings, mode));
        if (mode != SystemActivityMode.Active)
        {
            if (_timer.Enabled) _timer.Stop();
            return;
        }
        int pollIntervalMs = SensorService.PollIntervalMs(IsAnyUiVisible || demand.HasFlag(SensorDemand.ActiveCadence), _settings.SensorPollIntervalMs);
        int interval = Math.Min(pollIntervalMs, SensorService.IdlePollIntervalMs);
        if (_timer.Interval != interval) _timer.Interval = interval;
        if (!_timer.Enabled) _timer.Start();
    }

    private static int IconSize => SystemInformation.SmallIconSize.Width;

    private static PowerMode Cold => PowerService.ModeByName("Frio")!;

    private static PowerMode Economy => PowerService.ModeByName("Economia")!;

    private void PostToUi(Action action) => _panel.Post(action, () => IsExiting);

    /// <param name="tab">null mantém a aba em que o painel estava.</param>
    private void ShowPanel(PanelTab? tab = null)
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (tab is { } t) _panel.ShowTab(t);
        if (_panel.Tab == PanelTab.Monitor && ActivityMode == SystemActivityMode.Active)
            _sensors.SetDemand(ComputeSensorDemand(monitorVisible: true, _pill.Visible, _flyout.IsActive));
        RefreshPowerState(syncControls: true);
        RefreshDisplayState();
        MarkRuntimeErrorRead();
        _panel.Show();
        if (_panel.WindowState == FormWindowState.Minimized) _panel.WindowState = FormWindowState.Normal;
        _panel.RefreshMonitor();
        _panel.Activate();
        SyncSensorPolling();
    }

    private void RetryInitialHotkeys()
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (RegisterInitialHotkeys(_settings, _hotkeyWindow.Register, out _hotkeyStates) is { } hotkeyError)
            ShowError(CreateHotkeyRegistrationError(hotkeyError, RetryInitialHotkeys));
        SyncSettingsViews();
    }

    private void MarkRuntimeErrorRead()
    {
        if (!_runtimeError.IsUnread) return;
        _runtimeError = _runtimeError.MarkRead();
        if (!_panel.IsDisposed)
            _panel.SetRuntimeError(_runtimeError);
        UpdateIcon(force: true);
    }

    private void OnRuntimeErrorCleared()
    {
        if (!_runtimeError.Visible) return;
        _runtimeError = RuntimeErrorState.Hidden;
        UpdateIcon(force: true);
    }

    /// <summary>Outro programa trocou o plano de energia: o modo salvo é gravado no plano novo.</summary>
    private void OnPlanChanged()
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (_panel.InvokeRequired)
        {
            PostToUi(OnPlanChanged);
            return;
        }
        ReapplySavedProfile();
        if (!ExpireBackgroundIfDue() && BackgroundMode.IsOn(_settings))
        {
            CheckBackgroundPreExpiry();
            ReapplyBackground();
        }
        EvaluateClamshell(notifyOsd: true, reapply: true);
        RefreshPowerState(syncControls: true);
    }

    /// <summary>Mudança de alimentação AC/bateria ou retomada da suspensão: limpa o cache de bateria para refletir imediatamente.</summary>
    private void OnPowerStatusChanged()
    {
        if (IsExiting || _panel.IsDisposed) return;
        _sensors.InvalidateBatteryCache();
    }

    /// <summary>Coordena timers, coleta de sensores e flush do histórico ao alternar entre ativo, ocioso e suspenso.</summary>
    private void OnActivityModeChanged(SystemActivityMode previous, SystemActivityMode current)
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (_panel.InvokeRequired)
        {
            PostToUi(() => ApplyActivityModeChange(previous, current));
            return;
        }
        ApplyActivityModeChange(previous, current);
    }

    /// <summary>Reavalia o modo automático imediatamente ao bloquear/desbloquear mesmo quando a tela já estava desligada.</summary>
    private void OnSessionLockChanged(bool _)
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (_panel.InvokeRequired)
        {
            PostToUi(ApplySessionLockChange);
            return;
        }
        ApplySessionLockChange();
    }

    private void ApplySessionLockChange()
    {
        if (IsExiting || _panel.IsDisposed || ActivityMode == SystemActivityMode.Suspended) return;
        RunAutoMode();
    }

    private void ApplyActivityModeChange(SystemActivityMode previous, SystemActivityMode current)
    {
        if (IsExiting || _panel.IsDisposed) return;
        SyncBackgroundTimers();
        SyncSensorPolling();

        if (current == SystemActivityMode.Suspended)
        {
            _displaySyncDebouncer.Cancel();
            _history.Flush(SuspendFlushTimeoutMs);
            return;
        }

        if (current == SystemActivityMode.Active)
        {
            if (previous == SystemActivityMode.Suspended)
                _auto.ResetBrightness();
            if (ShouldResetDisplayLockOnActivityChange(current))
                _displayLockSuspendedForTurnOff = false;
            _displaySyncDebouncer.Cancel();
            _displayCache.Invalidate();
            if (!ExpireBackgroundIfDue())
                CheckBackgroundPreExpiry();
            SyncBackgroundExpiryTimer();
            EvaluateClamshell(notifyOsd: true, reapply: true);
            RefreshPowerState(syncControls: true);
            SyncDisplayState();
            _sensors.Wake();
        }

        RunAutoMode();
    }

    /// <summary>Indica se o bloqueio de tela suspenso por "Desligar a tela" deve ser liberado ao mudar o estado de atividade.</summary>
    internal static bool ShouldResetDisplayLockOnActivityChange(SystemActivityMode current) =>
        current == SystemActivityMode.Active;

    /// <summary>Concilia o estado de modo segundo plano persistido na inicialização, restaurando leases automáticos órfãos.</summary>
    internal static void ReconcileStartupBackgroundCore(
        Settings settings,
        Action expireBackground,
        Action disableStaleAutoLease,
        Action reapplyManualBackground)
    {
        if (BackgroundMode.IsExpired(settings))
            expireBackground();
        else if (BackgroundMode.IsOn(settings) && settings.BackgroundIsAutoLease)
            disableStaleAutoLease();
        else if (BackgroundMode.IsOn(settings))
            reapplyManualBackground();
    }

    /// <summary>Restaura configurações de energia no encerramento se houver lease automático de segundo plano ativo.</summary>
    internal static Settings RestoreAutoLeaseOnExitCore(
        Settings settings,
        bool isAutoLeaseActive,
        BackgroundMode.WriteFn writePlan,
        Action<Settings> save,
        Action? commit = null)
    {
        if (!BackgroundMode.IsOn(settings) || (!isAutoLeaseActive && !settings.BackgroundIsAutoLease))
            return settings;
        return BackgroundMode.Disable(settings, writePlan, save, commit);
    }

    private bool EffectiveKeepScreenOn =>
        BackgroundMode.IsOn(_settings)
        && !_displayLockSuspendedForTurnOff
        && (_settings.BackgroundKeepScreenOn || (_backgroundLease.IsAutoLeaseActive && _backgroundLease.AutoKeepScreenOn));

    private void SyncKeepAwakeLock() => _keepAwakeLock.Sync(EffectiveKeepScreenOn);

    private void TurnOffDisplay()
    {
        _displayLockSuspendedForTurnOff = true;
        _keepAwakeLock.Release();
        DisplayService.TurnOff();
    }

    private void ShowCustomBackgroundDialog(IWin32Window? owner = null, Rectangle? anchorWorkArea = null)
    {
        if (IsExiting || _panel.IsDisposed) return;
        using var dialog = new CustomBackgroundDialog(hasOwner: owner is not null, targetWorkingArea: anchorWorkArea);
        var result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (result == DialogResult.OK && dialog.SelectedUntilUtc is { } untilUtc)
            SetBackgroundUntil(untilUtc);
    }

    private void ToggleKeepScreenOn() =>
        ChangeSettings(s => s with { BackgroundKeepScreenOn = !s.BackgroundKeepScreenOn });

    /// <summary>Liga no plano ativo com a duração informada (null = indefinido), preservando snapshots existentes.</summary>
    private bool ApplyBackground(TimeSpan? duration = null, bool isAutoLease = false)
    {
        try
        {
            _settings = BackgroundMode.Enable(_settings, PowerService.ActivePlan(), PowerService.ReadPlan, PowerService.WritePlan, PersistSettings, duration, isAutoLease: isAutoLease, commit: PowerService.Commit);
            return true;
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: "Não foi possível ativar o modo segundo plano.",
                Guidance: "Verifique as permissões do plano de energia do Windows ou tente novamente.",
                TechnicalDetails: FormatExceptionDetails("ApplyBackground", ex),
                RetryAction: () => SetBackground(enable: true, duration),
                TargetTab: PanelTab.Settings));
            return false;
        }
        finally
        {
            SyncKeepAwakeLock();
            SyncBackgroundExpiryTimer();
        }
    }

    /// <summary>Liga no plano ativo até um prazo UTC específico, preservando snapshots existentes.</summary>
    private void SetBackgroundUntil(DateTime? untilUtc)
    {
        _displayLockSuspendedForTurnOff = false;
        try
        {
            _settings = BackgroundMode.EnableUntil(_settings, PowerService.ActivePlan(), PowerService.ReadPlan, PowerService.WritePlan, PersistSettings, untilUtc, isAutoLease: false, commit: PowerService.Commit);
            _backgroundLease.NotifyManualSessionStarted();
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: "Não foi possível ativar o modo segundo plano com prazo.",
                Guidance: "Verifique as permissões do plano de energia do Windows ou tente novamente.",
                TechnicalDetails: FormatExceptionDetails("SetBackgroundUntil", ex),
                RetryAction: () => SetBackgroundUntil(untilUtc),
                TargetTab: PanelTab.Settings));
        }
        finally
        {
            SyncKeepAwakeLock();
            SyncBackgroundExpiryTimer();
        }
        if (_activeBalloon is TrayBalloonKind.BackgroundPreExpiry or TrayBalloonKind.BackgroundExpired)
            ClearBalloon(ref _activeBalloon);
        RefreshPowerState();
        UpdateIcon(force: true);
    }

    /// <summary>Reaplica no plano ativo mantendo o prazo UTC salvo.</summary>
    private void ReapplyBackground()
    {
        try
        {
            _settings = BackgroundMode.EnableUntil(_settings, PowerService.ActivePlan(), PowerService.ReadPlan, PowerService.WritePlan, PersistSettings, _settings.BackgroundUntilUtc, isAutoLease: _settings.BackgroundIsAutoLease, commit: PowerService.Commit);
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: "Não foi possível reaplicar o modo segundo plano no plano de energia atual.",
                Guidance: "Tente reaplicar agora ou verifique as opções em Configurações.",
                TechnicalDetails: FormatExceptionDetails("ReapplyBackground", ex),
                RetryAction: ReapplyBackground,
                TargetTab: PanelTab.Settings));
        }
        finally
        {
            SyncKeepAwakeLock();
            SyncBackgroundExpiryTimer();
        }
    }

    private bool DisableBackground()
    {
        try
        {
            _settings = BackgroundMode.Disable(_settings, PowerService.WritePlan, PersistSettings, commit: PowerService.Commit);
            return true;
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: "Não foi possível desativar o modo segundo plano.",
                Guidance: "Não foi possível restaurar o plano de energia do Windows. Tente novamente.",
                TechnicalDetails: FormatExceptionDetails("DisableBackground", ex),
                RetryAction: () => SetBackground(enable: false),
                TargetTab: PanelTab.Settings));
            return false;
        }
        finally
        {
            SyncKeepAwakeLock();
            SyncBackgroundExpiryTimer();
            // Se o modo tampa fechada continuar aplicável após desligar o modo segundo plano manual, reaplica 0 em AC.
            EvaluateClamshell(notifyOsd: false, reapply: true);
        }
    }

    /// <summary>Estende o prazo ativo somando <paramref name="extra"/> sem sobrescrever snapshots salvos.</summary>
    private void ExtendBackground(TimeSpan extra)
    {
        _displayLockSuspendedForTurnOff = false;
        try
        {
            _settings = BackgroundMode.Extend(_settings, PowerService.ActivePlan(), PowerService.ReadPlan, PowerService.WritePlan, PersistSettings, extra, commit: PowerService.Commit);
            _backgroundLease.NotifyManualSessionStarted();
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: "Não foi possível estender o tempo do modo segundo plano.",
                Guidance: "Verifique as permissões do plano de energia do Windows ou tente novamente.",
                TechnicalDetails: FormatExceptionDetails("ExtendBackground", ex),
                RetryAction: () => ExtendBackground(extra),
                TargetTab: PanelTab.Settings));
        }
        finally
        {
            SyncKeepAwakeLock();
            SyncBackgroundExpiryTimer();
        }
        if (_activeBalloon is TrayBalloonKind.BackgroundPreExpiry or TrayBalloonKind.BackgroundExpired)
            ClearBalloon(ref _activeBalloon);
        RefreshPowerState();
        UpdateIcon(force: true);
    }

    private void SetBackground(bool enable, TimeSpan? duration = null)
    {
        _displayLockSuspendedForTurnOff = false;
        if (enable)
        {
            if (ApplyBackground(duration, isAutoLease: false))
            {
                _backgroundLease.NotifyManualSessionStarted();
                SyncKeepAwakeLock();
            }
        }
        else
        {
            if (DisableBackground())
            {
                _backgroundLease.NotifySessionStopped();
                SyncKeepAwakeLock();
            }
        }
        if (_activeBalloon is TrayBalloonKind.BackgroundPreExpiry or TrayBalloonKind.BackgroundExpired)
            ClearBalloon(ref _activeBalloon);
        RefreshPowerState(); // publica o novo estado a todas as janelas na hora, sem esperar a leitura de sensores
        UpdateIcon(force: true);
    }

    private bool ExpireBackgroundIfDue(bool notify = true)
    {
        if (!BackgroundMode.IsExpired(_settings)) return false;
        var expiredUntilUtc = _settings.BackgroundUntilUtc;
        _displayLockSuspendedForTurnOff = false;
        if (DisableBackground())
        {
            _backgroundLease.NotifySessionStopped();
            SyncKeepAwakeLock();
        }
        RefreshPowerState();
        UpdateIcon(force: true);
        if (notify && !BackgroundMode.IsOn(_settings) && _backgroundAlerts.TryMarkExpiredNotified(expiredUntilUtc))
        {
            var (kind, title, text) = PrepareBackgroundExpiredBalloon();
            ShowBalloon(kind, 10_000, title, text, ToolTipIcon.Info);
        }
        return true;
    }

    private void CheckBackgroundPreExpiry()
    {
        if (!BackgroundMode.IsOn(_settings) || _settings.BackgroundUntilUtc is not { } untilUtc) return;
        var nowUtc = DateTime.UtcNow;
        if (!_backgroundAlerts.ShouldNotifyPreExpiry(isOn: true, untilUtc, nowUtc)) return;
        var (kind, title, text) = PrepareBackgroundPreExpiryBalloon(untilUtc, nowUtc);
        ShowBalloon(kind, 10_000, title, text, ToolTipIcon.Info);
        SyncBackgroundExpiryTimer();
    }

    private void SyncBackgroundExpiryTimer()
    {
        if (IsExiting || _backgroundExpiryTimer is null) return;
        int dueMs = _backgroundAlerts.NextDueTimeMs(BackgroundMode.IsOn(_settings), _settings.BackgroundUntilUtc, DateTime.UtcNow);
        _backgroundExpiryTimer.Change(dueMs, Timeout.Infinite);
    }

    private void OnBackgroundExpiryTimer()
    {
        if (IsExiting) return;
        PostToUi(() =>
        {
            if (IsExiting || _panel.IsDisposed) return;
            if (!ExpireBackgroundIfDue())
            {
                CheckBackgroundPreExpiry();
                SyncBackgroundExpiryTimer();
            }
        });
    }

    private void UpdateBackgroundMenu(bool background, DateTime? untilUtc)
    {
        bool keepScreenOn = background ? EffectiveKeepScreenOn : _settings.BackgroundKeepScreenOn;
        bool autoLease = background && _backgroundLease.IsAutoLeaseActive;
        string? autoProc = autoLease ? _backgroundLease.AutoProcessName : null;
        if (_background.Checked != background)
            _background.Checked = background;
        _backgroundMenuItems.Sync(background, untilUtc, keepScreenOn: keepScreenOn, isAutoProcessLease: autoLease, autoProcessName: autoProc);

        string nextText;
        if (!background)
        {
            nextText = "Modo segundo plano";
        }
        else
        {
            string screenSuffix = keepScreenOn ? " · tela ligada" : "";
            if (untilUtc is not { } until)
            {
                nextText = autoLease
                    ? $"Modo segundo plano (automático{screenSuffix})"
                    : $"Modo segundo plano (indefinido{screenSuffix})";
            }
            else
            {
                var rem = BackgroundMode.Remaining(until) ?? TimeSpan.Zero;
                nextText = $"Modo segundo plano ({BackgroundMode.FormatRemaining(rem)}{screenSuffix})";
            }
        }

        if (!string.Equals(_background.Text, nextText, StringComparison.Ordinal))
            _background.Text = nextText;
    }

    private static void StyleSubMenu(ToolStripMenuItem item)
    {
        item.DropDown.BackColor = Theme.Bg;
        item.DropDown.ForeColor = Theme.Fg;
    }

    /// <summary>Popula o submenu de indicadores da pílula na ordem canônica fixa.</summary>
    internal static void BuildPillMetricsMenuCore(
        ToolStripMenuItem submenu,
        IDictionary<PillMetric, ToolStripMenuItem> items,
        Action<PillMetric> onToggle)
    {
        foreach (var old in items.Values)
            old.Dispose();
        items.Clear();
        submenu.DropDownItems.Clear();

        foreach (var metric in PillMetrics.All)
        {
            var m = metric;
            var item = new ToolStripMenuItem(PillMetrics.DisplayName(m), null, (_, _) => onToggle(m));
            items[m] = item;
            submenu.DropDownItems.Add(item);
        }
    }

    /// <summary>Sincroniza marcação e bloqueio do último indicador restante no submenu da pílula.</summary>
    internal static void SyncPillMetricsMenuCore(
        IReadOnlyDictionary<PillMetric, ToolStripMenuItem> items,
        IEnumerable<string>? configuredIds)
    {
        var active = PillMetrics.Resolve(configuredIds);
        foreach (var (metric, item) in items)
        {
            bool isChecked = PillMetrics.Contains(active, metric);
            item.Checked = isChecked;
            item.Enabled = !(isChecked && active.Length == 1);
        }
    }

    private void TogglePillMetric(PillMetric metric)
    {
        var next = PillMetrics.Toggle(_settings.PillMetrics, metric);
        if (next is null) return;
        ChangeSettings(s => s with { PillMetrics = next });
    }

    /// <summary>Popula o submenu de opacidade da pílula com os presets fixos (100%, 80%, 60%, 40%).</summary>
    internal static void BuildPillOpacityMenuCore(
        ToolStripMenuItem submenu,
        IDictionary<int, ToolStripMenuItem> items,
        Action<int> onSelect)
    {
        foreach (var old in items.Values)
            old.Dispose();
        items.Clear();
        submenu.DropDownItems.Clear();

        foreach (int preset in PillOpacityPresets)
        {
            int value = preset;
            var item = new ToolStripMenuItem($"{value}%", null, (_, _) => onSelect(value));
            items[value] = item;
            submenu.DropDownItems.Add(item);
        }
    }

    /// <summary>Sincroniza o item marcado no submenu de opacidade da pílula.</summary>
    internal static void SyncPillOpacityMenuCore(
        IReadOnlyDictionary<int, ToolStripMenuItem> items,
        int opacityPercent)
    {
        int clamped = SettingsStore.ClampPillOpacity(opacityPercent);
        foreach (var (preset, item) in items)
            item.Checked = preset == clamped;
    }

    private void SetPillOpacity(int percent) =>
        ChangeSettings(s => s with { PillOpacityPercent = SettingsStore.ClampPillOpacity(percent) });

    private void RebuildProfileMenu() => RebuildProfileMenuCore(
        _menu.Items,
        _profileStartSeparator,
        _customProfilesMenu,
        _builtInProfileItems,
        _customProfileItems,
        _profileItems,
        _settings.CustomProfiles,
        _modeState.State?.Mode,
        mode => ApplyMode(mode));

    /// <summary>Reconstrói os itens de modo de energia mantendo os 6 modos integrados na raiz e os personalizados em submenu dedicado.</summary>
    internal static void RebuildProfileMenuCore(
        ToolStripItemCollection rootItems,
        ToolStripSeparator profileStartSeparator,
        ToolStripMenuItem customProfilesMenu,
        List<ToolStripMenuItem> builtInItems,
        List<ToolStripMenuItem> customItems,
        Dictionary<PowerMode, ToolStripMenuItem> profileItems,
        IEnumerable<CustomPowerProfile>? customProfiles,
        PowerMode? activeMode,
        Action<PowerMode> onSelect)
    {
        foreach (var old in builtInItems)
        {
            old.Dispose();
            rootItems.Remove(old);
        }
        builtInItems.Clear();

        foreach (var old in customItems)
        {
            old.Dispose();
            customProfilesMenu.DropDownItems.Remove(old);
        }
        customItems.Clear();
        profileItems.Clear();

        int insertAt = rootItems.IndexOf(profileStartSeparator) + 1;
        if (insertAt <= 0) return;

        foreach (var mode in PowerService.Modes)
        {
            var m = mode;
            var item = new ToolStripMenuItem(m.Name, null, (_, _) => onSelect(m))
            {
                ToolTipText = m.Description,
                Checked = m == activeMode,
            };
            builtInItems.Add(item);
            profileItems[m] = item;
            rootItems.Insert(insertAt++, item);
        }

        bool activeIsCustom = false;
        foreach (var profile in PowerService.NormalizeCustomProfiles(customProfiles))
        {
            var m = PowerService.ToPowerMode(profile);
            bool isChecked = m == activeMode;
            if (isChecked) activeIsCustom = true;
            var item = new ToolStripMenuItem(m.Name, null, (_, _) => onSelect(m))
            {
                ToolTipText = m.Description,
                Checked = isChecked,
            };
            customItems.Add(item);
            profileItems[m] = item;
            customProfilesMenu.DropDownItems.Add(item);
        }

        customProfilesMenu.Visible = customItems.Count > 0;
        customProfilesMenu.Checked = activeIsCustom;
    }

    private void SyncCustomProfiles()
    {
        RebuildProfileMenu();
        _panel.SetCustomProfiles(_settings.CustomProfiles);
        _quick.SetCustomProfiles(_settings.CustomProfiles);
        if (_quick.Visible) PositionQuickPanel();
    }

    private string? SaveCustomProfile(string name, uint turbo, uint limit, string? replaceName)
    {
        var (nextSettings, savedMode, error) = PowerService.SaveCustomProfile(_settings, name, turbo, limit, replaceName);
        if (error is not null || savedMode is null) return error;

        if (!TrySaveSettings(nextSettings)) return "Não consegui salvar as configurações.";
        SyncCustomProfiles();
        SyncSettingsViews();
        ApplyMode(savedMode);
        return null;
    }

    private void DeleteCustomProfile(string name)
    {
        var (nextSettings, removed) = PowerService.DeleteCustomProfile(_settings, name);
        if (!removed) return;

        if (!TrySaveSettings(nextSettings)) return;
        if (_auto.Wanted is { } wanted && string.Equals(wanted.Name, name, StringComparison.OrdinalIgnoreCase))
            _auto.Reset();
        SyncCustomProfiles();
        SyncSettingsViews();
        RefreshPowerState(syncControls: true);
        UpdateIcon(force: true);
    }

    private void ReapplySavedProfile()
    {
        var saved = PowerService.ModeByName(_settings.Profile, _settings.CustomProfiles);
        if (saved is null || PowerService.Current(_settings.CustomProfiles, _settings.Profile) == saved) return;
        try { PowerService.Apply(saved); }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: $"Não foi possível reaplicar o modo {saved.Name}.",
                Guidance: "O plano de energia do Windows recusou a alteração. Tente novamente ou abra as Configurações.",
                TechnicalDetails: FormatExceptionDetails($"ReapplySavedProfile({saved.Name})", ex),
                RetryAction: ReapplySavedProfile,
                TargetTab: PanelTab.Settings));
        }
    }

    /// <summary>Retorna o próximo modo de energia no catálogo (incluindo perfis personalizados); envolve para Economia e começa em Economia quando Personalizado.</summary>
    internal static PowerMode NextPowerMode(PowerMode? current, IEnumerable<CustomPowerProfile>? customProfiles = null)
    {
        var modes = PowerService.AllModes(customProfiles);
        if (current is null) return modes[0];
        int index = Array.IndexOf(modes, current);
        if (index < 0)
        {
            for (int i = 0; i < modes.Length; i++)
                if (string.Equals(modes[i].Name, current.Name, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        return index < 0 ? modes[0] : modes[(index + 1) % modes.Length];
    }

    /// <summary>Retorna o modo de energia anterior no catálogo (incluindo perfis personalizados); envolve de Economia para o último.</summary>
    internal static PowerMode PreviousPowerMode(PowerMode? current, IEnumerable<CustomPowerProfile>? customProfiles = null)
    {
        var modes = PowerService.AllModes(customProfiles);
        if (current is null) return modes[^1];
        int index = Array.IndexOf(modes, current);
        if (index < 0)
        {
            for (int i = 0; i < modes.Length; i++)
                if (string.Equals(modes[i].Name, current.Name, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        return index < 0 ? modes[^1] : modes[(index - 1 + modes.Length) % modes.Length];
    }

    private void CyclePowerMode()
    {
        if (IsExiting || _panel.IsDisposed) return;
        var current = _modeState.State is { } state ? state.Mode : PowerService.Current(_settings.CustomProfiles, _settings.Profile);
        var next = NextPowerMode(current, _settings.CustomProfiles);
        if (ApplyMode(next)) ShowModeToast(next, isAuto: false);
    }

    private void CyclePowerModeBackward()
    {
        if (IsExiting || _panel.IsDisposed) return;
        var current = _modeState.State is { } state ? state.Mode : PowerService.Current(_settings.CustomProfiles, _settings.Profile);
        var prev = PreviousPowerMode(current, _settings.CustomProfiles);
        if (ApplyMode(prev)) ShowModeToast(prev, isAuto: false);
    }

    private void ApplyDirectPowerMode(string modeName)
    {
        if (IsExiting || _panel.IsDisposed) return;
        var mode = PowerService.ModeByName(modeName);
        if (mode is not null && ApplyMode(mode))
            ShowModeToast(mode, isAuto: false);
    }

    private void TogglePillVisibilityByHotkey()
    {
        if (IsExiting || _panel.IsDisposed) return;
        bool nextShow = !_settings.ShowPill;
        if (ChangeSettings(s => s with { ShowPill = nextShow }) is null && _settings.ShowModeOsd && !_modeToast.IsDisposed)
            _modeToast.ShowMessage("Pílula flutuante", nextShow ? "Visível" : "Oculta");
    }

    private void TogglePillClickThroughByHotkey()
    {
        if (IsExiting || _panel.IsDisposed) return;
        bool nextClickThrough = !_settings.PillClickThrough;
        if (ChangeSettings(s => s with { PillClickThrough = nextClickThrough }) is null && _settings.ShowModeOsd && !_modeToast.IsDisposed)
            _modeToast.ShowMessage("Cliques na pílula", nextClickThrough ? "Ignorados (click-through)" : "Ativados");
    }

    private void ToggleBackgroundByHotkey()
    {
        if (IsExiting || _panel.IsDisposed) return;
        bool enable = !BackgroundMode.IsOn(_settings);
        SetBackground(enable: enable);
        bool isNowOn = BackgroundMode.IsOn(_settings);
        if (isNowOn == enable && _settings.ShowModeOsd && !_modeToast.IsDisposed)
            _modeToast.ShowMessage("Modo segundo plano", isNowOn ? "Ativo" : "Desativado");
    }

    private void ShowModeToast(PowerMode mode, bool isAuto, string? reason = null)
    {
        if (IsExiting || _modeToast.IsDisposed || !_settings.ShowModeOsd) return;
        string? detail = isAuto ? reason : mode.Description;
        _modeToast.ShowMode(mode.Name, isAuto, detail: detail, accentColor: PillForm.ModeColor(mode));
    }

    private void ResumeAutoMode()
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (_settings.Auto is not { Enabled: true }) return;
        _auto.Reset();
        RunAutoMode();
        RefreshPowerState(syncControls: true);
    }

    private void ShowClamshellToast(ClamshellTransition transition)
    {
        if (IsExiting || _modeToast.IsDisposed || !_settings.ShowModeOsd) return;
        if (transition == ClamshellTransition.None) return;
        string subtitle = transition == ClamshellTransition.Activated
            ? "Automático · ativo"
            : "Automático · restaurado";
        _modeToast.ShowMessage("Tampa fechada", subtitle);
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
            TrySaveSettings(_settings with { Profile = saveAs });
        }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: $"Não foi possível aplicar o modo {label}.",
                Guidance: "O plano de energia do Windows recusou a alteração. Tente novamente ou verifique as permissões.",
                TechnicalDetails: FormatExceptionDetails($"ApplyMode({label})", ex),
                RetryAction: () => Apply(label, apply, saveAs),
                TargetTab: PanelTab.Settings));
            ok = false;
        }
        RefreshPowerState(syncControls: true);
        UpdateIcon(force: true);
        return ok;
    }

    /// <summary>Executa a transição de configurações com commit condicionado à persistência e rollback de atalhos em falha.</summary>
    internal static string? ChangeSettingsCore(
        Settings previous,
        Func<Settings, Settings> edit,
        Func<HotkeyAction, string?, bool> registerHotkey,
        Func<HotkeyAction, bool> isHotkeyRegistered,
        IDictionary<HotkeyAction, HotkeySlotState> hotkeyStates,
        bool installing,
        UpdateInfo? currentUpdate,
        UpdateUiState currentUpdateState,
        Func<Settings, bool> trySave,
        Action<Settings, UpdateInfo?, UpdateUiState, bool> commitRuntime,
        Action<Settings, bool> applyPostSave,
        Action syncViews,
        HotkeyAction? retryHotkey = null)
    {
        var next = edit(previous);
        var (resolved, error) = ReconcileHotkeys(previous, next, registerHotkey, isHotkeyRegistered, retryHotkey, hotkeyStates);
        next = resolved;
        var updateChange = PrepareUpdateSettingsChange(previous, next, installing, currentUpdate, currentUpdateState);
        next = updateChange.AdjustedNext;

        if (!trySave(next))
        {
            RollbackHotkeys(previous, resolved, registerHotkey, isHotkeyRegistered, hotkeyStates);
            syncViews();
            const string saveFailed = "Não consegui salvar as configurações.";
            return string.IsNullOrWhiteSpace(error) ? saveFailed : $"{error} {saveFailed}";
        }

        bool invalidateUpdate = next.CheckUpdates != previous.CheckUpdates || next.UpdateBeta != previous.UpdateBeta;
        commitRuntime(next, updateChange.NextUpdate, updateChange.NextUiState, invalidateUpdate);
        syncViews();
        applyPostSave(next, updateChange.TriggerCheck);
        return error;
    }

    /// <summary>Única porta para mudar configurações (aba Configurações e menu da bandeja). Devolve o erro para mostrar, ou null.</summary>
    private string? ChangeSettings(Func<Settings, Settings> edit, HotkeyAction? retryHotkey = null)
    {
        var previous = _settings;
        return ChangeSettingsCore(
            previous,
            edit,
            _hotkeyWindow.Register,
            _hotkeyWindow.IsRegistered,
            _hotkeyStates,
            _installing,
            _update,
            _updateState,
            TrySaveSettings,
            commitRuntime: (committed, nextUpdate, nextUpdateState, invalidateUpdate) =>
            {
                bool durationChanged = committed.AlertSeconds != previous.AlertSeconds;
                if (committed.AlertCelsius != previous.AlertCelsius || durationChanged)
                    _alert = new TempAlert(committed.AlertCelsius, TimeSpan.FromSeconds(committed.AlertSeconds));
                if (committed.GpuAlertCelsius != previous.GpuAlertCelsius || durationChanged)
                    _gpuAlert = CreateGpuAlert(committed);
                if (committed.RamAlertPercent != previous.RamAlertPercent || durationChanged)
                    _ramAlert = CreateRamAlert(committed);
                if (committed.LowBatteryAlertPercent != previous.LowBatteryAlertPercent || durationChanged)
                    _batteryAlert = CreateBatteryAlert(committed);
                if (!CustomProfilesEqual(previous.CustomProfiles, committed.CustomProfiles) || !Equals(previous.Auto, committed.Auto))
                    _auto.Reset();
                if (invalidateUpdate)
                    InvalidateUpdateCheck();
                _update = nextUpdate;
                _updateState = nextUpdateState;
            },
            applyPostSave: (committed, triggerUpdateCheck) =>
            {
                if (!committed.ShowModeOsd)
                    _modeToast.HideToast();
                bool thresholdsChanged = committed.AlertCelsius != previous.AlertCelsius
                    || committed.GpuAlertCelsius != previous.GpuAlertCelsius
                    || committed.RamAlertPercent != previous.RamAlertPercent
                    || committed.LowBatteryAlertPercent != previous.LowBatteryAlertPercent;
                if (thresholdsChanged)
                {
                    ApplyMetricThresholds(committed);
                    UpdateIcon(force: true);
                }
                _pill.SetMetrics(_pillMetrics);
                _pill.LockPosition = committed.PillLockPosition;
                _pill.ClickThrough = committed.PillClickThrough;
                _pill.OpacityPercent = SettingsStore.ClampPillOpacity(committed.PillOpacityPercent);
                if (!string.Equals(committed.NetworkAdapter, previous.NetworkAdapter, StringComparison.OrdinalIgnoreCase))
                    _sensors.SetNetworkAdapter(committed.NetworkAdapter);
                if (committed.PillClickThrough)
                    _flyout.Hide();
                SyncBackgroundTimers();
                UpdatePillVisibility();
                SyncSensorPolling();
                if (committed.AutoRefreshRate != previous.AutoRefreshRate || !Equals(previous.Auto, committed.Auto))
                {
                    if (ActivityMode == SystemActivityMode.Active) SyncDisplayState();
                    else if (!committed.AutoRefreshRate && !AutoMode.HasProgramRefreshRateRules(committed.Auto)) _auto.ResetRefreshRate();
                }
                if (committed.AutoBrightness != previous.AutoBrightness
                    || committed.AutoBrightnessBattery != previous.AutoBrightnessBattery
                    || committed.AutoBrightnessAc != previous.AutoBrightnessAc)
                {
                    if (!committed.AutoBrightness)
                        _auto.ResetBrightness();
                    else if (ActivityMode == SystemActivityMode.Active)
                        RunAutoBrightness();
                }
                if (committed.AutoClamshell != previous.AutoClamshell)
                    EvaluateClamshell(notifyOsd: true, reportError: true);
                var powerReconciliation = PlanPostSavePowerReconciliation(previous, committed);
                if (powerReconciliation.ReapplySavedProfile)
                    ReapplySavedProfile();
                if (powerReconciliation.SyncKeepAwakeLock)
                {
                    _displayLockSuspendedForTurnOff = false;
                    SyncKeepAwakeLock();
                }
                if (powerReconciliation.ReapplySavedProfile || powerReconciliation.SyncKeepAwakeLock)
                {
                    RefreshPowerState(syncControls: powerReconciliation.ReapplySavedProfile);
                    UpdateIcon(force: true);
                }
                if (triggerUpdateCheck) StartUpdateCheck(manual: false, supersede: true);
            },
            syncViews: () =>
            {
                if (!CustomProfilesEqual(previous.CustomProfiles, _settings.CustomProfiles))
                    SyncCustomProfiles();
                SyncSettingsViews();
            },
            retryHotkey: retryHotkey);
    }

    /// <summary>Decisão pura de reconciliação pós-gravação para plano de energia e bloqueio de tela.</summary>
    internal readonly record struct PostSavePowerReconciliation(bool ReapplySavedProfile, bool SyncKeepAwakeLock);

    /// <summary>Determina se uma mudança persistida em <see cref="Settings"/> exige reaplicar o perfil salvo ou sincronizar o bloqueio de tela.</summary>
    internal static PostSavePowerReconciliation PlanPostSavePowerReconciliation(Settings previous, Settings committed)
    {
        bool profileChanged = !string.Equals(previous.Profile, committed.Profile, StringComparison.OrdinalIgnoreCase)
            || !CustomProfilesEqual(previous.CustomProfiles, committed.CustomProfiles);
        bool reapplySavedProfile = profileChanged && committed.Auto is not { Enabled: true };
        bool syncKeepAwakeLock = committed.BackgroundKeepScreenOn != previous.BackgroundKeepScreenOn;
        return new PostSavePowerReconciliation(reapplySavedProfile, syncKeepAwakeLock);
    }

    private static bool CustomProfilesEqual(List<CustomPowerProfile>? a, List<CustomPowerProfile>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        int countA = a?.Count ?? 0;
        int countB = b?.Count ?? 0;
        if (countA != countB) return false;
        for (int i = 0; i < countA; i++)
        {
            if (a![i] != b![i]) return false;
        }
        return true;
    }

    /// <summary>Exporta as configurações portáveis atuais para um arquivo JSON escolhido pelo usuário.</summary>
    private SettingsBackupResult ExportSettingsToFile(string path)
    {
        try
        {
            SettingsStore.ExportPortable(path, _settings, Application.ProductVersion);
            return new SettingsBackupResult(true, $"Configurações exportadas para {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Shared.Error("Backup", "Falha ao exportar configurações.", ex);
            return new SettingsBackupResult(false, $"Não consegui exportar as configurações: {ex.Message}");
        }
    }

    private DiagnosticData CollectDiagnosticData(bool includeLogs)
    {
        uint turbo = PowerService.GetTurbo();
        uint limit = PowerService.GetLimit();
        var current = PowerService.Current(_settings.CustomProfiles, _settings.Profile);
        var compared = current ?? PowerService.ModeByName(_settings.Profile, _settings.CustomProfiles);
        List<DiagRow>? rows = compared is null ? null : PowerDiagnostics.Rows(compared, PowerService.Read);
        Guid? overlay = compared is null ? null : PowerService.GetOverlay();
        var snapshot = _sensors.Latest;
        IReadOnlyList<string>? logs = includeLogs ? AppLogger.Shared.ReadTail() : null;

        return new DiagnosticData(
            AppVersion: Application.ProductVersion,
            Snapshot: snapshot,
            GpuTemp: snapshot?.GpuTemp,
            SensorError: _sensors.LastError,
            Turbo: turbo,
            Limit: limit,
            CurrentMode: current,
            ComparedMode: compared,
            PowerRows: rows,
            Overlay: overlay,
            RecentLogs: logs);
    }

    private string BuildDiagnosticsReportText()
    {
        var data = CollectDiagnosticData(includeLogs: true);
        _settingsPage.ShowDiagnosticsSummary(DiagnosticReport.SummarizeAlignment(data.ComparedMode, data.PowerRows, data.Overlay));
        return DiagnosticReport.Build(data, includeLogs: true);
    }

    private DiagnosticsActionResult ExportDiagnosticsToFile(string path)
    {
        try
        {
            string report = BuildDiagnosticsReportText();
            DiagnosticReport.WriteToFile(path, report);
            return new DiagnosticsActionResult(true, $"Relatório salvo em {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Shared.Error("Diagnóstico", "Falha ao exportar relatório de diagnóstico.", ex);
            return new DiagnosticsActionResult(false, $"Não consegui salvar o relatório: {ex.Message}");
        }
    }

    private static DiagnosticsActionResult OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLogger.DefaultDir);
            Process.Start("explorer.exe", AppLogger.DefaultDir);
            return new DiagnosticsActionResult(true, "Pasta de logs aberta no Explorador de Arquivos.");
        }
        catch (Exception ex)
        {
            AppLogger.Shared.Error("Diagnóstico", "Falha ao abrir a pasta de logs.", ex);
            return new DiagnosticsActionResult(false, $"Não consegui abrir a pasta de logs: {ex.Message}");
        }
    }

    private void RefreshDiagnosticsSummary()
    {
        if (IsExiting || _panel.IsDisposed) return;
        try
        {
            var current = PowerService.Current(_settings.CustomProfiles, _settings.Profile);
            var compared = current ?? PowerService.ModeByName(_settings.Profile, _settings.CustomProfiles);
            List<DiagRow>? rows = compared is null ? null : PowerDiagnostics.Rows(compared, PowerService.Read);
            Guid? overlay = compared is null ? null : PowerService.GetOverlay();
            _settingsPage.ShowDiagnosticsSummary(DiagnosticReport.SummarizeAlignment(compared, rows, overlay));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("Diagnóstico", "Falha ao ler alinhamento do plano de energia.", ex);
            _settingsPage.ShowDiagnosticsSummary(new PowerAlignmentSummary(
                HasComparison: false,
                IsAligned: false,
                DiffCount: 0,
                ModeName: null,
                Text: $"Não consegui verificar o plano de energia: {ex.Message}"));
        }
    }

    private DiagnosticsActionResult ReapplyDiagnosticsMode() => ReapplyDiagnosticsModeCore(
        resolveComparedMode: () => PowerService.Current(_settings.CustomProfiles, _settings.Profile)
            ?? PowerService.ModeByName(_settings.Profile, _settings.CustomProfiles),
        applyMode: PowerService.Apply,
        readSummary: () =>
        {
            var current = PowerService.Current(_settings.CustomProfiles, _settings.Profile);
            var compared = current ?? PowerService.ModeByName(_settings.Profile, _settings.CustomProfiles);
            List<DiagRow>? rows = compared is null ? null : PowerDiagnostics.Rows(compared, PowerService.Read);
            Guid? overlay = compared is null ? null : PowerService.GetOverlay();
            return DiagnosticReport.SummarizeAlignment(compared, rows, overlay);
        },
        afterApply: () =>
        {
            RefreshPowerState(syncControls: true);
            RefreshDiagnosticsSummary();
        },
        onError: ex => AppLogger.Shared.Error("Diagnóstico", "Falha ao reaplicar modo de energia.", ex));

    /// <summary>Núcleo testável da reaplicação forçada do modo comparado na seção Diagnóstico e logs.</summary>
    internal static DiagnosticsActionResult ReapplyDiagnosticsModeCore(
        Func<PowerMode?> resolveComparedMode,
        Action<PowerMode> applyMode,
        Func<PowerAlignmentSummary> readSummary,
        Action? afterApply = null,
        Action<Exception>? onError = null)
    {
        var target = resolveComparedMode();
        if (target is null)
            return new DiagnosticsActionResult(false, "Nenhum modo salvo para reaplicar.");

        try
        {
            applyMode(target);
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return new DiagnosticsActionResult(false, $"Não consegui reaplicar o modo {target.Name}: {ex.Message}");
        }

        afterApply?.Invoke();
        var summary = readSummary();
        if (summary.IsAligned)
            return new DiagnosticsActionResult(true, $"Modo {target.Name} reaplicado. O plano de energia está alinhado.");

        if (summary.DriftItems is { Count: 1 } items && items[0].IsOverlay)
        {
            return new DiagnosticsActionResult(false, $"Modo {target.Name} reaplicado, mas o Windows recusou alterar o overlay de energia.");
        }

        string diffLabel = summary.DiffCount == 1 ? "diferença" : "diferenças";
        return new DiagnosticsActionResult(false, $"Modo {target.Name} reaplicado, mas ainda há {summary.DiffCount} {diffLabel} no plano de energia.");
    }

    /// <summary>Importa um arquivo JSON de backup portável e aplica todas as configurações válidas via <see cref="ChangeSettings"/>.</summary>
    private SettingsImportResult ImportSettingsFromFile(string path) =>
        ImportSettingsCore(
            path,
            () => _settings,
            edit =>
            {
                bool saved = false;
                string? error = ChangeSettings(s =>
                {
                    var next = edit(s);
                    saved = true;
                    return next;
                });
                // Detecta se a gravação falhou: ChangeSettingsCore inclui a mensagem fixa de erro de gravação.
                bool saveFailed = error is not null && error.Contains("Não consegui salvar as configurações.", StringComparison.Ordinal);
                return (saved && !saveFailed, error);
            });

    /// <summary>Núcleo testável de importação de backup: valida, aplica via <see cref="ChangeSettingsCore"/> e coleta eventuais conflitos de atalho.</summary>
    internal static SettingsImportResult ImportSettingsCore(
        string path,
        Func<Settings> getCurrent,
        Func<Func<Settings, Settings>, (bool Committed, string? Error)> applyChange)
    {
        var previous = getCurrent();
        if (!SettingsStore.TryImportPortableFile(path, previous, out var merged, out var parseError))
            return new SettingsImportResult(false, parseError ?? "Não foi possível importar o arquivo selecionado.");

        var (committed, changeError) = applyChange(_ => merged);
        if (!committed)
            return new SettingsImportResult(false, changeError ?? "Não consegui salvar as configurações importadas.");

        if (string.IsNullOrWhiteSpace(changeError))
            return new SettingsImportResult(true, "Configurações importadas com sucesso.");

        var current = getCurrent();
        var hotkeyWarnings = new Dictionary<HotkeyAction, string>();
        foreach (var slot in HotkeySlots)
        {
            string requested = slot.Get(merged) ?? "";
            string actual = slot.Get(current) ?? "";
            if (!string.IsNullOrWhiteSpace(requested) && !HotkeyService.SameBinding(requested, actual))
            {
                hotkeyWarnings[slot.Action] = string.IsNullOrWhiteSpace(actual)
                    ? $"Não consegui registrar {requested} (já em uso ou inválido). O atalho ficou desativado."
                    : $"Não consegui registrar {requested} (já em uso ou inválido). Ficou o atalho anterior.";
            }
        }

        return new SettingsImportResult(
            Success: true,
            Message: $"Configurações importadas com aviso nos atalhos: {changeError}",
            IsWarning: true,
            HotkeyWarnings: hotkeyWarnings.Count > 0 ? hotkeyWarnings : null);
    }

    private void OnHotkeyCaptureChanged(bool capturing)
    {
        if (_hotkeyWindow is null) return;
        var failed = _hotkeyWindow.SetCaptureSuspended(capturing);
        if (ApplyCaptureResumeFailures(failed, _hotkeyStates))
            SyncSettingsViews();
    }

    /// <summary>Marca como conflito os atalhos que falharam ao ser re-registrados após encerrar a captura.</summary>
    internal static bool ApplyCaptureResumeFailures(
        IReadOnlyList<(HotkeyAction Action, string Text)> failed,
        IDictionary<HotkeyAction, HotkeySlotState> slotStates)
    {
        if (failed.Count == 0) return false;
        foreach (var (action, text) in failed)
            slotStates[action] = HotkeySlotState.Conflict($"Não consegui registrar {text} (já em uso por outro programa).");
        return true;
    }

    /// <summary>Restaura os atalhos anteriores no sistema operacional e sincroniza o estado dos slots após falha de gravação.</summary>
    private static void RollbackHotkeys(
        Settings previous,
        Settings resolved,
        Func<HotkeyAction, string?, bool> register,
        Func<HotkeyAction, bool> isRegistered,
        IDictionary<HotkeyAction, HotkeySlotState> slotStates)
    {
        var rollbackBase = resolved;
        foreach (var slot in HotkeySlots)
        {
            string prevText = slot.Get(previous) ?? "";
            string resText = slot.Get(resolved) ?? "";
            if (prevText != resText)
            {
                register(slot.Action, "");
                rollbackBase = slot.Set(rollbackBase, "");
            }
        }

        ReconcileHotkeys(rollbackBase, previous, register, isRegistered, retryAction: null, slotStates);

        foreach (var slot in HotkeySlots)
        {
            string prevText = slot.Get(previous) ?? "";
            if (string.IsNullOrWhiteSpace(prevText))
            {
                slotStates[slot.Action] = HotkeySlotState.Disabled();
            }
            else if (isRegistered(slot.Action))
            {
                slotStates[slot.Action] = HotkeySlotState.Active();
            }
            else if (!HotkeyService.TryParse(prevText, out _, out _, out string? parseError))
            {
                slotStates[slot.Action] = HotkeySlotState.Invalid(parseError!);
            }
            else if (!slotStates.TryGetValue(slot.Action, out var existing) || !existing.IsError)
            {
                slotStates[slot.Action] = HotkeySlotState.Conflict($"Não consegui registrar {prevText} (já em uso por outro programa).");
            }
        }
    }

    private void SyncBackgroundTimers()
    {
        if (IsExiting || _processTimer is null) return;
        bool pollProcesses = BackgroundTimers.ShouldPollProcesses(_settings, ActivityMode);
        if (BackgroundTimers.Apply(_processTimer, ref _processTimerActive, pollProcesses, 0, BackgroundTimers.ProcessPollPeriodMs) && !pollProcesses)
            _running = AutoMode.EmptyProcessSet;
    }

    private void SetStartup(bool on)
    {
        try { _startup.Set(on, Environment.ProcessPath!); }
        catch (Exception ex)
        {
            ShowError(new RuntimeErrorState(
                Summary: on ? "Não foi possível ativar a inicialização com o Windows." : "Não foi possível desativar a inicialização com o Windows.",
                Guidance: "Verifique as permissões do registro do usuário ou tente novamente em Configurações.",
                TechnicalDetails: FormatExceptionDetails($"SetStartup({on})", ex),
                RetryAction: () => SetStartup(on),
                TargetTab: PanelTab.Settings));
        }
        SyncSettingsViews();
    }

    /// <summary>Retorna o texto canônico do atalho quando está ativo (e null se desativado, em conflito ou inválido).</summary>
    internal static string? ActiveShortcutText(
        Settings settings,
        HotkeyAction action,
        IReadOnlyDictionary<HotkeyAction, HotkeySlotState>? states = null)
    {
        if (states is not null && states.TryGetValue(action, out var state) && state.Status != HotkeyRegistrationStatus.Active)
            return null;

        string raw = action switch
        {
            HotkeyAction.DisplayOff => settings.Hotkey,
            HotkeyAction.CycleMode => settings.CycleModeHotkey,
            HotkeyAction.QuickPanel => settings.QuickPanelHotkey,
            HotkeyAction.CycleModeBackward => settings.CycleModeBackwardHotkey,
            HotkeyAction.TogglePill => settings.TogglePillHotkey,
            HotkeyAction.TogglePillClickThrough => settings.TogglePillClickThroughHotkey,
            HotkeyAction.ToggleBackground => settings.ToggleBackgroundHotkey,
            HotkeyAction.ModeEconomia => settings.ModeEconomiaHotkey,
            HotkeyAction.ModeFrio => settings.ModeFrioHotkey,
            HotkeyAction.ModeEficiencia => settings.ModeEficienciaHotkey,
            HotkeyAction.ModeEquilibrado => settings.ModeEquilibradoHotkey,
            HotkeyAction.ModeAlto => settings.ModeAltoHotkey,
            HotkeyAction.ModeMaximo => settings.ModeMaximoHotkey,
            _ => "",
        };
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return HotkeyService.TryFormat(raw, out string normalized, out _) ? normalized : null;
    }

    /// <summary>Monta o conjunto unificado de dicas de atalhos globais atualmente ativos.</summary>
    internal static HotkeyHintSet BuildHotkeyHints(
        Settings settings,
        IReadOnlyDictionary<HotkeyAction, HotkeySlotState> states) => new HotkeyHintSet(
            DisplayOff: ActiveShortcutText(settings, HotkeyAction.DisplayOff, states),
            CycleMode: ActiveShortcutText(settings, HotkeyAction.CycleMode, states),
            CycleModeBackward: ActiveShortcutText(settings, HotkeyAction.CycleModeBackward, states),
            QuickPanel: ActiveShortcutText(settings, HotkeyAction.QuickPanel, states),
            TogglePill: ActiveShortcutText(settings, HotkeyAction.TogglePill, states),
            TogglePillClickThrough: ActiveShortcutText(settings, HotkeyAction.TogglePillClickThrough, states),
            ToggleBackground: ActiveShortcutText(settings, HotkeyAction.ToggleBackground, states),
            ModeEconomia: ActiveShortcutText(settings, HotkeyAction.ModeEconomia, states),
            ModeFrio: ActiveShortcutText(settings, HotkeyAction.ModeFrio, states),
            ModeEficiencia: ActiveShortcutText(settings, HotkeyAction.ModeEficiencia, states),
            ModeEquilibrado: ActiveShortcutText(settings, HotkeyAction.ModeEquilibrado, states),
            ModeAlto: ActiveShortcutText(settings, HotkeyAction.ModeAlto, states),
            ModeMaximo: ActiveShortcutText(settings, HotkeyAction.ModeMaximo, states)).Normalized();

    /// <summary>Atualiza as dicas de atalhos globais ativos nos itens do menu da bandeja a partir de <see cref="HotkeyHintSet"/>.</summary>
    internal static void ApplyTrayShortcutHints(
        HotkeyHintSet shortcuts,
        ToolStripMenuItem displayOffItem,
        ToolStripMenuItem quickPanelItem,
        IReadOnlyDictionary<PowerMode, ToolStripMenuItem> profileItems,
        ToolStripMenuItem? pillItem = null,
        ToolStripMenuItem? pillClickThroughItem = null,
        ToolStripMenuItem? backgroundItem = null)
    {
        var s = (shortcuts ?? HotkeyHintSet.Empty).Normalized();
        ApplyTrayShortcutHints(
            displayOffItem,
            quickPanelItem,
            profileItems,
            s.DisplayOff,
            s.CycleMode,
            s.QuickPanel,
            cycleModeBackwardShortcut: s.CycleModeBackward,
            pillItem: pillItem,
            togglePillShortcut: s.TogglePill,
            pillClickThroughItem: pillClickThroughItem,
            togglePillClickThroughShortcut: s.TogglePillClickThrough,
            backgroundItem: backgroundItem,
            toggleBackgroundShortcut: s.ToggleBackground,
            directModeShortcuts: s.ToDirectModeDictionary());
    }

    /// <summary>Atualiza as dicas de atalhos globais ativos nos itens do menu da bandeja.</summary>
    internal static void ApplyTrayShortcutHints(
        ToolStripMenuItem displayOffItem,
        ToolStripMenuItem quickPanelItem,
        IReadOnlyDictionary<PowerMode, ToolStripMenuItem> profileItems,
        string? displayOffShortcut,
        string? cycleModeShortcut,
        string? quickPanelShortcut,
        string? cycleModeBackwardShortcut = null,
        ToolStripMenuItem? pillItem = null,
        string? togglePillShortcut = null,
        ToolStripMenuItem? pillClickThroughItem = null,
        string? togglePillClickThroughShortcut = null,
        ToolStripMenuItem? backgroundItem = null,
        string? toggleBackgroundShortcut = null,
        IReadOnlyDictionary<string, string?>? directModeShortcuts = null)
    {
        displayOffItem.ShortcutKeyDisplayString = displayOffShortcut ?? "";
        displayOffItem.ToolTipText = string.IsNullOrWhiteSpace(displayOffShortcut)
            ? DisplayOffMenuTip
            : $"{DisplayOffMenuTip} Atalho: {displayOffShortcut}.";

        quickPanelItem.ShortcutKeyDisplayString = quickPanelShortcut ?? "";
        quickPanelItem.ToolTipText = string.IsNullOrWhiteSpace(quickPanelShortcut)
            ? QuickPanelMenuTip
            : $"{QuickPanelMenuTip} Atalho: {quickPanelShortcut}.";

        if (pillItem is not null)
        {
            pillItem.ShortcutKeyDisplayString = togglePillShortcut ?? "";
            pillItem.ToolTipText = string.IsNullOrWhiteSpace(togglePillShortcut)
                ? PillMenuTip
                : $"{PillMenuTip} Atalho: {togglePillShortcut}.";
        }

        if (pillClickThroughItem is not null)
        {
            pillClickThroughItem.ShortcutKeyDisplayString = togglePillClickThroughShortcut ?? "";
            pillClickThroughItem.ToolTipText = string.IsNullOrWhiteSpace(togglePillClickThroughShortcut)
                ? PillClickThroughMenuTip
                : $"{PillClickThroughMenuTip} Atalho: {togglePillClickThroughShortcut}.";
        }

        if (backgroundItem is not null)
        {
            backgroundItem.ShortcutKeyDisplayString = toggleBackgroundShortcut ?? "";
            backgroundItem.ToolTipText = string.IsNullOrWhiteSpace(toggleBackgroundShortcut)
                ? BackgroundMenuTip
                : $"{BackgroundMenuTip} Atalho: {toggleBackgroundShortcut}.";
        }

        foreach (var (mode, item) in profileItems)
        {
            string? directShortcut = directModeShortcuts is not null && directModeShortcuts.TryGetValue(mode.Name, out var ds) ? ds : null;
            item.ShortcutKeyDisplayString = directShortcut ?? "";

            var parts = new List<string> { mode.Description };
            if (!string.IsNullOrWhiteSpace(directShortcut))
                parts.Add($"Atalho: {directShortcut}.");
            if (!string.IsNullOrWhiteSpace(cycleModeShortcut))
                parts.Add($"Alternar modo: {cycleModeShortcut}.");
            if (!string.IsNullOrWhiteSpace(cycleModeBackwardShortcut))
                parts.Add($"Modo anterior: {cycleModeBackwardShortcut}.");
            item.ToolTipText = string.Join(" ", parts);
        }
    }

    /// <summary>Menu da bandeja, painel rápido e aba Configurações mostram o que está salvo.</summary>
    private void SyncSettingsViews()
    {
        bool startup = _startup.IsEnabled;
        _pillItem.Checked = _settings.ShowPill;
        _pillLockItem.Checked = _settings.PillLockPosition;
        _pillClickThroughItem.Checked = _settings.PillClickThrough;
        SyncPillOpacityMenuCore(_pillOpacityItems, _settings.PillOpacityPercent);
        SyncPillMetricsMenuCore(_pillMetricItems, _settings.PillMetrics);
        _startupItem.Checked = startup;
        _autoCoolItem.Checked = _settings.AutoCool;
        _autoModeItem.Checked = _settings.Auto is { Enabled: true };
        _autoRefreshRateItem.Checked = _settings.AutoRefreshRate;
        _autoBrightnessItem.Checked = _settings.AutoBrightness;
        _autoBrightnessItem.Text = $"Brilho automático ({DisplayService.ClampBrightness(_settings.AutoBrightnessBattery)}% / {DisplayService.ClampBrightness(_settings.AutoBrightnessAc)}%)";
        _autoClamshellItem.Checked = _settings.AutoClamshell;
        UpdateClamshellMenuText();
        if (_updateItem is not null) ShowUpdate(); // ligar/desligar a procura esconde ou mostra o aviso na hora
        _autoCoolItem.Text = $"Trocar para Frio acima de {_settings.AlertCelsius:0} °C";
        _autoCoolItem.ToolTipText = $"Quando passar de {_settings.AlertCelsius:0} °C por {_settings.AlertSeconds} s, desliga o turbo sozinho.";
        var shortcuts = BuildHotkeyHints(_settings, _hotkeyStates);
        ApplyTrayShortcutHints(
            shortcuts,
            _displayOffItem,
            _quickPanelItem,
            _profileItems,
            pillItem: _pillItem,
            pillClickThroughItem: _pillClickThroughItem,
            backgroundItem: _background);
        _quick.SetShortcuts(shortcuts);
        _panel.SetShortcuts(shortcuts);

        _panel.SetHistoryEnabled(_settings.History);
        _settingsPage.Show(_settings, startup, _hotkeyStates);
    }

    /// <summary>Grava em disco antes de confirmar em memória; propaga falhas para fluxos críticos (backup de energia e registro).</summary>
    internal static void PersistSettingsCore(Settings candidate, Action<Settings> save, Action<Settings> commit)
    {
        save(candidate);
        commit(candidate);
    }

    /// <summary>Grava em disco antes de confirmar em memória; em falhas mantém o estado anterior e reporta o erro.</summary>
    internal static bool TryPersistSettings(Settings candidate, Action<Settings> save, Action<Settings> commit, Action<string> onError)
    {
        try
        {
            PersistSettingsCore(candidate, save, commit);
            return true;
        }
        catch (Exception ex)
        {
            onError(ex.Message);
            return false;
        }
    }

    private void CommitSettings(Settings committed)
    {
        var previousMetrics = _settings.PillMetrics;
        _settings = committed;
        if (!ReferenceEquals(committed.PillMetrics, previousMetrics))
            _pillMetrics = PillMetrics.Resolve(committed.PillMetrics);
    }

    private void PersistSettings(Settings settings) =>
        PersistSettingsCore(settings, _store.Save, CommitSettings);

    private const string SaveErrorSummary = "Não foi possível salvar as configurações.";

    private bool TrySaveSettings(Settings settings)
    {
        bool saved = TryPersistSettings(settings, _store.Save, CommitSettings,
            message => ShowError(new RuntimeErrorState(
                Summary: SaveErrorSummary,
                Guidance: "Verifique se a pasta de dados do ThermoBook está acessível e tente novamente.",
                TechnicalDetails: FormatTechnicalDetails("SaveSettings", message),
                RetryAction: () => TrySaveSettings(settings),
                TargetTab: PanelTab.Settings)));
        // Uma gravação bem-sucedida torna o aviso antigo obsoleto: "Tentar novamente" regravaria um estado velho por cima.
        if (saved && !_panel.IsDisposed && _runtimeError.Summary == SaveErrorSummary)
        {
            _panel.SetRuntimeError(RuntimeErrorState.Hidden);
            OnRuntimeErrorCleared();
        }
        return saved;
    }

    /// <summary>Executa a leitura do plano de energia e encaminha sucesso ou erro aos callbacks.</summary>
    internal static bool RefreshPowerStateCore(
        Func<PowerService.PowerState> readPower,
        Action<PowerService.PowerState> onSuccess,
        Action<string> onError)
    {
        try
        {
            onSuccess(readPower());
            return true;
        }
        catch (Exception ex)
        {
            onError(ex.Message);
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("Energia", "Falha ao ler o estado do plano de energia.", ex);
            return false;
        }
    }

    /// <summary>Única leitura do sistema para a interface: lê o plano ativo e publica em <see cref="_modeState"/>.</summary>
    private void RefreshPowerState(bool syncControls = false)
    {
        _tickScheduler.MarkPowerRefreshed(Environment.TickCount64);
        RefreshPowerStateCore(
            () => PowerService.ReadCurrentState(_settings.CustomProfiles, _settings.Profile),
            power =>
            {
                bool recovered = _powerReadFailed;
                _powerReadFailed = false;
                bool background = BackgroundMode.IsOn(_settings);
                bool autoEnabled = _settings.Auto is { Enabled: true };
                var wantedDecision = _auto.WantedDecision;
                var autoState = AutoMode.ResolveState(autoEnabled, power.Mode, wantedDecision.Mode);
                bool auto = autoState == AutoModeState.Active;
                string? autoReason = autoState != AutoModeState.Disabled ? wantedDecision.FormatReason() : null;
                PowerMode? autoWantedMode = autoState == AutoModeState.Overridden ? wantedDecision.Mode : null;
                DateTime? backgroundUntilUtc = _settings.BackgroundUntilUtc;
                bool keepScreenOn = background ? EffectiveKeepScreenOn : _settings.BackgroundKeepScreenOn;
                bool autoLease = background && _backgroundLease.IsAutoLeaseActive;
                string? autoProcess = autoLease ? _backgroundLease.AutoProcessName : null;
                bool clamshell = ClamshellMode.IsActive(_settings);
                SyncKeepAwakeLock();
                _modeState.Set(new ModeState(power.Mode, power.Turbo, power.Limit, background, auto, backgroundUntilUtc, keepScreenOn, autoLease, autoProcess, clamshell, autoState, autoReason, autoWantedMode));
                // Sem mudança o evento não dispara; ao abrir o painel, depois de aplicar ou ao recuperar de erro, o painel precisa acompanhar mesmo assim.
                if (syncControls || recovered)
                    _panel.ShowPower(power.Turbo, power.Limit, power.Mode, syncControls, auto, background, backgroundUntilUtc,
                        backgroundKeepScreenOn: keepScreenOn, backgroundAutoLease: autoLease, backgroundAutoProcess: autoProcess, clamshell: clamshell,
                        autoState: autoState, autoReason: autoReason, autoWantedMode: autoWantedMode);
                if (_panel.IsSettingsVisible)
                    RefreshDiagnosticsSummary();
            },
            error =>
            {
                _powerReadFailed = true;
                _profileLabel = "erro ao ler energia";
                _turbo = null;
                _panel.ShowPowerError(error);
            });
    }

    /// <summary>Formata o rótulo do perfil ativo para o tooltip da bandeja incluindo estado e motivo do modo automático.</summary>
    internal static string FormatProfileLabel(ModeState s)
    {
        string baseLabel = s.Mode?.Name ?? $"Personalizado (turbo {PowerService.TurboNames.GetValueOrDefault(s.Turbo, s.Turbo.ToString(System.Globalization.CultureInfo.InvariantCulture))}, {s.Limit}%)";
        return $"{baseLabel}{AutoMode.FormatSuffix(s.AutoState, s.Auto, s.AutoReason, " · ", "automático substituído")}";
    }

    /// <summary>Todas as janelas que mostram o modo ou o segundo plano são atualizadas aqui, e só aqui.</summary>
    private void OnModeStateChanged(ModeState s)
    {
        bool activeIsCustom = false;
        foreach (var (p, item) in _profileItems)
        {
            bool isChecked = p == s.Mode;
            item.Checked = isChecked;
            if (isChecked && _customProfileItems.Contains(item))
                activeIsCustom = true;
        }
        _customProfilesMenu.Checked = activeIsCustom;
        _resumeAutoModeItem.Visible = s.AutoState == AutoModeState.Overridden;
        if (s.AutoState == AutoModeState.Overridden)
        {
            _resumeAutoModeItem.Text = s.AutoWantedMode is { } wanted
                ? $"Retomar modo automático ({wanted.Name})"
                : "Retomar modo automático";
        }
        UpdateBackgroundMenu(s.Background, s.BackgroundUntilUtc);
        _profileLabel = FormatProfileLabel(s);
        _turbo = s.Turbo;
        _modeName = s.Mode?.Name ?? "Personalizado";
        _panel.ShowPower(s.Turbo, s.Limit, s.Mode, syncControls: false, s.Auto, s.Background, s.BackgroundUntilUtc,
            backgroundKeepScreenOn: s.BackgroundKeepScreenOn, backgroundAutoLease: s.BackgroundAutoLease, backgroundAutoProcess: s.BackgroundAutoProcess, clamshell: s.Clamshell,
            autoState: s.AutoState, autoReason: s.AutoReason, autoWantedMode: s.AutoWantedMode);
        _pill.SetMode(s.Mode, s.Background, s.Auto, s.BackgroundUntilUtc, clamshell: s.Clamshell, autoState: s.AutoState, autoReason: s.AutoReason);
        _quick.SetState(s.Mode, s.Background, s.Auto, s.BackgroundUntilUtc,
            backgroundKeepScreenOn: s.BackgroundKeepScreenOn, backgroundAutoLease: s.BackgroundAutoLease, backgroundAutoProcess: s.BackgroundAutoProcess, clamshell: s.Clamshell,
            autoState: s.AutoState, autoReason: s.AutoReason, autoWantedMode: s.AutoWantedMode);
        _flyout.RefreshCountdown();
    }

    /// <summary>Calcula o estado inicial da seção de atualizações ao abrir o app.</summary>
    internal static UpdateUiState InitialUpdateState(Settings settings, DateTime now, string currentVersion)
    {
        if (!settings.CheckUpdates) return UpdateUiState.Disabled();
        if (settings.LastUpdateCheck is { } lastCheck && !UpdateService.Due(lastCheck, now))
            return UpdateUiState.UpToDate(lastCheck, currentVersion);
        return UpdateUiState.Idle();
    }

    /// <summary>Aplica as transições de estado de atualização quando o usuário alterna CheckUpdates ou UpdateBeta.</summary>
    internal static (Settings AdjustedNext, UpdateInfo? NextUpdate, UpdateUiState NextUiState, bool TriggerCheck) PrepareUpdateSettingsChange(
        Settings previous, Settings next, bool installing, UpdateInfo? currentUpdate, UpdateUiState currentUiState)
    {
        bool checkChanged = next.CheckUpdates != previous.CheckUpdates;
        bool betaChanged = next.UpdateBeta != previous.UpdateBeta;
        if (!checkChanged && !betaChanged)
            return (next, currentUpdate, currentUiState, false);

        var adjusted = next with { LastUpdateCheck = null };
        if (installing)
            return (adjusted, currentUpdate, currentUiState, false);

        if (!adjusted.CheckUpdates)
            return (adjusted, null, UpdateUiState.Disabled(), false);

        // CheckUpdates foi ligado ou UpdateBeta mudou com CheckUpdates ligado: limpa cache obsoleto e dispara nova verificação.
        return (adjusted, null, UpdateUiState.Idle(), true);
    }

    /// <summary>Aplica o resultado tipado da verificação de atualização, preservando <see cref="Settings.LastUpdateCheck"/> em falhas.</summary>
    internal static (Settings NextSettings, bool SettingsChanged, UpdateInfo? NextUpdate, UpdateUiState UiState, bool NotifyBalloon) ApplyUpdateCheckResult(
        Settings current, UpdateCheckResult result, DateTime now, string currentVersion, bool manual, UpdateInfo? currentUpdate)
    {
        switch (result.Status)
        {
            case UpdateCheckStatus.Available when result.Info is { } info:
                {
                    var next = current with { LastUpdateCheck = now };
                    bool isNewVersion = info.Tag != next.NotifiedVersion;
                    bool notify = !manual && isNewVersion;
                    if (isNewVersion) next = next with { NotifiedVersion = info.Tag };
                    return (next, true, info, UpdateUiState.Available(info, now), notify);
                }
            case UpdateCheckStatus.UpToDate:
                {
                    var next = current with { LastUpdateCheck = now };
                    return (next, true, null, UpdateUiState.UpToDate(now, currentVersion), false);
                }
            default:
                {
                    string error = string.IsNullOrWhiteSpace(result.Error)
                        ? "Não foi possível verificar atualizações."
                        : result.Error;
                    return (current, false, currentUpdate, UpdateUiState.CheckFailed(error, currentUpdate), false);
                }
        }
    }

    private static void CancelSilently(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Avança a geração e cancela a verificação em andamento sob o mesmo cadeado.</summary>
    internal static long InvalidateUpdateCheck(object syncLock, ref long generation, ref CancellationTokenSource? activeCts)
    {
        CancellationTokenSource? previous;
        long nextGeneration;
        lock (syncLock)
        {
            nextGeneration = Interlocked.Increment(ref generation);
            previous = activeCts;
            activeCts = null;
        }
        CancelSilently(previous);
        return nextGeneration;
    }

    /// <summary>Tenta iniciar uma verificação de atualização; com <paramref name="supersede"/> ligado, cancela e substitui a anterior.</summary>
    internal static bool TryStartUpdateCheck(
        object syncLock,
        ref Task activeTask,
        ref long generation,
        ref CancellationTokenSource? activeCts,
        Func<bool> isBlocked,
        bool supersede,
        Func<long, CancellationTokenSource, Task> startCheck)
    {
        if (isBlocked()) return false;
        CancellationTokenSource? previous;
        lock (syncLock)
        {
            if (isBlocked()) return false;
            if (!supersede && !Volatile.Read(ref activeTask).IsCompleted) return false;
            long nextGeneration = Interlocked.Increment(ref generation);
            previous = activeCts;
            var checkCts = new CancellationTokenSource();
            activeCts = checkCts;
            Volatile.Write(ref activeTask, startCheck(nextGeneration, checkCts));
        }
        CancelSilently(previous);
        return true;
    }

    /// <summary>Limpa a referência do <see cref="CancellationTokenSource"/> se ainda for o ativo e o descarta.</summary>
    internal static void ReleaseUpdateCheckCts(object syncLock, ref CancellationTokenSource? activeCts, CancellationTokenSource checkCts)
    {
        lock (syncLock)
        {
            if (ReferenceEquals(activeCts, checkCts))
                activeCts = null;
        }
        checkCts.Dispose();
    }

    /// <summary>Confere se o callback da interface ainda pertence à geração mais recente da verificação.</summary>
    internal static bool IsCurrentUpdateCheckGeneration(long capturedGeneration, ref long currentGeneration) =>
        capturedGeneration == Interlocked.Read(ref currentGeneration);

    private void InvalidateUpdateCheck() =>
        InvalidateUpdateCheck(_updateCheckLock, ref _updateCheckGeneration, ref _updateCheckCts);

    /// <summary>Inicia a procura de atualização (timer, troca de configuração ou clique manual) e guarda a tarefa ativa para drenagem no encerramento.</summary>
    private void StartUpdateCheck(bool manual = false, bool supersede = false) =>
        TryStartUpdateCheck(
            _updateCheckLock,
            ref _updateCheckTask,
            ref _updateCheckGeneration,
            ref _updateCheckCts,
            isBlocked: () => IsExiting || _installing,
            supersede: supersede,
            startCheck: (generation, checkCts) => CheckForUpdateAsync(manual, generation, checkCts));

    /// <summary>Procura versão nova (respeitando intervalo diário se automático, ou imediatamente se manual); o resultado volta para a interface.</summary>
    private async Task CheckForUpdateAsync(bool manual, long generation, CancellationTokenSource checkCts)
    {
        try
        {
            await RunUpdateCheckAsync(
                () => IsExiting,
                _shutdown,
                () => _settings,
                () => _installing,
                (s, token) => UpdateService.CheckAsync(Application.ProductVersion, s.UpdateBeta, cancel: token),
                result => PostToUi(() => OnUpdateChecked(result, manual, generation)),
                manual: manual,
                onChecking: () => PostToUi(() => OnUpdateChecking(generation)),
                checkToken: checkCts.Token).ConfigureAwait(false);
        }
        finally
        {
            ReleaseUpdateCheckCts(_updateCheckLock, ref _updateCheckCts, checkCts);
        }
    }

    /// <summary>Executa a procura de atualização respeitando o encerramento e o cancelamento por verificação.</summary>
    internal static async Task RunUpdateCheckAsync(
        Func<bool> isExiting,
        CancellationTokenSource shutdown,
        Func<Settings> getSettings,
        Func<bool> isInstalling,
        Func<Settings, CancellationToken, Task<UpdateCheckResult>> checkAsync,
        Action<UpdateCheckResult> onChecked,
        DateTime? now = null,
        bool manual = false,
        Action? onChecking = null,
        CancellationToken checkToken = default)
    {
        if (isExiting() || checkToken.IsCancellationRequested) return;
        CancellationTokenSource? linked = null;
        CancellationToken token = default;
        try
        {
            var shutdownToken = shutdown.Token;
            if (checkToken.CanBeCanceled)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, checkToken);
                token = linked.Token;
            }
            else
            {
                token = shutdownToken;
            }
            var s = getSettings();
            if (isInstalling() || token.IsCancellationRequested) return;
            if (!manual && (!s.CheckUpdates || !UpdateService.Due(s.LastUpdateCheck, now ?? DateTime.Now))) return;
            onChecking?.Invoke();
            var result = await checkAsync(s, token).ConfigureAwait(false);
            if (isExiting() || token.IsCancellationRequested) return;
            onChecked(result);
        }
        catch (ObjectDisposedException) when (isExiting()) { }
        catch (OperationCanceledException) when (isExiting() || token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("Atualização", "Falha ao verificar atualizações.", ex);
        } // nunca derruba o app
        finally
        {
            linked?.Dispose();
        }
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
    internal static bool ShouldDisposeShutdown(bool timersDrained, bool updateCheckDrained, bool installDrained, bool brightnessDrained = true) =>
        timersDrained && updateCheckDrained && installDrained && brightnessDrained;

    private void OnUpdateChecking(long generation)
    {
        if (IsExiting || _panel.IsDisposed || _installing) return;
        if (!IsCurrentUpdateCheckGeneration(generation, ref _updateCheckGeneration)) return;
        _updateState = UpdateUiState.Checking();
        ShowUpdate();
    }

    private void OnUpdateChecked(UpdateCheckResult result, bool manual, long generation)
    {
        if (IsExiting || _panel.IsDisposed || _installing) return;
        if (!IsCurrentUpdateCheckGeneration(generation, ref _updateCheckGeneration)) return;
        var applied = ApplyUpdateCheckResult(_settings, result, DateTime.Now, Application.ProductVersion, manual, _update);
        _update = applied.NextUpdate;
        _updateState = applied.UiState;
        if (applied.SettingsChanged) TrySaveSettings(applied.NextSettings);
        ShowUpdate();
        if (!applied.NotifyBalloon || _update is not { } info || IsExiting) return;
        ShowBalloon(TrayBalloonKind.UpdateAvailable, 10_000, "ThermoBook: atualização disponível", $"A versão {info.Version} saiu. Clique aqui para atualizar.", ToolTipIcon.Info);
    }

    /// <summary>Menu e aba Configurações refletem o estado atual de atualização.</summary>
    private void ShowUpdate()
    {
        _updateItem.Visible = _update is not null;
        if (_update is not null) _updateItem.Text = $"Atualizar para a versão {_update.Version}...";
        _updateItem.Enabled = !_installing;
        _settingsPage.ShowUpdate(_updateState, _installing);
    }

    private void OnUpdateProgress(UpdateInfo info, int percent)
    {
        if (IsExiting || _panel.IsDisposed || !_installing) return;
        _updateState = UpdateUiState.Downloading(info, percent);
        ShowUpdate();
    }

    private sealed class CallbackProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    /// <summary>Inicia a confirmação e o download da atualização e guarda a tarefa ativa para drenagem no encerramento.</summary>
    private void StartInstallUpdate()
    {
        if (IsExiting || _panel.IsDisposed || _update is not { } info || _installing) return;
        Volatile.Write(ref _installTask, InstallUpdateAsync(info));
    }

    private Task InstallUpdateAsync(UpdateInfo info)
    {
        var progress = new CallbackProgress(pct => PostToUi(() => OnUpdateProgress(info, pct)));
        return RunInstallUpdateAsync(
            info,
            isExiting: () => IsExiting || _panel.IsDisposed,
            getInstalling: () => _installing,
            setInstalling: v => _installing = v,
            refreshUi: () =>
            {
                if (IsExiting || _panel.IsDisposed) return;
                if (!_panel.InvokeRequired) ShowUpdate();
                else PostToUi(ShowUpdate);
            },
            confirm: () => ConfirmDialog.Show(
                owner: _panel.Visible && !_panel.IsDisposed ? _panel : null,
                message: $"Instalar o ThermoBook {info.Version} agora?\n\nO app baixa o instalador, confere o SHA-256 e fecha para atualizar; depois volta sozinho. Suas configurações ficam.",
                title: "Atualizar ThermoBook",
                confirmText: "Instalar",
                cancelText: "Cancelar",
                tone: ConfirmTone.Question,
                defaultToCancel: false),
            getShutdownToken: () => _shutdown.Token,
            onDownloadStart: () =>
            {
                _updateState = UpdateUiState.Downloading(info, 0);
                ShowUpdate();
                ShowBalloon(TrayBalloonKind.None, 5000, "ThermoBook", "Baixando a atualização...", ToolTipIcon.Info);
            },
            downloadAsync: (upd, token) => UpdateInstaller.DownloadAsync(upd, UpdateInstaller.DefaultDir, progress: progress, cancel: token),
            startInstaller: path => UpdateInstaller.Start(path),
            onExit: () => PostToUi(ExitThread),
            onError: error => PostToUi(() =>
            {
                _updateState = UpdateUiState.InstallFailed(info, error);
                ShowUpdate();
                ShowError(new RuntimeErrorState(
                    Summary: "Não foi possível concluir a atualização do ThermoBook.",
                    Guidance: "Verifique sua conexão com a internet e tente instalar novamente.",
                    TechnicalDetails: FormatTechnicalDetails("InstallUpdate", error),
                    RetryAction: StartInstallUpdate,
                    TargetTab: PanelTab.Settings));
            }));
    }

    /// <summary>Executa a instalação com guarda de reentrância antes da confirmação e limpeza garantida em <c>finally</c>.</summary>
    internal static async Task RunInstallUpdateAsync(
        UpdateInfo info,
        Func<bool> isExiting,
        Func<bool> getInstalling,
        Action<bool> setInstalling,
        Action refreshUi,
        Func<bool> confirm,
        Func<CancellationToken> getShutdownToken,
        Action onDownloadStart,
        Func<UpdateInfo, CancellationToken, Task<DownloadResult>> downloadAsync,
        Func<string, bool> startInstaller,
        Action onExit,
        Action<string> onError)
    {
        if (isExiting() || getInstalling()) return;
        setInstalling(true);
        refreshUi();

        bool shouldExit = false;
        bool refreshOnFinally = true;
        string? error = null;
        CancellationToken token = default;
        try
        {
            if (!confirm()) return;
            if (isExiting()) { refreshOnFinally = false; return; }
            token = getShutdownToken();
            onDownloadStart();
            var result = await downloadAsync(info, token).ConfigureAwait(false);
            if (isExiting() || token.IsCancellationRequested)
            {
                refreshOnFinally = false;
                return;
            }
            if (result.Path is { } path && startInstaller(path))
            {
                refreshOnFinally = false;
                shouldExit = true;
                return;
            }
            refreshOnFinally = false;
            error = result.Error ?? "Não consegui iniciar o instalador.";
        }
        catch (ObjectDisposedException) when (isExiting()) { refreshOnFinally = false; }
        catch (OperationCanceledException) when (isExiting() || token.IsCancellationRequested) { refreshOnFinally = false; }
        finally
        {
            setInstalling(false);
            if (shouldExit)
            {
                onExit();
            }
            else if (error is not null)
            {
                if (!isExiting()) onError(error);
            }
            else if (refreshOnFinally && !isExiting())
            {
                refreshUi();
            }
        }
    }

    private void OnHistoryWriteStatusChanged(HistoryWriteStatus status) =>
        PostToUi(() => _panel.SetHistoryWriteStatus(status));

    /// <summary>Thread de sensores (nunca a da interface): grava histórico e mantém proteção térmica/automática em modo ocioso.</summary>
    private void OnSensorSnapshot(Snapshot s)
    {
        if (IsExiting) return;
        RecordHistory(s);
        var settings = _settings;
        if (ActivityMode == SystemActivityMode.Idle
            && (settings.AutoCool
                || settings.Auto is { Enabled: true }
                || settings.GpuAlertCelsius is not null
                || settings.RamAlertPercent is not null
                || settings.LowBatteryAlertPercent is not null))
            PostToUi(() => RunIdleBackgroundChecks(s));
    }

    /// <summary>Thread de sensores (nunca a da interface): soma cada leitura nova ao minuto e enfileira gravação/poda em segundo plano.</summary>
    private void RecordHistory(Snapshot s)
    {
        if (IsExiting) return;
        try
        {
            if (!_settings.History) return;
            var now = DateTime.Now;
            if (_pruned != now.Date) { _pruned = now.Date; _history.SchedulePrune(now); }
            _history.Add(now, HistorySample.From(s, _modeName));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("Histórico", "Falha ao registrar leitura no histórico.", ex);
        } // exceção na gravação não derruba o loop de sensores
    }

    /// <summary>Executa apenas proteção térmica, alertas de métricas e modo automático quando o timer da interface está pausado em modo ocioso.</summary>
    private void RunIdleBackgroundChecks(Snapshot s)
    {
        if (IsExiting || _panel.IsDisposed || ActivityMode != SystemActivityMode.Idle) return;
        CheckMetricAlerts(s, DateTime.Now);
        RunAutoMode();
    }

    /// <summary>Thread do timer: só lista processos se alguma regra de programa estiver valendo.</summary>
    private void PollProcesses()
    {
        if (IsExiting) return;
        try
        {
            if (!BackgroundTimers.ShouldPollProcesses(_settings, ActivityMode)) { _running = AutoMode.EmptyProcessSet; return; }
            _running = AutoMode.NormalizeSet(ProcessSnapshotReader.Shared.ReadProcessNames());
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("AutoMode", "Falha ao listar processos em execução.", ex);
        } // exceção no timer derrubaria o app
    }

    /// <summary>Aplica o modo que as regras pedem, só quando o pedido muda (troca manual vale até lá).</summary>
    private void RunAutoMode()
    {
        if (_settings.Auto is not { Enabled: true })
        {
            if (_auto.Reset()) RefreshPowerState(); // limpa o selo "automático" uma única vez ao desligar
        }
        else
        {
            // Unknown (desktop sem bateria) conta como tomada.
            bool onAc = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;
            bool hot = _settings.AutoCool && _alert.Active;
            bool hasExternalDisplay = !string.IsNullOrWhiteSpace(_settings.Auto.OnExternalDisplay)
                && (_displayCache.GetOrQueryExternalDisplay(DisplayService.HasExternalDisplay, required: true) ?? false);
            bool sessionLocked = _activityMonitor?.SessionLocked ?? false;
            TimeSpan? userIdleDuration = BackgroundTimers.ShouldPollUserIdleAuto(_settings)
                ? UserInactivityReader.ReadIdleDuration()
                : null;
            DateTime localNow = DateTime.Now;
            var before = _auto.WantedDecision;
            var decision = _auto.DecideWithReason(_settings.Auto, onAc, hot, _running, _settings.CustomProfiles,
                _fullscreenApp, hasExternalDisplay, sessionLocked, userIdleDuration, localNow);
            if (decision.Mode is { } mode && _modeState.State?.Mode != mode)
            {
                if (ApplyMode(mode)) ShowModeToast(mode, isAuto: true, reason: decision.FormatReason());
            }
            else if (_auto.WantedDecision != before) RefreshPowerState(); // só o selo/motivo "automático" muda
        }

        RunAutoKeepAwake();
        RunAutoRefreshRate();
        RunAutoBrightness();
    }

    private void RunAutoKeepAwake()
    {
        var decision = AutoMode.EvaluateKeepAwake(_settings.Auto, _running);
        bool prevKeepScreenOn = _backgroundLease.AutoKeepScreenOn;
        string? prevProc = _backgroundLease.AutoProcessName;
        var action = _backgroundLease.Reconcile(BackgroundMode.IsOn(_settings), decision);
        switch (action)
        {
            case BackgroundLeaseAction.ActivateAutoLease:
                _displayLockSuspendedForTurnOff = false;
                if (ApplyBackground(duration: null, isAutoLease: true))
                    _backgroundLease.CommitAutoLeaseActivated(decision);
                SyncKeepAwakeLock();
                RefreshPowerState();
                UpdateIcon(force: true);
                break;
            case BackgroundLeaseAction.ReleaseAutoLease:
                _displayLockSuspendedForTurnOff = false;
                if (DisableBackground())
                    _backgroundLease.CommitAutoLeaseReleased();
                SyncKeepAwakeLock();
                RefreshPowerState();
                UpdateIcon(force: true);
                break;
            default:
                if (_backgroundLease.IsAutoLeaseActive
                    && (prevKeepScreenOn != _backgroundLease.AutoKeepScreenOn || !string.Equals(prevProc, _backgroundLease.AutoProcessName, StringComparison.Ordinal)))
                {
                    SyncKeepAwakeLock();
                    RefreshPowerState();
                }
                break;
        }
    }

    private async Task<IpcResponse> HandleIpcRequestAsync(IpcRequest request, CancellationToken ct)
    {
        if (IsExiting || _panel.IsDisposed)
            return new IpcResponse(false, IpcExitCodes.NotRunning, "ThermoBook está encerrando.");

        var tcs = new TaskCompletionSource<IpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetResult(new IpcResponse(false, IpcExitCodes.Timeout, "ThermoBook está encerrando.")));
        PostToUi(() =>
        {
            if (IsExiting || _panel.IsDisposed)
            {
                tcs.TrySetResult(new IpcResponse(false, IpcExitCodes.NotRunning, "ThermoBook está encerrando."));
                return;
            }
            try
            {
                tcs.TrySetResult(IpcCommandDispatcher.Dispatch(request, CreateIpcHandlers()));
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new IpcResponse(false, IpcExitCodes.CommandFailed, $"Erro ao executar comando: {ex.Message}"));
            }
        });
        return await tcs.Task.ConfigureAwait(false);
    }

    private IpcCommandHandlers CreateIpcHandlers() => new(
        GetStatus: () =>
        {
            var power = PowerService.ReadCurrentState(_settings.CustomProfiles, _settings.Profile);
            string modeName = power.Mode?.Name ?? "Personalizado";
            return new IpcStatusData(
                modeName,
                power.Turbo,
                power.Limit,
                BuildIpcBackgroundData(),
                ToIpcRefreshData(_displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary)));
        },
        ListModes: () => [.. PowerService.AllModes(_settings.CustomProfiles).Select(m => m.Name)],
        GetMode: () =>
        {
            var power = PowerService.ReadCurrentState(_settings.CustomProfiles, _settings.Profile);
            return power.Mode?.Name ?? "Personalizado";
        },
        SetMode: name =>
        {
            var mode = PowerService.ModeByName(name, _settings.CustomProfiles);
            if (mode is null)
                return (false, $"Modo desconhecido: '{name}'. Use 'thermobook-cli mode list' para ver os modos disponíveis.", null);
            bool ok = ApplyMode(mode);
            return ok
                ? (true, $"Modo aplicado: {mode.Name}.", mode.Name)
                : (false, $"Não consegui aplicar o modo '{mode.Name}'.", null);
        },
        BackgroundOn: (minutes, indefinite, keepScreenOn) =>
        {
            if (keepScreenOn is { } keep && _settings.BackgroundKeepScreenOn != keep)
                TrySaveSettings(_settings with { BackgroundKeepScreenOn = keep });
            TimeSpan? duration = indefinite || minutes is null ? null : TimeSpan.FromMinutes(minutes.Value);
            SetBackground(enable: true, duration);
            bool active = BackgroundMode.IsOn(_settings);
            var data = BuildIpcBackgroundData();
            return active
                ? (true, $"Modo segundo plano: {IpcCommandDispatcher.FormatBackgroundSummary(data)}.", data)
                : (false, "Não consegui ligar o modo segundo plano.", data);
        },
        BackgroundExtend: minutes =>
        {
            ExtendBackground(TimeSpan.FromMinutes(minutes));
            bool active = BackgroundMode.IsOn(_settings);
            var data = BuildIpcBackgroundData();
            return active
                ? (true, $"Modo segundo plano estendido: {IpcCommandDispatcher.FormatBackgroundSummary(data)}.", data)
                : (false, "Não consegui estender o modo segundo plano.", data);
        },
        BackgroundOff: () =>
        {
            SetBackground(enable: false);
            bool active = BackgroundMode.IsOn(_settings);
            var data = BuildIpcBackgroundData();
            return !active
                ? (true, "Modo segundo plano desligado.", data)
                : (false, "Não consegui desligar o modo segundo plano.", data);
        },
        BackgroundStatus: BuildIpcBackgroundData,
        GetRefresh: () => ToIpcRefreshData(_displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary)),
        ToggleRefresh: () => ToggleRefreshIpcCore(_displayCache, DisplayService.QueryPrimary, DisplayService.SetRefreshRate, UpdateDisplayViews),
        SetRefresh: hz => SetRefreshIpcCore(hz, _displayCache, DisplayService.QueryPrimary, DisplayService.SetRefreshRate, UpdateDisplayViews),
        TurnOffDisplay: () =>
        {
            TurnOffDisplay();
            return (true, "Monitor desligado.");
        });

    private IpcBackgroundData BuildIpcBackgroundData()
    {
        bool active = BackgroundMode.IsOn(_settings);
        DateTime? untilUtc = active ? _settings.BackgroundUntilUtc : null;
        int? remainingMinutes = active && untilUtc is { } until
            ? (int)Math.Ceiling((BackgroundMode.Remaining(until) ?? TimeSpan.Zero).TotalMinutes)
            : null;
        bool autoLease = active && _backgroundLease.IsAutoLeaseActive;
        return new IpcBackgroundData(
            Active: active,
            Indefinite: active && untilUtc is null,
            UntilUtc: untilUtc,
            RemainingMinutes: remainingMinutes,
            KeepScreenOn: active ? EffectiveKeepScreenOn : _settings.BackgroundKeepScreenOn,
            AutoLease: autoLease,
            AutoProcess: autoLease ? _backgroundLease.AutoProcessName : null);
    }

    private static IpcRefreshData? ToIpcRefreshData(RefreshRateInfo? info) =>
        info is { } r
            ? new IpcRefreshData(r.CurrentHz, r.LowHz, r.HighHz, r.CanToggle, [.. r.SupportedRates])
            : null;

    /// <summary>Indica se o selo "automático" da taxa da tela deve aparecer no painel rápido.</summary>
    internal static bool ShouldShowRefreshRateAuto(bool autoEnabled, RefreshRateTarget? wanted, RefreshRateInfo? info)
    {
        if (!autoEnabled || info is not { CanToggle: true } rates) return false;
        if (wanted is not { } target) return true;
        int expectedHz = target == RefreshRateTarget.High ? rates.HighHz : rates.LowHz;
        return rates.CurrentHz == expectedHz;
    }

    /// <summary>Indica se o selo "automático" da taxa da tela deve aparecer considerando a regra global ou regras por programa.</summary>
    internal static bool ShouldShowRefreshRateAuto(bool autoEnabled, string? wantedSpec, RefreshRateInfo? info, bool hasProgramRefreshRules = false)
    {
        if ((!autoEnabled && !hasProgramRefreshRules) || info is not { CanToggle: true } rates) return false;
        if (string.IsNullOrWhiteSpace(wantedSpec)) return autoEnabled;
        return AutoMode.ResolveRefreshRate(wantedSpec, rates) is { } expectedHz && rates.CurrentHz == expectedHz;
    }

    private bool CanRunDisplayDebouncer() => !IsExiting && !_panel.IsDisposed;

    private bool CanSyncDisplay() => CanRunDisplayDebouncer() && ActivityMode == SystemActivityMode.Active;

    private void OnSettingsVisibilityChanged()
    {
        bool visible = !IsExiting && !_panel.IsDisposed && _panel.IsSettingsVisible;
        _settingsVisible = visible;
        if (!visible) return;
        UpdateClamshellViews();
        _sensors.RequestNetworkAdapters();
        RefreshBrightnessStatusAsync();
        RefreshDiagnosticsSummary();
    }

    /// <summary>Chega pela thread de sensores; a lista das Configurações só muda na thread da interface.</summary>
    private void OnNetworkAdaptersListed(IReadOnlyList<string> adapters) => PostToUi(() =>
    {
        if (!IsExiting && !_panel.IsDisposed) _settingsPage.UpdateNetworkAdapters(adapters);
    });

    /// <summary>Evento do Windows disparado fora da thread da interface ao conectar/desconectar monitores ou mudar resolução/taxa.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsExiting) return;
        PostToUi(() =>
        {
            _displayCache.Invalidate();
            _displaySyncDebouncer.Schedule();
        });
    }

    /// <summary>Callback único após debounce de eventos de tela e energia: invalida o cache, concilia tampa fechada, reavalia modo automático e sincroniza taxa.</summary>
    private void OnDisplayOrPowerDebounced() => HandleDisplayOrPowerEventCore(
        canSyncDisplay: CanSyncDisplay(),
        cache: _displayCache,
        evaluateClamshell: () => EvaluateClamshell(notifyOsd: true),
        syncDisplayState: SyncDisplayState,
        runAutoMode: RunAutoMode);

    /// <summary>Núcleo testável do callback coalescido de eventos de tela e energia.</summary>
    internal static void HandleDisplayOrPowerEventCore(
        bool canSyncDisplay,
        DisplayStateCache cache,
        Action evaluateClamshell,
        Action syncDisplayState,
        Action? runAutoMode = null)
    {
        cache.Invalidate();
        evaluateClamshell();
        runAutoMode?.Invoke();
        if (canSyncDisplay)
            syncDisplayState();
    }

    /// <summary>Sincroniza o estado do monitor principal após eventos de tela (com debounce) ou retomada da sessão.</summary>
    private void SyncDisplayState() => SyncDisplayStateCore(
        canRun: CanSyncDisplay(),
        autoEnabled: _settings.AutoRefreshRate,
        onAc: IsOnAcPower(),
        auto: _auto,
        queryPrimary: () => _displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary, forceRefresh: true),
        setRefreshRate: DisplayService.SetRefreshRate,
        updateViews: ApplyDisplayViews,
        onError: error => ShowError(new RuntimeErrorState(
            Summary: "Não foi possível sincronizar a taxa de atualização da tela.",
            Guidance: "Verifique se o monitor atual suporta essa frequência ou ajuste a opção em Configurações.",
            TechnicalDetails: FormatTechnicalDetails("SyncDisplayState", error),
            RetryAction: SyncDisplayState,
            TargetTab: PanelTab.Settings)),
        onTopologyObserved: _displayCache.ObserveTopology,
        syncBrightness: RunAutoBrightness,
        autoRules: _settings.Auto,
        running: _running);

    /// <summary>
    /// Núcleo testável da sincronização de tela: lê o monitor principal, reavalia <see cref="AutoMode.DecideRefreshRate(bool, AutoRules?, bool, IReadOnlySet{string}, string?, int?)"/>
    /// com a topologia atual, aplica a taxa quando necessário e sempre atualiza as views abertas.
    /// </summary>
    internal static void SyncDisplayStateCore(
        bool canRun,
        bool autoEnabled,
        bool onAc,
        AutoMode auto,
        Func<RefreshRateInfo?> queryPrimary,
        Func<int, RefreshRateChangeResult> setRefreshRate,
        Action<RefreshRateInfo?, bool> updateViews,
        Action<string>? onError = null,
        Action<string?>? onTopologyObserved = null,
        Action? syncBrightness = null,
        AutoRules? autoRules = null,
        IReadOnlySet<string>? running = null)
    {
        if (!canRun) return;

        syncBrightness?.Invoke();

        bool hasProgramRules = AutoMode.HasProgramRefreshRateRules(autoRules);
        bool anyRefreshAutomation = autoEnabled || hasProgramRules;

        var info = queryPrimary();
        if (info is null)
        {
            if (!anyRefreshAutomation) auto.ResetRefreshRate();
            updateViews(null, false);
            return;
        }

        onTopologyObserved?.Invoke(info.Value.TopologyKey);

        if (!anyRefreshAutomation)
        {
            auto.ResetRefreshRate();
            updateViews(info, false);
            return;
        }

        var decision = auto.DecideRefreshRate(
            autoEnabled,
            autoRules,
            onAc,
            running ?? AutoMode.EmptyProcessSet,
            info.Value.TopologyKey,
            info.Value.CurrentHz);
        if (decision is { TargetSpec: { } spec } && AutoMode.ResolveRefreshRate(spec, info) is { } targetHz)
        {
            var result = setRefreshRate(targetHz);
            if (!result.Succeeded && result.Error is not null)
                onError?.Invoke(result.Error);
            if (result.Changed)
            {
                info = queryPrimary();
                if (info is { TopologyKey: not null })
                    onTopologyObserved?.Invoke(info.Value.TopologyKey);
            }
        }

        bool autoActive = ShouldShowRefreshRateAuto(autoEnabled, auto.WantedRefreshRateSpec, info, hasProgramRules);
        updateViews(info, autoActive);
    }

    /// <summary>Aplica a troca automática de taxa de atualização (global ou por programa) apenas com a tela ativa.</summary>
    private void RunAutoRefreshRate()
    {
        if (!CanSyncDisplay()) return;
        bool hasProgramRules = AutoMode.HasProgramRefreshRateRules(_settings.Auto);
        if (!_settings.AutoRefreshRate && !hasProgramRules)
        {
            if (_auto.ResetRefreshRate())
                UpdateDisplayViews(_displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary));
            return;
        }

        bool onAc = IsOnAcPower();
        var beforeSpec = _auto.WantedRefreshRateSpec;
        int? currentHz = !_settings.AutoRefreshRate
            ? _displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary)?.CurrentHz
            : null;
        var decision = _auto.DecideRefreshRate(
            _settings.AutoRefreshRate,
            _settings.Auto,
            onAc,
            _running,
            _displayCache.LastTopologyKey,
            currentHz);
        if (decision is not { TargetSpec: { } targetSpec })
        {
            if (!string.Equals(_auto.WantedRefreshRateSpec, beforeSpec, StringComparison.OrdinalIgnoreCase))
                UpdateDisplayViews(_displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary));
            return;
        }

        var info = _displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary);
        if (info is { TopologyKey: { } realKey } && !string.Equals(realKey, _displayCache.LastTopologyKey, StringComparison.OrdinalIgnoreCase))
        {
            _displayCache.ObserveTopology(realKey);
            decision = _auto.DecideRefreshRate(
                _settings.AutoRefreshRate,
                _settings.Auto,
                onAc,
                _running,
                realKey,
                info.Value.CurrentHz);
            if (decision is not { TargetSpec: { } updatedSpec })
            {
                UpdateDisplayViews(info);
                return;
            }
            targetSpec = updatedSpec;
        }
        if (AutoMode.ResolveRefreshRate(targetSpec, info) is not { } targetHz)
        {
            UpdateDisplayViews(info);
            return;
        }

        var result = DisplayService.SetRefreshRate(targetHz);
        if (!result.Succeeded && result.Error is not null)
        {
            ShowError(new RuntimeErrorState(
                Summary: $"Não foi possível alterar a taxa de atualização da tela para {targetHz} Hz.",
                Guidance: "Verifique se o monitor atual suporta essa frequência ou ajuste a opção em Configurações.",
                TechnicalDetails: FormatTechnicalDetails($"SetRefreshRate({targetHz}Hz)", result.Error),
                RetryAction: () =>
                {
                    _auto.ResetRefreshRate();
                    RunAutoRefreshRate();
                },
                TargetTab: PanelTab.Settings));
        }
        if (result.Changed)
            info = _displayCache.GetOrQueryPrimary(DisplayService.QueryPrimary, forceRefresh: true);
        UpdateDisplayViews(info);
    }

    /// <summary>Núcleo testável da decisão de brilho automático: só retorna alvo quando a regra deve escrever no painel interno.</summary>
    internal static int? EvaluateAutoBrightnessCore(
        bool canRun,
        bool autoEnabled,
        bool onAc,
        int batteryPercent,
        int acPercent,
        AutoMode auto)
    {
        if (!autoEnabled)
        {
            auto.ResetBrightness();
            return null;
        }
        if (!canRun) return null;
        return auto.DecideBrightness(enabled: true, onAc, batteryPercent, acPercent);
    }

    /// <summary>Avalia a regra de brilho automático em memória e despacha a escrita WMI fora da thread da interface.</summary>
    private void RunAutoBrightness()
    {
        var target = EvaluateAutoBrightnessCore(
            canRun: CanSyncDisplay(),
            autoEnabled: _settings.AutoBrightness,
            onAc: IsOnAcPower(),
            batteryPercent: _settings.AutoBrightnessBattery,
            acPercent: _settings.AutoBrightnessAc,
            auto: _auto);
        if (target is { } percent)
            EnqueueBrightnessWrite(percent);
    }

    /// <summary>Avança as gerações de escrita e de status ao enfileirar uma escrita de brilho.</summary>
    internal static (long WriteGeneration, long StatusGeneration) NextBrightnessWriteGenerations(
        ref long writeGeneration,
        ref long statusGeneration) =>
        (Interlocked.Increment(ref writeGeneration), Interlocked.Increment(ref statusGeneration));

    /// <summary>Avança apenas a geração de status ao enfileirar uma leitura, sem cancelar escritas pendentes.</summary>
    internal static long NextBrightnessStatusGeneration(ref long statusGeneration) =>
        Interlocked.Increment(ref statusGeneration);

    /// <summary>
    /// Núcleo testável da escrita de brilho em segundo plano: respeita apenas a geração de escrita para executar WMI,
    /// desfaz o cache do <see cref="AutoMode"/> em falha transitória e só posta status na interface se Configurações estiver visível.
    /// </summary>
    internal static void ExecuteBrightnessWriteCore(
        int targetPercent,
        long writeGeneration,
        long statusGeneration,
        Func<bool> isExiting,
        Func<long> readWriteGeneration,
        Func<long> readStatusGeneration,
        Func<bool> isSettingsVisibleBackground,
        Func<bool> isSettingsVisibleUi,
        Func<int, BrightnessChangeResult> setBrightness,
        Action<Action> postToUi,
        Action resetAutoBrightness,
        Action<BrightnessInfo?> showBrightnessStatus,
        Action<string>? onError = null)
    {
        if (isExiting() || readWriteGeneration() != writeGeneration)
            return;

        BrightnessChangeResult result = setBrightness(targetPercent);
        if (isExiting())
            return;

        bool writeStillCurrent = readWriteGeneration() == writeGeneration;
        bool needsRollback = result.Supported && !result.Succeeded && writeStillCurrent;
        if (!result.Succeeded && result.Error is not null)
        {
            if (onError is not null)
                onError(result.Error);
            else
            {
                Debug.WriteLine(result.Error);
                AppLogger.Shared.Error("Brilho", result.Error);
            }
        }

        bool shouldPostStatus = isSettingsVisibleBackground() && readStatusGeneration() == statusGeneration;
        if (!needsRollback && !shouldPostStatus)
            return;

        postToUi(() =>
        {
            if (isExiting())
                return;

            if (needsRollback && readWriteGeneration() == writeGeneration)
                resetAutoBrightness();

            if (shouldPostStatus && isSettingsVisibleUi() && readStatusGeneration() == statusGeneration)
                showBrightnessStatus(result.Info);
        });
    }

    /// <summary>
    /// Núcleo testável da consulta de status de brilho em segundo plano: descarta leituras superadas por escritas ou
    /// leituras mais novas e só posta na interface enquanto Configurações continuar visível.
    /// </summary>
    internal static void ExecuteBrightnessStatusRefreshCore(
        long statusGeneration,
        Func<bool> isExiting,
        Func<long> readStatusGeneration,
        Func<bool> isSettingsVisibleBackground,
        Func<bool> isSettingsVisibleUi,
        Func<BrightnessInfo?> queryBrightness,
        Action<Action> postToUi,
        Action<BrightnessInfo?> showBrightnessStatus)
    {
        if (isExiting() || readStatusGeneration() != statusGeneration || !isSettingsVisibleBackground())
            return;

        BrightnessInfo? info = queryBrightness();
        if (isExiting() || readStatusGeneration() != statusGeneration || !isSettingsVisibleBackground())
            return;

        postToUi(() =>
        {
            if (!isExiting() && isSettingsVisibleUi() && readStatusGeneration() == statusGeneration)
                showBrightnessStatus(info);
        });
    }

    private void EnqueueBrightnessWrite(int targetPercent)
    {
        _settingsVisible = !IsExiting && !_panel.IsDisposed && _panel.IsSettingsVisible;
        _ = _brightnessQueue.EnqueueWrite(targetPercent);
    }

    /// <summary>Consulta o suporte e o brilho atual do painel interno fora da thread da interface quando Configurações abre.</summary>
    private void RefreshBrightnessStatusAsync()
    {
        _settingsVisible = !IsExiting && !_panel.IsDisposed && _panel.IsSettingsVisible;
        _ = _brightnessQueue.RefreshStatusAsync();
    }

    private Task GetBrightnessWorkTask() => _brightnessQueue.CurrentTask;

    /// <summary>Alterna manualmente entre a taxa baixa (60 Hz) e a máxima no painel rápido; vale até a próxima troca tomada/bateria.</summary>
    private void ToggleRefreshRate()
    {
        if (IsExiting || _panel.IsDisposed) return;
        ToggleRefreshRateCore(
            _displayCache,
            DisplayService.QueryPrimary,
            DisplayService.SetRefreshRate,
            UpdateDisplayViews,
            onError: error => ShowError(new RuntimeErrorState(
                Summary: "Não foi possível alternar a taxa de atualização da tela.",
                Guidance: "Verifique se o monitor atual suporta a outra frequência ou tente novamente.",
                TechnicalDetails: FormatTechnicalDetails("ToggleRefreshRate", error),
                RetryAction: ToggleRefreshRate,
                TargetTab: PanelTab.Settings)));
    }

    /// <summary>Núcleo testável da alternância de taxa via IPC: usa o cache, força atualização única quando muda e sincroniza views.</summary>
    internal static (bool Ok, string Message, IpcRefreshData? Data) ToggleRefreshIpcCore(
        DisplayStateCache cache,
        Func<RefreshRateInfo?> queryPrimary,
        Func<int, RefreshRateChangeResult> setRefreshRate,
        Action<RefreshRateInfo?> updateDisplayViews)
    {
        var info = cache.GetOrQueryPrimary(queryPrimary);
        if (info is not { CanToggle: true } rates)
            return (false, "O monitor atual não suporta alternância de taxa de atualização.", ToIpcRefreshData(info));
        var result = setRefreshRate(rates.ToggleTarget);
        if (result.Changed)
            info = cache.GetOrQueryPrimary(queryPrimary, forceRefresh: true);
        updateDisplayViews(info);
        var after = ToIpcRefreshData(info);
        return result.Succeeded
            ? (true, $"Taxa de atualização alterada para {rates.ToggleTarget} Hz.", after)
            : (false, result.Error ?? "Não consegui alterar a taxa de atualização.", after);
    }

    /// <summary>Núcleo testável da definição de taxa via IPC: usa o cache, força atualização única quando muda e sincroniza views.</summary>
    internal static (bool Ok, string Message, IpcRefreshData? Data) SetRefreshIpcCore(
        int hz,
        DisplayStateCache cache,
        Func<RefreshRateInfo?> queryPrimary,
        Func<int, RefreshRateChangeResult> setRefreshRate,
        Action<RefreshRateInfo?> updateDisplayViews)
    {
        var info = cache.GetOrQueryPrimary(queryPrimary);
        if (info is { SupportedRates: { Count: > 0 } supported } && !supported.Contains(hz))
            return (false, $"Taxa de {hz} Hz não suportada pelo monitor atual. Taxas disponíveis: {string.Join(", ", supported)} Hz.", ToIpcRefreshData(info));
        var result = setRefreshRate(hz);
        if (result.Changed)
            info = cache.GetOrQueryPrimary(queryPrimary, forceRefresh: true);
        updateDisplayViews(info);
        var after = ToIpcRefreshData(info);
        return result.Succeeded
            ? (true, $"Taxa de atualização definida para {hz} Hz.", after)
            : (false, result.Error ?? $"Não consegui definir {hz} Hz no monitor atual.", after);
    }

    /// <summary>Núcleo testável da alternância manual de taxa: usa o cache e só reconsulta o monitor quando a taxa realmente muda.</summary>
    internal static void ToggleRefreshRateCore(
        DisplayStateCache cache,
        Func<RefreshRateInfo?> queryPrimary,
        Func<int, RefreshRateChangeResult> setRefreshRate,
        Action<RefreshRateInfo?> updateDisplayViews,
        Action<string>? onError = null)
    {
        var info = cache.GetOrQueryPrimary(queryPrimary);
        if (info is not { CanToggle: true } rates)
        {
            updateDisplayViews(info);
            return;
        }

        var result = setRefreshRate(rates.ToggleTarget);
        if (!result.Succeeded && result.Error is not null)
            onError?.Invoke(result.Error);
        if (result.Changed)
            info = cache.GetOrQueryPrimary(queryPrimary, forceRefresh: true);
        updateDisplayViews(info);
    }

    private void RefreshDisplayState(bool forceRefresh = false, bool includeClamshell = true) => RefreshDisplayStateCore(
        _displayCache,
        DisplayService.QueryPrimary,
        UpdateDisplayViews,
        includeClamshell ? () => UpdateClamshellViews() : null,
        forceRefresh);

    /// <summary>Núcleo testável de atualização das views de tela a partir do cache (ou forçando nova leitura).</summary>
    internal static void RefreshDisplayStateCore(
        DisplayStateCache cache,
        Func<RefreshRateInfo?> queryPrimary,
        Action<RefreshRateInfo?> updateDisplayViews,
        Action? updateClamshellViews = null,
        bool forceRefresh = false)
    {
        var info = cache.GetOrQueryPrimary(queryPrimary, forceRefresh);
        updateDisplayViews(info);
        updateClamshellViews?.Invoke();
    }

    private void UpdateDisplayViews(RefreshRateInfo? info) =>
        ApplyDisplayViews(info, ShouldShowRefreshRateAuto(_settings.AutoRefreshRate, _auto.WantedRefreshRateSpec, info, AutoMode.HasProgramRefreshRateRules(_settings.Auto)));

    private void ApplyDisplayViews(RefreshRateInfo? info, bool autoActive)
    {
        _quick.SetRefreshRate(info, autoActive);
        _settingsPage.ShowRefreshRate(info);
    }

    private static bool IsOnAcPower() => SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (IsExiting) return;
        if (e.Mode == PowerModes.Suspend)
            AppLogger.Shared.Info("Energia", "Sistema entrando em suspensão.");
        else if (e.Mode == PowerModes.Resume)
            AppLogger.Shared.Info("Energia", "Sistema retomado da suspensão.");

        if (e.Mode is PowerModes.StatusChange or PowerModes.Resume)
        {
            bool isResume = e.Mode == PowerModes.Resume;
            PostToUi(() =>
            {
                if (isResume)
                    _auto.ResetBrightness();
                _displaySyncDebouncer.Schedule();
            });
        }
    }

    /// <summary>Concilia o modo tampa fechada automático com o estado atual de tomada (AC) e monitor externo.</summary>
    private void EvaluateClamshell(bool notifyOsd, bool reapply = false, bool reportError = false)
    {
        if (IsExiting || _panel.IsDisposed) return;
        bool onAc = IsOnAcPower();
        ClamshellTransition transition = ClamshellTransition.None;

        EvaluateClamshellCore(
            autoClamshell: _settings.AutoClamshell,
            clamshellActive: ClamshellMode.IsActive(_settings),
            settingsVisible: _panel.IsSettingsVisible,
            onAc: onAc,
            cache: _displayCache,
            hasExternalDisplay: DisplayService.HasExternalDisplay,
            reconcile: hasExternal =>
            {
                try
                {
                    var result = ClamshellMode.Reconcile(
                        _settings,
                        onAc,
                        hasExternal,
                        PowerService.ActivePlan(),
                        PowerService.ReadPlanAc,
                        PowerService.WritePlanAc,
                        PersistSettings,
                        PowerService.Commit,
                        reapply: reapply);
                    _settings = result.Settings;
                    transition = result.Transition;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    AppLogger.Shared.Error("TampaFechada", "Falha ao conciliar o modo tampa fechada automático.", ex);
                    if (reportError)
                    {
                        ShowError(new RuntimeErrorState(
                            Summary: "Não foi possível ajustar o modo tampa fechada automático.",
                            Guidance: "O plano de energia do Windows recusou a alteração. Tente novamente ou verifique as Configurações.",
                            TechnicalDetails: FormatExceptionDetails("EvaluateClamshell", ex),
                            RetryAction: () => EvaluateClamshell(notifyOsd: false, reapply: true, reportError: true),
                            TargetTab: PanelTab.Settings));
                    }
                }
            },
            updateClamshellViews: (ac, external) => UpdateClamshellViews(ac, external));

        bool clamshellActive = ClamshellMode.IsActive(_settings);
        if (_modeState.State is { } currentState && currentState.Clamshell != clamshellActive)
            _modeState.Set(currentState with { Clamshell = clamshellActive });
        else if (transition != ClamshellTransition.None)
            RefreshPowerState();

        bool lidProtection = BackgroundMode.IsOn(_settings) || clamshellActive;
        if (transition != ClamshellTransition.None || lidProtection != _shownLidProtection)
            UpdateIcon(force: true);

        if (notifyOsd && transition != ClamshellTransition.None)
            ShowClamshellToast(transition);
    }

    /// <summary>Núcleo testável da avaliação do modo tampa fechada: só consulta monitor externo quando necessário.</summary>
    internal static void EvaluateClamshellCore(
        bool autoClamshell,
        bool clamshellActive,
        bool settingsVisible,
        bool onAc,
        DisplayStateCache cache,
        Func<bool> hasExternalDisplay,
        Action<bool> reconcile,
        Action<bool, bool?> updateClamshellViews)
    {
        bool needsClamshell = autoClamshell || clamshellActive;
        bool? hasExternal = cache.GetOrQueryExternalDisplay(
            hasExternalDisplay,
            required: needsClamshell || settingsVisible);

        if (needsClamshell && hasExternal is { } external)
            reconcile(external);

        updateClamshellViews(onAc, hasExternal);
    }

    private void RestoreAutoLeaseOnExit()
    {
        if (!BackgroundMode.IsOn(_settings) || (!_backgroundLease.IsAutoLeaseActive && !_settings.BackgroundIsAutoLease))
            return;
        try
        {
            _settings = RestoreAutoLeaseOnExitCore(_settings, _backgroundLease.IsAutoLeaseActive, PowerService.WritePlan, PersistSettings, PowerService.Commit);
            _backgroundLease.NotifySessionStopped();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("SegundoPlano", "Falha ao restaurar modo segundo plano automático ao encerrar.", ex);
        }
    }

    private void RestoreClamshellOnExit()
    {
        if (!ClamshellMode.IsActive(_settings)) return;
        try
        {
            var result = ClamshellMode.Deactivate(_settings, PowerService.WritePlanAc, PersistSettings, PowerService.Commit);
            _settings = result.Settings;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppLogger.Shared.Error("TampaFechada", "Falha ao restaurar modo tampa fechada ao encerrar.", ex);
        }
    }

    private void UpdateClamshellMenuText()
    {
        if (_autoClamshellItem is null) return;
        _autoClamshellItem.Text = ClamshellMode.IsActive(_settings)
            ? "Tampa fechada automática (ativo)"
            : "Tampa fechada automática";
    }

    private void UpdateClamshellViews(bool? onAc = null, bool? hasExternal = null) => UpdateClamshellViewsCore(
        settingsVisible: _panel.IsSettingsVisible,
        onAc: onAc ?? IsOnAcPower(),
        hasExternal: hasExternal,
        cache: _displayCache,
        hasExternalDisplay: DisplayService.HasExternalDisplay,
        updateMenuText: UpdateClamshellMenuText,
        showSettingsStatus: (ac, external) =>
            _settingsPage.ShowClamshellStatus(new ClamshellStatus(_settings.AutoClamshell, ac, external, ClamshellMode.IsActive(_settings))));

    /// <summary>Núcleo testável de atualização das views do modo tampa fechada sem consultar Win32 com a aba oculta.</summary>
    internal static void UpdateClamshellViewsCore(
        bool settingsVisible,
        bool onAc,
        bool? hasExternal,
        DisplayStateCache cache,
        Func<bool> hasExternalDisplay,
        Action updateMenuText,
        Action<bool, bool> showSettingsStatus)
    {
        updateMenuText();
        bool? external = hasExternal ?? cache.GetOrQueryExternalDisplay(hasExternalDisplay, required: settingsVisible);
        if (external is { } ext)
            showSettingsStatus(onAc, ext);
    }

    /// <summary>Atualiza o estado de tela cheia (quando a pílula ou a regra de tela cheia está ativa) e a visibilidade da pílula.</summary>
    private void UpdatePillVisibility()
    {
        bool pollFullscreen = _settings.ShowPill || BackgroundTimers.ShouldPollFullscreenAuto(_settings);
        if (pollFullscreen)
        {
            _tickScheduler.MarkFullscreenChecked(Environment.TickCount64);
            _fullscreenApp = FullscreenGuard.IsFullscreenAppActive();
        }
        else
        {
            _fullscreenApp = false;
        }

        if (!_settings.ShowPill)
        {
            if (_pill.Visible)
            {
                _pill.Hide();
                SyncSensorPolling();
            }
            return;
        }

        bool show = !_fullscreenApp;
        if (show == _pill.Visible) return;
        if (show)
        {
            if (!IsAnyUiVisible) RefreshPowerState();
            if (ActivityMode == SystemActivityMode.Active)
                _sensors.SetDemand(ComputeSensorDemand(_panel.IsMonitorVisible, pillVisible: true, _flyout.IsActive)
                    | (_menuOpen ? SensorDemand.ActiveCadence : SensorDemand.None));
            if (_sensors.Latest is { } s && !ReferenceEquals(s, _lastPillSnapshot))
            {
                _lastPillSnapshot = s;
                _pill.Push(s);
            }
            _pill.Show();
        }
        else _pill.Hide();
        SyncSensorPolling();
    }

    private void ToggleQuickPanel()
    {
        if (IsExiting || _panel.IsDisposed) return;
        if (_quick.Visible) { _quick.Hide(); return; }
        ExpireBackgroundIfDue();
        _quick.RefreshBackgroundCountdown();
        RefreshDisplayState(includeClamshell: false);
        _quick.SetTemperature(_sensors.Latest?.TempMax, MetricThresholds.From(_settings));
        bool fromPill = _pill.Visible;
        var origin = _flyout.OpenBody ?? _pill.ScreenBody;
        PositionQuickPanel();
        if (fromPill) _quick.PrepareOpen(origin);
        _quick.Show();
        PositionQuickPanel();
        if (fromPill)
        {
            _quickOverPill = true;
            _quick.OpenFrom(origin);
            _pill.CoverByPanel(true);
        }
        _flyout.Hide();
        _quick.Activate();
        _quick.FocusActiveMode();
    }

    /// <summary>Posiciona o painel rápido por cima da pílula, na mesma borda, ou centralizado no monitor ativo quando a pílula está oculta.</summary>
    private void PositionQuickPanel()
    {
        _positioningQuick = true;
        try
        {
            var edge = _pill.Visible ? _pill.DockEdge : DockEdges.None;
            _quick.SetEdge(edge);
            _quick.PerformLayout();
            if (_pill.Visible)
            {
                var area = Screen.FromControl(_pill).WorkingArea;
                var size = FlyoutPlacement.ScaleSizeForDpi(_quick.Size, _quick.DeviceDpi, _pill.DeviceDpi);
                _quick.Location = FlyoutPlacement.Cover(_pill.Bounds, edge, size, area);
            }
            else
            {
                var activeArea = Screen.FromPoint(Cursor.Position).WorkingArea;
                _quick.Location = FlyoutPlacement.PlaceCentered(_quick.Size, activeArea);
            }
        }
        finally { _positioningQuick = false; }
    }

    private void OnTick()
    {
        if (IsExiting || _panel.IsDisposed || ActivityMode != SystemActivityMode.Active) return;
        if (!ExpireBackgroundIfDue())
            CheckBackgroundPreExpiry();
        if (BackgroundMode.IsOn(_settings) && _settings.BackgroundUntilUtc is { } untilUtc)
        {
            if (_panel.Visible) _panel.RefreshBackgroundCountdown();
            if (_quick.Visible) _quick.RefreshBackgroundCountdown();
            if (_flyout.IsVisible) _flyout.RefreshCountdown();
            if (_menuOpen) UpdateBackgroundMenu(true, untilUtc);
        }
        long nowMs = Environment.TickCount64;
        if (_tickScheduler.ShouldCheckFullscreen(_settings.ShowPill, nowMs, BackgroundTimers.ShouldPollFullscreenAuto(_settings)))
            UpdatePillVisibility();
        SyncSensorPolling();
        // Só atualiza o que é mostrado quando alguma janela está visível; a reaplicação vem do SystemActivityMonitor.
        if (_tickScheduler.ShouldRefreshPower(IsAnyUiVisible, nowMs)) RefreshPowerState();
        RunAutoMode();

        var error = _sensors.LastError;
        _panel.SetSensorError(error);

        var s = _sensors.Latest;
        var dispatch = PlanTickDispatch(s, error, _pill.Visible, ref _lastPushedSnapshot, ref _lastPillSnapshot, ref _lastSensorError);
        if (s is null)
        {
            if (dispatch.UpdateIcon) UpdateIcon(force: false, snapshot: null);
            if (dispatch.UpdateFlyoutError) _flyout.UpdateError(error);
            return;
        }
        if (dispatch.UpdateIcon) UpdateIcon(force: false, s);
        if (dispatch.PushPanel) _panel.Push(s);
        if (dispatch.PushPill) _pill.Push(s);
        if (_quick.Visible) _quick.SetTemperature(s.TempMax, MetricThresholds.From(_settings));
        if (dispatch.UpdateFlyout) _flyout.Update(s, error);
        CheckMetricAlerts(s, DateTime.Now);
    }

    internal readonly record struct TickDispatch(
        bool UpdateIcon,
        bool PushPanel,
        bool PushPill,
        bool UpdateFlyout,
        bool UpdateFlyoutError);

    /// <summary>Decide quais superfícies precisam atualizar neste tick de 1 Hz sem empurrar snapshots nem erros repetidos.</summary>
    internal static TickDispatch PlanTickDispatch(
        Snapshot? snapshot,
        string? error,
        bool pillVisible,
        ref Snapshot? lastPushedSnapshot,
        ref Snapshot? lastPillSnapshot,
        ref string? lastSensorError)
    {
        bool errorChanged = !string.Equals(error, lastSensorError, StringComparison.Ordinal);
        if (snapshot is null)
        {
            if (!errorChanged) return default;
            lastSensorError = error;
            return new TickDispatch(UpdateIcon: true, PushPanel: false, PushPill: false, UpdateFlyout: false, UpdateFlyoutError: true);
        }

        bool snapshotChanged = !ReferenceEquals(snapshot, lastPushedSnapshot);
        bool updateIcon = snapshotChanged || errorChanged;
        bool pushPanel = snapshotChanged;
        bool updateFlyout = snapshotChanged || errorChanged;
        if (updateIcon)
        {
            lastPushedSnapshot = snapshot;
            lastSensorError = error;
        }

        bool pushPill = pillVisible && !ReferenceEquals(snapshot, lastPillSnapshot);
        if (pushPill)
            lastPillSnapshot = snapshot;

        return new TickDispatch(updateIcon, pushPanel, pushPill, updateFlyout, UpdateFlyoutError: false);
    }

    /// <summary>Define o texto e o tipo acionável do balão de temperatura alta.</summary>
    internal static (TrayBalloonKind Kind, string Text) PrepareOverheatBalloon(double celsius, int alertSeconds, bool turboOn, bool autoCooled)
    {
        string text = $"Está em {celsius:0} °C há mais de {alertSeconds} s.";
        if (autoCooled)
            return (TrayBalloonKind.None, text + " Troquei para o perfil Frio.");
        if (turboOn)
            return (TrayBalloonKind.OverheatAlert, text + " Clique aqui para trocar para o perfil Frio.");
        return (TrayBalloonKind.None, text);
    }

    /// <summary>Define o texto e o tipo acionável do balão de GPU quente.</summary>
    internal static (TrayBalloonKind Kind, string Text) PrepareGpuOverheatBalloon(double celsius, int alertSeconds, bool turboOn)
    {
        string text = $"GPU NVIDIA em {celsius:0} °C há mais de {alertSeconds} s.";
        string actionHint = turboOn
            ? " Clique aqui para aplicar o modo Frio."
            : " Clique aqui para abrir o Monitor.";
        return (TrayBalloonKind.GpuOverheatAlert, text + actionHint);
    }

    /// <summary>Define o texto e o tipo acionável do balão de memória RAM alta.</summary>
    internal static (TrayBalloonKind Kind, string Text) PrepareHighRamBalloon(double percent, int alertSeconds) =>
        (
            TrayBalloonKind.HighRamAlert,
            $"Uso de RAM em {percent:0}% há mais de {alertSeconds} s. Clique aqui para abrir o Monitor.");

    /// <summary>Define o texto e o tipo acionável do balão de bateria baixa.</summary>
    internal static (TrayBalloonKind Kind, string Text) PrepareLowBatteryBalloon(double percent, int alertSeconds) =>
        (
            TrayBalloonKind.LowBatteryAlert,
            $"Bateria em {percent:0}% (fora da tomada) há mais de {alertSeconds} s. Clique aqui para aplicar o modo Economia.");

    /// <summary>Define o texto e o tipo acionável do balão de erro em tempo de execução.</summary>
    internal static (TrayBalloonKind Kind, string Title, string Text) PrepareRuntimeErrorBalloon(RuntimeErrorState error)
    {
        string summary = string.IsNullOrWhiteSpace(error.Summary)
            ? "Ocorreu um erro ao executar uma ação."
            : error.Summary.Trim();
        return (
            TrayBalloonKind.RuntimeError,
            "ThermoBook: atenção necessária",
            $"{summary} Clique aqui para abrir o painel e ver opções de recuperação.");
    }

    /// <summary>Define o texto e o tipo acionável do balão de pré-expiração do modo segundo plano (5 min antes).</summary>
    internal static (TrayBalloonKind Kind, string Title, string Text) PrepareBackgroundPreExpiryBalloon(
        DateTime untilUtc, DateTime nowUtc, TimeZoneInfo? timeZone = null)
    {
        var remaining = BackgroundMode.Remaining(untilUtc, nowUtc) ?? TimeSpan.Zero;
        string remText = BackgroundMode.FormatRemaining(remaining);
        string prefix = remText is "1 min" or "< 1 min" ? "Falta" : "Faltam";
        string endTime = BackgroundMode.FormatLocalEndTime(untilUtc, timeZone);
        return (
            TrayBalloonKind.BackgroundPreExpiry,
            "ThermoBook: modo segundo plano acabando",
            $"{prefix} {remText} (até {endTime}). Clique aqui para estender por mais 30 min.");
    }

    /// <summary>Define o texto e o tipo acionável do balão exibido quando o modo segundo plano expira.</summary>
    internal static (TrayBalloonKind Kind, string Title, string Text) PrepareBackgroundExpiredBalloon() =>
        (
            TrayBalloonKind.BackgroundExpired,
            "ThermoBook: modo segundo plano desligado",
            "O tempo acabou e a suspensão do Windows voltou ao normal. Clique aqui para ligar por mais 30 min.");

    /// <summary>Consome o tipo do balão ativo no clique e o limpa imediatamente para evitar reuso.</summary>
    internal static TrayBalloonKind ConsumeBalloonClick(ref TrayBalloonKind activeBalloon)
    {
        var kind = activeBalloon;
        activeBalloon = TrayBalloonKind.None;
        return kind;
    }

    /// <summary>Limpa o tipo do balão ativo ao fechar ou substituir um aviso na bandeja.</summary>
    internal static void ClearBalloon(ref TrayBalloonKind activeBalloon) =>
        activeBalloon = TrayBalloonKind.None;

    /// <summary>Roteia o clique de um balão da bandeja para a ação correspondente, consumindo o tipo ativo.</summary>
    internal static TrayBalloonKind RouteBalloonClick(
        ref TrayBalloonKind activeBalloon,
        bool turboOn,
        Action applyCold,
        Action applyEconomy,
        Action<PanelTab?> showPanel,
        Action installUpdate,
        Action extendBackground,
        Action enableBackground)
    {
        var kind = ConsumeBalloonClick(ref activeBalloon);
        switch (kind)
        {
            case TrayBalloonKind.OverheatAlert:
                applyCold();
                break;
            case TrayBalloonKind.GpuOverheatAlert:
                if (turboOn) applyCold();
                else showPanel(PanelTab.Monitor);
                break;
            case TrayBalloonKind.HighRamAlert:
                showPanel(PanelTab.Monitor);
                break;
            case TrayBalloonKind.LowBatteryAlert:
                applyEconomy();
                break;
            case TrayBalloonKind.RuntimeError:
                showPanel(null);
                break;
            case TrayBalloonKind.UpdateAvailable:
                installUpdate();
                break;
            case TrayBalloonKind.BackgroundPreExpiry:
                extendBackground();
                break;
            case TrayBalloonKind.BackgroundExpired:
                enableBackground();
                break;
        }
        return kind;
    }

    private void ShowBalloon(TrayBalloonKind kind, int timeout, string title, string text, ToolTipIcon icon)
    {
        _activeBalloon = kind;
        _tray.ShowBalloonTip(timeout, title, text, icon);
    }

    private void OnBalloonTipClicked()
    {
        RouteBalloonClick(
            ref _activeBalloon,
            turboOn: _turbo is > 0,
            applyCold: () =>
            {
                if (ApplyMode(Cold)) ShowModeToast(Cold, isAuto: false);
            },
            applyEconomy: () =>
            {
                if (ApplyMode(Economy)) ShowModeToast(Economy, isAuto: false);
            },
            showPanel: ShowPanel,
            installUpdate: StartInstallUpdate,
            extendBackground: () => ExtendBackground(BackgroundTimers.BalloonExtensionDuration),
            enableBackground: () => SetBackground(enable: true, BackgroundTimers.BalloonExtensionDuration));
    }

    private void OnBalloonTipClosed() => ClearBalloon(ref _activeBalloon);

    private static TempAlert? CreateGpuAlert(Settings s) =>
        s.GpuAlertCelsius is { } limit && double.IsFinite(limit)
            ? new TempAlert(limit, TimeSpan.FromSeconds(s.AlertSeconds))
            : null;

    private static TempAlert? CreateRamAlert(Settings s) =>
        s.RamAlertPercent is { } limit
            ? new TempAlert(limit, TimeSpan.FromSeconds(s.AlertSeconds))
            : null;

    private static TempAlert? CreateBatteryAlert(Settings s) =>
        s.LowBatteryAlertPercent is { } limit
            ? new TempAlert(limit, TimeSpan.FromSeconds(s.AlertSeconds), hysteresis: 5, direction: ThresholdDirection.Below)
            : null;

    private void ApplyMetricThresholds(Settings settings)
    {
        var thresholds = MetricThresholds.From(settings);
        _pill.SetThresholds(thresholds);
        _flyout.SetThresholds(thresholds);
        _panel.SetThresholds(thresholds);
    }

    private void CheckMetricAlerts(Snapshot s, DateTime now)
    {
        if (s.TempMax is { } temp && double.IsFinite(temp) && _alert.Check(temp, now))
            OnOverheat(temp);
        if (_gpuAlert is not null && s.GpuTemp is { } gpuTemp && double.IsFinite(gpuTemp) && _gpuAlert.Check(gpuTemp, now))
            OnGpuOverheat(gpuTemp);
        if (_ramAlert is not null && s.RamPercent is { } ramPct && double.IsFinite(ramPct) && _ramAlert.Check(ramPct, now))
            OnHighRam(ramPct);
        if (_batteryAlert is not null && s.Battery is { HasBattery: true } bat && double.IsFinite(bat.Percent)
            && _batteryAlert.Check(bat.Percent, now, suppressed: bat.Plugged))
            OnLowBattery(bat.Percent);
    }

    private void OnOverheat(double celsius)
    {
        bool turboOn = _turbo is > 0; // Frio e Silencioso já estão com o turbo desligado
        bool autoCooled = turboOn && _settings.AutoCool && ApplyMode(Cold);
        var (kind, text) = PrepareOverheatBalloon(celsius, _settings.AlertSeconds, turboOn, autoCooled);
        ShowBalloon(kind, 10_000, "ThermoBook: temperatura alta", text, ToolTipIcon.Warning);
    }

    private void OnGpuOverheat(double celsius)
    {
        bool turboOn = _turbo is > 0;
        var (kind, text) = PrepareGpuOverheatBalloon(celsius, _settings.AlertSeconds, turboOn);
        ShowBalloon(kind, 10_000, "ThermoBook: GPU quente", text, ToolTipIcon.Warning);
    }

    private void OnHighRam(double percent)
    {
        var (kind, text) = PrepareHighRamBalloon(percent, _settings.AlertSeconds);
        ShowBalloon(kind, 10_000, "ThermoBook: memória RAM alta", text, ToolTipIcon.Warning);
    }

    private void OnLowBattery(double percent)
    {
        var (kind, text) = PrepareLowBatteryBalloon(percent, _settings.AlertSeconds);
        ShowBalloon(kind, 10_000, "ThermoBook: bateria baixa", text, ToolTipIcon.Warning);
    }

    private void UpdateIcon(bool force, Snapshot? snapshot = null)
    {
        var s = snapshot ?? _sensors.Latest;
        var error = _sensors.LastError;
        bool clamshell = ClamshellMode.IsActive(_settings);
        bool lidProtection = BackgroundMode.IsOn(_settings) || clamshell;
        double alertCelsius = _settings.AlertCelsius;

        double? temp = s?.TempMax is { } t ? Math.Round(t) : null;
        if (force || temp != _shownTemp || lidProtection != _shownLidProtection || alertCelsius != _shownAlertCelsius)
        {
            var old = _icon;
            _icon = TrayIconRenderer.Render(temp, IconSize, lidProtection, alertCelsius);
            _tray.Icon = _icon;
            old.Dispose();
            _shownTemp = temp;
            _shownLidProtection = lidProtection;
            _shownAlertCelsius = alertCelsius;
        }

        var (statusChanged, summary, tipChanged, tip) = PrepareTrayText(
            s, _profileLabel, error, force, Environment.TickCount64, ref _shownStatus, ref _trayTipState, clamshell, includeStatus: _menuOpen, hasUnreadRuntimeError: _runtimeError.IsUnread);
        if (statusChanged) _status.Text = summary;
        if (tipChanged) _tray.Text = tip;
    }

    /// <summary>Atualiza o resumo do item de status do menu da bandeja (ex.: ao abrir o menu após diferimento).</summary>
    internal static bool SyncMenuStatus(Snapshot? s, string? sensorError, ref string? shownStatus, out string statusText, bool hasUnreadRuntimeError = false)
    {
        statusText = FormatTrayMenuStatus(s, sensorError, hasUnreadRuntimeError);
        if (string.Equals(shownStatus, statusText, StringComparison.Ordinal))
            return false;
        shownStatus = statusText;
        return true;
    }

    /// <summary>Formata o status e o tooltip da bandeja (limitado a 127 caracteres) cobrindo sensores ausentes/erros WMI e indica o que mudou em relação ao que já está exibido.</summary>
    internal static (bool StatusChanged, string Summary, bool TipChanged, string Tip) PrepareTrayText(
        Snapshot? s, string profileLabel, string? sensorError,
        ref string? shownStatus, ref string? shownTip, bool clamshell = false, bool hasUnreadRuntimeError = false)
    {
        var (summary, tip) = FormatTrayStatus(s, profileLabel, sensorError, clamshell, hasUnreadRuntimeError);

        bool statusChanged = !string.Equals(shownStatus, summary, StringComparison.Ordinal);
        if (statusChanged) shownStatus = summary;

        bool tipChanged = !string.Equals(shownTip, tip, StringComparison.Ordinal);
        if (tipChanged) shownTip = tip;

        return (statusChanged, summary, tipChanged, tip);
    }

    /// <summary>
    /// Formata o status e o tooltip da bandeja aplicando intervalo mínimo de <see cref="TrayTooltipMinIntervalMs"/>
    /// para atualizações não forçadas de <c>NotifyIcon.Text</c>, salvo mudança de erro, temperatura, bateria, tampa fechada ou erro pendente.
    /// Quando <paramref name="includeStatus"/> é false (menu fechado), adia a formatação do resumo do menu.
    /// </summary>
    internal static (bool StatusChanged, string Summary, bool TipChanged, string Tip) PrepareTrayText(
        Snapshot? s, string profileLabel, string? sensorError,
        bool force, long nowMs,
        ref string? shownStatus, ref TrayTooltipThrottleState tipState, bool clamshell = false, bool includeStatus = true, bool hasUnreadRuntimeError = false)
    {
        bool statusChanged = false;
        string summary = shownStatus ?? "";
        if (includeStatus)
            statusChanged = SyncMenuStatus(s, sensorError, ref shownStatus, out summary, hasUnreadRuntimeError);

        string? normalizedError = string.IsNullOrWhiteSpace(sensorError) ? null : sensorError.Trim();
        double? temp = s?.TempMax is { } t ? Math.Round(t) : null;
        double? batteryPct = s?.Battery is { HasBattery: true } b && double.IsFinite(b.Percent)
            ? Math.Round(b.Percent)
            : null;

        bool urgent = force
            || !tipState.HasUpdated
            || !string.Equals(normalizedError, tipState.LastError, StringComparison.Ordinal)
            || temp != tipState.LastTemp
            || batteryPct != tipState.LastBatteryPercent
            || clamshell != tipState.LastClamshell
            || hasUnreadRuntimeError != tipState.LastUnreadRuntimeError
            || nowMs - tipState.LastUpdateMs >= TrayTooltipMinIntervalMs;

        if (!urgent)
            return (statusChanged, summary, TipChanged: false, tipState.ShownTip ?? "");

        string tip = FormatTrayTooltip(s, profileLabel, sensorError, clamshell, hasUnreadRuntimeError);
        if (string.Equals(tipState.ShownTip, tip, StringComparison.Ordinal))
            return (statusChanged, summary, TipChanged: false, tip);

        tipState.ShownTip = tip;
        tipState.LastError = normalizedError;
        tipState.LastTemp = temp;
        tipState.LastBatteryPercent = batteryPct;
        tipState.LastClamshell = clamshell;
        tipState.LastUnreadRuntimeError = hasUnreadRuntimeError;
        tipState.LastUpdateMs = nowMs;
        tipState.HasUpdated = true;
        return (statusChanged, summary, TipChanged: true, tip);
    }

    /// <summary>Formata apenas a linha de resumo exibida no topo do menu de contexto da bandeja.</summary>
    internal static string FormatTrayMenuStatus(Snapshot? s, string? sensorError, bool hasUnreadRuntimeError = false)
    {
        bool hasError = !string.IsNullOrWhiteSpace(sensorError);
        string runtimeSuffix = hasUnreadRuntimeError ? " · Erro pendente" : "";
        if (s is null)
            return (hasError ? "Erro ao ler sensores (WMI)" : "Lendo sensores...") + runtimeSuffix;

        string tempText = s.TempMax is { } t ? $"{Math.Round(t):0} °C" : "--";
        string ramText = s.RamPercent is { } r ? $"{r:0}%" : "--";
        string summary = $"{tempText} · CPU {s.CpuUse:0}% · GPU {s.Gpu:0}% · RAM {ramText}";
        if (hasError) summary += " · Erro WMI";
        return summary + runtimeSuffix;
    }

    /// <summary>Formata apenas o tooltip da bandeja (máx. 127 caracteres).</summary>
    internal static string FormatTrayTooltip(Snapshot? s, string profileLabel, string? sensorError, bool clamshell = false, bool hasUnreadRuntimeError = false)
    {
        bool hasError = !string.IsNullOrWhiteSpace(sensorError);
        string clamshellSuffix = clamshell ? " · Tampa fechada" : "";
        string runtimeLine = hasUnreadRuntimeError ? "\nAviso: erro pendente (abra o painel)" : "";
        string tip;

        if (s is null)
        {
            tip = hasError
                ? $"ThermoBook - Erro nos sensores\n{sensorError!.Trim()}{runtimeLine}\nPerfil: {profileLabel}{clamshellSuffix}"
                : hasUnreadRuntimeError
                    ? $"ThermoBook{runtimeLine}\nPerfil: {profileLabel}{clamshellSuffix}"
                    : (clamshell ? "ThermoBook\nTampa fechada ativa" : "ThermoBook");
        }
        else
        {
            string tempText = s.TempMax is { } t ? $"{Math.Round(t):0} °C" : "--";
            string ramText = s.RamPercent is { } r ? $"{r:0}%" : "--";
            string batLine = s.Battery is { HasBattery: true } bat ? $"\n{BatteryFormatter.FormatTraySegment(bat)}" : "";
            string sensorLine = hasError ? "\nAviso: erro nos sensores" : "";
            tip = $"ThermoBook - {tempText}\nCPU {s.CpuUse:0}% · GPU {s.Gpu:0}% · RAM {ramText}{batLine}{sensorLine}{runtimeLine}\nPerfil: {profileLabel}{clamshellSuffix}";
        }

        return tip.Length > 127 ? tip[..127] : tip;
    }

    /// <summary>Monta o resumo do menu e o tooltip da bandeja (máx. 127 caracteres), cobrindo sensores ausentes, erros WMI e erros pendentes.</summary>
    internal static (string StatusText, string TooltipText) FormatTrayStatus(Snapshot? s, string profileLabel, string? sensorError, bool clamshell = false, bool hasUnreadRuntimeError = false) =>
        (FormatTrayMenuStatus(s, sensorError, hasUnreadRuntimeError), FormatTrayTooltip(s, profileLabel, sensorError, clamshell, hasUnreadRuntimeError));

    private static RuntimeErrorState CreateHotkeyRegistrationError(string technicalDetails, Action retry) =>
        new(
            Summary: "Não foi possível registrar todos os atalhos globais.",
            Guidance: "Outro aplicativo pode estar usando a mesma combinação. Ajuste os atalhos em Configurações ou tente novamente.",
            TechnicalDetails: FormatTechnicalDetails("RegisterInitialHotkeys", technicalDetails),
            RetryAction: retry,
            TargetTab: PanelTab.Settings);

    internal static string FormatExceptionDetails(string operation, Exception ex) =>
        $"Operação: {operation}\r\nTipo: {ex.GetType().FullName}\r\nMensagem: {ex.Message}";

    internal static string FormatTechnicalDetails(string operation, string? details) =>
        string.IsNullOrWhiteSpace(details)
            ? $"Operação: {operation}"
            : $"Operação: {operation}\r\nDetalhes: {details.Trim()}";

    private void ShowError(RuntimeErrorState error)
    {
        if (IsExiting || _panel.IsDisposed) return;
        bool panelVisible = _panel.Visible && _panel.WindowState != FormWindowState.Minimized;
        _runtimeError = error with { IsUnread = !panelVisible };
        _panel.SetRuntimeError(_runtimeError);
        UpdateIcon(force: true);
        var (kind, title, text) = PrepareRuntimeErrorBalloon(_runtimeError);
        ShowBalloon(kind, 5000, title, text, ToolTipIcon.Error);
    }

    /// <summary>O painel só fecha de verdade quando o Windows encerra a sessão ou um instalador pede para liberar o .exe
    /// (Restart Manager). Sem isto as janelas somem, mas o processo continua vivo na bandeja e segura o arquivo.</summary>
    internal static void ExitWhenPanelCloses(Form panel, Action exit) => panel.FormClosed += (_, _) => exit();

    protected override void ExitThreadCore()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0)
        {
            base.ExitThreadCore();
            return;
        }

        AppLogger.Shared.Info("TrayApp", "ThermoBook encerrando.");
        _settingsPage.FlushPendingNumericChanges();
        _shutdown.Cancel();
        _ipcServer.Dispose();
        _keepAwakeLock.Release();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        InvalidateUpdateCheck();
        _displaySyncDebouncer.Dispose();
        _timer.Stop();
        _timer.Dispose();
        _sensors.SnapshotUpdated -= OnSensorSnapshot;
        _sensors.NetworkAdaptersListed -= OnNetworkAdaptersListed;
        _sensors.Dispose(); // encerra a thread de sensores antes de dar Flush no histórico
        var drainSw = Stopwatch.StartNew();
        bool timersDrained = BackgroundTimers.DrainAll(
            timers: [_processTimer, _updateTimer, _backgroundExpiryTimer],
            waitHandles: [_openPanelWait],
            totalTimeoutMs: BackgroundTimers.ShutdownDrainTimeoutMs);
        RestoreAutoLeaseOnExit();
        RestoreClamshellOnExit();
        int remainingMs = (int)Math.Max(0, BackgroundTimers.ShutdownDrainTimeoutMs - drainSw.ElapsedMilliseconds);
        bool updateCheckDrained = WaitTask(Volatile.Read(ref _updateCheckTask), remainingMs);
        remainingMs = (int)Math.Max(0, BackgroundTimers.ShutdownDrainTimeoutMs - drainSw.ElapsedMilliseconds);
        bool installDrained = WaitTask(Volatile.Read(ref _installTask), remainingMs);
        remainingMs = (int)Math.Max(0, BackgroundTimers.ShutdownDrainTimeoutMs - drainSw.ElapsedMilliseconds);
        bool brightnessDrained = WaitTask(GetBrightnessWorkTask(), remainingMs);
        _history.WriteStatusChanged -= OnHistoryWriteStatusChanged;
        _history.Flush(); // o minuto em andamento não se perde ao sair
        _history.Dispose();
        _activityMonitor.Dispose();
        _hotkeyWindow.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _backgroundMenuItems.Dispose();
        _panel.SettingsVisibilityChanged -= OnSettingsVisibilityChanged;
        _panel.RuntimeErrorDismissed -= OnRuntimeErrorCleared;
        _panel.RuntimeErrorRetried -= OnRuntimeErrorCleared;
        _panel.Dispose();
        _quick.VisibleChanged -= OnQuickVisibilityChanged;
        _quick.SizeChanged -= OnQuickSizeChanged;
        _quick.Dispose();
        _modeToast.Dispose();
        _flyout.ActivityChanged -= SyncSensorPolling;
        _flyout.Dispose();
        _pill.Dispose();
        _menu.Dispose();
        _menuBoldFont.Dispose();
        _icon.Dispose();
        if (ShouldDisposeShutdown(timersDrained, updateCheckDrained, installDrained, brightnessDrained))
            _shutdown.Dispose();
        base.ExitThreadCore();
    }

    internal enum HotkeyAction
    {
        DisplayOff = 1,
        CycleMode = 2,
        QuickPanel = 3,
        CycleModeBackward = 4,
        TogglePill = 5,
        TogglePillClickThrough = 6,
        ToggleBackground = 7,
        ModeEconomia = 8,
        ModeFrio = 9,
        ModeEficiencia = 10,
        ModeEquilibrado = 11,
        ModeAlto = 12,
        ModeMaximo = 13,
    }

    private readonly record struct HotkeySlot(
        HotkeyAction Action,
        string Label,
        Func<Settings, string> Get,
        Func<Settings, string, Settings> Set);

    private static readonly HotkeySlot[] HotkeySlots =
    [
        new(HotkeyAction.DisplayOff, "desligar a tela", s => s.Hotkey, (s, v) => s with { Hotkey = v }),
        new(HotkeyAction.CycleMode, "alternar modo", s => s.CycleModeHotkey, (s, v) => s with { CycleModeHotkey = v }),
        new(HotkeyAction.QuickPanel, "painel rápido", s => s.QuickPanelHotkey, (s, v) => s with { QuickPanelHotkey = v }),
        new(HotkeyAction.CycleModeBackward, "modo anterior", s => s.CycleModeBackwardHotkey, (s, v) => s with { CycleModeBackwardHotkey = v }),
        new(HotkeyAction.TogglePill, "mostrar/ocultar pílula", s => s.TogglePillHotkey, (s, v) => s with { TogglePillHotkey = v }),
        new(HotkeyAction.TogglePillClickThrough, "ignorar cliques na pílula", s => s.TogglePillClickThroughHotkey, (s, v) => s with { TogglePillClickThroughHotkey = v }),
        new(HotkeyAction.ToggleBackground, "modo segundo plano", s => s.ToggleBackgroundHotkey, (s, v) => s with { ToggleBackgroundHotkey = v }),
        new(HotkeyAction.ModeEconomia, "modo Economia", s => s.ModeEconomiaHotkey, (s, v) => s with { ModeEconomiaHotkey = v }),
        new(HotkeyAction.ModeFrio, "modo Frio", s => s.ModeFrioHotkey, (s, v) => s with { ModeFrioHotkey = v }),
        new(HotkeyAction.ModeEficiencia, "modo Eficiência", s => s.ModeEficienciaHotkey, (s, v) => s with { ModeEficienciaHotkey = v }),
        new(HotkeyAction.ModeEquilibrado, "modo Equilibrado", s => s.ModeEquilibradoHotkey, (s, v) => s with { ModeEquilibradoHotkey = v }),
        new(HotkeyAction.ModeAlto, "modo Alto", s => s.ModeAltoHotkey, (s, v) => s with { ModeAltoHotkey = v }),
        new(HotkeyAction.ModeMaximo, "modo Máximo", s => s.ModeMaximoHotkey, (s, v) => s with { ModeMaximoHotkey = v }),
    ];

    /// <summary>Registra todos os atalhos iniciais independentemente e junta eventuais falhas num único aviso.</summary>
    internal static string? RegisterInitialHotkeys(Settings settings, Func<HotkeyAction, string?, bool> register)
        => RegisterInitialHotkeys(settings, register, out _);

    /// <summary>Registra todos os atalhos iniciais, preenche o estado persistente de cada slot e junta eventuais falhas num único aviso.</summary>
    internal static string? RegisterInitialHotkeys(
        Settings settings,
        Func<HotkeyAction, string?, bool> register,
        out Dictionary<HotkeyAction, HotkeySlotState> states)
    {
        states = new Dictionary<HotkeyAction, HotkeySlotState>(HotkeySlots.Length);
        List<(HotkeySlot Slot, string Text)> registered = [];
        List<string> failed = [];
        foreach (var slot in HotkeySlots)
        {
            string text = slot.Get(settings) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                register(slot.Action, "");
                states[slot.Action] = HotkeySlotState.Disabled();
                continue;
            }
            if (!HotkeyService.TryParse(text, out _, out _, out string? parseError))
            {
                states[slot.Action] = HotkeySlotState.Invalid(parseError!);
                failed.Add($"{slot.Label} ({text})");
                continue;
            }
            var duplicate = registered.FirstOrDefault(prev => HotkeyService.SameBinding(prev.Text, text));
            if (duplicate.Text is not null)
            {
                states[slot.Action] = HotkeySlotState.Conflict($"O atalho {text} já está em uso em \"{duplicate.Slot.Label}\".");
                failed.Add($"{slot.Label} ({text})");
                continue;
            }
            if (!register(slot.Action, text))
            {
                states[slot.Action] = HotkeySlotState.Conflict($"Não consegui registrar {text} (já em uso por outro programa).");
                failed.Add($"{slot.Label} ({text})");
                continue;
            }
            registered.Add((slot, text));
            states[slot.Action] = HotkeySlotState.Active();
        }
        return failed.Count switch
        {
            0 => null,
            1 => $"Não consegui registrar o atalho {failed[0]} (já em uso ou inválido). O ThermoBook segue sem ele.",
            _ => $"Não consegui registrar os atalhos {string.Join(", ", failed)} (já em uso ou inválidos). O ThermoBook segue sem eles.",
        };
    }

    private readonly record struct PendingHotkeyUpdate(HotkeySlot Slot, string OldText, string NewText, bool WasLive);

    /// <summary>Valida colisões com base no estado vivo, libera os atalhos atualizados antes de registrar os novos e verifica o rollback.</summary>
    internal static (Settings Resolved, string? Error) ReconcileHotkeys(
        Settings previous,
        Settings next,
        Func<HotkeyAction, string?, bool> register,
        Func<HotkeyAction, bool>? isRegistered = null,
        HotkeyAction? retryAction = null,
        IDictionary<HotkeyAction, HotkeySlotState>? slotStates = null)
    {
        var resolved = next;
        List<string> errors = [];
        List<PendingHotkeyUpdate> pending = [];
        List<(HotkeySlot Slot, string Binding)> activeUnchanged = [];
        List<HotkeySlot> inactiveUnchanged = [];

        foreach (var slot in HotkeySlots)
        {
            string oldText = slot.Get(previous) ?? "";
            string newText = slot.Get(next) ?? "";
            bool wasLive = isRegistered is not null
                ? isRegistered(slot.Action)
                : !string.IsNullOrWhiteSpace(oldText);
            bool isRetry = retryAction == slot.Action && !string.IsNullOrWhiteSpace(newText) && !wasLive;

            if (newText != oldText || isRetry)
            {
                pending.Add(new PendingHotkeyUpdate(slot, oldText, newText, wasLive));
            }
            else if (wasLive && !string.IsNullOrWhiteSpace(oldText))
            {
                activeUnchanged.Add((slot, oldText));
                if (slotStates is not null) slotStates[slot.Action] = HotkeySlotState.Active();
            }
            else
            {
                inactiveUnchanged.Add(slot);
                if (slotStates is not null)
                {
                    if (string.IsNullOrWhiteSpace(oldText))
                    {
                        slotStates[slot.Action] = HotkeySlotState.Disabled();
                    }
                    else if (!slotStates.TryGetValue(slot.Action, out var existing) || !existing.IsError)
                    {
                        slotStates[slot.Action] = HotkeyService.TryParse(oldText, out _, out _, out string? parseError)
                            ? HotkeySlotState.Conflict($"Não consegui registrar {oldText} (já em uso por outro programa).")
                            : HotkeySlotState.Invalid(parseError!);
                    }
                }
            }
        }

        // Valida colisões até estabilizar: se um atalho rejeitado mantém o anterior ativo, outro atualizado que tente tomá-lo também colide.
        bool changed;
        do
        {
            changed = false;
            List<PendingHotkeyUpdate> validated = [];

            foreach (var entry in pending)
            {
                HotkeySlot? collision = null;
                if (!string.IsNullOrWhiteSpace(entry.NewText))
                {
                    foreach (var (otherSlot, otherBinding) in activeUnchanged)
                    {
                        if (HotkeyService.SameBinding(entry.NewText, otherBinding))
                        {
                            collision = otherSlot;
                            break;
                        }
                    }

                    if (collision is null)
                    {
                        foreach (var other in validated)
                        {
                            if (!string.IsNullOrWhiteSpace(other.NewText)
                                && HotkeyService.SameBinding(entry.NewText, other.NewText))
                            {
                                collision = other.Slot;
                                break;
                            }
                        }
                    }
                }

                if (collision is { } collidedSlot)
                {
                    if (entry.WasLive && !string.IsNullOrWhiteSpace(entry.OldText))
                    {
                        resolved = entry.Slot.Set(resolved, entry.OldText);
                        activeUnchanged.Add((entry.Slot, entry.OldText));
                        if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Active();
                        errors.Add($"O atalho {entry.NewText} já está em uso em \"{collidedSlot.Label}\". Ficou o atalho anterior.");
                    }
                    else
                    {
                        resolved = entry.Slot.Set(resolved, "");
                        if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Disabled();
                        errors.Add($"O atalho {entry.NewText} já está em uso em \"{collidedSlot.Label}\". O atalho ficou desativado.");
                    }
                    changed = true;
                    continue;
                }

                validated.Add(entry);
            }

            pending = validated;
        }
        while (changed);

        // Fase 1: libera todos os atalhos atualizados antes de registrar os novos (permite troca entre dois slots sem autoconflito).
        foreach (var entry in pending)
        {
            if (entry.WasLive || string.IsNullOrWhiteSpace(entry.NewText))
                register(entry.Slot.Action, "");
        }

        // Fase 2: registra os novos atalhos e verifica o resultado do rollback em caso de falha.
        List<string> registeredInPass = [];
        foreach (var entry in pending)
        {
            if (string.IsNullOrWhiteSpace(entry.NewText))
            {
                if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Disabled();
                continue;
            }

            if (register(entry.Slot.Action, entry.NewText))
            {
                registeredInPass.Add(entry.NewText);
                if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Active();
                foreach (var staleSlot in inactiveUnchanged)
                {
                    if (HotkeyService.SameBinding(staleSlot.Get(resolved), entry.NewText))
                    {
                        resolved = staleSlot.Set(resolved, "");
                        if (slotStates is not null) slotStates[staleSlot.Action] = HotkeySlotState.Disabled();
                    }
                }
                continue;
            }

            if (entry.WasLive && !string.IsNullOrWhiteSpace(entry.OldText))
            {
                bool oldTakenByOther = registeredInPass.Any(b => HotkeyService.SameBinding(b, entry.OldText));
                bool rolledBack = !oldTakenByOther && register(entry.Slot.Action, entry.OldText);
                if (rolledBack)
                {
                    resolved = entry.Slot.Set(resolved, entry.OldText);
                    registeredInPass.Add(entry.OldText);
                    if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Active();
                    errors.Add($"Não consegui registrar {entry.NewText} (já em uso por outro programa). Ficou o atalho anterior.");
                }
                else
                {
                    resolved = entry.Slot.Set(resolved, "");
                    if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Disabled();
                    errors.Add($"Não consegui registrar {entry.NewText} nem restaurar o atalho anterior ({entry.OldText}). O atalho ficou desativado.");
                }
            }
            else
            {
                resolved = entry.Slot.Set(resolved, "");
                if (slotStates is not null) slotStates[entry.Slot.Action] = HotkeySlotState.Disabled();
                errors.Add($"Não consegui registrar {entry.NewText} (já em uso por outro programa). O atalho ficou desativado.");
            }
        }

        return (resolved, errors.Count == 0 ? null : string.Join(" ", errors));
    }

    /// <summary>Janela invisível que recebe WM_HOTKEY dos atalhos globais registrados.</summary>
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private readonly IReadOnlyDictionary<HotkeyAction, Action> _handlers;
        private readonly Func<IntPtr, int, string?, bool> _osRegister;
        private readonly Action<IntPtr, int> _osUnregister;
        private readonly Dictionary<HotkeyAction, string> _registered = [];
        private bool _captureSuspended;

        public HotkeyWindow(
            IReadOnlyDictionary<HotkeyAction, Action> handlers,
            Func<IntPtr, int, string?, bool>? osRegister = null,
            Action<IntPtr, int>? osUnregister = null)
        {
            _handlers = handlers;
            _osRegister = osRegister ?? HotkeyService.Register;
            _osUnregister = osUnregister ?? HotkeyService.Unregister;
            CreateHandle(new CreateParams());
        }

        /// <summary>Indica se o atalho da ação está registrado no sistema.</summary>
        public bool IsRegistered(HotkeyAction action) => _registered.ContainsKey(action);

        /// <summary>Suspende ou retoma os atalhos globais no sistema operacional durante a captura em Configurações. Retorna os atalhos que falharam ao retomar.</summary>
        public IReadOnlyList<(HotkeyAction Action, string Text)> SetCaptureSuspended(bool suspended)
        {
            if (_captureSuspended == suspended) return [];
            _captureSuspended = suspended;
            if (suspended)
            {
                foreach (var action in _registered.Keys)
                    _osUnregister(Handle, (int)action);
                return [];
            }

            List<(HotkeyAction Action, string Text)> failed = [];
            foreach (var (action, text) in _registered.ToArray())
            {
                if (!_osRegister(Handle, (int)action, text))
                {
                    _registered.Remove(action);
                    failed.Add((action, text));
                }
            }
            return failed;
        }

        /// <summary>Troca o atalho de uma ação (solta o anterior). Vazio só solta e conta como sucesso.</summary>
        public bool Register(HotkeyAction action, string? text)
        {
            if (_registered.Remove(action) && !_captureSuspended)
                _osUnregister(Handle, (int)action);
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (!_osRegister(Handle, (int)action, text)) return false;
            _registered[action] = text;
            if (_captureSuspended)
                _osUnregister(Handle, (int)action);
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (!_captureSuspended && m.Msg == WM_HOTKEY && _handlers.TryGetValue((HotkeyAction)(int)m.WParam, out var onPressed))
                onPressed();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (!_captureSuspended)
            {
                foreach (var action in _registered.Keys)
                    _osUnregister(Handle, (int)action);
            }
            _registered.Clear();
            DestroyHandle();
        }
    }
}

/// <summary>
/// Agrupa rajadas de <see cref="SystemEvents.DisplaySettingsChanged"/> numa única sincronização após um pequeno intervalo,
/// respeitando o estado de atividade/encerramento e descartando o timer com segurança ao sair.
/// </summary>
internal sealed class DisplaySyncDebouncer : IDisposable
{
    internal const int DefaultDelayMs = 250;

    private readonly System.Windows.Forms.Timer _timer;
    private readonly Action _onElapsed;
    private readonly Func<bool> _canRun;
    private bool _disposed;

    public DisplaySyncDebouncer(Action onElapsed, Func<bool> canRun, int delayMs = DefaultDelayMs)
    {
        _onElapsed = onElapsed;
        _canRun = canRun;
        _timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, delayMs) };
        _timer.Tick += OnTick;
    }

    public bool IsPending => !_disposed && _timer.Enabled;

    public void Schedule()
    {
        if (_disposed || !_canRun()) return;
        _timer.Stop();
        _timer.Start();
    }

    public void Cancel()
    {
        if (_disposed) return;
        _timer.Stop();
    }

    internal void FlushForTest() => OnTick(this, EventArgs.Empty);

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _timer.Stop();
        if (!_canRun()) return;
        _onElapsed();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Tick -= OnTick;
        _timer.Stop();
        _timer.Dispose();
    }
}

/// <summary>
/// Cache em memória do último estado de monitor principal e presença de monitor externo lidos da Win32,
/// invalidado em mudanças de tela, retomada da sessão e trocas bem-sucedidas de taxa de atualização.
/// </summary>
internal sealed class DisplayStateCache
{
    public RefreshRateInfo? Primary { get; private set; }
    public bool? HasExternalDisplay { get; private set; }
    public string? LastTopologyKey { get; private set; }

    public void Invalidate()
    {
        Primary = null;
        HasExternalDisplay = null;
    }

    public void ObserveTopology(string? topologyKey)
    {
        if (topologyKey is not null)
            LastTopologyKey = topologyKey;
    }

    public RefreshRateInfo? GetOrQueryPrimary(Func<RefreshRateInfo?> queryPrimary, bool forceRefresh = false)
    {
        if (!forceRefresh && Primary is { } cached)
            return cached;

        var info = queryPrimary();
        Primary = info;
        if (info is { TopologyKey: { } key })
            LastTopologyKey = key;
        return info;
    }

    public bool? GetOrQueryExternalDisplay(Func<bool> hasExternalDisplay, bool required, bool forceRefresh = false)
    {
        if (!forceRefresh && HasExternalDisplay is { } cached)
            return cached;
        if (!required)
            return null;

        bool value = hasExternalDisplay();
        HasExternalDisplay = value;
        return value;
    }
}

/// <summary>
/// Fila sequencial de operações WMI de brilho com contadores separados para escrita e status da interface:
/// consultas de leitura nunca cancelam escritas pendentes, enquanto escritas em rajada se coalescem,
/// atualizações antigas de status são descartadas e falhas transitórias permitem rollback do cache.
/// </summary>
internal sealed class BrightnessWorkQueue
{
    private readonly object _brightnessWorkLock = new();
    private readonly Func<int, BrightnessChangeResult> _setBrightness;
    private readonly Func<BrightnessInfo?> _queryBrightness;
    private readonly Action<BrightnessInfo?> _showStatus;
    private readonly Func<bool> _isExiting;
    private readonly Action<Action> _postToUi;
    private readonly Func<bool> _canUpdateUi;
    private readonly Func<bool> _isSettingsVisibleBackground;
    private readonly Func<bool> _isSettingsVisibleUi;
    private readonly Action _resetAutoBrightness;
    private readonly Action<string>? _onError;
    private Task _brightnessWorkTask = Task.CompletedTask;
    private long _brightnessWriteGeneration;
    private long _brightnessStatusGeneration;

    public BrightnessWorkQueue(
        Func<int, BrightnessChangeResult> setBrightness,
        Func<BrightnessInfo?> queryBrightness,
        Action<BrightnessInfo?> showStatus,
        Func<bool> isExiting,
        Action<Action>? postToUi = null,
        Func<bool>? canUpdateUi = null,
        Action<string>? onError = null,
        Func<bool>? isSettingsVisibleBackground = null,
        Func<bool>? isSettingsVisibleUi = null,
        Action? resetAutoBrightness = null)
    {
        _setBrightness = setBrightness;
        _queryBrightness = queryBrightness;
        _showStatus = showStatus;
        _isExiting = isExiting;
        _postToUi = postToUi ?? (static action => action());
        _canUpdateUi = canUpdateUi ?? (() => !_isExiting());
        _onError = onError;
        _isSettingsVisibleBackground = isSettingsVisibleBackground ?? (static () => true);
        _isSettingsVisibleUi = isSettingsVisibleUi ?? _canUpdateUi;
        _resetAutoBrightness = resetAutoBrightness ?? (static () => { });
    }

    public Task CurrentTask
    {
        get
        {
            lock (_brightnessWorkLock)
                return _brightnessWorkTask;
        }
    }

    public Task EnqueueWrite(int targetPercent)
    {
        lock (_brightnessWorkLock)
        {
            (long writeGeneration, long statusGeneration) = TrayApp.NextBrightnessWriteGenerations(
                ref _brightnessWriteGeneration,
                ref _brightnessStatusGeneration);
            _brightnessWorkTask = _brightnessWorkTask.ContinueWith(
                _ => TrayApp.ExecuteBrightnessWriteCore(
                    targetPercent,
                    writeGeneration,
                    statusGeneration,
                    isExiting: _isExiting,
                    readWriteGeneration: () => Volatile.Read(ref _brightnessWriteGeneration),
                    readStatusGeneration: () => Volatile.Read(ref _brightnessStatusGeneration),
                    isSettingsVisibleBackground: _isSettingsVisibleBackground,
                    isSettingsVisibleUi: () => _canUpdateUi() && _isSettingsVisibleUi(),
                    setBrightness: _setBrightness,
                    postToUi: _postToUi,
                    resetAutoBrightness: _resetAutoBrightness,
                    showBrightnessStatus: _showStatus,
                    onError: _onError),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            return _brightnessWorkTask;
        }
    }

    public Task RefreshStatusAsync()
    {
        lock (_brightnessWorkLock)
        {
            long statusGeneration = TrayApp.NextBrightnessStatusGeneration(ref _brightnessStatusGeneration);
            _brightnessWorkTask = _brightnessWorkTask.ContinueWith(
                _ => TrayApp.ExecuteBrightnessStatusRefreshCore(
                    statusGeneration,
                    isExiting: _isExiting,
                    readStatusGeneration: () => Volatile.Read(ref _brightnessStatusGeneration),
                    isSettingsVisibleBackground: _isSettingsVisibleBackground,
                    isSettingsVisibleUi: () => _canUpdateUi() && _isSettingsVisibleUi(),
                    queryBrightness: _queryBrightness,
                    postToUi: _postToUi,
                    showBrightnessStatus: _showStatus),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            return _brightnessWorkTask;
        }
    }
}
