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

    private const TextFormatFlags MeasureFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private const TextFormatFlags DrawFlags =
        MeasureFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

    private readonly System.Windows.Forms.Timer _hideTimer = new();
    private float _scale = 1f;
    private Font? _titleFont;
    private Font? _subtitleFont;
    private string _modeName = "";
    private string? _subtitle;
    private bool _isAuto;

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
    internal string? Subtitle => _subtitle;
    internal bool IsAuto => _isAuto;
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
    public void ShowMode(string modeName, bool isAuto = false)
    {
        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(modeName)) return;

        string trimmed = modeName.Trim();
        string label = isAuto ? $"Modo {trimmed}, automático" : $"Modo {trimmed}";
        ShowCore(trimmed, isAuto ? AutoSubtitle : null, isAuto, label);
    }

    /// <summary>Exibe ou atualiza um aviso temporário com título e subtítulo opcional (ex.: modo tampa fechada).</summary>
    public void ShowMessage(string title, string? subtitle = null)
    {
        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(title)) return;

        string trimmedTitle = title.Trim();
        string? trimmedSubtitle = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle.Trim();
        string label = trimmedSubtitle is not null ? $"{trimmedTitle}, {trimmedSubtitle}" : trimmedTitle;
        ShowCore(trimmedTitle, trimmedSubtitle, isAuto: trimmedSubtitle is not null, label);
    }

    private void ShowCore(string title, string? subtitle, bool isAuto, string accessibleLabel)
    {
        _modeName = title;
        _subtitle = subtitle;
        _isAuto = isAuto;
        Text = accessibleLabel;
        AccessibleName = accessibleLabel;

        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        UpdateLayout(DeviceDpi / 96f);
        Location = FlyoutPlacement.PlaceCentered(Size, area);

        if (!Visible)
        {
            Show();
            float shownScale = DeviceDpi / 96f;
            if (shownScale != _scale)
                UpdateLayout(shownScale);
            Location = FlyoutPlacement.PlaceCentered(Size, area);
        }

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

    private void UpdateLayout(float scale)
    {
        EnsureFonts(scale);

        int padX = (int)Math.Round(24 * _scale);
        int padY = (int)Math.Round(14 * _scale);
        int minWidth = (int)Math.Round(160 * _scale);
        int gap = (int)Math.Round(4 * _scale);

        var titleSize = TextRenderer.MeasureText(_modeName, _titleFont!, Size.Empty, MeasureFlags);
        int contentWidth = titleSize.Width;
        int contentHeight = titleSize.Height;

        if (!string.IsNullOrEmpty(_subtitle))
        {
            var subSize = TextRenderer.MeasureText(_subtitle, _subtitleFont!, Size.Empty, MeasureFlags);
            contentWidth = Math.Max(contentWidth, subSize.Width);
            contentHeight += gap + subSize.Height;
        }

        ClientSize = new Size(
            Math.Max(minWidth, contentWidth + 2 * padX),
            contentHeight + 2 * padY);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed || Disposing) return;
        UpdateLayout(e.DeviceDpiNew / 96f);
        if (Visible)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = FlyoutPlacement.PlaceCentered(Size, area);
        }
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
        int titleHeight = _titleFont!.Height;

        if (!string.IsNullOrEmpty(_subtitle))
        {
            int subHeight = _subtitleFont!.Height;
            int totalHeight = titleHeight + gap + subHeight;
            int top = Math.Max(padY, (ClientSize.Height - totalHeight) / 2);

            var titleRect = new Rectangle(padX, top, innerWidth, titleHeight);
            var subRect = new Rectangle(padX, top + titleHeight + gap, innerWidth, subHeight);
            TextRenderer.DrawText(e.Graphics, _modeName, _titleFont, titleRect, Theme.Fg, DrawFlags);
            TextRenderer.DrawText(e.Graphics, _subtitle, _subtitleFont, subRect, Theme.Muted, DrawFlags);
        }
        else
        {
            var titleRect = new Rectangle(padX, padY, innerWidth, Math.Max(titleHeight, ClientSize.Height - 2 * padY));
            TextRenderer.DrawText(e.Graphics, _modeName, _titleFont, titleRect, Theme.Fg, DrawFlags);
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
