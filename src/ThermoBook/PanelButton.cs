using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ThermoBook;

/// <summary>Ícone opcional em cima do texto dos botões de ação do painel rápido.</summary>
internal enum PanelIcon { None, Lid, Power, Sliders }

/// <summary>
/// Botão do painel rápido: cantos arredondados, ícone opcional e texto centralizado. Continua um <see cref="Button"/> comum
/// (cores por <see cref="Theme.Highlight"/>, teclado e leitor de tela), só o desenho é próprio.
/// </summary>
internal sealed class PanelButton : Theme.DarkButton
{
    private const int RadiusLogical = 12, IconLogical = 18, IconGapLogical = 5;
    private bool _hover, _down;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PanelIcon Icon { get; init; }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent) { _down = true; base.OnMouseDown(mevent); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs mevent) { _down = false; base.OnMouseUp(mevent); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = DeviceDpi / 96f;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        Color back = !Enabled ? DisabledBackColor : _hover && !_down ? FlatAppearance.MouseOverBackColor : BackColor;
        Color fore = Enabled ? ForeColor : DisabledForeColor;
        float r = Math.Min(RadiusLogical * k, Height / 2f);
        using (var fill = new SolidBrush(back))
        using (var path = FloatingForm.CreateRoundedPath(new RectangleF(0, 0, Width, Height), r, r, r, r))
            g.FillPath(fill, path);
        if (Focused)
        {
            float w = 2 * k;
            using var pen = new Pen(Theme.FocusBorderColor(this), w);
            using var ring = FloatingForm.CreateRoundedPath(new RectangleF(w / 2, w / 2, Width - w, Height - w), r - w / 2, r - w / 2, r - w / 2, r - w / 2);
            g.DrawPath(pen, ring);
        }

        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
        int inset = (int)Math.Round(4 * k);
        var area = Rectangle.Inflate(ClientRectangle, -inset, 0);
        bool singleLine = AutoEllipsis;
        int textH = singleLine ? Font.Height : TextRenderer.MeasureText(g, Text, Font, new Size(area.Width, int.MaxValue), flags).Height;
        int icon = Icon == PanelIcon.None ? 0 : (int)Math.Round(IconLogical * k), gap = icon == 0 ? 0 : (int)Math.Round(IconGapLogical * k);
        int y = Math.Max(0, (Height - icon - gap - textH) / 2);
        if (icon > 0) DrawIcon(g, Icon, new RectangleF((Width - icon) / 2f, y, icon, icon), fore);
        var box = new Rectangle(area.X, y + icon + gap, area.Width, Math.Max(textH, 1));
        TextRenderer.DrawText(g, Text, Font, box, fore, singleLine
            ? TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
            : flags);
    }

    private static void DrawIcon(Graphics g, PanelIcon icon, RectangleF box, Color color)
    {
        var state = g.Save();
        float k = box.Width / 18f;
        g.TranslateTransform(box.X, box.Y);
        g.ScaleTransform(k, k);
        using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (icon)
        {
            case PanelIcon.Lid: // notebook
                g.DrawRectangle(pen, 3, 4, 12, 8);
                g.DrawLine(pen, 1.5f, 14.5f, 16.5f, 14.5f);
                break;
            case PanelIcon.Power:
                g.DrawLine(pen, 9, 2, 9, 8);
                g.DrawArc(pen, 3, 3.5f, 12, 12, -48, 276);
                break;
            case PanelIcon.Sliders:
                g.DrawLine(pen, 2, 5, 9.5f, 5);
                g.DrawLine(pen, 14.5f, 5, 16, 5);
                g.DrawEllipse(pen, 10, 3, 4, 4);
                g.DrawLine(pen, 2, 13, 3.5f, 13);
                g.DrawLine(pen, 8.5f, 13, 16, 13);
                g.DrawEllipse(pen, 4, 11, 4, 4);
                break;
        }
        g.Restore(state);
    }
}
