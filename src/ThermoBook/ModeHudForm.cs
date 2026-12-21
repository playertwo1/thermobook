using System.Drawing.Drawing2D;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// HUD flutuante transitório ao alternar o modo de energia por atalho global: nunca rouba foco,
/// não aparece no Alt+Tab, deixa cliques passarem para as janelas abaixo e fecha sozinho após ~1,8 s.
/// </summary>
internal sealed class ModeHudForm : FloatingForm
{
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);

    internal const int DismissDelayMs = 1800;
    private const int MaxWidthLogical = 360;
    private const int MinWidthLogical = 220;
    private const int MarginLogical = 16;
    private const int BottomMarginLogical = 48;
    private const TextFormatFlags TitleFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    private const TextFormatFlags DescFlags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    private readonly System.Windows.Forms.Timer _dismissTimer = new() { Interval = DismissDelayMs };
    private PowerMode? _mode;
    private float _scale = 1f;
    private Font _titleFont;
    private Font _descFont;
    private Rectangle _lastWorkArea;

    protected override bool CanActivate => false;
    protected override int RegionRadius => (int)Math.Round(14 * _scale);
    protected override Color? BorderColor => Theme.Border;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TRANSPARENT;
            return cp;
        }
    }

    internal PowerMode? CurrentMode => _mode;

    public ModeHudForm()
    {
        Text = "Modo de energia do ThermoBook";
        AccessibleName = "Modo de energia do ThermoBook";
        _scale = DeviceDpi / 96f;
        _titleFont = Theme.UiFont(15 * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _descFont = Theme.UiFont(12 * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            if (!IsDisposed && Visible) Hide();
        };
    }

    /// <summary>Calcula a posição inferior centralizada do HUD sempre dentro da área útil do monitor.</summary>
    internal static Point ComputeLocation(Size hudSize, Rectangle workArea, float scale)
    {
        int bottomMargin = (int)Math.Round(BottomMarginLogical * scale);
        int x = workArea.Left + (workArea.Width - hudSize.Width) / 2;
        int y = workArea.Bottom - hudSize.Height - bottomMargin;
        return new Point(
            Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - hudSize.Width)),
            Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - hudSize.Height)));
    }

    /// <summary>Exibe ou atualiza o HUD no lugar com o modo ativo e reinicia o temporizador de fechamento.</summary>
    public void ShowMode(PowerMode mode, Rectangle workArea)
    {
        if (IsDisposed || Disposing) return;
        _mode = mode;
        _lastWorkArea = workArea;
        AccessibleName = $"Modo de energia: {mode.Name}. {mode.Description}";
        UpdateScale(DeviceDpi / 96f);
        UpdateLayoutAndPosition(workArea);
        if (!Visible) Show();
        else Invalidate();
        _dismissTimer.Stop();
        _dismissTimer.Start();
    }

    /// <summary>Esconde o HUD imediatamente e interrompe o temporizador.</summary>
    public void HideHud()
    {
        if (IsDisposed || Disposing) return;
        _dismissTimer.Stop();
        if (Visible) Hide();
    }

    private void UpdateScale(float nextScale)
    {
        if (nextScale <= 0f || nextScale == _scale) return;
        _scale = nextScale;
        var nextTitle = Theme.UiFont(15 * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        var nextDesc = Theme.UiFont(12 * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        var prevTitle = _titleFont;
        var prevDesc = _descFont;
        _titleFont = nextTitle;
        _descFont = nextDesc;
        prevTitle.Dispose();
        prevDesc.Dispose();
    }

    private void UpdateLayoutAndPosition(Rectangle workArea)
    {
        if (_mode is null) return;
        int padX = (int)Math.Round(16 * _scale);
        int padY = (int)Math.Round(12 * _scale);
        int dotSize = (int)Math.Round(10 * _scale);
        int dotGap = (int)Math.Round(10 * _scale);
        int lineGap = (int)Math.Round(4 * _scale);
        int sideMargin = (int)Math.Round(MarginLogical * _scale);

        int maxWidth = Math.Max(120, Math.Min((int)Math.Round(MaxWidthLogical * _scale), workArea.Width - 2 * sideMargin));
        int minWidth = Math.Min(maxWidth, (int)Math.Round(MinWidthLogical * _scale));
        int maxContentWidth = Math.Max(60, maxWidth - 2 * padX);

        var titleSize = TextRenderer.MeasureText(_mode.Name, _titleFont, new Size(Math.Max(40, maxContentWidth - dotSize - dotGap), int.MaxValue), TitleFlags);
        var descSize = TextRenderer.MeasureText(_mode.Description, _descFont, new Size(maxContentWidth, int.MaxValue), DescFlags);

        int contentWidth = Math.Max(dotSize + dotGap + titleSize.Width, descSize.Width);
        int width = Math.Clamp(contentWidth + 2 * padX, minWidth, maxWidth);
        int titleRowHeight = Math.Max(dotSize, titleSize.Height);
        int height = padY + titleRowHeight + lineGap + descSize.Height + padY;

        ClientSize = new Size(width, height);
        Location = ComputeLocation(Size, workArea, _scale);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateScale(e.DeviceDpiNew / 96f);
        var area = _lastWorkArea.Width > 0 && _lastWorkArea.Height > 0
            ? Screen.FromRectangle(Bounds).WorkingArea
            : Screen.FromControl(this).WorkingArea;
        _lastWorkArea = area;
        UpdateLayoutAndPosition(area);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_mode is null) return;

        var g = e.Graphics;
        int padX = (int)Math.Round(16 * _scale);
        int padY = (int)Math.Round(12 * _scale);
        int dotSize = (int)Math.Round(10 * _scale);
        int dotGap = (int)Math.Round(10 * _scale);
        int lineGap = (int)Math.Round(4 * _scale);
        int contentWidth = Math.Max(0, ClientSize.Width - 2 * padX);

        int titleHeight = _titleFont.Height;
        int titleRowHeight = Math.Max(dotSize, titleHeight);
        int dotY = padY + (titleRowHeight - dotSize) / 2;

        var prevSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var dotBrush = new SolidBrush(PillForm.ModeColor(_mode.Name)))
            g.FillEllipse(dotBrush, padX, dotY, dotSize, dotSize);
        g.SmoothingMode = prevSmoothing;

        var titleRect = new Rectangle(padX + dotSize + dotGap, padY + (titleRowHeight - titleHeight) / 2, Math.Max(0, contentWidth - dotSize - dotGap), titleHeight);
        TextRenderer.DrawText(g, _mode.Name, _titleFont, titleRect, Theme.Fg, TitleFlags);

        int descY = padY + titleRowHeight + lineGap;
        var descRect = new Rectangle(padX, descY, contentWidth, Math.Max(0, ClientSize.Height - descY - padY));
        TextRenderer.DrawText(g, _mode.Description, _descFont, descRect, Theme.Muted, DescFlags);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST)
        {
            m.Result = HTTRANSPARENT;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dismissTimer.Stop();
            _dismissTimer.Dispose();
            _titleFont.Dispose();
            _descFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
