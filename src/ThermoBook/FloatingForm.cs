using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ThermoBook;

/// <summary>
/// Base das janelas flutuantes (pílula e flyout): sem borda, sempre no topo, sem foco, fora da barra de tarefas e do Alt+Tab,
/// com cantos arredondados por <see cref="Region"/> própria, como o OpenUsage. O arredondamento do DWM no Windows 11 fica desligado:
/// ele arredonda os 4 cantos e desenha um contorno claro.
/// </summary>
internal abstract partial class FloatingForm : Form
{
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const int GWL_EXSTYLE = -20;
    private const uint LWA_ALPHA = 0x2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    private const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
    private bool _clickThrough;

    protected FloatingForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        DoubleBuffered = true;
    }

    /// <summary>Raio dos cantos. A pílula é uma cápsula completa.</summary>
    protected virtual int RegionRadius => Math.Min(Width, Height) / 2;

    /// <summary>Bordas da tela que a janela toca: esses cantos ficam retos (notch). Só a pílula encosta.</summary>
    protected virtual DockEdges DockedEdges => DockEdges.None;

    /// <summary>Cor da borda arredondada de 1 px pintada dentro da <see cref="Region"/>; null não pinta borda (ex.: pílula).</summary>
    protected virtual Color? BorderColor => null;

    /// <summary>false (padrão): nunca recebe foco. true: janela interativa por teclado, como o painel rápido.</summary>
    protected virtual bool CanActivate => false;

    /// <summary>Quando true, cliques e movimentos do mouse atravessam a janela (<c>WS_EX_TRANSPARENT | WS_EX_LAYERED</c>).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough == value) return;
            _clickThrough = value;
            OnClickThroughChanged();
            if (IsHandleCreated) ApplyClickThroughStyle();
        }
    }

    /// <summary>Gancho para subclasses cancelarem interações em andamento quando <see cref="ClickThrough"/> muda.</summary>
    protected virtual void OnClickThroughChanged() { }

    protected override bool ShowWithoutActivation => !CanActivate;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | (CanActivate ? 0 : WS_EX_NOACTIVATE);
            if (_clickThrough)
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_clickThrough)
            _ = SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
        Theme.DisableWindowChromeRounding(Handle);
        ApplyRegion();
    }

    private void ApplyClickThroughStyle()
    {
        int exStyle = GetWindowLongW(Handle, GWL_EXSTYLE);
        int nextStyle = _clickThrough
            ? exStyle | WS_EX_TRANSPARENT | WS_EX_LAYERED
            : exStyle & ~(WS_EX_TRANSPARENT | WS_EX_LAYERED);
        if (nextStyle != exStyle)
            _ = SetWindowLongW(Handle, GWL_EXSTYLE, nextStyle);
        if (_clickThrough)
            _ = SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
        _ = SetWindowPos(Handle, nint.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated) ApplyRegion();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (IsHandleCreated) ApplyRegion(); // encostar ou desencostar da borda muda os cantos
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated)
        {
            ApplyRegion();
            Invalidate();
        }
    }

    private DockEdges _regionEdges = (DockEdges)(-1);
    private Size _regionSize;
    private int _regionRadius = -1;
    private Region? _region;

    private (int TopLeft, int TopRight, int BottomRight, int BottomLeft) CornerRadii()
    {
        int max = Math.Min(Width, Height) / 2;
        return PillDock.Corners(Math.Clamp(RegionRadius, 0, Math.Max(0, max)), DockedEdges);
    }

    /// <summary>Constrói um caminho com cantos arredondados independentes dentro de <paramref name="bounds"/>.</summary>
    internal static GraphicsPath CreateRoundedPath(RectangleF bounds, float tl, float tr, float br, float bl)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0f || bounds.Height <= 0f) return path;

        float maxR = Math.Min(bounds.Width, bounds.Height) / 2f;
        tl = Math.Clamp(tl, 0f, maxR);
        tr = Math.Clamp(tr, 0f, maxR);
        br = Math.Clamp(br, 0f, maxR);
        bl = Math.Clamp(bl, 0f, maxR);

        float l = bounds.Left, t = bounds.Top, r = bounds.Right, b = bounds.Bottom;

        path.AddLine(l + tl, t, r - tr, t);
        if (tr > 0f) path.AddArc(r - 2f * tr, t, 2f * tr, 2f * tr, 270f, 90f);
        path.AddLine(r, t + tr, r, b - br);
        if (br > 0f) path.AddArc(r - 2f * br, b - 2f * br, 2f * br, 2f * br, 0f, 90f);
        path.AddLine(r - br, b, l + bl, b);
        if (bl > 0f) path.AddArc(l, b - 2f * bl, 2f * bl, 2f * bl, 90f, 90f);
        path.AddLine(l, b - bl, l, t + tl);
        if (tl > 0f) path.AddArc(l, t, 2f * tl, 2f * tl, 180f, 90f);
        path.CloseFigure();
        return path;
    }

    private void ApplyRegion()
    {
        var edges = DockedEdges;
        int radius = RegionRadius;
        if (edges == _regionEdges && Size == _regionSize && radius == _regionRadius) return; // arrastar muda a posição a todo instante; os cantos quase nunca
        (_regionEdges, _regionSize, _regionRadius) = (edges, Size, radius);
        var (tl, tr, br, bl) = CornerRadii();
        using var path = CreateRoundedPath(new RectangleF(0f, 0f, Width, Height), tl, tr, br, bl);
        var next = new Region(path);
        var prev = _region;
        _region = next;
        Region = next;
        prev?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (BorderColor is not { } border || Width <= 1 || Height <= 1) return;

        var (tl, tr, br, bl) = CornerRadii();
        const float inset = 0.5f;
        var bounds = new RectangleF(inset, inset, Width - 1f, Height - 1f);
        using var path = CreateRoundedPath(
            bounds,
            Math.Max(0f, tl - inset),
            Math.Max(0f, tr - inset),
            Math.Max(0f, br - inset),
            Math.Max(0f, bl - inset));
        var prevSmoothing = e.Graphics.SmoothingMode;
        var prevOffset = e.Graphics.PixelOffsetMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var pen = new Pen(border, 1f);
        e.Graphics.DrawPath(pen, path);
        e.Graphics.SmoothingMode = prevSmoothing;
        e.Graphics.PixelOffsetMode = prevOffset;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _region?.Dispose();
            _region = null;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (!CanActivate && m.Msg == WM_MOUSEACTIVATE) { m.Result = MA_NOACTIVATE; return; } // clicar não tira o foco do app da frente
        base.WndProc(ref m);
    }

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
