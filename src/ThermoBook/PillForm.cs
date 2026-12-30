using System.Drawing.Drawing2D;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Valores já arredondados da pílula (null = indisponível, mostra "–"): a janela só se redesenha quando algum muda.</summary>
internal readonly record struct PillState(
    int? Temp,
    int? Cpu,
    int? Gpu,
    int? Ram,
    int? Disk,
    int? Battery = null,
    int? GpuTemp = null,
    bool BatteryPlugged = false,
    string? NetDown = null,
    string? NetUp = null,
    string? NetAccessible = null)
{
    public static PillState From(Snapshot s) => new(
        Round(s.TempMax), Round(s.CpuUse), Round(s.Gpu), Round(s.RamPercent), Round(s.DiskActive),
        s.Battery is { HasBattery: true } b ? Round(b.Percent) : null,
        Round(s.GpuTemp),
        s.Battery is { HasBattery: true, Plugged: true },
        s.Network is { IsAvailable: true } net && double.IsFinite(net.DownloadBytesPerSec)
            ? $"↓{NetworkFormatter.FormatCompactPillRate(net.DownloadBytesPerSec)}"
            : null,
        s.Network is { IsAvailable: true } netUp && double.IsFinite(netUp.UploadBytesPerSec)
            ? $"↑{NetworkFormatter.FormatCompactPillRate(netUp.UploadBytesPerSec)}"
            : null,
        s.Network is { IsAvailable: true } netAcc
            && double.IsFinite(netAcc.DownloadBytesPerSec)
            && double.IsFinite(netAcc.UploadBytesPerSec)
            ? NetworkFormatter.FormatAccessiblePillText(netAcc)
            : null);

    private static int? Round(double? v) => v is { } d && double.IsFinite(d) ? (int)Math.Round(d) : null;
}

/// <summary>
/// Cápsula flutuante (DESIGN.md). Não rouba o foco, fica fora da barra de tarefas e do Alt+Tab.
/// Vertical (presa a borda lateral) ou horizontal (topo/base), com o mesmo layout (<see cref="PillLayout"/>).
/// </summary>
internal sealed class PillForm : FloatingForm
{
    private static readonly Color Fg = Theme.Fg;

    private static readonly Color Muted = Theme.Muted, Track = Theme.Border,
        CpuColor = Theme.Cpu, GpuColor = Theme.Gpu, RamColor = Theme.Ram, DiskColor = Theme.Disk, BatteryColor = Theme.TempOk,
        NetworkColor = Theme.Network;

    private PillState? _state;
    private MetricThresholds _thresholds = MetricThresholds.Default;
    private string? _monitor;
    private Dictionary<string, PillPosition>? _positions;
    private bool _dragging;
    private bool _pressed;
    private bool _lockPosition;

    /// <summary>Quando true, impede arrastar a pílula mantendo o clique simples ativo.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool LockPosition
    {
        get => _lockPosition;
        set
        {
            if (_lockPosition == value) return;
            _lockPosition = value;
            if (value) CancelActiveDrag();
        }
    }

    protected override void OnClickThroughChanged()
    {
        base.OnClickThroughChanged();
        if (ClickThrough) CancelActiveDrag();
    }

    private void CancelActiveDrag()
    {
        _dragging = false;
        _moved = false;
        _pressed = false;
    }

    protected override bool UsesAlphaSurface => true;
    protected override bool SurfaceHidden => _flyoutCovering || _panelCovering;
    protected override Color? BorderColor => AttachedEdge == DockEdges.None ? Theme.Border : null;
    protected override float ShapeRadius => PillShape.RestRadiusLogical * _scale;
    protected override float ShapeEar => PillShape.EarLogical * _scale * (_earsGrowing && IsMorphing ? Motion.Ease(MorphTime) : 1f);
    protected override RectangleF BodyBounds =>
        PillShape.Body(ClientSize, _orientation == Orientation.Horizontal, (float)Math.Round(PillShape.EarLogical * _scale));
    protected override DockEdges AttachedEdge =>
        PillDock.MainEdge(PillDock.Edges(Bounds, Screen.FromControl(this).WorkingArea), _orientation);

    /// <summary>Borda em que a pílula está presa agora; os detalhes e o painel rápido crescem dela.</summary>
    internal DockEdges DockEdge => AttachedEdge;

    private bool _flyoutCovering, _panelCovering, _earsGrowing;

    /// <summary>Os detalhes estão por cima: a pílula não aparece por baixo.</summary>
    internal void CoverByFlyout(bool covered) => SetCover(ref _flyoutCovering, covered);

    /// <summary>O painel rápido está por cima: a pílula não aparece por baixo.</summary>
    internal void CoverByPanel(bool covered) => SetCover(ref _panelCovering, covered);

    private void SetCover(ref bool flag, bool covered)
    {
        if (flag == covered || IsDisposed) return;
        flag = covered;
        Invalidate();
    }

    /// <summary>Posição final escolhida pelo usuário (monitor + posição) para salvar no settings.json.</summary>
    public event Action<string, PillPosition>? PlacementChanged;

    /// <summary>Clique simples (soltou sem arrastar).</summary>
    public event Action? Clicked;
    private Point _downAt;
    private bool _moved;
    private PowerMode? _mode;
    internal PowerMode? Mode => _mode;
    internal bool Background => _background;
    internal bool Clamshell => _clamshell;
    internal DateTime? BackgroundUntilUtc => _backgroundUntilUtc;
    private bool _background;
    private bool _clamshell;
    private DateTime? _backgroundUntilUtc;
    private Orientation _orientation = Orientation.Vertical;
    private PillMetric[] _metrics = [.. PillMetrics.Default];
    private PillItem[] _items = [];
    internal IReadOnlyList<PillMetric> Metrics => _metrics;
    private float _scale = 1f;
    private Font? _font, _tempFont, _smallFont;
    private readonly double[] _ringFrom = new double[Enum.GetValues<PillMetric>().Length];
    private readonly System.Windows.Forms.Timer _ringTimer = new() { Interval = 30 };
    private long _ringStart;
    private readonly StringFormat _fmt = new(StringFormat.GenericTypographic)
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap,
    };
    private readonly Dictionary<Color, SolidBrush> _brushes = [];
    private Pen? _ringPen;
    private float _ringPenWidth;

    public PillForm()
    {
        Text = "Pílula do ThermoBook";
        AccessibleName = "Pílula do ThermoBook";
        // Tamanhos em pixels de 96 DPI escalados pelo DPI do monitor (PerMonitorV2 no csproj).
        _scale = DeviceDpi / 96f;
        Relayout();
        ApplyFonts();
        _ringTimer.Tick += (_, _) =>
        {
            if (RingTime >= 1) _ringTimer.Stop();
            Invalidate();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private (Size Vertical, Size Horizontal) Sizes() =>
        (PillLayout.Compute(Orientation.Vertical, _scale, _metrics).Size, PillLayout.Compute(Orientation.Horizontal, _scale, _metrics).Size);

    private static List<(string Key, Rectangle Area)> Screens() =>
        Screen.AllScreens.Select(s => (PillDock.MonitorKey(s.DeviceName, s.Bounds), s.WorkingArea)).ToList();

    /// <summary>Posiciona a pílula: a salva do monitor atual, ou o canto padrão do monitor principal se ele sumiu.</summary>
    public void Restore(string? monitor, Dictionary<string, PillPosition>? positions)
    {
        if (IsDisposed) return;
        _monitor = monitor;
        _positions = positions;
        var (v, h) = Sizes();
        var primary = Screen.PrimaryScreen!;
        var (key, r) = PillDock.Resolve(_monitor, _positions, Screens(), PillDock.MonitorKey(primary.DeviceName, primary.Bounds), v, h);
        _monitor = key;
        PillOrientation = r.Orientation;
        Location = r.Location;
    }

    /// <summary>Cabo desligado ou resolução trocada: a posição antiga pode estar fora de qualquer tela.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        this.Post(() => Restore(_monitor, _positions)); // o evento vem de outra thread

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        float nextScale = e.DeviceDpiNew / 96f;
        if (nextScale != _scale)
        {
            _scale = nextScale;
            ApplyFonts();
        }
        Relayout();
        if (!_dragging) SnapToEdge(); // no arraste quem posiciona é o próximo movimento do mouse
        Invalidate();
    }

    private void ApplyFonts()
    {
        var (prev, prevTemp, prevSmall) = (_font, _tempFont, _smallFont);
        _font = Theme.UiSemiboldFont(12.5f * _scale, GraphicsUnit.Pixel);
        _tempFont = Theme.UiFont(15 * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _smallFont = Theme.UiFont(9.5f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        Font = _font; // atribui a nova antes de descartar a anterior
        prev?.Dispose();
        prevTemp?.Dispose();
        prevSmall?.Dispose();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_lockPosition)
        {
            _pressed = true;
            _dragging = false;
            _moved = false;
            return;
        }
        _pressed = false;
        _dragging = true;
        _downAt = MousePosition;
        _moved = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_lockPosition || !_dragging) return;
        if (Math.Abs(MousePosition.X - _downAt.X) > 3 || Math.Abs(MousePosition.Y - _downAt.Y) > 3) _moved = true;
        if (_moved) DragTo(MousePosition);
    }

    /// <summary>Continua, na pílula, um arraste que começou nos detalhes abertos por cima dela.</summary>
    internal void ContinueDrag()
    {
        if (_lockPosition || ClickThrough || IsDisposed) return;
        _pressed = false;
        _dragging = _moved = true;
        Capture = true;
        DragTo(MousePosition);
    }

    /// <summary>Clique vindo dos detalhes abertos por cima da pílula.</summary>
    internal void RaiseClicked() => Clicked?.Invoke();

    private void DragTo(Point cursor)
    {
        var (v, h) = Sizes();
        var area = Screen.FromPoint(cursor).WorkingArea;
        MoveAnimated(PillDock.Drag(cursor, v, h, area, (int)Math.Round(PillDock.DragThresholdLogical * _scale)), cursor);
    }

    /// <summary>Leva a pílula para a posição; ao trocar de borda, a forma nova se abre a partir de onde a antiga estava.</summary>
    private void MoveAnimated(DockResult to, Point cursor)
    {
        var before = ScreenBody;
        var edge = AttachedEdge;
        var orientation = _orientation;
        PillOrientation = to.Orientation;
        Location = to.Location;
        if (AttachedEdge == edge && _orientation == orientation) return;

        var from = Rectangle.Intersect(before, new Rectangle(Location, Size));
        if (from.Width <= 0 || from.Height <= 0) from = Rectangle.Intersect(new Rectangle(cursor.X - 8, cursor.Y - 8, 16, 16), new Rectangle(Location, Size));
        if (from.Width <= 0 || from.Height <= 0) return;
        _earsGrowing = true;
        StartMorph(from, null, Motion.DockMs, () => _earsGrowing = false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_pressed)
        {
            _pressed = false;
            if (e.Button == MouseButtons.Left) Clicked?.Invoke();
            return;
        }
        if (!_dragging) return;
        _dragging = false;
        if (!_moved) { Clicked?.Invoke(); return; }
        DragTo(MousePosition);
        var scr = Screen.FromControl(this);
        var key = PillDock.MonitorKey(scr.DeviceName, scr.Bounds);
        var pos = new PillPosition(Left, Top, _orientation == Orientation.Horizontal);
        _monitor = key;
        (_positions ??= [])[key] = pos;
        PlacementChanged?.Invoke(key, pos);
    }

    /// <summary>Encaixa na borda mais próxima (a até 24 px lógicos) do monitor onde a pílula está.</summary>
    private void SnapToEdge(Size? previousSize = null)
    {
        var (v, h) = Sizes();
        var area = Screen.FromControl(this).WorkingArea;
        var r = PillDock.Snap(Location, previousSize ?? Size, _orientation, v, h, area, (int)Math.Round(PillDock.ThresholdLogical * _scale));
        PillOrientation = r.Orientation;
        Location = r.Location;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.Dispose(disposing);
        if (!disposing) return;
        _ringTimer.Dispose();
        _fmt.Dispose();
        foreach (var b in _brushes.Values) b.Dispose();
        _brushes.Clear();
        _ringPen?.Dispose();
        _ringPen = null;
        _ringPenWidth = 0f;
        _font?.Dispose();
        _font = null;
        _tempFont?.Dispose();
        _tempFont = null;
        _smallFont?.Dispose();
        _smallFont = null;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Orientation PillOrientation
    {
        get => _orientation;
        set { if (_orientation == value) return; _orientation = value; Relayout(); Invalidate(); }
    }

    /// <summary>Atualiza os indicadores visíveis em ordem fixa, redimensionando e reencaixando a pílula na borda.</summary>
    public void SetMetrics(IEnumerable<PillMetric>? metrics)
    {
        if (IsDisposed) return;
        var next = PillMetrics.Normalize(metrics);
        if (_metrics.AsSpan().SequenceEqual(next)) return;
        var previousSize = Size;
        _metrics = next;
        Relayout();
        SnapToEdge(previousSize);
        Invalidate();
    }

    private void Relayout()
    {
        (var size, _items) = PillLayout.Compute(_orientation, _scale, _metrics);
        ClientSize = size;
    }

    /// <summary>Modo atual (null = Personalizado), se o segundo plano ou a tampa fechada automática estão ligados e se o modo veio do modo automático.</summary>
    public void SetMode(PowerMode? mode, bool background, bool auto = false, DateTime? backgroundUntilUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null)
    {
        Auto = auto; // só texto (flyout e leitor de tela): não muda o desenho
        AutoState = AutoMode.ResolveEffectiveState(autoState, auto);
        AutoReason = autoReason;
        _backgroundUntilUtc = background ? backgroundUntilUtc : null;
        if (_mode == mode && _background == background && _clamshell == clamshell) return;
        _mode = mode;
        _background = background;
        _clamshell = clamshell;
        Invalidate();
    }

    internal bool Auto { get; private set; }
    internal AutoModeState AutoState { get; private set; }
    internal string? AutoReason { get; private set; }

    /// <summary>Atualiza os limites de aviso por métrica e força o redesenho imediato da pílula.</summary>
    public void SetThresholds(MetricThresholds thresholds)
    {
        if (_thresholds == thresholds) return;
        _thresholds = thresholds;
        if (!IsDisposed) Invalidate();
    }

    internal int PushInvalidationCount { get; private set; }

    /// <summary>Indica se a mudança entre dois estados altera algum indicador atualmente visível na pílula.</summary>
    internal static bool HasVisibleChange(PillState? previous, PillState next, ReadOnlySpan<PillMetric> metrics, MetricThresholds thresholds)
    {
        if (previous is not { } prev) return true;
        if (prev == next) return false;

        foreach (var metric in metrics)
        {
            switch (metric)
            {
                case PillMetric.Temp:
                    if (prev.Temp != next.Temp) return true;
                    break;
                case PillMetric.Cpu:
                    if (prev.Cpu != next.Cpu) return true;
                    break;
                case PillMetric.Gpu:
                    if (prev.Gpu != next.Gpu) return true;
                    if (thresholds.GpuAlertCelsius is not null && prev.GpuTemp != next.GpuTemp) return true;
                    break;
                case PillMetric.Ram:
                    if (prev.Ram != next.Ram) return true;
                    break;
                case PillMetric.Disk:
                    if (prev.Disk != next.Disk) return true;
                    break;
                case PillMetric.Battery:
                    if (prev.Battery != next.Battery) return true;
                    if (thresholds.LowBatteryAlertPercent is not null && prev.BatteryPlugged != next.BatteryPlugged) return true;
                    break;
                case PillMetric.Network:
                    if (!string.Equals(prev.NetDown, next.NetDown, StringComparison.Ordinal)
                        || !string.Equals(prev.NetUp, next.NetUp, StringComparison.Ordinal))
                        return true;
                    break;
            }
        }

        return false;
    }

    /// <summary>Chamado a cada segundo; só redesenha se algum indicador visível mudou.</summary>
    public void Push(Snapshot s)
    {
        var next = PillState.From(s);
        var prev = _state;
        AnimateRings(prev, next);
        _state = next;
        if (!HasVisibleChange(prev, next, _metrics, _thresholds)) return;
        PushInvalidationCount++;
        Invalidate();
    }

    private double RingTime => _ringTimer.Enabled
        ? System.Diagnostics.Stopwatch.GetElapsedTime(_ringStart).TotalMilliseconds / Motion.RingMs
        : 1;

    /// <summary>Anima os anéis só quando algum valor visível dá um salto; oscilação pequena muda direto e não gasta quadros.</summary>
    private void AnimateRings(PillState? prev, PillState next)
    {
        bool jump = false;
        foreach (var metric in _metrics)
        {
            double shown = RingValue(metric, ValueFor(metric, prev) ?? 0);
            _ringFrom[(int)metric] = shown;
            if (metric is PillMetric.Temp or PillMetric.Mode or PillMetric.Network) continue;
            jump |= Math.Abs((ValueFor(metric, next) ?? 0) - shown) >= Motion.RingMinDelta;
        }
        _ringTimer.Stop();
        if (!jump || !Visible || SurfaceHidden || !Motion.Enabled) return;
        _ringStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _ringTimer.Start();
    }

    private double RingValue(PillMetric metric, double target)
    {
        double from = _ringFrom[(int)metric];
        return from + (target - from) * Motion.Ease(RingTime);
    }

    private SolidBrush BrushFor(Color color)
    {
        if (!_brushes.TryGetValue(color, out var brush))
        {
            brush = new SolidBrush(color);
            _brushes[color] = brush;
        }
        return brush;
    }

    private Pen RingPen()
    {
        float width = Math.Max(1f, _scale);
        if (_ringPen is null || _ringPenWidth != width)
        {
            var next = new Pen(Fg, width);
            _ringPen?.Dispose();
            _ringPen = next;
            _ringPenWidth = width;
        }
        return _ringPen;
    }

    protected override void PaintContent(Graphics g)
    {
        PaintItems(g);
        if (IsMorphing) FadeContent(g, Motion.Ramp(MorphTime, 0.05, 0.45));
    }

    /// <summary>Desenha os indicadores nas coordenadas da pílula; os detalhes reaproveitam para esmaecer de um para o outro.</summary>
    internal void PaintItems(Graphics g)
    {
        var st = _state ?? new PillState(null, null, null, null, null, null);
        int count = Math.Min(_metrics.Length, _items.Length);
        for (int i = 0; i < count; i++)
        {
            var metric = _metrics[i];
            var item = _items[i];
            if (metric == PillMetric.Mode)
            {
                DrawModeDot(g, item.Value);
                continue;
            }
            if (metric == PillMetric.Network)
            {
                DrawNetworkSlot(g, item.Value, st);
                continue;
            }
            int? value = ValueFor(metric, st);
            Color color = ColorFor(metric, st, _thresholds);
            if (metric == PillMetric.Temp)
            {
                DrawTemp(g, item.Value, value, color);
                continue;
            }
            bool isWarningColor = color == Theme.TempWarm || color == Theme.TempHot;
            string text = value is { } v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "–";
            g.DrawString(text, Font, BrushFor(value is null ? Muted : isWarningColor ? color : Fg), item.Value, _fmt);
            if (item.Meter is { } ring) DrawRing(g, metric, ring, value, color);
        }
    }

    /// <summary>Temperatura; quente demais vira um selo vermelho com número preto, que se nota de relance.</summary>
    private void DrawTemp(Graphics g, Rectangle box, int? value, Color color)
    {
        bool hot = value is not null && color == Theme.TempHot;
        if (hot)
        {
            using var chip = CreateRoundedPath(box, box.Height / 2f, box.Height / 2f, box.Height / 2f, box.Height / 2f);
            g.FillPath(BrushFor(color), chip);
        }
        string text = value is { } v ? $"{v}°" : "–";
        g.DrawString(text, _tempFont ?? Font, BrushFor(value is null ? Muted : hot ? Color.Black : color), box, _fmt);
    }

    private static int? ValueFor(PillMetric metric, PillState? st) => metric switch
    {
        PillMetric.Temp => st?.Temp,
        PillMetric.Cpu => st?.Cpu,
        PillMetric.Gpu => st?.Gpu,
        PillMetric.Ram => st?.Ram,
        PillMetric.Disk => st?.Disk,
        PillMetric.Battery => st?.Battery,
        _ => null,
    };

    internal static Color ColorFor(PillMetric metric, PillState st, MetricThresholds? thresholds = null)
    {
        var th = thresholds ?? MetricThresholds.Default;
        return metric switch
        {
            PillMetric.Temp => st.Temp is { } t ? TrayIconRenderer.TempColor(t, th.CpuAlertCelsius) : Muted,
            PillMetric.Cpu => CpuColor,
            PillMetric.Gpu => st.GpuTemp is { } gt
                ? TrayIconRenderer.GpuWarningColor(gt, th.GpuAlertCelsius) ?? GpuColor
                : GpuColor,
            PillMetric.Ram => st.Ram is { } r
                ? TrayIconRenderer.RamWarningColor(r, th.RamAlertPercent) ?? RamColor
                : RamColor,
            PillMetric.Disk => DiskColor,
            PillMetric.Battery => st.Battery is { } b
                ? TrayIconRenderer.BatteryWarningColor(b, st.BatteryPlugged, th.LowBatteryAlertPercent) ?? BatteryColor
                : BatteryColor,
            PillMetric.Network => NetworkColor,
            _ => Muted,
        };
    }

    private void DrawRing(Graphics g, PillMetric metric, Rectangle box, int? percent, Color color)
    {
        float width = 2.3f * _scale;
        var ring = RectangleF.Inflate(box, -width / 2 - 0.5f, -width / 2 - 0.5f);
        using (var track = new Pen(Track, width))
            g.DrawEllipse(track, ring);
        if (percent is { } p)
        {
            float sweep = (float)(Math.Clamp(RingValue(metric, p), 0, 100) * 3.6);
            if (sweep > 0.5f)
            {
                using var fill = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(fill, ring, -90, sweep);
            }
        }
        float icon = box.Width * 0.45f;
        MetricIcons.Draw(g, metric, new RectangleF(box.X + (box.Width - icon) / 2, box.Y + (box.Height - icon) / 2, icon, icon), percent is null ? Muted : color);
    }

    private void DrawNetworkSlot(Graphics g, Rectangle bounds, PillState st)
    {
        if (st.NetDown is null || st.NetUp is null)
        {
            g.DrawString("–", Font, BrushFor(Muted), bounds, _fmt);
            return;
        }

        int half = bounds.Height / 2;
        var topRect = new Rectangle(bounds.X, bounds.Y, bounds.Width, half);
        var bottomRect = new Rectangle(bounds.X, bounds.Y + half, bounds.Width, bounds.Height - half);
        var font = _smallFont ?? Font;
        DrawRate(g, st.NetDown, down: true, font, NetworkColor, topRect);
        DrawRate(g, st.NetUp, down: false, font, Fg, bottomRect);
    }

    /// <summary>Seta desenhada e taxa ao lado: o caractere de seta some num texto deste tamanho em 100% de escala.</summary>
    private void DrawRate(Graphics g, string text, bool down, Font font, Color color, Rectangle rect)
    {
        string rate = text.TrimStart('↓', '↑');
        float arrow = 6 * _scale, gap = 2 * _scale;
        float width = g.MeasureString(rate, font, PointF.Empty, _fmt).Width;
        float x = rect.X + (rect.Width - arrow - gap - width) / 2f, y = rect.Y + rect.Height / 2f, half = arrow / 3f;
        float tip = down ? y + half : y - half, back = down ? y - half : y + half;
        g.FillPolygon(BrushFor(color), [new PointF(x, back), new PointF(x + arrow, back), new PointF(x + arrow / 2f, tip)]);
        g.DrawString(rate, font, BrushFor(color), new RectangleF(x + arrow + gap, rect.Y, width + 1, rect.Height), _fmt);
    }

    private void DrawModeDot(Graphics g, Rectangle dot)
    {
        g.FillEllipse(BrushFor(_mode is null ? Muted : ModeColor(_mode)), dot);
        if (!_background && !_clamshell) return;
        // Anel ao redor: lembrete de que a tampa não suspende (segundo plano ou tampa fechada automática).
        int grow = (int)Math.Round(3 * _scale);
        var ring = Rectangle.Inflate(dot, grow, grow);
        g.DrawEllipse(RingPen(), ring);
    }

    // Sem vermelho nem laranja: essas cores são só de temperatura e alertas (DESIGN.md).
    internal static Color ModeColor(PowerMode? mode) =>
        mode is null ? Muted : mode.IsCustom ? DiskColor : ModeColor(mode.Name);

    internal static Color ModeColor(string? name) => name switch
    {
        "Economia" => Theme.TempOk,
        "Frio" => CpuColor,
        "Eficiência" => RamColor,
        "Equilibrado" => Fg,
        "Alto" => GpuColor,
        "Máximo" => DiskColor,
        _ => Muted,
    };

    /// <summary>Texto lido pelo leitor de tela para cada linha pelo índice padrão.</summary>
    internal static string RowName(int index, PillState? st, PowerMode? mode, bool background, bool auto = false,
        DateTime? backgroundUntilUtc = null, DateTime? nowUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null) =>
        index >= 0 && index < PillMetrics.Default.Length
            ? RowName(PillMetrics.Default[index], st, mode, background, auto, backgroundUntilUtc, nowUtc, clamshell, autoState, autoReason)
            : string.Empty;

    /// <summary>Texto lido pelo leitor de tela para um indicador específico da pílula.</summary>
    internal static string RowName(PillMetric metric, PillState? st, PowerMode? mode, bool background, bool auto = false,
        DateTime? backgroundUntilUtc = null, DateTime? nowUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null)
    {
        if (!Enum.IsDefined(metric)) return string.Empty;
        int? v = ValueFor(metric, st);
        string backgroundSuffix = "";
        if (background)
        {
            backgroundSuffix = backgroundUntilUtc is { } until
                ? $", segundo plano ligado ({BackgroundMode.FormatRemaining(BackgroundMode.Remaining(until, nowUtc) ?? TimeSpan.Zero)} restantes)"
                : ", segundo plano ligado";
        }
        string clamshellSuffix = clamshell ? ", modo tampa fechada automático ativo" : "";
        string autoSuffix = AutoMode.FormatSuffix(autoState, auto, autoReason, ", ", "automático substituído");
        return metric switch
        {
            PillMetric.Temp => $"Temperatura: {(v is { } t ? $"{t} graus" : "indisponível")}",
            PillMetric.Network => st?.NetAccessible ?? "Rede: indisponível",
            PillMetric.Mode => $"Modo de energia: {mode?.Name ?? "Personalizado"}{autoSuffix}{backgroundSuffix}{clamshellSuffix}",
            _ => $"{PillMetrics.AccessibleLabel(metric)}: {(v is { } p ? $"{p} por cento" : "indisponível")}",
        };
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new PillAccessible(this);

    private sealed class PillAccessible(PillForm form) : ControlAccessibleObject(form)
    {
        // O UI Automation (Narrador) não percorre os filhos virtuais abaixo; o resumo ao vivo precisa estar no nome.
        public override string? Name
        {
            get
            {
                string title = string.IsNullOrWhiteSpace(form.AccessibleName) ? form.Text : form.AccessibleName;
                var metrics = form._metrics;
                var parts = new string[metrics.Length + 1];
                parts[0] = title;
                for (int i = 0; i < metrics.Length; i++)
                    parts[i + 1] = RowName(metrics[i], form._state, form._mode, form._background, form.Auto, form._backgroundUntilUtc, clamshell: form._clamshell, autoState: form.AutoState, autoReason: form.AutoReason);
                return string.Join(". ", parts);
            }
            set { }
        }
        public override int GetChildCount() => form._metrics.Length;
        public override AccessibleObject? GetChild(int index) =>
            index >= 0 && index < form._metrics.Length ? new RowAccessible(this, form, index) : null;
    }

    private sealed class RowAccessible(AccessibleObject parent, PillForm form, int index) : AccessibleObject
    {
        public override string? Name
        {
            get => index >= 0 && index < form._metrics.Length
                ? RowName(form._metrics[index], form._state, form._mode, form._background, form.Auto, form._backgroundUntilUtc, clamshell: form._clamshell, autoState: form.AutoState, autoReason: form.AutoReason)
                : string.Empty;
            set { }
        }
        public override AccessibleRole Role => AccessibleRole.StaticText;
        public override AccessibleObject Parent => parent;
        public override Rectangle Bounds => !form.IsDisposed && index >= 0 && index < form._items.Length
            ? form.RectangleToScreen(form._items[index].Row)
            : Rectangle.Empty;
    }
}
