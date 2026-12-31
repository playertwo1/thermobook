using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Resultado de uma operação de exportação de backup de configurações.</summary>
internal sealed record SettingsBackupResult(bool Success, string Message);

/// <summary>Resultado de uma ação da seção Diagnóstico e logs.</summary>
internal sealed record DiagnosticsActionResult(bool Success, string Message);

/// <summary>Resultado de uma operação de importação de backup de configurações, incluindo eventuais avisos por slot de atalho.</summary>
internal sealed record SettingsImportResult(
    bool Success,
    string Message,
    bool IsWarning = false,
    IReadOnlyDictionary<TrayApp.HotkeyAction, string>? HotkeyWarnings = null);

/// <summary>
/// Aba Configurações: pílula, atalho, alerta e iniciar com o Windows. Não guarda estado: cada mudança vai para o TrayApp,
/// que salva e devolve o resultado por <see cref="Show"/> (o mesmo caminho do menu da bandeja).
/// </summary>
internal sealed class SettingsPage : ScrollablePage
{
    private readonly Func<Func<Settings, Settings>, string?> _change;
    private readonly Func<TrayApp.HotkeyAction, Func<Settings, Settings>, string?>? _applyHotkey;
    private readonly Action<bool>? _onHotkeyCaptureChanged;
    private readonly Func<string, SettingsBackupResult>? _exportSettings;
    private readonly Func<string, SettingsImportResult>? _importSettings;
    private readonly Func<string?> _pickExportPath;
    private readonly Func<string?> _pickImportPath;
    private IReadOnlyList<string> _networkAdapters = [];
    private readonly Func<string>? _buildDiagnosticsReport;
    private readonly Func<string, DiagnosticsActionResult>? _exportDiagnostics;
    private readonly Func<DiagnosticsActionResult>? _openLogsFolder;
    private readonly Func<DiagnosticsActionResult>? _reapplyDiagnosticsMode;
    private readonly Func<string?> _pickDiagnosticsExportPath;
    private readonly Action<string> _copyToClipboard;
    private readonly ToolTip _tip = new();
    private Settings _shown = new();
    private bool _syncing;
    private bool _capturingHotkey;
    private bool _brightnessProbed;
    private BrightnessInfo? _brightnessInfo;
    private IReadOnlyList<int> _supportedRefreshRates = [];
    private int? _editingProgramIndex;
    private ProgramRule? _editingProgramRule;
    private string? _lastProgramToolTip;
    private readonly List<Panel> _separators = [];
    private readonly FlowLayoutPanel _jumpBar;
    private readonly Panel _jumpBarBorder;
    private readonly Dictionary<SettingsSection, Label> _sectionHeaders = [];
    private readonly FlowLayoutPanel _optionalHotkeysPanel;
    private bool _optionalHotkeysExpanded;
    private readonly HotkeyBinding _displayHotkey, _cycleModeHotkey, _quickPanelHotkey;
    private readonly HotkeyBinding[] _hotkeyBindings;
    private readonly HotkeyBinding[] _optionalHotkeyBindings;
    private readonly Dictionary<TrayApp.HotkeyAction, HotkeyBinding> _hotkeyBindingsByAction;
    private readonly System.Windows.Forms.Timer _numericDebounceTimer;
    private PendingNumericEdit _pendingNumericEdits;
    private bool _disposed;

    internal enum SettingsSection
    {
        Pill,
        Hotkeys,
        Alerts,
        AutoMode,
        System,
        Diagnostics,
    }

    [Flags]
    private enum PendingNumericEdit
    {
        None = 0,
        AlertCelsius = 1 << 0,
        AlertSeconds = 1 << 1,
        AutoBrightnessBattery = 1 << 2,
        AutoBrightnessAc = 1 << 3,
        PillOpacity = 1 << 4,
        GpuAlertCelsius = 1 << 5,
        RamAlertPercent = 1 << 6,
        LowBatteryAlertPercent = 1 << 7,
        IdleMinutes = 1 << 8,
        ScheduleStart = 1 << 9,
        ScheduleEnd = 1 << 10,
        SensorPollIntervalMs = 1 << 11,
    }

    private sealed record RefreshRateOption(string? Value, string Label)
    {
        public override string ToString() => Label;
    }

    internal static readonly int[] PillOpacityPresets = TrayApp.PillOpacityPresets;
    internal const int NumericDebounceMs = 300;
    internal const int ProgramsMaxWidth = 330;
    internal const int ProgramsLogicalHeight = 84;
    internal const int UpdateProgressMaxWidth = 420;
    internal const int HotkeyInputMaxWidth = 200;
    internal const int ProgramNameMaxWidth = 150;
    internal const int ModeBoxMaxWidth = 130;
    internal const int RefreshRateBoxMaxWidth = 140;
    internal const int NetworkAdapterMaxWidth = 220;

    internal readonly CheckBox Pill, PillLockPosition, PillClickThrough, ModeOsd, Startup, AutoCool, GpuAlertEnabled, RamAlertEnabled, LowBatteryAlertEnabled, AutoOn, AutoRefreshRate, AutoBrightness, AutoClamshell, History, CheckUpdates, UpdateBeta;
    internal readonly Dictionary<PillMetric, CheckBox> PillMetricChecks = [];
    internal readonly Dictionary<int, Button> PillOpacityPresetButtons = [];
    internal readonly Dictionary<SettingsSection, Button> SectionJumpButtons = [];
    internal readonly Button OptionalHotkeysToggle;
    internal readonly CheckBox ProgramKeepAwake, ProgramKeepScreenOn;
    internal readonly Label PillClickThroughNote, AlertDurationNote, UpdateStatus, RefreshRateStatus, BrightnessStatus, ClamshellStatus, BackupStatus, DiagnosticsSummary, DiagnosticsStatus, DiagnosticsDriftNote;
    internal readonly Panel DiagnosticsDriftCard;
    internal readonly TableLayoutPanel DiagnosticsDriftTable;
    internal readonly UpdateProgressBar UpdateProgress;
    internal readonly Button CheckNow, UpdateNow, ExportSettings, ImportSettings, CopyDiagnostics, ExportDiagnostics, OpenLogsFolder, ReapplyDiagnosticsMode, SensorPollIntervalReset;
    internal readonly ComboBox OnBattery, OnAc, OnFullscreen, OnExternalDisplay, OnSessionLock, OnIdle, OnSchedule, ProgramName, ProgramMode, ProgramRefreshRate, NetworkAdapter;
    internal readonly ListBox Programs;
    internal readonly Label ProgramsEmptyState, ProgramStatus, ScheduleStatus;
    internal readonly Button ProgramAdd, ProgramCancel, ProgramEdit, ProgramRemove, ProgramMoveUp, ProgramMoveDown;
    internal readonly NumericUpDown PillOpacity, AlertCelsius, AlertSeconds, GpuAlertCelsius, RamAlertPercent, LowBatteryAlertPercent, AutoBrightnessBattery, AutoBrightnessAc, SensorPollIntervalMs;
    internal readonly NumericUpDown IdleMinutes, ScheduleStartHour, ScheduleStartMinute, ScheduleEndHour, ScheduleEndMinute;
    internal readonly Dictionary<DayOfWeek, CheckBox> ScheduleDayChecks = [];
    internal readonly HotkeyCaptureBox Hotkey, CycleModeHotkey, QuickPanelHotkey;
    internal readonly Button HotkeyApply, HotkeyClear, HotkeyReset;
    internal readonly Button CycleModeHotkeyApply, CycleModeHotkeyClear, CycleModeHotkeyReset;
    internal readonly Button QuickPanelHotkeyApply, QuickPanelHotkeyClear, QuickPanelHotkeyReset;
    internal readonly Label HotkeyStatus, CycleModeHotkeyStatus, QuickPanelHotkeyStatus;
    internal bool HasPendingNumericChanges => _pendingNumericEdits != PendingNumericEdit.None;
    internal bool IsNumericDebounceTimerRunning => !_disposed && _numericDebounceTimer.Enabled;
    internal IReadOnlyList<Panel> Separators => _separators;
    internal FlowLayoutPanel SectionJumpBar => _jumpBar;
    internal SettingsSection ActiveSection { get; private set; } = SettingsSection.Pill;
    internal FlowLayoutPanel OptionalHotkeysPanel => _optionalHotkeysPanel;
    internal bool OptionalHotkeysExpanded => _optionalHotkeysExpanded;
    internal Font SubHeaderFont => _fonts.Get(Theme.FontRole.SubHeader);
    internal int? EditingProgramIndex => _editingProgramIndex;
    internal string? GetToolTip(Control control) => _tip.GetToolTip(control);
    internal HotkeyCaptureBox GetHotkeyInput(TrayApp.HotkeyAction action) => _hotkeyBindingsByAction[action].Input;
    internal Label GetHotkeyStatus(TrayApp.HotkeyAction action) => _hotkeyBindingsByAction[action].Status;
    internal void ApplyHotkeyAction(TrayApp.HotkeyAction action) => ApplyHotkeyBinding(_hotkeyBindingsByAction[action]);
    internal void ClearHotkeyAction(TrayApp.HotkeyAction action) => ClearHotkeyBinding(_hotkeyBindingsByAction[action]);
    internal void ResetHotkeyAction(TrayApp.HotkeyAction action) => ResetHotkeyBinding(_hotkeyBindingsByAction[action]);

    /// <param name="change">Aplica uma mudança nas configurações; devolve a mensagem de erro, ou null.</param>
    /// <param name="setStartup">Liga/desliga a Run key (não fica no settings.json).</param>
    /// <param name="installUpdate">Inicia o download e a instalação da atualização disponível.</param>
    /// <param name="checkUpdate">Dispara uma verificação manual de atualização ignorando o intervalo diário.</param>
    /// <param name="applyHotkey">Aplica uma mudança de atalho indicando qual ação foi acionada (permite tentar novamente um atalho não registrado).</param>
    /// <param name="onHotkeyCaptureChanged">Notifica o TrayApp para suspender/retomar atalhos globais durante a captura.</param>
    /// <param name="exportSettings">Exporta as configurações portáveis para o caminho escolhido.</param>
    /// <param name="importSettings">Importa configurações portáveis do caminho escolhido.</param>
    /// <param name="pickExportPath">Seletor de arquivo para exportação (padrão: <see cref="SaveFileDialog"/>).</param>
    /// <param name="pickImportPath">Seletor de arquivo para importação (padrão: <see cref="OpenFileDialog"/>).</param>
    /// <param name="buildDiagnosticsReport">Gera o texto completo de diagnóstico (sensores, tabela de energia e logs recentes).</param>
    /// <param name="exportDiagnostics">Salva o relatório de diagnóstico em um arquivo UTF-8 escolhido pelo usuário.</param>
    /// <param name="openLogsFolder">Abre a pasta de logs (<c>%AppData%\ThermoBook</c>) no Explorer.</param>
    /// <param name="pickDiagnosticsExportPath">Seletor de arquivo para exportação do relatório (padrão: <see cref="SaveFileDialog"/>).</param>
    /// <param name="copyToClipboard">Copia o texto para a área de transferência (padrão: <see cref="Clipboard.SetText(string)"/>).</param>
    public SettingsPage(
        Func<Func<Settings, Settings>, string?> change,
        Action<bool> setStartup,
        Action? installUpdate = null,
        Action? checkUpdate = null,
        Func<TrayApp.HotkeyAction, Func<Settings, Settings>, string?>? applyHotkey = null,
        Action<bool>? onHotkeyCaptureChanged = null,
        Func<string, SettingsBackupResult>? exportSettings = null,
        Func<string, SettingsImportResult>? importSettings = null,
        Func<string?>? pickExportPath = null,
        Func<string?>? pickImportPath = null,
        Func<string>? buildDiagnosticsReport = null,
        Func<string, DiagnosticsActionResult>? exportDiagnostics = null,
        Func<DiagnosticsActionResult>? openLogsFolder = null,
        Func<string?>? pickDiagnosticsExportPath = null,
        Action<string>? copyToClipboard = null,
        Func<DiagnosticsActionResult>? reapplyDiagnosticsMode = null)
    {
        _change = change;
        _applyHotkey = applyHotkey;
        _onHotkeyCaptureChanged = onHotkeyCaptureChanged;
        _exportSettings = exportSettings;
        _importSettings = importSettings;
        _pickExportPath = pickExportPath ?? ShowExportFileDialog;
        _pickImportPath = pickImportPath ?? ShowImportFileDialog;
        _buildDiagnosticsReport = buildDiagnosticsReport;
        _exportDiagnostics = exportDiagnostics;
        _openLogsFolder = openLogsFolder;
        _reapplyDiagnosticsMode = reapplyDiagnosticsMode;
        _pickDiagnosticsExportPath = pickDiagnosticsExportPath ?? ShowDiagnosticsExportFileDialog;
        _copyToClipboard = copyToClipboard ?? Clipboard.SetText;
        _numericDebounceTimer = new System.Windows.Forms.Timer { Interval = NumericDebounceMs };
        _numericDebounceTimer.Tick += OnNumericDebounceTick;
        SuspendLayout();

        Label AddNote(string text)
        {
            var note = Theme.Note(text);
            _wrapLabels.Add(note);
            _list.Controls.Add(note);
            return note;
        }

        CheckBox AddCheck(string text)
        {
            var check = Theme.Check(text, isSwitch: true);
            _wrapChecks.Add(check);
            _list.Controls.Add(check);
            return check;
        }

        FlowLayoutPanel AddWrapRowTo(Control parent, params Control[] controls)
        {
            var row = Theme.WrapRow(controls);
            _wrapRows.Add(row);
            parent.Controls.Add(row);
            return row;
        }

        FlowLayoutPanel AddWrapRow(params Control[] controls) => AddWrapRowTo(_list, controls);

        void AddSubHeaderTo(Control parent, string text)
        {
            var sub = _fonts.Bind(new Label { Text = text, AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(12, 8, 3, 2) }, Theme.FontRole.SubHeader);
            _wrapLabels.Add(sub);
            parent.Controls.Add(sub);
        }

        void AddSubHeader(string text) => AddSubHeaderTo(_list, text);

        Panel AddSeparator()
        {
            var sep = new Panel { Height = 1, Width = 620, BackColor = Theme.Bg, Margin = new Padding(0, 14, 0, 12) };
            _separators.Add(sep);
            _list.Controls.Add(sep);
            return sep;
        }

        _jumpBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = Theme.Bg,
            Padding = new Padding(12, 6, 12, 6),
            TabIndex = 0,
        };
        var jumpSegments = new SegmentBar { Margin = Padding.Empty, AccessibleName = "Seções de Configurações" };
        _jumpBar.Controls.Add(jumpSegments);
        foreach (var (section, label) in new (SettingsSection Section, string Label)[]
        {
            (SettingsSection.Pill, "Pílula"),
            (SettingsSection.Hotkeys, "Atalhos"),
            (SettingsSection.Alerts, "Alertas"),
            (SettingsSection.AutoMode, "Automático"),
            (SettingsSection.System, "Sistema"),
            (SettingsSection.Diagnostics, "Diagnóstico"),
        })
        {
            var targetSection = section;
            var jumpButton = Theme.Button(label);
            jumpButton.Click += (_, _) => JumpToSection(targetSection);
            SectionJumpButtons[targetSection] = jumpButton;
            jumpSegments.Controls.Add(jumpButton);
        }
        _jumpBarBorder = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1,
            BackColor = Theme.Border,
            TabStop = false,
        };
        _list.TabIndex = 1;

        var pillHeader = Theme.Header("Pílula", _fonts);
        _sectionHeaders[SettingsSection.Pill] = pillHeader;
        _list.Controls.Add(pillHeader);
        Pill = AddCheck("Mostrar a pílula flutuante");
        Pill.CheckedChanged += (_, _) => Change(s => s with { ShowPill = Pill.Checked });
        AddNote("Some sozinha quando um app está em tela cheia. Arraste para mudar de borda.");
        var pillMetricsCaption = new Label { Text = "Indicadores exibidos na pílula:", AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(12, 4, 3, 2) };
        _wrapLabels.Add(pillMetricsCaption);
        _list.Controls.Add(pillMetricsCaption);
        var pillMetricControls = new Control[PillMetrics.All.Length];
        for (int i = 0; i < PillMetrics.All.Length; i++)
        {
            var metric = PillMetrics.All[i];
            var check = Theme.Check(PillMetrics.DisplayName(metric), PillMetrics.Contains(PillMetrics.Default, metric));
            check.Margin = new Padding(4, 2, 8, 2);
            check.AccessibleName = $"Mostrar {PillMetrics.AccessibleLabel(metric).ToLowerInvariant()} na pílula";
            check.CheckedChanged += (_, _) => OnPillMetricCheckedChanged(check);
            PillMetricChecks[metric] = check;
            pillMetricControls[i] = check;
        }
        AddWrapRow(pillMetricControls);
        AddNote("Pelo menos um indicador permanece visível. A ordem na pílula é fixa.");
        PillLockPosition = AddCheck("Travar posição da pílula");
        PillLockPosition.CheckedChanged += (_, _) => Change(s => s with { PillLockPosition = PillLockPosition.Checked });
        PillClickThrough = AddCheck("Ignorar cliques do mouse na pílula (click-through)");
        PillClickThrough.CheckedChanged += (_, _) => Change(s => s with { PillClickThrough = PillClickThrough.Checked });
        PillClickThroughNote = AddNote(FormatPillClickThroughNote(null));
        PillOpacity = Theme.Number(SettingsStore.MinPillOpacityPercent, SettingsStore.MaxPillOpacityPercent);
        PillOpacity.Increment = 5;
        PillOpacity.Value = SettingsStore.MaxPillOpacityPercent;
        PillOpacity.AccessibleName = "Opacidade da pílula em porcentagem";
        PillOpacity.ValueChanged += (_, _) =>
        {
            SyncPillOpacityPresetButtons();
            ScheduleNumericChange(PendingNumericEdit.PillOpacity);
        };
        PillOpacity.Leave += (_, _) => FlushPendingNumericChanges();
        var opacityRowControls = new List<Control> { Theme.Caption("Opacidade da pílula:"), PillOpacity, Theme.Caption("%") };
        foreach (int preset in PillOpacityPresets)
        {
            int value = preset;
            var btn = Theme.Button($"{value}%");
            btn.AccessibleName = $"Definir opacidade da pílula em {value}%";
            btn.Click += (_, _) => ApplyPillOpacityPreset(value);
            PillOpacityPresetButtons[value] = btn;
            opacityRowControls.Add(btn);
        }
        SyncPillOpacityPresetButtons();
        AddWrapRow([.. opacityRowControls]);
        ModeOsd = AddCheck("Mostrar aviso na tela ao trocar de modo");
        ModeOsd.CheckedChanged += (_, _) => Change(s => s with { ShowModeOsd = ModeOsd.Checked });
        AddNote("Exibe brevemente o aviso na tela ao alternar de modo por atalho, no modo automático ou ao ativar/desativar o modo tampa fechada automático.");
        AddSeparator();

        _list.Controls.Add(Theme.Header("Rede", _fonts));
        NetworkAdapter = Theme.Combo(NetworkAdapterMaxWidth, NetworkFormatter.AutomaticAdapterLabel);
        NetworkAdapter.SelectedIndex = 0;
        NetworkAdapter.AccessibleName = "Adaptador de rede monitorado";
        NetworkAdapter.DropDownClosed += (_, _) => BeginInvoke(() => RefreshNetworkAdapters(_shown.NetworkAdapter)); // depois de a escolha ser salva
        NetworkAdapter.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            string? selected = NetworkAdapter.SelectedItem as string;
            Change(s => s with { NetworkAdapter = SettingsStore.NormalizeNetworkAdapter(selected) });
        };
        AddWrapRow(Theme.Caption("Adaptador monitorado:"), NetworkAdapter);
        AddNote("Automático soma todos os adaptadores físicos ativos (Wi-Fi, Ethernet), ignorando VPNs e interfaces virtuais.");
        AddSeparator();

        var hotkeysHeader = Theme.Header("Atalhos globais", _fonts);
        _sectionHeaders[SettingsSection.Hotkeys] = hotkeysHeader;
        _list.Controls.Add(hotkeysHeader);

        HotkeyBinding AddHotkeyRow(
            Control parent,
            TrayApp.HotkeyAction action,
            string caption,
            string accessibleName,
            string defaultBinding,
            Func<Settings, string> get,
            Func<Settings, string, Settings> set,
            bool isOptional)
        {
            var captionLabel = new Label { Text = caption, AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(12, 6, 3, 0) };
            _wrapLabels.Add(captionLabel);
            parent.Controls.Add(captionLabel);
            var input = new HotkeyCaptureBox
            {
                Width = HotkeyInputMaxWidth,
                Margin = new Padding(12, 4, 4, 3),
                AccessibleName = accessibleName,
                AccessibleDescription = "Foque o campo e pressione a combinação de teclas (Ctrl, Alt, Shift ou Win + letra, número ou F1–F24). Enter aplica, Esc cancela, Tab avança.",
            };
            var apply = Theme.Button("Usar este atalho");
            apply.AccessibleName = $"Aplicar {accessibleName.ToLowerInvariant()}";
            var clear = Theme.Button("Limpar");
            clear.AccessibleName = $"Limpar {accessibleName.ToLowerInvariant()}";
            var reset = Theme.Button("Padrão");
            string defaultLabel = string.IsNullOrEmpty(defaultBinding) ? "desligado" : defaultBinding;
            reset.AccessibleName = $"Restaurar {accessibleName.ToLowerInvariant()} padrão ({defaultLabel})";
            var status = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(640, 0),
                ForeColor = Theme.Muted,
                Margin = new Padding(12, 2, 3, 2),
                Visible = false,
            };
            var binding = new HotkeyBinding(action, input, apply, clear, reset, status, defaultBinding, get, set, isOptional);
            apply.Click += (_, _) => ApplyHotkeyBinding(binding);
            clear.Click += (_, _) => ClearHotkeyBinding(binding);
            reset.Click += (_, _) => ResetHotkeyBinding(binding);
            input.CaptureStateChanged += _ => UpdateCaptureState();
            input.ChordCaptured += chord =>
            {
                input.Text = chord;
                ApplyHotkeyBinding(binding);
            };
            input.CaptureError += err => SetHotkeyStatus(binding, err, isError: true);
            input.CaptureConfirmed += () => ApplyHotkeyBinding(binding);
            input.CaptureCancelled += () =>
            {
                input.Text = binding.Get(_shown) ?? "";
                if (binding.HasError && !binding.HasPersistentError)
                    SetHotkeyStatus(binding, "", isError: false);
            };
            AddWrapRowTo(parent, input, apply, clear, reset);
            _wrapLabels.Add(status);
            parent.Controls.Add(status);
            return binding;
        }

        _displayHotkey = AddHotkeyRow(_list, TrayApp.HotkeyAction.DisplayOff, "Desligar a tela", "Atalho para desligar a tela", HotkeyService.Default, s => s.Hotkey, (s, v) => s with { Hotkey = v }, isOptional: false);
        _cycleModeHotkey = AddHotkeyRow(_list, TrayApp.HotkeyAction.CycleMode, "Alternar modo de energia", "Atalho para alternar modo de energia", HotkeyService.DefaultCycleMode, s => s.CycleModeHotkey, (s, v) => s with { CycleModeHotkey = v }, isOptional: false);
        _quickPanelHotkey = AddHotkeyRow(_list, TrayApp.HotkeyAction.QuickPanel, "Abrir/fechar painel rápido", "Atalho para abrir ou fechar o painel rápido", HotkeyService.DefaultQuickPanel, s => s.QuickPanelHotkey, (s, v) => s with { QuickPanelHotkey = v }, isOptional: false);

        OptionalHotkeysToggle = Theme.Button("");
        OptionalHotkeysToggle.Margin = new Padding(12, 8, 4, 4);
        OptionalHotkeysToggle.Click += (_, _) => SetOptionalHotkeysExpanded(!_optionalHotkeysExpanded);
        _list.Controls.Add(OptionalHotkeysToggle);

        _optionalHotkeysPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Visible = false,
        };
        _list.Controls.Add(_optionalHotkeysPanel);

        var cycleModeBackwardHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.CycleModeBackward, "Modo de energia anterior", "Atalho para o modo de energia anterior", "", s => s.CycleModeBackwardHotkey, (s, v) => s with { CycleModeBackwardHotkey = v }, isOptional: true);

        AddSubHeaderTo(_optionalHotkeysPanel, "Pílula e segundo plano");
        var togglePillHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.TogglePill, "Mostrar/ocultar pílula flutuante", "Atalho para mostrar ou ocultar a pílula flutuante", "", s => s.TogglePillHotkey, (s, v) => s with { TogglePillHotkey = v }, isOptional: true);
        var togglePillClickThroughHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.TogglePillClickThrough, "Alternar ignorar cliques na pílula (click-through)", "Atalho para alternar ignorar cliques na pílula", "", s => s.TogglePillClickThroughHotkey, (s, v) => s with { TogglePillClickThroughHotkey = v }, isOptional: true);
        var toggleBackgroundHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ToggleBackground, "Alternar modo segundo plano", "Atalho para ligar ou desligar o modo segundo plano", "", s => s.ToggleBackgroundHotkey, (s, v) => s with { ToggleBackgroundHotkey = v }, isOptional: true);

        AddSubHeaderTo(_optionalHotkeysPanel, "Modos de energia diretos");
        var modeEconomiaHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeEconomia, "Modo Economia", "Atalho direto para o modo Economia", "", s => s.ModeEconomiaHotkey, (s, v) => s with { ModeEconomiaHotkey = v }, isOptional: true);
        var modeFrioHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeFrio, "Modo Frio", "Atalho direto para o modo Frio", "", s => s.ModeFrioHotkey, (s, v) => s with { ModeFrioHotkey = v }, isOptional: true);
        var modeEficienciaHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeEficiencia, "Modo Eficiência", "Atalho direto para o modo Eficiência", "", s => s.ModeEficienciaHotkey, (s, v) => s with { ModeEficienciaHotkey = v }, isOptional: true);
        var modeEquilibradoHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeEquilibrado, "Modo Equilibrado", "Atalho direto para o modo Equilibrado", "", s => s.ModeEquilibradoHotkey, (s, v) => s with { ModeEquilibradoHotkey = v }, isOptional: true);
        var modeAltoHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeAlto, "Modo Alto", "Atalho direto para o modo Alto", "", s => s.ModeAltoHotkey, (s, v) => s with { ModeAltoHotkey = v }, isOptional: true);
        var modeMaximoHotkey = AddHotkeyRow(_optionalHotkeysPanel, TrayApp.HotkeyAction.ModeMaximo, "Modo Máximo", "Atalho direto para o modo Máximo", "", s => s.ModeMaximoHotkey, (s, v) => s with { ModeMaximoHotkey = v }, isOptional: true);

        _optionalHotkeyBindings =
        [
            cycleModeBackwardHotkey,
            togglePillHotkey,
            togglePillClickThroughHotkey,
            toggleBackgroundHotkey,
            modeEconomiaHotkey,
            modeFrioHotkey,
            modeEficienciaHotkey,
            modeEquilibradoHotkey,
            modeAltoHotkey,
            modeMaximoHotkey,
        ];
        _hotkeyBindings =
        [
            _displayHotkey,
            _cycleModeHotkey,
            _quickPanelHotkey,
            .. _optionalHotkeyBindings,
        ];
        _hotkeyBindingsByAction = _hotkeyBindings.ToDictionary(b => b.Action);
        (Hotkey, HotkeyApply, HotkeyClear, HotkeyReset, HotkeyStatus) = (_displayHotkey.Input, _displayHotkey.Apply, _displayHotkey.Clear, _displayHotkey.Reset, _displayHotkey.Status);
        (CycleModeHotkey, CycleModeHotkeyApply, CycleModeHotkeyClear, CycleModeHotkeyReset, CycleModeHotkeyStatus) = (_cycleModeHotkey.Input, _cycleModeHotkey.Apply, _cycleModeHotkey.Clear, _cycleModeHotkey.Reset, _cycleModeHotkey.Status);
        (QuickPanelHotkey, QuickPanelHotkeyApply, QuickPanelHotkeyClear, QuickPanelHotkeyReset, QuickPanelHotkeyStatus) = (_quickPanelHotkey.Input, _quickPanelHotkey.Apply, _quickPanelHotkey.Clear, _quickPanelHotkey.Reset, _quickPanelHotkey.Status);
        SyncOptionalHotkeysToggle();
        AddNote("Clique no campo e pressione a combinação desejada (Ctrl, Alt, Shift ou Win + letra, número ou F1–F24). Use Limpar para desligar ou Padrão para restaurar.");
        AddSeparator();

        var alertsHeader = Theme.Header("Alertas e limites", _fonts);
        _sectionHeaders[SettingsSection.Alerts] = alertsHeader;
        _list.Controls.Add(alertsHeader);
        AlertSeconds = Theme.Number(SettingsStore.MinAlertSeconds, SettingsStore.MaxAlertSeconds);
        AlertSeconds.AccessibleName = "Confirmar alertas após quantos segundos seguidos (CPU, GPU, RAM e bateria)";
        AlertSeconds.ValueChanged += (_, _) => ScheduleNumericChange(PendingNumericEdit.AlertSeconds);
        AlertSeconds.Leave += (_, _) => FlushPendingNumericChanges();
        AddWrapRow(Theme.Caption("Confirmar alertas após"), AlertSeconds, Theme.Caption("segundos seguidos"));
        AlertDurationNote = AddNote("Vale para os alertas de CPU, GPU NVIDIA, RAM e bateria.");
        AlertCelsius = Theme.Number((int)SettingsStore.MinAlertCelsius, (int)SettingsStore.MaxAlertCelsius);
        AlertCelsius.AccessibleName = "Temperatura limite do alerta de CPU em graus Celsius";
        AlertCelsius.ValueChanged += (_, _) => ScheduleNumericChange(PendingNumericEdit.AlertCelsius);
        AlertCelsius.Leave += (_, _) => FlushPendingNumericChanges();
        AddWrapRow(Theme.Caption("Avisar CPU acima de"), AlertCelsius, Theme.Caption("°C"));
        AutoCool = AddCheck("No aviso de CPU, trocar sozinho para o modo Frio");
        AutoCool.CheckedChanged += (_, _) => Change(s => s with { AutoCool = AutoCool.Checked });

        Label CreateAlertHint(string text) => new()
        {
            Text = text,
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(8, 6, 3, 2),
        };

        GpuAlertEnabled = Theme.Check("Avisar GPU NVIDIA acima de", isSwitch: true);
        GpuAlertEnabled.Margin = new Padding(4, 4, 4, 2);
        GpuAlertCelsius = Theme.Number((int)SettingsStore.MinGpuAlertCelsius, (int)SettingsStore.MaxGpuAlertCelsius);
        GpuAlertCelsius.Value = (decimal)SettingsStore.DefaultGpuAlertCelsius;
        GpuAlertCelsius.Enabled = false;
        GpuAlertCelsius.AccessibleName = "Temperatura limite do alerta de GPU em graus Celsius";
        GpuAlertCelsius.ValueChanged += (_, _) =>
        {
            if (GpuAlertEnabled.Checked) ScheduleNumericChange(PendingNumericEdit.GpuAlertCelsius);
        };
        GpuAlertCelsius.Leave += (_, _) => FlushPendingNumericChanges();
        GpuAlertEnabled.CheckedChanged += (_, _) =>
        {
            GpuAlertCelsius.Enabled = GpuAlertEnabled.Checked;
            if (_syncing) return;
            _pendingNumericEdits &= ~PendingNumericEdit.GpuAlertCelsius;
            Change(s => s with { GpuAlertCelsius = GpuAlertEnabled.Checked ? (double)GpuAlertCelsius.Value : null });
        };
        AddWrapRow(GpuAlertEnabled, GpuAlertCelsius, Theme.Caption("°C"), CreateAlertHint("Clique no aviso para aplicar Frio"));

        RamAlertEnabled = Theme.Check("Avisar RAM acima de", isSwitch: true);
        RamAlertEnabled.Margin = new Padding(4, 4, 4, 2);
        RamAlertPercent = Theme.Number(SettingsStore.MinRamAlertPercent, SettingsStore.MaxRamAlertPercent);
        RamAlertPercent.Value = SettingsStore.DefaultRamAlertPercent;
        RamAlertPercent.Enabled = false;
        RamAlertPercent.AccessibleName = "Limite de alerta de uso de RAM em porcentagem";
        RamAlertPercent.ValueChanged += (_, _) =>
        {
            if (RamAlertEnabled.Checked) ScheduleNumericChange(PendingNumericEdit.RamAlertPercent);
        };
        RamAlertPercent.Leave += (_, _) => FlushPendingNumericChanges();
        RamAlertEnabled.CheckedChanged += (_, _) =>
        {
            RamAlertPercent.Enabled = RamAlertEnabled.Checked;
            if (_syncing) return;
            _pendingNumericEdits &= ~PendingNumericEdit.RamAlertPercent;
            Change(s => s with { RamAlertPercent = RamAlertEnabled.Checked ? (int)RamAlertPercent.Value : null });
        };
        AddWrapRow(RamAlertEnabled, RamAlertPercent, Theme.Caption("%"), CreateAlertHint("Clique no aviso para abrir o Monitor"));

        LowBatteryAlertEnabled = Theme.Check("Avisar bateria abaixo de", isSwitch: true);
        LowBatteryAlertEnabled.Margin = new Padding(4, 4, 4, 2);
        LowBatteryAlertPercent = Theme.Number(SettingsStore.MinLowBatteryAlertPercent, SettingsStore.MaxLowBatteryAlertPercent);
        LowBatteryAlertPercent.Value = SettingsStore.DefaultLowBatteryAlertPercent;
        LowBatteryAlertPercent.Enabled = false;
        LowBatteryAlertPercent.AccessibleName = "Limite de alerta de bateria baixa em porcentagem";
        LowBatteryAlertPercent.ValueChanged += (_, _) =>
        {
            if (LowBatteryAlertEnabled.Checked) ScheduleNumericChange(PendingNumericEdit.LowBatteryAlertPercent);
        };
        LowBatteryAlertPercent.Leave += (_, _) => FlushPendingNumericChanges();
        LowBatteryAlertEnabled.CheckedChanged += (_, _) =>
        {
            LowBatteryAlertPercent.Enabled = LowBatteryAlertEnabled.Checked;
            if (_syncing) return;
            _pendingNumericEdits &= ~PendingNumericEdit.LowBatteryAlertPercent;
            Change(s => s with { LowBatteryAlertPercent = LowBatteryAlertEnabled.Checked ? (int)LowBatteryAlertPercent.Value : null });
        };
        AddWrapRow(LowBatteryAlertEnabled, LowBatteryAlertPercent, Theme.Caption("% (fora da tomada)"), CreateAlertHint("Clique no aviso para aplicar Economia"));
        AddNote("Os limites configurados também destacam os valores na bandeja, pílula, detalhes e cartões do Monitor.");
        AddSeparator();

        var autoHeader = Theme.Header("Modo automático", _fonts);
        _sectionHeaders[SettingsSection.AutoMode] = autoHeader;
        _list.Controls.Add(autoHeader);
        AutoOn = AddCheck("Trocar de modo sozinho");
        AutoOn.CheckedChanged += (_, _) =>
        {
            if (!_syncing) SyncAutomationControlStates();
            ChangeRules(r => r with { Enabled = AutoOn.Checked });
        };
        AddSubHeader("Modos por energia");
        OnBattery = ModeBox(true);
        OnBattery.AccessibleName = "Modo na bateria";
        OnAc = ModeBox(true);
        OnAc.AccessibleName = "Modo na tomada";
        OnFullscreen = ModeBox(true);
        OnFullscreen.AccessibleName = "Modo em tela cheia";
        OnExternalDisplay = ModeBox(true);
        OnExternalDisplay.AccessibleName = "Modo em monitor externo";
        OnSessionLock = ModeBox(true);
        OnSessionLock.AccessibleName = "Modo ao bloquear a sessão";
        OnIdle = ModeBox(true);
        OnIdle.AccessibleName = "Modo após inatividade";
        IdleMinutes = Theme.Number(AutoMode.MinIdleMinutes, AutoMode.MaxIdleMinutes);
        IdleMinutes.Value = AutoMode.DefaultIdleMinutes;
        IdleMinutes.AccessibleName = "Tempo de inatividade em minutos";
        OnSchedule = ModeBox(true);
        OnSchedule.AccessibleName = "Modo no horário agendado";
        ScheduleStartHour = Theme.Number(0, 23, width: 52);
        ScheduleStartHour.AccessibleName = "Hora de início do horário agendado";
        ScheduleStartMinute = Theme.Number(0, 59, width: 52);
        ScheduleStartMinute.AccessibleName = "Minuto de início do horário agendado";
        ScheduleEndHour = Theme.Number(0, 23, width: 52);
        ScheduleEndHour.AccessibleName = "Hora de fim do horário agendado";
        ScheduleEndMinute = Theme.Number(0, 59, width: 52);
        ScheduleEndMinute.AccessibleName = "Minuto de fim do horário agendado";
        OnBattery.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnBattery = ModeOf(OnBattery) });
        OnAc.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnAc = ModeOf(OnAc) });
        OnFullscreen.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnFullscreen = ModeOf(OnFullscreen) });
        OnExternalDisplay.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnExternalDisplay = ModeOf(OnExternalDisplay) });
        OnSessionLock.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnSessionLock = ModeOf(OnSessionLock) });
        OnIdle.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing)
            {
                if (ModeOf(OnIdle) is null)
                    ClearPendingNumericEdits(PendingNumericEdit.IdleMinutes);
                SyncAutomationControlStates();
            }
            ChangeRules(r => r with { OnIdle = ModeOf(OnIdle) });
        };
        IdleMinutes.ValueChanged += (_, _) =>
        {
            if (ModeOf(OnIdle) is not null)
                ScheduleNumericChange(PendingNumericEdit.IdleMinutes);
        };
        IdleMinutes.Leave += (_, _) => FlushPendingNumericChanges();
        OnSchedule.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing)
            {
                if (ModeOf(OnSchedule) is null)
                    ClearPendingNumericEdits(PendingNumericEdit.ScheduleStart | PendingNumericEdit.ScheduleEnd);
                SyncAutomationControlStates();
            }
            ChangeRules(r => r with { OnSchedule = ModeOf(OnSchedule) });
        };
        ScheduleStartHour.ValueChanged += (_, _) =>
        {
            if (ModeOf(OnSchedule) is not null)
                ScheduleNumericChange(PendingNumericEdit.ScheduleStart);
        };
        ScheduleStartMinute.ValueChanged += (_, _) =>
        {
            if (ModeOf(OnSchedule) is not null)
                ScheduleNumericChange(PendingNumericEdit.ScheduleStart);
        };
        ScheduleStartHour.Leave += (_, _) => FlushPendingNumericChanges();
        ScheduleStartMinute.Leave += (_, _) => FlushPendingNumericChanges();
        ScheduleEndHour.ValueChanged += (_, _) =>
        {
            if (ModeOf(OnSchedule) is not null)
                ScheduleNumericChange(PendingNumericEdit.ScheduleEnd);
        };
        ScheduleEndMinute.ValueChanged += (_, _) =>
        {
            if (ModeOf(OnSchedule) is not null)
                ScheduleNumericChange(PendingNumericEdit.ScheduleEnd);
        };
        ScheduleEndHour.Leave += (_, _) => FlushPendingNumericChanges();
        ScheduleEndMinute.Leave += (_, _) => FlushPendingNumericChanges();
        AddWrapRow(Theme.Caption("Na bateria:"), OnBattery, Theme.Caption("Na tomada:"), OnAc);
        AddWrapRow(Theme.Caption("Em tela cheia:"), OnFullscreen);
        AddWrapRow(Theme.Caption("Em monitor externo:"), OnExternalDisplay);
        AddWrapRow(Theme.Caption("Ao bloquear a sessão:"), OnSessionLock);
        AddWrapRow(Theme.Caption("Após inatividade:"), OnIdle, Theme.Caption("depois de"), IdleMinutes, Theme.Caption("min"));
        AddWrapRow(Theme.Caption("Horário agendado:"), OnSchedule, Theme.Caption("das"), ScheduleStartHour, Theme.Caption(":"), ScheduleStartMinute, Theme.Caption("às"), ScheduleEndHour, Theme.Caption(":"), ScheduleEndMinute);
        var scheduleDayControls = new Control[AutoMode.WeekDaysOrder.Length + 1];
        scheduleDayControls[0] = Theme.Caption("Dias:");
        for (int i = 0; i < AutoMode.WeekDaysOrder.Length; i++)
        {
            var day = AutoMode.WeekDaysOrder[i];
            var (shortLabel, accessibleLabel) = ScheduleDayLabels(day);
            var dayCheck = Theme.Check(shortLabel, @checked: true);
            dayCheck.Margin = new Padding(4, 6, 6, 2);
            dayCheck.AccessibleName = accessibleLabel;
            dayCheck.CheckedChanged += (_, _) => OnScheduleDaysChanged(dayCheck);
            ScheduleDayChecks[day] = dayCheck;
            scheduleDayControls[i + 1] = dayCheck;
        }
        AddWrapRow(scheduleDayControls);
        ScheduleStatus = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Theme.TempHot,
            Margin = new Padding(12, 2, 3, 2),
            Visible = false,
            AccessibleRole = AccessibleRole.StaticText,
        };
        _wrapLabels.Add(ScheduleStatus);
        _list.Controls.Add(ScheduleStatus);
        AddSubHeader("Regras por programa");
        Programs = new ListBox { Width = ProgramsMaxWidth, Height = ProgramsLogicalHeight, HorizontalScrollbar = true, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(12, 6, 3, 3), AccessibleName = "Regras por programa" };
        Theme.ApplyDarkExplorer(Programs);
        Programs.SelectedIndexChanged += (_, _) => SyncProgramButtons();
        Programs.DoubleClick += (_, _) => LoadSelectedProgramForEdit();
        Programs.MouseMove += (_, e) => UpdateProgramToolTipAt(Programs.IndexFromPoint(e.Location));
        Programs.MouseLeave += (_, _) => UpdateProgramToolTipAt(-1);
        Programs.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                LoadSelectedProgramForEdit();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Delete)
            {
                RemoveProgram();
            }
            else if (e.Alt && e.KeyCode == Keys.Up)
            {
                MoveProgram(-1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Down)
            {
                MoveProgram(1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        ProgramsEmptyState = new Label
        {
            AutoSize = false,
            Width = ProgramsMaxWidth,
            Height = ProgramsLogicalHeight,
            BackColor = Theme.Raised,
            ForeColor = Theme.Muted,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "Nenhuma regra por programa configurada.",
            Margin = new Padding(12, 6, 3, 3),
            Visible = false,
            AccessibleName = "Nenhuma regra por programa configurada",
        };
        _list.Controls.Add(Programs);
        _list.Controls.Add(ProgramsEmptyState);
        void HandleProgramEditorEscape(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && _editingProgramIndex is not null)
            {
                CancelProgramEdit();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        ProgramName = new DarkCombo { Width = ProgramNameMaxWidth, BackColor = Theme.Border, ForeColor = Theme.Fg, FlatStyle = FlatStyle.Flat, Margin = new Padding(12, 6, 4, 3), AccessibleName = "Nome do programa" };
        Theme.ApplyDarkComboBox(ProgramName);
        ProgramName.DropDown += (_, _) => FillRunning();
        ProgramName.TextChanged += (_, _) => SyncProgramButtons();
        ProgramName.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                AddProgram();
                e.SuppressKeyPress = true;
            }
            else
            {
                HandleProgramEditorEscape(ProgramName, e);
            }
        };
        ProgramMode = ModeBox(true);
        ProgramMode.AccessibleName = "Modo para o programa";
        Select(ProgramMode, "Frio", includeNone: true);
        ProgramMode.SelectedIndexChanged += (_, _) => SyncProgramButtons();
        ProgramMode.KeyDown += HandleProgramEditorEscape;
        ProgramRefreshRate = new DarkCombo
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = RefreshRateBoxMaxWidth,
            BackColor = Theme.Border,
            ForeColor = Theme.Fg,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(4, 6, 8, 3),
            AccessibleName = "Taxa de atualização para o programa",
        };
        Theme.ApplyDarkComboBox(ProgramRefreshRate);
        SyncProgramRefreshRateOptions(selectedSpec: null);
        ProgramRefreshRate.SelectedIndexChanged += (_, _) => SyncProgramButtons();
        ProgramRefreshRate.KeyDown += HandleProgramEditorEscape;
        ProgramKeepAwake = Theme.Check("Manter acordado");
        ProgramKeepAwake.Margin = new Padding(12, 4, 8, 3);
        ProgramKeepAwake.KeyDown += HandleProgramEditorEscape;
        ProgramKeepScreenOn = Theme.Check("Manter tela ligada");
        ProgramKeepScreenOn.Margin = new Padding(4, 4, 4, 3);
        ProgramKeepScreenOn.Enabled = false;
        ProgramKeepScreenOn.KeyDown += HandleProgramEditorEscape;
        ProgramKeepAwake.CheckedChanged += (_, _) =>
        {
            ProgramKeepScreenOn.Enabled = AutoOn.Checked && ProgramKeepAwake.Checked;
            if (!ProgramKeepAwake.Checked) ProgramKeepScreenOn.Checked = false;
            SyncProgramButtons();
        };
        ProgramAdd = Theme.Button("Adicionar");
        ProgramAdd.AccessibleName = "Adicionar regra do programa";
        ProgramAdd.Click += (_, _) => AddProgram();
        ProgramCancel = Theme.Button("Cancelar");
        ProgramCancel.AccessibleName = "Cancelar edição da regra";
        ProgramCancel.Visible = false;
        ProgramCancel.Click += (_, _) => CancelProgramEdit();
        ProgramEdit = Theme.Button("Editar");
        ProgramEdit.AccessibleName = "Editar regra selecionada";
        ProgramEdit.Click += (_, _) => LoadSelectedProgramForEdit();
        ProgramRemove = Theme.Button("Remover");
        ProgramRemove.Click += (_, _) => RemoveProgram();
        ProgramMoveUp = Theme.Button("Subir");
        ProgramMoveUp.AccessibleName = "Subir prioridade do programa";
        ProgramMoveUp.Click += (_, _) => MoveProgram(-1);
        ProgramMoveDown = Theme.Button("Descer");
        ProgramMoveDown.AccessibleName = "Descer prioridade do programa";
        ProgramMoveDown.Click += (_, _) => MoveProgram(1);
        AddWrapRow(ProgramName, Theme.Caption("→"), ProgramMode, ProgramAdd, ProgramCancel, ProgramEdit, ProgramRemove, ProgramMoveUp, ProgramMoveDown);
        AddWrapRow(Theme.Caption("Taxa:"), ProgramRefreshRate, ProgramKeepAwake, ProgramKeepScreenOn);
        ProgramStatus = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 2, 3, 2),
            Visible = false,
        };
        _wrapLabels.Add(ProgramStatus);
        _list.Controls.Add(ProgramStatus);
        AddNote("Programa aberto vence tomada/bateria; o primeiro da lista vale. Escreva o nome do .exe ou abra a lista para escolher um processo aberto. Trocar o modo à mão vale até as regras pedirem outro.");
        AddSubHeader("Taxa de atualização");
        AutoRefreshRate = AddCheck("Trocar taxa da tela automaticamente (60 Hz na bateria, máxima na tomada)");
        AutoRefreshRate.CheckedChanged += (_, _) => Change(s => s with { AutoRefreshRate = AutoRefreshRate.Checked });
        RefreshRateStatus = AddNote("Usa 60 Hz na bateria e a taxa máxima na tomada. Trocar à mão no painel rápido vale até a energia mudar.");
        AddSubHeader("Brilho da tela");
        AutoBrightness = AddCheck("Ajustar brilho da tela interna automaticamente");
        AutoBrightness.CheckedChanged += (_, _) =>
        {
            if (!_syncing) SyncAutomationControlStates();
            Change(s => s with { AutoBrightness = AutoBrightness.Checked });
        };
        AutoBrightnessBattery = Theme.Number(DisplayService.MinBrightnessPercent, DisplayService.MaxBrightnessPercent);
        AutoBrightnessBattery.AccessibleName = "Brilho na bateria em porcentagem";
        AutoBrightnessAc = Theme.Number(DisplayService.MinBrightnessPercent, DisplayService.MaxBrightnessPercent);
        AutoBrightnessAc.AccessibleName = "Brilho na tomada em porcentagem";
        AutoBrightnessBattery.ValueChanged += (_, _) => ScheduleNumericChange(PendingNumericEdit.AutoBrightnessBattery);
        AutoBrightnessAc.ValueChanged += (_, _) => ScheduleNumericChange(PendingNumericEdit.AutoBrightnessAc);
        AutoBrightnessBattery.Leave += (_, _) => FlushPendingNumericChanges();
        AutoBrightnessAc.Leave += (_, _) => FlushPendingNumericChanges();
        AddWrapRow(
            Theme.Caption("Na bateria:"), AutoBrightnessBattery, Theme.Caption("%"),
            Theme.Caption("Na tomada:"), AutoBrightnessAc, Theme.Caption("%"));
        BrightnessStatus = AddNote(FormatBrightnessStatus(null, _shown.AutoBrightnessBattery, _shown.AutoBrightnessAc, probed: false));
        AddSubHeader("Modo tampa fechada");
        AutoClamshell = AddCheck("Modo tampa fechada automático (monitor externo na tomada)");
        AutoClamshell.CheckedChanged += (_, _) => Change(s => s with { AutoClamshell = AutoClamshell.Checked });
        ClamshellStatus = AddNote("Quando há monitor externo ativo e o notebook está na tomada, fechar a tampa não suspende. Só altera a tomada; na bateria segue o padrão do Windows.");
        AddSeparator();

        var historyHeader = Theme.Header("Histórico", _fonts);
        _sectionHeaders[SettingsSection.System] = historyHeader;
        _list.Controls.Add(historyHeader);
        History = AddCheck("Gravar o histórico (um minuto por linha, 30 dias)");
        History.CheckedChanged += (_, _) => Change(s => s with { History = History.Checked });
        AddNote("Arquivos CSV em %AppData%\\ThermoBook\\historico, um por dia. Abrem direto no Excel.");
        AddSubHeader("Leitura dos sensores");
        SensorPollIntervalMs = Theme.Number(SettingsStore.MinSensorPollIntervalMs, SettingsStore.MaxSensorPollIntervalMs);
        SensorPollIntervalMs.Increment = 100;
        SensorPollIntervalMs.Width = 76;
        SensorPollIntervalMs.Value = SettingsStore.DefaultSensorPollIntervalMs;
        SensorPollIntervalMs.AccessibleName = "Intervalo de leitura dos sensores em milissegundos";
        SensorPollIntervalMs.ValueChanged += (_, _) => ScheduleNumericChange(PendingNumericEdit.SensorPollIntervalMs);
        SensorPollIntervalMs.Leave += (_, _) => FlushPendingNumericChanges();
        SensorPollIntervalReset = Theme.Button("Restaurar padrão");
        SensorPollIntervalReset.AccessibleName = "Restaurar intervalo padrão dos sensores (1000 ms)";
        SensorPollIntervalReset.Click += (_, _) => ResetSensorPollInterval();
        AddWrapRow(Theme.Caption("Intervalo de leitura ativa:"), SensorPollIntervalMs, Theme.Caption("ms"), SensorPollIntervalReset);
        AddNote("Intervalo entre leituras de temperatura, CPU, GPU, disco e rede quando a pílula ou o painel estão visíveis (200 a 30.000 ms; padrão: 1.000 ms). Valores menores aumentam o uso de CPU em segundo plano.");
        AddSeparator();

        _list.Controls.Add(Theme.Header("Atualizações", _fonts));
        CheckUpdates = AddCheck("Procurar versão nova ao abrir e uma vez por dia");
        CheckUpdates.CheckedChanged += (_, _) => Change(s => s with { CheckUpdates = CheckUpdates.Checked });
        UpdateBeta = AddCheck("Receber também versões beta (pré-lançamento)");
        UpdateBeta.CheckedChanged += (_, _) => Change(s => s with { UpdateBeta = UpdateBeta.Checked });
        UpdateStatus = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.Muted, Margin = new Padding(12, 4, 3, 2) };
        _wrapLabels.Add(UpdateStatus);
        UpdateProgress = new UpdateProgressBar
        {
            Width = UpdateProgressMaxWidth,
            Height = 3,
            Margin = new Padding(12, 2, 3, 4),
            Visible = false,
            AccessibleName = "Progresso do download da atualização",
        };
        CheckNow = Theme.Button("Verificar agora");
        CheckNow.Click += (_, _) => checkUpdate?.Invoke();
        UpdateNow = Theme.Button("Atualizar agora");
        UpdateNow.Click += (_, _) => installUpdate?.Invoke();
        _list.Controls.AddRange([UpdateStatus, UpdateProgress]);
        AddWrapRow(CheckNow, UpdateNow);
        AddNote("Só consulta a página de Releases do GitHub, sem enviar dado seu. Nada é baixado sem o seu clique; o instalador é conferido pelo SHA-256 da Release.");
        ShowUpdate(UpdateUiState.Idle());
        AddSeparator();

        _list.Controls.Add(Theme.Header("Inicialização", _fonts));
        Startup = AddCheck("Iniciar com o Windows");
        Startup.CheckedChanged += (_, _) => { if (!_syncing) setStartup(Startup.Checked); };
        AddSeparator();

        _list.Controls.Add(Theme.Header("Backup e restauração", _fonts));
        ExportSettings = Theme.Button("Exportar configurações...");
        ExportSettings.AccessibleName = "Exportar configurações";
        ExportSettings.Click += (_, _) => ExportSettingsClick();
        ImportSettings = Theme.Button("Importar configurações...");
        ImportSettings.AccessibleName = "Importar configurações";
        ImportSettings.Click += (_, _) => ImportSettingsClick();
        AddWrapRow(ExportSettings, ImportSettings);
        BackupStatus = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 4, 3, 2),
            Visible = false,
            AccessibleName = "Status do backup e restauração",
        };
        _wrapLabels.Add(BackupStatus);
        _list.Controls.Add(BackupStatus);
        AddNote("Salva perfis personalizados, modo automático, atalhos e alertas em um arquivo JSON portável. Snapshots desta máquina (energia, registro e posição da pílula) são preservados ao importar.");
        AddSeparator();

        var diagnosticsHeader = Theme.Header("Diagnóstico e logs", _fonts);
        _sectionHeaders[SettingsSection.Diagnostics] = diagnosticsHeader;
        _list.Controls.Add(diagnosticsHeader);
        DiagnosticsSummary = new Label
        {
            Text = "Verificando alinhamento do plano de energia...",
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 4, 3, 2),
            AccessibleName = "Resumo de alinhamento do plano de energia",
        };
        _wrapLabels.Add(DiagnosticsSummary);
        _list.Controls.Add(DiagnosticsSummary);

        DiagnosticsDriftCard = new Panel
        {
            BackColor = Theme.Raised,
            Padding = new Padding(12, 10, 12, 10),
            Margin = new Padding(12, 6, 3, 6),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            AccessibleName = "Diferenças detectadas no plano de energia",
        };
        var driftLayout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Raised,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        DiagnosticsDriftTable = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Raised,
            Margin = new Padding(0, 0, 0, 4),
            Padding = Padding.Empty,
            AccessibleName = "Tabela de diferenças do plano de energia",
        };
        DiagnosticsDriftTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44f));
        DiagnosticsDriftTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));
        DiagnosticsDriftTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));
        DiagnosticsDriftNote = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            ForeColor = Theme.Muted,
            BackColor = Theme.Raised,
            Margin = new Padding(0, 4, 0, 6),
            Visible = false,
            AccessibleName = "Observação sobre reaplicação do modo",
        };
        ReapplyDiagnosticsMode = Theme.Button("Reaplicar modo");
        Theme.Highlight(ReapplyDiagnosticsMode, true);
        ReapplyDiagnosticsMode.Margin = new Padding(0, 4, 0, 0);
        ReapplyDiagnosticsMode.AccessibleName = "Reaplicar modo de energia";
        ReapplyDiagnosticsMode.Visible = false;
        ReapplyDiagnosticsMode.Click += (_, _) => ReapplyDiagnosticsModeClick();
        driftLayout.Controls.AddRange([DiagnosticsDriftTable, DiagnosticsDriftNote, ReapplyDiagnosticsMode]);
        DiagnosticsDriftCard.Controls.Add(driftLayout);
        _list.Controls.Add(DiagnosticsDriftCard);

        CopyDiagnostics = Theme.Button("Copiar diagnóstico");
        CopyDiagnostics.AccessibleName = "Copiar diagnóstico";
        CopyDiagnostics.Click += (_, _) => CopyDiagnosticsClick();
        ExportDiagnostics = Theme.Button("Exportar relatório...");
        ExportDiagnostics.AccessibleName = "Exportar relatório";
        ExportDiagnostics.Click += (_, _) => ExportDiagnosticsClick();
        OpenLogsFolder = Theme.Button("Abrir pasta de logs");
        OpenLogsFolder.AccessibleName = "Abrir pasta de logs";
        OpenLogsFolder.Click += (_, _) => OpenLogsFolderClick();
        AddWrapRow(CopyDiagnostics, ExportDiagnostics, OpenLogsFolder);
        DiagnosticsStatus = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 4, 3, 2),
            Visible = false,
            AccessibleName = "Status do diagnóstico e logs",
        };
        _wrapLabels.Add(DiagnosticsStatus);
        _list.Controls.Add(DiagnosticsStatus);
        AddNote("Inclui leituras atuais dos sensores, tabela de energia e as últimas 80 linhas do registro (até 2.000 linhas salvas em disco).");

        _list.SizeChanged += (_, _) => UpdateWrap();
        VisibleChanged += (_, _) =>
        {
            if (Visible) UpdateWrap();
            else
            {
                FlushPendingNumericChanges();
                SetCaptureActive(false);
            }
        };

        Controls.Add(_list);
        Controls.Add(_jumpBarBorder);
        Controls.Add(_jumpBar);
        UpdateJumpBarHighlights();
        SyncAutomationControlStates();
        ResumeLayout();
        UpdateWrap();
    }

    protected override void OnUpdateListWrap(int viewportW, int listPaddingH)
    {
        int programsMax = Theme.Scale(ProgramsMaxWidth, _currentDpi);
        int progressMax = Theme.Scale(UpdateProgressMaxWidth, _currentDpi);
        _optionalHotkeysPanel.MaximumSize = new Size(ComputeWrapWidth(viewportW, listPaddingH, _optionalHotkeysPanel.Margin.Horizontal), 0);
        Programs.Width = Math.Min(programsMax, ComputeWrapWidth(viewportW, listPaddingH, Programs.Margin.Horizontal));
        Programs.Height = Theme.Scale(ProgramsLogicalHeight, _currentDpi);
        ProgramsEmptyState.Width = Programs.Width;
        ProgramsEmptyState.Height = Programs.Height;
        UpdateProgramsHorizontalExtent();
        UpdateProgress.Width = Math.Min(progressMax, ComputeWrapWidth(viewportW, listPaddingH, UpdateProgress.Margin.Horizontal));
        foreach (var binding in _hotkeyBindings)
            ClampRowInputWidth(binding.Input, HotkeyInputMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(ProgramName, ProgramNameMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnBattery, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnAc, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnFullscreen, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnExternalDisplay, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnSessionLock, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnIdle, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(OnSchedule, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(ProgramMode, ModeBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(ProgramRefreshRate, RefreshRateBoxMaxWidth, viewportW, listPaddingH);
        ClampRowInputWidth(NetworkAdapter, NetworkAdapterMaxWidth, viewportW, listPaddingH);
        int driftCardW = ComputeWrapWidth(viewportW, listPaddingH, DiagnosticsDriftCard.Margin.Horizontal);
        int driftInnerW = Math.Max(120, driftCardW - DiagnosticsDriftCard.Padding.Horizontal);
        DiagnosticsDriftCard.MaximumSize = new Size(driftCardW, 0);
        DiagnosticsDriftTable.Width = driftInnerW;
        DiagnosticsDriftTable.MaximumSize = new Size(driftInnerW, 0);
        DiagnosticsDriftNote.MaximumSize = new Size(driftInnerW, 0);
        foreach (var sep in _separators)
            sep.Width = ComputeWrapWidth(viewportW, listPaddingH, sep.Margin.Horizontal);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            FlushPendingNumericChanges();
            _disposed = true;
            _numericDebounceTimer.Tick -= OnNumericDebounceTick;
            _numericDebounceTimer.Stop();
            _numericDebounceTimer.Dispose();
            SetCaptureActive(false);
        }
        base.Dispose(disposing);
        if (!disposing) return;
        _tip.Dispose();
    }

    /// <summary>Mostra as configurações salvas sem disparar mudanças, mantendo conflitos persistentes visíveis inline.</summary>
    public void Show(Settings s, bool startup, IReadOnlyDictionary<TrayApp.HotkeyAction, HotkeySlotState>? hotkeyStates = null)
    {
        _syncing = true;
        try
        {
            _shown = s;
            Pill.Checked = s.ShowPill;
            SyncPillMetricChecks(s.PillMetrics);
            PillLockPosition.Checked = s.PillLockPosition;
            PillClickThrough.Checked = s.PillClickThrough;
            PillClickThroughNote.Text = FormatPillClickThroughNote(
                TrayApp.ActiveShortcutText(s, TrayApp.HotkeyAction.TogglePillClickThrough, hotkeyStates));
            if ((_pendingNumericEdits & PendingNumericEdit.PillOpacity) == 0)
                PillOpacity.Value = Math.Clamp(SettingsStore.ClampPillOpacity(s.PillOpacityPercent), PillOpacity.Minimum, PillOpacity.Maximum);
            SyncPillOpacityPresetButtons();
            ModeOsd.Checked = s.ShowModeOsd;
            RefreshNetworkAdapters(s.NetworkAdapter);
            AutoCool.Checked = s.AutoCool;
            History.Checked = s.History;
            CheckUpdates.Checked = s.CheckUpdates;
            UpdateBeta.Checked = s.UpdateBeta;
            Startup.Checked = startup;
            var rules = s.Auto ?? AutoRules.Default;
            AutoOn.Checked = rules.Enabled;
            AutoRefreshRate.Checked = s.AutoRefreshRate;
            AutoBrightness.Checked = s.AutoBrightness;
            if ((_pendingNumericEdits & PendingNumericEdit.AutoBrightnessBattery) == 0)
                AutoBrightnessBattery.Value = Math.Clamp(s.AutoBrightnessBattery, AutoBrightnessBattery.Minimum, AutoBrightnessBattery.Maximum);
            if ((_pendingNumericEdits & PendingNumericEdit.AutoBrightnessAc) == 0)
                AutoBrightnessAc.Value = Math.Clamp(s.AutoBrightnessAc, AutoBrightnessAc.Minimum, AutoBrightnessAc.Maximum);
            UpdateBrightnessStatusPreview();
            AutoClamshell.Checked = s.AutoClamshell;
            var allModes = PowerService.AllModes(s.CustomProfiles);
            SyncModeBox(OnBattery, includeNone: true, allModes, rules.OnBattery);
            SyncModeBox(OnAc, includeNone: true, allModes, rules.OnAc);
            SyncModeBox(OnFullscreen, includeNone: true, allModes, rules.OnFullscreen);
            SyncModeBox(OnExternalDisplay, includeNone: true, allModes, rules.OnExternalDisplay);
            SyncModeBox(OnSessionLock, includeNone: true, allModes, rules.OnSessionLock);
            SyncModeBox(OnIdle, includeNone: true, allModes, rules.OnIdle);
            if ((_pendingNumericEdits & PendingNumericEdit.IdleMinutes) == 0)
                IdleMinutes.Value = Math.Clamp(AutoMode.ClampIdleMinutes(rules.IdleMinutes), IdleMinutes.Minimum, IdleMinutes.Maximum);
            SyncModeBox(OnSchedule, includeNone: true, allModes, rules.OnSchedule);
            if ((_pendingNumericEdits & PendingNumericEdit.ScheduleStart) == 0)
            {
                var start = AutoMode.TryParseScheduleTime(rules.ScheduleStart, out var parsedStart)
                    ? parsedStart
                    : TimeOnly.ParseExact(AutoMode.DefaultScheduleStart, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                ScheduleStartHour.Value = start.Hour;
                ScheduleStartMinute.Value = start.Minute;
            }
            if ((_pendingNumericEdits & PendingNumericEdit.ScheduleEnd) == 0)
            {
                var end = AutoMode.TryParseScheduleTime(rules.ScheduleEnd, out var parsedEnd)
                    ? parsedEnd
                    : TimeOnly.ParseExact(AutoMode.DefaultScheduleEnd, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                ScheduleEndHour.Value = end.Hour;
                ScheduleEndMinute.Value = end.Minute;
            }
            SyncScheduleDayChecks(rules.ScheduleDays);
            SyncModeBox(ProgramMode, includeNone: true, allModes, ProgramMode.SelectedItem as string ?? "Frio");
            Programs.Items.Clear();
            foreach (var p in rules.Programs ?? []) Programs.Items.Add(FormatProgramRule(p));
            bool hasPrograms = Programs.Items.Count > 0;
            Programs.Visible = hasPrograms;
            ProgramsEmptyState.Visible = !hasPrograms;
            if (_editingProgramIndex is int editIdx)
            {
                var nextPrograms = rules.Programs;
                if (nextPrograms is null
                    || editIdx < 0
                    || editIdx >= nextPrograms.Count
                    || !Equals(nextPrograms[editIdx], _editingProgramRule))
                {
                    _editingProgramIndex = null;
                    _editingProgramRule = null;
                    SetProgramStatus(null);
                }
            }
            UpdateProgramsHorizontalExtent();
            if ((_pendingNumericEdits & PendingNumericEdit.AlertCelsius) == 0)
                AlertCelsius.Value = Math.Clamp((decimal)s.AlertCelsius, AlertCelsius.Minimum, AlertCelsius.Maximum);
            if ((_pendingNumericEdits & PendingNumericEdit.AlertSeconds) == 0)
                AlertSeconds.Value = Math.Clamp(s.AlertSeconds, AlertSeconds.Minimum, AlertSeconds.Maximum);
            GpuAlertEnabled.Checked = s.GpuAlertCelsius is not null;
            GpuAlertCelsius.Enabled = GpuAlertEnabled.Checked;
            if ((_pendingNumericEdits & PendingNumericEdit.GpuAlertCelsius) == 0)
                GpuAlertCelsius.Value = Math.Clamp((decimal)(s.GpuAlertCelsius ?? SettingsStore.DefaultGpuAlertCelsius), GpuAlertCelsius.Minimum, GpuAlertCelsius.Maximum);
            RamAlertEnabled.Checked = s.RamAlertPercent is not null;
            RamAlertPercent.Enabled = RamAlertEnabled.Checked;
            if ((_pendingNumericEdits & PendingNumericEdit.RamAlertPercent) == 0)
                RamAlertPercent.Value = Math.Clamp(s.RamAlertPercent ?? SettingsStore.DefaultRamAlertPercent, RamAlertPercent.Minimum, RamAlertPercent.Maximum);
            LowBatteryAlertEnabled.Checked = s.LowBatteryAlertPercent is not null;
            LowBatteryAlertPercent.Enabled = LowBatteryAlertEnabled.Checked;
            if ((_pendingNumericEdits & PendingNumericEdit.LowBatteryAlertPercent) == 0)
                LowBatteryAlertPercent.Value = Math.Clamp(s.LowBatteryAlertPercent ?? SettingsStore.DefaultLowBatteryAlertPercent, LowBatteryAlertPercent.Minimum, LowBatteryAlertPercent.Maximum);
            if ((_pendingNumericEdits & PendingNumericEdit.SensorPollIntervalMs) == 0)
                SensorPollIntervalMs.Value = Math.Clamp(
                    SettingsStore.ClampSensorPollIntervalMs(s.SensorPollIntervalMs),
                    SensorPollIntervalMs.Minimum,
                    SensorPollIntervalMs.Maximum);
            bool hasOptionalHotkeyError = false;
            foreach (var binding in _hotkeyBindings)
            {
                if (!binding.Input.Focused)
                    binding.Input.Text = binding.Get(s) ?? "";

                if (hotkeyStates is not null
                    && hotkeyStates.TryGetValue(binding.Action, out var slotState)
                    && slotState.IsError
                    && !string.IsNullOrWhiteSpace(slotState.Message))
                {
                    binding.HasPersistentError = true;
                    SetHotkeyStatus(binding, slotState.Message, isError: true);
                    if (binding.IsOptional)
                        hasOptionalHotkeyError = true;
                }
                else
                {
                    binding.HasPersistentError = false;
                    if (!binding.Input.Focused && binding.HasError)
                        SetHotkeyStatus(binding, "", isError: false);
                }
            }
            if (hasOptionalHotkeyError)
                SetOptionalHotkeysExpanded(true);
            else
                SyncOptionalHotkeysToggle();
            SyncAutomationControlStates();
        }
        finally { _syncing = false; }
    }

    /// <summary>Atualiza a nota de status da taxa de atualização conforme o monitor atual.</summary>
    public void ShowRefreshRate(RefreshRateInfo? info)
    {
        RefreshRateStatus.Text = FormatRefreshRateStatus(info);
        _supportedRefreshRates = info?.SupportedRates ?? [];
        SyncProgramRefreshRateOptions(SelectedProgramRefreshRate());
    }

    internal static string FormatRefreshRateStatus(RefreshRateInfo? info)
    {
        if (info is not { } rates)
            return "Não foi possível ler a taxa de atualização do monitor atual.";
        if (!rates.CanToggle)
            return $"O monitor atual só suporta {rates.CurrentHz} Hz nesta resolução; nenhuma troca será feita.";
        return $"Monitor atual: {rates.CurrentHz} Hz (alterna entre {rates.LowHz} Hz na bateria e {rates.HighHz} Hz na tomada). Trocar à mão no painel rápido vale até a energia mudar.";
    }

    /// <summary>Atualiza a nota de status do brilho automático conforme o painel interno lido via WMI.</summary>
    public void ShowBrightnessStatus(BrightnessInfo? info)
    {
        _brightnessProbed = true;
        _brightnessInfo = info;
        UpdateBrightnessStatusPreview();
        SyncAutomationControlStates();
    }

    internal static string FormatBrightnessStatus(BrightnessInfo? info, int batteryPercent, int acPercent, bool probed = true) =>
        DisplayService.FormatBrightnessStatus(info, batteryPercent, acPercent, probed);

    /// <summary>Atualiza a nota de status em tempo real do modo tampa fechada automático.</summary>
    public void ShowClamshellStatus(ClamshellStatus status) =>
        ClamshellStatus.Text = FormatClamshellStatus(status);

    internal static string FormatClamshellStatus(ClamshellStatus status) =>
        ClamshellMode.FormatStatus(status);

    /// <summary>Mostra o estado atual da verificação/download de atualização e ajusta os botões inline.</summary>
    public void ShowUpdate(UpdateUiState state, bool installing = false)
    {
        switch (state.Kind)
        {
            case UpdateUiKind.Disabled:
                ApplyUpdateControls("Verificação automática desativada.", checkEnabled: !installing);
                break;

            case UpdateUiKind.Idle:
                ApplyUpdateControls("Ainda não verificado.", checkEnabled: !installing);
                break;

            case UpdateUiKind.Checking:
                ApplyUpdateControls("Verificando atualizações...", checkEnabled: false);
                break;

            case UpdateUiKind.UpToDate:
                ApplyUpdateControls(FormatUpToDate(state.CurrentVersion, state.CheckedAt), checkEnabled: !installing);
                break;

            case UpdateUiKind.Available:
                ApplyUpdateControls(
                    state.Info is { } available
                        ? $"Versão {available.Version} disponível."
                        : "Nova versão disponível.",
                    checkEnabled: !installing,
                    statusColor: Theme.Accent,
                    updateVisible: true,
                    updateEnabled: !installing);
                break;

            case UpdateUiKind.CheckFailed:
                ApplyFailure("Não foi possível verificar atualizações.", checkText: "Tentar novamente");
                break;

            case UpdateUiKind.Downloading:
                int pct = Math.Clamp(state.ProgressPercent ?? 0, 0, 100);
                ApplyUpdateControls(
                    state.Info is { } downloading
                        ? $"Versão {downloading.Version} disponível · Baixando atualização... {pct}%"
                        : $"Baixando atualização... {pct}%",
                    checkEnabled: false,
                    statusColor: Theme.Accent,
                    progressVisible: true,
                    progressPercent: pct,
                    updateText: $"Baixando {pct}%...",
                    updateVisible: true);
                break;

            case UpdateUiKind.InstallFailed:
                ApplyFailure("Não foi possível instalar a atualização.");
                break;
        }

        void ApplyFailure(string fallbackText, string checkText = "Verificar agora") =>
            ApplyUpdateControls(
                string.IsNullOrWhiteSpace(state.Error) ? fallbackText : state.Error,
                checkEnabled: !installing,
                statusColor: Theme.TempHot,
                checkText: checkText,
                updateVisible: state.Info is not null,
                updateEnabled: state.Info is not null && !installing);
    }

    private void ApplyUpdateControls(
        string statusText,
        bool checkEnabled,
        Color? statusColor = null,
        bool progressVisible = false,
        int progressPercent = 0,
        string checkText = "Verificar agora",
        string updateText = "Atualizar agora",
        bool updateVisible = false,
        bool updateEnabled = false)
    {
        UpdateStatus.Text = statusText;
        UpdateStatus.ForeColor = statusColor ?? Theme.Muted;
        if (progressVisible)
        {
            UpdateProgress.Percent = progressPercent;
            UpdateProgress.Visible = true;
        }
        else
        {
            UpdateProgress.Visible = false;
            UpdateProgress.Percent = progressPercent;
        }
        CheckNow.Text = checkText;
        CheckNow.Enabled = checkEnabled;
        UpdateNow.Text = updateText;
        UpdateNow.Visible = updateVisible;
        UpdateNow.Enabled = updateEnabled;
    }

    private static string FormatUpToDate(string? currentVersion, DateTime? checkedAt)
    {
        string? cleanVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? null
            : AppVersion.Parse(currentVersion)?.ToString() ?? currentVersion.Trim();
        string baseText = cleanVersion is not null
            ? $"Versão {cleanVersion} está em dia"
            : "Você está na versão mais recente";
        if (checkedAt is not { } at) return baseText + ".";
        string when = at.Date == DateTime.Today
            ? $"verificado às {at:HH:mm}"
            : $"verificado em {at:dd/MM} às {at:HH:mm}";
        return $"{baseText} ({when}).";
    }

    /// <summary>Barra de progresso fina (3 px) em <see cref="Theme.Accent"/> sobre trilho escuro para o download inline.</summary>
    internal sealed class UpdateProgressBar : Control
    {
        private int _percent;

        public UpdateProgressBar()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Percent
        {
            get => _percent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (_percent == clamped) return;
                _percent = clamped;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new UpdateProgressBarAccessibleObject(this);

        protected override void OnPaint(PaintEventArgs e)
        {
            using var track = new SolidBrush(Theme.Border);
            e.Graphics.FillRectangle(track, ClientRectangle);
            if (_percent <= 0 || Width <= 0 || Height <= 0) return;
            int fillWidth = (int)Math.Round(Width * (_percent / 100.0));
            if (fillWidth <= 0) return;
            using var fill = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(fill, new Rectangle(0, 0, fillWidth, Height));
        }

        private sealed class UpdateProgressBarAccessibleObject(UpdateProgressBar owner) : ControlAccessibleObject(owner)
        {
            public override string? Value => $"{owner._percent}%";
        }
    }

    private void Change(Func<Settings, Settings> edit)
    {
        if (!_syncing) _change(edit);
    }

    private void ScheduleNumericChange(PendingNumericEdit field)
    {
        if (_syncing || _disposed || IsDisposed) return;
        _pendingNumericEdits |= field;
        if ((field & (PendingNumericEdit.AutoBrightnessBattery | PendingNumericEdit.AutoBrightnessAc)) != 0)
            UpdateBrightnessStatusPreview();
        if ((field & (PendingNumericEdit.ScheduleStart | PendingNumericEdit.ScheduleEnd)) != 0)
            UpdateScheduleStatus();
        _numericDebounceTimer.Stop();
        _numericDebounceTimer.Start();
    }

    private void ClearPendingNumericEdits(PendingNumericEdit fields)
    {
        _pendingNumericEdits &= ~fields;
        if (_pendingNumericEdits == PendingNumericEdit.None && !_disposed)
            _numericDebounceTimer.Stop();
    }

    private int EffectiveBrightnessBattery() =>
        (_pendingNumericEdits & PendingNumericEdit.AutoBrightnessBattery) != 0
            ? (int)AutoBrightnessBattery.Value
            : _shown.AutoBrightnessBattery;

    private int EffectiveBrightnessAc() =>
        (_pendingNumericEdits & PendingNumericEdit.AutoBrightnessAc) != 0
            ? (int)AutoBrightnessAc.Value
            : _shown.AutoBrightnessAc;

    private void UpdateBrightnessStatusPreview() =>
        BrightnessStatus.Text = FormatBrightnessStatus(_brightnessInfo, EffectiveBrightnessBattery(), EffectiveBrightnessAc(), _brightnessProbed);

    internal static string FormatPillClickThroughNote(string? shortcut) =>
        string.IsNullOrWhiteSpace(shortcut)
            ? "Quando ativo, cliques atravessam a pílula para a janela de baixo. Para desativar, use o menu da bandeja (Preferências), esta aba ou configure o atalho opcional abaixo."
            : $"Quando ativo, cliques atravessam a pílula para a janela de baixo. Para desativar, use o atalho {shortcut}, o menu da bandeja (Preferências) ou esta aba.";

    internal void JumpToSection(SettingsSection section)
    {
        ActiveSection = section;
        UpdateJumpBarHighlights();
        if (!_sectionHeaders.TryGetValue(section, out var header)) return;
        _list.PerformLayout();
        int targetY = Math.Max(0, header.Top - _list.AutoScrollPosition.Y - _list.Padding.Top - header.Margin.Top);
        _list.AutoScrollPosition = new Point(0, targetY);
    }

    private void UpdateJumpBarHighlights()
    {
        foreach (var (section, button) in SectionJumpButtons)
            Theme.Highlight(button, section == ActiveSection);
    }

    internal static string FormatOptionalHotkeysToggleText(bool expanded, int configured, int total) =>
        expanded
            ? $"Ocultar atalhos opcionais ({configured}/{total} configurados) ▾"
            : $"Mais atalhos opcionais ({configured}/{total} configurados) ▸";

    internal void SetOptionalHotkeysExpanded(bool expanded)
    {
        bool changed = _optionalHotkeysExpanded != expanded;
        _optionalHotkeysExpanded = expanded;
        _optionalHotkeysPanel.Visible = expanded;
        SyncOptionalHotkeysToggle();
        if (changed)
            UpdateWrap(force: true);
    }

    private void SyncOptionalHotkeysToggle()
    {
        int configured = 0;
        foreach (var binding in _optionalHotkeyBindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.Get(_shown)))
                configured++;
        }
        int total = _optionalHotkeyBindings.Length;
        OptionalHotkeysToggle.Text = FormatOptionalHotkeysToggleText(_optionalHotkeysExpanded, configured, total);
        OptionalHotkeysToggle.AccessibleName = _optionalHotkeysExpanded
            ? $"Ocultar atalhos opcionais ({configured} de {total} configurados)"
            : $"Mostrar mais atalhos opcionais ({configured} de {total} configurados)";
    }

    private void SyncPillOpacityPresetButtons()
    {
        int current = (int)PillOpacity.Value;
        foreach (var (preset, button) in PillOpacityPresetButtons)
        {
            bool selected = preset == current;
            Theme.Highlight(button, selected);
            string baseAccessibleName = $"Definir opacidade da pílula em {preset}%";
            button.AccessibleName = selected ? $"{baseAccessibleName}, selecionado" : baseAccessibleName;
        }
    }

    private void ApplyPillOpacityPreset(int percent)
    {
        if (_syncing || _disposed || IsDisposed) return;
        int clamped = SettingsStore.ClampPillOpacity(percent);
        _pendingNumericEdits &= ~PendingNumericEdit.PillOpacity;
        if (_pendingNumericEdits == PendingNumericEdit.None)
            _numericDebounceTimer.Stop();
        _syncing = true;
        try { PillOpacity.Value = Math.Clamp(clamped, PillOpacity.Minimum, PillOpacity.Maximum); }
        finally { _syncing = false; }
        SyncPillOpacityPresetButtons();
        Change(s => s with { PillOpacityPercent = clamped });
    }

    /// <summary>Aplica apenas os campos numéricos pendentes sobre o estado salvo mais recente.</summary>
    internal static Settings ApplyNumericEdits(
        Settings settings,
        double? alertCelsius = null,
        int? alertSeconds = null,
        int? autoBrightnessBattery = null,
        int? autoBrightnessAc = null,
        int? pillOpacityPercent = null,
        double? gpuAlertCelsius = null,
        int? ramAlertPercent = null,
        int? lowBatteryAlertPercent = null,
        int? idleMinutes = null,
        string? scheduleStart = null,
        string? scheduleEnd = null,
        int? sensorPollIntervalMs = null)
    {
        AutoRules? nextAuto = settings.Auto;
        if (idleMinutes is not null || scheduleStart is not null || scheduleEnd is not null)
        {
            var baseRules = settings.Auto ?? AutoRules.Default;
            nextAuto = baseRules with
            {
                IdleMinutes = idleMinutes is { } mins ? AutoMode.ClampIdleMinutes(mins) : baseRules.IdleMinutes,
                ScheduleStart = scheduleStart ?? baseRules.ScheduleStart,
                ScheduleEnd = scheduleEnd ?? baseRules.ScheduleEnd,
            };
        }

        return settings with
        {
            AlertCelsius = alertCelsius ?? settings.AlertCelsius,
            AlertSeconds = alertSeconds ?? settings.AlertSeconds,
            AutoBrightnessBattery = autoBrightnessBattery ?? settings.AutoBrightnessBattery,
            AutoBrightnessAc = autoBrightnessAc ?? settings.AutoBrightnessAc,
            PillOpacityPercent = pillOpacityPercent is { } op ? SettingsStore.ClampPillOpacity(op) : settings.PillOpacityPercent,
            GpuAlertCelsius = gpuAlertCelsius is { } gpu ? SettingsStore.ClampGpuAlertCelsius(gpu) : settings.GpuAlertCelsius,
            RamAlertPercent = ramAlertPercent is { } ram ? SettingsStore.ClampRamAlertPercent(ram) : settings.RamAlertPercent,
            LowBatteryAlertPercent = lowBatteryAlertPercent is { } bat ? SettingsStore.ClampLowBatteryAlertPercent(bat) : settings.LowBatteryAlertPercent,
            SensorPollIntervalMs = sensorPollIntervalMs is { } poll ? SettingsStore.ClampSensorPollIntervalMs(poll) : settings.SensorPollIntervalMs,
            Auto = nextAuto,
        };
    }

    /// <summary>Confirma imediatamente todas as edições numéricas pendentes em uma única chamada ao callback de configurações.</summary>
    internal void FlushPendingNumericChanges()
    {
        if (_disposed) return;
        _numericDebounceTimer.Stop();
        var dirty = _pendingNumericEdits;
        if (dirty == PendingNumericEdit.None) return;
        _pendingNumericEdits = PendingNumericEdit.None;

        double? alertCelsius = (dirty & PendingNumericEdit.AlertCelsius) != 0 ? (double)AlertCelsius.Value : null;
        int? alertSeconds = (dirty & PendingNumericEdit.AlertSeconds) != 0 ? (int)AlertSeconds.Value : null;
        int? brightnessBattery = (dirty & PendingNumericEdit.AutoBrightnessBattery) != 0 ? (int)AutoBrightnessBattery.Value : null;
        int? brightnessAc = (dirty & PendingNumericEdit.AutoBrightnessAc) != 0 ? (int)AutoBrightnessAc.Value : null;
        int? pillOpacity = (dirty & PendingNumericEdit.PillOpacity) != 0 ? (int)PillOpacity.Value : null;
        double? gpuAlertCelsius = (dirty & PendingNumericEdit.GpuAlertCelsius) != 0 && GpuAlertEnabled.Checked ? (double)GpuAlertCelsius.Value : null;
        int? ramAlertPercent = (dirty & PendingNumericEdit.RamAlertPercent) != 0 && RamAlertEnabled.Checked ? (int)RamAlertPercent.Value : null;
        int? lowBatteryAlertPercent = (dirty & PendingNumericEdit.LowBatteryAlertPercent) != 0 && LowBatteryAlertEnabled.Checked ? (int)LowBatteryAlertPercent.Value : null;
        int? idleMinutes = (dirty & PendingNumericEdit.IdleMinutes) != 0 && ModeOf(OnIdle) is not null ? (int)IdleMinutes.Value : null;
        string? scheduleStart = (dirty & PendingNumericEdit.ScheduleStart) != 0 && ModeOf(OnSchedule) is not null
            ? AutoMode.FormatScheduleTime((int)ScheduleStartHour.Value, (int)ScheduleStartMinute.Value)
            : null;
        string? scheduleEnd = (dirty & PendingNumericEdit.ScheduleEnd) != 0 && ModeOf(OnSchedule) is not null
            ? AutoMode.FormatScheduleTime((int)ScheduleEndHour.Value, (int)ScheduleEndMinute.Value)
            : null;
        int? sensorPollIntervalMs = (dirty & PendingNumericEdit.SensorPollIntervalMs) != 0 ? (int)SensorPollIntervalMs.Value : null;

        _change(s => ApplyNumericEdits(s, alertCelsius, alertSeconds, brightnessBattery, brightnessAc, pillOpacity,
            gpuAlertCelsius, ramAlertPercent, lowBatteryAlertPercent, idleMinutes, scheduleStart, scheduleEnd, sensorPollIntervalMs));
    }

    private void ResetSensorPollInterval()
    {
        if (_syncing || _disposed || IsDisposed) return;
        ClearPendingNumericEdits(PendingNumericEdit.SensorPollIntervalMs);
        _syncing = true;
        try
        {
            SensorPollIntervalMs.Value = SettingsStore.DefaultSensorPollIntervalMs;
        }
        finally { _syncing = false; }
        Change(s => s with { SensorPollIntervalMs = SettingsStore.DefaultSensorPollIntervalMs });
    }

    /// <summary>Descarta edições numéricas pendentes e interrompe o timer de debounce (ex.: antes de importar configurações).</summary>
    internal void CancelPendingNumericChanges()
    {
        _pendingNumericEdits = PendingNumericEdit.None;
        if (!_disposed) _numericDebounceTimer.Stop();
    }

    internal void FlushNumericDebounceForTest() => OnNumericDebounceTick(this, EventArgs.Empty);

    private void OnNumericDebounceTick(object? sender, EventArgs e)
    {
        if (_disposed || IsDisposed || Disposing) return;
        FlushPendingNumericChanges();
    }

    private void OnPillMetricCheckedChanged(CheckBox changed)
    {
        if (_syncing) return;
        var selected = new List<PillMetric>(PillMetrics.All.Length);
        foreach (var metric in PillMetrics.All)
        {
            if (PillMetricChecks[metric].Checked)
                selected.Add(metric);
        }
        if (selected.Count == 0)
        {
            _syncing = true;
            try { changed.Checked = true; }
            finally { _syncing = false; }
            SyncPillMetricEnabledStates();
            return;
        }
        SyncPillMetricEnabledStates();
        Change(s => s with { PillMetrics = PillMetrics.ToIds(selected) });
    }

    private void SyncPillMetricChecks(IEnumerable<string>? ids)
    {
        var active = PillMetrics.Resolve(ids);
        foreach (var metric in PillMetrics.All)
        {
            var check = PillMetricChecks[metric];
            bool isChecked = PillMetrics.Contains(active, metric);
            check.Checked = isChecked;
            check.Enabled = !(isChecked && active.Length == 1);
        }
    }

    private void SyncPillMetricEnabledStates()
    {
        int checkedCount = 0;
        foreach (var check in PillMetricChecks.Values)
            if (check.Checked) checkedCount++;
        foreach (var check in PillMetricChecks.Values)
            check.Enabled = !(check.Checked && checkedCount <= 1);
    }

    /// <summary>Recebe os adaptadores lidos pela thread de sensores e atualiza a lista mantendo a escolha salva.</summary>
    internal void UpdateNetworkAdapters(IReadOnlyList<string> adapters)
    {
        _networkAdapters = adapters;
        RefreshNetworkAdapters(_shown.NetworkAdapter);
    }

    private void RefreshNetworkAdapters(string? selectedAdapter)
    {
        if (NetworkAdapter.DroppedDown) return; // não troca os itens debaixo do cursor; DropDownClosed atualiza
        string? normalized = SettingsStore.NormalizeNetworkAdapter(selectedAdapter);
        var discovered = _networkAdapters;

        var options = new List<string>(discovered.Count + 2) { NetworkFormatter.AutomaticAdapterLabel };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { NetworkFormatter.AutomaticAdapterLabel };
        for (int i = 0; i < discovered.Count; i++)
        {
            string? name = SettingsStore.NormalizeNetworkAdapter(discovered[i]);
            if (name is not null && seen.Add(name))
                options.Add(name);
        }
        if (normalized is not null && seen.Add(normalized))
            options.Add(normalized);

        bool prevSync = _syncing;
        _syncing = true;
        try
        {
            bool listChanged = NetworkAdapter.Items.Count != options.Count;
            if (!listChanged)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (!string.Equals(NetworkAdapter.Items[i] as string, options[i], StringComparison.Ordinal))
                    {
                        listChanged = true;
                        break;
                    }
                }
            }

            if (listChanged)
            {
                NetworkAdapter.BeginUpdate();
                try
                {
                    NetworkAdapter.Items.Clear();
                    foreach (var opt in options) NetworkAdapter.Items.Add(opt);
                }
                finally
                {
                    NetworkAdapter.EndUpdate();
                }
            }

            int targetIndex = 0;
            if (normalized is not null)
            {
                for (int i = 1; i < NetworkAdapter.Items.Count; i++)
                {
                    if (string.Equals(NetworkAdapter.Items[i] as string, normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIndex = i;
                        break;
                    }
                }
            }

            if (NetworkAdapter.SelectedIndex != targetIndex && targetIndex < NetworkAdapter.Items.Count)
                NetworkAdapter.SelectedIndex = targetIndex;
        }
        finally
        {
            _syncing = prevSync;
        }
    }

    private void ChangeRules(Func<AutoRules, AutoRules> edit) => Change(s => s with { Auto = edit(s.Auto ?? AutoRules.Default) });

    private static (string ShortLabel, string AccessibleLabel) ScheduleDayLabels(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => ("Seg", "Segunda-feira no horário agendado"),
        DayOfWeek.Tuesday => ("Ter", "Terça-feira no horário agendado"),
        DayOfWeek.Wednesday => ("Qua", "Quarta-feira no horário agendado"),
        DayOfWeek.Thursday => ("Qui", "Quinta-feira no horário agendado"),
        DayOfWeek.Friday => ("Sex", "Sexta-feira no horário agendado"),
        DayOfWeek.Saturday => ("Sáb", "Sábado no horário agendado"),
        DayOfWeek.Sunday => ("Dom", "Domingo no horário agendado"),
        _ => ("", ""),
    };

    private void SyncScheduleDayChecks(IReadOnlyCollection<DayOfWeek>? days)
    {
        foreach (var day in AutoMode.WeekDaysOrder)
            ScheduleDayChecks[day].Checked = days is null || days.Contains(day);
    }

    private void OnScheduleDaysChanged(CheckBox changed)
    {
        if (_syncing) return;
        var selected = new List<DayOfWeek>(AutoMode.WeekDaysOrder.Length);
        foreach (var day in AutoMode.WeekDaysOrder)
        {
            if (ScheduleDayChecks[day].Checked)
                selected.Add(day);
        }
        if (selected.Count == 0)
        {
            _syncing = true;
            try { changed.Checked = true; }
            finally { _syncing = false; }
            SyncAutomationControlStates();
            return;
        }
        SyncAutomationControlStates();
        List<DayOfWeek>? persisted = selected.Count == AutoMode.WeekDaysOrder.Length ? null : selected;
        ChangeRules(r => r with { ScheduleDays = persisted });
    }

    private string? FormatScheduleWarning()
    {
        if (!AutoOn.Checked || ModeOf(OnSchedule) is null)
            return null;

        bool equalTimes = (int)ScheduleStartHour.Value == (int)ScheduleEndHour.Value
            && (int)ScheduleStartMinute.Value == (int)ScheduleEndMinute.Value;
        bool hasCheckedDay = false;
        foreach (var dayCheck in ScheduleDayChecks.Values)
        {
            if (dayCheck.Checked)
            {
                hasCheckedDay = true;
                break;
            }
        }

        if (!hasCheckedDay && equalTimes)
            return "Selecione pelo menos um dia e defina horários de início e fim diferentes: a regra agendada não será ativada.";
        if (!hasCheckedDay)
            return "Nenhum dia selecionado: a regra agendada não será ativada.";
        if (equalTimes)
            return "Horário de início e fim iguais: a regra agendada não será ativada.";
        return null;
    }

    private void UpdateScheduleStatus()
    {
        string? warning = FormatScheduleWarning();
        if (string.IsNullOrEmpty(warning))
        {
            ScheduleStatus.Text = "";
            ScheduleStatus.AccessibleRole = AccessibleRole.StaticText;
            ScheduleStatus.Visible = false;
            return;
        }

        ScheduleStatus.ForeColor = Theme.TempHot;
        ScheduleStatus.AccessibleRole = AccessibleRole.Alert;
        ScheduleStatus.Text = warning;
        ScheduleStatus.Visible = true;
    }

    /// <summary>Caixa de modos; com <paramref name="none"/>, o primeiro item é "(nenhum)" (sem regra).</summary>
    private static ComboBox ModeBox(bool none)
    {
        var box = Theme.Combo(ModeBoxMaxWidth);
        if (none) box.Items.Add("(nenhum)");
        foreach (var m in PowerService.Modes) box.Items.Add(m.Name);
        return box;
    }

    private static void SyncModeBox(ComboBox box, bool includeNone, PowerMode[] modes, string? selectedMode)
    {
        int expectedCount = modes.Length + (includeNone ? 1 : 0);
        bool sameItems = box.Items.Count == expectedCount
            && (!includeNone || Equals(box.Items[0], "(nenhum)"));
        if (sameItems)
        {
            int offset = includeNone ? 1 : 0;
            for (int i = 0; i < modes.Length; i++)
            {
                if (!string.Equals(box.Items[offset + i] as string, modes[i].Name, StringComparison.Ordinal))
                {
                    sameItems = false;
                    break;
                }
            }
        }

        if (!sameItems)
        {
            box.BeginUpdate();
            try
            {
                box.Items.Clear();
                if (includeNone) box.Items.Add("(nenhum)");
                foreach (var m in modes) box.Items.Add(m.Name);
            }
            finally { box.EndUpdate(); }
        }

        Select(box, selectedMode, includeNone);
    }

    private static string? ModeOf(ComboBox box) => box.SelectedIndex <= 0 && box.Items[0] is "(nenhum)" ? null : (string?)box.SelectedItem;

    private static void Select(ComboBox box, string? mode, bool includeNone)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            if (box.Items.Count > 0) box.SelectedIndex = 0;
            return;
        }
        int start = includeNone ? 1 : 0;
        for (int i = start; i < box.Items.Count; i++)
        {
            if (string.Equals(box.Items[i] as string, mode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        if (includeNone && box.Items.Count > 0)
            box.SelectedIndex = 0;
        else if (box.Items.Count > 0)
        {
            int fallback = box.Items.IndexOf("Frio");
            box.SelectedIndex = fallback >= 0 ? fallback : 0;
        }
    }

    internal static string FormatProgramRule(ProgramRule rule)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(rule.Mode))
            parts.Add(rule.Mode);
        if (AutoMode.NormalizeRefreshRateTarget(rule.RefreshRate) is { } normalizedHz)
            parts.Add(AutoMode.FormatRefreshRateTargetLabel(normalizedHz));
        if (rule.KeepAwake)
            parts.Add(rule.KeepScreenOn ? "manter acordado (tela ligada)" : "manter acordado");

        return parts.Count > 0
            ? $"{rule.Process} → {string.Join(" · ", parts)}"
            : rule.Process;
    }

    private string? SelectedProgramRefreshRate() =>
        ProgramRefreshRate.SelectedItem is RefreshRateOption opt ? opt.Value : null;

    private void SyncProgramRefreshRateOptions(string? selectedSpec)
    {
        string? normalized = AutoMode.NormalizeRefreshRateTarget(selectedSpec);
        var options = new List<RefreshRateOption>
        {
            new(null, "(nenhuma)"),
            new(AutoMode.RefreshRateLowSpec, "Baixa (60 Hz)"),
            new(AutoMode.RefreshRateHighSpec, "Máxima"),
        };

        var seenHz = new HashSet<int>();
        foreach (int hz in _supportedRefreshRates)
        {
            if (hz > 0 && seenHz.Add(hz))
                options.Add(new(hz.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{hz} Hz"));
        }

        if (normalized is not null
            && int.TryParse(normalized, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int customHz)
            && seenHz.Add(customHz))
        {
            options.Add(new(normalized, $"{customHz} Hz"));
        }

        ProgramRefreshRate.BeginUpdate();
        try
        {
            ProgramRefreshRate.Items.Clear();
            foreach (var option in options)
                ProgramRefreshRate.Items.Add(option);
        }
        finally { ProgramRefreshRate.EndUpdate(); }

        SelectProgramRefreshRate(normalized);
    }

    private void SelectProgramRefreshRate(string? spec)
    {
        string? normalized = AutoMode.NormalizeRefreshRateTarget(spec);
        for (int i = 0; i < ProgramRefreshRate.Items.Count; i++)
        {
            if (ProgramRefreshRate.Items[i] is RefreshRateOption opt
                && string.Equals(opt.Value, normalized, StringComparison.OrdinalIgnoreCase))
            {
                ProgramRefreshRate.SelectedIndex = i;
                return;
            }
        }
        if (normalized is not null && AutoMode.FormatRefreshRateTargetLabel(normalized) is { } label)
        {
            ProgramRefreshRate.Items.Add(new RefreshRateOption(normalized, label));
            ProgramRefreshRate.SelectedIndex = ProgramRefreshRate.Items.Count - 1;
            return;
        }
        if (ProgramRefreshRate.Items.Count > 0)
            ProgramRefreshRate.SelectedIndex = 0;
    }

    internal void UpdateProgramsHorizontalExtent()
    {
        int maxWidth = 0;
        int padding = Theme.Scale(16, _currentDpi);
        foreach (var item in Programs.Items)
        {
            if (item?.ToString() is not { Length: > 0 } text) continue;
            int w = TextRenderer.MeasureText(text, Programs.Font).Width + padding;
            if (w > maxWidth) maxWidth = w;
        }
        Programs.HorizontalExtent = maxWidth;
    }

    internal void UpdateProgramToolTipAt(int index)
    {
        string? tip = index >= 0 && index < Programs.Items.Count
            ? Programs.Items[index]?.ToString()
            : null;
        if (!BackgroundUiSync.ShouldUpdateToolTip(ref _lastProgramToolTip, tip)) return;
        _tip.SetToolTip(Programs, tip ?? "");
    }

    internal void SyncAutomationControlStates()
    {
        bool autoEnabled = AutoOn.Checked;
        bool idleEnabled = autoEnabled && ModeOf(OnIdle) is not null;
        bool scheduleEnabled = autoEnabled && ModeOf(OnSchedule) is not null;
        OnBattery.Enabled = autoEnabled;
        OnAc.Enabled = autoEnabled;
        OnFullscreen.Enabled = autoEnabled;
        OnExternalDisplay.Enabled = autoEnabled;
        OnSessionLock.Enabled = autoEnabled;
        OnIdle.Enabled = autoEnabled;
        IdleMinutes.Enabled = idleEnabled;
        OnSchedule.Enabled = autoEnabled;
        ScheduleStartHour.Enabled = scheduleEnabled;
        ScheduleStartMinute.Enabled = scheduleEnabled;
        ScheduleEndHour.Enabled = scheduleEnabled;
        ScheduleEndMinute.Enabled = scheduleEnabled;
        int checkedDays = 0;
        foreach (var dayCheck in ScheduleDayChecks.Values)
            if (dayCheck.Checked) checkedDays++;
        foreach (var dayCheck in ScheduleDayChecks.Values)
            dayCheck.Enabled = scheduleEnabled && !(dayCheck.Checked && checkedDays <= 1);
        UpdateScheduleStatus();
        Programs.Enabled = autoEnabled;
        ProgramName.Enabled = autoEnabled;
        ProgramMode.Enabled = autoEnabled;
        ProgramRefreshRate.Enabled = autoEnabled;
        ProgramKeepAwake.Enabled = autoEnabled;
        ProgramKeepScreenOn.Enabled = autoEnabled && ProgramKeepAwake.Checked;
        SyncProgramButtons();

        bool brightnessSupported = !_brightnessProbed || _brightnessInfo is not null;
        bool brightnessEnabled = AutoBrightness.Checked && brightnessSupported;
        AutoBrightnessBattery.Enabled = brightnessEnabled;
        AutoBrightnessAc.Enabled = brightnessEnabled;
    }

    internal void LoadSelectedProgramForEdit()
    {
        int index = Programs.SelectedIndex;
        var programs = (_shown.Auto ?? AutoRules.Default).Programs;
        if (programs is null || index < 0 || index >= programs.Count) return;

        var rule = programs[index];
        _editingProgramIndex = index;
        _editingProgramRule = rule;
        ProgramName.Text = rule.Process;
        Select(ProgramMode, rule.Mode, includeNone: true);
        SyncProgramRefreshRateOptions(rule.RefreshRate);
        ProgramKeepAwake.Checked = rule.KeepAwake;
        ProgramKeepScreenOn.Enabled = AutoOn.Checked && rule.KeepAwake;
        ProgramKeepScreenOn.Checked = rule.KeepAwake && rule.KeepScreenOn;
        SetProgramStatus($"Editando regra de {rule.Process}.");
        SyncProgramButtons();
        ProgramMode.Focus();
    }

    internal void CancelProgramEdit()
    {
        if (_editingProgramIndex is null) return;
        _editingProgramIndex = null;
        _editingProgramRule = null;
        ProgramName.Text = "";
        Select(ProgramMode, "Frio", includeNone: true);
        SelectProgramRefreshRate(null);
        ProgramKeepAwake.Checked = false;
        ProgramKeepScreenOn.Checked = false;
        SetProgramStatus(null);
        SyncProgramButtons();
    }

    internal void SyncProgramButtons()
    {
        bool autoEnabled = AutoOn.Checked;
        int index = Programs.SelectedIndex;
        int count = Programs.Items.Count;
        string trimmedName = ProgramName.Text.Trim();
        bool hasMode = ProgramMode.SelectedIndex >= 0 && ModeOf(ProgramMode) is not null;
        bool hasRefreshRate = SelectedProgramRefreshRate() is not null;
        var programs = (_shown.Auto ?? AutoRules.Default).Programs;
        if (_editingProgramIndex is int editIdx && (programs is null || editIdx < 0 || editIdx >= programs.Count))
        {
            _editingProgramIndex = null;
            _editingProgramRule = null;
        }
        bool isEditing = _editingProgramIndex is not null;
        bool isUpdate = isEditing || (trimmedName.Length > 0 && programs is not null && programs.Any(p => SameProcess(p.Process, trimmedName)));

        ProgramAdd.Text = isUpdate ? "Atualizar" : "Adicionar";
        ProgramAdd.AccessibleName = isUpdate ? "Atualizar regra do programa" : "Adicionar regra do programa";
        ProgramAdd.Enabled = autoEnabled && trimmedName.Length > 0 && (hasMode || ProgramKeepAwake.Checked || hasRefreshRate);
        ProgramCancel.Visible = isEditing;
        ProgramCancel.Enabled = autoEnabled && isEditing;
        ProgramEdit.Enabled = autoEnabled && index >= 0 && index < count;
        ProgramRemove.Enabled = autoEnabled && index >= 0 && index < count;
        ProgramMoveUp.Enabled = autoEnabled && index > 0 && index < count;
        ProgramMoveDown.Enabled = autoEnabled && index >= 0 && index < count - 1;
    }

    private void SetProgramStatus(string? text)
    {
        ProgramStatus.Text = text ?? "";
        ProgramStatus.Visible = !string.IsNullOrEmpty(text);
    }

    internal void AddProgram()
    {
        string name = ProgramName.Text.Trim();
        string? mode = ProgramMode.SelectedIndex >= 0 ? ModeOf(ProgramMode) : null;
        string? refreshRate = SelectedProgramRefreshRate();
        bool keepAwake = ProgramKeepAwake.Checked;
        bool keepScreenOn = keepAwake && ProgramKeepScreenOn.Checked;
        if (name.Length == 0 || (mode is null && !keepAwake && refreshRate is null)) return;
        int? editIndex = _editingProgramIndex;
        _editingProgramIndex = null;
        _editingProgramRule = null;
        bool updatedExisting = false;
        ChangeRules(r =>
        {
            var list = new List<ProgramRule>(r.Programs ?? []);
            var updated = new ProgramRule(name, mode, keepAwake, keepScreenOn, refreshRate);
            if (editIndex is int target && target >= 0 && target < list.Count)
            {
                updatedExisting = true;
                list[target] = updated;
                for (int i = list.Count - 1; i >= 0; i--)
                    if (i != target && SameProcess(list[i].Process, name))
                        list.RemoveAt(i);
            }
            else
            {
                int existing = list.FindIndex(p => SameProcess(p.Process, name));
                if (existing >= 0)
                {
                    updatedExisting = true;
                    list[existing] = updated;
                    for (int i = list.Count - 1; i > existing; i--)
                        if (SameProcess(list[i].Process, name))
                            list.RemoveAt(i);
                }
                else
                {
                    list.Add(updated);
                }
            }
            return r with { Programs = list };
        });
        ProgramName.Text = "";
        SelectProgramRefreshRate(null);
        ProgramKeepAwake.Checked = false;
        ProgramKeepScreenOn.Checked = false;
        SetProgramStatus(updatedExisting ? $"Regra atualizada para {name}." : $"Regra adicionada para {name}.");
        SyncProgramButtons();
    }

    internal void RemoveProgram()
    {
        int i = Programs.SelectedIndex;
        if (i < 0) return;
        _editingProgramIndex = null;
        _editingProgramRule = null;
        string? removedProcess = null;
        ChangeRules(r =>
        {
            var list = r.Programs ?? [];
            if (i >= 0 && i < list.Count)
                removedProcess = list[i].Process;
            return r with { Programs = list.Where((_, k) => k != i).ToList() };
        });
        if (Programs.Items.Count > 0) Programs.SelectedIndex = Math.Min(i, Programs.Items.Count - 1);
        if (!string.IsNullOrWhiteSpace(removedProcess))
            SetProgramStatus($"Regra removida para {removedProcess}.");
        SyncProgramButtons();
    }

    internal void MoveProgram(int delta)
    {
        if (delta == 0) return;
        int from = Programs.SelectedIndex;
        int to = from + delta;
        if (from < 0 || to < 0 || to >= Programs.Items.Count) return;

        _editingProgramIndex = null;
        _editingProgramRule = null;
        ChangeRules(r =>
        {
            var list = new List<ProgramRule>(r.Programs ?? []);
            if (from < 0 || from >= list.Count || to < 0 || to >= list.Count) return r;
            (list[from], list[to]) = (list[to], list[from]);
            return r with { Programs = list };
        });

        if (to >= 0 && to < Programs.Items.Count)
            Programs.SelectedIndex = to;
        SyncProgramButtons();
    }

    private static bool SameProcess(string a, string b) =>
        string.Equals(a.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), b.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);

    /// <summary>Preenche a lista com os processos abertos (uma vez, ao abrir a lista; não é consulta de sensor).</summary>
    internal void FillRunning() => FillRunning(ReadRunningProcessNames);

    internal void FillRunning(Func<IEnumerable<string>> enumerateProcesses)
    {
        try
        {
            var names = enumerateProcesses()
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            ProgramName.Items.Clear();
            ProgramName.Items.AddRange(names);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static List<string> ReadRunningProcessNames() =>
        ProcessSnapshotReader.Shared.ReadProcessNames();

    /// <summary>Campo de captura direta de atalho: grava combinações em KeyDown/ProcessCmdKey mantendo Tab, Enter e Esc acessíveis.</summary>
    internal sealed class HotkeyCaptureBox : TextBox
    {
        private bool _capturing;

        public event Action<bool>? CaptureStateChanged;
        public event Action<string>? ChordCaptured;
        public event Action<string>? CaptureError;
        public event Action? CaptureConfirmed;
        public event Action? CaptureCancelled;

        internal bool IsCapturing => _capturing;

        public HotkeyCaptureBox()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            BackColor = Theme.Raised;
            ForeColor = Theme.Fg;
            BorderStyle = BorderStyle.FixedSingle;
            PlaceholderText = "Pressione o atalho...";
        }

        private void SetCapturing(bool active)
        {
            if (_capturing == active) return;
            _capturing = active;
            BackColor = active ? Theme.Border : Theme.Raised;
            CaptureStateChanged?.Invoke(active);
        }

        internal bool HandleKeyCapture(Keys keyCode, Keys modifiers, bool winDown = false)
        {
            if (modifiers == Keys.None && !winDown)
            {
                if (keyCode == Keys.Tab) return false;
                if (keyCode == Keys.Escape)
                {
                    CaptureCancelled?.Invoke();
                    return true;
                }
                if (keyCode == Keys.Enter)
                {
                    CaptureConfirmed?.Invoke();
                    return true;
                }
            }
            if (modifiers == Keys.Shift && !winDown && keyCode == Keys.Tab)
                return false;

            if (HotkeyService.IsModifierKey(keyCode))
                return true;

            if (HotkeyService.TryFromKeyEvent(keyCode, modifiers, winDown, out string formatted, out string? error))
            {
                Text = formatted;
                ChordCaptured?.Invoke(formatted);
            }
            else if (!string.IsNullOrWhiteSpace(error))
            {
                CaptureError?.Invoke(error);
            }

            return true;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            var keyCode = keyData & Keys.KeyCode;
            var modifiers = keyData & Keys.Modifiers;
            if (HandleKeyCapture(keyCode, modifiers, HotkeyService.IsWinKeyPressed()))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            SetCapturing(true);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            SetCapturing(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) SetCapturing(false);
            base.Dispose(disposing);
        }
    }

    private sealed class HotkeyBinding(
        TrayApp.HotkeyAction action,
        HotkeyCaptureBox input,
        Button apply,
        Button clear,
        Button reset,
        Label status,
        string defaultBinding,
        Func<Settings, string> get,
        Func<Settings, string, Settings> set,
        bool isOptional)
    {
        public TrayApp.HotkeyAction Action { get; } = action;
        public HotkeyCaptureBox Input { get; } = input;
        public Button Apply { get; } = apply;
        public Button Clear { get; } = clear;
        public Button Reset { get; } = reset;
        public Label Status { get; } = status;
        public string DefaultBinding { get; } = defaultBinding;
        public Func<Settings, string> Get { get; } = get;
        public Func<Settings, string, Settings> Set { get; } = set;
        public bool IsOptional { get; } = isOptional;
        public bool HasError { get; set; }
        public bool HasPersistentError { get; set; }
    }

    private void UpdateCaptureState()
    {
        bool any = Visible && _hotkeyBindings.Any(b => b.Input.IsCapturing);
        SetCaptureActive(any);
    }

    private void SetCaptureActive(bool active)
    {
        if (_capturingHotkey == active) return;
        _capturingHotkey = active;
        _onHotkeyCaptureChanged?.Invoke(active);
    }

    private static void SetHotkeyStatus(HotkeyBinding binding, string text, bool isError)
    {
        binding.HasError = isError;
        binding.Status.Text = text;
        binding.Status.ForeColor = isError ? Theme.TempHot : Theme.Muted;
        binding.Status.Visible = text.Length > 0;
    }

    private void ApplyHotkeyBinding(HotkeyBinding binding)
    {
        string text = binding.Input.Text.Trim();
        if (text.Length > 0)
        {
            if (!HotkeyService.TryFormat(text, out string normalized, out string? parseError))
            {
                SetHotkeyStatus(binding, parseError!, isError: true);
                return;
            }
            text = normalized;
        }
        string? error = _applyHotkey is not null
            ? _applyHotkey(binding.Action, s => binding.Set(s, text))
            : _change(s => binding.Set(s, text));
        if (error is not null)
        {
            SetHotkeyStatus(binding, error, isError: true);
        }
        else
        {
            binding.HasPersistentError = false;
            SetHotkeyStatus(binding, text.Length == 0 ? "Atalho desligado." : "Atalho registrado.", isError: false);
        }
        binding.Input.Text = binding.Get(_shown) ?? ""; // o que ficou valendo (o anterior, se o novo falhou)
    }

    private void ClearHotkeyBinding(HotkeyBinding binding)
    {
        binding.Input.Text = "";
        ApplyHotkeyBinding(binding);
    }

    private void ResetHotkeyBinding(HotkeyBinding binding)
    {
        binding.Input.Text = binding.DefaultBinding;
        ApplyHotkeyBinding(binding);
    }

    internal void ApplyHotkey() => ApplyHotkeyBinding(_displayHotkey);

    internal void ApplyCycleModeHotkey() => ApplyHotkeyBinding(_cycleModeHotkey);

    internal void ApplyQuickPanelHotkey() => ApplyHotkeyBinding(_quickPanelHotkey);

    internal void ClearHotkey() => ClearHotkeyBinding(_displayHotkey);

    internal void ResetHotkey() => ResetHotkeyBinding(_displayHotkey);

    internal void ExportSettingsClick()
    {
        if (_exportSettings is null) return;
        FlushPendingNumericChanges();
        string? path = _pickExportPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        var result = _exportSettings(path);
        SetBackupStatus(result.Message, isError: !result.Success, isWarning: false);
    }

    internal void ImportSettingsClick()
    {
        if (_importSettings is null) return;
        string? path = _pickImportPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        CancelPendingNumericChanges();
        var result = _importSettings(path);
        SetBackupStatus(result.Message, isError: !result.Success, isWarning: result.IsWarning);

        if (result.HotkeyWarnings is { Count: > 0 })
        {
            bool hasOptionalHotkeyWarning = false;
            foreach (var (action, warning) in result.HotkeyWarnings)
            {
                var binding = _hotkeyBindings.FirstOrDefault(b => b.Action == action);
                if (binding is not null)
                {
                    SetHotkeyStatus(binding, warning, isError: true);
                    if (binding.IsOptional)
                        hasOptionalHotkeyWarning = true;
                }
            }
            if (hasOptionalHotkeyWarning)
                SetOptionalHotkeysExpanded(true);
        }
    }

    private void SetBackupStatus(string text, bool isError, bool isWarning)
    {
        BackupStatus.Text = text;
        BackupStatus.ForeColor = isError
            ? Theme.TempHot
            : isWarning
                ? Theme.TempWarm
                : Theme.TempOk;
        BackupStatus.Visible = !string.IsNullOrWhiteSpace(text);
    }

    private string? ShowExportFileDialog()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Exportar configurações do ThermoBook",
            Filter = "Backup do ThermoBook (*.json)|*.json|Todos os arquivos (*.*)|*.*",
            DefaultExt = "json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"thermobook-backup-{DateTime.Now:yyyyMMdd}.json",
        };
        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>Atualiza a linha compacta e o cartão inline de diferenças do plano de energia na seção Diagnóstico e logs.</summary>
    public void ShowDiagnosticsSummary(PowerAlignmentSummary summary)
    {
        DiagnosticsSummary.Text = summary.Text;
        DiagnosticsSummary.ForeColor = !summary.HasComparison
            ? Theme.Muted
            : summary.IsAligned
                ? Theme.TempOk
                : Theme.TempWarm;

        var items = summary.DriftItems ?? [];
        bool showCard = summary.HasComparison && !summary.IsAligned && summary.DiffCount > 0;
        DiagnosticsDriftCard.SuspendLayout();
        DiagnosticsDriftTable.SuspendLayout();
        try
        {
            DiagnosticsDriftTable.Controls.Clear();
            DiagnosticsDriftTable.RowStyles.Clear();
            DiagnosticsDriftTable.RowCount = 0;

            if (showCard && items.Count > 0)
            {
                AddDriftTableRow("Configuração", "Atual (AC/DC)", "Esperado (AC/DC)", Theme.Muted, Theme.Muted, Theme.Muted, isHeader: true);
                foreach (var item in items)
                    AddDriftTableRow(item.Name, item.Actual, item.Expected, Theme.Fg, Theme.TempWarm, Theme.Fg, isHeader: false);
            }

            DiagnosticsDriftNote.Text = summary.ReapplyNote ?? "";
            DiagnosticsDriftNote.Visible = showCard && !string.IsNullOrWhiteSpace(summary.ReapplyNote);

            string buttonText = string.IsNullOrWhiteSpace(summary.ModeName)
                ? "Reaplicar modo"
                : $"Reaplicar modo {summary.ModeName}";
            ReapplyDiagnosticsMode.Text = buttonText;
            ReapplyDiagnosticsMode.AccessibleName = buttonText;
            bool canReapply = showCard && summary.CanReapply && _reapplyDiagnosticsMode is not null;
            ReapplyDiagnosticsMode.Visible = canReapply;
            ReapplyDiagnosticsMode.Enabled = canReapply;
            DiagnosticsDriftCard.Visible = showCard;
        }
        finally
        {
            DiagnosticsDriftTable.ResumeLayout();
            DiagnosticsDriftCard.ResumeLayout();
        }
        UpdateWrap(force: true);
    }

    private void AddDriftTableRow(string col1, string col2, string col3, Color c1, Color c2, Color c3, bool isHeader)
    {
        int row = DiagnosticsDriftTable.RowCount++;
        DiagnosticsDriftTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var pad = isHeader ? new Padding(0, 0, 8, 4) : new Padding(0, 2, 8, 2);
        DiagnosticsDriftTable.Controls.Add(MakeDriftCell(col1, c1, pad), 0, row);
        DiagnosticsDriftTable.Controls.Add(MakeDriftCell(col2, c2, pad), 1, row);
        DiagnosticsDriftTable.Controls.Add(MakeDriftCell(col3, c3, new Padding(0, pad.Top, 0, pad.Bottom)), 2, row);
    }

    private static Label MakeDriftCell(string text, Color color, Padding margin) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = color,
        BackColor = Theme.Raised,
        Margin = margin,
    };

    internal void ReapplyDiagnosticsModeClick()
    {
        if (_reapplyDiagnosticsMode is null) return;
        var result = _reapplyDiagnosticsMode();
        SetDiagnosticsStatus(result.Message, isError: !result.Success);
    }

    internal void CopyDiagnosticsClick()
    {
        if (_buildDiagnosticsReport is null) return;
        try
        {
            string report = _buildDiagnosticsReport();
            if (string.IsNullOrWhiteSpace(report))
            {
                SetDiagnosticsStatus("Não foi possível gerar o diagnóstico agora.", isError: true);
                return;
            }
            _copyToClipboard(report);
            SetDiagnosticsStatus("Diagnóstico copiado para a área de transferência.", isError: false);
        }
        catch (Exception ex)
        {
            SetDiagnosticsStatus($"Não consegui copiar o diagnóstico: {ex.Message}", isError: true);
        }
    }

    internal void ExportDiagnosticsClick()
    {
        if (_exportDiagnostics is null) return;
        string? path = _pickDiagnosticsExportPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        var result = _exportDiagnostics(path);
        SetDiagnosticsStatus(result.Message, isError: !result.Success);
    }

    internal void OpenLogsFolderClick()
    {
        if (_openLogsFolder is null) return;
        var result = _openLogsFolder();
        SetDiagnosticsStatus(result.Message, isError: !result.Success);
    }

    private void SetDiagnosticsStatus(string text, bool isError)
    {
        DiagnosticsStatus.Text = text;
        DiagnosticsStatus.ForeColor = isError ? Theme.TempHot : Theme.TempOk;
        DiagnosticsStatus.Visible = !string.IsNullOrWhiteSpace(text);
    }

    private string? ShowDiagnosticsExportFileDialog()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Exportar relatório de diagnóstico do ThermoBook",
            Filter = "Relatório de texto (*.txt)|*.txt|Todos os arquivos (*.*)|*.*",
            DefaultExt = "txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"thermobook-diagnostico-{DateTime.Now:yyyyMMdd-HHmm}.txt",
        };
        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }

    private string? ShowImportFileDialog()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Importar configurações do ThermoBook",
            Filter = "Backup do ThermoBook (*.json)|*.json|Todos os arquivos (*.*)|*.*",
            DefaultExt = "json",
            CheckFileExists = true,
            Multiselect = false,
        };
        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }
}
