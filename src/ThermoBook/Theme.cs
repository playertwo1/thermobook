using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ThermoBook;

/// <summary>Controle ou página que reescala fontes e layout quando o formulário muda de DPI.</summary>
internal interface IDpiScalable
{
    void RescaleDpi(int oldDpi, int newDpi);
}

/// <summary>Cores do DESIGN.md, botão escuro, menu AMOLED e tema nativo seletivo para controles WinForms.</summary>
internal static partial class Theme
{
    internal enum FontRole
    {
        Header,
        SubHeader,
    }

    /// <summary>
    /// Gerencia fontes semânticas por formulário ou página e as reescala em mudanças de DPI,
    /// atribuindo as novas instâncias aos controles antes de descartar as anteriores.
    /// </summary>
    internal sealed class DpiFontSet : IDisposable
    {
        private readonly Dictionary<FontRole, Font> _fonts = [];
        private readonly List<(Control Control, FontRole Role)> _bindings = [];
        private float _scale = 1f;
        private bool _disposed;

        /// <summary>Retorna o fator de escala entre dois DPIs, ou 1 quando não há transição válida.</summary>
        internal static float ScaleFactor(int oldDpi, int newDpi) =>
            oldDpi > 0 && newDpi > 0 && newDpi != oldDpi ? (float)newDpi / oldDpi : 1f;

        /// <summary>Cria a fonte correspondente ao papel semântico no fator de escala informado.</summary>
        internal static Font CreateRoleFont(FontRole role, float scale = 1f) => role switch
        {
            FontRole.Header => UiSemiboldFont(11f * scale),
            FontRole.SubHeader => UiSemiboldFont(9.5f * scale),
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
        };

        /// <summary>Cria uma cópia reescalada da fonte mantendo família, estilo e unidade.</summary>
        internal static Font RescaleFont(Font source, float factor) =>
            new(source.FontFamily, source.Size * factor, source.Style, source.Unit);

        /// <summary>Retorna a fonte ativa do papel semântico, criando-a sob demanda.</summary>
        public Font Get(FontRole role)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_fonts.TryGetValue(role, out var font))
            {
                font = CreateRoleFont(role, _scale);
                _fonts[role] = font;
            }
            return font;
        }

        /// <summary>Associa um controle a um papel semântico para acompanhar mudanças de DPI.</summary>
        public T Bind<T>(T control, FontRole role) where T : Control
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            control.Font = Get(role);
            _bindings.Add((control, role));
            return control;
        }

        /// <summary>Reescala todas as fontes gerenciadas e reaplica nos controles vivos antes de descartar as antigas.</summary>
        public bool Rescale(int oldDpi, int newDpi)
        {
            if (_disposed) return false;
            float factor = ScaleFactor(oldDpi, newDpi);
            if (factor == 1f) return false;

            _scale *= factor;
            var previous = new List<Font>(_fonts.Count);
            foreach (var role in _fonts.Keys.ToArray())
            {
                previous.Add(_fonts[role]);
                _fonts[role] = CreateRoleFont(role, _scale);
            }

            for (int i = _bindings.Count - 1; i >= 0; i--)
            {
                var (control, role) = _bindings[i];
                if (control.IsDisposed || control.Disposing)
                {
                    _bindings.RemoveAt(i);
                    continue;
                }
                if (_fonts.TryGetValue(role, out var next))
                    control.Font = next;
            }

            foreach (var old in previous)
                old.Dispose();

            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _bindings.Clear();
            foreach (var font in _fonts.Values)
                font.Dispose();
            _fonts.Clear();
        }
    }

    public static readonly Color Bg = Color.Black, Raised = Color.FromArgb(0x14, 0x14, 0x14), Border = Color.FromArgb(0x24, 0x24, 0x24),
        Fg = Color.FromArgb(0xF4, 0xF4, 0xF6), Muted = Color.FromArgb(0xA9, 0xAB, 0xB5), Accent = Color.FromArgb(0x40, 0x9C, 0xFF);

    public static readonly Color TempOk = Color.FromArgb(0x5A, 0xD2, 0x78), TempWarm = Color.FromArgb(0xFF, 0xA5, 0x3C),
        TempHot = Color.FromArgb(0xFF, 0x55, 0x55), Cpu = Color.FromArgb(0x40, 0x9C, 0xFF),
        Gpu = Color.FromArgb(0xB4, 0x82, 0xFF), Ram = Color.FromArgb(0x3C, 0xC8, 0xC8), Disk = Color.FromArgb(0xF0, 0xC8, 0x3C),
        Network = Color.FromArgb(0xF0, 0x78, 0xC8);

    /// <summary>Fundo do botão sob o mouse quando ele está sobre um cartão.</summary>
    internal static readonly Color ControlHover = Color.FromArgb(0x32, 0x32, 0x36);

    internal const string DarkComboTheme = "DarkMode_CFD";
    internal const string DarkExplorerTheme = "DarkMode_Explorer";

    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    internal const int DWMWCP_DONOTROUND = 1;
    internal const int DWMWA_BORDER_COLOR = 34;
    internal const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    /// <summary>Escala um valor lógico em pixels (base 96 DPI) para o DPI do monitor, com piso de 96 DPI.</summary>
    internal static int Scale(int logicalPx, int deviceDpi)
    {
        int dpi = Math.Max(96, deviceDpi);
        return (int)Math.Round(logicalPx * (dpi / 96.0), MidpointRounding.AwayFromZero);
    }

    private static readonly DarkMenuRenderer MenuRenderer = new();

    /// <summary>Cor do anel de foco: <see cref="Accent"/> normalmente, ou <see cref="Fg"/> quando o botão já está destacado em <see cref="Accent"/>.</summary>
    internal static Color FocusBorderColor(Button b) => b.BackColor == Accent ? Fg : Accent;

    /// <summary>Botão chapado em <see cref="Raised"/>, com anel de foco do teclado (mesmo estilo do painel rápido).</summary>
    public static Button Button(string text, int width = 0) => Style(new DarkButton(), text, width);

    /// <summary>Aplica o estilo chapado a um botão já criado (o do painel rápido tem desenho próprio).</summary>
    internal static T Style<T>(T b, string text, int width = 0) where T : DarkButton
    {
        b.Text = text;
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = Raised;
        b.ForeColor = Fg;
        b.UseVisualStyleBackColor = false;
        b.Height = 32;
        b.Margin = new Padding(4, 3, 4, 3);
        if (width > 0) b.Width = width;
        else
        {
            b.AutoSize = true;
            b.Padding = new Padding(8, 0, 8, 0);
        }
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Border;
        b.GotFocus += (_, _) => { b.FlatAppearance.BorderSize = 2; b.FlatAppearance.BorderColor = FocusBorderColor(b); };
        b.LostFocus += (_, _) => b.FlatAppearance.BorderSize = 0;
        return b;
    }

    /// <summary>Botão escuro de cantos arredondados que pinta o rótulo desabilitado em <see cref="Muted"/> sobre <see cref="Raised"/> para manter contraste &gt; 7:1.</summary>
    internal class DarkButton : Button
    {
        internal static readonly Color DisabledForeColor = Muted;
        internal static readonly Color DisabledBackColor = Raised;

        /// <summary>
        /// Não cria o HWND só porque o botão ficou visível antes da janela existir.
        /// No teste o await volta num thread do pool; CreateControl aí prende o handle
        /// nesse thread e o Text lido depois vem vazio. O pai cria os filhos quando o próprio handle nasce.
        /// </summary>
        protected override void OnVisibleChanged(EventArgs e)
        {
            if (Visible && !IsHandleCreated && Parent is not { IsHandleCreated: true })
                return;
            base.OnVisibleChanged(e);
        }

        private bool _hot, _pressed;

        protected override void OnMouseEnter(EventArgs e) { _hot = true; base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = _pressed = false; base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs mevent) { _pressed = true; base.OnMouseDown(mevent); }
        protected override void OnMouseUp(MouseEventArgs mevent) { _pressed = false; base.OnMouseUp(mevent); }

        /// <summary>Sobre um cartão (também <see cref="Raised"/>) o botão em repouso sobe um tom, para não sumir no fundo.</summary>
        private Color Fill()
        {
            var back = Enabled ? BackColor : DisabledBackColor;
            bool onCard = Parent is not (null or SegmentBar) && Parent.BackColor == Raised;
            if (onCard && back == Raised) back = Border;
            if (!Enabled || !_hot) return back;
            var hover = FlatAppearance.MouseOverBackColor;
            if (onCard && hover == Border) hover = ControlHover;
            return _pressed ? back : hover;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float k = DeviceDpi / 96f;
            Color fill = Fill();
            PanelShape.Fill(g, ClientRectangle, PanelShape.ControlRadius * k, fill, Parent?.BackColor ?? fill);
            // O anel só aparece para quem navega pelo teclado; com o mouse, a própria seleção já mostra onde se está.
            if (Enabled && Focused && ShowFocusCues)
                PanelShape.Outline(g, ClientRectangle, PanelShape.ControlRadius * k, FocusBorderColor(this), 2 * k);

            var bounds = new Rectangle(
                Padding.Left,
                Padding.Top,
                Math.Max(0, Width - Padding.Horizontal),
                Math.Max(0, Height - Padding.Vertical));
            if (bounds.Width <= 0 || bounds.Height <= 0 || string.IsNullOrEmpty(Text)) return;

            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis;
            if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;

            if (Text.Contains('\n'))
            {
                flags |= TextFormatFlags.WordBreak;
                var measured = TextRenderer.MeasureText(g, Text, Font, bounds.Size, flags);
                int y = bounds.Top + Math.Max(0, (bounds.Height - measured.Height) / 2);
                bounds = new Rectangle(bounds.Left, y, bounds.Width, Math.Min(bounds.Height, measured.Height));
            }
            else
            {
                flags |= TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            }

            TextRenderer.DrawText(g, Text, Font, bounds, Enabled ? ForeColor : DisabledForeColor, fill, flags);
        }
    }

    /// <summary>Selecionado em <see cref="Accent"/> com texto preto (contraste melhor que branco sobre o azul).</summary>
    public static void Highlight(Button b, bool on)
    {
        b.BackColor = on ? Accent : Raised;
        b.ForeColor = on ? Color.Black : Fg;
        b.FlatAppearance.MouseOverBackColor = on ? Accent : Border;
        if (b.Focused) b.FlatAppearance.BorderColor = FocusBorderColor(b);
        string baseName = b.Text.Replace("\r\n", " ").Replace('\n', ' ').Trim();
        if (baseName.Length > 0) b.AccessibleName = on ? $"{baseName}, selecionado" : baseName;
    }

    public static Label Header(string text, DpiFontSet? fonts = null)
    {
        var label = new Label { Text = text, AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 10, 0, 4) };
        if (fonts is not null)
            return fonts.Bind(label, FontRole.Header);
        var ownedFont = DpiFontSet.CreateRoleFont(FontRole.Header);
        label.Font = ownedFont;
        label.Disposed += (_, _) => ownedFont.Dispose();
        return label;
    }

    public static Label Note(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Muted, MaximumSize = new Size(640, 0), Margin = new Padding(3, 0, 3, 6) };

    public static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Fg, Margin = new Padding(4, 9, 4, 0) };

    public static CheckBox Check(string text, bool @checked = false, bool isSwitch = false) =>
        new ToggleCheck { IsSwitch = isSwitch, Text = text, AutoSize = true, Checked = @checked, Margin = new Padding(12, 2, 3, 2) };

    public static ComboBox Combo(int width, params string[] items)
    {
        var box = new DarkCombo
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = width,
            BackColor = Raised,
            ForeColor = Fg,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(4, 6, 4, 3),
        };
        ApplyDarkComboBox(box);
        if (items.Length > 0) box.Items.AddRange(items);
        return box;
    }

    public static NumericUpDown Number(int min, int max, int width = 64)
    {
        var n = new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Width = width,
            BackColor = Raised,
            ForeColor = Fg,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(4, 6, 4, 3),
        };
        ApplyDarkExplorer(n);
        return n;
    }

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0) };
        row.Controls.AddRange(controls);
        return row;
    }

    public static FlowLayoutPanel WrapRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(8, 0, 0, 0),
        };
        row.Controls.AddRange(controls);
        return row;
    }

    /// <summary>Cria fonte em Segoe UI Variable (Win11), descartando-a antes de cair para Segoe UI quando indisponível.</summary>
    public static Font UiFont(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
    {
        var f = new Font("Segoe UI Variable", size, style, unit);
        if (f.Name == "Segoe UI Variable") return f;
        f.Dispose();
        return new Font("Segoe UI", size, style, unit);
    }

    /// <summary>Cria fonte semibold em Segoe UI Variable (Win11), caindo para Segoe UI Semibold ou Segoe UI quando indisponível.</summary>
    public static Font UiSemiboldFont(float size, GraphicsUnit unit = GraphicsUnit.Point)
    {
        var variable = new Font("Segoe UI Variable", size, FontStyle.Bold, unit);
        if (variable.Name == "Segoe UI Variable") return variable;
        variable.Dispose();

        var semibold = new Font("Segoe UI Semibold", size, FontStyle.Regular, unit);
        if (semibold.Name == "Segoe UI Semibold") return semibold;
        semibold.Dispose();

        return new Font("Segoe UI", size, FontStyle.Bold, unit);
    }

    /// <summary>Aplica o tema AMOLED (fundo preto, texto claro, separadores escuros e check em <see cref="Accent"/>) ao menu de contexto.</summary>
    public static void StyleMenu(ContextMenuStrip menu)
    {
        menu.Renderer = MenuRenderer;
        menu.BackColor = Bg;
        menu.ForeColor = Fg;
    }

    /// <summary>Aplica tema escuro nativo (<c>DarkMode_CFD</c>) a uma <see cref="ComboBox"/> na criação do handle.</summary>
    public static void ApplyDarkComboBox(ComboBox control) => ApplyNativeTheme(control, DarkComboTheme);

    /// <summary>Aplica tema escuro nativo (<c>DarkMode_Explorer</c>) a painéis roláveis, listas e controles numéricos (incluindo seus filhos).</summary>
    public static void ApplyDarkExplorer(Control control)
    {
        ApplyNativeTheme(control, DarkExplorerTheme);
        if (control is NumericUpDown)
            foreach (Control child in control.Controls)
                ApplyNativeTheme(child, DarkExplorerTheme);
    }

    /// <summary>Aplica <c>SetWindowTheme</c> de forma seletiva, sem ligar o modo escuro global do WinForms que apaga bordas de foco em botões chapados.</summary>
    internal static void ApplyNativeTheme(Control control, string themeName)
    {
        void Apply()
        {
            if (control.IsHandleCreated) _ = SetWindowTheme(control.Handle, themeName, null);
        }
        control.HandleCreated += (_, _) => Apply();
        Apply();
    }

    /// <summary>Ativa a barra de título escura nativa via <c>DwmSetWindowAttribute</c>.</summary>
    internal static void ApplyDarkTitleBar(IntPtr hwnd)
    {
        int dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    /// <summary>
    /// Desliga o arredondamento e a borda automática do DWM no Windows 11 para janelas flutuantes com <see cref="Region"/> própria.
    /// No Windows 10 os atributos não existem e as chamadas são ignoradas.
    /// </summary>
    internal static void DisableWindowChromeRounding(IntPtr hwnd)
    {
        int pref = DWMWCP_DONOTROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        int none = unchecked((int)DWMWA_COLOR_NONE);
        _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    /// <summary>Tabela de cores AMOLED para <see cref="ContextMenuStrip"/>.</summary>
    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public DarkMenuColorTable() => UseSystemColors = false;

        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color MenuItemSelected => Raised;
        public override Color MenuItemSelectedGradientBegin => Raised;
        public override Color MenuItemSelectedGradientEnd => Raised;
        public override Color MenuItemPressedGradientBegin => Border;
        public override Color MenuItemPressedGradientMiddle => Border;
        public override Color MenuItemPressedGradientEnd => Border;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Raised;
        public override Color CheckSelectedBackground => Border;
        public override Color CheckPressedBackground => Border;
        public override Color ButtonSelectedHighlight => Raised;
        public override Color ButtonSelectedBorder => Border;
    }

    /// <summary>Renderizador AMOLED para menus de contexto da bandeja e da pílula.</summary>
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColorTable()) => RoundedEdges = false;

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var rect = new Rectangle(2, 0, Math.Max(0, e.Item.Width - 4), Math.Max(0, e.Item.Height - 1));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using var fill = new SolidBrush(Raised);
            e.Graphics.FillRectangle(fill, rect);
            if (rect.Width < 2 || rect.Height < 2) return;
            using var border = new Pen(Accent, 2f) { Alignment = PenAlignment.Inset };
            e.Graphics.DrawRectangle(border, rect);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var color = e.Item?.Enabled == true ? Fg : Muted;
            e.TextColor = color;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, color, e.TextFormat);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var bg = new SolidBrush(e.Item.Selected ? Border : Raised))
                e.Graphics.FillRectangle(bg, r);
            var prev = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                using var pen = new Pen(Accent, Math.Max(1.5f, r.Width / 9f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                PointF[] check =
                [
                    new(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                    new(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                    new(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.28f),
                ];
                e.Graphics.DrawLines(pen, check);
            }
            finally { e.Graphics.SmoothingMode = prev; }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Border);
            if (e.Vertical)
            {
                int x = e.Item.Width / 2;
                e.Graphics.DrawLine(pen, x, 4, x, Math.Max(4, e.Item.Height - 4));
            }
            else
            {
                int y = e.Item.Height / 2;
                e.Graphics.DrawLine(pen, 8, y, Math.Max(8, e.Item.Width - 8), y);
            }
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == true ? Fg : Muted;
            base.OnRenderArrow(e);
        }
    }

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
