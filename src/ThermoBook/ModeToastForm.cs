using System.Drawing.Drawing2D;

namespace ThermoBook;

/// <summary>
/// Aviso flutuante temporário (OSD) exibido ao trocar o modo de energia por atalho ou modo automático.
/// Nunca rouba o foco e deixa cliques passarem direto para a janela de baixo.
/// </summary>
internal sealed class ModeToastForm : FloatingForm
{
    internal const int DefaultDurationMs = 2000;
    internal const int WsExToolWindow = 0x80;
    internal const int WsExNoActivate = 0x08000000;
    internal const int WsExTransparent = 0x20;
    internal const int WsExLayered = 0x00080000;
    private const int WmNcHitTest = 0x84;
    private const nint HtTransparent = -1;
    private const string AutoSubtitle = "Automático";
    private const int MaxWidthLogical = 360;
    private const int MinWidthLogical = 160;
    private const int MarginLogical = 16;

    private const TextFormatFlags MeasureFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private const TextFormatFlags TitleCenteredFlags =
        MeasureFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
    private const TextFormatFlags SubtitleFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    private const TextFormatFlags SubtitleDrawFlags =
        SubtitleFlags | TextFormatFlags.HorizontalCenter;

    private readonly System.Windows.Forms.Timer _hideTimer = new();
    private float _scale = 1f;
    private Font? _titleFont;
    private Font? _subtitleFont;
    private string _modeName = "";
    private bool _isAuto;
    private string? _detail;
    private Color? _accentColor;
    private Rectangle _lastWorkArea;

    public ModeToastForm() : this(DefaultDurationMs) { }

    internal ModeToastForm(int durationMs)
    {
        Text = "Modo de energia";
        AccessibleName = "Modo de energia";
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        // AllowTransparency ativa WS_EX_LAYERED mantendo a opacidade padrão (1.0 / alpha 255).
        // Não atribuir Opacity = 1.0 aqui: no WinForms isso zera o estado interno layered quando TransparencyKey está vazio.
        AllowTransparency = true;
        _hideTimer.Interval = Math.Max(1, durationMs);
        _hideTimer.Tick += OnHideTimerTick;
    }

    protected override bool CanActivate => false;
    protected override int RegionRadius => (int)Math.Round(14 * _scale);
    protected override Color? BorderColor => Theme.Border;

    internal string ModeName => _modeName;
    internal string? Subtitle => CurrentSubtitle();
    internal bool IsAuto => _isAuto;
    internal string? Detail => _detail;
    internal Color? AccentColor => _accentColor;
    internal int DismissIntervalMs => _hideTimer.Interval;
    internal bool IsDismissTimerRunning => _hideTimer.Enabled;
    internal int TimerRestartCount { get; private set; }
    internal CreateParams WindowCreateParams => CreateParams;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExTransparent;
            return cp;
        }
    }

    /// <summary>Exibe ou atualiza o aviso com o modo ativo no monitor atual e reinicia o temporizador de 2 s.</summary>
    public void ShowMode(string modeName, bool isAuto = false, string? detail = null, Color? accentColor = null) =>
        ShowMode(modeName, isAuto, detail, accentColor, workArea: null);

    internal void ShowMode(string modeName, bool isAuto, string? detail, Color? accentColor, Rectangle? workArea)
    {
        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(modeName)) return;

        string trimmed = modeName.Trim();
        string? trimmedDetail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        string label = isAuto ? $"Modo {trimmed}, automático" : $"Modo {trimmed}";
        if (!string.IsNullOrEmpty(trimmedDetail))
            label = $"{label}. {trimmedDetail}";
        ShowCore(trimmed, isAuto, trimmedDetail, accentColor, label, workArea);
    }

    /// <summary>Exibe ou atualiza um aviso temporário com título e subtítulo opcional (ex.: modo tampa fechada).</summary>
    public void ShowMessage(string title, string? subtitle = null) =>
        ShowMessage(title, subtitle, workArea: null);

    internal void ShowMessage(string title, string? subtitle, Rectangle? workArea)
    {
        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(title)) return;

        string trimmedTitle = title.Trim();
        string? trimmedSubtitle = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle.Trim();
        string label = trimmedSubtitle is not null ? $"{trimmedTitle}, {trimmedSubtitle}" : trimmedTitle;
        ShowCore(trimmedTitle, isAuto: false, detail: trimmedSubtitle, accentColor: null, label, workArea);
    }

    private void ShowCore(string title, bool isAuto, string? detail, Color? accentColor, string accessibleLabel, Rectangle? workArea)
    {
        _modeName = title;
        _isAuto = isAuto;
        _detail = detail;
        _accentColor = accentColor;
        Text = accessibleLabel;
        AccessibleName = accessibleLabel;

        var area = workArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        _lastWorkArea = area;
        UpdateLayout(DeviceDpi / 96f, area);
        Location = FlyoutPlacement.PlaceCentered(Size, area);

        if (!Visible)
            Show();

        float shownScale = DeviceDpi / 96f;
        if (shownScale != _scale)
            UpdateLayout(shownScale, area);
        Location = FlyoutPlacement.PlaceCentered(Size, area);

        Invalidate();
        _hideTimer.Stop();
        _hideTimer.Start();
        TimerRestartCount++;
    }

    /// <summary>Esconde o aviso imediatamente e interrompe o temporizador.</summary>
    public void HideToast()
    {
        if (IsDisposed || Disposing) return;
        _hideTimer.Stop();
        if (Visible) Hide();
    }

    internal void TriggerDismissTick() => OnHideTimerTick(this, EventArgs.Empty);

    private void OnHideTimerTick(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        _hideTimer.Stop();
        if (Visible) Hide();
    }

    private string? CurrentSubtitle() => _isAuto
        ? (string.IsNullOrEmpty(_detail) ? AutoSubtitle : $"{AutoSubtitle} · {_detail}")
        : _detail;

    private void EnsureFonts(float scale)
    {
        if (_titleFont is not null && _subtitleFont is not null && _scale == scale) return;

        var nextTitle = Theme.UiFont(18f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        var nextSubtitle = Theme.UiFont(12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        var prevTitle = _titleFont;
        var prevSubtitle = _subtitleFont;

        _scale = scale;
        _titleFont = nextTitle;
        _subtitleFont = nextSubtitle;
        Font = nextTitle;

        prevTitle?.Dispose();
        prevSubtitle?.Dispose();
    }

    private void UpdateLayout(float scale, Rectangle workArea)
    {
        EnsureFonts(scale);

        int padX = (int)Math.Round(24 * _scale);
        int padY = (int)Math.Round(14 * _scale);
        int gap = (int)Math.Round(4 * _scale);
        int sideMargin = (int)Math.Round(MarginLogical * _scale);
        int dotSize = (int)Math.Round(10 * _scale);
        int dotGap = (int)Math.Round(8 * _scale);
        bool hasDot = _accentColor.HasValue;
        int dotPrefix = hasDot ? dotSize + dotGap : 0;

        int maxWidth = workArea.Width > 0
            ? Math.Max(120, Math.Min((int)Math.Round(MaxWidthLogical * _scale), workArea.Width - 2 * sideMargin))
            : (int)Math.Round(MaxWidthLogical * _scale);
        int minWidth = Math.Min(maxWidth, (int)Math.Round(MinWidthLogical * _scale));
        int maxContentWidth = Math.Max(60, maxWidth - 2 * padX);
        int maxTitleWidth = Math.Max(40, maxContentWidth - dotPrefix);

        var titleSize = TextRenderer.MeasureText(_modeName, _titleFont!, new Size(maxTitleWidth, int.MaxValue), MeasureFlags);
        int contentWidth = dotPrefix + Math.Min(titleSize.Width, maxTitleWidth);
        int contentHeight = Math.Max(titleSize.Height, hasDot ? dotSize : 0);

        string? subtitle = CurrentSubtitle();
        if (!string.IsNullOrEmpty(subtitle))
        {
            var subSize = TextRenderer.MeasureText(subtitle, _subtitleFont!, new Size(maxContentWidth, int.MaxValue), SubtitleFlags);
            contentWidth = Math.Max(contentWidth, Math.Min(subSize.Width, maxContentWidth));
            contentHeight += gap + subSize.Height;
        }

        ClientSize = new Size(
            Math.Clamp(contentWidth + 2 * padX, minWidth, maxWidth),
            contentHeight + 2 * padY);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed || Disposing) return;
        var area = Visible
            ? Screen.FromPoint(Cursor.Position).WorkingArea
            : (_lastWorkArea.Width > 0 && _lastWorkArea.Height > 0 ? _lastWorkArea : Screen.FromPoint(Cursor.Position).WorkingArea);
        _lastWorkArea = area;
        UpdateLayout(e.DeviceDpiNew / 96f, area);
        if (Visible)
            Location = FlyoutPlacement.PlaceCentered(Size, area);
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _hideTimer.Stop();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (string.IsNullOrEmpty(_modeName)) return;

        EnsureFonts(_scale);

        int padX = (int)Math.Round(24 * _scale);
        int padY = (int)Math.Round(14 * _scale);
        int gap = (int)Math.Round(4 * _scale);
        int innerWidth = Math.Max(0, ClientSize.Width - 2 * padX);
        int dotSize = (int)Math.Round(10 * _scale);
        int dotGap = (int)Math.Round(8 * _scale);
        bool hasDot = _accentColor.HasValue;
        int dotPrefix = hasDot ? dotSize + dotGap : 0;

        int titleHeight = _titleFont!.Height;
        int titleRowHeight = Math.Max(titleHeight, hasDot ? dotSize : 0);
        string? subtitle = CurrentSubtitle();

        int top;
        if (!string.IsNullOrEmpty(subtitle))
        {
            var subSize = TextRenderer.MeasureText(subtitle, _subtitleFont!, new Size(Math.Max(1, innerWidth), int.MaxValue), SubtitleFlags);
            int totalHeight = titleRowHeight + gap + subSize.Height;
            top = Math.Max(padY, (ClientSize.Height - totalHeight) / 2);

            DrawTitleRow(e.Graphics, padX, top, innerWidth, titleRowHeight, titleHeight, dotSize, dotPrefix);

            int subTop = top + titleRowHeight + gap;
            var subRect = new Rectangle(padX, subTop, innerWidth, Math.Max(0, ClientSize.Height - subTop - padY));
            TextRenderer.DrawText(e.Graphics, subtitle, _subtitleFont, subRect, Theme.Muted, SubtitleDrawFlags);
        }
        else
        {
            top = Math.Max(padY, (ClientSize.Height - titleRowHeight) / 2);
            DrawTitleRow(e.Graphics, padX, top, innerWidth, titleRowHeight, titleHeight, dotSize, dotPrefix);
        }
    }

    private void DrawTitleRow(Graphics g, int padX, int top, int innerWidth, int titleRowHeight, int titleHeight, int dotSize, int dotPrefix)
    {
        int maxTitleWidth = Math.Max(0, innerWidth - dotPrefix);
        var measuredTitle = TextRenderer.MeasureText(_modeName, _titleFont!, new Size(Math.Max(1, maxTitleWidth), int.MaxValue), MeasureFlags);
        bool needsEllipsis = measuredTitle.Width > maxTitleWidth;

        if (_accentColor is { } dotColor)
        {
            int titleWidth = needsEllipsis ? maxTitleWidth : measuredTitle.Width;
            int groupWidth = dotPrefix + titleWidth;
            int groupX = padX + Math.Max(0, (innerWidth - groupWidth) / 2);
            int dotY = top + (titleRowHeight - dotSize) / 2;

            var prevSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var dotBrush = new SolidBrush(dotColor))
                g.FillEllipse(dotBrush, groupX, dotY, dotSize, dotSize);
            g.SmoothingMode = prevSmoothing;

            var titleRect = new Rectangle(groupX + dotPrefix, top + (titleRowHeight - titleHeight) / 2, titleWidth, titleHeight);
            var titleFlags = MeasureFlags | TextFormatFlags.VerticalCenter | (needsEllipsis ? TextFormatFlags.EndEllipsis : TextFormatFlags.Default);
            TextRenderer.DrawText(g, _modeName, _titleFont, titleRect, Theme.Fg, titleFlags);
        }
        else
        {
            var titleRect = new Rectangle(padX, top, innerWidth, titleRowHeight);
            var titleFlags = TitleCenteredFlags | (needsEllipsis ? TextFormatFlags.EndEllipsis : TextFormatFlags.Default);
            TextRenderer.DrawText(g, _modeName, _titleFont, titleRect, Theme.Fg, titleFlags);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            m.Result = HtTransparent;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hideTimer.Tick -= OnHideTimerTick;
            _hideTimer.Stop();
            _hideTimer.Dispose();
            _titleFont?.Dispose();
            _titleFont = null;
            _subtitleFont?.Dispose();
            _subtitleFont = null;
        }
        base.Dispose(disposing);
    }
}
