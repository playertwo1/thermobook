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

    internal static string Pct(double v) => double.IsFinite(v) ? $"{v:0}%" : "–";

    internal static string Rate(double bytesPerSec) =>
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
        string diskExtra = double.IsFinite(s.DiskActive) ? DetailModel.DiskExtra(s.DiskRead, s.DiskWrite, s.CFree) : "";
        l.Add(new(diskExtra.Length > 0 ? $"Disco: {Pct(s.DiskActive)} · {diskExtra}" : $"Disco: {Pct(s.DiskActive)}"));
        if (s.Battery is { HasBattery: true } bat)
            l.Add(new(BatteryFormatter.FormatFlyoutLine(bat), TextColor: TrayIconRenderer.BatteryWarningColor(bat.Percent, bat.Plugged, th.LowBatteryAlertPercent)));
        if (s.Network is { } net) // null = ainda não lida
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

/// <summary>Posição dos detalhes e do painel rápido: por cima da pílula, crescendo da mesma borda, sempre dentro da área de trabalho.</summary>
internal static class FlyoutPlacement
{
    /// <summary>
    /// Presa a uma borda, a janela encosta na mesma borda e fica centrada na pílula ao longo dela; solta, cresce do centro da pílula.
    /// Se couber na área e não for menor que a pílula, sempre a cobre por inteiro.
    /// </summary>
    public static Point Cover(Rectangle pill, DockEdges edge, Size window, Rectangle area)
    {
        int x = edge switch
        {
            DockEdges.Left => area.Left,
            DockEdges.Right => area.Right - window.Width,
            _ => pill.Left + (pill.Width - window.Width) / 2,
        };
        int y = edge switch
        {
            DockEdges.Top => area.Top,
            DockEdges.Bottom => area.Bottom - window.Height,
            _ => pill.Top + (pill.Height - window.Height) / 2,
        };
        return new Point(
            Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - window.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - window.Height)));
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

/// <summary>
/// Janela dos detalhes: cresce da pílula e encolhe de volta para ela. Não rouba foco (herda de <see cref="FloatingForm"/>).
/// Com <see cref="DetailModel"/> desenha o cartão completo; sem ele (sensores com erro) mostra só as linhas de texto.
/// </summary>
internal sealed class FlyoutForm : FloatingForm
{
    internal const int MaxWidthLogical = 380, DetailWidthLogical = 348;
    internal const int MaxInfoLines = 3, MinBarWidthLogical = 48, ExtraGapLogical = 8, MinExtraWidthLogical = 92;
    private const double MaxAreaWidthFraction = 0.45;
    private const int PadX = 18, PadY = 16, HeaderHeight = 42, ZonesGap = 2, ZonesRowHeight = 16, RowHeight = 18, RowGap = 10, InfoLineMinHeight = 16, InfoGap = 5, SectionGap = 14, LabelWidth = 76;

    private readonly record struct CardLayout(int BodyWidth, int BodyHeight, int ExtraWidth, int ZonesHeight, int[] InfoHeights);

    private List<FlyoutLine> _lines = [];
    private DetailModel? _model;
    private float _scale = 1f;
    private int _maxWidth;
    private int? _maxHeight;
    private Size _minBody;
    private DockEdges _edge;
    private Font? _font, _smallFont, _strongFont, _tempFont;
    private Action<Graphics>? _restPainter;
    private bool _closing;

    protected override bool UsesAlphaSurface => true;
    protected override float ShapeRadius => IsMorphing
        ? _scale * (PillShape.RestRadiusLogical + (PillShape.OpenRadiusLogical - PillShape.RestRadiusLogical) * (_closing ? 1 - Motion.Ease(MorphTime) : Motion.Ease(MorphTime)))
        : PillShape.OpenRadiusLogical * _scale;
    protected override float ShapeEar => PillShape.EarLogical * _scale;
    protected override DockEdges AttachedEdge => _edge;
    protected override Color? BorderColor => _edge == DockEdges.None ? Theme.Border : null;
    protected override RectangleF BodyBounds => _edge == DockEdges.None
        ? new RectangleF(0, 0, ClientSize.Width, ClientSize.Height)
        : PillShape.Body(ClientSize, _edge is DockEdges.Top or DockEdges.Bottom, EarPx);

    private int EarPx => (int)Math.Round(PillShape.EarLogical * _scale);

    /// <summary>Encolhendo de volta para a pílula: para o resto do app já está fechado.</summary>
    internal bool IsClosing => _closing;

    /// <summary>Largura máxima do flyout: 380 px lógicos escalados por DPI ou 45% da área útil do monitor, o que for menor.</summary>
    internal static int ComputeMaxWidth(float scale, int? workAreaWidth = null)
    {
        int byDpi = (int)Math.Round(MaxWidthLogical * scale);
        if (workAreaWidth is not > 0) return byDpi;
        int byArea = (int)Math.Floor(workAreaWidth.Value * MaxAreaWidthFraction);
        return Math.Max(1, Math.Min(byDpi, byArea));
    }

    /// <summary>Calcula a largura do corpo e da coluna de complemento mantendo largura mínima para a barra de progresso.</summary>
    internal static (int BodyWidth, int ExtraWidth) ComputeCardWidths(
        int baseWidth,
        int maxWidth,
        int padX,
        int headerRequiredInnerWidth,
        int zonesWidth,
        int measuredExtraWidth,
        int fixedMetricColumnsWidth,
        int minBarWidth,
        int minExtraWidth)
    {
        int effectiveMaxWidth = Math.Max(1, maxWidth);
        int minBodyWidth = Math.Min(Math.Max(1, baseWidth), effectiveMaxWidth);
        int desiredExtra = measuredExtraWidth > 0 ? Math.Max(minExtraWidth, measuredExtraWidth) : 0;
        int metricRequiredInner = fixedMetricColumnsWidth + minBarWidth + desiredExtra;
        int requiredInner = Math.Max(Math.Max(headerRequiredInnerWidth, zonesWidth), metricRequiredInner);
        int bodyWidth = Math.Clamp(requiredInner + 2 * padX, minBodyWidth, effectiveMaxWidth);
        int innerWidth = Math.Max(0, bodyWidth - 2 * padX);
        int maxAllowedExtra = Math.Max(0, innerWidth - fixedMetricColumnsWidth - minBarWidth);
        int extraWidth = Math.Min(desiredExtra, maxAllowedExtra);
        return (bodyWidth, extraWidth);
    }

    /// <summary>Mede a altura de um texto com quebra automática dentro de <paramref name="maxWidth"/>, limitado a <paramref name="maxLines"/> linhas.</summary>
    internal static int MeasureWrappedHeight(Graphics g, string text, Font font, int maxWidth, int minHeight, int maxLines = MaxInfoLines)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) return minHeight;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Trimming = StringTrimming.EllipsisWord,
        };
        float lineHeight = font.GetHeight(g);
        int singleLine = Math.Max(minHeight, (int)Math.Ceiling(lineHeight));
        int clampedLines = Math.Max(1, maxLines);
        int maxHeight = Math.Max(singleLine, (int)Math.Ceiling(lineHeight * clampedLines) + 2);
        var measured = g.MeasureString(text, font, new SizeF(maxWidth, Math.Max(maxHeight * 2f, 4096f)), format);
        return Math.Clamp((int)Math.Ceiling(measured.Height) + 2, singleLine, maxHeight);
    }

    public void SetLines(List<FlyoutLine> lines, float scale, int? maxWidth = null) =>
        SetContent(null, lines, scale, maxWidth, DockEdges.None, Size.Empty);

    /// <summary>Troca o conteúdo e ajusta a janela. <paramref name="minBody"/> é o corpo da pílula, que precisa ficar coberto.</summary>
    public void SetContent(DetailModel? model, List<FlyoutLine> lines, float scale, int? maxWidth, DockEdges edge, Size minBody, int? maxHeight = null)
    {
        int cap = maxWidth is > 0 ? maxWidth.Value : ComputeMaxWidth(scale);
        int? heightCap = maxHeight is > 0 ? maxHeight : null;
        if (model is null && _model is null && _lines.SequenceEqual(lines) && _scale == scale && _maxWidth == cap && _maxHeight == heightCap && _edge == edge && _minBody == minBody) return;
        if (_font is null || _scale != scale) ApplyFonts(scale);
        (_model, _lines, _scale, _maxWidth, _maxHeight, _edge, _minBody) = (model, lines, scale, cap, heightCap, edge, minBody);
        var body = ContentSize();
        body = new Size(Math.Max(body.Width, minBody.Width), Math.Max(body.Height, minBody.Height));
        if (_maxHeight is { } hCap) body = new Size(body.Width, Math.Min(body.Height, Math.Max(hCap, minBody.Height)));
        int ears = 2 * EarPx;
        ClientSize = edge switch
        {
            DockEdges.None => body,
            DockEdges.Top or DockEdges.Bottom => new Size(body.Width + ears, body.Height),
            _ => new Size(body.Width, body.Height + ears),
        };
        Invalidate();
    }

    // As fontes só mudam com a escala (DPI). Atribui as novas antes de descartar as anteriores.
    private void ApplyFonts(float scale)
    {
        Font?[] old = [_font, _smallFont, _strongFont, _tempFont];
        _font = Theme.UiFont(13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _smallFont = Theme.UiFont(12 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _strongFont = Theme.UiSemiboldFont(13 * scale, GraphicsUnit.Pixel);
        _tempFont = Theme.UiSemiboldFont(36 * scale, GraphicsUnit.Pixel);
        Font = _font;
        foreach (var font in old) font?.Dispose();
    }

    private int S(float logical) => (int)Math.Round(logical * _scale);

    private CardLayout ComputeCardLayout(Graphics g, DetailModel m)
    {
        var small = _smallFont ?? Font;
        var strong = _strongFont ?? Font;
        var tempFont = _tempFont ?? Font;

        int padX = S(PadX);
        int tempW = Measure(g, m.Temp, tempFont);
        int chipW = Math.Min(Measure(g, m.Mode, strong) + S(36), S(140));
        int heatW = Measure(g, m.Heat, strong);
        int headerRequiredInner = tempW + S(10) + heatW + S(8) + chipW;
        int zonesW = m.Zones.Length > 0 ? Measure(g, m.Zones, small) : 0;

        int measuredExtraW = m.Rows.Count == 0 ? 0 : m.Rows.Max(r => r.Extra.Length == 0 ? 0 : Measure(g, r.Extra, small));
        int fixedMetricCols = S(22) + S(50) + S(4) + S(38) + S(ExtraGapLogical);
        var (bodyW, extraW) = ComputeCardWidths(
            S(DetailWidthLogical),
            _maxWidth,
            padX,
            headerRequiredInner,
            zonesW,
            measuredExtraW,
            fixedMetricCols,
            S(MinBarWidthLogical),
            S(MinExtraWidthLogical));

        int innerW = Math.Max(0, bodyW - 2 * padX);
        int zonesH = m.Zones.Length > 0
            ? MeasureWrappedHeight(g, m.Zones, small, innerW, S(ZonesRowHeight), maxLines: 2)
            : 0;

        int infoValueW = Math.Max(0, innerW - S(LabelWidth) - S(ExtraGapLogical));
        var infoHeights = new int[m.Infos.Count];
        int infosTotalH = 0;
        for (int i = 0; i < m.Infos.Count; i++)
        {
            int h = MeasureWrappedHeight(g, m.Infos[i].Value, small, infoValueW, S(InfoLineMinHeight), MaxInfoLines);
            infoHeights[i] = h;
            infosTotalH += h;
            if (i + 1 < m.Infos.Count) infosTotalH += S(InfoGap);
        }

        int rowsH = m.Rows.Count > 0 ? m.Rows.Count * S(RowHeight) + (m.Rows.Count - 1) * S(RowGap) : 0;
        int height = 2 * S(PadY) + S(HeaderHeight)
            + (zonesH > 0 ? S(ZonesGap) + zonesH : 0)
            + S(SectionGap) + rowsH
            + (m.Infos.Count > 0 ? 2 * S(SectionGap) - S(2) + infosTotalH : 0);
        if (_maxHeight is { } hCap) height = Math.Min(height, hCap);

        return new CardLayout(bodyW, height, extraW, zonesH, infoHeights);
    }

    private Size ContentSize()
    {
        if (_model is { } m)
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var layout = ComputeCardLayout(g, m);
            return new Size(layout.BodyWidth, layout.BodyHeight);
        }
        int pad = S(PadY), lineH = Font.Height + S(4);
        int textW = _lines.Count == 0 ? 0 : _lines.Max(l => TextRenderer.MeasureText(l.Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width);
        int linesH = _lines.Count == 0 ? 2 * pad : _lines.Count * lineH + 2 * pad - S(4);
        if (_maxHeight is { } hCap) linesH = Math.Min(linesH, hCap);
        return new Size(Math.Min(textW + 2 * pad + S(4), _maxWidth), linesH);
    }

    /// <summary>Abre crescendo de <paramref name="fromScreen"/>, com o conteúdo da pílula esmaecendo para os detalhes.</summary>
    public void OpenFrom(Rectangle fromScreen, Action<Graphics> restPainter)
    {
        _closing = false;
        _restPainter = restPainter;
        HoldBody(fromScreen);
        Show();
        StartMorph(fromScreen, null, Motion.OpenMs);
    }

    /// <summary>Encolhe do corpo atual até <paramref name="toScreen"/> e só então some e chama <paramref name="done"/>.</summary>
    public void CloseTo(Rectangle toScreen, Action done)
    {
        _closing = true;
        StartMorph(ScreenBody, toScreen, Motion.CloseMs, () => { HideNow(); done(); });
    }

    /// <summary>Usa esta janela como a forma vazia que encolhe de <paramref name="fromScreen"/> até a pílula, quando o painel rápido fecha.</summary>
    public void CollapseFrom(Rectangle fromScreen, Rectangle pillWindow, Rectangle toScreen, DockEdges edge, float scale, Action<Graphics> restPainter, Action done)
    {
        if (_font is null || _scale != scale) ApplyFonts(scale);
        (_model, _lines, _scale, _edge, _restPainter, _closing) = (null, [], scale, edge, restPainter, true);
        var window = Rectangle.Union(fromScreen, pillWindow);
        if (edge is DockEdges.Top or DockEdges.Bottom) window.Inflate(EarPx, 0);
        else if (edge != DockEdges.None) window.Inflate(0, EarPx);
        Bounds = window;
        HoldBody(fromScreen);
        Show();
        StartMorph(fromScreen, toScreen, Motion.CloseMs, () => { HideNow(); done(); });
    }

    /// <summary>Some na hora, sem animação.</summary>
    public void HideNow()
    {
        StopMorph();
        _closing = false;
        Hide();
    }

    protected override void PaintContent(Graphics g)
    {
        double t = MorphTime;
        float details = !IsMorphing ? 1 : _closing ? 1 - Motion.Ramp(t, 0, 0.15) : Motion.Ramp(t, 0.12, 0.5);
        float rest = !IsMorphing ? 0 : _closing ? Motion.Ramp(t, 0.15, 0.5) : 1 - Motion.Ramp(t, 0, 0.12);
        if (details > 0)
        {
            if (_model is { } m) PaintModel(g, m);
            else PaintLines(g);
            FadeContent(g, details);
        }
        else if (rest > 0 && _restPainter is { } paint)
        {
            var state = g.Save();
            paint(g);
            g.Restore(state);
            FadeContent(g, rest);
        }
    }

    private void PaintLines(Graphics g)
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            var color = _lines[i].TextColor is { } explicitColor ? explicitColor
                : _lines[i].Temp is { } t ? TrayIconRenderer.TempColor(t)
                : _lines[i].IsWarning ? Theme.TempWarm
                : Theme.Fg;
            DrawText(g, _lines[i].Text, Font, color, LineBounds(i));
        }
    }

    private void PaintModel(Graphics g, DetailModel m)
    {
        var body = Rectangle.Round(BodyBounds);
        int x = body.X + S(PadX), right = body.Right - S(PadX), y = body.Y + S(PadY);
        int innerW = Math.Max(0, right - x);
        var small = _smallFont ?? Font;
        var strong = _strongFont ?? Font;
        var layout = ComputeCardLayout(g, m);

        // Cabeçalho: temperatura grande, estado por extenso ao lado e modo atual à direita.
        int tempW = Measure(g, m.Temp, _tempFont ?? Font);
        DrawText(g, m.Temp, _tempFont ?? Font, m.TempColor, new Rectangle(x, y, tempW, S(HeaderHeight)));
        int chipW = Math.Min(Measure(g, m.Mode, strong) + S(36), S(140)), chipH = S(28);
        var chip = new Rectangle(right - chipW, y + (S(HeaderHeight) - chipH) / 2, chipW, chipH);
        using (var raised = new SolidBrush(Theme.Raised))
        using (var path = CreateRoundedPath(chip, chipH / 2f, chipH / 2f, chipH / 2f, chipH / 2f))
            g.FillPath(raised, path);
        using (var dot = new SolidBrush(m.ModeColor))
            g.FillEllipse(dot, chip.X + S(11), chip.Y + (chipH - S(8)) / 2f, S(8), S(8));
        DrawText(g, m.Mode, strong, Theme.Fg, Rectangle.FromLTRB(chip.X + S(25), chip.Y, chip.Right - S(8), chip.Bottom));
        int stateX = x + tempW + S(10);
        var stateBox = Rectangle.FromLTRB(stateX, y, Math.Max(stateX, chip.X - S(8)), y + S(HeaderHeight));
        if (Measure(g, m.Heat, strong) <= stateBox.Width)
            DrawText(g, m.Heat, strong, Theme.Fg, stateBox);
        else
            DrawWrappedText(g, m.Heat, strong, Theme.Fg, stateBox, StringAlignment.Near, StringAlignment.Center);

        y += S(HeaderHeight);
        if (m.Zones.Length > 0 && layout.ZonesHeight > 0)
        {
            y += S(ZonesGap);
            DrawWrappedText(g, m.Zones, small, Theme.Muted, new Rectangle(x, y, innerW, layout.ZonesHeight));
            y += layout.ZonesHeight;
        }
        y += S(SectionGap);

        // Indicadores: ícone, nome, barra, porcentagem e complemento com largura dinâmica.
        int extraW = layout.ExtraWidth, extraGap = extraW > 0 ? S(ExtraGapLogical) : 0;
        int pctW = S(38), nameW = S(50), icon = S(15);
        foreach (var row in m.Rows)
        {
            int h = S(RowHeight);
            MetricIcons.Draw(g, row.Metric, new RectangleF(x, y + (h - icon) / 2f, icon, icon), row.Percent is null ? Theme.Muted : row.Color);
            DrawText(g, row.Name, Font, Theme.Fg, new Rectangle(x + S(22), y, nameW, h));
            var extra = new Rectangle(right - extraW, y, extraW, h);
            var pct = new Rectangle(extra.X - extraGap - pctW, y, pctW, h);
            DrawText(g, row.Percent is { } p ? $"{p}%" : "–", strong, row.Percent is null ? Theme.Muted : row.Warning ? row.Color : Theme.Fg, pct, StringAlignment.Far);
            if (extraW > 0) DrawText(g, row.Extra, small, Theme.Muted, extra, StringAlignment.Far);
            int barX = x + S(22) + nameW;
            DrawBar(g, new RectangleF(barX, y + (h - S(4)) / 2f, Math.Max(0, pct.X - S(4) - barX), S(4)), row.Percent, row.Color);
            y += h + S(RowGap);
        }
        y += S(SectionGap - RowGap - 1);

        if (m.Infos.Count == 0) return;
        int contentBottom = body.Bottom - S(PadY);
        if (y >= contentBottom) return;
        using (var line = new Pen(Theme.Border, Math.Max(1f, _scale)))
            g.DrawLine(line, x, y, right, y);
        y += S(SectionGap - 1);
        int labelW = S(LabelWidth);
        int valueX = x + labelW + S(ExtraGapLogical);
        int valueW = Math.Max(0, right - valueX);
        for (int i = 0; i < m.Infos.Count; i++)
        {
            int infoH = layout.InfoHeights[i];
            if (y >= contentBottom) break;
            int drawH = Math.Min(infoH, contentBottom - y);
            var info = m.Infos[i];
            DrawText(g, info.Label, small, Theme.Muted, new Rectangle(x, y, labelW, Math.Min(S(InfoLineMinHeight) + 2, drawH)), StringAlignment.Near, StringAlignment.Near);
            DrawWrappedText(g, info.Value, small, info.Color ?? Theme.Fg, new Rectangle(valueX, y, valueW, drawH), StringAlignment.Far);
            y += infoH + S(InfoGap);
        }
    }

    private static void DrawBar(Graphics g, RectangleF box, int? percent, Color color)
    {
        if (box.Width <= 0) return;
        float r = box.Height / 2;
        using (var track = new SolidBrush(Theme.Border))
        using (var path = CreateRoundedPath(box, r, r, r, r))
            g.FillPath(track, path);
        if (percent is not > 0) return;
        box.Width = Math.Max(box.Height, box.Width * Math.Min(percent.Value, 100) / 100f);
        using var fill = new SolidBrush(color);
        using var bar = CreateRoundedPath(box, r, r, r, r);
        g.FillPath(fill, bar);
    }

    private static int Measure(Graphics g, string text, Font font) =>
        (int)Math.Ceiling(g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width) + 2;

    private static void DrawText(Graphics g, string text, Font font, Color color, Rectangle box, StringAlignment align = StringAlignment.Near, StringAlignment lineAlign = StringAlignment.Center)
    {
        if (text.Length == 0 || box.Width <= 0 || box.Height <= 0) return;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = lineAlign,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap, // sem LineLimit: uma linha um pouco mais alta que a caixa sumiria
        };
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, box, format);
    }

    private static void DrawWrappedText(Graphics g, string text, Font font, Color color, Rectangle box, StringAlignment align = StringAlignment.Near, StringAlignment lineAlign = StringAlignment.Near)
    {
        if (text.Length == 0 || box.Width <= 0 || box.Height <= 0) return;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = lineAlign,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.LineLimit,
        };
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, box, format);
    }

    /// <summary>Área de uma linha para o leitor de tela; no cartão completo todas apontam para o cartão.</summary>
    internal Rectangle LineBounds(int index)
    {
        var body = Rectangle.Round(BodyBounds);
        if (_model is not null) return body;
        int pad = S(PadY), lineH = Font.Height + S(4);
        return new Rectangle(body.X + pad, body.Y + pad + index * lineH, Math.Max(0, body.Width - 2 * pad), lineH);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        foreach (var font in new[] { _font, _smallFont, _strongFont, _tempFont }) font?.Dispose();
        _font = _smallFont = _strongFont = _tempFont = null;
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

/// <summary>Liga os detalhes à pílula: abrem 300 ms depois de o mouse entrar e fecham 150 ms depois de sair dos dois. Clique e arraste nos detalhes valem para a pílula.</summary>
internal sealed class PillFlyout : IDisposable
{
    private Point? _downAt;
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
        _form.MouseEnter += OnFormMouseEnter;
        _form.MouseLeave += OnPillMouseLeave;
        _form.MouseDown += OnFormMouseDown;
        _form.MouseMove += OnFormMouseMove;
        _form.MouseUp += OnFormMouseUp;
        _show.Tick += OnShowTick;
        _hide.Tick += OnHideTick;
    }

    public bool IsVisible => !_disposed && _form.Visible && !_form.IsClosing;

    /// <summary>Indica se o flyout está visível ou em aquecimento de hover na pílula (pede leitura de NVML).</summary>
    public bool IsActive => !_disposed && (IsVisible || _show.Enabled);

    private void OnPillMouseEnter(object? sender, EventArgs e)
    {
        if (_disposed || _pill.ClickThrough) return;
        _hide.Stop();
        if (!IsVisible) _show.Start();
        NotifyActivityChanged();
    }

    private void OnPillMouseLeave(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _show.Stop();
        if (IsVisible) _hide.Start();
        else _sampler.Stop();
        NotifyActivityChanged();
    }

    private void OnFormMouseEnter(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _hide.Stop();
    }

    private void OnFormMouseDown(object? sender, MouseEventArgs e)
    {
        if (!_disposed && e.Button == MouseButtons.Left) _downAt = Control.MousePosition;
    }

    private void OnFormMouseMove(object? sender, MouseEventArgs e)
    {
        if (_disposed || _downAt is not { } down || _pill.LockPosition) return;
        var now = Control.MousePosition;
        if (Math.Abs(now.X - down.X) <= 3 && Math.Abs(now.Y - down.Y) <= 3) return;
        _downAt = null;
        Hide();
        _pill.ContinueDrag();
    }

    private void OnFormMouseUp(object? sender, MouseEventArgs e)
    {
        if (_disposed || e.Button != MouseButtons.Left || _downAt is null) return;
        _downAt = null;
        _pill.RaiseClicked();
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
        if (IsVisible) _form.CloseTo(_pill.ScreenBody, () => _pill.CoverByFlyout(false));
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
        if (IsVisible) Refresh();
    }

    public void UpdateError(string? sensorError)
    {
        if (_disposed) return;
        _sensorError = sensorError;
        if (IsVisible) Refresh();
    }

    /// <summary>Atualiza os limites de aviso e redesenha imediatamente se o flyout estiver visível.</summary>
    public void SetThresholds(MetricThresholds thresholds)
    {
        if (_disposed || _thresholds == thresholds) return;
        _thresholds = thresholds;
        if (IsVisible) Refresh(force: true);
    }

    /// <summary>Atualiza o flyout quando a contagem regressiva ou o estado do segundo plano mudam.</summary>
    public void RefreshCountdown()
    {
        if (_disposed || !IsVisible) return;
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
        var model = _latest is null ? null : DetailModel.From(_latest, mode, background, backgroundCountdown is null ? "ligado" : $"ligado ({backgroundCountdown} restantes)",
            auto, topApps, _sensorError, clamshell, autoState, autoReason, _thresholds);
        var edge = _pill.DockEdge;
        int maxHeight = edge is DockEdges.Left or DockEdges.Right
            ? Math.Max(1, area.Height - 2 * (int)Math.Round(PillShape.EarLogical * scale))
            : area.Height;
        _form.SetContent(model, lines, scale, maxWidth, edge, _pill.ScreenBody.Size, maxHeight);
        _form.Location = FlyoutPlacement.Cover(_pill.Bounds, edge, _form.Size, area);
    }

    private void ShowNow()
    {
        if (_disposed) return;
        _sampler.Start();
        var from = _form.Visible ? _form.ScreenBody : _pill.ScreenBody; // reaberto no meio do fechamento: segue de onde está
        Refresh(force: true);
        _form.ContextMenuStrip = _pill.ContextMenuStrip;
        _form.OpenFrom(from, PaintPill);
        _pill.CoverByFlyout(true);
    }

    /// <summary>Corpo dos detalhes na tela, se abertos: o painel rápido cresce daqui.</summary>
    internal Rectangle? OpenBody => IsVisible ? _form.ScreenBody : null;

    /// <summary>O painel rápido fechou: a forma encolhe de <paramref name="fromScreen"/> até a pílula.</summary>
    internal void CollapseFrom(Rectangle fromScreen)
    {
        if (_disposed || !_pill.Visible || !Motion.Enabled) return;
        _pill.CoverByFlyout(true);
        _form.CollapseFrom(fromScreen, _pill.Bounds, _pill.ScreenBody, _pill.DockEdge, _pill.DeviceDpi / 96f, PaintPill, () => _pill.CoverByFlyout(false));
    }

    private void PaintPill(Graphics g)
    {
        if (_pill.IsDisposed) return;
        g.TranslateTransform(_pill.Left - _form.Left, _pill.Top - _form.Top);
        _pill.PaintItems(g);
    }

    internal void Hide()
    {
        if (_disposed) return;
        _show.Stop();
        _hide.Stop();
        _downAt = null;
        _form.HideNow();
        _pill.CoverByFlyout(false);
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
        _form.MouseEnter -= OnFormMouseEnter;
        _form.MouseLeave -= OnPillMouseLeave;
        _form.MouseDown -= OnFormMouseDown;
        _form.MouseMove -= OnFormMouseMove;
        _form.MouseUp -= OnFormMouseUp;
        _show.Tick -= OnShowTick;
        _hide.Tick -= OnHideTick;
        _show.Dispose();
        _hide.Dispose();
        _sampler.Dispose();
        _form.Dispose();
    }
}
