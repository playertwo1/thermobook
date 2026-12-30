using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Base das janelas flutuantes (pílula, detalhes e painel rápido): sem borda, sempre no topo, fora da barra de tarefas e do Alt+Tab.
/// A forma vem de <see cref="PillShape"/>. Janelas só desenhadas (<see cref="UsesAlphaSurface"/>) usam transparência por pixel
/// (<c>UpdateLayeredWindow</c>), com curvas lisas; o painel rápido, que tem controles, recorta por <see cref="Region"/>
/// e deixa as curvas para um <see cref="ShapeBackdrop"/> atrás dele.
/// O arredondamento do DWM no Windows 11 fica desligado: ele arredonda os 4 cantos e desenha um contorno claro.
/// </summary>
internal abstract partial class FloatingForm : Form
{
    private const int MorphFrameMs = 15;
    private const uint ULW_ALPHA = 0x2;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
    private const int GWL_EXSTYLE = -20;
    private const uint LWA_ALPHA = 0x2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    private const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
    private bool _clickThrough;
    private int _opacityPercent = SettingsStore.MaxPillOpacityPercent;

    protected FloatingForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        if (CanActivate) TopMost = true; // nas outras vem de CreateParams: TopMost ativaria a janela ao criá-la, roubando o foco
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        DoubleBuffered = true;
    }

    /// <summary>true: a janela é só desenho e usa transparência por pixel; não pode ter controles filhos.</summary>
    protected virtual bool UsesAlphaSurface => false;

    /// <summary>Raio dos cantos de dentro da tela, em pixels.</summary>
    protected virtual float ShapeRadius => Math.Min(Width, Height) / 2f;

    /// <summary>Raio das curvas que ligam a forma à borda da tela, em pixels.</summary>
    protected virtual float ShapeEar => PillShape.EarLogical * DeviceDpi / 96f;

    /// <summary>Borda da tela em que a forma está presa (uma só), ou nenhuma.</summary>
    protected virtual DockEdges AttachedEdge => DockEdges.None;

    /// <summary>Corpo da forma em repouso, em coordenadas da janela (sem as orelhas).</summary>
    protected virtual RectangleF BodyBounds => new(0, 0, Width, Height);

    /// <summary>Cor da borda arredondada de 1 px pintada dentro da <see cref="Region"/>; null não pinta borda (ex.: pílula).</summary>
    protected virtual Color? BorderColor => null;

    /// <summary>false (padrão): nunca recebe foco. true: janela interativa por teclado, como o painel rápido.</summary>
    protected virtual bool CanActivate => false;

    /// <summary>Quando true, cliques e movimentos do mouse atravessam a janela (<c>WS_EX_TRANSPARENT</c> com <c>WS_EX_LAYERED</c>).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough == value) return;
            _clickThrough = value;
            OnClickThroughChanged();
            if (IsHandleCreated) ApplyLayeredAndClickThroughStyle();
        }
    }

    /// <summary>Opacidade da janela em porcentagem (40% a 100%, padrão 100%). Desacoplada de <see cref="ClickThrough"/>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            int clamped = SettingsStore.ClampPillOpacity(value);
            if (_opacityPercent == clamped) return;
            _opacityPercent = clamped;
            if (IsHandleCreated) ApplyLayeredAndClickThroughStyle();
        }
    }

    /// <summary>Converte o percentual de opacidade (40..100) no byte alfa (0..255) usado por <c>SetLayeredWindowAttributes</c>.</summary>
    internal static byte OpacityPercentToAlpha(int percent) =>
        (byte)Math.Round(SettingsStore.ClampPillOpacity(percent) * 255.0 / 100.0);

    private bool NeedsLayered => UsesAlphaSurface || _clickThrough || _opacityPercent < SettingsStore.MaxPillOpacityPercent;

    /// <summary>Gancho para subclasses cancelarem interações em andamento quando <see cref="ClickThrough"/> muda.</summary>
    protected virtual void OnClickThroughChanged() { }

    protected override bool ShowWithoutActivation => !CanActivate;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | (CanActivate ? 0 : WS_EX_NOACTIVATE | WS_EX_TOPMOST);
            if (_clickThrough)
                cp.ExStyle |= WS_EX_TRANSPARENT;
            if (NeedsLayered)
                cp.ExStyle |= WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (NeedsLayered && !UsesAlphaSurface)
            _ = SetLayeredWindowAttributes(Handle, 0, OpacityPercentToAlpha(_opacityPercent), LWA_ALPHA);
        Theme.DisableWindowChromeRounding(Handle);
        RefreshShape();
    }

    private void ApplyLayeredAndClickThroughStyle()
    {
        bool needsLayered = NeedsLayered;
        int exStyle = GetWindowLongW(Handle, GWL_EXSTYLE);
        int nextStyle = exStyle;
        nextStyle = _clickThrough ? nextStyle | WS_EX_TRANSPARENT : nextStyle & ~WS_EX_TRANSPARENT;
        nextStyle = needsLayered ? nextStyle | WS_EX_LAYERED : nextStyle & ~WS_EX_LAYERED;
        if (nextStyle != exStyle)
            _ = SetWindowLongW(Handle, GWL_EXSTYLE, nextStyle);
        if (needsLayered && !UsesAlphaSurface)
            _ = SetLayeredWindowAttributes(Handle, 0, OpacityPercentToAlpha(_opacityPercent), LWA_ALPHA);
        _ = SetWindowPos(Handle, nint.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        if (UsesAlphaSurface) RenderSurface();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated) RefreshShape();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (IsHandleCreated && AttachedEdge != _shapeKey.Edge) RefreshShape(); // encostar ou desencostar da borda muda os cantos
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated)
        {
            RefreshShape();
            Invalidate();
        }
    }

    private (DockEdges Edge, RectangleF Body, float Radius, float Ear) _shapeKey = ((DockEdges)(-1), default, -1, -1);
    private Region? _region;

    private System.Windows.Forms.Timer? _morphTimer;
    private RectangleF _morphFrom;
    private RectangleF? _morphTo, _held;
    private long _morphStart;
    private int _morphMs;
    private Action? _morphDone;

    protected bool IsMorphing => _morphTimer is { Enabled: true };

    /// <summary>Andamento bruto da animação da forma, de 0 a 1 (1 em repouso).</summary>
    protected double MorphTime => IsMorphing
        ? Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(_morphStart).TotalMilliseconds / _morphMs)
        : 1;

    /// <summary>Corpo desenhado agora: em repouso, segurado antes de abrir ou no meio da animação.</summary>
    protected RectangleF CurrentBody => _held is { } held ? held
        : IsMorphing ? PillShape.Lerp(_morphFrom, _morphTo ?? BodyBounds, Motion.Ease(MorphTime))
        : BodyBounds;

    /// <summary>Corpo desenhado agora, em coordenadas de tela.</summary>
    internal Rectangle ScreenBody
    {
        get
        {
            var body = Rectangle.Round(CurrentBody);
            body.Offset(Location);
            return body;
        }
    }

    /// <summary>Congela a forma em <paramref name="screenBody"/> até <see cref="StartMorph"/>, para a janela não piscar inteira ao abrir.</summary>
    protected void HoldBody(Rectangle screenBody)
    {
        _held = ToClient(screenBody);
        if (IsHandleCreated) RefreshShape();
    }

    /// <summary>Anima a forma de <paramref name="fromScreen"/> até <paramref name="toScreen"/> (null = repouso). Sem animação, vai direto ao fim.</summary>
    protected void StartMorph(Rectangle fromScreen, Rectangle? toScreen, int ms, Action? done = null)
    {
        StopMorph();
        if (!Motion.Enabled || !IsHandleCreated || ms <= 0)
        {
            RefreshShape();
            done?.Invoke();
            return;
        }
        _morphFrom = ToClient(fromScreen);
        _morphTo = toScreen is { } to ? ToClient(to) : null;
        _morphMs = ms;
        _morphDone = done;
        _morphStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_morphTimer is null)
        {
            _morphTimer = new System.Windows.Forms.Timer { Interval = MorphFrameMs };
            _morphTimer.Tick += OnMorphTick;
        }
        _morphTimer.Start();
        RefreshShape();
    }

    /// <summary>Interrompe a animação sem chamar o término; a forma volta ao repouso.</summary>
    protected void StopMorph()
    {
        _morphTimer?.Stop();
        _morphDone = null;
        _held = null;
    }

    private void OnMorphTick(object? sender, EventArgs e)
    {
        if (MorphTime < 1) { RefreshShape(); return; }
        var done = _morphDone;
        StopMorph();
        done?.Invoke();
        if (IsDisposed || IsMorphing) return;
        RefreshShape();
        Invalidate(true);
    }

    private RectangleF ToClient(Rectangle screen) => new(screen.X - Left, screen.Y - Top, screen.Width, screen.Height);

    /// <summary>Reaplica a forma atual: redesenha a superfície ou refaz o recorte.</summary>
    protected virtual void RefreshShape()
    {
        if (UsesAlphaSurface) RenderSurface();
        else ApplyRegion();
    }

    /// <summary>Recorte da janela sem transparência por pixel; por padrão, a própria forma.</summary>
    protected virtual GraphicsPath CreateRegionPath() => CreateShapePath();

    private GraphicsPath CreateShapePath() => PillShape.Create(CurrentBody, AttachedEdge, ShapeRadius, ShapeEar);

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
        var key = (AttachedEdge, CurrentBody, ShapeRadius, ShapeEar);
        if (key == _shapeKey) return;
        _shapeKey = key;
        using var path = CreateRegionPath();
        var next = new Region(path);
        var prev = _region;
        _region = next;
        Region = next;
        prev?.Dispose();
    }

    /// <summary>Pinta o conteúdo por cima do corpo preto, já recortado na forma. Só para <see cref="UsesAlphaSurface"/>.</summary>
    protected virtual void PaintContent(Graphics g) { }

    /// <summary>true deixa a superfície toda transparente (a pílula, enquanto os detalhes ou o painel estão por cima).</summary>
    protected virtual bool SurfaceHidden => false;

    /// <summary>Esmaece o que já foi pintado: sobre preto puro, um véu preto equivale a transparência.</summary>
    protected void FadeContent(Graphics g, float visible)
    {
        if (visible >= 1) return;
        using var veil = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1 - Math.Clamp(visible, 0, 1))), Color.Black));
        using var path = CreateShapePath();
        if (path.PointCount > 0) g.FillPath(veil, path);
    }

    private void PaintSurface(Graphics g)
    {
        if (SurfaceHidden) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; // ClearType não funciona sobre transparência
        using var path = CreateShapePath();
        if (path.PointCount == 0) return;
        g.FillPath(Brushes.Black, path);
        g.SetClip(CurrentBody, CombineMode.Replace); // recorte reto; a curva dos cantos fica por conta do espaço em volta do conteúdo
        PaintContent(g);
        g.ResetClip();
        PaintBorder(g);
    }

    private void PaintBorder(Graphics g)
    {
        if (BorderColor is not { } border || Width <= 1 || Height <= 1) return;
        var body = RectangleF.Inflate(CurrentBody, -0.5f, -0.5f);
        using var path = PillShape.Create(body, AttachedEdge, Math.Max(0, ShapeRadius - 0.5f), ShapeEar);
        if (path.PointCount == 0) return;
        using var pen = new Pen(border, 1f);
        g.DrawPath(pen, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (UsesAlphaSurface) { PaintSurface(e.Graphics); return; } // só em DrawToBitmap: a janela em si vem de RenderSurface
        if (IsMorphing) return;
        var prevSmoothing = e.Graphics.SmoothingMode;
        var prevOffset = e.Graphics.PixelOffsetMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        PaintBorder(e.Graphics);
        e.Graphics.SmoothingMode = prevSmoothing;
        e.Graphics.PixelOffsetMode = prevOffset;
    }

    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        if (UsesAlphaSurface) RenderSurface(); // janela com UpdateLayeredWindow não recebe WM_PAINT
    }

    private nint _surfaceDc, _surfaceBitmap, _surfaceBits, _surfacePrevious;
    private Size _surfaceSize;

    /// <summary>Desenha a forma e o conteúdo num bitmap com alfa e entrega ao Windows de uma vez.</summary>
    private void RenderSurface()
    {
        if (!IsHandleCreated || IsDisposed || Width <= 0 || Height <= 0) return;
        _shapeKey.Edge = AttachedEdge;
        if (!EnsureSurface(Size)) return;
        using (var bmp = new Bitmap(Width, Height, Width * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, _surfaceBits))
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            PaintSurface(g);
        }
        var size = new NativeSize(Width, Height);
        var source = new NativePoint(0, 0);
        var blend = new BlendFunction { SourceConstantAlpha = OpacityPercentToAlpha(_opacityPercent), AlphaFormat = 1 };
        _ = UpdateLayeredWindow(Handle, 0, 0, in size, _surfaceDc, in source, 0, in blend, ULW_ALPHA);
    }

    private bool EnsureSurface(Size size)
    {
        if (_surfaceDc != 0 && _surfaceSize == size) return true;
        ReleaseSurface();
        var info = new BitmapInfoHeader { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 };
        _surfaceDc = CreateCompatibleDC(0);
        if (_surfaceDc == 0) return false;
        _surfaceBitmap = CreateDIBSection(_surfaceDc, in info, 0, out _surfaceBits, 0, 0);
        if (_surfaceBitmap == 0) { ReleaseSurface(); return false; }
        _surfacePrevious = SelectObject(_surfaceDc, _surfaceBitmap);
        _surfaceSize = size;
        return true;
    }

    private void ReleaseSurface()
    {
        if (_surfacePrevious != 0) _ = SelectObject(_surfaceDc, _surfacePrevious);
        if (_surfaceBitmap != 0) _ = DeleteObject(_surfaceBitmap);
        if (_surfaceDc != 0) _ = DeleteDC(_surfaceDc);
        (_surfaceDc, _surfaceBitmap, _surfaceBits, _surfacePrevious, _surfaceSize) = (0, 0, 0, 0, Size.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopMorph();
            _morphTimer?.Dispose();
            _morphTimer = null;
        }
        base.Dispose(disposing);
        ReleaseSurface();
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

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    /// <summary>Põe esta janela logo atrás de <paramref name="front"/>, no mesmo lugar, sem ativar.</summary>
    protected void PlaceBehind(nint front, Rectangle bounds)
    {
        _ = SetWindowPos(Handle, front, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE);
        if (Bounds != bounds) Bounds = bounds; // ao mudar de monitor, o aviso de DPI pode ter redimensionado a janela
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hWnd, nint hdcDst, nint pptDst, in NativeSize psize, nint hdcSrc,
        in NativePoint pptSrc, uint crKey, in BlendFunction pblend, uint dwFlags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint hdc, in BitmapInfoHeader pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint hdc, nint h);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint ho);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint hdc);
}
