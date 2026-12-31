using System.Drawing.Drawing2D;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Painel rápido (DESIGN.md): 6 modos, segundo plano, desligar tela e atalho para o painel completo.
/// Cresce da pílula, na mesma borda, e a cobre. Ao contrário da pílula e dos detalhes, pode receber foco (Tab, setas, Enter, Esc) e fecha ao perder a ativação.
/// </summary>
internal sealed class QuickPanel : FloatingForm
{
    private static readonly Color Bg = Theme.Bg, Fg = Theme.Fg, Muted = Theme.Muted;

    private readonly Action<PowerMode> _applyMode;
    private readonly Action? _resumeAutoMode;
    private readonly Dictionary<PowerMode, Button> _modeButtons = [];
    private readonly TableLayoutPanel _modeGridPanel;
    private Button[] _modeGrid = [];
    private Button[][] _navRows = [];
    private readonly Button _resumeAuto;
    private readonly Button _background;
    private readonly Button _screen;
    private readonly Button _tools;
    private readonly Button _refreshRate;
    private readonly Button _full;
    private readonly Label _modeCaption;
    private readonly Label _temperature;
    private readonly Label _clamshellBadge;
    private readonly TableLayoutPanel _header;
    private bool _updatingCaptionWrap;
    private readonly ToolTip _tip = new();
    private readonly ContextMenuStrip? _backgroundMenu;
    private readonly BackgroundMenuItems? _backgroundMenuItems;
    private readonly BackgroundUiSync _backgroundUiSync;
    private readonly Font _baseFont;
    private Font _smallFont, _captionFont, _headerFont;
    private DockEdges _edge;
    private PowerMode? _currentMode;
    private bool _auto;
    private AutoModeState _autoState;
    private string? _autoReason;
    private bool _backgroundMenuOpen;
    private HotkeyHintSet _shortcuts = HotkeyHintSet.Empty;

    private const int LogicalMinWidth = 328;
    private const int LogicalMaxWidth = 380;
    private const int MinCaptionWrapLogicalWidth = 80;
    private const int ModeButtonLogicalMinWidth = 84;
    private const int ModeButtonLogicalMaxWidth = 108;
    private const int ModeButtonLogicalHeight = 48;
    private const int ModeButtonLogicalMargin = 4;
    private const int PanelLogicalPadding = 12;
    private const int ModeButtonLogicalPadding = 4;
    private const string ScreenTip = "Desliga o monitor sem suspender o PC. Mexer o mouse religa.";
    private const string BackgroundStaticTip = "Tampa fechada e inatividade não suspendem o PC.";

    private int? _scaledDpi;
    private int EffectiveDpi => Math.Max(96, _scaledDpi ?? DeviceDpi);

    protected override bool CanActivate => true;
    protected override float ShapeRadius => PillShape.OpenRadiusLogical * EffectiveDpi / 96f;
    protected override float ShapeEar => Theme.Scale(PillShape.EarLogical, EffectiveDpi);
    protected override DockEdges AttachedEdge => _edge;
    protected override RectangleF BodyBounds => _edge == DockEdges.None
        ? new RectangleF(0, 0, Width, Height)
        : PillShape.Body(Size, _edge is DockEdges.Top or DockEdges.Bottom, ShapeEar);

    /// <summary>Quanto o recorte (serrilhado) fica para dentro da forma lisa que o <see cref="ShapeBackdrop"/> pinta atrás.</summary>
    private const float RegionInset = 2f;
    private readonly ShapeBackdrop _backdrop = new();
    internal ShapeBackdrop Backdrop => _backdrop;

    protected override GraphicsPath CreateRegionPath()
    {
        var inner = RectangleF.Inflate(CurrentBody, -RegionInset, -RegionInset);
        return PillShape.Create(inner, DockEdges.None, Math.Max(0, ShapeRadius - RegionInset), 0);
    }

    protected override void RefreshShape()
    {
        SyncBackdrop(); // antes do recorte: o preto liso chega primeiro e o conteúdo cresce por cima
        base.RefreshShape();
    }

    private void SyncBackdrop()
    {
        if (!Visible || !IsHandleCreated || IsDisposed || Disposing) return;
        _backdrop.Follow(Handle, Bounds, new ShapeState(CurrentBody, _edge, ShapeRadius, ShapeEar));
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        SyncBackdrop();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        SyncBackdrop(); // ativar leva o painel para a frente; o fundo vem junto
    }

    internal Label TemperatureLabel => _temperature;
    internal ContextMenuStrip? BackgroundMenu => _backgroundMenu;
    internal Button BackgroundButton => _background;
    internal int BackgroundToolTipUpdateCount => _backgroundUiSync.ToolTipUpdateCount;
    internal int BackgroundMenuBuildCount => _backgroundMenuItems?.MenuBuildCount ?? 0;
    internal Button RefreshRateButton => _refreshRate;
    internal Button ResumeAutoButton => _resumeAuto;
    internal bool ResumeAutoVisible => _resumeAuto.Visible;
    internal Label ClamshellBadge => _clamshellBadge;
    internal bool ClamshellBadgeVisible => _clamshellBadge.Visible;
    internal IReadOnlyDictionary<PowerMode, Button> ModeButtons => _modeButtons;
    internal Button[][] NavRows => _navRows;

    public QuickPanel(Action<PowerMode> applyMode, Action toggleBackground, Action turnOffDisplay, Action openFull, Action openTools, Action? toggleRefreshRate = null, Action? resumeAutoMode = null)
        : this(applyMode, toggleBackground, enableBackground: null, disableBackground: null, extendBackground: null, customBackground: null, toggleKeepScreenOn: null, turnOffDisplay, openFull, openTools, toggleRefreshRate, resumeAutoMode) { }

    public QuickPanel(Action<PowerMode> applyMode, Action<TimeSpan?> enableBackground, Action disableBackground, Action turnOffDisplay, Action openFull, Action openTools, Action? toggleRefreshRate = null, Action<TimeSpan>? extendBackground = null, Action? customBackground = null, Action? toggleKeepScreenOn = null, Action? resumeAutoMode = null)
        : this(applyMode, toggleBackground: null, enableBackground, disableBackground, extendBackground, customBackground, toggleKeepScreenOn, turnOffDisplay, openFull, openTools, toggleRefreshRate, resumeAutoMode) { }

    private QuickPanel(Action<PowerMode> applyMode, Action? toggleBackground, Action<TimeSpan?>? enableBackground, Action? disableBackground, Action<TimeSpan>? extendBackground, Action? customBackground, Action? toggleKeepScreenOn, Action turnOffDisplay, Action openFull, Action openTools, Action? toggleRefreshRate, Action? resumeAutoMode)
    {
        _applyMode = applyMode;
        _resumeAutoMode = resumeAutoMode;
        SuspendLayout();
        Text = "Painel rápido do ThermoBook";
        AccessibleName = "Painel rápido do ThermoBook";
        // Tamanhos em pixels de 96 DPI; o WinForms escala para o DPI do monitor (PerMonitorV2 no csproj).
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(LogicalMinWidth, 0);
        MaximumSize = new Size(LogicalMaxWidth, 0);

        _baseFont = Theme.UiFont(9.75f);
        _smallFont = new Font(_baseFont.FontFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);
        _captionFont = new Font(_baseFont.FontFamily, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
        _headerFont = Theme.UiSemiboldFont(9.75f);
        Font = _baseFont;
        BackColor = Bg;
        ForeColor = Fg;
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Bg,
            ColumnCount = 3,
            RowCount = 8,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        for (int c = 0; c < 3; c++) layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3333f));
        for (int r = 0; r < 8; r++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Cabeçalho: "Modo de energia" à esquerda (quebra linha se o texto for longo) e a temperatura à direita.
        _header = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Bg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _modeCaption = Caption("Modo de energia", new Padding(4, 2, 4, 6), _headerFont);
        _modeCaption.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        _temperature = Caption("", new Padding(4, 2, 4, 6), _headerFont);
        _temperature.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _header.Controls.Add(_modeCaption, 0, 0);
        _header.Controls.Add(_temperature, 1, 0);
        layout.Controls.Add(_header, 0, 0);
        layout.SetColumnSpan(_header, 3);

        _modeGridPanel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Bg,
            ColumnCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        for (int c = 0; c < 3; c++) _modeGridPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3333f));
        layout.Controls.Add(_modeGridPanel, 0, 1);
        layout.SetColumnSpan(_modeGridPanel, 3);

        const string resumeAutoTip = "Reaplica imediatamente o modo de energia definido pelas regras do modo automático.";
        _resumeAuto = MakeButton("Retomar automático", new Size(0, 34), new Padding(4, 4, 4, 0), 0, _smallFont);
        _resumeAuto.Visible = false;
        _resumeAuto.AccessibleName = "Retomar modo automático";
        _resumeAuto.AccessibleDescription = resumeAutoTip;
        _tip.SetToolTip(_resumeAuto, resumeAutoTip);
        _resumeAuto.Click += (_, _) => _resumeAutoMode?.Invoke();
        layout.Controls.Add(_resumeAuto, 0, 2);
        layout.SetColumnSpan(_resumeAuto, 3);

        var actionMinSize = new Size(84, 70);
        var actionMargin = new Padding(4, 8, 4, 4);
        const string backgroundTip = "Tampa fechada e inatividade não suspendem o PC.";
        _background = MakeButton("Segundo plano", actionMinSize, actionMargin, 0, _smallFont, icon: PanelIcon.Lid);
        if (enableBackground is not null && disableBackground is not null)
        {
            _backgroundMenu = new ContextMenuStrip();
            Theme.StyleMenu(_backgroundMenu);
            _backgroundMenuItems = new BackgroundMenuItems(
                _backgroundMenu.Items,
                enableBackground,
                extendBackground ?? (extra => enableBackground(extra)),
                disableBackground,
                includeOffWhenInactive: false,
                onCustomTimer: customBackground,
                onToggleKeepScreenOn: toggleKeepScreenOn);
            _backgroundMenuItems.Sync(isOn: false, untilUtc: null);
            _backgroundUiSync = new BackgroundUiSync(_background, _tip, BackgroundUiLayoutStyle.CompactTwoLine, _backgroundMenuItems, dynamicToolTipEnabled: true);
            _backgroundMenu.Closed += (_, e) =>
                HandleBackgroundMenuClosed(e.CloseReason, ContainsFocus, DesktopBounds.Contains(Control.MousePosition));
            _background.Click += (_, _) =>
            {
                _backgroundUiSync.SyncMenu();
                _backgroundMenuOpen = true;
                _backgroundMenu.Show(_background, new Point(0, _background.Height));
            };
            _backgroundUiSync.UpdateToolTip();
        }
        else if (toggleBackground is not null)
        {
            _backgroundUiSync = new BackgroundUiSync(_background, _tip, BackgroundUiLayoutStyle.CompactTwoLine, dynamicToolTipEnabled: false);
            _background.Click += (_, _) => toggleBackground();
            _background.AccessibleDescription = backgroundTip;
            _tip.SetToolTip(_background, backgroundTip);
        }
        else
        {
            _backgroundUiSync = new BackgroundUiSync(_background, _tip, BackgroundUiLayoutStyle.CompactTwoLine, dynamicToolTipEnabled: false);
            _background.AccessibleDescription = backgroundTip;
            _tip.SetToolTip(_background, backgroundTip);
        }

        _screen = MakeButton("Desligar tela", actionMinSize, actionMargin, 0, _smallFont, icon: PanelIcon.Power);
        _screen.AccessibleDescription = ScreenTip;
        _tip.SetToolTip(_screen, ScreenTip);
        _screen.Click += (_, _) => { Hide(); turnOffDisplay(); };

        const string toolsTip = "Limpeza e otimização (abre o painel completo na aba Ferramentas)";
        _tools = MakeButton("Ferramentas", actionMinSize, actionMargin, 0, _smallFont, icon: PanelIcon.Sliders);
        _tools.AccessibleDescription = toolsTip;
        _tip.SetToolTip(_tools, toolsTip);
        _tools.Click += (_, _) => { Hide(); openTools(); };

        layout.Controls.Add(_background, 0, 4);
        layout.Controls.Add(_screen, 1, 4);
        layout.Controls.Add(_tools, 2, 4);

        const string refreshUnavailableTip = "Não foi possível ler a taxa de atualização do monitor.";
        _refreshRate = MakeButton("Tela: -- Hz", new Size(0, 36), new Padding(4), 0, _smallFont);
        _refreshRate.Enabled = false;
        _refreshRate.AccessibleDescription = refreshUnavailableTip;
        _tip.SetToolTip(_refreshRate, refreshUnavailableTip);
        if (toggleRefreshRate is not null)
            _refreshRate.Click += (_, _) => toggleRefreshRate();
        layout.Controls.Add(_refreshRate, 0, 5);
        layout.SetColumnSpan(_refreshRate, 3);

        const string clamshellBadgeTip = "Monitor externo na tomada: fechar a tampa não suspende o PC.";
        _clamshellBadge = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = _captionFont,
            BackColor = Theme.Border,
            ForeColor = Theme.Accent,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(4),
            Text = "Tampa fechada automática ativa",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            AccessibleName = "Tampa fechada automática ativa",
            AccessibleDescription = clamshellBadgeTip,
        };
        _tip.SetToolTip(_clamshellBadge, clamshellBadgeTip);
        layout.Controls.Add(_clamshellBadge, 0, 6);
        layout.SetColumnSpan(_clamshellBadge, 3);

        _full = MakeButton("Abrir painel completo", new Size(0, 44), new Padding(4), 0);
        _full.Click += (_, _) => { Hide(); openFull(); };
        layout.Controls.Add(_full, 0, 7);
        layout.SetColumnSpan(_full, 3);

        Controls.Add(layout);

        ResumeLayout(true);
        SetCustomProfiles(null); // só depois do ajuste automático de DPI: as medidas já saem escaladas, e antes dele seriam escaladas duas vezes
    }

    /// <summary>Formata o tooltip de um botão de modo com nome completo, descrição e atalho global quando houver.</summary>
    internal static string FormatModeToolTip(PowerMode mode, string? cycleModeShortcut) =>
        FormatModeToolTip(mode, new HotkeyHintSet(CycleMode: cycleModeShortcut));

    /// <summary>Formata o tooltip de um botão de modo com nome completo, descrição e atalhos globais ativos.</summary>
    internal static string FormatModeToolTip(PowerMode mode, HotkeyHintSet shortcuts)
    {
        var normalized = (shortcuts ?? HotkeyHintSet.Empty).Normalized();
        var lines = new List<string> { mode.Name, mode.Description };
        if (normalized.ForMode(mode.Name) is { } direct)
            lines.Add($"Atalho: {direct}");
        if (normalized.CycleMode is { } cycle)
            lines.Add($"Alternar modo: {cycle}");
        if (normalized.CycleModeBackward is { } cycleBack)
            lines.Add($"Modo anterior: {cycleBack}");
        return string.Join("\n", lines);
    }

    internal static string FormatModeAccessibleDescription(PowerMode mode, HotkeyHintSet shortcuts)
    {
        var normalized = (shortcuts ?? HotkeyHintSet.Empty).Normalized();
        var parts = new List<string> { mode.Description };
        if (normalized.ForMode(mode.Name) is { } direct)
            parts.Add($"Atalho: {direct}.");
        if (normalized.CycleMode is { } cycle)
            parts.Add($"Atalho para alternar modo: {cycle}.");
        if (normalized.CycleModeBackward is { } cycleBack)
            parts.Add($"Modo anterior: {cycleBack}.");
        return string.Join(" ", parts);
    }

    /// <summary>Reconstrói a grade de modos e as linhas de navegação por teclado ao alterar perfis personalizados.</summary>
    public void SetCustomProfiles(IEnumerable<CustomPowerProfile>? customProfiles)
    {
        var modes = PowerService.AllModes(customProfiles);
        int dpi = EffectiveDpi;
        var (modeMinSize, modeMaxSize, modeMargin, modePadding) = ComputeModeButtonMetrics(dpi);
        SuspendLayout();
        _modeGridPanel.SuspendLayout();
        try
        {
            ApplyPanelWidthBounds(dpi);

            foreach (var old in _modeButtons.Values)
            {
                _tip.SetToolTip(old, null);
                _modeGridPanel.Controls.Remove(old);
                old.Dispose();
            }
            _modeButtons.Clear();
            _modeGridPanel.Controls.Clear();
            _modeGridPanel.RowStyles.Clear();

            int rows = (modes.Length + 2) / 3;
            _modeGridPanel.RowCount = rows;
            for (int r = 0; r < rows; r++)
                _modeGridPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var modeGrid = new Button[modes.Length];
            int tabIndex = 0;
            for (int i = 0; i < modes.Length; i++)
            {
                var m = modes[i];
                var b = MakeButton(m.Name, modeMinSize, modeMargin, tabIndex++, maxSize: modeMaxSize, padding: modePadding, autoEllipsis: true);
                b.Click += (_, _) => _applyMode(m);
                b.AccessibleDescription = FormatModeAccessibleDescription(m, _shortcuts);
                _tip.SetToolTip(b, FormatModeToolTip(m, _shortcuts));
                Theme.Highlight(b, m == _currentMode);
                _modeButtons[m] = b;
                modeGrid[i] = b;
                _modeGridPanel.Controls.Add(b, i % 3, i / 3);
            }

            _resumeAuto.TabIndex = tabIndex++;
            _background.TabIndex = tabIndex++;
            _screen.TabIndex = tabIndex++;
            _tools.TabIndex = tabIndex++;
            _refreshRate.TabIndex = tabIndex++;
            _full.TabIndex = tabIndex;

            _modeGrid = modeGrid;
            RebuildNavRows();
        }
        finally
        {
            _modeGridPanel.ResumeLayout(true);
            ResumeLayout(true);
        }
    }

    private void RebuildNavRows()
    {
        List<Button[]> nav = [];
        for (int i = 0; i < _modeGrid.Length; i += 3)
        {
            int len = Math.Min(3, _modeGrid.Length - i);
            nav.Add(_modeGrid[i..(i + len)]);
        }
        if (_autoState == AutoModeState.Overridden)
            nav.Add([_resumeAuto]);
        nav.Add([_background, _screen, _tools]);
        nav.Add([_refreshRate]);
        nav.Add([_full]);
        _navRows = [.. nav];
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RescaleDpi(e.DeviceDpiOld, e.DeviceDpiNew);
    }

    /// <summary>Reescala fontes não herdadas, limites de largura do painel e botões de modo ao trocar de DPI.</summary>
    internal void RescaleDpi(int oldDpi, int newDpi)
    {
        // Na troca de monitor o WinForms reescala só a fonte herdada; as definidas à parte têm de acompanhar.
        float k = Theme.DpiFontSet.ScaleFactor(oldDpi, newDpi);
        if (k == 1f) return; // fonte igual em valor não é trocada, e a antiga seria descartada em uso

        _scaledDpi = newDpi;
        SuspendLayout();
        _modeGridPanel.SuspendLayout();
        try
        {
            _smallFont = Rescale(_smallFont, k);
            _captionFont = Rescale(_captionFont, k);
            _headerFont = Rescale(_headerFont, k);
            ApplyPanelWidthBounds(newDpi);

            var (modeMinSize, modeMaxSize, modeMargin, modePadding) = ComputeModeButtonMetrics(newDpi);
            foreach (var b in _modeButtons.Values)
            {
                b.MinimumSize = modeMinSize;
                b.MaximumSize = modeMaxSize;
                b.Margin = modeMargin;
                b.Padding = modePadding;
            }
        }
        finally
        {
            _modeGridPanel.ResumeLayout(true);
            ResumeLayout(true);
        }
    }

    private void ApplyPanelWidthBounds(int dpi)
    {
        // Presa a uma borda, a janela ganha a sobra das duas curvas ao longo dela; o conteúdo continua com a mesma largura.
        int ear = Theme.Scale(PillShape.EarLogical, dpi), pad = Theme.Scale(PanelLogicalPadding, dpi);
        int earX = _edge is DockEdges.Top or DockEdges.Bottom ? ear : 0, earY = _edge is DockEdges.Left or DockEdges.Right ? ear : 0;
        Padding = new Padding(pad + earX, pad + earY, pad + earX, pad + earY);
        MaximumSize = new Size(Theme.Scale(LogicalMaxWidth, dpi) + 2 * earX, short.MaxValue); // altura livre: 0 seria tratado como limite em WM_GETMINMAXINFO
        MinimumSize = new Size(Theme.Scale(LogicalMinWidth, dpi) + 2 * earX, 0);
        UpdateModeCaptionWrap(dpi);
    }

    /// <summary>Calcula a largura máxima de quebra para o título do cabeçalho sem sobrepor a temperatura nem estourar a largura do painel.</summary>
    internal static int ComputeModeCaptionMaxWidth(
        int panelMaxBodyWidth,
        int panelPaddingHorizontal,
        int temperatureWidth,
        int captionMarginHorizontal,
        int temperatureMarginHorizontal,
        int minWidth)
    {
        int headerInner = panelMaxBodyWidth - panelPaddingHorizontal;
        int available = headerInner - temperatureWidth - captionMarginHorizontal - temperatureMarginHorizontal;
        return Math.Max(minWidth, available);
    }

    private void UpdateModeCaptionWrap(int dpi)
    {
        if (_updatingCaptionWrap || _modeCaption is null || _temperature is null) return;
        int padH = 2 * Theme.Scale(PanelLogicalPadding, dpi) + (_header?.Padding.Horizontal ?? 0);
        int tempW = string.IsNullOrEmpty(_temperature.Text) ? 0 : _temperature.GetPreferredSize(Size.Empty).Width;
        int maxW = ComputeModeCaptionMaxWidth(
            Theme.Scale(LogicalMaxWidth, dpi),
            padH,
            tempW,
            _modeCaption.Margin.Horizontal,
            _temperature.Margin.Horizontal,
            Theme.Scale(MinCaptionWrapLogicalWidth, dpi));
        var target = new Size(maxW, 0);
        if (_modeCaption.MaximumSize == target) return;
        _updatingCaptionWrap = true;
        try
        {
            _modeCaption.MaximumSize = target;
        }
        finally
        {
            _updatingCaptionWrap = false;
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        UpdateModeCaptionWrap(EffectiveDpi);
        base.OnLayout(levent);
    }

    /// <summary>Borda da tela em que o painel vai abrir (a mesma da pílula), ou nenhuma quando ele fica solto.</summary>
    public void SetEdge(DockEdges edge)
    {
        if (_edge == edge) return;
        _edge = edge;
        ApplyPanelWidthBounds(EffectiveDpi);
        PerformLayout();
        RefreshShape();
        Invalidate();
    }

    /// <summary>Segura a forma no tamanho de <paramref name="origin"/> antes de mostrar, para a janela não piscar inteira.</summary>
    public void PrepareOpen(Rectangle origin)
    {
        if (Motion.Enabled) HoldBody(origin);
    }

    /// <summary>Cresce de <paramref name="origin"/> (a pílula ou os detalhes) até o tamanho final.</summary>
    public void OpenFrom(Rectangle origin) => StartMorph(origin, null, Motion.OpenMs);

    /// <summary>Temperatura no canto do cabeçalho, na mesma cor da pílula.</summary>
    public void SetTemperature(double? celsius, MetricThresholds thresholds)
    {
        bool known = celsius is { } c && double.IsFinite(c);
        _temperature.Text = known ? $"{celsius:0}°" : "";
        _temperature.ForeColor = known ? TrayIconRenderer.TempColor(celsius!.Value, thresholds.CpuAlertCelsius) : Muted;
        _temperature.AccessibleName = known ? $"Temperatura: {celsius:0} graus" : "Temperatura: indisponível";
        UpdateModeCaptionWrap(EffectiveDpi);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (Visible) SyncBackdrop();
        else StopMorph();
        base.OnVisibleChanged(e);
        if (!Visible) _backdrop.Hide(); // depois do evento: a forma que encolhe até a pílula já está no lugar
    }

    private (Size MinSize, Size MaxSize, Padding Margin, Padding Padding) ComputeModeButtonMetrics(int dpi)
    {
        var margin = new Padding(Theme.Scale(ModeButtonLogicalMargin, dpi));
        var padding = new Padding(Theme.Scale(ModeButtonLogicalPadding, dpi));
        int textH = TextRenderer.MeasureText("Ag", Font).Height;
        int height = Math.Max(Theme.Scale(ModeButtonLogicalHeight, dpi), textH + padding.Vertical + Theme.Scale(4, dpi));
        var minSize = new Size(Theme.Scale(ModeButtonLogicalMinWidth, dpi), height);
        var maxSize = new Size(Theme.Scale(ModeButtonLogicalMaxWidth, dpi), height);
        return (minSize, maxSize, margin, padding);
    }

    private Font Rescale(Font old, float k)
    {
        var font = new Font(old.FontFamily, old.Size * k, old.Style, old.Unit);
        Replace(Controls[0]);
        old.Dispose();
        return font;

        void Replace(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (ReferenceEquals(c.Font, old)) c.Font = font;
                Replace(c);
            }
        }
    }

    private static Label Caption(string text, Padding margin, Font font) =>
        new() { Text = text, AutoSize = true, ForeColor = Fg, Font = font, BackColor = Bg, Margin = margin };

    private PanelButton MakeButton(string text, Size minSize, Padding margin, int tabIndex, Font? font = null,
        Size? maxSize = null, Padding? padding = null, bool autoEllipsis = false, PanelIcon icon = PanelIcon.None)
    {
        var b = Theme.Style(new PanelButton { Icon = icon }, text);
        b.Dock = DockStyle.Fill;
        b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        b.MinimumSize = minSize;
        if (maxSize is { } max) b.MaximumSize = max;
        b.Margin = margin;
        b.Padding = padding ?? new Padding(Theme.Scale(ModeButtonLogicalPadding, EffectiveDpi));
        b.AutoEllipsis = autoEllipsis;
        b.TabStop = true;
        b.TabIndex = tabIndex;
        if (font is not null) b.Font = font;
        return b;
    }

    internal string? GetToolTip(Control control) => _tip.GetToolTip(control);

    internal Label ModeCaptionLabel => _modeCaption;
    internal Button ScreenButton => _screen;

    /// <summary>Formata o cabeçalho da seção de modos incluindo o estado do modo automático e o atalho global ativo, quando houver.</summary>
    internal static string FormatModeCaption(PowerMode? current, bool auto, string? cycleModeShortcut,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null)
    {
        string autoSuffix = AutoMode.FormatSuffix(autoState, auto, autoReason, " · ", "Auto (pausado)");
        string baseCaption = current is null
            ? $"Modo de energia · Personalizado{autoSuffix}"
            : $"Modo de energia{autoSuffix}";
        return string.IsNullOrWhiteSpace(cycleModeShortcut)
            ? baseCaption
            : $"{baseCaption} ({cycleModeShortcut})";
    }

    /// <summary>Atualiza as dicas de atalhos globais ativos no cabeçalho e nos tooltips do painel rápido.</summary>
    public void SetShortcuts(string? displayOff, string? cycleMode, string? quickPanel) =>
        SetShortcuts(new HotkeyHintSet(DisplayOff: displayOff, CycleMode: cycleMode, QuickPanel: quickPanel));

    /// <summary>Atualiza todas as dicas de atalhos globais ativos no painel rápido.</summary>
    public void SetShortcuts(HotkeyHintSet shortcuts)
    {
        _shortcuts = (shortcuts ?? HotkeyHintSet.Empty).Normalized();

        _modeCaption.Text = FormatModeCaption(_currentMode, _auto, _shortcuts.CycleMode, _autoState, _autoReason);
        var captionParts = new List<string>();
        if (_shortcuts.CycleMode is { } cycle) captionParts.Add($"Alternar modo de energia: {cycle}");
        if (_shortcuts.CycleModeBackward is { } cycleBack) captionParts.Add($"Modo anterior: {cycleBack}");
        _tip.SetToolTip(_modeCaption, string.Join("\n", captionParts));

        foreach (var (m, b) in _modeButtons)
        {
            _tip.SetToolTip(b, FormatModeToolTip(m, _shortcuts));
            b.AccessibleDescription = FormatModeAccessibleDescription(m, _shortcuts);
        }

        _backgroundUiSync.SetToggleShortcut(_shortcuts.ToggleBackground);
        if (_backgroundMenu is null)
        {
            string bgTip = _shortcuts.ToggleBackground is not null
                ? $"{BackgroundStaticTip}\nAtalho: {_shortcuts.ToggleBackground}."
                : BackgroundStaticTip;
            _tip.SetToolTip(_background, bgTip);
            _background.AccessibleDescription = _shortcuts.ToggleBackground is not null
                ? $"{BackgroundStaticTip} Atalho: {_shortcuts.ToggleBackground}."
                : BackgroundStaticTip;
        }

        string screenTip = _shortcuts.DisplayOff is not null
            ? $"{ScreenTip}\nAtalho: {_shortcuts.DisplayOff}"
            : ScreenTip;
        _tip.SetToolTip(_screen, screenTip);
        _screen.AccessibleDescription = _shortcuts.DisplayOff is not null
            ? $"{ScreenTip} Atalho: {_shortcuts.DisplayOff}."
            : ScreenTip;

        string quickTip = _shortcuts.QuickPanel is not null
            ? $"Abrir/fechar painel rápido: {_shortcuts.QuickPanel}"
            : "";
        _tip.SetToolTip(this, quickTip);
        _tip.SetToolTip(_full, quickTip);
        AccessibleDescription = _shortcuts.QuickPanel is not null
            ? $"Atalho para abrir ou fechar o painel rápido: {_shortcuts.QuickPanel}."
            : "";
    }

    /// <summary>Formata o texto do botão de segundo plano no painel rápido.</summary>
    internal static string FormatBackgroundButtonText(
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false) =>
        BackgroundUiSync.FormatButtonText(
            BackgroundUiLayoutStyle.CompactTwoLine,
            background,
            backgroundUntilUtc,
            nowUtc,
            keepScreenOn,
            isAutoProcessLease);

    /// <summary>Formata o tooltip dinâmico do botão de segundo plano com estado, horário local de término e dica do menu.</summary>
    internal static string FormatBackgroundToolTip(
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        TimeZoneInfo? timeZone = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null) =>
        BackgroundMode.FormatToolTip(background, backgroundUntilUtc, nowUtc, timeZone, keepScreenOn, isAutoProcessLease, autoProcessName);

    /// <summary>Marca o modo atual (null = Personalizado), o estado do segundo plano, do modo automático e da tampa fechada automática.</summary>
    public void SetState(
        PowerMode? current,
        bool background,
        bool auto = false,
        DateTime? backgroundUntilUtc = null,
        DateTime? nowUtc = null,
        bool backgroundKeepScreenOn = false,
        bool backgroundAutoLease = false,
        string? backgroundAutoProcess = null,
        bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled,
        string? autoReason = null,
        PowerMode? autoWantedMode = null)
    {
        _currentMode = current;
        _auto = auto;
        _autoState = AutoMode.ResolveEffectiveState(autoState, auto);
        _autoReason = autoReason;
        _modeCaption.Text = FormatModeCaption(current, auto, _shortcuts.CycleMode, _autoState, _autoReason);
        bool showResume = _autoState == AutoModeState.Overridden;
        _resumeAuto.Visible = showResume;
        if (showResume)
        {
            _resumeAuto.Text = autoWantedMode is not null
                ? $"Retomar automático ({autoWantedMode.Name})"
                : "Retomar automático";
            string tip = autoWantedMode is not null
                ? (!string.IsNullOrWhiteSpace(autoReason)
                    ? $"Retomar modo automático: aplicar {autoWantedMode.Name} ({autoReason})."
                    : $"Retomar modo automático: aplicar {autoWantedMode.Name}.")
                : "Reaplica imediatamente o modo de energia definido pelas regras do modo automático.";
            _tip.SetToolTip(_resumeAuto, tip);
            _resumeAuto.AccessibleDescription = tip;
        }
        else
        {
            _resumeAuto.Text = "Retomar automático";
        }
        RebuildNavRows();
        foreach (var (m, b) in _modeButtons) Theme.Highlight(b, m == current);
        _backgroundUiSync.Apply(
            BackgroundUiState.Normalize(background, backgroundUntilUtc, backgroundKeepScreenOn, backgroundAutoLease, backgroundAutoProcess),
            nowUtc);
        _clamshellBadge.Visible = clamshell;
    }

    /// <summary>Formata o texto do botão de taxa de atualização no painel rápido.</summary>
    internal static string FormatRefreshRateButtonText(RefreshRateInfo? info, bool autoActive)
    {
        if (info is not { } rates) return "Tela: -- Hz";
        if (!rates.CanToggle) return $"Tela: {rates.CurrentHz} Hz (única)";
        return autoActive ? $"Tela: {rates.CurrentHz} Hz · automático" : $"Tela: {rates.CurrentHz} Hz";
    }

    /// <summary>Atualiza o botão de taxa de atualização com o estado do monitor e do modo automático.</summary>
    public void SetRefreshRate(RefreshRateInfo? info, bool autoActive = false)
    {
        _refreshRate.Text = FormatRefreshRateButtonText(info, autoActive);
        if (info is not { } rates)
        {
            _refreshRate.Enabled = false;
            const string tip = "Não foi possível ler a taxa de atualização do monitor.";
            _refreshRate.AccessibleDescription = tip;
            _tip.SetToolTip(_refreshRate, tip);
            Theme.Highlight(_refreshRate, false);
            return;
        }

        if (!rates.CanToggle)
        {
            _refreshRate.Enabled = false;
            string tip = $"O monitor atual só suporta {rates.CurrentHz} Hz nesta resolução.";
            _refreshRate.AccessibleDescription = tip;
            _tip.SetToolTip(_refreshRate, tip);
            Theme.Highlight(_refreshRate, false);
            return;
        }

        _refreshRate.Enabled = true;
        string toggleTip = autoActive
            ? $"Alterna entre {rates.LowHz} Hz e {rates.HighHz} Hz (clique para mudar para {rates.ToggleTarget} Hz). Modo automático ativo."
            : $"Alterna entre {rates.LowHz} Hz e {rates.HighHz} Hz (clique para mudar para {rates.ToggleTarget} Hz).";
        _refreshRate.AccessibleDescription = toggleTip;
        _tip.SetToolTip(_refreshRate, toggleTip);
        Theme.Highlight(_refreshRate, rates.CurrentHz > rates.LowHz);
    }

    /// <summary>Atualiza a contagem regressiva exibida no botão do segundo plano sem mexer nos outros botões.</summary>
    public void RefreshBackgroundCountdown(DateTime? nowUtc = null) =>
        _backgroundUiSync.RefreshCountdown(nowUtc);

    /// <summary>Coloca o foco inicial no botão do modo ativo (ou no primeiro modo quando Personalizado).</summary>
    public void FocusActiveMode()
    {
        var target = _currentMode is { } m && _modeButtons.TryGetValue(m, out var b)
            ? b
            : _modeButtons[PowerService.Modes[0]];
        ActiveControl = target;
        target.Focus();
    }

    /// <summary>Move o foco na grade de linhas de tamanho variável sem sair do painel.</summary>
    internal static (int Row, int Col) NavigateGrid(int row, int col, int[] rowLengths, Keys key) => key switch
    {
        Keys.Left => (row, Math.Max(0, col - 1)),
        Keys.Right => (row, Math.Min(rowLengths[row] - 1, col + 1)),
        Keys.Up => (Math.Max(0, row - 1), Math.Min(col, rowLengths[Math.Max(0, row - 1)] - 1)),
        Keys.Down => (Math.Min(rowLengths.Length - 1, row + 1), Math.Min(col, rowLengths[Math.Min(rowLengths.Length - 1, row + 1)] - 1)),
        _ => (row, col),
    };

    internal enum BackgroundMenuCloseAction
    {
        None,
        Hide,
        Reactivate,
    }

    /// <summary>Classifica o que fazer com o painel rápido quando o menu de segundo plano fecha.</summary>
    internal static BackgroundMenuCloseAction ClassifyBackgroundMenuClose(
        ToolStripDropDownCloseReason reason,
        bool containsFocus,
        bool pointerInsidePanel) => reason switch
        {
            ToolStripDropDownCloseReason.AppFocusChange => BackgroundMenuCloseAction.Hide,
            ToolStripDropDownCloseReason.AppClicked => containsFocus || pointerInsidePanel
                ? BackgroundMenuCloseAction.None
                : BackgroundMenuCloseAction.Hide,
            ToolStripDropDownCloseReason.Keyboard or ToolStripDropDownCloseReason.ItemClicked =>
                BackgroundMenuCloseAction.Reactivate,
            _ => BackgroundMenuCloseAction.None,
        };

    /// <summary>Atualiza o estado do painel rápido ao fechar o menu de segundo plano.</summary>
    internal void HandleBackgroundMenuClosed(ToolStripDropDownCloseReason reason, bool containsFocus, bool pointerInsidePanel)
    {
        _backgroundMenuOpen = false;
        if (!Visible || IsDisposed) return;

        switch (ClassifyBackgroundMenuClose(reason, containsFocus, pointerInsidePanel))
        {
            case BackgroundMenuCloseAction.Hide:
                Hide();
                break;
            case BackgroundMenuCloseAction.Reactivate:
                Activate();
                ActiveControl = _background;
                _background.Focus();
                break;
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_backgroundMenuOpen) return;
        Hide(); // clicar fora fecha
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            List<Button[]> activeRows = [];
            foreach (var row in _navRows)
            {
                var enabled = Array.FindAll(row, b => b.Visible && b.Enabled);
                if (enabled.Length > 0) activeRows.Add(enabled);
            }
            for (int r = 0; r < activeRows.Count; r++)
            {
                int c = Array.IndexOf(activeRows[r], ActiveControl);
                if (c < 0) continue;
                var lengths = new int[activeRows.Count];
                for (int i = 0; i < activeRows.Count; i++) lengths[i] = activeRows[i].Length;
                var (nr, nc) = NavigateGrid(r, c, lengths, keyData);
                var target = activeRows[nr][nc];
                ActiveControl = target;
                target.Focus();
                return true;
            }
            FocusActiveMode();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _backdrop.Dispose();
        _backgroundMenuItems?.Dispose();
        _backgroundMenu?.Dispose();
        _tip.Dispose();
        _smallFont.Dispose();
        _captionFont.Dispose();
        _headerFont.Dispose();
        _baseFont.Dispose();
    }
}
