using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Painel rápido (DESIGN.md): 6 modos, segundo plano, desligar tela e atalho para o painel completo.
/// Ao contrário da pílula e do flyout, pode receber foco (Tab, setas, Enter, Esc) e fecha ao perder a ativação.
/// </summary>
internal sealed class QuickPanel : FloatingForm
{
    private static readonly Color Bg = Theme.Bg, Raised = Theme.Raised, Accent = Theme.Accent,
        Fg = Theme.Fg, Muted = Theme.Muted, HoverBg = Theme.Border;

    private readonly Dictionary<PowerMode, Button> _modeButtons = [];
    private readonly Button _background;
    private readonly Label _modeCaption;
    private readonly ToolTip _tip = new();
    private readonly Font _baseFont, _smallFont, _captionFont;

    protected override bool CanActivate => true;
    protected override int RegionRadius => (int)Math.Round(14 * DeviceDpi / 96f);
    protected override Color? BorderColor => Theme.Border;

    public QuickPanel(Action<PowerMode> applyMode, Action toggleBackground, Action turnOffDisplay, Action openFull, Action openTools)
    {
        SuspendLayout();
        // Tamanhos em pixels de 96 DPI; o WinForms escala para o DPI do monitor (PerMonitorV2 no csproj).
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10); // mantém o TableLayoutPanel longe da borda de 1 px e dos cantos de 14 px
        MinimumSize = new Size(280, 0);

        _baseFont = CreatePointFont(9.75f);
        _smallFont = new Font(_baseFont.FontFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);
        _captionFont = new Font(_baseFont.FontFamily, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
        Font = _baseFont;
        BackColor = Bg;
        ForeColor = Fg;
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            BackColor = Bg,
            ColumnCount = 3,
            RowCount = 6,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        for (int c = 0; c < 3; c++) layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3333f));
        for (int r = 0; r < 6; r++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        int tabIndex = 0;
        _modeCaption = Caption("Modo de energia", new Padding(2, 0, 2, 4));
        layout.Controls.Add(_modeCaption, 0, 0);
        layout.SetColumnSpan(_modeCaption, 3);

        for (int i = 0; i < PowerService.Modes.Length; i++)
        {
            var m = PowerService.Modes[i];
            var b = MakeButton(m.Name, new Size(84, 36), new Padding(2), tabIndex++);
            b.Click += (_, _) => applyMode(m);
            _tip.SetToolTip(b, m.Description);
            _modeButtons[m] = b;
            layout.Controls.Add(b, i % 3, 1 + i / 3);
        }

        var actionsCaption = Caption("Ações", new Padding(2, 8, 2, 4));
        layout.Controls.Add(actionsCaption, 0, 3);
        layout.SetColumnSpan(actionsCaption, 3);

        var actionMinSize = new Size(84, 52);
        var actionMargin = new Padding(2);
        _background = MakeButton("Segundo plano", actionMinSize, actionMargin, tabIndex++, _smallFont);
        _background.Click += (_, _) => toggleBackground();
        _tip.SetToolTip(_background, "Tampa fechada e inatividade não suspendem o PC.");

        var screen = MakeButton("Desligar tela", actionMinSize, actionMargin, tabIndex++, _smallFont);
        screen.Click += (_, _) => { Hide(); turnOffDisplay(); };

        var tools = MakeButton("Ferramentas", actionMinSize, actionMargin, tabIndex++, _smallFont);
        _tip.SetToolTip(tools, "Limpeza e otimização (abre o painel completo na aba Ferramentas)");
        tools.Click += (_, _) => { Hide(); openTools(); };

        layout.Controls.Add(_background, 0, 4);
        layout.Controls.Add(screen, 1, 4);
        layout.Controls.Add(tools, 2, 4);

        var full = MakeButton("Abrir painel completo", new Size(0, 36), new Padding(2, 6, 2, 0), tabIndex++);
        full.Click += (_, _) => { Hide(); openFull(); };
        layout.Controls.Add(full, 0, 5);
        layout.SetColumnSpan(full, 3);

        Controls.Add(layout);
        ResumeLayout(true);
    }

    private static Font CreatePointFont(float sizePt)
    {
        var f = new Font("Segoe UI Variable", sizePt, FontStyle.Regular, GraphicsUnit.Point);
        if (f.Name == "Segoe UI Variable") return f;
        f.Dispose();
        return new Font("Segoe UI", sizePt, FontStyle.Regular, GraphicsUnit.Point);
    }

    private Label Caption(string text, Padding margin) =>
        new() { Text = text, AutoSize = true, ForeColor = Muted, Font = _captionFont, BackColor = Bg, Margin = margin };

    private static Button MakeButton(string text, Size minSize, Padding margin, int tabIndex, Font? font = null)
    {
        var b = new Button
        {
            Text = text,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = minSize,
            Margin = margin,
            Padding = new Padding(4),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Fg,
            UseVisualStyleBackColor = false,
            TabStop = true,
            TabIndex = tabIndex,
        };
        if (font is not null) b.Font = font;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = HoverBg;
        // Anel de foco visível para o teclado.
        b.GotFocus += (_, _) => { b.FlatAppearance.BorderSize = 2; b.FlatAppearance.BorderColor = Fg; };
        b.LostFocus += (_, _) => b.FlatAppearance.BorderSize = 0;
        return b;
    }

    /// <summary>Marca o modo atual (null = Personalizado), o estado do segundo plano e se o modo veio do modo automático.</summary>
    public void SetState(PowerMode? current, bool background, bool auto = false)
    {
        _modeCaption.Text = auto ? "Modo de energia · automático" : "Modo de energia";
        foreach (var (m, b) in _modeButtons) Highlight(b, m == current);
        _background.Text = background ? "Segundo\nplano ligado" : "Segundo\nplano desligado";
        Highlight(_background, background);
    }

    private static void Highlight(Button b, bool on)
    {
        b.BackColor = on ? Accent : Raised;
        b.ForeColor = on ? Color.Black : Fg; // preto sobre o azul: contraste muito melhor que branco
        b.FlatAppearance.MouseOverBackColor = on ? Accent : HoverBg;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Hide(); // clicar fora fecha
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _tip.Dispose();
        _smallFont.Dispose();
        _captionFont.Dispose();
        _baseFont.Dispose();
    }
}
