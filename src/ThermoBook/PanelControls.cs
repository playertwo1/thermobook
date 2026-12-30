using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ThermoBook;

/// <summary>Medidas e desenho comuns do painel completo: mesma forma arredondada da pílula, em três tamanhos.</summary>
internal static class PanelShape
{
    public const int CardRadius = 14, SegmentRadius = 10, ControlRadius = 8;

    /// <summary>Preenche um retângulo arredondado; <paramref name="outside"/> pinta o que sobra nos cantos.</summary>
    public static void Fill(Graphics g, RectangleF bounds, float radius, Color fill, Color? outside = null)
    {
        if (outside is { } o) g.Clear(o);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var brush = new SolidBrush(fill);
        using var path = Rounded(bounds, radius);
        g.FillPath(brush, path);
        g.Restore(state);
    }

    /// <summary>Contorno arredondado por dentro de <paramref name="bounds"/>.</summary>
    public static void Outline(Graphics g, RectangleF bounds, float radius, Color color, float width)
    {
        if (bounds.Width <= width || bounds.Height <= width) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        bounds.Inflate(-width / 2, -width / 2);
        using var pen = new Pen(color, width);
        using var path = Rounded(bounds, radius - width / 2);
        g.DrawPath(pen, path);
        g.Restore(state);
    }

    private static GraphicsPath Rounded(RectangleF b, float radius)
    {
        float r = Math.Max(0.5f, Math.Min(radius, Math.Min(b.Width, b.Height) / 2f));
        return FloatingForm.CreateRoundedPath(b, r, r, r, r);
    }
}

/// <summary>Faixa de opções exclusivas (Ao vivo / 24 h, seções das Configurações): botões encostados num fundo arredondado único.</summary>
internal sealed class SegmentBar : FlowLayoutPanel
{
    public SegmentBar()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = true;
        BackColor = Theme.Raised;
        Padding = new Padding(3);
        DoubleBuffered = ResizeRedraw = true;
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        if (e.Control is { } c) c.Margin = Padding.Empty;
        base.OnControlAdded(e);
    }

    protected override void OnPaintBackground(PaintEventArgs e) =>
        PanelShape.Fill(e.Graphics, ClientRectangle, PanelShape.SegmentRadius * DeviceDpi / 96f, BackColor, Parent?.BackColor ?? Theme.Bg);
}

/// <summary>
/// Página rolável em que cada seção (do título até o próximo título) aparece num cartão. Os controles continuam numa lista só,
/// na mesma ordem de tabulação; o cartão é só o fundo, e os filhos herdam a cor dele.
/// </summary>
internal sealed class SectionList : FlowLayoutPanel
{
    private const int InsetX = 16, InsetY = 12;
    private readonly Func<Font> _headerFont;

    /// <param name="headerFont">Fonte atual dos títulos de seção: é por ela que a lista reconhece onde um cartão começa.</param>
    public SectionList(Func<Font> headerFont)
    {
        _headerFont = headerFont;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoScroll = true;
        BackColor = Theme.Raised;
        Padding = new Padding(12 + InsetX, 8 + InsetY, 12 + InsetX, 12 + InsetY);
        DoubleBuffered = ResizeRedraw = true;
        Theme.ApplyDarkExplorer(this);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Invalidate(); // um texto que quebra ou uma linha que some muda a altura do cartão
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
        float radius = PanelShape.CardRadius * DeviceDpi / 96f;
        foreach (var card in Cards())
            if (card.IntersectsWith(e.ClipRectangle)) PanelShape.Fill(e.Graphics, card, radius, BackColor);
    }

    internal List<Rectangle> Cards()
    {
        var cards = new List<Rectangle>();
        int dx = LogicalToDeviceUnits(InsetX), dy = LogicalToDeviceUnits(InsetY);
        int left = Padding.Left - dx, width = ClientSize.Width - Padding.Horizontal + 2 * dx;
        int top = 0, bottom = 0;
        bool open = false;
        var header = _headerFont();
        void Close() { if (open) cards.Add(new Rectangle(left, top - dy, width, bottom - top + 2 * dy)); }
        foreach (Control c in Controls)
        {
            if (!c.Visible) continue;
            if (c is Label && ReferenceEquals(c.Font, header))
            {
                Close();
                (open, top, bottom) = (true, c.Top, c.Bottom);
            }
            else if (open && !IsGap(c)) bottom = Math.Max(bottom, c.Bottom);
        }
        Close();
        return cards;
    }

    /// <summary>O separador entre seções vira o espaço preto entre dois cartões.</summary>
    private static bool IsGap(Control c) => c is Panel { Controls.Count: 0 } && c.BackColor == Theme.Bg;
}

/// <summary>
/// Caixa de seleção no estilo do painel. <see cref="IsSwitch"/> desenha uma chave liga/desliga, para opções que valem na hora;
/// sem ela, um quadrado com visto, para escolher itens de uma lista. O estado também se lê pela forma, não só pela cor.
/// </summary>
internal sealed class ToggleCheck : CheckBox
{
    private const int SwitchWidth = 34, SwitchHeight = 18, BoxSize = 16, Gap = 10, PadY = 3;
    private bool _hover;
    private (string Text, Font Font, int MaxWidth, int Dpi, TextFormatFlags Flags) _measuredFor;
    private Size _measured;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsSwitch { get; init; }

    private Size Glyph => IsSwitch
        ? new Size(LogicalToDeviceUnits(SwitchWidth), LogicalToDeviceUnits(SwitchHeight))
        : new Size(LogicalToDeviceUnits(BoxSize), LogicalToDeviceUnits(BoxSize));

    private TextFormatFlags TextFlags => TextFormatFlags.WordBreak | TextFormatFlags.NoPadding
        | (!UseMnemonic ? TextFormatFlags.NoPrefix : ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix);

    public override Size GetPreferredSize(Size proposedSize)
    {
        // O layout da página pergunta isto centenas de vezes; medir o texto toda vez deixava a abertura três vezes mais lenta.
        var key = (Text, Font, MaximumSize.Width, DeviceDpi, TextFlags);
        if (key == _measuredFor) return _measured;
        var glyph = Glyph;
        int offset = glyph.Width + LogicalToDeviceUnits(Gap) + 2;
        int max = MaximumSize.Width > 0 ? Math.Max(1, MaximumSize.Width - offset) : int.MaxValue;
        var text = TextRenderer.MeasureText(Text, Font, new Size(max, int.MaxValue), TextFlags);
        _measuredFor = key;
        return _measured = new Size(offset + text.Width + 2, Math.Max(glyph.Height, text.Height) + 2 * LogicalToDeviceUnits(PadY));
    }

    protected override void OnMouseEnter(EventArgs eventargs) { _hover = true; base.OnMouseEnter(eventargs); Invalidate(); }
    protected override void OnMouseLeave(EventArgs eventargs) { _hover = false; base.OnMouseLeave(eventargs); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        float k = DeviceDpi / 96f;
        var glyph = Glyph;
        int lineH = Math.Max(glyph.Height, Font.Height);
        int top = Height - 2 * LogicalToDeviceUnits(PadY) > 2 * lineH ? LogicalToDeviceUnits(PadY) : (Height - glyph.Height) / 2;
        var box = new RectangleF(1, top, glyph.Width, glyph.Height);
        float radius = IsSwitch ? box.Height / 2 : 4 * k;
        Color on = !Enabled ? Theme.Muted : Theme.Accent, off = Enabled && _hover ? Theme.Fg : Theme.Muted;

        if (Checked) PanelShape.Fill(g, box, radius, on);
        else PanelShape.Outline(g, box, radius, off, Math.Max(1f, 1.25f * k));
        if (IsSwitch)
        {
            float d = box.Height - 8 * k, x = Checked ? box.Right - d - 4 * k : box.X + 4 * k;
            using var knob = new SolidBrush(Checked ? Theme.Bg : off);
            g.FillEllipse(knob, x, box.Y + 4 * k, d, d);
        }
        else if (Checked)
        {
            using var pen = new Pen(Theme.Bg, 2 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, [new PointF(box.X + 4 * k, box.Y + 8.2f * k), new PointF(box.X + 7 * k, box.Y + 11.2f * k), new PointF(box.X + 12 * k, box.Y + 5 * k)]);
        }

        int textX = glyph.Width + LogicalToDeviceUnits(Gap) + 1;
        var area = new Rectangle(textX, 0, Math.Max(0, Width - textX), Height);
        var size = TextRenderer.MeasureText(g, Text, Font, new Size(area.Width, int.MaxValue), TextFlags);
        area.Y = Math.Max(0, (Height - size.Height) / 2);
        area.Height = Height - area.Y;
        TextRenderer.DrawText(g, Text, Font, area, Enabled ? ForeColor : Theme.Muted, TextFlags);
        if (Focused && ShowFocusCues) PanelShape.Outline(g, new RectangleF(0, 0, Width, Height), PanelShape.ControlRadius * k, Theme.Accent, Math.Max(1f, 1.5f * k));
    }
}

/// <summary>Lista suspensa com o campo fechado desenhado no estilo do painel; o Windows ainda desenha a lista aberta e cuida do teclado.</summary>
internal sealed class DarkCombo : ComboBox
{
    private const int WM_PAINT = 0x000F, WM_CTLCOLOREDIT = 0x0133, WM_CTLCOLORSTATIC = 0x0138, GW_CHILD = 5;

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    private struct Rect { public int Left, Top, Right, Bottom; }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CTLCOLORSTATIC)
        {
            // Desabilitado, o campo de texto pede a cor como rótulo e o Windows responderia branco.
            var edit = Message.Create(m.HWnd, WM_CTLCOLOREDIT, m.WParam, m.LParam);
            base.WndProc(ref edit);
            m.Result = edit.Result;
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == WM_PAINT && IsHandleCreated) PaintField();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    private void PaintField()
    {
        using var screen = Graphics.FromHwnd(Handle);
        bool editable = DropDownStyle == ComboBoxStyle.DropDown;
        if (editable && GetWindow(Handle, GW_CHILD) is var edit and not 0 && GetWindowRect(edit, out var r))
            screen.ExcludeClip(RectangleToClient(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom))); // o campo de texto se desenha sozinho
        using var buffer = BufferedGraphicsManager.Current.Allocate(screen, ClientRectangle);
        var g = buffer.Graphics;
        float k = DeviceDpi / 96f, radius = PanelShape.ControlRadius * k * 0.75f;
        Color back = Parent?.BackColor == Theme.Raised ? Theme.Border : Theme.Raised;
        PanelShape.Fill(g, ClientRectangle, radius, back, Parent?.BackColor ?? Theme.Bg);
        if (Focused) PanelShape.Outline(g, ClientRectangle, radius, Theme.Accent, Math.Max(1f, 1.5f * k));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fore = Enabled ? ForeColor : Theme.Muted;
        float cx = Width - 14 * k, cy = Height / 2f;
        using (var pen = new Pen(fore, 1.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, [new PointF(cx - 4 * k, cy - 2 * k), new PointF(cx, cy + 2 * k), new PointF(cx + 4 * k, cy - 2 * k)]);
        if (editable)
        {
            buffer.Render(screen);
            return;
        }
        int pad = (int)(8 * k);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(pad, 0, Math.Max(0, (int)(cx - 8 * k) - pad), Height), fore, back,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        buffer.Render(screen);
    }
}
