namespace ThermoBook;

/// <summary>Tom visual do diálogo de confirmação AMOLED.</summary>
internal enum ConfirmTone
{
    Warning,
    Question,
}

/// <summary>
/// Diálogo de confirmação escuro (AMOLED) que substitui <see cref="MessageBox"/>
/// mantendo o visual do ThermoBook, barra de título escura, quebra de texto em alto DPI
/// e foco padrão seguro no botão Cancelar para ações destrutivas.
/// </summary>
internal sealed class ConfirmDialog : Form
{
    internal const int MessageLogicalMaxWidth = 380;

    private readonly Font _baseFont;
    private Font _badgeFont;
    private readonly Label _badgeLabel;
    private readonly Label _messageLabel;
    private readonly Button _confirmButton;
    private readonly Button _cancelButton;
    private readonly Button _initialFocusButton;
    private readonly bool _defaultToCancel;
    private readonly bool _hasOwner;
    private int _currentDpi;
    private readonly Rectangle? _targetWorkingArea;

    internal Label BadgeLabel => _badgeLabel;
    internal Label MessageLabel => _messageLabel;
    internal Button ConfirmButton => _confirmButton;
    internal Button CancelDialogButton => _cancelButton;
    internal Button DefaultFocusButton => _initialFocusButton;
    internal Font BaseFont => _baseFont;
    internal Font BadgeFont => _badgeFont;
    internal bool DefaultToCancel => _defaultToCancel;

    public ConfirmDialog(
        string message,
        string title = "ThermoBook",
        string confirmText = "Confirmar",
        string cancelText = "Cancelar",
        ConfirmTone tone = ConfirmTone.Warning,
        bool defaultToCancel = true,
        bool hasOwner = false,
        Rectangle? targetWorkingArea = null)
    {
        _currentDpi = Math.Max(96, DeviceDpi);
        _defaultToCancel = defaultToCancel;
        _hasOwner = hasOwner;
        _targetWorkingArea = hasOwner ? null : targetWorkingArea;

        SuspendLayout();
        Text = title;
        AccessibleName = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = hasOwner
            ? FormStartPosition.CenterParent
            : targetWorkingArea.HasValue ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        _baseFont = Theme.UiFont(9.5f);
        _badgeFont = Theme.UiSemiboldFont(9.5f);
        Font = _baseFont;

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Theme.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _badgeLabel = new Label
        {
            Text = tone == ConfirmTone.Warning ? "Atenção" : "Confirmação",
            AutoSize = true,
            Font = _badgeFont,
            ForeColor = tone == ConfirmTone.Warning ? Theme.TempWarm : Theme.Accent,
            BackColor = Theme.Bg,
            Margin = new Padding(0, 0, 0, 8),
            AccessibleRole = AccessibleRole.StaticText,
        };

        _messageLabel = new Label
        {
            Text = message,
            AutoSize = true,
            MaximumSize = new Size(Theme.Scale(MessageLogicalMaxWidth, _currentDpi), 0),
            ForeColor = Theme.Fg,
            BackColor = Theme.Bg,
            Margin = new Padding(0, 0, 0, 16),
            AccessibleRole = AccessibleRole.StaticText,
        };

        _cancelButton = Theme.Button(cancelText, 100);
        _cancelButton.Height = 32;
        _cancelButton.DialogResult = DialogResult.Cancel;

        _confirmButton = Theme.Button(confirmText, 100);
        _confirmButton.Height = 32;
        _confirmButton.DialogResult = DialogResult.OK;

        if (defaultToCancel)
        {
            _cancelButton.TabIndex = 0;
            _confirmButton.TabIndex = 1;
            AcceptButton = _cancelButton;
            CancelButton = _cancelButton;
            _initialFocusButton = _cancelButton;
        }
        else
        {
            Theme.Highlight(_confirmButton, true);
            _confirmButton.TabIndex = 0;
            _cancelButton.TabIndex = 1;
            AcceptButton = _confirmButton;
            CancelButton = _cancelButton;
            _initialFocusButton = _confirmButton;
        }

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            BackColor = Theme.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        buttons.Controls.AddRange([_cancelButton, _confirmButton]);

        root.Controls.Add(_badgeLabel);
        root.Controls.Add(_messageLabel);
        root.Controls.Add(buttons);

        Controls.Add(root);

        HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(Handle);
        ResumeLayout(true);
    }

    public static bool Show(
        IWin32Window? owner,
        string message,
        string title = "ThermoBook",
        string confirmText = "Confirmar",
        string cancelText = "Cancelar",
        ConfirmTone tone = ConfirmTone.Warning,
        bool defaultToCancel = true,
        Rectangle? targetWorkingArea = null)
    {
        bool hasOwner = owner is not null;
        Rectangle? area = hasOwner ? null : (targetWorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea);
        using var dialog = new ConfirmDialog(
            message,
            title,
            confirmText,
            cancelText,
            tone,
            defaultToCancel,
            hasOwner: hasOwner,
            targetWorkingArea: area);
        return (hasOwner ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == DialogResult.OK;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterInTargetWorkingArea();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
            CenterInTargetWorkingArea();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        CenterInTargetWorkingArea();
        if (!_hasOwner)
            Activate();
        ActiveControl = _initialFocusButton;
        _initialFocusButton.Focus();
    }

    private void CenterInTargetWorkingArea()
    {
        if (StartPosition == FormStartPosition.Manual && _targetWorkingArea is { } area)
            Location = CustomBackgroundDialog.ComputeCenteredLocation(Size, area);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RescaleDpi(e.DeviceDpiOld, e.DeviceDpiNew);
    }

    /// <summary>Reescala a fonte do selo e a largura máxima da mensagem ao trocar de DPI sem vazar fontes.</summary>
    internal void RescaleDpi(int oldDpi, int newDpi)
    {
        float factor = Theme.DpiFontSet.ScaleFactor(oldDpi, newDpi);
        if (factor == 1f) return;

        _currentDpi = Math.Max(96, newDpi);
        var nextBadgeFont = Theme.DpiFontSet.RescaleFont(_badgeFont, factor);
        var oldBadgeFont = _badgeFont;
        _badgeFont = nextBadgeFont;
        _badgeLabel.Font = nextBadgeFont;
        oldBadgeFont.Dispose();

        _messageLabel.MaximumSize = new Size(Theme.Scale(MessageLogicalMaxWidth, _currentDpi), 0);
        PerformLayout();
        CenterInTargetWorkingArea();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _badgeFont.Dispose();
        _baseFont.Dispose();
    }
}
