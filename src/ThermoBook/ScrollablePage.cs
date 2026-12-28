namespace ThermoBook;

/// <summary>
/// Base compartilhada para páginas roláveis com quebra de linha responsiva, limite de largura de controles e reescala de DPI.
/// </summary>
internal abstract class ScrollablePage : UserControl, IDpiScalable
{
    protected readonly Theme.DpiFontSet _fonts = new();
    protected readonly FlowLayoutPanel _list;
    protected readonly List<Label> _wrapLabels = [];
    protected readonly List<FlowLayoutPanel> _wrapRows = [];
    protected readonly List<CheckBox> _wrapChecks = [];
    protected int _lastViewportWidth = -1;
    protected int _currentDpi;

    internal Font HeaderFont => _fonts.Get(Theme.FontRole.Header);
    internal FlowLayoutPanel ListPanel => _list;
    internal IReadOnlyList<Label> WrapLabels => _wrapLabels;
    internal IReadOnlyList<FlowLayoutPanel> WrapRows => _wrapRows;
    internal IReadOnlyList<CheckBox> WrapChecks => _wrapChecks;
    internal int CurrentDpi => _currentDpi;

    protected ScrollablePage()
    {
        _currentDpi = Math.Max(96, DeviceDpi);
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;

        _list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(12),
        };
        Theme.ApplyDarkExplorer(_list);
    }

    /// <summary>Calcula a largura máxima de quebra de um controle dentro do viewport sem ativar rolagem horizontal.</summary>
    internal static int ComputeWrapWidth(int viewportWidth, int paddingHorizontal, int marginHorizontal) =>
        Math.Max(120, viewportWidth - paddingHorizontal - marginHorizontal);

    internal void UpdateWrap(bool force = false)
    {
        if (IsDisposed || Disposing) return;

        int viewportW = _list.ClientSize.Width > 0 ? _list.ClientSize.Width : ClientSize.Width;
        if (viewportW > 0 && (force || viewportW != _lastViewportWidth))
        {
            _lastViewportWidth = viewportW;
            int padH = _list.Padding.Horizontal;
            _list.SuspendLayout();
            foreach (var label in _wrapLabels)
            {
                int extraH = label.Parent is FlowLayoutPanel parent && parent != _list
                    ? parent.Margin.Horizontal + parent.Padding.Horizontal
                    : 0;
                label.MaximumSize = new Size(ComputeWrapWidth(viewportW, padH, label.Margin.Horizontal + extraH), 0);
            }
            foreach (var check in _wrapChecks)
                check.MaximumSize = new Size(ComputeWrapWidth(viewportW, padH, check.Margin.Horizontal), 0);
            foreach (var row in _wrapRows)
                row.MaximumSize = new Size(ComputeWrapWidth(viewportW, padH, row.Margin.Horizontal), 0);
            OnUpdateListWrap(viewportW, padH);
            _list.ResumeLayout(true);
        }

        OnUpdateAdditionalWrap(force);
    }

    /// <summary>Gancho executado dentro do ciclo de layout de <see cref="_list"/> para ajustar controles específicos da página.</summary>
    protected virtual void OnUpdateListWrap(int viewportW, int listPaddingH) { }

    /// <summary>Gancho executado ao final de <see cref="UpdateWrap"/> para áreas fora de <see cref="_list"/> (ex.: rodapé).</summary>
    protected virtual void OnUpdateAdditionalWrap(bool force) { }

    protected void ClampRowInputWidth(Control control, int logicalMaxWidth, int viewportW, int listPaddingH)
    {
        int scaledMax = Theme.Scale(logicalMaxWidth, _currentDpi);
        int extraH = control.Parent is FlowLayoutPanel parent && parent != _list
            ? parent.Margin.Horizontal + parent.Padding.Horizontal
            : 0;
        control.Width = Math.Min(scaledMax, ComputeWrapWidth(viewportW, listPaddingH, control.Margin.Horizontal + extraH));
    }

    public void RescaleDpi(int oldDpi, int newDpi)
    {
        if (!_fonts.Rescale(oldDpi, newDpi)) return;
        _currentDpi = Math.Max(96, newDpi);
        UpdateWrap(force: true);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _fonts.Dispose();
    }
}
