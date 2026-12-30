using System.Drawing.Drawing2D;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Abas do painel completo, na ordem em que aparecem.</summary>
internal enum PanelTab { Monitor, Modes, Tools, Settings }

/// <summary>Estado da leitura do histórico de 24 h na aba Monitor.</summary>
internal enum DayViewState { Idle, Loading, Loaded, PartialError, Error }

/// <summary>Estado de exibição de um cartão de métrica.</summary>
internal enum CardDayState { Live, Loading, Loaded, Error }

/// <summary>Severidade visual do banner inline da aba Monitor.</summary>
internal enum MonitorBannerKind { None, Info, Warning, Error }

/// <summary>Estado computado do banner inline da aba Monitor.</summary>
internal sealed record MonitorBannerState(
    MonitorBannerKind Kind,
    string Message,
    bool ShowRetry = false,
    bool ShowOpenFolder = false,
    bool ShowOpenSettings = false)
{
    public static readonly MonitorBannerState Hidden = new(MonitorBannerKind.None, "");
    public bool Visible => Kind != MonitorBannerKind.None;
}

/// <summary>Estado imutável de um erro em tempo de execução exibido no banner persistente do painel.</summary>
internal sealed record RuntimeErrorState(
    string Summary,
    string Guidance,
    string TechnicalDetails = "",
    Action? RetryAction = null,
    PanelTab? TargetTab = null,
    bool IsUnread = true)
{
    public static readonly RuntimeErrorState Hidden = new("", "", "", null, null, IsUnread: false);
    public bool Visible => !string.IsNullOrWhiteSpace(Summary);
    public bool HasGuidance => !string.IsNullOrWhiteSpace(Guidance);
    public bool HasRetry => RetryAction is not null;
    public bool HasTargetTab => TargetTab is not null;
    public bool HasDetails => !string.IsNullOrWhiteSpace(TechnicalDetails);

    public RuntimeErrorState MarkRead() => Visible && IsUnread ? this with { IsUnread = false } : this;
    public RuntimeErrorState Dismiss() => Visible ? Hidden : this;

    public string FormatClipboardDetails() =>
        HasDetails
            ? $"{Summary}\r\n{Guidance}\r\n\r\nDetalhes técnicos:\r\n{TechnicalDetails}"
            : $"{Summary}\r\n{Guidance}";
}

/// <summary>
/// Painel completo em abas (12.1), no jeito do OpenUsage: faixa de botões de segmento no topo, uma página por vez e rodapé com o status.
/// Monitor e Modos são montados aqui; Ferramentas e Configurações chegam prontas do TrayApp.
/// </summary>
internal sealed class MainForm : Form
{
    private const int HistoryLength = 60; // um ponto por segundo: o último minuto
    private const int LimitLabelLogicalWidth = 48;
    private const int LimitLabelLogicalHeight = 23;
    private const int CustomSelectLogicalMinWidth = 130;
    private const int CustomSelectLogicalMaxWidth = 220;
    private const int CustomSelectLogicalHeight = 34;
    private const int CustomEditLogicalWidth = 72;
    private const int CustomDeleteLogicalWidth = 76;
    private const int CustomActionLogicalHeight = 30;

    internal readonly record struct CustomProfileRow(PowerMode Mode, Button SelectButton, Label DescriptionLabel, Button EditButton, Button DeleteButton);

    internal readonly record struct BatteryReading(bool HasBattery, double Percent, bool Plugged, bool Charging, int SecondsLeft)
    {
        public static BatteryReading FromSystem()
        {
            var power = SystemInformation.PowerStatus;
            bool hasBattery = !power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);
            return new BatteryReading(
                hasBattery,
                hasBattery ? Math.Round(power.BatteryLifePercent * 100) : double.NaN,
                power.PowerLineStatus == PowerLineStatus.Online,
                power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging),
                power.BatteryLifeRemaining);
        }

        public BatteryTelemetry ToTelemetry() => new(HasBattery, Percent, Plugged, Charging, SecondsLeft);
    }

    private static readonly Color Bg = Theme.Bg, CardBg = Theme.Raised, Fg = Theme.Fg, Dim = Theme.Muted;
    private static readonly uint[] TurboOrder = [0, 3, 1, 2, 4];
    private static readonly string[] TabNames = ["Monitor", "Modos", "Ferramentas", "Configurações"]; // na ordem de PanelTab

    private readonly Action<PowerMode> _applyMode;
    private readonly Func<string, uint, uint, string?, string?>? _saveCustomProfile;
    private readonly Action<string>? _deleteCustomProfile;
    private readonly Func<string, CustomProfileAutoImpact>? _getCustomProfileAutoImpact;
    private readonly Func<string, bool> _confirm;
    private readonly Card _temp = new("Temperatura", PillMetric.Temp, Theme.TempOk, 30, 100), _cpu = new("Processador", PillMetric.Cpu, Theme.Cpu), _gpu = new("GPU", PillMetric.Gpu, Theme.Gpu),
        _ram = new("Memória RAM", PillMetric.Ram, Theme.Ram), _disk = new("Disco (SSD)", PillMetric.Disk, Theme.Disk), _bat = new("Bateria", PillMetric.Battery, Theme.Fg),
        _net = new("Rede", PillMetric.Network, Theme.Network, autoScaleRate: true, wide: true);
    private const int NetworkRowHeight = 122;
    private MetricThresholds _thresholds = MetricThresholds.Default;
    private readonly Dictionary<PowerMode, Button> _profileButtons = [];
    private readonly Dictionary<PowerMode, Button> _customProfileButtons = [];
    private readonly List<Label> _customDescriptions = [];
    private readonly List<CustomProfileRow> _customRows = [];
    private int? _scaledDpi;
    private readonly Label _customHeader;
    private readonly TableLayoutPanel _customTable;
    private readonly ComboBox _turbo;
    private readonly TrackBar _limit;
    private readonly Label _limitLabel;
    private readonly Button _apply;
    private readonly TextBox _profileName;
    private readonly Button _saveProfile;
    private readonly Button _cancelEditProfile;
    private readonly Label _customProfileStatus;
    private readonly Label _current, _status;
    private readonly Label _autoBadge, _backgroundBadge, _clamshellBadge;
    private readonly Button _resumeAutoButton;
    private readonly Button _backgroundButton, _displayOffButton;
    private readonly ContextMenuStrip _backgroundMenu;
    private readonly BackgroundMenuItems _backgroundMenuItems;
    private readonly BackgroundUiSync _backgroundSync;
    private readonly FlowLayoutPanel _modesStatusFlow, _modesActionsFlow;
    private string? _editingCustomProfileName;
    private int _preEditTurboIndex = -1;
    private int _preEditLimitValue = 100;
    private string? _editingBannerText;
    private bool _customProfileStatusIsTransient;
    private PowerMode? _lastShownMode;
    private readonly Button[] _tabButtons = new Button[TabNames.Length];
    private readonly Control[] _pages;
    private readonly Icon? _icon;
    private readonly Font _baseFont;
    private readonly Theme.DpiFontSet _fonts = new();
    private Font _bold;
    private readonly Action<bool> _updateModesWrap;
    private readonly ToolTip _tip = new();
    private readonly Button _live, _day;
    private readonly Func<DateTime, HistoryReadResult> _readHistory;
    private readonly Func<BatteryReading> _readBattery;
    private readonly IncrementalHistoryReader? _incrementalReader;
    private readonly Action _openHistoryFolder;
    private readonly BannerPanel _monitorBanner;
    private readonly Label _bannerText;
    private readonly Button _bannerRetryButton, _bannerFolderButton, _bannerSettingsButton;
    private MonitorBannerState _bannerState = MonitorBannerState.Hidden;
    private readonly BannerPanel _runtimeErrorBanner;
    private readonly Label _runtimeErrorSummary, _runtimeErrorGuidance, _runtimeErrorDetails;
    private readonly Button _runtimeErrorRetryButton, _runtimeErrorSettingsButton, _runtimeErrorToggleDetailsButton, _runtimeErrorCopyButton, _runtimeErrorDismissButton;
    private readonly System.Windows.Forms.Timer _copyFeedbackTimer;
    private RuntimeErrorState _runtimeErrorState = RuntimeErrorState.Hidden;
    private bool _runtimeErrorDetailsExpanded;
    private readonly Action _updateRuntimeErrorWrap;
    private long _dayLoadId;
    private DateTime _dayLoaded;
    private string? _dayReadError;
    private string? _folderError;
    private bool _historyEnabled = true;
    private HistoryWriteStatus _historyWriteStatus = HistoryWriteStatus.Healthy;
    private Snapshot? _latest;
    private BatteryTelemetry? _latestBattery;
    private DateTime _latestAt;
    private string? _sensorError;
    private string? _lastStatusToolTip;
    private bool _dirty;
    private bool _lastBatteryAvailable;
    private FormWindowState _lastWindowState = FormWindowState.Normal;
    private bool _wasMonitorVisible;
    private bool _wasSettingsVisible;

    public PanelTab Tab { get; private set; }

    internal bool IsMonitorVisible => Visible && WindowState != FormWindowState.Minimized && Tab == PanelTab.Monitor;

    internal bool IsSettingsVisible => Visible && WindowState != FormWindowState.Minimized && Tab == PanelTab.Settings;

    /// <summary>Disparado quando <see cref="IsMonitorVisible"/> muda (troca de aba, exibir/ocultar ou minimizar/restaurar).</summary>
    internal event Action? MonitorVisibilityChanged;

    /// <summary>Disparado quando <see cref="IsSettingsVisible"/> muda (troca de aba, exibir/ocultar ou minimizar/restaurar).</summary>
    internal event Action? SettingsVisibilityChanged;

    internal int MinCardHistoryCount => Math.Min(Math.Min(_temp.HistoryCount, _cpu.HistoryCount),
        Math.Min(Math.Min(_gpu.HistoryCount, _ram.HistoryCount),
            _lastBatteryAvailable ? Math.Min(_disk.HistoryCount, _bat.HistoryCount) : _disk.HistoryCount));
    internal int DiskHistoryCount => _disk.HistoryCount;
    internal int TempHistoryCount => _temp.HistoryCount;
    internal int RamHistoryCount => _ram.HistoryCount;
    internal int BatteryHistoryCount => _bat.HistoryCount;
    internal int NetworkHistoryCount => _net.HistoryCount;
    internal string TempValueText => _temp.ValueText;
    internal string TempDetailText => _temp.DetailText;
    internal string TempStatsText => _temp.StatsText;
    internal string CpuValueText => _cpu.ValueText;
    internal string RamValueText => _ram.ValueText;
    internal string RamDetailText => _ram.DetailText;
    internal string DiskValueText => _disk.ValueText;
    internal string DiskDetailText => _disk.DetailText;
    internal string GpuDetailText => _gpu.DetailText;
    internal string BatteryValueText => _bat.ValueText;
    internal string BatteryDetailText => _bat.DetailText;
    internal string NetworkValueText => _net.ValueText;
    internal string NetworkDetailText => _net.DetailText;
    internal string NetworkStatsText => _net.StatsText;
    internal double NetworkYAxisMax => _net.EffectiveMax;
    internal string TempLiveEmptyText => _temp.LiveEmptyDisplayText;
    internal string BatteryLiveEmptyText => _bat.LiveEmptyDisplayText;
    internal string StatusText => _status.Text;
    internal Color StatusColor => _status.ForeColor;
    internal string? StatusToolTip => _tip.GetToolTip(_status);
    internal int StatusToolTipUpdateCount { get; private set; }
    internal int BackgroundToolTipUpdateCount => _backgroundSync.ToolTipUpdateCount;
    internal int BackgroundMenuBuildCount => _backgroundMenuItems.MenuBuildCount;
    internal Size LimitLabelSize => _limitLabel.Size;
    internal Font LimitLabelFont => _limitLabel.Font;
    internal string CurrentPowerText => _current.Text;
    internal Color CurrentPowerColor => _current.ForeColor;
    internal bool AutoModeBadgeVisible => _autoBadge.Visible;
    internal string AutoModeBadgeText => _autoBadge.Text;
    internal Label AutoModeBadge => _autoBadge;
    internal Button ResumeAutoButton => _resumeAutoButton;
    internal bool ResumeAutoVisible => _resumeAutoButton.Visible;
    internal bool BackgroundBadgeVisible => _backgroundBadge.Visible;
    internal string BackgroundBadgeText => _backgroundBadge.Text;
    internal bool ClamshellBadgeVisible => _clamshellBadge.Visible;
    internal string ClamshellBadgeText => _clamshellBadge.Text;
    internal Label ClamshellBadge => _clamshellBadge;
    internal Button BackgroundButton => _backgroundButton;
    internal Button DisplayOffButton => _displayOffButton;
    internal IReadOnlyDictionary<PowerMode, Button> ProfileButtons => _profileButtons;
    internal ContextMenuStrip BackgroundMenu => _backgroundMenu;
    internal FlowLayoutPanel ModesStatusFlow => _modesStatusFlow;
    internal FlowLayoutPanel ModesActionsFlow => _modesActionsFlow;
    internal string? GetToolTip(Control control) => _tip.GetToolTip(control);
    internal Button ApplyButton => _apply;
    internal ComboBox TurboCombo => _turbo;
    internal TrackBar LimitTrackBar => _limit;
    internal TextBox CustomProfileNameBox => _profileName;
    internal Button SaveProfileButton => _saveProfile;
    internal Button CancelEditProfileButton => _cancelEditProfile;
    internal string CustomProfileStatusText => _customProfileStatus.Text;
    internal bool CustomProfileStatusVisible => _customProfileStatus.Visible;
    internal IReadOnlyDictionary<PowerMode, Button> CustomProfileButtons => _customProfileButtons;
    internal IReadOnlyList<CustomProfileRow> CustomProfileRows => _customRows;
    internal TableLayoutPanel CustomProfilesTable => _customTable;
    private int EffectiveDpi => Math.Max(96, _scaledDpi ?? DeviceDpi);
    internal int TotalGraphSummaryFormats => _temp.SummaryFormatCount + _cpu.SummaryFormatCount +
        _gpu.SummaryFormatCount + _ram.SummaryFormatCount + _disk.SummaryFormatCount + _bat.SummaryFormatCount + _net.SummaryFormatCount;
    internal int TotalGraphInvalidations => _temp.GraphInvalidationCount + _cpu.GraphInvalidationCount +
        _gpu.GraphInvalidationCount + _ram.GraphInvalidationCount + _disk.GraphInvalidationCount + _bat.GraphInvalidationCount + _net.GraphInvalidationCount;
    internal int PowerStatusReadCount { get; private set; }
    internal Control TempCard => _temp;
    internal Control TempGraph => _temp.GraphControl;
    internal TableLayoutPanel TempHeaderPanel => _temp.HeaderPanel;
    internal Label TempTitleLabel => _temp.TitleLabel;
    internal HoverSample? TempHoverSample => _temp.CurrentHover;
    internal Control CpuCard => _cpu;
    internal Control CpuGraph => _cpu.GraphControl;
    internal Control DiskGraph => _disk.GraphControl;
    internal Control BatteryGraph => _bat.GraphControl;
    internal Control NetworkCard => _net;
    internal Control NetworkGraph => _net.GraphControl;
    internal Control[] AllGraphs => [_temp.GraphControl, _cpu.GraphControl, _gpu.GraphControl, _ram.GraphControl, _disk.GraphControl, _bat.GraphControl, _net.GraphControl];
    internal (TableLayoutPanel Header, Label Title, string FullTitle)[] AllCardHeaders =>
        [(_temp.HeaderPanel, _temp.TitleLabel, _temp.Title), (_cpu.HeaderPanel, _cpu.TitleLabel, _cpu.Title),
         (_gpu.HeaderPanel, _gpu.TitleLabel, _gpu.Title), (_ram.HeaderPanel, _ram.TitleLabel, _ram.Title),
         (_disk.HeaderPanel, _disk.TitleLabel, _disk.Title), (_bat.HeaderPanel, _bat.TitleLabel, _bat.Title),
         (_net.HeaderPanel, _net.TitleLabel, _net.Title)];
    internal bool HandleTempGraphKey(Keys key) => _temp.HandleGraphKey(key);
    internal void SimulateTempGraphHover(float x, float y) => _temp.SimulateMouseHover(x, y);
    internal void SimulateTempGraphMouseLeave() => _temp.SimulateMouseLeave();
    internal DayViewState DayState { get; private set; } = DayViewState.Idle;
    internal bool BannerVisible => _monitorBanner.Visible;
    internal MonitorBannerKind BannerKind => _bannerState.Kind;
    internal string BannerText => _bannerText.Text;
    internal bool BannerRetryVisible => _bannerRetryButton.Visible;
    internal bool BannerFolderVisible => _bannerFolderButton.Visible;
    internal bool BannerSettingsVisible => _bannerSettingsButton.Visible;
    internal event Action? RuntimeErrorDismissed;
    internal event Action? RuntimeErrorRetried;
    internal RuntimeErrorState RuntimeError => _runtimeErrorState;
    internal bool RuntimeErrorBannerVisible => _runtimeErrorBanner.Visible;
    internal string RuntimeErrorSummaryText => _runtimeErrorSummary.Text;
    internal string RuntimeErrorGuidanceText => _runtimeErrorGuidance.Text;
    internal string RuntimeErrorDetailsText => _runtimeErrorDetails.Text;
    internal bool RuntimeErrorDetailsVisible => _runtimeErrorDetails.Visible;
    internal Button RuntimeErrorRetryButton => _runtimeErrorRetryButton;
    internal Button RuntimeErrorSettingsButton => _runtimeErrorSettingsButton;
    internal Button RuntimeErrorToggleDetailsButton => _runtimeErrorToggleDetailsButton;
    internal Button RuntimeErrorCopyButton => _runtimeErrorCopyButton;
    internal Button RuntimeErrorDismissButton => _runtimeErrorDismissButton;
    internal string? TempChartMessage => _temp.DayOverlayText;
    internal string? CpuChartMessage => _cpu.DayOverlayText;
    internal string? GpuChartMessage => _gpu.DayOverlayText;
    internal string? RamChartMessage => _ram.DayOverlayText;
    internal bool DiskLiveBadgeVisible => _disk.LiveBadgeVisible;
    internal bool BatteryLiveBadgeVisible => _bat.LiveBadgeVisible;
    internal bool NetworkLiveBadgeVisible => _net.LiveBadgeVisible;
    internal string DiskLiveBadgeText => _disk.LiveBadgeText;
    internal string BatteryLiveBadgeText => _bat.LiveBadgeText;
    internal string NetworkLiveBadgeText => _net.LiveBadgeText;
    internal (string Title, Color Color) TempCardMeta => (_temp.Title, _temp.CardColor);
    internal (string Title, Color Color) CpuCardMeta => (_cpu.Title, _cpu.CardColor);
    internal (string Title, Color Color) GpuCardMeta => (_gpu.Title, _gpu.CardColor);
    internal (string Title, Color Color) RamCardMeta => (_ram.Title, _ram.CardColor);
    internal (string Title, Color Color) DiskCardMeta => (_disk.Title, _disk.CardColor);
    internal (string Title, Color Color) BatteryCardMeta => (_bat.Title, _bat.CardColor);
    internal (string Title, Color Color) NetworkCardMeta => (_net.Title, _net.CardColor);
    internal Font ActiveTabFont => _tabButtons[(int)Tab].Font;
    internal Font ModesHeaderFont => _fonts.Get(Theme.FontRole.Header);
    internal (Font Value, Font Title, Font Day)[] AllCardFonts =>
        [(_temp.ValueFont, _temp.TitleFont, _temp.DayFont), (_cpu.ValueFont, _cpu.TitleFont, _cpu.DayFont),
         (_gpu.ValueFont, _gpu.TitleFont, _gpu.DayFont), (_ram.ValueFont, _ram.TitleFont, _ram.DayFont),
         (_disk.ValueFont, _disk.TitleFont, _disk.DayFont), (_bat.ValueFont, _bat.TitleFont, _bat.DayFont),
         (_net.ValueFont, _net.TitleFont, _net.DayFont)];

    /// <summary>Os gráficos mostram as últimas 24 h do histórico em vez do último minuto.</summary>
    internal bool DayMode { get; private set; }

    internal void SetDayMode(bool on)
    {
        DayMode = on;
        Theme.Highlight(_live, !on);
        Theme.Highlight(_day, on);
        _disk.SetLiveBadge(on);
        _bat.SetLiveBadge(on);
        _net.SetLiveBadge(on);
        if (on)
        {
            LoadDay(showLoading: true);
        }
        else
        {
            _dayLoadId++;
            DayState = DayViewState.Idle;
            _dayReadError = null;
            foreach (var c in new[] { _temp, _cpu, _gpu, _ram }) c.ShowLive();
            UpdateMonitorBanner();
        }
    }

    /// <summary>Refaz a leitura assíncrona de 24 h quando o modo 24 h está ativo.</summary>
    internal void RetryDayLoad()
    {
        if (!DayMode) return;
        LoadDay(showLoading: true);
    }

    /// <summary>Última leitura assíncrona do histórico de 24 h (exposta para testes aguardarem o término).</summary>
    internal Task LastDayLoadTask { get; private set; } = Task.CompletedTask;

    /// <summary>Lê os CSVs fora da thread da interface e entrega o resultado com identificador monotônico.</summary>
    private void LoadDay(bool showLoading)
    {
        var now = DateTime.Now;
        _dayLoaded = now;
        long loadId = ++_dayLoadId;
        if (showLoading)
        {
            DayState = DayViewState.Loading;
            _dayReadError = null;
            foreach (var c in new[] { _temp, _cpu, _gpu, _ram }) c.ShowDayLoading();
            UpdateMonitorBanner();
        }

        LastDayLoadTask = Task.Run(() => _readHistory(now)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                var ex = t.Exception?.GetBaseException();
                string message = FormatActionError("Não foi possível ler o histórico de 24 h", ex);
                this.Post(() => ApplyDayFailure(loadId, message));
                return;
            }
            if (t.IsCanceled) return;
            var result = t.Result;
            this.Post(() => ApplyDayResult(loadId, result, now));
        });
    }

    /// <summary>Entrega a série de cada cartão que tem histórico (disco e bateria continuam ao vivo).</summary>
    internal void ApplyDay(IReadOnlyList<HistoryPoint> points, DateTime now)
    {
        if (IsDisposed || !DayMode) return;
        ApplyDayResult(++_dayLoadId, new HistoryReadResult(points, []), now);
    }

    /// <summary>Entrega um resultado estruturado de leitura de 24 h (com eventuais erros por arquivo).</summary>
    internal void ApplyDay(HistoryReadResult result, DateTime now)
    {
        if (IsDisposed || !DayMode) return;
        ApplyDayResult(++_dayLoadId, result, now);
    }

    private void ApplyDayResult(long loadId, HistoryReadResult result, DateTime now)
    {
        if (IsDisposed || !DayMode || loadId != _dayLoadId) return; // descartado, voltou ao vivo ou leitura obsoleta

        if (result.HasErrors && !result.HasPoints)
        {
            DayState = DayViewState.Error;
            _dayReadError = FormatReadErrors(result.Errors);
            foreach (var c in new[] { _temp, _cpu, _gpu, _ram }) c.ShowDayError();
            UpdateMonitorBanner();
            return;
        }

        DayState = result.HasErrors ? DayViewState.PartialError : DayViewState.Loaded;
        _dayReadError = result.HasErrors ? FormatReadErrors(result.Errors) : null;

        _temp.ShowDay(result.Points, HistoryMetric.Temp, now);
        _cpu.ShowDay(result.Points, HistoryMetric.Cpu, now);
        _gpu.ShowDay(result.Points, HistoryMetric.Gpu, now);
        _ram.ShowDay(result.Points, HistoryMetric.Ram, now);
        UpdateMonitorBanner();
    }

    private void ApplyDayFailure(long loadId, string errorMessage)
    {
        if (IsDisposed || !DayMode || loadId != _dayLoadId) return;
        DayState = DayViewState.Error;
        _dayReadError = errorMessage;
        foreach (var c in new[] { _temp, _cpu, _gpu, _ram }) c.ShowDayError();
        UpdateMonitorBanner();
    }

    /// <summary>Abre a pasta de histórico capturando falhas de criação de pasta ou abertura do Explorer.</summary>
    internal void OpenHistoryFolder()
    {
        try
        {
            _openHistoryFolder();
            if (_folderError is not null)
            {
                _folderError = null;
                UpdateMonitorBanner();
                UpdateStatusBar();
            }
        }
        catch (Exception ex)
        {
            _folderError = FormatActionError("Não foi possível abrir a pasta do histórico", ex);
            UpdateMonitorBanner();
            UpdateStatusBar();
        }
    }

    private static void OpenDefaultFolder()
    {
        Directory.CreateDirectory(HistoryWriter.DefaultDir);
        System.Diagnostics.Process.Start("explorer.exe", HistoryWriter.DefaultDir);
    }

    /// <param name="openFan">null quando o app Configurações Samsung não está instalado.</param>
    public MainForm(Action<PowerMode> applyMode, Action<uint, uint> applyPower, Action? openFan, Control tools, Control settings,
        Func<DateTime, IReadOnlyList<HistoryPoint>>? readHistory = null, Action? openHistoryFolder = null,
        Func<DateTime, HistoryReadResult>? readHistoryResult = null,
        Func<BatteryReading>? readBattery = null,
        Action<TimeSpan?>? enableBackground = null, Action? disableBackground = null, Action? turnOffDisplay = null,
        Func<string, uint, uint, string?, string?>? saveCustomProfile = null,
        Action<string>? deleteCustomProfile = null,
        Action<TimeSpan>? extendBackground = null,
        Action? customBackground = null,
        Action? toggleKeepScreenOn = null,
        Func<string, CustomProfileAutoImpact>? getCustomProfileAutoImpact = null,
        Func<string, bool>? confirm = null,
        Action? resumeAutoMode = null)
    {
        _applyMode = applyMode;
        _saveCustomProfile = saveCustomProfile;
        _deleteCustomProfile = deleteCustomProfile;
        _getCustomProfileAutoImpact = getCustomProfileAutoImpact;
        _confirm = confirm ?? (text => ConfirmDialog.Show(
            this,
            text,
            title: "ThermoBook",
            confirmText: "Excluir",
            cancelText: "Cancelar",
            tone: ConfirmTone.Warning,
            defaultToCancel: true));
        if (readHistoryResult is not null)
        {
            _readHistory = readHistoryResult;
        }
        else if (readHistory is not null)
        {
            _readHistory = now => new HistoryReadResult(readHistory(now), []);
        }
        else
        {
            _incrementalReader = new IncrementalHistoryReader(HistoryWriter.DefaultDir);
            _readHistory = _incrementalReader.ReadLast24hResult;
        }
        _openHistoryFolder = openHistoryFolder ?? OpenDefaultFolder;
        _readBattery = readBattery ?? BatteryReading.FromSystem;
        SuspendLayout();
        // Tamanhos em pixels de 96 DPI; o WinForms escala para o DPI do monitor (PerMonitorV2 no csproj).
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "ThermoBook";
        _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Icon = _icon;
        _baseFont = Theme.UiFont(9.5f);
        Font = _baseFont;
        BackColor = Bg;
        ForeColor = Fg;
        ClientSize = new Size(1040, 680);
        MinimumSize = new Size(820, 600);
        StartPosition = FormStartPosition.CenterScreen;
        _bold = new Font(_baseFont, FontStyle.Bold);

        var grid = new TableLayoutPanel { Padding = new Padding(6), ColumnCount = 3, RowCount = 3 };
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, NetworkRowHeight)); // baixa e larga: a altura fica para os outros cartões
        grid.Controls.Add(_temp, 0, 0);
        grid.Controls.Add(_cpu, 1, 0);
        grid.Controls.Add(_gpu, 2, 0);
        grid.Controls.Add(_ram, 0, 1);
        grid.Controls.Add(_disk, 1, 1);
        grid.Controls.Add(_bat, 2, 1);
        grid.Controls.Add(_net, 0, 2);
        grid.SetColumnSpan(_net, 3);
        foreach (var card in new[] { _temp, _cpu, _gpu, _ram, _disk, _bat, _net })
            card.AttachToolTip(_tip);

        // Aba Modos: os 6 modos com descrição e, embaixo, os controles avançados da v0.1.
        var modes = new SectionList(() => _fonts.Get(Theme.FontRole.Header));
        Label NextHeader(string text)
        {
            var header = Theme.Header(text, _fonts);
            header.Margin = new Padding(0, 40, 0, 4); // abre o espaço entre dois cartões
            return header;
        }
        modes.Controls.Add(Theme.Header("Modo de energia", _fonts));
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(8, 0, 0, 0) };
        var modeDescriptions = new List<Label>();
        foreach (var p in PowerService.Modes)
        {
            var b = Theme.Button(p.Name, 130);
            b.Height = 34;
            b.Click += (_, _) => applyMode(p);
            b.AccessibleDescription = p.Description;
            _profileButtons[p] = b;
            table.Controls.Add(b);
            var desc = new Label { Text = p.Description, AutoSize = true, ForeColor = Dim, Anchor = AnchorStyles.Left, Margin = new Padding(8, 0, 3, 0) };
            modeDescriptions.Add(desc);
            table.Controls.Add(desc);
        }
        modes.Controls.Add(table);
        _customHeader = NextHeader("Perfis personalizados");
        _customHeader.Visible = false;
        modes.Controls.Add(_customHeader);
        _customTable = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Margin = new Padding(8, 0, 0, 0), Visible = false };
        modes.Controls.Add(_customTable);

        _current = new Label { AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 3, 8, 3) };
        const string autoBadgeTip = "O modo atual está sendo controlado pelas regras do modo automático.";
        _autoBadge = new Label
        {
            AutoSize = true,
            BackColor = Theme.Border,
            ForeColor = Theme.Accent,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(0, 1, 6, 2),
            Text = "Modo automático",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            AccessibleName = "Modo automático",
            AccessibleDescription = autoBadgeTip,
        };
        _tip.SetToolTip(_autoBadge, autoBadgeTip);

        const string resumeAutoTip = "Retoma o controle automático de energia imediatamente.";
        _resumeAutoButton = Theme.Button("Retomar automático");
        _resumeAutoButton.Height = 30;
        _resumeAutoButton.Margin = new Padding(0, 0, 6, 2);
        _resumeAutoButton.Visible = false;
        _resumeAutoButton.AccessibleName = "Retomar modo automático";
        _resumeAutoButton.AccessibleDescription = resumeAutoTip;
        _tip.SetToolTip(_resumeAutoButton, resumeAutoTip);
        _resumeAutoButton.Click += (_, _) => resumeAutoMode?.Invoke();

        const string backgroundBadgeTip = "Tampa fechada e inatividade não suspendem o PC.";
        _backgroundBadge = new Label
        {
            AutoSize = true,
            BackColor = Theme.Border,
            ForeColor = Fg,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(0, 1, 6, 2),
            Text = "Segundo plano ativo",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            AccessibleName = "Segundo plano ativo",
            AccessibleDescription = backgroundBadgeTip,
        };
        _tip.SetToolTip(_backgroundBadge, backgroundBadgeTip);

        const string clamshellBadgeTip = "Monitor externo na tomada: fechar a tampa não suspende o PC.";
        _clamshellBadge = new Label
        {
            AutoSize = true,
            BackColor = Theme.Border,
            ForeColor = Theme.Accent,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(0, 1, 6, 2),
            Text = "Tampa fechada ativa",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            AccessibleName = "Tampa fechada ativa",
            AccessibleDescription = clamshellBadgeTip,
        };
        _tip.SetToolTip(_clamshellBadge, clamshellBadgeTip);

        _modesStatusFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = CardBg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _modesStatusFlow.Controls.AddRange([_current, _autoBadge, _resumeAutoButton, _backgroundBadge, _clamshellBadge]);
        var statusContainer = new Panel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Margin = new Padding(12, 8, 3, 0),
            Padding = Padding.Empty,
        };
        statusContainer.Controls.Add(_modesStatusFlow);
        modes.Controls.Add(statusContainer);

        modes.Controls.Add(NextHeader("Ações diárias"));
        _backgroundMenu = new ContextMenuStrip();
        Theme.StyleMenu(_backgroundMenu);
        _backgroundMenuItems = new BackgroundMenuItems(
            _backgroundMenu.Items,
            duration => enableBackground?.Invoke(duration),
            extendBackground ?? (extra => enableBackground?.Invoke(extra)),
            () => disableBackground?.Invoke(),
            includeOffWhenInactive: false,
            onCustomTimer: customBackground,
            onToggleKeepScreenOn: toggleKeepScreenOn);
        _backgroundMenuItems.Sync(isOn: false, untilUtc: null);

        _backgroundButton = Theme.Button("Modo segundo plano");
        _backgroundButton.Height = 34;
        _backgroundButton.AccessibleName = "Modo segundo plano";
        _backgroundSync = new BackgroundUiSync(
            _backgroundButton,
            _tip,
            BackgroundUiLayoutStyle.SingleLine,
            _backgroundMenuItems,
            _backgroundBadge);
        _backgroundSync.UpdateToolTip();
        _backgroundButton.Click += (_, _) =>
        {
            _backgroundSync.SyncMenu();
            _backgroundMenu.Show(_backgroundButton, new Point(0, _backgroundButton.Height));
        };

        _displayOffButton = Theme.Button("Desligar a tela");
        _displayOffButton.Height = 34;
        _displayOffButton.AccessibleName = "Desligar a tela";
        _displayOffButton.AccessibleDescription = DisplayOffTip;
        _tip.SetToolTip(_displayOffButton, DisplayOffTip);
        _displayOffButton.Click += (_, _) => turnOffDisplay?.Invoke();

        _modesActionsFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = CardBg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _modesActionsFlow.Controls.AddRange([_backgroundButton, _displayOffButton]);
        var actionsContainer = new Panel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Margin = new Padding(8, 0, 0, 0),
            Padding = Padding.Empty,
        };
        actionsContainer.Controls.Add(_modesActionsFlow);
        modes.Controls.Add(actionsContainer);

        modes.Controls.Add(NextHeader("Avançado"));
        var advancedNote = Theme.Note("Turbo e limite da CPU à mão. \"Aplicar\" usa a combinação como \"Personalizado\" (não reaplicada ao abrir); salvar como perfil personalizado reaplica ao abrir o app.");
        modes.Controls.Add(advancedNote);
        _turbo = new DarkCombo
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = CardBg,
            ForeColor = Fg,
            Width = 190,
            Margin = new Padding(4, 8, 14, 0),
            AccessibleName = "Turbo Boost",
        };
        // Tema escuro nativo só nos controles que precisam: o modo escuro global do WinForms apaga as cores das bordas dos perfis.
        Theme.ApplyDarkComboBox(_turbo);
        foreach (var t in TurboOrder)
        {
            string name = PowerService.TurboNames[t];
            _turbo.Items.Add(char.ToUpper(name[0], System.Globalization.CultureInfo.CurrentCulture) + name[1..]);
        }
        _limit = new TrackBar
        {
            Minimum = 50,
            Maximum = 100,
            SmallChange = 5,
            LargeChange = 10,
            TickFrequency = 10,
            AutoSize = false,
            Width = 200,
            Height = 34,
            BackColor = CardBg,
            Margin = new Padding(4, 6, 0, 0),
            AccessibleName = "Limite da CPU em porcentagem",
        };
        _limitLabel = Lbl("100%", Fg);
        _limitLabel.AutoSize = false;
        _limitLabel.Size = new Size(LimitLabelLogicalWidth, LimitLabelLogicalHeight);
        _limit.ValueChanged += (_, _) => _limitLabel.Text = $"{_limit.Value}%";
        _apply = Theme.Button("Aplicar", 90);
        _apply.Enabled = _turbo.SelectedIndex >= 0;
        _apply.Click += (_, _) =>
        {
            if (_turbo.SelectedIndex >= 0) applyPower(TurboOrder[_turbo.SelectedIndex], (uint)_limit.Value);
        };
        var advanced = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(8, 0, 0, 0),
        };
        advanced.Controls.AddRange([Lbl("Turbo Boost:"), _turbo, Lbl("Limite da CPU:"), _limit, _limitLabel, _apply]);
        modes.Controls.Add(advanced);

        _profileName = new TextBox
        {
            Width = 200,
            MaxLength = PowerService.MaxCustomProfileNameLength,
            BackColor = CardBg,
            ForeColor = Fg,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(4, 8, 8, 0),
            AccessibleName = "Nome do perfil personalizado",
        };
        _saveProfile = Theme.Button("Salvar perfil", 120);
        _cancelEditProfile = Theme.Button("Cancelar", 90);
        _cancelEditProfile.Visible = false;
        _customProfileStatus = new Label
        {
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 2, 3, 4),
            Visible = false,
        };
        _turbo.SelectedIndexChanged += (_, _) =>
        {
            _apply.Enabled = _turbo.SelectedIndex >= 0;
            SyncCustomProfileButtons();
        };
        _profileName.TextChanged += (_, _) =>
        {
            if (_customProfileStatus.Visible && _customProfileStatusIsTransient)
            {
                if (_editingCustomProfileName is not null && _editingBannerText is not null)
                    SetCustomProfileStatus(_editingBannerText, isError: false, isTransient: false);
                else
                    SetCustomProfileStatus(null);
            }
            SyncCustomProfileButtons();
        };
        _profileName.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                SaveCustomProfileFromInputs();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape && _editingCustomProfileName is not null)
            {
                CancelEditCustomProfile();
                e.SuppressKeyPress = true;
            }
        };
        _saveProfile.Click += (_, _) => SaveCustomProfileFromInputs();
        _cancelEditProfile.Click += (_, _) => CancelEditCustomProfile();
        var saveRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(8, 4, 0, 0),
        };
        saveRow.Controls.AddRange([Lbl("Nome do perfil:"), _profileName, _saveProfile, _cancelEditProfile]);
        modes.Controls.Add(saveRow);
        modes.Controls.Add(_customProfileStatus);
        SyncCustomProfileButtons();
        if (openFan is not null)
        {
            modes.Controls.Add(NextHeader("Ventoinha"));
            var fan = Theme.Button("Abrir Configurações Samsung...");
            fan.Margin = new Padding(12, 3, 3, 3);
            fan.Click += (_, _) => openFan();
            _tip.SetToolTip(fan, "Abre Configurações Samsung > Bateria e desempenho. \"Alto desempenho\" faz a ventoinha girar mais forte.");
            modes.Controls.Add(fan);
        }

        int lastModesViewportWidth = -1;
        void UpdateModesWrap(bool force = false)
        {
            int viewportW = modes.ClientSize.Width > 0 ? modes.ClientSize.Width : ClientSize.Width;
            if (viewportW <= 0 || (!force && viewportW == lastModesViewportWidth)) return;
            lastModesViewportWidth = viewportW;
            int buttonColW = _profileButtons.Values.Max(b => b.Width + b.Margin.Horizontal);
            int descMarginH = modeDescriptions.Count > 0 ? modeDescriptions[0].Margin.Horizontal : 0;
            var (descMaxW, advancedMaxW) = ComputeModesWrapWidths(
                viewportW, modes.Padding.Horizontal, table.Margin.Horizontal, buttonColW, descMarginH, advanced.Margin.Horizontal);
            int innerW = Math.Max(120, viewportW - modes.Padding.Horizontal);
            int statusMaxW = Math.Max(120, innerW - statusContainer.Margin.Horizontal);
            int actionsMaxW = Math.Max(120, innerW - actionsContainer.Margin.Horizontal);
            int customDescMaxW = descMaxW;
            if (_customRows.Count > 0)
            {
                int selectColW = _customRows.Max(r => r.SelectButton.Width + r.SelectButton.Margin.Horizontal);
                int customDescMarginH = _customRows.Max(r => r.DescriptionLabel.Margin.Horizontal);
                int editColW = _customRows.Max(r => r.EditButton.Width + r.EditButton.Margin.Horizontal);
                int deleteColW = _customRows.Max(r => r.DeleteButton.Width + r.DeleteButton.Margin.Horizontal);
                customDescMaxW = ComputeCustomDescriptionMaxWidth(
                    viewportW, modes.Padding.Horizontal, _customTable.Margin.Horizontal,
                    selectColW, customDescMarginH, editColW, deleteColW);
            }

            modes.SuspendLayout();
            foreach (var desc in modeDescriptions) desc.MaximumSize = new Size(descMaxW, 0);
            foreach (var desc in _customDescriptions) desc.MaximumSize = new Size(customDescMaxW, 0);
            statusContainer.MaximumSize = new Size(statusMaxW, 0);
            _modesStatusFlow.MaximumSize = new Size(statusMaxW, 0);
            _current.MaximumSize = new Size(Math.Max(120, statusMaxW - _current.Margin.Horizontal), 0);
            actionsContainer.MaximumSize = new Size(actionsMaxW, 0);
            _modesActionsFlow.MaximumSize = new Size(actionsMaxW, 0);
            advancedNote.MaximumSize = new Size(Math.Max(120, innerW - advancedNote.Margin.Horizontal), 0);
            advanced.MaximumSize = new Size(advancedMaxW, 0);
            saveRow.MaximumSize = new Size(Math.Max(120, innerW - saveRow.Margin.Horizontal), 0);
            _customProfileStatus.MaximumSize = new Size(Math.Max(120, innerW - _customProfileStatus.Margin.Horizontal), 0);
            modes.ResumeLayout(true);
        }
        _updateModesWrap = UpdateModesWrap;
        modes.SizeChanged += (_, _) => UpdateModesWrap();
        modes.VisibleChanged += (_, _) => { if (modes.Visible) UpdateModesWrap(); };

        _status = new Label
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoEllipsis = true,
            Padding = new Padding(12, 4, 12, 4),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Bg,
            ForeColor = Dim,
            Text = "Coletando dados...",
        };

        var nav = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 8, 12, 4), BackColor = Bg };
        for (int i = 0; i < TabNames.Length; i++)
        {
            var tab = (PanelTab)i;
            var b = Theme.Button(TabNames[i]);
            b.BackColor = Bg; // aba fora de foco é "quieta" (sem fundo), como o SegmentButton do OpenUsage
            b.AccessibleRole = AccessibleRole.PageTab;
            b.Click += (_, _) => ShowTab(tab);
            _tabButtons[i] = b;
            nav.Controls.Add(b);
        }

        // Aba Monitor: faixa "Ao vivo / 24 h" no topo, banner inline (colapsado quando inativo) e os cartões embaixo.
        _live = Theme.Button("Ao vivo", 90);
        _day = Theme.Button("24 h", 70);
        _live.Click += (_, _) => SetDayMode(false);
        _day.Click += (_, _) => SetDayMode(true);
        var openFolder = Theme.Button("Abrir pasta do histórico");
        openFolder.Click += (_, _) => OpenHistoryFolder();
        _tip.SetToolTip(_day, "Temperatura, CPU, GPU e RAM das últimas 24 h, lidas dos arquivos do histórico (um ponto por minuto). Disco, bateria e rede continuam ao vivo (1 min).");
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 0), BackColor = Bg };
        var range = new SegmentBar { Margin = new Padding(6, 0, 8, 0), AccessibleName = "Período dos gráficos" };
        range.Controls.AddRange([_live, _day]);
        bar.Controls.AddRange([range, openFolder]);

        _bannerText = new Label
        {
            AutoSize = true,
            ForeColor = Fg,
            Margin = new Padding(0, 6, 12, 4),
            AccessibleRole = AccessibleRole.Alert,
        };
        _bannerRetryButton = Theme.Button("Tentar novamente");
        _bannerRetryButton.Visible = false;
        _bannerRetryButton.Click += (_, _) => RetryDayLoad();
        _bannerFolderButton = Theme.Button("Abrir pasta");
        _bannerFolderButton.AccessibleName = "Abrir pasta do histórico";
        _bannerFolderButton.Visible = false;
        _bannerFolderButton.Click += (_, _) => OpenHistoryFolder();
        _bannerSettingsButton = Theme.Button("Abrir Configurações");
        _bannerSettingsButton.Visible = false;
        _bannerSettingsButton.Click += (_, _) => ShowTab(PanelTab.Settings);

        var bannerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = CardBg,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        bannerFlow.Controls.AddRange([_bannerText, _bannerRetryButton, _bannerFolderButton, _bannerSettingsButton]);

        _monitorBanner = new BannerPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Padding = new Padding(14, 6, 12, 6),
            Visible = false,
            AccessibleName = "Aviso do histórico",
        };
        _monitorBanner.Controls.Add(bannerFlow);

        grid.Dock = DockStyle.Fill;
        var monitor = new Panel { BackColor = Bg };
        monitor.Controls.AddRange([grid, _monitorBanner, bar]); // Fill primeiro: o docking processa do último para o primeiro
        void UpdateBannerWrap()
        {
            int viewportW = monitor.ClientSize.Width > 0 ? monitor.ClientSize.Width : ClientSize.Width;
            int maxTextW = Math.Max(180, viewportW - _monitorBanner.Padding.Horizontal - 40);
            _bannerText.MaximumSize = new Size(maxTextW, 0);
        }
        monitor.SizeChanged += (_, _) => UpdateBannerWrap();
        UpdateBannerWrap();
        SetDayMode(false);

        _copyFeedbackTimer = new System.Windows.Forms.Timer { Interval = 1500 };

        _runtimeErrorSummary = new Label
        {
            AutoSize = true,
            ForeColor = Fg,
            Font = _bold,
            Margin = new Padding(0, 2, 0, 2),
            AccessibleRole = AccessibleRole.Alert,
        };
        _runtimeErrorGuidance = new Label
        {
            AutoSize = true,
            ForeColor = Dim,
            Margin = new Padding(0, 0, 0, 4),
            Visible = false,
        };
        _runtimeErrorDetails = new Label
        {
            AutoSize = true,
            ForeColor = Dim,
            Margin = new Padding(0, 4, 0, 2),
            Visible = false,
        };
        var runtimeErrorTextPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Margin = new Padding(0, 0, 12, 0),
            Padding = new Padding(0),
        };
        runtimeErrorTextPanel.Controls.AddRange([_runtimeErrorSummary, _runtimeErrorGuidance, _runtimeErrorDetails]);

        _runtimeErrorRetryButton = Theme.Button("Tentar novamente");
        _runtimeErrorRetryButton.BackColor = Theme.Accent;
        _runtimeErrorRetryButton.ForeColor = Fg;
        _runtimeErrorRetryButton.FlatAppearance.MouseOverBackColor = ControlPaint.Light(Theme.Accent, 0.12f);
        _runtimeErrorRetryButton.Visible = false;
        _runtimeErrorRetryButton.Click += (_, _) => TriggerRuntimeErrorRetry();

        _runtimeErrorSettingsButton = Theme.Button("Abrir Configurações");
        _runtimeErrorSettingsButton.Visible = false;
        _runtimeErrorSettingsButton.Click += (_, _) =>
        {
            if (_runtimeErrorState.TargetTab is { } tab)
                ShowTab(tab);
        };

        _runtimeErrorToggleDetailsButton = Theme.Button("Ver detalhes");
        _runtimeErrorToggleDetailsButton.Visible = false;
        _runtimeErrorToggleDetailsButton.Click += (_, _) => ToggleRuntimeErrorDetails();

        _runtimeErrorCopyButton = Theme.Button("Copiar detalhes");
        _runtimeErrorCopyButton.Visible = false;
        _runtimeErrorCopyButton.Click += (_, _) => CopyRuntimeErrorDetails();
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer.Stop();
            _runtimeErrorCopyButton.Text = "Copiar detalhes";
        };

        _runtimeErrorDismissButton = Theme.Button("Dispensar");
        _runtimeErrorDismissButton.ForeColor = Dim;
        _runtimeErrorDismissButton.Visible = true;
        _runtimeErrorDismissButton.Click += (_, _) => DismissRuntimeError();

        var runtimeErrorActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = CardBg,
            Margin = new Padding(0, 2, 0, 0),
            Padding = new Padding(0),
        };
        runtimeErrorActions.Controls.AddRange([
            _runtimeErrorRetryButton,
            _runtimeErrorSettingsButton,
            _runtimeErrorToggleDetailsButton,
            _runtimeErrorCopyButton,
            _runtimeErrorDismissButton,
        ]);

        var runtimeErrorLayout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        runtimeErrorLayout.Controls.AddRange([runtimeErrorTextPanel, runtimeErrorActions]);

        _runtimeErrorBanner = new BannerPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = CardBg,
            Padding = new Padding(14, 8, 12, 8),
            Visible = false,
            AccessibleName = "Aviso de erro do aplicativo",
        };
        _runtimeErrorBanner.SetAccentColor(Theme.TempHot);
        _runtimeErrorBanner.Controls.Add(runtimeErrorLayout);

        void UpdateRuntimeErrorWrap()
        {
            int viewportW = ClientSize.Width > 0 ? ClientSize.Width : 740;
            int maxTextW = Math.Max(220, viewportW - _runtimeErrorBanner.Padding.Horizontal - 32);
            _runtimeErrorSummary.MaximumSize = new Size(maxTextW, 0);
            _runtimeErrorGuidance.MaximumSize = new Size(maxTextW, 0);
            _runtimeErrorDetails.MaximumSize = new Size(maxTextW, 0);
            runtimeErrorActions.MaximumSize = new Size(maxTextW, 0);
        }
        _updateRuntimeErrorWrap = UpdateRuntimeErrorWrap;
        SizeChanged += (_, _) => _updateRuntimeErrorWrap();
        _updateRuntimeErrorWrap();

        _pages = [monitor, modes, tools, settings];
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Bg };
        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            host.Controls.Add(page);
        }

        // Fill primeiro: o docking processa do último para o primeiro.
        Controls.AddRange([host, _runtimeErrorBanner, nav, _status]);
        UpdateLimitLabelSize(96);
        ShowTab(PanelTab.Monitor);
        ResumeLayout(true);
        UpdateModesWrap();
    }

    /// <summary>Mostra uma aba. As páginas escondidas não são criadas até aparecerem (a de Ferramentas só lê apps e Defender aí).</summary>
    public void ShowTab(PanelTab tab)
    {
        Tab = tab;
        for (int i = 0; i < _pages.Length; i++)
        {
            bool on = i == (int)tab;
            _pages[i].Visible = on;
            var b = _tabButtons[i];
            b.BackColor = on ? CardBg : Bg;
            b.Font = on ? _bold : Font;
            b.FlatAppearance.MouseOverBackColor = Theme.Border;
            b.AccessibleDescription = on ? "Aba selecionada" : null;
        }
        ActiveControl = _tabButtons[(int)tab]; // o anel de foco acompanha a aba, mesmo quando ela é aberta pelo painel rápido
        if (tab == PanelTab.Monitor) RefreshMonitor();
        NotifyMonitorVisibilityChanged();
        NotifySettingsVisibilityChanged();
    }

    private void NotifyMonitorVisibilityChanged()
    {
        bool now = IsMonitorVisible;
        if (now == _wasMonitorVisible) return;
        _wasMonitorVisible = now;
        MonitorVisibilityChanged?.Invoke();
    }

    private void NotifySettingsVisibilityChanged()
    {
        bool now = IsSettingsVisible;
        if (now == _wasSettingsVisible) return;
        _wasSettingsVisible = now;
        SettingsVisibilityChanged?.Invoke();
    }

    /// <summary>Calcula o índice da aba seguinte para as setas, Home e End na faixa de abas.</summary>
    internal static int NextTabIndex(int current, int count, Keys key) => key switch
    {
        Keys.Left => (current - 1 + count) % count,
        Keys.Right => (current + 1) % count,
        Keys.Home => 0,
        Keys.End => count - 1,
        _ => current,
    };

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+Tab / Ctrl+Shift+Tab trocam de aba, como num TabControl.
        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab))
        {
            int step = keyData.HasFlag(Keys.Shift) ? -1 : 1;
            ShowTab((PanelTab)(((int)Tab + step + TabNames.Length) % TabNames.Length));
            return true;
        }
        int focusedTab = Array.IndexOf(_tabButtons, ActiveControl);
        if (focusedTab >= 0 && keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            ShowTab((PanelTab)NextTabIndex(focusedTab, TabNames.Length, keyData));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyDarkTitleBar(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Fechar só esconde: o app continua na bandeja e a coleta não para.
        // Inclui WM_CLOSE vindo de outro programa (TaskManagerClosing): fechar de verdade descartaria o painel e o próximo "abrir" quebraria.
        if (e.CloseReason is not (CloseReason.ApplicationExitCall or CloseReason.WindowsShutDown))
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RescaleDpi(e.DeviceDpiOld, e.DeviceDpiNew);
    }

    /// <summary>Reescala fontes não herdadas do painel, cartões e páginas filhas ao trocar de DPI.</summary>
    internal void RescaleDpi(int oldDpi, int newDpi)
    {
        float factor = Theme.DpiFontSet.ScaleFactor(oldDpi, newDpi);
        if (factor == 1f) return;

        _scaledDpi = newDpi;
        _fonts.Rescale(oldDpi, newDpi);

        var prevBold = _bold;
        var nextBold = Theme.DpiFontSet.RescaleFont(prevBold, factor);
        _bold = nextBold;
        for (int i = 0; i < _tabButtons.Length; i++)
            if (i == (int)Tab || ReferenceEquals(_tabButtons[i].Font, prevBold))
                _tabButtons[i].Font = nextBold;
        _runtimeErrorSummary.Font = nextBold;
        prevBold.Dispose();

        foreach (var card in new[] { _temp, _cpu, _gpu, _ram, _disk, _bat, _net })
            card.RescaleDpi(oldDpi, newDpi);

        foreach (var page in _pages)
            if (page is IDpiScalable scalable)
                scalable.RescaleDpi(oldDpi, newDpi);

        UpdateLimitLabelSize(newDpi);
        RescaleCustomProfileRows(newDpi);
        _updateModesWrap(true);
        _updateRuntimeErrorWrap();
    }

    private void UpdateLimitLabelSize(int dpi)
    {
        float scale = dpi > 0 ? dpi / 96f : 1f;
        var measured = TextRenderer.MeasureText("100%", _limitLabel.Font);
        int width = Math.Max((int)Math.Ceiling(LimitLabelLogicalWidth * scale), measured.Width + 4);
        int height = Math.Max((int)Math.Ceiling(LimitLabelLogicalHeight * scale), measured.Height + 2);
        _limitLabel.Size = new Size(width, height);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _backgroundMenuItems.Dispose();
        _backgroundMenu.Dispose();
        _copyFeedbackTimer.Dispose();
        _tip.Dispose();
        _fonts.Dispose();
        _bold.Dispose();
        _baseFont.Dispose();
        _icon?.Dispose();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) RefreshMonitor();
        NotifyMonitorVisibilityChanged();
        NotifySettingsVisibilityChanged();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var state = WindowState;
        if (_lastWindowState == FormWindowState.Minimized && state != FormWindowState.Minimized)
            RefreshMonitor();
        _lastWindowState = state;
        NotifyMonitorVisibilityChanged();
        NotifySettingsVisibilityChanged();
    }

    /// <summary>Acrescenta uma leitura aos cartões. Com o painel escondido, minimizado ou fora da aba Monitor, guarda só o histórico numérico.</summary>
    public void Push(Snapshot s)
    {
        if (ReferenceEquals(s, _latest)) return;
        _latest = s;
        _latestAt = DateTime.Now;

        _temp.Record(s.TempMax ?? double.NaN);
        _cpu.Record(s.CpuUse);
        _gpu.Record(s.Gpu);
        _ram.Record(s.RamPercent ?? double.NaN);
        _disk.Record(s.DiskActive);

        var battery = ResolveBattery(s);
        _latestBattery = battery;
        _lastBatteryAvailable = battery.HasBattery;
        _bat.Record(battery.HasBattery ? battery.Percent : double.NaN);
        _bat.SetLiveEmptyMessage(battery.HasBattery ? null : "Sem bateria");

        bool hasNet = s.Network is { IsAvailable: true } net
            && double.IsFinite(net.DownloadBytesPerSec)
            && double.IsFinite(net.UploadBytesPerSec);
        _net.Record(hasNet ? s.Network!.DownloadBytesPerSec + s.Network!.UploadBytesPerSec : double.NaN);
        _net.SetLiveEmptyMessage(hasNet ? null : NetworkEmptyText(s));

        if (!IsMonitorVisible)
        {
            _dirty = true;
            return;
        }

        RenderSnapshot(s, battery);
    }

    private static string NetworkEmptyText(Snapshot s) => s.Network is null ? "Aguardando leitura" : "Rede indisponível";

    private BatteryTelemetry ResolveBattery(Snapshot s)
    {
        if (s.Battery is { } battery) return battery;
        PowerStatusReadCount++;
        return _readBattery().ToTelemetry();
    }

    /// <summary>Atualiza os cartões e redesenha os 6 gráficos imediatamente com a última leitura, se o Monitor estiver visível.</summary>
    public void RefreshMonitor()
    {
        if (!_dirty || _latest is not { } s || !IsMonitorVisible) return;
        RenderSnapshot(s, _latestBattery ?? ResolveBattery(s));
    }

    /// <summary>Atualiza o aviso de erro dos sensores na barra de status do painel (null limpa o aviso).</summary>
    public void SetSensorError(string? error)
    {
        string? normalized = string.IsNullOrWhiteSpace(error) ? null : error.Trim();
        if (_sensorError == normalized) return;
        _sensorError = normalized;
        UpdateStatusBar();
    }

    /// <summary>Atualiza o banner persistente de erro em tempo de execução no topo do painel.</summary>
    public void SetRuntimeError(RuntimeErrorState? state)
    {
        var next = state ?? RuntimeErrorState.Hidden;
        bool sameError = string.Equals(_runtimeErrorState.Summary, next.Summary, StringComparison.Ordinal)
            && string.Equals(_runtimeErrorState.TechnicalDetails, next.TechnicalDetails, StringComparison.Ordinal);
        _runtimeErrorState = next;
        if (!sameError || !next.Visible)
            _runtimeErrorDetailsExpanded = false;

        _copyFeedbackTimer.Stop();
        _runtimeErrorCopyButton.Text = "Copiar detalhes";

        _runtimeErrorBanner.SuspendLayout();
        _runtimeErrorBanner.Visible = next.Visible;
        _runtimeErrorSummary.Text = next.Summary;
        _runtimeErrorGuidance.Text = next.Guidance;
        _runtimeErrorGuidance.Visible = next.Visible && next.HasGuidance;
        _runtimeErrorDetails.Text = next.TechnicalDetails;
        _runtimeErrorDetails.Visible = next.Visible && next.HasDetails && _runtimeErrorDetailsExpanded;
        _runtimeErrorRetryButton.Visible = next.Visible && next.HasRetry;
        _runtimeErrorSettingsButton.Visible = next.Visible && next.HasTargetTab;
        if (next.TargetTab is { } targetTab)
            _runtimeErrorSettingsButton.Text = FormatTargetTabButtonText(targetTab);
        _runtimeErrorToggleDetailsButton.Visible = next.Visible && next.HasDetails;
        _runtimeErrorToggleDetailsButton.Text = _runtimeErrorDetailsExpanded ? "Ocultar detalhes" : "Ver detalhes";
        _runtimeErrorCopyButton.Visible = next.Visible && next.HasDetails;
        _runtimeErrorBanner.ResumeLayout(true);
        _updateRuntimeErrorWrap();
        _runtimeErrorBanner.Invalidate();
    }

    internal static string FormatTargetTabButtonText(PanelTab tab) => tab switch
    {
        PanelTab.Monitor => "Abrir Monitor",
        PanelTab.Modes => "Abrir Modos",
        PanelTab.Tools => "Abrir Ferramentas",
        _ => "Abrir Configurações",
    };

    internal void ToggleRuntimeErrorDetails()
    {
        if (!_runtimeErrorState.Visible || !_runtimeErrorState.HasDetails) return;
        _runtimeErrorDetailsExpanded = !_runtimeErrorDetailsExpanded;
        _runtimeErrorDetails.Visible = _runtimeErrorDetailsExpanded;
        _runtimeErrorToggleDetailsButton.Text = _runtimeErrorDetailsExpanded ? "Ocultar detalhes" : "Ver detalhes";
        _updateRuntimeErrorWrap();
    }

    internal bool CopyRuntimeErrorDetails(Action<string>? copyToClipboard = null)
    {
        if (!_runtimeErrorState.Visible || !_runtimeErrorState.HasDetails) return false;
        string payload = _runtimeErrorState.FormatClipboardDetails();
        try
        {
            if (copyToClipboard is not null)
                copyToClipboard(payload);
            else
                Clipboard.SetText(payload);
            _runtimeErrorCopyButton.Text = "Copiado";
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal void TriggerRuntimeErrorRetry()
    {
        var retry = _runtimeErrorState.RetryAction;
        if (retry is null) return;
        SetRuntimeError(RuntimeErrorState.Hidden);
        RuntimeErrorRetried?.Invoke();
        retry();
    }

    internal void DismissRuntimeError()
    {
        if (!_runtimeErrorState.Visible) return;
        SetRuntimeError(_runtimeErrorState.Dismiss());
        RuntimeErrorDismissed?.Invoke();
    }

    /// <summary>Informa se a gravação de histórico em CSV está ligada nas Configurações.</summary>
    public void SetHistoryEnabled(bool enabled)
    {
        if (_historyEnabled == enabled) return;
        _historyEnabled = enabled;
        UpdateMonitorBanner();
    }

    /// <summary>Atualiza o estado de saúde da gravação em segundo plano do histórico (null limpa o aviso).</summary>
    public void SetHistoryWriteStatus(HistoryWriteStatus? status)
    {
        var next = status ?? HistoryWriteStatus.Healthy;
        if (_historyWriteStatus == next) return;
        _historyWriteStatus = next;
        UpdateMonitorBanner();
        UpdateStatusBar();
    }

    private void UpdateMonitorBanner()
    {
        var next = ComputeMonitorBanner(DayMode, DayState, _dayReadError, _historyEnabled, _historyWriteStatus, _folderError);
        _bannerState = next;

        _monitorBanner.SuspendLayout();
        _monitorBanner.Visible = next.Visible;
        _monitorBanner.SetAccentColor(next.Kind switch
        {
            MonitorBannerKind.Error => Theme.TempHot,
            MonitorBannerKind.Warning => Theme.TempWarm,
            _ => Theme.Accent,
        });
        _bannerText.Text = next.Message;
        _bannerText.ForeColor = next.Kind switch
        {
            MonitorBannerKind.Error => Theme.TempHot,
            MonitorBannerKind.Warning => Theme.TempWarm,
            _ => Fg,
        };
        _bannerRetryButton.Visible = next.ShowRetry;
        _bannerFolderButton.Visible = next.ShowOpenFolder;
        _bannerSettingsButton.Visible = next.ShowOpenSettings;
        _monitorBanner.ResumeLayout(true);
        _monitorBanner.Invalidate();
    }

    /// <summary>Calcula o estado do banner inline da aba Monitor sem acoplamento a controles WinForms.</summary>
    internal static MonitorBannerState ComputeMonitorBanner(
        bool dayMode,
        DayViewState dayState,
        string? dayReadError,
        bool historyEnabled,
        HistoryWriteStatus writeStatus,
        string? folderError)
    {
        if (!string.IsNullOrWhiteSpace(folderError))
        {
            return new MonitorBannerState(
                MonitorBannerKind.Error,
                folderError,
                ShowRetry: dayMode && dayState is DayViewState.Error or DayViewState.PartialError,
                ShowOpenFolder: true);
        }

        if (dayMode)
        {
            if (dayState == DayViewState.Loading)
                return new MonitorBannerState(MonitorBannerKind.Info, "Carregando histórico das últimas 24 h...");

            if (dayState == DayViewState.Error)
            {
                return new MonitorBannerState(
                    MonitorBannerKind.Error,
                    dayReadError ?? "Não foi possível ler o histórico das últimas 24 h.",
                    ShowRetry: true,
                    ShowOpenFolder: true);
            }

            if (dayState == DayViewState.PartialError)
            {
                return new MonitorBannerState(
                    MonitorBannerKind.Warning,
                    dayReadError ?? "Alguns arquivos do histórico de 24 h não puderam ser lidos.",
                    ShowRetry: true,
                    ShowOpenFolder: true);
            }

            if (writeStatus.HasWarning)
                return new MonitorBannerState(MonitorBannerKind.Warning, FormatHistoryWriteWarning(writeStatus), ShowOpenFolder: true);

            if (!historyEnabled)
            {
                return new MonitorBannerState(
                    MonitorBannerKind.Info,
                    "A gravação do histórico está desligada. Os gráficos exibem apenas dados anteriores.",
                    ShowOpenSettings: true);
            }

            return MonitorBannerState.Hidden;
        }

        if (writeStatus.HasWarning)
            return new MonitorBannerState(MonitorBannerKind.Warning, FormatHistoryWriteWarning(writeStatus), ShowOpenFolder: true);

        return MonitorBannerState.Hidden;
    }

    internal static string FormatHistoryWriteWarning(HistoryWriteStatus status)
    {
        string counts = status.DroppedRows > 0
            ? $"{status.PendingRows} linha(s) pendente(s), {status.DroppedRows} descartada(s)"
            : $"{status.PendingRows} linha(s) pendente(s)";
        string detail = string.IsNullOrWhiteSpace(status.LastError) ? "" : $": {status.LastError}";
        return $"Falha ao gravar histórico ({counts}){detail}";
    }

    private static string FormatReadErrors(IReadOnlyList<HistoryReadError> errors)
    {
        if (errors.Count == 0) return "Não foi possível ler o histórico das últimas 24 h.";
        var first = errors[0];
        string fileName = Path.GetFileName(first.Path);
        if (errors.Count == 1)
            return $"Não foi possível ler {fileName}: {first.Message}";
        return $"Não foi possível ler {errors.Count} arquivos do histórico (ex.: {fileName}: {first.Message})";
    }

    private static string FormatActionError(string prefix, Exception? ex)
    {
        string? msg = ex?.Message;
        return string.IsNullOrWhiteSpace(msg) ? $"{prefix}." : $"{prefix}: {msg}";
    }

    /// <summary>Atualiza os limites de aviso por métrica e redesenha imediatamente a aba Monitor se visível.</summary>
    public void SetThresholds(MetricThresholds thresholds)
    {
        if (_thresholds == thresholds) return;
        _thresholds = thresholds;
        _temp.SetTempThresholds(ComputeTempThresholds(thresholds.CpuAlertCelsius));
        if (_latest is not { } latest) return;
        if (IsMonitorVisible)
            RenderSnapshot(latest, _latestBattery ?? ResolveBattery(latest));
        else
            _dirty = true;
    }

    private void RenderSnapshot(Snapshot s, BatteryTelemetry battery)
    {
        _dirty = false;
        if (s.TempMax is { } t)
            _temp.Render($"{t:0} °C", $"Sensores: {string.Join(" / ", s.Temps.Select(x => $"{x:0}°"))}  ({TempState(t, _thresholds.CpuAlertCelsius)})", TrayIconRenderer.TempColor(t, _thresholds.CpuAlertCelsius));
        else
            _temp.Render("--", "Sensor indisponível", Theme.Muted, liveEmptyMessage: "Sensor indisponível");

        _cpu.Render($"{s.CpuUse:0}%", $"{s.CpuGHz:0.00} GHz  ({s.CpuPerf:0}% da base{(s.InTurbo ? ", em turbo" : "")})");
        Color gpuColor = s.GpuTemp is { } gt && double.IsFinite(gt)
            ? TrayIconRenderer.GpuWarningColor(gt, _thresholds.GpuAlertCelsius) ?? Theme.Gpu
            : Theme.Gpu;
        _gpu.Render($"{s.Gpu:0}%", $"3D {s.Gpu3D:0}%   Vídeo {s.GpuVideo:0}%   Mem {Bytes(s.GpuMem)}" + (s.GpuTemp is { } g && double.IsFinite(g) ? $"   {g:0} °C" : ""), gpuColor);

        if (s.RamPercent is { } ramPct && double.IsFinite(ramPct))
        {
            Color ramColor = TrayIconRenderer.RamWarningColor(ramPct, _thresholds.RamAlertPercent) ?? Theme.Ram;
            _ram.Render($"{ramPct:0}%", $"{Bytes(s.RamUsed)} de {Bytes(s.RamTotal)} em uso", ramColor);
        }
        else
            _ram.Render("--", "Leitura indisponível", Theme.Muted, liveEmptyMessage: "Leitura indisponível");

        _disk.Render(double.IsFinite(s.DiskActive) ? $"{s.DiskActive:0}%" : "--",
            $"Ler {Rate(s.DiskRead)}  Gravar {Rate(s.DiskWrite)}  C: {Bytes(s.CFree)} livre",
            liveEmptyMessage: double.IsFinite(s.DiskActive) ? null : "Leitura indisponível");

        if (!battery.HasBattery)
            _bat.Render("--", "Sem bateria", Theme.Fg, liveEmptyMessage: "Sem bateria");
        else
        {
            Color batColor = double.IsFinite(battery.Percent)
                ? TrayIconRenderer.BatteryWarningColor(battery.Percent, battery.Plugged, _thresholds.LowBatteryAlertPercent) ?? Theme.Fg
                : Theme.Muted;
            _bat.Render(double.IsFinite(battery.Percent) ? $"{battery.Percent:0}%" : "--", BatteryText(battery), batColor);
        }

        if (s.Network is { IsAvailable: true } net
            && double.IsFinite(net.DownloadBytesPerSec)
            && double.IsFinite(net.UploadBytesPerSec))
        {
            double totalBytesPerSec = net.DownloadBytesPerSec + net.UploadBytesPerSec;
            _net.Render(NetworkFormatter.FormatRate(totalBytesPerSec), NetworkFormatter.FormatMonitorDetail(net), Theme.Network);
        }
        else
        {
            _net.Render("--", NetworkEmptyText(s), Theme.Muted, liveEmptyMessage: NetworkEmptyText(s));
        }

        if (DayMode && DayState != DayViewState.Loading && DateTime.Now - _dayLoaded > TimeSpan.FromMinutes(1))
            LoadDay(showLoading: false); // uma linha nova por minuto
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        if (_sensorError is { } err)
        {
            _status.ForeColor = Theme.TempWarm;
            _status.Text = _latest is not null
                ? $"Aviso: erro ao ler sensores (WMI)   |   Última leitura {_latestAt:HH:mm:ss}"
                : "Aviso: erro ao ler sensores (WMI)";
            ApplyStatusToolTip(err);
            return;
        }

        if (_folderError is { } folderErr)
        {
            _status.ForeColor = Theme.TempWarm;
            _status.Text = _latest is not null
                ? $"Aviso: erro ao abrir pasta do histórico   |   Última leitura {_latestAt:HH:mm:ss}"
                : "Aviso: erro ao abrir pasta do histórico";
            ApplyStatusToolTip(folderErr);
            return;
        }

        if (_historyWriteStatus.HasWarning)
        {
            _status.ForeColor = Theme.TempWarm;
            string writeText = _historyWriteStatus.DroppedRows > 0
                ? $"Aviso: falha ao gravar histórico ({_historyWriteStatus.PendingRows} pendentes, {_historyWriteStatus.DroppedRows} descartadas)"
                : $"Aviso: falha ao gravar histórico ({_historyWriteStatus.PendingRows} pendentes)";
            _status.Text = _latest is not null
                ? $"{writeText}   |   Última leitura {_latestAt:HH:mm:ss}"
                : writeText;
            ApplyStatusToolTip(_historyWriteStatus.LastError ?? writeText);
            return;
        }

        _status.ForeColor = Dim;
        ApplyStatusToolTip(null);
        _status.Text = _latest is not null
            ? $"Atualizado {_latestAt:HH:mm:ss}   |   Ventoinha: controlada pelo firmware Samsung (sem leitura de RPM no Windows)"
            : "Coletando dados...";
    }

    private void ApplyStatusToolTip(string? tip)
    {
        if (!ShouldUpdateToolTip(ref _lastStatusToolTip, tip)) return;
        _tip.SetToolTip(_status, tip);
        StatusToolTipUpdateCount++;
    }

    /// <summary>Indica se o tooltip da barra de status mudou em relação ao último texto aplicado.</summary>
    internal static bool ShouldUpdateToolTip(ref string? appliedTip, string? nextTip) =>
        BackgroundUiSync.ShouldUpdateToolTip(ref appliedTip, nextTip);

    /// <summary>Formata o rótulo do botão de modo segundo plano na aba Modos.</summary>
    internal static string FormatBackgroundButtonText(
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false) =>
        BackgroundUiSync.FormatButtonText(
            BackgroundUiLayoutStyle.SingleLine,
            background,
            backgroundUntilUtc,
            nowUtc,
            keepScreenOn,
            isAutoProcessLease);

    /// <summary>Formata o indicador de estado do modo segundo plano na barra de status da aba Modos.</summary>
    internal static string FormatBackgroundBadgeText(
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null) =>
        BackgroundUiSync.FormatBadgeText(
            background,
            backgroundUntilUtc,
            nowUtc,
            keepScreenOn,
            isAutoProcessLease,
            autoProcessName);

    /// <summary>Atualiza a lista de perfis personalizados na aba Modos.</summary>
    public void SetCustomProfiles(IEnumerable<CustomPowerProfile>? customProfiles)
    {
        var list = PowerService.NormalizeCustomProfiles(customProfiles);
        int dpi = EffectiveDpi;
        _customTable.SuspendLayout();
        try
        {
            var previous = new Control[_customTable.Controls.Count];
            _customTable.Controls.CopyTo(previous, 0);
            _customTable.Controls.Clear();
            foreach (var c in previous)
            {
                _tip.SetToolTip(c, null);
                c.Dispose();
            }
            _customTable.RowStyles.Clear();
            _customProfileButtons.Clear();
            _customDescriptions.Clear();
            _customRows.Clear();

            foreach (var profile in list)
            {
                var mode = PowerService.ToPowerMode(profile);
                var selectButton = Theme.Button(mode.Name, CustomSelectLogicalMinWidth);
                selectButton.AutoEllipsis = true;
                selectButton.AccessibleDescription = mode.Description;
                selectButton.Click += (_, _) => _applyMode(mode);
                _tip.SetToolTip(selectButton, $"{mode.Name}\n{mode.Description}");
                Theme.Highlight(selectButton, mode == _lastShownMode);
                _customProfileButtons[mode] = selectButton;

                var desc = new Label
                {
                    Text = mode.Description,
                    AutoSize = true,
                    ForeColor = Dim,
                    Anchor = AnchorStyles.Left,
                };
                _customDescriptions.Add(desc);

                var editButton = Theme.Button("Editar", CustomEditLogicalWidth);
                editButton.AccessibleName = $"Editar perfil {mode.Name}";
                editButton.Click += (_, _) => BeginEditCustomProfile(mode);

                var deleteButton = Theme.Button("Excluir", CustomDeleteLogicalWidth);
                deleteButton.AccessibleName = $"Excluir perfil {mode.Name}";
                deleteButton.Enabled = _deleteCustomProfile is not null;
                deleteButton.Click += (_, _) => ConfirmAndDeleteCustomProfile(mode.Name);

                var row = new CustomProfileRow(mode, selectButton, desc, editButton, deleteButton);
                ApplyCustomProfileRowLayout(row, dpi);
                _customRows.Add(row);

                _customTable.Controls.Add(selectButton);
                _customTable.Controls.Add(desc);
                _customTable.Controls.Add(editButton);
                _customTable.Controls.Add(deleteButton);
            }

            bool hasCustom = list.Count > 0;
            _customHeader.Visible = hasCustom;
            _customTable.Visible = hasCustom;

            if (_editingCustomProfileName is not null
                && !list.Any(p => string.Equals(p.Name, _editingCustomProfileName, StringComparison.OrdinalIgnoreCase)))
            {
                CancelEditCustomProfile();
            }
        }
        finally
        {
            _customTable.ResumeLayout(true);
        }
        _updateModesWrap(true);
    }

    private void RescaleCustomProfileRows(int dpi)
    {
        if (_customRows.Count == 0) return;
        _customTable.SuspendLayout();
        try
        {
            foreach (var row in _customRows)
                ApplyCustomProfileRowLayout(row, dpi);
        }
        finally
        {
            _customTable.ResumeLayout(true);
        }
    }

    private static void ApplyCustomProfileRowLayout(CustomProfileRow row, int dpi)
    {
        var buttonMargin = new Padding(Theme.Scale(4, dpi), Theme.Scale(3, dpi), Theme.Scale(4, dpi), Theme.Scale(3, dpi));

        var selectMeasured = TextRenderer.MeasureText(row.SelectButton.Text, row.SelectButton.Font);
        int selectWidth = Math.Clamp(
            selectMeasured.Width + Theme.Scale(20, dpi),
            Theme.Scale(CustomSelectLogicalMinWidth, dpi),
            Theme.Scale(CustomSelectLogicalMaxWidth, dpi));
        int selectHeight = Math.Max(Theme.Scale(CustomSelectLogicalHeight, dpi), selectMeasured.Height + Theme.Scale(10, dpi));
        row.SelectButton.Size = new Size(selectWidth, selectHeight);
        row.SelectButton.Margin = buttonMargin;

        row.DescriptionLabel.Margin = new Padding(Theme.Scale(8, dpi), 0, Theme.Scale(8, dpi), 0);

        var editMeasured = TextRenderer.MeasureText(row.EditButton.Text, row.EditButton.Font);
        int editWidth = Math.Max(Theme.Scale(CustomEditLogicalWidth, dpi), editMeasured.Width + Theme.Scale(16, dpi));
        int editHeight = Math.Max(Theme.Scale(CustomActionLogicalHeight, dpi), editMeasured.Height + Theme.Scale(10, dpi));
        row.EditButton.Size = new Size(editWidth, editHeight);
        row.EditButton.Margin = buttonMargin;

        var deleteMeasured = TextRenderer.MeasureText(row.DeleteButton.Text, row.DeleteButton.Font);
        int deleteWidth = Math.Max(Theme.Scale(CustomDeleteLogicalWidth, dpi), deleteMeasured.Width + Theme.Scale(16, dpi));
        int deleteHeight = Math.Max(Theme.Scale(CustomActionLogicalHeight, dpi), deleteMeasured.Height + Theme.Scale(10, dpi));
        row.DeleteButton.Size = new Size(deleteWidth, deleteHeight);
        row.DeleteButton.Margin = buttonMargin;
    }

    private void ConfirmAndDeleteCustomProfile(string name)
    {
        if (_deleteCustomProfile is null) return;
        var impact = _getCustomProfileAutoImpact?.Invoke(name) ?? new CustomProfileAutoImpact(false, false, []);
        string prompt = PowerService.FormatDeleteCustomProfileConfirmation(name, impact);
        if (!_confirm(prompt)) return;
        _deleteCustomProfile(name);
    }

    private void BeginEditCustomProfile(PowerMode mode)
    {
        if (_editingCustomProfileName is null)
        {
            _preEditTurboIndex = _turbo.SelectedIndex;
            _preEditLimitValue = _limit.Value;
        }
        _editingCustomProfileName = mode.Name;
        _editingBannerText = $"Editando \"{mode.Name}\". Altere os valores ou o nome e clique em Atualizar perfil.";
        _profileName.Text = mode.Name;
        _turbo.SelectedIndex = Array.IndexOf(TurboOrder, mode.Turbo);
        _limit.Value = (int)Math.Clamp(mode.CpuMax, 50, 100);
        SetCustomProfileStatus(_editingBannerText, isError: false, isTransient: false);
        SyncCustomProfileButtons();
        _profileName.Focus();
        _profileName.SelectAll();
    }

    private void CancelEditCustomProfile()
    {
        bool wasEditing = _editingCustomProfileName is not null;
        _editingCustomProfileName = null;
        _editingBannerText = null;
        _profileName.Text = "";
        if (wasEditing)
        {
            if (_preEditTurboIndex >= -1 && _preEditTurboIndex < _turbo.Items.Count)
                _turbo.SelectedIndex = _preEditTurboIndex;
            _limit.Value = Math.Clamp(_preEditLimitValue, _limit.Minimum, _limit.Maximum);
        }
        SetCustomProfileStatus(null);
        SyncCustomProfileButtons();
    }

    private void SaveCustomProfileFromInputs()
    {
        if (_saveCustomProfile is null || _turbo.SelectedIndex < 0) return;
        bool wasEditing = _editingCustomProfileName is not null;
        string savedName = _profileName.Text.Trim();
        string? error = _saveCustomProfile(_profileName.Text, TurboOrder[_turbo.SelectedIndex], (uint)_limit.Value, _editingCustomProfileName);
        if (error is not null)
        {
            SetCustomProfileStatus(error, isError: true, isTransient: true);
            return;
        }
        _editingCustomProfileName = null;
        _editingBannerText = null;
        _profileName.Text = "";
        SetCustomProfileStatus(
            wasEditing ? $"Perfil \"{savedName}\" atualizado." : $"Perfil \"{savedName}\" salvo.",
            isError: false,
            isTransient: true);
        SyncCustomProfileButtons();
    }

    private void SetCustomProfileStatus(string? text, bool isError = false, bool isTransient = true)
    {
        _customProfileStatus.Text = text ?? "";
        _customProfileStatus.ForeColor = isError ? Theme.TempHot : Dim;
        _customProfileStatus.Visible = !string.IsNullOrEmpty(text);
        _customProfileStatusIsTransient = isTransient;
    }

    private void SyncCustomProfileButtons()
    {
        _saveProfile.Enabled = _saveCustomProfile is not null && _turbo.SelectedIndex >= 0 && _profileName.Text.Trim().Length > 0;
        _saveProfile.Text = _editingCustomProfileName is null ? "Salvar perfil" : "Atualizar perfil";
        _cancelEditProfile.Visible = _editingCustomProfileName is not null;
    }

    /// <summary>Mostra um aviso na aba Modos quando a leitura do plano de energia falha.</summary>
    public void ShowPowerError(string message)
    {
        string normalized = string.IsNullOrWhiteSpace(message)
            ? "erro ao ler energia"
            : message.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        _lastShownMode = null;
        foreach (var (_, b) in _profileButtons) Theme.Highlight(b, false);
        foreach (var (_, b) in _customProfileButtons) Theme.Highlight(b, false);
        _autoBadge.Visible = false;
        _resumeAutoButton.Visible = false;
        _current.ForeColor = Theme.TempWarm;
        _current.Text = $"Aviso: erro ao ler plano de energia ({normalized}).";
        _apply.Enabled = _turbo.SelectedIndex >= 0;
        SyncCustomProfileButtons();
    }

    /// <param name="syncControls">false durante a leitura periódica, para não desfazer o que o usuário está escolhendo.</param>
    public void ShowPower(uint turbo, uint limit, PowerMode? current, bool syncControls,
        bool auto = false, bool background = false, DateTime? backgroundUntilUtc = null, DateTime? nowUtc = null,
        bool backgroundKeepScreenOn = false, bool backgroundAutoLease = false, string? backgroundAutoProcess = null,
        bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null, PowerMode? autoWantedMode = null)
    {
        _lastShownMode = current;
        foreach (var (p, b) in _profileButtons) Theme.Highlight(b, p == current);
        foreach (var (p, b) in _customProfileButtons) Theme.Highlight(b, p == current);
        _current.ForeColor = Fg;
        _current.Text = $"Ativo agora: turbo {PowerService.TurboNames.GetValueOrDefault(turbo, turbo.ToString(System.Globalization.CultureInfo.InvariantCulture))}, limite {limit}%"
            + $" ({current?.Name ?? "Personalizado"})";
        var effectiveAutoState = AutoMode.ResolveEffectiveState(autoState, auto);
        ApplyAutoModeBadge(effectiveAutoState, autoReason, autoWantedMode);
        _clamshellBadge.Visible = clamshell;

        _backgroundSync.Apply(
            new BackgroundUiState(background, backgroundUntilUtc, backgroundKeepScreenOn, backgroundAutoLease, backgroundAutoProcess),
            nowUtc);

        if (syncControls || _turbo.SelectedIndex < 0)
        {
            _turbo.SelectedIndex = Array.IndexOf(TurboOrder, turbo);
            _limit.Value = (int)Math.Clamp(limit, 50, 100);
        }
        _apply.Enabled = _turbo.SelectedIndex >= 0;
        SyncCustomProfileButtons();
    }

    private const string DisplayOffTip = "Desliga o monitor sem suspender o PC. Mexer o mouse religa.";

    /// <summary>Atualiza as dicas de atalhos globais ativos nos botões de modo, segundo plano e desligar tela.</summary>
    public void SetShortcuts(HotkeyHintSet shortcuts)
    {
        var normalized = (shortcuts ?? HotkeyHintSet.Empty).Normalized();

        foreach (var (mode, button) in _profileButtons)
        {
            _tip.SetToolTip(button, QuickPanel.FormatModeToolTip(mode, normalized));
            button.AccessibleDescription = QuickPanel.FormatModeAccessibleDescription(mode, normalized);
        }

        _backgroundSync.SetToggleShortcut(normalized.ToggleBackground);

        string displayOffTip = normalized.DisplayOff is not null
            ? $"{DisplayOffTip}\nAtalho: {normalized.DisplayOff}"
            : DisplayOffTip;
        _tip.SetToolTip(_displayOffButton, displayOffTip);
        _displayOffButton.AccessibleDescription = normalized.DisplayOff is not null
            ? $"{DisplayOffTip} Atalho: {normalized.DisplayOff}."
            : DisplayOffTip;
    }

    private void ApplyAutoModeBadge(AutoModeState state, string? reason, PowerMode? wantedMode)
    {
        if (state == AutoModeState.Disabled)
        {
            _autoBadge.Visible = false;
            _resumeAutoButton.Visible = false;
            return;
        }

        _autoBadge.Visible = true;
        if (state == AutoModeState.Overridden)
        {
            _autoBadge.ForeColor = Theme.TempWarm;
            _autoBadge.Text = "Automático (pausado)";
            _autoBadge.AccessibleName = "Automático (pausado)";
            string wantedPart = wantedMode is not null ? $" Sugestão atual: {wantedMode.Name}" : "";
            string reasonPart = !string.IsNullOrWhiteSpace(reason) ? $" ({reason})" : "";
            string tip = $"Modo escolhido manualmente; o modo automático está pausado até mudar o contexto ou retomar.{wantedPart}{reasonPart}.";
            _autoBadge.AccessibleDescription = tip;
            _tip.SetToolTip(_autoBadge, tip);
            _resumeAutoButton.Visible = true;
            return;
        }

        _autoBadge.ForeColor = Theme.Accent;
        _autoBadge.Text = string.IsNullOrWhiteSpace(reason) ? "Modo automático" : $"Modo automático ({reason})";
        _autoBadge.AccessibleName = _autoBadge.Text;
        string activeTip = string.IsNullOrWhiteSpace(reason)
            ? "O modo atual está sendo controlado pelas regras do modo automático."
            : $"Modo automático ativo: {reason}.";
        _autoBadge.AccessibleDescription = activeTip;
        _tip.SetToolTip(_autoBadge, activeTip);
        _resumeAutoButton.Visible = false;
    }

    /// <summary>Atualiza a contagem regressiva do modo segundo plano na aba Modos sem alterar seleções manuais.</summary>
    public void RefreshBackgroundCountdown(DateTime? nowUtc = null) =>
        _backgroundSync.RefreshCountdown(nowUtc);

    public static string Bytes(double b) => !double.IsFinite(b) ? "–" : b switch
    {
        >= 1 << 30 => $"{b / (1 << 30):N1} GB",
        >= 1 << 20 => $"{b / (1 << 20):N1} MB",
        _ => $"{b / 1024:N0} KB",
    };

    private static string Rate(double bytesPerSec) => double.IsFinite(bytesPerSec) ? $"{Bytes(bytesPerSec)}/s" : "–";

    public static string TempState(double celsius, double alertCelsius = SettingsStore.DefaultAlertCelsius)
    {
        double limit = double.IsFinite(alertCelsius) ? alertCelsius : SettingsStore.DefaultAlertCelsius;
        if (celsius >= limit) return "quente demais";
        if (celsius >= limit - TrayIconRenderer.WarmOffsetCelsius) return "quente";
        return "ok";
    }

    public static string BatteryText(bool plugged, bool charging, int secondsLeft) =>
        plugged ? (charging ? "Na tomada, carregando" : "Na tomada")
        : secondsLeft > 0 ? $"Na bateria, ~{secondsLeft / 3600}h{secondsLeft % 3600 / 60:00} restantes"
        : "Na bateria";

    public static string BatteryText(BatteryTelemetry battery) => BatteryFormatter.FormatMonitorDetail(battery);

    /// <summary>Calcula as larguras máximas de quebra das descrições dos modos e da linha Avançado para evitar rolagem horizontal.</summary>
    internal static (int DescriptionMaxWidth, int AdvancedMaxWidth) ComputeModesWrapWidths(
        int viewportWidth, int paddingHorizontal, int tableMarginHorizontal, int buttonColWidth, int descMarginHorizontal, int advancedMarginHorizontal)
    {
        int available = Math.Max(120, viewportWidth - paddingHorizontal);
        int descMax = Math.Max(120, available - tableMarginHorizontal - buttonColWidth - descMarginHorizontal);
        int advancedMax = Math.Max(120, available - advancedMarginHorizontal);
        return (descMax, advancedMax);
    }

    /// <summary>Calcula a largura máxima das descrições dos perfis personalizados a partir das larguras e margens reais dos botões escalados.</summary>
    internal static int ComputeCustomDescriptionMaxWidth(
        int viewportWidth,
        int paddingHorizontal,
        int customTableMarginHorizontal,
        int selectColWidth,
        int descMarginHorizontal,
        int editColWidth,
        int deleteColWidth)
    {
        int available = Math.Max(120, viewportWidth - paddingHorizontal);
        return Math.Max(120, available - customTableMarginHorizontal - selectColWidth - descMarginHorizontal - editColWidth - deleteColWidth);
    }

    private static Label Lbl(string text, Color? color = null) =>
        new() { Text = text, AutoSize = true, ForeColor = color ?? Dim, Margin = new Padding(4, 11, 4, 0) };

    /// <summary>Resumo em português para leitores de tela no gráfico ao vivo (1 min) ou 24 h (a partir dos segmentos em cache).</summary>
    internal static string FormatGraphSummary(
        string title,
        string unit,
        IReadOnlyList<double> live,
        IReadOnlyList<List<(DateTime Time, double Value)>>? daySegments,
        bool dayActive,
        CardDayState dayState = CardDayState.Live,
        bool liveOnlyInDayMode = false,
        string? emptyMessage = null) =>
        FormatGraphSummaryCore(
            title,
            unit,
            live,
            useDayMode: dayActive || dayState == CardDayState.Loaded,
            daySegments: daySegments,
            dayState: dayState,
            liveOnlyInDayMode: liveOnlyInDayMode,
            emptyMessage: emptyMessage);

    /// <summary>Resumo em português para leitores de tela no gráfico ao vivo (1 min) ou 24 h.</summary>
    internal static string FormatGraphSummary(
        string title,
        string unit,
        IReadOnlyList<double> live,
        IReadOnlyList<(DateTime Time, double Value)>? day,
        string? emptyMessage = null,
        CardDayState dayState = CardDayState.Live,
        bool liveOnlyInDayMode = false) =>
        FormatGraphSummaryCore(
            title,
            unit,
            live,
            useDayMode: day is not null,
            daySegments: day is null ? null : [day],
            dayState: dayState,
            liveOnlyInDayMode: liveOnlyInDayMode,
            emptyMessage: emptyMessage);

    /// <summary>Estatísticas mín/máx/atual calculadas para o resumo acessível e o selo visível do cartão.</summary>
    internal readonly record struct GraphStats(bool HasData, double Min, double Max, double Last, int Count);

    /// <summary>Geometria da área de plotagem descontando as margens reservadas dos eixos Y e X.</summary>
    internal readonly record struct GraphLayout(RectangleF PlotRect, float LeftGutter, float BottomGutter, float TopPadding, float RightPadding);

    /// <summary>Amostra resolvida sob o cursor do mouse ou teclado para desenhar a mira e a pílula de leitura.</summary>
    internal readonly record struct HoverSample(int SampleIndex, float X, float Y, double Value, DateTime Timestamp, bool IsDayMode);

    /// <summary>Posição horizontal calculada para um rótulo visível do eixo X após filtragem de colisão.</summary>
    internal readonly record struct XAxisLabelPlacement(string Label, float Ratio, float X, float Width);

    internal static readonly (double Value, Color Color, string Label)[] TempThresholds = ComputeTempThresholds(SettingsStore.DefaultAlertCelsius);

    internal static (double Value, Color Color, string Label)[] ComputeTempThresholds(double alertCelsius)
    {
        double hot = double.IsFinite(alertCelsius) ? alertCelsius : SettingsStore.DefaultAlertCelsius;
        double warm = hot - TrayIconRenderer.WarmOffsetCelsius;
        return
        [
            (warm, Theme.TempWarm, $"{warm:0}°"),
            (hot, Theme.TempHot, $"{hot:0}°"),
        ];
    }

    internal static GraphStats ComputeLiveStats(IReadOnlyList<double> live)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity, last = double.NaN;
        int count = 0;
        for (int i = 0; i < live.Count; i++)
        {
            double v = live[i];
            if (!double.IsFinite(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
            last = v;
            count++;
        }
        return count == 0
            ? new GraphStats(false, double.NaN, double.NaN, double.NaN, 0)
            : new GraphStats(true, min, max, last, count);
    }

    internal static GraphStats ComputeDayStats(IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>>? daySegments)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity, last = double.NaN;
        int count = 0;
        if (daySegments is not null)
        {
            for (int s = 0; s < daySegments.Count; s++)
            {
                var seg = daySegments[s];
                for (int i = 0; i < seg.Count; i++)
                {
                    double v = seg[i].Value;
                    if (!double.IsFinite(v)) continue;
                    if (v < min) min = v;
                    if (v > max) max = v;
                    last = v;
                    count++;
                }
            }
        }
        return count == 0
            ? new GraphStats(false, double.NaN, double.NaN, double.NaN, 0)
            : new GraphStats(true, min, max, last, count);
    }

    /// <summary>Calcula o teto "redondo" do eixo Y em bytes/s para o gráfico autoescalado de rede (mínimo de 100 KB/s).</summary>
    internal static double ComputeAutoRateScaleMax(IReadOnlyList<double> history)
    {
        const double kb = 1024.0;
        const double mb = 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;

        double peak = 0;
        for (int i = 0; i < history.Count; i++)
        {
            double v = history[i];
            if (double.IsFinite(v) && v > peak) peak = v;
        }

        double[] steps =
        [
            100 * kb, 250 * kb, 500 * kb,
            1 * mb, 2 * mb, 5 * mb, 10 * mb, 25 * mb, 50 * mb, 100 * mb, 250 * mb, 500 * mb,
            1 * gb, 2 * gb, 5 * gb, 10 * gb,
        ];

        for (int i = 0; i < steps.Length; i++)
        {
            if (peak <= steps[i])
                return steps[i];
        }

        double exponent = Math.Pow(10, Math.Floor(Math.Log10(peak / gb)));
        double scaled = peak / gb / exponent;
        double nice = scaled <= 1 ? 1 : scaled <= 2 ? 2 : scaled <= 5 ? 5 : 10;
        return nice * exponent * gb;
    }

    /// <summary>Formata o texto visível de mínimo e máximo exibido no cabeçalho de cada cartão.</summary>
    internal static string? FormatMinMaxBadge(GraphStats stats, string unit, Func<double, string>? formatValue = null)
    {
        if (!stats.HasData) return null;
        string minText = formatValue is not null ? formatValue(stats.Min) : $"{stats.Min:0}{unit}";
        string maxText = formatValue is not null ? formatValue(stats.Max) : $"{stats.Max:0}{unit}";
        return $"Mín {minText} · Máx {maxText}";
    }

    /// <summary>Calcula o retângulo interno de plotagem reservando calhas para eixo Y à esquerda e eixo X embaixo.</summary>
    internal static GraphLayout ComputeGraphLayout(float width, float height, float leftGutter, float bottomGutter, float topPadding = 4f, float rightPadding = 4f)
    {
        float safeLeft = Math.Clamp(leftGutter, 0f, Math.Max(0f, width - rightPadding - 10f));
        float safeBottom = Math.Clamp(bottomGutter, 0f, Math.Max(0f, height - topPadding - 10f));
        float plotW = Math.Max(1f, width - safeLeft - rightPadding);
        float plotH = Math.Max(1f, height - topPadding - safeBottom);
        return new GraphLayout(new RectangleF(safeLeft, topPadding, plotW, plotH), safeLeft, safeBottom, topPadding, rightPadding);
    }

    /// <summary>Mapeia um valor de métrica para a coordenada Y dentro do retângulo de plotagem.</summary>
    internal static float ValueToPlotY(double value, double min, double max, RectangleF plotRect)
    {
        double range = max - min;
        double norm = range > 0 ? Math.Clamp((value - min) / range, 0, 1) : 0;
        float usableH = Math.Max(1f, plotRect.Height - 3f);
        return (float)(plotRect.Bottom - 1f - norm * usableH);
    }

    /// <summary>Calcula o diâmetro escalado por DPI para pontos isolados de segmento único em 24 h.</summary>
    internal static float SinglePointDotDiameter(int dpi) =>
        Math.Max(4f, Theme.Scale(5, dpi));

    /// <summary>
    /// Calcula posições horizontais dos rótulos do eixo X e descarta marcações intermediárias que colidam
    /// com os extremos ou entre si usando espaçamento mínimo escalado por DPI.
    /// </summary>
    internal static XAxisLabelPlacement[] LayoutXAxisLabels(
        IReadOnlyList<(string Label, float Ratio)> labels,
        float plotLeft,
        float plotWidth,
        Func<string, float> measureWidth,
        float minGap)
    {
        if (labels.Count == 0 || plotWidth <= 0f) return [];

        float safeGap = Math.Max(0f, minGap);
        var measured = new XAxisLabelPlacement[labels.Count];
        for (int i = 0; i < labels.Count; i++)
        {
            var (label, ratio) = labels[i];
            float width = Math.Max(0f, measureWidth(label));
            float x = ratio <= 0.001f
                ? plotLeft
                : ratio >= 0.999f
                    ? plotLeft + plotWidth - width
                    : plotLeft + plotWidth * ratio - width / 2f;
            x = Math.Clamp(x, plotLeft, Math.Max(plotLeft, plotLeft + plotWidth - width));
            measured[i] = new XAxisLabelPlacement(label, ratio, x, width);
        }

        if (measured.Length == 1) return measured;

        var first = measured[0];
        var last = measured[^1];
        if (first.X + first.Width + safeGap > last.X)
            return [last];

        var kept = new List<XAxisLabelPlacement>(measured.Length) { first };
        float prevRight = first.X + first.Width;
        for (int i = 1; i < measured.Length - 1; i++)
        {
            var candidate = measured[i];
            if (candidate.X >= prevRight + safeGap && candidate.X + candidate.Width + safeGap <= last.X)
            {
                kept.Add(candidate);
                prevRight = candidate.X + candidate.Width;
            }
        }
        kept.Add(last);
        return [.. kept];
    }

    /// <summary>Constrói os marcadores do eixo X para o modo 24 h (início, marcações intermediárias e agora).</summary>
    internal static (string Label, float Ratio)[] BuildDayXAxisLabels(
        DateTime from,
        DateTime now,
        float plotWidth,
        float dpiScale = 1f,
        Func<string, float>? measureWidth = null)
    {
        float scale = Math.Max(1f, dpiScale);
        (string Label, float Ratio)[] five =
        [
            ("24 h atrás", 0f),
            (from.AddHours(6).ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), 0.25f),
            (from.AddHours(12).ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), 0.5f),
            (from.AddHours(18).ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), 0.75f),
            ("agora", 1f),
        ];
        (string Label, float Ratio)[] three =
        [
            ("24 h atrás", 0f),
            ("-12 h", 0.5f),
            ("agora", 1f),
        ];
        (string Label, float Ratio)[] two =
        [
            ("24 h atrás", 0f),
            ("agora", 1f),
        ];

        if (measureWidth is not null)
        {
            float minGap = 6f * scale;
            if (LayoutXAxisLabels(five, 0f, plotWidth, measureWidth, minGap).Length == five.Length)
                return five;
            if (LayoutXAxisLabels(three, 0f, plotWidth, measureWidth, minGap).Length == three.Length)
                return three;
            var fallback = LayoutXAxisLabels(two, 0f, plotWidth, measureWidth, minGap);
            return fallback.Length == 2 ? two : [(fallback[0].Label, fallback[0].Ratio)];
        }

        if (plotWidth >= 260f * scale) return five;
        if (plotWidth >= 140f * scale) return three;
        return two;
    }

    /// <summary>Calcula o próximo índice de amostra para navegação por teclado no gráfico.</summary>
    internal static int? NextSampleIndex(int? currentIndex, int count, Keys key)
    {
        if (count <= 0) return null;
        return key switch
        {
            Keys.Home => 0,
            Keys.End => count - 1,
            Keys.Left => currentIndex is { } cur ? Math.Max(0, cur - 1) : count - 1,
            Keys.Right => currentIndex is { } cur ? Math.Min(count - 1, cur + 1) : 0,
            Keys.Escape => null,
            _ => currentIndex,
        };
    }

    /// <summary>Avança ou recua a amostra selecionada por teclado no gráfico ao vivo (1 min).</summary>
    internal static HoverSample? StepLiveSample(
        IReadOnlyList<double> history,
        IReadOnlyList<DateTime> timestamps,
        RectangleF plotRect,
        double min,
        double max,
        int? currentIndex,
        Keys key)
    {
        int n = history.Count;
        if (n == 0) return null;

        var finiteIndices = new List<int>(n);
        int? currentOrdinal = null;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(history[i])) continue;
            if (currentIndex == i) currentOrdinal = finiteIndices.Count;
            finiteIndices.Add(i);
        }
        if (finiteIndices.Count == 0) return null;

        int? nextOrdinal = NextSampleIndex(currentOrdinal, finiteIndices.Count, key);
        if (nextOrdinal is not { } ordinal) return null;

        int idx = finiteIndices[ordinal];
        double val = history[idx];
        float x = plotRect.Width > 1f
            ? plotRect.Right - (n - 1 - idx) * (plotRect.Width / (HistoryLength - 1))
            : plotRect.Right;
        float y = plotRect.Height > 1f ? ValueToPlotY(val, min, max, plotRect) : plotRect.Top;
        DateTime ts = idx < timestamps.Count ? timestamps[idx] : default;
        return new HoverSample(idx, x, y, val, ts, IsDayMode: false);
    }

    /// <summary>Avança ou recua a amostra selecionada por teclado nos segmentos de 24 h.</summary>
    internal static HoverSample? StepDaySample(
        IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>>? segments,
        DateTime from,
        RectangleF plotRect,
        double min,
        double max,
        int? currentFlatIndex,
        Keys key)
    {
        if (segments is null || segments.Count == 0) return null;

        var finite = new List<(int FlatIdx, DateTime Time, double Value)>();
        int flat = 0;
        int? currentOrdinal = null;
        for (int s = 0; s < segments.Count; s++)
        {
            var seg = segments[s];
            for (int i = 0; i < seg.Count; i++, flat++)
            {
                var p = seg[i];
                if (!double.IsFinite(p.Value)) continue;
                if (currentFlatIndex == flat) currentOrdinal = finite.Count;
                finite.Add((flat, p.Time, p.Value));
            }
        }
        if (finite.Count == 0) return null;

        int? nextOrdinal = NextSampleIndex(currentOrdinal, finite.Count, key);
        if (nextOrdinal is not { } ordinal) return null;

        var chosen = finite[ordinal];
        float x = plotRect.Width > 1f
            ? plotRect.Left + (float)(Math.Clamp((chosen.Time - from).TotalMinutes / (24 * 60.0), 0, 1) * plotRect.Width)
            : plotRect.Left;
        float y = plotRect.Height > 1f ? ValueToPlotY(chosen.Value, min, max, plotRect) : plotRect.Top;
        return new HoverSample(chosen.FlatIdx, x, y, chosen.Value, chosen.Time, IsDayMode: true);
    }

    /// <summary>Re-resolve uma amostra de 24 h pelo timestamp mais próximo após recarga em segundo plano.</summary>
    internal static HoverSample? ResolveDaySampleByTimestamp(
        IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>>? segments,
        DateTime from,
        RectangleF plotRect,
        double min,
        double max,
        DateTime targetTimestamp)
    {
        if (segments is null || segments.Count == 0 || targetTimestamp == default) return null;

        int flat = 0, bestIdx = -1;
        long bestDiff = long.MaxValue;
        double bestVal = 0;
        DateTime bestTime = default;

        for (int s = 0; s < segments.Count; s++)
        {
            var seg = segments[s];
            for (int i = 0; i < seg.Count; i++, flat++)
            {
                var p = seg[i];
                if (!double.IsFinite(p.Value)) continue;
                long diff = Math.Abs((p.Time - targetTimestamp).Ticks);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIdx = flat;
                    bestVal = p.Value;
                    bestTime = p.Time;
                }
            }
        }
        if (bestIdx < 0) return null;

        float x = plotRect.Width > 1f
            ? plotRect.Left + (float)(Math.Clamp((bestTime - from).TotalMinutes / (24 * 60.0), 0, 1) * plotRect.Width)
            : plotRect.Left;
        float y = plotRect.Height > 1f ? ValueToPlotY(bestVal, min, max, plotRect) : plotRect.Top;
        return new HoverSample(bestIdx, x, y, bestVal, bestTime, IsDayMode: true);
    }

    /// <summary>Localiza a amostra mais próxima no gráfico ao vivo (1 min) para a posição atual do ponteiro.</summary>
    internal static HoverSample? HitTestLive(
        IReadOnlyList<double> history,
        IReadOnlyList<DateTime> timestamps,
        RectangleF plotRect,
        double min,
        double max,
        float mouseX,
        float mouseY)
    {
        int n = history.Count;
        if (n < 2 || plotRect.Width <= 1f || plotRect.Height <= 1f) return null;
        if (mouseX < plotRect.Left || mouseX > plotRect.Right || mouseY < plotRect.Top || mouseY > plotRect.Bottom)
            return null;

        float step = plotRect.Width / (HistoryLength - 1);
        int bestIdx = -1;
        float bestDist = float.PositiveInfinity;
        float bestX = 0f;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(history[i])) continue;
            float x = plotRect.Right - (n - 1 - i) * step;
            float dist = Math.Abs(x - mouseX);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
                bestX = x;
            }
        }
        if (bestIdx < 0) return null;
        double val = history[bestIdx];
        float y = ValueToPlotY(val, min, max, plotRect);
        DateTime ts = bestIdx < timestamps.Count ? timestamps[bestIdx] : default;
        return new HoverSample(bestIdx, bestX, y, val, ts, IsDayMode: false);
    }

    /// <summary>Localiza a amostra mais próxima nos segmentos de 24 h usando busca binária por segmento.</summary>
    internal static HoverSample? HitTestDay(
        IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>>? segments,
        DateTime from,
        RectangleF plotRect,
        double min,
        double max,
        float mouseX,
        float mouseY)
    {
        if (segments is null || segments.Count == 0 || plotRect.Width <= 1f || plotRect.Height <= 1f) return null;
        if (mouseX < plotRect.Left || mouseX > plotRect.Right || mouseY < plotRect.Top || mouseY > plotRect.Bottom)
            return null;

        int segStartFlatIdx = 0;
        int bestIdx = -1;
        float bestDist = float.PositiveInfinity;
        float bestX = 0f;
        double bestVal = 0;
        DateTime bestTime = default;

        float PointX(DateTime t) =>
            plotRect.Left + (float)(Math.Clamp((t - from).TotalMinutes / (24 * 60.0), 0, 1) * plotRect.Width);

        void Consider(IReadOnlyList<(DateTime Time, double Value)> seg, int index, int flatIdx)
        {
            var p = seg[index];
            float x = PointX(p.Time);
            float dist = Math.Abs(x - mouseX);
            if (dist < bestDist || (dist == bestDist && (bestIdx < 0 || flatIdx < bestIdx)))
            {
                bestDist = dist;
                bestIdx = flatIdx;
                bestX = x;
                bestVal = p.Value;
                bestTime = p.Time;
            }
        }

        for (int s = 0; s < segments.Count; s++)
        {
            var seg = segments[s];
            int count = seg.Count;
            if (count == 0) continue;

            // Busca binária do primeiro índice com X >= mouseX.
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (PointX(seg[mid].Time) < mouseX) lo = mid + 1;
                else hi = mid;
            }

            // Candidato finito mais próximo à esquerda de lo (em empate de X, escolhe o menor índice).
            for (int left = lo - 1; left >= 0; left--)
            {
                if (!double.IsFinite(seg[left].Value)) continue;
                float targetX = PointX(seg[left].Time);
                int earliest = left;
                for (int prev = left - 1; prev >= 0 && PointX(seg[prev].Time) == targetX; prev--)
                {
                    if (double.IsFinite(seg[prev].Value)) earliest = prev;
                }
                Consider(seg, earliest, segStartFlatIdx + earliest);
                break;
            }

            // Candidato finito mais próximo em lo ou à direita de lo (já é o menor índice para seu X).
            for (int right = lo; right < count; right++)
            {
                if (!double.IsFinite(seg[right].Value)) continue;
                Consider(seg, right, segStartFlatIdx + right);
                break;
            }

            segStartFlatIdx += count;
        }

        if (bestIdx < 0) return null;
        float y = ValueToPlotY(bestVal, min, max, plotRect);
        return new HoverSample(bestIdx, bestX, y, bestVal, bestTime, IsDayMode: true);
    }

    /// <summary>Formata o texto da pílula de leitura ao passar o mouse ou navegar por teclado sobre o gráfico.</summary>
    internal static string FormatHoverReadout(HoverSample sample, string unit, DateTime now, Func<double, string>? formatValue = null)
    {
        string valueText = formatValue is not null ? formatValue(sample.Value) : $"{sample.Value:0}{unit}";
        if (sample.IsDayMode)
        {
            if (sample.Timestamp == default)
                return valueText;

            string dayTime = sample.Timestamp.Date < now.Date
                ? $"ontem {sample.Timestamp:HH:mm}"
                : $"{sample.Timestamp:HH:mm}";
            return $"{valueText} · {dayTime}";
        }

        if (sample.Timestamp == default)
            return valueText;

        int ageSec = (int)Math.Round(Math.Max(0, (now - sample.Timestamp).TotalSeconds));
        string timeText = ageSec < 1 ? "agora" : $"-{ageSec} s";
        return $"{valueText} · {timeText}";
    }

    /// <summary>Posiciona a pílula de leitura próxima ao ponto destacado mantendo-a totalmente dentro dos limites do gráfico.</summary>
    internal static RectangleF ComputeReadoutPillRect(PointF anchor, SizeF pillSize, RectangleF bounds, float margin)
    {
        float x = anchor.X + margin;
        if (x + pillSize.Width > bounds.Right - margin)
            x = anchor.X - margin - pillSize.Width;
        x = Math.Clamp(x, bounds.Left + margin, Math.Max(bounds.Left + margin, bounds.Right - pillSize.Width - margin));

        float y = anchor.Y - pillSize.Height - margin;
        if (y < bounds.Top + margin)
            y = anchor.Y + margin;
        y = Math.Clamp(y, bounds.Top + margin, Math.Max(bounds.Top + margin, bounds.Bottom - pillSize.Height - margin));

        return new RectangleF(x, y, pillSize.Width, pillSize.Height);
    }

    private static string FormatGraphSummaryCore(
        string title,
        string unit,
        IReadOnlyList<double> live,
        bool useDayMode,
        IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>>? daySegments,
        CardDayState dayState,
        bool liveOnlyInDayMode,
        string? emptyMessage,
        Func<double, string>? formatValue = null)
    {
        string Fmt(double v) => formatValue is not null ? formatValue(v) : $"{v:0}{unit}";

        if (dayState == CardDayState.Loading)
            return $"{title}, últimas 24 horas: carregando histórico";
        if (dayState == CardDayState.Error)
            return $"{title}, últimas 24 horas: erro ao ler histórico";

        if (useDayMode)
        {
            var dayStats = ComputeDayStats(daySegments);
            return !dayStats.HasData
                ? $"{title}, últimas 24 horas: sem histórico disponível"
                : $"{title}, últimas 24 horas: mínimo {Fmt(dayStats.Min)}, máximo {Fmt(dayStats.Max)} ({dayStats.Count} leituras)";
        }

        var liveStats = ComputeLiveStats(live);
        string scope = liveOnlyInDayMode ? "ao vivo (último minuto, sem histórico de 24 h)" : "último minuto";
        string empty = string.IsNullOrWhiteSpace(emptyMessage) ? "aguardando leituras" : emptyMessage.Trim();
        return !liveStats.HasData
            ? $"{title}, {scope}: {empty}"
            : $"{title}, {scope}: atual {Fmt(liveStats.Last)}, mínimo {Fmt(liveStats.Min)}, máximo {Fmt(liveStats.Max)} ({liveStats.Count} leituras)";
    }

    /// <summary>Balde por coluna de pixel usado na decimação min/máx de 24 h.</summary>
    internal struct DayBucket
    {
        public bool HasValue;
        public double MinValue;
        public double MaxValue;
        public float MinX;
        public float MinY;
        public float MaxX;
        public float MaxY;
        public int MinIndex;
        public int MaxIndex;
    }

    /// <summary>Preenche os buffers reutilizáveis de linha e polígono para o gráfico ao vivo (1 min).</summary>
    internal static void FillLiveBuffers(
        IReadOnlyList<double> history, float width, float height, double min, double max,
        PointF[] lineBuf, PointF[] polyBuf) =>
        FillLiveBuffers(history, new RectangleF(0, 0, width, height), min, max, lineBuf, polyBuf);

    /// <summary>Preenche os buffers reutilizáveis de linha e polígono dentro do retângulo de plotagem.</summary>
    internal static void FillLiveBuffers(
        IReadOnlyList<double> history, RectangleF plotRect, double min, double max,
        PointF[] lineBuf, PointF[] polyBuf)
    {
        int n = history.Count;
        float step = plotRect.Width / (HistoryLength - 1);
        for (int i = 0; i < n; i++)
        {
            float x = plotRect.Right - (n - 1 - i) * step;
            float y = ValueToPlotY(history[i], min, max, plotRect);
            var pt = new PointF(x, y);
            lineBuf[i] = pt;
            polyBuf[i] = pt;
        }
        polyBuf[n] = new PointF(lineBuf[n - 1].X, plotRect.Bottom);
        polyBuf[n + 1] = new PointF(lineBuf[0].X, plotRect.Bottom);
    }

    /// <summary>
    /// Decima um segmento de 24 h em baldes por coluna de pixel preservando mínimo e máximo de cada coluna
    /// em ordem cronológica, limitando os vértices de saída a no máximo 2 * largura.
    /// </summary>
    internal static int DecimateDaySegment(
        IReadOnlyList<(DateTime Time, double Value)> segment,
        DateTime from,
        float width,
        float height,
        double min,
        double max,
        ref DayBucket[] buckets,
        ref PointF[] output) =>
        DecimateDaySegment(segment, from, new RectangleF(0, 0, width, height), min, max, ref buckets, ref output);

    /// <summary>Decima um segmento de 24 h em baldes por coluna de pixel dentro do retângulo de plotagem.</summary>
    internal static int DecimateDaySegment(
        IReadOnlyList<(DateTime Time, double Value)> segment,
        DateTime from,
        RectangleF plotRect,
        double min,
        double max,
        ref DayBucket[] buckets,
        ref PointF[] output)
    {
        if (segment.Count == 0) return 0;
        int pixelWidth = Math.Max(1, (int)plotRect.Width);
        if (buckets.Length < pixelWidth) buckets = new DayBucket[pixelWidth];
        Array.Clear(buckets, 0, pixelWidth);

        for (int i = 0; i < segment.Count; i++)
        {
            var p = segment[i];
            if (!double.IsFinite(p.Value)) continue;
            float relX = (float)(Math.Clamp((p.Time - from).TotalMinutes / (24 * 60.0), 0, 1) * plotRect.Width);
            float x = plotRect.Left + relX;
            float y = ValueToPlotY(p.Value, min, max, plotRect);
            int col = Math.Clamp((int)relX, 0, pixelWidth - 1);
            ref var b = ref buckets[col];
            if (!b.HasValue)
            {
                b.HasValue = true;
                b.MinValue = b.MaxValue = p.Value;
                b.MinX = b.MaxX = x;
                b.MinY = b.MaxY = y;
                b.MinIndex = b.MaxIndex = i;
            }
            else
            {
                if (p.Value < b.MinValue)
                {
                    b.MinValue = p.Value;
                    b.MinX = x;
                    b.MinY = y;
                    b.MinIndex = i;
                }
                if (p.Value > b.MaxValue)
                {
                    b.MaxValue = p.Value;
                    b.MaxX = x;
                    b.MaxY = y;
                    b.MaxIndex = i;
                }
            }
        }

        int count = 0;
        for (int col = 0; col < pixelWidth; col++)
        {
            if (!buckets[col].HasValue) continue;
            count += buckets[col].MinIndex == buckets[col].MaxIndex ? 1 : 2;
        }
        if (count == 0) return 0;

        if (output.Length != count) output = new PointF[count];
        int dst = 0;
        for (int col = 0; col < pixelWidth; col++)
        {
            ref var b = ref buckets[col];
            if (!b.HasValue) continue;
            if (b.MinIndex == b.MaxIndex)
            {
                output[dst++] = new PointF(b.MinX, b.MinY);
            }
            else if (b.MinIndex < b.MaxIndex)
            {
                output[dst++] = new PointF(b.MinX, b.MinY);
                output[dst++] = new PointF(b.MaxX, b.MaxY);
            }
            else
            {
                output[dst++] = new PointF(b.MaxX, b.MaxY);
                output[dst++] = new PointF(b.MinX, b.MinY);
            }
        }
        return count;
    }

    /// <summary>Painel do banner inline com faixa lateral de cor por severidade.</summary>
    private sealed class BannerPanel : Panel
    {
        private Color _accentColor = Theme.Accent;

        public void SetAccentColor(Color color)
        {
            if (_accentColor == color) return;
            _accentColor = color;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float k = DeviceDpi / 96f;
            var box = RectangleF.Inflate(ClientRectangle, -12 * k, -2 * k);
            PanelShape.Fill(e.Graphics, box, PanelShape.SegmentRadius * k, BackColor, Parent?.BackColor ?? Bg);
            PanelShape.Outline(e.Graphics, box, PanelShape.SegmentRadius * k, _accentColor, Math.Max(1f, 1.25f * k));
        }
    }

    /// <summary>Cartão com título, valor grande, linha de detalhe e gráfico do último minuto.</summary>
    private sealed class Card : Panel
    {
        private static readonly float[] GridRatios = [0f, 0.5f, 1f];
        private const int MinHeightForXLabels = 56;
        private static readonly float[] LabelRatios = [0f, 0.5f, 1f];

        private readonly string _title, _unit;
        private readonly bool _isTemperature, _autoScaleRate;
        private readonly Label _titleLabel, _value, _detail, _liveBadge, _statsLabel;
        private readonly TableLayoutPanel _header;
        private readonly Graph _graph;
        private readonly List<double> _history = [];
        private readonly List<DateTime> _historyTimes = [];
        private readonly double _min, _max;
        private double _dynamicMax = 100 * 1024.0;
        private Font _valueFont, _titleFont, _dayFont;
        private readonly Pen _gridPen = new(Color.FromArgb(45, 55, 55, 62));
        private readonly Pen _crosshairPen = new(Color.FromArgb(140, 244, 244, 246)) { DashStyle = DashStyle.Dot };
        private readonly Pen _pillBorderPen = new(Theme.Border);
        private readonly Pen _warmThresholdPen = new(Color.FromArgb(150, Theme.TempWarm)) { DashStyle = DashStyle.Dash };
        private readonly Pen _hotThresholdPen = new(Color.FromArgb(175, Theme.TempHot)) { DashStyle = DashStyle.Dash };
        private readonly SolidBrush _dimBrush = new(Dim);
        private readonly SolidBrush _fgBrush = new(Fg);
        private readonly SolidBrush _pillBgBrush = new(Color.FromArgb(235, 20, 20, 20));
        private readonly SolidBrush _warmBrush = new(Color.FromArgb(200, Theme.TempWarm));
        private readonly SolidBrush _hotBrush = new(Color.FromArgb(220, Theme.TempHot));
        private readonly SolidBrush _errorBrush = new(Theme.TempHot);
        private readonly StringFormat _centerFormat = new()
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        private Pen? _seriesPen;
        private SolidBrush? _seriesFill;
        private SolidBrush? _hoverDotBrush;
        private readonly Pen _hoverRingPen = new(Fg, 1f);
        private Color _seriesColor;
        private int _seriesPenWidth;
        private Color _color;
        private PointF[] _liveLineBuf = [];
        private PointF[] _livePolyBuf = [];
        private DayBucket[] _dayBuckets = [];
        private readonly List<(PointF[] Line, PointF[] Poly)> _dayBufs = [];
        private readonly List<int> _daySegCounts = [];
        private long _dayDataVersion;
        private long _cachedDayVersion = -1;
        private RectangleF _cachedDayPlotRect;
        private (string Label, float Ratio)[]? _cachedDayXLabels;
        private string? _liveEmptyMessage;
        private HoverSample? _hover;
        private PointF? _hoverPointer;
        private bool _keyboardInspecting;
        private GraphLayout _lastLayout;
        private (double Value, Color Color, string Label)[] _tempThresholds = TempThresholds;

        public void SetTempThresholds((double Value, Color Color, string Label)[] thresholds)
        {
            _tempThresholds = thresholds;
            if (_isTemperature) _graph.InvalidateGraph();
        }

        public Card(string title, PillMetric icon, Color color, double min = 0, double max = 100, bool autoScaleRate = false, bool wide = false)
        {
            (_title, _color, _min, _max, _autoScaleRate) = (title, color, min, max, autoScaleRate);
            _isTemperature = title == "Temperatura";
            _unit = _isTemperature ? " °C" : autoScaleRate ? "" : "%";
            _graph = new Graph(FormatCurrentGraphSummary) { Dock = DockStyle.Fill };
            Dock = DockStyle.Fill;
            BackColor = CardBg;
            Margin = new Padding(6);
            Padding = new Padding(12, 8, 12, 10);
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = title;
            AccessibleDescription = "Aguardando leitura";
            _valueFont = Theme.UiSemiboldFont(22);
            _titleFont = Theme.UiSemiboldFont(10.5f);
            _dayFont = Theme.UiFont(8f);
            // Altura fixa: com AutoSize as reticências não aparecem e o texto era cortado na borda do cartão.
            _detail = new Label { Dock = DockStyle.Top, AutoSize = false, Padding = new Padding(0, 0, 0, 2), ForeColor = Dim, Text = "...", AutoEllipsis = true };
            _detail.FontChanged += (_, _) => _detail.Height = _detail.Font.Height + _detail.Padding.Vertical + 1;
            _detail.Height = _detail.Font.Height + _detail.Padding.Vertical + 1;
            _value = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 2, 0, 2), Font = _valueFont, ForeColor = color, Text = "--" };
            _titleLabel = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                AutoEllipsis = true,
                Margin = Padding.Empty,
                Padding = new Padding(22, 0, 0, 2),
                Font = _titleFont,
                ForeColor = Fg,
                Text = title,
                TextAlign = ContentAlignment.MiddleLeft,
                Height = _titleFont.Height + 2,
            };
            _statsLabel = new Label
            {
                Anchor = AnchorStyles.Right,
                AutoSize = true,
                Font = _dayFont,
                ForeColor = Dim,
                Margin = new Padding(6, 0, 0, 0),
                Padding = new Padding(0, 2, 0, 0),
                Text = "",
                TextAlign = ContentAlignment.MiddleRight,
                Visible = false,
            };
            _liveBadge = new Label
            {
                Anchor = AnchorStyles.Right,
                AutoSize = true,
                Font = _dayFont,
                BackColor = Theme.Border,
                ForeColor = Fg,
                Margin = new Padding(6, 0, 0, 0),
                Padding = new Padding(6, 1, 6, 1),
                Text = "Ao vivo (1 min)",
                TextAlign = ContentAlignment.MiddleCenter,
                Visible = false,
                AccessibleName = "Ao vivo (1 min)",
            };
            _header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = CardBg,
                ColumnCount = 3,
                RowCount = 1,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _header.Controls.Add(_titleLabel, 0, 0);
            _header.Controls.Add(_statsLabel, 1, 0);
            _header.Controls.Add(_liveBadge, 2, 0);
            _titleLabel.Paint += (_, e) =>
            {
                float size = 15 * _titleLabel.DeviceDpi / 96f;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                MetricIcons.Draw(e.Graphics, icon, new RectangleF(1, (_titleLabel.Height - _titleLabel.Padding.Bottom - size) / 2f, size, size), _color);
            };
            _graph.Paint += DrawGraph;
            _graph.MouseMove += OnGraphMouseMove;
            _graph.MouseLeave += OnGraphMouseLeave;
            _graph.KeyDown += OnGraphKeyDown;
            _graph.LostFocus += OnGraphLostFocus;
            if (wide) // valores à esquerda, gráfico à direita
            {
                var values = new Panel { Dock = DockStyle.Left, Width = 290, BackColor = CardBg };
                values.Controls.AddRange([_detail, _value]);
                Controls.AddRange([_graph, values, _header]);
            }
            else Controls.AddRange([_graph, _detail, _value, _header]);
        }

        protected override void OnPaintBackground(PaintEventArgs e) =>
            PanelShape.Fill(e.Graphics, ClientRectangle, PanelShape.CardRadius * DeviceDpi / 96f, BackColor, Parent?.BackColor ?? Bg);

        public void AttachToolTip(ToolTip tip) => tip.SetToolTip(_titleLabel, _title);

        public string Title => _title;
        public Color CardColor => _color;
        public TableLayoutPanel HeaderPanel => _header;
        public Label TitleLabel => _titleLabel;
        public HoverSample? CurrentHover => _hover;
        public Font ValueFont => _valueFont;
        public Font TitleFont => _titleFont;
        public Font DayFont => _dayFont;
        public int HistoryCount => _history.Count;
        public double EffectiveMax => _autoScaleRate ? _dynamicMax : _max;
        public string ValueText => _value.Text;
        public string DetailText => _detail.Text;
        public string StatsText => _statsLabel.Text;
        public int GraphInvalidationCount => _graph.InvalidationCount;
        public int SummaryFormatCount { get; private set; }
        public Control GraphControl => _graph;
        public bool LiveBadgeVisible => _liveBadge.Visible;
        public string LiveBadgeText => _liveBadge.Text;
        public string? DayOverlayText => _dayState switch
        {
            CardDayState.Loading => "Carregando histórico de 24 h...",
            CardDayState.Error => "Não foi possível ler o histórico de 24 h",
            CardDayState.Loaded when _daySeries.Segments.Count == 0 => "Sem histórico nas últimas 24 h",
            _ => null,
        };
        public string LiveEmptyDisplayText => string.IsNullOrWhiteSpace(_liveEmptyMessage) ? "Aguardando leituras..." : _liveEmptyMessage;

        public void SetLiveBadge(bool visible)
        {
            if (_liveBadge.Visible == visible) return;
            _liveBadge.Visible = visible;
            UpdateAccessibleDescription(_detail.Text);
        }

        public void SetLiveEmptyMessage(string? message) =>
            _liveEmptyMessage = string.IsNullOrWhiteSpace(message) ? null : message.Trim();

        private void RefreshStatsLabel()
        {
            Func<double, string>? formatter = _autoScaleRate ? NetworkFormatter.FormatRate : null;
            string? text = _dayState switch
            {
                CardDayState.Loading or CardDayState.Error => null,
                CardDayState.Loaded => FormatMinMaxBadge(ComputeDayStats(_daySeries.Segments), _unit, formatter),
                _ => FormatMinMaxBadge(ComputeLiveStats(_history), _unit, formatter),
            };
            bool visible = !string.IsNullOrEmpty(text);
            if (_statsLabel.Visible != visible) _statsLabel.Visible = visible;
            if (visible && !string.Equals(_statsLabel.Text, text, StringComparison.Ordinal))
                _statsLabel.Text = text;
            else if (!visible && _statsLabel.Text.Length > 0)
                _statsLabel.Text = "";
        }

        public void RescaleDpi(int oldDpi, int newDpi)
        {
            float factor = Theme.DpiFontSet.ScaleFactor(oldDpi, newDpi);
            if (factor == 1f) return;

            var prevValue = _valueFont;
            var prevTitle = _titleFont;
            var prevDay = _dayFont;

            var nextValue = Theme.DpiFontSet.RescaleFont(prevValue, factor);
            var nextTitle = Theme.DpiFontSet.RescaleFont(prevTitle, factor);
            var nextDay = Theme.DpiFontSet.RescaleFont(prevDay, factor);

            _valueFont = nextValue;
            _titleFont = nextTitle;
            _dayFont = nextDay;

            _value.Font = nextValue;
            _titleLabel.Font = nextTitle;
            _titleLabel.Height = nextTitle.Height + _titleLabel.Padding.Vertical;
            _liveBadge.Font = nextDay;
            _statsLabel.Font = nextDay;

            prevValue.Dispose();
            prevTitle.Dispose();
            prevDay.Dispose();

            _hover = null;
            _hoverPointer = null;
            _keyboardInspecting = false;
            _dayDataVersion++;
            _graph.InvalidateGraph();
        }

        private string FormatCurrentGraphSummary()
        {
            SummaryFormatCount++;
            Func<double, string>? formatter = _autoScaleRate ? NetworkFormatter.FormatRate : null;
            string summary = FormatGraphSummaryCore(_title, _unit, _history, _dayState == CardDayState.Loaded, _daySeries.Segments, _dayState, _liveBadge.Visible, _liveEmptyMessage, formatter);
            if (_hover is { } sample && (_keyboardInspecting || _graph.Focused))
            {
                DateTime referenceNow = sample.IsDayMode && _dayNow != default ? _dayNow : DateTime.Now;
                string readout = FormatHoverReadout(sample, _unit, referenceNow, formatter);
                return $"{summary}; leitura selecionada: {readout}";
            }
            return summary;
        }

        public void Record(double v) => Record(v, DateTime.Now);

        public void Record(double v, DateTime timestamp)
        {
            if (!double.IsFinite(v)) return;
            _history.Add(v);
            _historyTimes.Add(timestamp);
            if (_history.Count > HistoryLength)
            {
                _history.RemoveAt(0);
                _historyTimes.RemoveAt(0);
                if (_hover is { IsDayMode: false } h)
                {
                    _hover = h.SampleIndex > 0
                        ? h with { SampleIndex = h.SampleIndex - 1 }
                        : StepLiveSample(_history, _historyTimes, _lastLayout.PlotRect, _min, EffectiveMax, null, Keys.Home);
                }
            }
            if (_autoScaleRate)
                _dynamicMax = ComputeAutoRateScaleMax(_history);
        }

        public void Render(string value, string detail, Color? color = null, string? liveEmptyMessage = null)
        {
            _value.Text = value;
            _detail.Text = detail;
            SetLiveEmptyMessage(liveEmptyMessage);
            bool colorChanged = false;
            if (color is { } c)
            {
                colorChanged = c != _color;
                _value.ForeColor = _color = c;
                if (colorChanged) _titleLabel.Invalidate();
            }
            AccessibleName = $"{_title}: {value}";
            UpdateAccessibleDescription(detail);
            if (_dayState == CardDayState.Live) RefreshStatsLabel();
            if (_dayState == CardDayState.Live || colorChanged)
                _graph.InvalidateGraph();
        }

        private void UpdateAccessibleDescription(string detail)
        {
            AccessibleDescription = _liveBadge.Visible ? $"{detail} · Ao vivo (1 min)" : detail;
        }

        private CardDayState _dayState = CardDayState.Live;
        private readonly DaySeriesState _daySeries = new();
        private DateTime _dayNow;

        /// <summary>Volta o cartão ao gráfico ao vivo (1 minuto).</summary>
        public void ShowLive()
        {
            bool changed = _dayState != CardDayState.Live || _daySeries.IsActive;
            _dayState = CardDayState.Live;
            _daySeries.Update(null, default);
            _dayNow = default;
            _dayBufs.Clear();
            _daySegCounts.Clear();
            _dayDataVersion++;
            _hover = null;
            _hoverPointer = null;
            _keyboardInspecting = false;
            RefreshStatsLabel();
            if (changed) _graph.InvalidateGraph();
        }

        /// <summary>Coloca o cartão no estado de carregamento do histórico de 24 h.</summary>
        public void ShowDayLoading()
        {
            _dayState = CardDayState.Loading;
            _daySeries.Update(null, default);
            _dayNow = default;
            _dayBufs.Clear();
            _daySegCounts.Clear();
            _dayDataVersion++;
            _hover = null;
            _hoverPointer = null;
            _keyboardInspecting = false;
            RefreshStatsLabel();
            _graph.InvalidateGraph();
        }

        /// <summary>Coloca o cartão no estado de erro de leitura do histórico de 24 h.</summary>
        public void ShowDayError()
        {
            _dayState = CardDayState.Error;
            _daySeries.Update(null, default);
            _dayNow = default;
            _dayBufs.Clear();
            _daySegCounts.Clear();
            _dayDataVersion++;
            _hover = null;
            _hoverPointer = null;
            _keyboardInspecting = false;
            RefreshStatsLabel();
            _graph.InvalidateGraph();
        }

        /// <summary>Série das últimas 24 h até <paramref name="now"/>; null volta ao gráfico ao vivo.</summary>
        public void ShowDay(IReadOnlyList<HistoryPoint>? points, HistoryMetric metric, DateTime now)
        {
            if (points is null)
            {
                ShowLive();
                return;
            }
            var prevHover = _hover;
            _dayState = CardDayState.Loaded;
            _daySeries.Update(points, metric);
            _dayNow = now;
            _dayDataVersion++;
            var from = now.AddHours(-24);
            if (_keyboardInspecting && prevHover is { IsDayMode: true } kbSample)
            {
                _hover = ResolveDaySampleByTimestamp(_daySeries.Segments, from, _lastLayout.PlotRect, _min, _max, kbSample.Timestamp);
                if (_hover is null) _keyboardInspecting = false;
            }
            else if (_hoverPointer is { } ptr)
            {
                _hover = HitTestDay(_daySeries.Segments, from, _lastLayout.PlotRect, _min, _max, ptr.X, ptr.Y);
            }
            else
            {
                _hover = null;
            }
            int segCount = _daySeries.Segments.Count;
            if (_dayBufs.Count > segCount)
                _dayBufs.RemoveRange(segCount, _dayBufs.Count - segCount);
            RefreshStatsLabel();
            _graph.InvalidateGraph();
        }

        private void OnGraphMouseMove(object? sender, MouseEventArgs e) => SimulateMouseHover(e.X, e.Y);

        internal void SimulateMouseHover(float x, float y)
        {
            _hoverPointer = new PointF(x, y);
            _keyboardInspecting = false;
            HoverSample? next = _dayState switch
            {
                CardDayState.Live => HitTestLive(_history, _historyTimes, _lastLayout.PlotRect, _min, EffectiveMax, x, y),
                CardDayState.Loaded => HitTestDay(_daySeries.Segments, _dayNow.AddHours(-24), _lastLayout.PlotRect, _min, _max, x, y),
                _ => null,
            };
            if (_hover == next) return;
            _hover = next;
            _graph.InvalidateGraph();
        }

        private void OnGraphMouseLeave(object? sender, EventArgs e) => SimulateMouseLeave();

        internal void SimulateMouseLeave()
        {
            _hoverPointer = null;
            if (_keyboardInspecting || _hover is null) return;
            _hover = null;
            _graph.InvalidateGraph();
        }

        private void OnGraphKeyDown(object? sender, KeyEventArgs e)
        {
            if (HandleGraphKey(e.KeyCode))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        internal bool HandleGraphKey(Keys key)
        {
            if (key is not (Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Escape))
                return false;

            if (key == Keys.Escape)
            {
                bool had = _hover is not null || _keyboardInspecting;
                _keyboardInspecting = false;
                _hoverPointer = null;
                _hover = null;
                if (had)
                {
                    _graph.InvalidateGraph();
                    _graph.NotifyAccessibleReadingChanged();
                }
                return true;
            }

            HoverSample? next = _dayState switch
            {
                CardDayState.Live => StepLiveSample(_history, _historyTimes, _lastLayout.PlotRect, _min, EffectiveMax, _keyboardInspecting ? _hover?.SampleIndex : null, key),
                CardDayState.Loaded => StepDaySample(_daySeries.Segments, _dayNow.AddHours(-24), _lastLayout.PlotRect, _min, _max, _keyboardInspecting ? _hover?.SampleIndex : null, key),
                _ => null,
            };
            if (next is null) return true;

            _hoverPointer = null;
            _keyboardInspecting = true;
            if (_hover != next)
            {
                _hover = next;
                _graph.InvalidateGraph();
                _graph.NotifyAccessibleReadingChanged();
            }
            return true;
        }

        private void OnGraphLostFocus(object? sender, EventArgs e)
        {
            if (!_keyboardInspecting) return;
            _keyboardInspecting = false;
            if (_hoverPointer is null && _hover is not null)
            {
                _hover = null;
                _graph.InvalidateGraph();
                _graph.NotifyAccessibleReadingChanged();
            }
        }

        private (Pen Pen, SolidBrush Fill, SolidBrush Dot) SeriesTools()
        {
            int width = LogicalToDeviceUnits(2);
            if (_seriesPen is null || _seriesFill is null || _hoverDotBrush is null || _seriesColor != _color || _seriesPenWidth != width)
            {
                var nextPen = new Pen(_color, width);
                var nextFill = new SolidBrush(Color.FromArgb(50, _color));
                var nextDot = new SolidBrush(_color);
                _seriesPen?.Dispose();
                _seriesFill?.Dispose();
                _hoverDotBrush?.Dispose();
                _seriesPen = nextPen;
                _seriesFill = nextFill;
                _hoverDotBrush = nextDot;
                _seriesColor = _color;
                _seriesPenWidth = width;
            }
            return (_seriesPen, _seriesFill, _hoverDotBrush);
        }

        private GraphLayout MeasureLayout(Graphics g, float w, float h)
        {
            double max = EffectiveMax;
            string maxLabel = _autoScaleRate ? NetworkFormatter.FormatAxisRate(max) : $"{max:0}{_unit}";
            float yLabelW = g.MeasureString(maxLabel, _dayFont).Width;
            if (_autoScaleRate)
                yLabelW = Math.Max(yLabelW, g.MeasureString(NetworkFormatter.FormatAxisRate(max * 0.5), _dayFont).Width);
            float leftGutter = yLabelW + Math.Max(4f, LogicalToDeviceUnits(4));
            // Na janela mínima o gráfico vale mais que "-60 s" e "agora".
            float bottomGutter = h < LogicalToDeviceUnits(MinHeightForXLabels) ? 0f : _dayFont.Height + Math.Max(3f, LogicalToDeviceUnits(3));
            float topPad = Math.Max(3f, LogicalToDeviceUnits(3));
            float rightPad = Math.Max(4f, LogicalToDeviceUnits(4));
            return ComputeGraphLayout(w, h, leftGutter, bottomGutter, topPad, rightPad);
        }

        /// <summary>Gráfico baixo: some primeiro o rótulo do meio, depois o de baixo, em vez de um cair sobre o outro.</summary>
        internal static bool FitsAxisLabel(int index, float plotHeight, float textHeight) => index switch
        {
            0 => true,
            1 => plotHeight >= 2.6f * textHeight,
            _ => plotHeight >= 1.6f * textHeight,
        };

        private void DrawYAxisAndGrid(Graphics g, GraphLayout layout)
        {
            var plot = layout.PlotRect;
            for (int i = 0; i < GridRatios.Length; i++)
            {
                float y = plot.Top + plot.Height * GridRatios[i];
                g.DrawLine(_gridPen, plot.Left, y, plot.Right, y);
            }

            double max = EffectiveMax;
            float labelGap = Math.Max(3f, LogicalToDeviceUnits(3));
            for (int i = 0; i < LabelRatios.Length; i++)
            {
                if (!FitsAxisLabel(i, plot.Height, _dayFont.Height)) continue;
                float ratio = LabelRatios[i];
                double val = max - ratio * (max - _min);
                string text = _autoScaleRate ? NetworkFormatter.FormatAxisRate(val) : $"{val:0}{_unit}";
                SizeF sz = g.MeasureString(text, _dayFont);
                float lineY = plot.Top + plot.Height * ratio;
                float textY = Math.Clamp(lineY - sz.Height / 2f, 0f, Math.Max(0f, plot.Bottom - sz.Height));
                float textX = Math.Max(0f, plot.Left - sz.Width - labelGap);
                g.DrawString(text, _dayFont, _dimBrush, textX, textY);
            }
        }

        private void DrawTempThresholds(Graphics g, RectangleF plot)
        {
            if (!_isTemperature || plot.Width < 20f || plot.Height < 20f) return;
            float labelPad = Math.Max(2f, LogicalToDeviceUnits(2));
            float hotBottom = float.MinValue;
            for (int i = _tempThresholds.Length - 1; i >= 0; i--)
            {
                var (val, _, label) = _tempThresholds[i];
                if (val <= _min || val >= _max) continue;
                float y = ValueToPlotY(val, _min, _max, plot);
                var pen = i == 0 ? _warmThresholdPen : _hotThresholdPen;
                var brush = i == 0 ? _warmBrush : _hotBrush;
                g.DrawLine(pen, plot.Left, y, plot.Right, y);
                SizeF sz = g.MeasureString(label, _dayFont);
                // O limite quente fica acima da linha e o morno abaixo; sem altura para os dois, só o quente é escrito.
                float textY = i == 0 ? y : Math.Max(plot.Top, y - sz.Height);
                if (i == 0 && (textY < hotBottom || textY + sz.Height > plot.Bottom)) continue;
                hotBottom = textY + sz.Height;
                g.DrawString(label, _dayFont, brush, Math.Max(plot.Left, plot.Right - sz.Width - labelPad), textY);
            }
        }

        private void DrawXAxisLabels(Graphics g, GraphLayout layout, (string Label, float Ratio)[] labels)
        {
            var plot = layout.PlotRect;
            if (_graph.Height < LogicalToDeviceUnits(MinHeightForXLabels)) return;
            float y = plot.Bottom + Math.Max(1f, LogicalToDeviceUnits(2));
            float minGap = Math.Max(6f, LogicalToDeviceUnits(6));
            var placed = LayoutXAxisLabels(labels, plot.Left, plot.Width, s => g.MeasureString(s, _dayFont).Width, minGap);
            for (int i = 0; i < placed.Length; i++)
                g.DrawString(placed[i].Label, _dayFont, _dimBrush, placed[i].X, y);
        }

        private void DrawHoverOverlay(Graphics g, GraphLayout layout, float w, float h)
        {
            if (_hover is not { } sample) return;
            var plot = layout.PlotRect;
            float x = sample.IsDayMode
                ? plot.Left + (float)(Math.Clamp((sample.Timestamp - _dayNow.AddHours(-24)).TotalMinutes / (24 * 60.0), 0, 1) * plot.Width)
                : plot.Right - Math.Max(0, _history.Count - 1 - sample.SampleIndex) * (plot.Width / (HistoryLength - 1));
            x = Math.Clamp(x, plot.Left, plot.Right);
            float y = ValueToPlotY(sample.Value, _min, EffectiveMax, plot);

            float stroke = Math.Max(1f, LogicalToDeviceUnits(1));
            _crosshairPen.Width = stroke;
            g.DrawLine(_crosshairPen, x, plot.Top, x, plot.Bottom);

            float r = Math.Max(3f, LogicalToDeviceUnits(3));
            var (_, _, dotBrush) = SeriesTools();
            g.FillEllipse(dotBrush, x - r, y - r, r * 2, r * 2);
            _hoverRingPen.Width = Math.Max(1f, stroke);
            g.DrawEllipse(_hoverRingPen, x - r, y - r, r * 2, r * 2);

            DateTime referenceNow = sample.IsDayMode && _dayNow != default ? _dayNow : DateTime.Now;
            string text = FormatHoverReadout(sample, _unit, referenceNow, _autoScaleRate ? NetworkFormatter.FormatRate : null);
            SizeF textSz = g.MeasureString(text, _dayFont);
            float padX = Math.Max(5f, LogicalToDeviceUnits(5));
            float padY = Math.Max(2f, LogicalToDeviceUnits(2));
            float margin = Math.Max(6f, LogicalToDeviceUnits(6));
            var pillSize = new SizeF(textSz.Width + padX * 2, textSz.Height + padY * 2);
            var pillRect = ComputeReadoutPillRect(new PointF(x, y), pillSize, new RectangleF(0, 0, w, h), margin);
            g.FillRectangle(_pillBgBrush, pillRect);
            g.DrawRectangle(_pillBorderPen, pillRect.X, pillRect.Y, pillRect.Width, pillRect.Height);
            g.DrawString(text, _dayFont, _fgBrush, pillRect.X + padX, pillRect.Y + padY);
        }

        private void DrawDay(Graphics g, GraphLayout layout, float w, float h)
        {
            var plot = layout.PlotRect;
            if (_dayState is CardDayState.Loading or CardDayState.Error)
            {
                if (DayOverlayText is { } overlay)
                {
                    var brush = _dayState == CardDayState.Error ? _errorBrush : _dimBrush;
                    g.DrawString(overlay, _dayFont, brush, plot, _centerFormat);
                }
                return;
            }

            float dpiScale = Math.Max(1f, DeviceDpi / 96f);
            float MeasureDayLabel(string text) => g.MeasureString(text, _dayFont).Width;

            var from = _dayNow.AddHours(-24);
            var segments = _daySeries.Segments;
            if (segments.Count == 0)
            {
                DrawXAxisLabels(g, layout, BuildDayXAxisLabels(from, _dayNow, plot.Width, dpiScale, MeasureDayLabel));
                const string none = "Sem histórico nas últimas 24 h";
                g.DrawString(none, _dayFont, _dimBrush, plot, _centerFormat);
                return;
            }

            bool cacheValid = _cachedDayVersion == _dayDataVersion
                && _cachedDayPlotRect == plot
                && _cachedDayXLabels is not null
                && _daySegCounts.Count == segments.Count;

            if (!cacheValid)
            {
                _daySegCounts.Clear();
                for (int segIdx = 0; segIdx < segments.Count; segIdx++)
                {
                    var seg = segments[segIdx];
                    if (seg.Count == 0)
                    {
                        _daySegCounts.Add(0);
                        continue;
                    }
                    while (_dayBufs.Count <= segIdx) _dayBufs.Add(([], []));
                    var (lineBuf, polyBuf) = _dayBufs[segIdx];
                    int count = DecimateDaySegment(seg, from, plot, _min, _max, ref _dayBuckets, ref lineBuf);
                    if (count >= 2)
                    {
                        if (polyBuf.Length != count + 2) polyBuf = new PointF[count + 2];
                        Array.Copy(lineBuf, polyBuf, count);
                        polyBuf[count] = new PointF(lineBuf[count - 1].X, plot.Bottom);
                        polyBuf[count + 1] = new PointF(lineBuf[0].X, plot.Bottom);
                    }
                    _dayBufs[segIdx] = (lineBuf, polyBuf);
                    _daySegCounts.Add(count);
                }
                _cachedDayXLabels = BuildDayXAxisLabels(from, _dayNow, plot.Width, dpiScale, MeasureDayLabel);
                _cachedDayVersion = _dayDataVersion;
                _cachedDayPlotRect = plot;
            }

            var state = g.Save();
            g.SetClip(plot);
            var (pen, fill, dot) = SeriesTools();
            float singleDotDiameter = Math.Max(4f, LogicalToDeviceUnits(5));
            float singleDotRadius = singleDotDiameter / 2f;
            for (int segIdx = 0; segIdx < _daySegCounts.Count; segIdx++)
            {
                int count = _daySegCounts[segIdx];
                if (count == 0) continue;
                var (lineBuf, polyBuf) = _dayBufs[segIdx];
                if (count == 1)
                {
                    g.FillEllipse(dot, lineBuf[0].X - singleDotRadius, lineBuf[0].Y - singleDotRadius, singleDotDiameter, singleDotDiameter);
                    continue;
                }
                g.FillPolygon(fill, polyBuf);
                g.DrawLines(pen, lineBuf);
            }
            DrawTempThresholds(g, plot);
            g.Restore(state);

            DrawXAxisLabels(g, layout, _cachedDayXLabels!);
            DrawHoverOverlay(g, layout, w, h);
        }

        private void DrawGraph(object? sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            float w = _graph.ClientSize.Width, h = _graph.ClientSize.Height;
            if (w < 10 || h < 10) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var layout = MeasureLayout(g, w, h);
            _lastLayout = layout;
            DrawYAxisAndGrid(g, layout);
            if (_dayState != CardDayState.Live) { DrawDay(g, layout, w, h); return; }

            var plot = layout.PlotRect;
            DrawXAxisLabels(g, layout, [("-60 s", 0f), ("agora", 1f)]);

            int n = _history.Count;
            if (n < 2)
            {
                DrawTempThresholds(g, plot);
                string empty = LiveEmptyDisplayText;
                g.DrawString(empty, _dayFont, _dimBrush, plot, _centerFormat);
                return;
            }
            if (_liveLineBuf.Length != n) _liveLineBuf = new PointF[n];
            if (_livePolyBuf.Length != n + 2) _livePolyBuf = new PointF[n + 2];
            FillLiveBuffers(_history, plot, _min, EffectiveMax, _liveLineBuf, _livePolyBuf);

            var state = g.Save();
            g.SetClip(plot);
            var (pen, fill, _) = SeriesTools();
            g.FillPolygon(fill, _livePolyBuf);
            g.DrawLines(pen, _liveLineBuf);
            DrawTempThresholds(g, plot);
            g.Restore(state);

            DrawHoverOverlay(g, layout, w, h);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            _seriesPen?.Dispose();
            _seriesPen = null;
            _seriesFill?.Dispose();
            _seriesFill = null;
            _hoverDotBrush?.Dispose();
            _hoverDotBrush = null;
            _hoverRingPen.Dispose();
            _gridPen.Dispose();
            _crosshairPen.Dispose();
            _pillBorderPen.Dispose();
            _warmThresholdPen.Dispose();
            _hotThresholdPen.Dispose();
            _dimBrush.Dispose();
            _fgBrush.Dispose();
            _pillBgBrush.Dispose();
            _warmBrush.Dispose();
            _hotBrush.Dispose();
            _errorBrush.Dispose();
            _centerFormat.Dispose();
            _dayFont.Dispose();
            _valueFont.Dispose();
            _titleFont.Dispose();
        }
    }

    private sealed class Graph : Panel
    {
        private readonly Func<string> _getSummary;

        public int InvalidationCount { get; private set; }

        public Graph(Func<string> getSummary)
        {
            _getSummary = getSummary;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void InvalidateGraph()
        {
            InvalidationCount++;
            Invalidate();
        }

        public void NotifyAccessibleReadingChanged()
        {
            if (!IsHandleCreated) return;
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Escape
            || base.IsInputKey(keyData);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Focused) Focus();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Focused) return;
            int thickness = Math.Max(2, LogicalToDeviceUnits(2));
            float inset = thickness / 2f;
            using var pen = new Pen(Theme.Accent, thickness);
            e.Graphics.DrawRectangle(
                pen,
                inset,
                inset,
                Math.Max(1f, ClientSize.Width - thickness),
                Math.Max(1f, ClientSize.Height - thickness));
        }

        private string GetSummary() => _getSummary();

        protected override AccessibleObject CreateAccessibilityInstance() => new GraphAccessible(this);

        private sealed class GraphAccessible(Graph graph) : ControlAccessibleObject(graph)
        {
            // O resumo vai no nome: o UI Automation não recebe Description/Value de um Panel.
            public override AccessibleRole Role => AccessibleRole.Graphic;
            public override string? Name { get => $"Gráfico de {graph.GetSummary()}"; set { } }
            public override string? Description => graph.GetSummary();
            public override string? Value => graph.GetSummary();
        }
    }
}
