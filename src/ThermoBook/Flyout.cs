using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Uma linha do flyout; <paramref name="TextColor"/> prevalece quando informada, <paramref name="Temp"/> != null pinta pela cor de temperatura e <paramref name="IsWarning"/> pinta em cor de aviso.</summary>
internal readonly record struct FlyoutLine(string Text, double? Temp = null, bool IsWarning = false, Color? TextColor = null);

/// <summary>Texto do flyout (DESIGN.md): o detalhe que não cabe na pílula.</summary>
internal static class FlyoutText
{
    public static string Heat(double celsius, double alertCelsius = SettingsStore.DefaultAlertCelsius)
    {
        double limit = double.IsFinite(alertCelsius) ? alertCelsius : SettingsStore.DefaultAlertCelsius;
        return celsius >= limit ? "quente demais" : celsius >= limit - TrayIconRenderer.WarmOffsetCelsius ? "quente" : "normal";
    }

    private static string Pct(double v) => double.IsFinite(v) ? $"{v:0}%" : "–";

    private static string Rate(double bytesPerSec) =>
        bytesPerSec >= 1024 * 1024 ? $"{bytesPerSec / 1048576:0.#} MB/s" : $"{bytesPerSec / 1024:0} KB/s";

    /// <summary>Linhas "Apps com mais CPU/memória/disco"; categoria sem ninguém acima do ruído não aparece.</summary>
    public static List<FlyoutLine> AppLines(TopApps? top)
    {
        var l = new List<FlyoutLine>();
        if (top is null) return l;
        void Add(string title, IReadOnlyList<AppUsage> apps, Func<AppUsage, string> value)
        {
            if (apps.Count > 0) l.Add(new($"{title}: {string.Join(" · ", apps.Select(a => $"{a.Name} {value(a)}"))}"));
        }
        Add("Mais CPU", top.Cpu, a => $"{a.Cpu:0}%");
        Add("Mais RAM", top.Memory, a => MainForm.Bytes(a.Memory));
        Add("Mais disco", top.Disk, a => Rate(a.Disk));
        return l;
    }

    public static List<FlyoutLine> Lines(Snapshot s, PowerMode? mode, bool background, bool auto = false, TopApps? top = null,
        string? sensorError = null, DateTime? backgroundUntilUtc = null, DateTime? nowUtc = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null, MetricThresholds? thresholds = null)
    {
        var th = thresholds ?? MetricThresholds.Default;
        var l = new List<FlyoutLine>();
        if (s.TempMax is null) l.Add(new("Temperatura: indisponível"));
        else
            for (int i = 0; i < s.Temps.Length; i++)
            {
                double t = s.Temps[i];
                string zone = s.Temps.Length > 1 ? $" (zona {i + 1})" : "";
                l.Add(new($"Temperatura{zone}: {t:0} °C, {Heat(t, th.CpuAlertCelsius)}", t, TextColor: TrayIconRenderer.TempColor(t, th.CpuAlertCelsius)));
            }
        l.Add(new($"CPU: {Pct(s.CpuUse)} · {s.CpuGHz:0.00} GHz{(s.InTurbo ? " · em turbo" : "")}"));
        l.Add(new($"GPU: 3D {Pct(s.Gpu3D)} · vídeo {Pct(s.GpuVideo)}"));
        if (s.GpuTemp is { } g && double.IsFinite(g))
        {
            double gpuLimit = th.GpuAlertCelsius ?? th.CpuAlertCelsius;
            l.Add(new($"GPU NVIDIA: {g:0} °C, {Heat(g, gpuLimit)}", g, TextColor: TrayIconRenderer.TempColor(g, gpuLimit)));
        }
        if (s.RamPercent is { } ramPct && double.IsFinite(ramPct))
            l.Add(new($"RAM: {MainForm.Bytes(s.RamUsed)} de {MainForm.Bytes(s.RamTotal)}", TextColor: TrayIconRenderer.RamWarningColor(ramPct, th.RamAlertPercent)));
        else
            l.Add(new("RAM: indisponível"));
        l.Add(new($"Disco: {Pct(s.DiskActive)}"));
        if (s.Battery is { HasBattery: true } bat)
            l.Add(new(BatteryFormatter.FormatFlyoutLine(bat), TextColor: TrayIconRenderer.BatteryWarningColor(bat.Percent, bat.Plugged, th.LowBatteryAlertPercent)));
        if (s.Network is { } net)
            l.Add(new(NetworkFormatter.FormatFlyoutLine(net)));
        string autoSuffix = AutoMode.FormatSuffix(autoState, auto, autoReason, " · ", "Auto (pausado)");
        l.Add(new($"Modo: {mode?.Name ?? "Personalizado"}{autoSuffix}"));
        string bgText = !background ? "desligado"
            : backgroundUntilUtc is { } until
                ? $"ligado ({BackgroundMode.FormatRemaining(BackgroundMode.Remaining(until, nowUtc) ?? TimeSpan.Zero)} restantes)"
                : "ligado";
        l.Add(new($"Segundo plano: {bgText}"));
        if (clamshell)
            l.Add(new("Tampa fechada: ativa (automático)"));
        if (!string.IsNullOrWhiteSpace(sensorError))
            l.Add(new($"Sensores: erro na leitura ({sensorError.Trim()})", IsWarning: true));
        l.AddRange(AppLines(top));
        return l;
    }
}

/// <summary>Posição do flyout: ao lado da pílula, do lado oposto à borda, sempre dentro da área de trabalho.</summary>
internal static class FlyoutPlacement
{
    public static Point Place(Rectangle pill, Orientation orientation, Size flyout, Rectangle area, int gap)
    {
        int x, y;
        if (orientation == Orientation.Vertical)
        {
            bool onLeft = pill.X + pill.Width / 2 < area.Left + area.Width / 2;
            x = onLeft ? pill.Right + gap : pill.Left - gap - flyout.Width;
            y = pill.Top + (pill.Height - flyout.Height) / 2;
        }
        else
        {
            bool onTop = pill.Y + pill.Height / 2 < area.Top + area.Height / 2;
            y = onTop ? pill.Bottom + gap : pill.Top - gap - flyout.Height;
            x = pill.Left + (pill.Width - flyout.Width) / 2;
        }
        return new Point(
            Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - flyout.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - flyout.Height)));
    }
    /// <summary>Centraliza uma janela flutuante dentro da área útil do monitor (usado quando a pílula está oculta).</summary>
    public static Point PlaceCentered(Size panel, Rectangle area) =>
        new(
            Math.Clamp(area.Left + (area.Width - panel.Width) / 2, area.Left, Math.Max(area.Left, area.Right - panel.Width)),
            Math.Clamp(area.Top + (area.Height - panel.Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - panel.Height)));

    /// <summary>Estima o tamanho de uma janela escalada por DPI ao trocar de monitor antes do Show().</summary>
    public static Size ScaleSizeForDpi(Size size, int fromDpi, int toDpi)
    {
        if (fromDpi <= 0 || toDpi <= 0 || fromDpi == toDpi) return size;
        double ratio = (double)toDpi / fromDpi;
        return new Size((int)Math.Round(size.Width * ratio), (int)Math.Round(size.Height * ratio));
    }
}

/// <summary>Janela do flyout. Não rouba foco (herda de <see cref="FloatingForm"/>).</summary>
internal sealed class FlyoutForm : FloatingForm
{
    internal const int MaxWidthLogical = 380;
    private const double MaxAreaWidthFraction = 0.45;
    private const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private const TextFormatFlags DrawFlags = MeasureFlags | TextFormatFlags.EndEllipsis;

    private static readonly Color Fg = Theme.Fg;
    private List<FlyoutLine> _lines = [];
    private float _scale = 1f;
    private int _maxWidth;
    private Font? _font;

    protected override int RegionRadius => (int)Math.Round(14 * _scale);
    protected override Color? BorderColor => Theme.Border;

    /// <summary>Largura máxima do flyout: 380 px lógicos escalados por DPI ou 45% da área útil do monitor, o que for menor.</summary>
    internal static int ComputeMaxWidth(float scale, int? workAreaWidth = null)
    {
        int byDpi = (int)Math.Round(MaxWidthLogical * scale);
        if (workAreaWidth is not > 0) return byDpi;
        int byArea = (int)Math.Floor(workAreaWidth.Value * MaxAreaWidthFraction);
        return Math.Max(1, Math.Min(byDpi, byArea));
    }

    public void SetLines(List<FlyoutLine> lines, float scale, int? maxWidth = null)
    {
        int cap = maxWidth is > 0 ? maxWidth.Value : ComputeMaxWidth(scale);
        if (_lines.SequenceEqual(lines) && _scale == scale && _maxWidth == cap) return;
        // A fonte só muda com a escala (DPI). Atribui a nova antes de descartar a anterior
        // (e antes do primeiro SetLines, Font é a DefaultFont compartilhada).
        if (_font is null || _scale != scale)
        {
            var f = Theme.UiFont(13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            var prev = _font;
            _font = f;
            Font = f;
            prev?.Dispose();
        }
        _lines = lines;
        _scale = scale;
        _maxWidth = cap;
        int pad = (int)Math.Round(12 * scale), lineH = Font.Height + (int)Math.Round(4 * scale);
        int textW = lines.Count == 0 ? 0 : lines.Max(l => TextRenderer.MeasureText(l.Text, Font, Size.Empty, MeasureFlags).Width);
        int width = Math.Min(textW + 2 * pad, cap);
        int height = lines.Count == 0 ? 2 * pad : lines.Count * lineH + 2 * pad - (int)Math.Round(4 * scale);
        ClientSize = new Size(width, height);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int pad = (int)Math.Round(12 * _scale), lineH = Font.Height + (int)Math.Round(4 * _scale);
        int textWidth = Math.Max(0, ClientSize.Width - 2 * pad);
        for (int i = 0; i < _lines.Count; i++)
        {
            var color = _lines[i].TextColor is { } explicitColor ? explicitColor
                : _lines[i].Temp is { } t ? TrayIconRenderer.TempColor(t)
                : _lines[i].IsWarning ? Theme.TempWarm
                : Fg;
            var rect = new Rectangle(pad, pad + i * lineH, textWidth, lineH);
            TextRenderer.DrawText(e.Graphics, _lines[i].Text, Font, rect, color, DrawFlags);
        }
    }

    internal Rectangle LineBounds(int index)
    {
        int pad = (int)Math.Round(12 * _scale), lineH = Font.Height + (int)Math.Round(4 * _scale);
        return new Rectangle(pad, pad + index * lineH, Math.Max(0, ClientSize.Width - 2 * pad), lineH);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _font?.Dispose();
        _font = null;
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new FlyoutAccessible(this);

    private sealed class FlyoutAccessible(FlyoutForm form) : ControlAccessibleObject(form)
    {
        // O UI Automation (Narrador) não percorre os filhos virtuais abaixo; o texto precisa estar no nome.
        public override string? Name { get => string.Join(". ", form._lines.Select(l => l.Text).Prepend("Detalhes do ThermoBook")); set { } }
        public override int GetChildCount() => form._lines.Count;
        public override AccessibleObject? GetChild(int index) =>
            index >= 0 && index < form._lines.Count ? new LineAccessible(this, form, index) : null;
    }

    private sealed class LineAccessible(AccessibleObject parent, FlyoutForm form, int index) : AccessibleObject
    {
        public override string? Name
        {
            get => index >= 0 && index < form._lines.Count ? form._lines[index].Text : string.Empty;
            set { }
        }
        public override AccessibleRole Role => AccessibleRole.StaticText;
        public override AccessibleObject Parent => parent;
        public override Rectangle Bounds => index >= 0 && index < form._lines.Count
            ? form.RectangleToScreen(form.LineBounds(index))
            : Rectangle.Empty;
    }
}

/// <summary>Liga o flyout à pílula: abre 300 ms depois de o mouse entrar, fecha 150 ms depois de sair.</summary>
internal sealed class PillFlyout : IDisposable
{
    private const int GapLogical = 8;
    private readonly PillForm _pill;
    private readonly FlyoutForm _form = new();
    private readonly System.Windows.Forms.Timer _show = new() { Interval = 300 }, _hide = new() { Interval = 150 };
    private readonly ProcessSampler _sampler;
    private Snapshot? _latest;
    private string? _sensorError;
    private Snapshot? _renderedSnapshot;
    private string? _renderedError;
    private TopApps? _renderedTopApps;
    private PowerMode? _renderedMode;
    private bool _renderedBackground;
    private bool _renderedAuto;
    private AutoModeState _renderedAutoState;
    private string? _renderedAutoReason;
    private bool _renderedClamshell;
    private string? _renderedBackgroundCountdown;
    private MetricThresholds _thresholds = MetricThresholds.Default;
    private MetricThresholds _renderedThresholds = MetricThresholds.Default;
    private bool _hasRendered;
    private bool _wasActive;
    private bool _disposed;

    /// <summary>Disparado quando o flyout entra/sai de aquecimento por hover ou abre/fecha.</summary>
    internal event Action? ActivityChanged;

    public PillFlyout(PillForm pill) : this(pill, new ProcessSampler()) { }

    internal PillFlyout(PillForm pill, ProcessSampler sampler)
    {
        _pill = pill;
        _sampler = sampler;
        _pill.MouseEnter += OnPillMouseEnter;
        _pill.MouseLeave += OnPillMouseLeave;
        _pill.MouseDown += OnPillMouseDown;
        _pill.VisibleChanged += OnPillVisibleChanged;
        _show.Tick += OnShowTick;
        _hide.Tick += OnHideTick;
    }

    public bool IsVisible => !_disposed && _form.Visible;

    /// <summary>Indica se o flyout está visível ou em aquecimento de hover na pílula (pede leitura de NVML).</summary>
    public bool IsActive => !_disposed && (_form.Visible || _show.Enabled);

    private void OnPillMouseEnter(object? sender, EventArgs e)
    {
        if (_disposed || _pill.ClickThrough) return;
        _hide.Stop();
        if (!_form.Visible) _show.Start();
        NotifyActivityChanged();
    }

    private void OnPillMouseLeave(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _show.Stop();
        if (_form.Visible) _hide.Start();
        else _sampler.Stop();
        NotifyActivityChanged();
    }

    private void OnPillMouseDown(object? sender, MouseEventArgs e)
    {
        if (_disposed) return;
        Hide(); // arrastar ou clicar fecha o flyout
    }

    private void OnPillVisibleChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (!_pill.Visible) Hide();
    }

    private void OnShowTick(object? sender, EventArgs e)
    {
        if (_disposed || _pill.ClickThrough) return;
        _show.Stop();
        if (_pill.Visible && (_latest is not null || !string.IsNullOrWhiteSpace(_sensorError))) ShowNow();
        NotifyActivityChanged();
    }

    private void OnHideTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _hide.Stop();
        _form.Hide();
        _hasRendered = false;
        _sampler.Stop();
        NotifyActivityChanged();
    }

    private void NotifyActivityChanged()
    {
        if (_disposed) return;
        bool active = IsActive;
        if (active == _wasActive) return;
        _wasActive = active;
        ActivityChanged?.Invoke();
    }

    public void Update(Snapshot s, string? sensorError = null)
    {
        if (_disposed) return;
        _latest = s;
        _sensorError = sensorError;
        if (_form.Visible) Refresh();
    }

    public void UpdateError(string? sensorError)
    {
        if (_disposed) return;
        _sensorError = sensorError;
        if (_form.Visible) Refresh();
    }

    /// <summary>Atualiza os limites de aviso e redesenha imediatamente se o flyout estiver visível.</summary>
    public void SetThresholds(MetricThresholds thresholds)
    {
        if (_disposed || _thresholds == thresholds) return;
        _thresholds = thresholds;
        if (_form.Visible) Refresh(force: true);
    }

    /// <summary>Atualiza o flyout quando a contagem regressiva ou o estado do segundo plano mudam.</summary>
    public void RefreshCountdown()
    {
        if (_disposed || !_form.Visible) return;
        Refresh();
    }

    internal static bool NeedsRefresh(
        bool hasRendered,
        Snapshot? latest, Snapshot? renderedSnapshot,
        string? sensorError, string? renderedError,
        TopApps topApps, TopApps? renderedTopApps,
        PowerMode? mode, PowerMode? renderedMode,
        bool background, bool renderedBackground,
        bool auto, bool renderedAuto,
        string? backgroundCountdown = null, string? renderedBackgroundCountdown = null,
        bool clamshell = false, bool renderedClamshell = false) =>
        !hasRendered
        || !ReferenceEquals(latest, renderedSnapshot)
        || !string.Equals(sensorError, renderedError, StringComparison.Ordinal)
        || !ReferenceEquals(topApps, renderedTopApps)
        || mode != renderedMode
        || background != renderedBackground
        || auto != renderedAuto
        || clamshell != renderedClamshell
        || !string.Equals(backgroundCountdown, renderedBackgroundCountdown, StringComparison.Ordinal);

    private void Refresh(bool force = false)
    {
        if (_disposed || (_latest is null && string.IsNullOrWhiteSpace(_sensorError))) return;
        var topApps = _sampler.Latest;
        var mode = _pill.Mode;
        bool background = _pill.Background;
        bool auto = _pill.Auto;
        var autoState = _pill.AutoState;
        string? autoReason = _pill.AutoReason;
        bool clamshell = _pill.Clamshell;
        DateTime? backgroundUntilUtc = background ? _pill.BackgroundUntilUtc : null;
        string? backgroundCountdown = backgroundUntilUtc is { } until
            ? BackgroundMode.FormatRemaining(BackgroundMode.Remaining(until) ?? TimeSpan.Zero)
            : null;
        if (!force && !NeedsRefresh(_hasRendered, _latest, _renderedSnapshot, _sensorError, _renderedError,
                topApps, _renderedTopApps, mode, _renderedMode, background, _renderedBackground, auto, _renderedAuto,
                backgroundCountdown, _renderedBackgroundCountdown, clamshell, _renderedClamshell)
            && autoState == _renderedAutoState
            && string.Equals(autoReason, _renderedAutoReason, StringComparison.Ordinal)
            && _thresholds == _renderedThresholds)
            return;

        _hasRendered = true;
        _renderedSnapshot = _latest;
        _renderedError = _sensorError;
        _renderedTopApps = topApps;
        _renderedMode = mode;
        _renderedBackground = background;
        _renderedAuto = auto;
        _renderedAutoState = autoState;
        _renderedAutoReason = autoReason;
        _renderedClamshell = clamshell;
        _renderedBackgroundCountdown = backgroundCountdown;
        _renderedThresholds = _thresholds;

        float scale = _pill.DeviceDpi / 96f;
        var area = Screen.FromControl(_pill).WorkingArea;
        int maxWidth = FlyoutForm.ComputeMaxWidth(scale, area.Width);
        List<FlyoutLine> lines = _latest is not null
            ? FlyoutText.Lines(_latest, mode, background, auto, topApps, _sensorError, backgroundUntilUtc, clamshell: clamshell, autoState: autoState, autoReason: autoReason, thresholds: _thresholds)
            : [new($"Sensores: erro na leitura ({_sensorError!.Trim()})", IsWarning: true)];
        _form.SetLines(lines, scale, maxWidth);
        _form.Location = FlyoutPlacement.Place(_pill.Bounds, _pill.PillOrientation, _form.Size, area, (int)Math.Round(GapLogical * scale));
    }

    private void ShowNow()
    {
        if (_disposed) return;
        _sampler.Start();
        Refresh(force: true);
        _form.Show();
    }

    internal void Hide()
    {
        if (_disposed) return;
        _show.Stop();
        _hide.Stop();
        _form.Hide();
        _hasRendered = false;
        _sampler.Stop();
        NotifyActivityChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pill.MouseEnter -= OnPillMouseEnter;
        _pill.MouseLeave -= OnPillMouseLeave;
        _pill.MouseDown -= OnPillMouseDown;
        _pill.VisibleChanged -= OnPillVisibleChanged;
        _show.Tick -= OnShowTick;
        _hide.Tick -= OnHideTick;
        _show.Dispose();
        _hide.Dispose();
        _sampler.Dispose();
        _form.Dispose();
    }
}
