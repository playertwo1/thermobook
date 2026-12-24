using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Valores já arredondados da pílula (null = indisponível, mostra "–"): a janela só se redesenha quando algum muda.</summary>
internal readonly record struct PillState(int? Temp, int? Cpu, int? Gpu, int? Ram, int? Disk)
{
    public static PillState From(Snapshot s) => new(
        Round(s.TempMax), Round(s.CpuUse), Round(s.Gpu), Round(s.RamPercent), Round(s.DiskActive));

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
        CpuColor = Theme.Cpu, GpuColor = Theme.Gpu, RamColor = Theme.Ram, DiskColor = Theme.Disk;
    private static readonly string[] RowNames = ["Temperatura", "Processador", "GPU", "Memória RAM", "Disco", "Modo de energia"];

    private PillState? _state;
    private string? _monitor;
    private Dictionary<string, PillPosition>? _positions;
    private Point _dragOffset;
    private bool _dragging;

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
    private PillItem[] _items = [];
    private float _scale = 1f;
    private Font? _font;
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
        _font = Theme.UiFont(13 * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        Font = _font;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private (Size Vertical, Size Horizontal) Sizes() =>
        (PillLayout.Compute(Orientation.Vertical, _scale).Size, PillLayout.Compute(Orientation.Horizontal, _scale).Size);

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
            var next = Theme.UiFont(13 * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
            var prev = _font;
            _font = next;
            Font = next; // atribui a nova antes de descartar a anterior
            prev?.Dispose();
        }
        Relayout();
        SnapToEdge();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _downAt = MousePosition;
        _moved = false;
        _dragOffset = new Point(MousePosition.X - Left, MousePosition.Y - Top);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && (Math.Abs(MousePosition.X - _downAt.X) > 3 || Math.Abs(MousePosition.Y - _downAt.Y) > 3)) _moved = true;
        if (_dragging && _moved) Location = new Point(MousePosition.X - _dragOffset.X, MousePosition.Y - _dragOffset.Y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        if (!_moved) { Clicked?.Invoke(); return; }
        SnapToEdge();
        var scr = Screen.FromControl(this);
        var key = PillDock.MonitorKey(scr.DeviceName, scr.Bounds);
        var pos = new PillPosition(Left, Top, _orientation == Orientation.Horizontal);
        _monitor = key;
        (_positions ??= [])[key] = pos;
        PlacementChanged?.Invoke(key, pos);
    }

    /// <summary>Encaixa na borda mais próxima (a até 24 px lógicos) do monitor onde a pílula está.</summary>
    protected override int RegionRadius => (int)Math.Round(10 * _scale); // menos redondo que a cápsula completa (pedido do dono)

    protected override DockEdges DockedEdges => PillDock.Edges(Bounds, Screen.FromControl(this).WorkingArea);

    private void SnapToEdge()
    {
        var (v, h) = Sizes();
        var area = Screen.FromControl(this).WorkingArea;
        var r = PillDock.Snap(Location, Size, _orientation, v, h, area, (int)Math.Round(PillDock.ThresholdLogical * _scale));
        PillOrientation = r.Orientation;
        Location = r.Location;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.Dispose(disposing);
        if (!disposing) return;
        _fmt.Dispose();
        foreach (var b in _brushes.Values) b.Dispose();
        _brushes.Clear();
        _ringPen?.Dispose();
        _ringPen = null;
        _ringPenWidth = 0f;
        _font?.Dispose();
        _font = null;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Orientation PillOrientation
    {
        get => _orientation;
        set { if (_orientation == value) return; _orientation = value; Relayout(); Invalidate(); }
    }

    private void Relayout()
    {
        (var size, _items) = PillLayout.Compute(_orientation, _scale);
        ClientSize = size;
    }

    /// <summary>Modo atual (null = Personalizado), se o segundo plano ou a tampa fechada automática estão ligados e se o modo veio do modo automático.</summary>
    public void SetMode(PowerMode? mode, bool background, bool auto = false, DateTime? backgroundUntilUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null)
    {
        Auto = auto; // só texto (flyout e leitor de tela): não muda o desenho
        AutoState = autoState != AutoModeState.Disabled ? autoState : (auto ? AutoModeState.Active : AutoModeState.Disabled);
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

    /// <summary>Chamado a cada segundo; só redesenha se algum valor arredondado mudou.</summary>
    public void Push(Snapshot s)
    {
        var next = PillState.From(s);
        if (_state == next) return;
        _state = next;
        Invalidate();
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

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var st = _state ?? new PillState(null, null, null, null, null);
        int?[] values = [st.Temp, st.Cpu, st.Gpu, st.Ram, st.Disk];
        Color[] colors = [st.Temp is { } t ? TrayIconRenderer.TempColor(t) : Muted, CpuColor, GpuColor, RamColor, DiskColor];
        for (int i = 0; i < values.Length; i++)
        {
            var item = _items[i];
            string text = values[i] is { } v ? (i == PillLayout.Temp ? $"{v}°" : v.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "–";
            var brush = BrushFor(values[i] is null ? Muted : i == PillLayout.Temp ? colors[i] : Fg);
            g.DrawString(text, Font, brush, item.Value, _fmt);
            if (item.Meter is { } m) DrawMeter(g, m, values[i], colors[i]);
        }
        DrawModeDot(g, _items[PillLayout.Mode].Value);
    }

    private void DrawMeter(Graphics g, Rectangle m, int? percent, Color color)
    {
        g.FillRectangle(BrushFor(Track), m);
        if (percent is not { } p) return;
        double f = Math.Clamp(p, 0, 100) / 100.0;
        bool lying = _orientation == Orientation.Vertical; // deitado na vertical; em pé na horizontal
        var fill = lying
            ? new Rectangle(m.X, m.Y, (int)Math.Round(m.Width * f), m.Height)
            : new Rectangle(m.X, m.Bottom - (int)Math.Round(m.Height * f), m.Width, (int)Math.Round(m.Height * f));
        g.FillRectangle(BrushFor(color), fill);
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

    /// <summary>Texto lido pelo leitor de tela para cada linha.</summary>
    internal static string RowName(int index, PillState? st, PowerMode? mode, bool background, bool auto = false,
        DateTime? backgroundUntilUtc = null, DateTime? nowUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null)
    {
        if (index < 0 || index >= RowNames.Length) return string.Empty;
        int? v = index switch { PillLayout.Temp => st?.Temp, PillLayout.Cpu => st?.Cpu, PillLayout.Gpu => st?.Gpu, PillLayout.Ram => st?.Ram, PillLayout.Disk => st?.Disk, _ => null };
        string backgroundSuffix = "";
        if (background)
        {
            backgroundSuffix = backgroundUntilUtc is { } until
                ? $", segundo plano ligado ({BackgroundMode.FormatRemaining(BackgroundMode.Remaining(until, nowUtc) ?? TimeSpan.Zero)} restantes)"
                : ", segundo plano ligado";
        }
        string clamshellSuffix = clamshell ? ", modo tampa fechada automático ativo" : "";
        AutoModeState effectiveAuto = autoState != AutoModeState.Disabled ? autoState : (auto ? AutoModeState.Active : AutoModeState.Disabled);
        string autoSuffix = effectiveAuto switch
        {
            AutoModeState.Active when !string.IsNullOrWhiteSpace(autoReason) => $", automático ({autoReason})",
            AutoModeState.Active => ", automático",
            AutoModeState.Overridden => ", automático substituído",
            _ => "",
        };
        return index switch
        {
            PillLayout.Temp => $"Temperatura: {(v is { } t ? $"{t} graus" : "indisponível")}",
            PillLayout.Mode => $"Modo de energia: {mode?.Name ?? "Personalizado"}{autoSuffix}{backgroundSuffix}{clamshellSuffix}",
            _ => $"{RowNames[index]}: {(v is { } p ? $"{p} por cento" : "indisponível")}",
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
                var parts = new string[PillLayout.ItemCount + 1];
                parts[0] = title;
                for (int i = 0; i < PillLayout.ItemCount; i++)
                    parts[i + 1] = RowName(i, form._state, form._mode, form._background, form.Auto, form._backgroundUntilUtc, clamshell: form._clamshell, autoState: form.AutoState, autoReason: form.AutoReason);
                return string.Join(". ", parts);
            }
            set { }
        }
        public override int GetChildCount() => PillLayout.ItemCount;
        public override AccessibleObject? GetChild(int index) =>
            index >= 0 && index < PillLayout.ItemCount ? new RowAccessible(this, form, index) : null;
    }

    private sealed class RowAccessible(AccessibleObject parent, PillForm form, int index) : AccessibleObject
    {
        public override string? Name { get => RowName(index, form._state, form._mode, form._background, form.Auto, form._backgroundUntilUtc, clamshell: form._clamshell, autoState: form.AutoState, autoReason: form.AutoReason); set { } }
        public override AccessibleRole Role => AccessibleRole.StaticText;
        public override AccessibleObject Parent => parent;
        public override Rectangle Bounds => !form.IsDisposed && index >= 0 && index < form._items.Length
            ? form.RectangleToScreen(form._items[index].Row)
            : Rectangle.Empty;
    }
}
