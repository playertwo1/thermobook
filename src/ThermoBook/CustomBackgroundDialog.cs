using System.Globalization;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Diálogo escuro compacto para escolher uma duração personalizada (horas e minutos)
/// ou um horário local alvo no formato 24h (ex.: 18:30) para o modo segundo plano.
/// </summary>
internal sealed class CustomBackgroundDialog : Form
{
    internal const int PreviewLogicalMaxWidth = 300;

    private readonly Font _baseFont;
    private readonly RadioButton _byDuration;
    private readonly RadioButton _byClock;
    private readonly NumericUpDown _hours;
    private readonly NumericUpDown _minutes;
    private readonly NumericUpDown _clockHour;
    private readonly NumericUpDown _clockMinute;
    private readonly Label _preview;
    private readonly Button _ok;
    private int _currentDpi;
    private Rectangle? _targetWorkingArea;

    public DateTime? SelectedUntilUtc { get; private set; }

    internal RadioButton ByDurationRadio => _byDuration;
    internal RadioButton ByClockRadio => _byClock;
    internal NumericUpDown HoursInput => _hours;
    internal NumericUpDown MinutesInput => _minutes;
    internal NumericUpDown ClockHourInput => _clockHour;
    internal NumericUpDown ClockMinuteInput => _clockMinute;
    internal Label PreviewLabel => _preview;
    internal Button OkButton => _ok;
    internal Font BaseFont => _baseFont;

    public CustomBackgroundDialog(DateTime? nowUtc = null, bool hasOwner = false, Rectangle? targetWorkingArea = null)
    {
        var utcNow = BackgroundMode.ToUtc(nowUtc ?? DateTime.UtcNow);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.Local);

        _currentDpi = Math.Max(96, DeviceDpi);
        _targetWorkingArea = hasOwner ? null : targetWorkingArea;

        SuspendLayout();
        Text = "Modo segundo plano personalizado";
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

        _byDuration = new RadioButton
        {
            Text = "Por duração:",
            AutoSize = true,
            Checked = true,
            ForeColor = Theme.Fg,
            BackColor = Theme.Bg,
            Margin = new Padding(0, 0, 0, 4),
        };
        _hours = Theme.Number(0, 24, width: 60);
        _hours.Value = 1;
        _hours.AccessibleName = "Horas";
        _minutes = Theme.Number(0, 59, width: 60);
        _minutes.Value = 30;
        _minutes.AccessibleName = "Minutos";

        var durationRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            BackColor = Theme.Bg,
            Margin = new Padding(18, 0, 0, 10),
            Padding = Padding.Empty,
        };
        durationRow.Controls.AddRange([_hours, Theme.Caption("h"), _minutes, Theme.Caption("min")]);

        _byClock = new RadioButton
        {
            Text = "Até o horário (24h):",
            AutoSize = true,
            ForeColor = Theme.Fg,
            BackColor = Theme.Bg,
            Margin = new Padding(0, 0, 0, 4),
        };
        var defaultTarget = localNow.AddHours(1);
        _clockHour = Theme.Number(0, 23, width: 52);
        _clockHour.Value = defaultTarget.Hour;
        _clockHour.Enabled = false;
        _clockHour.AccessibleName = "Hora alvo";
        _clockMinute = Theme.Number(0, 59, width: 52);
        _clockMinute.Value = defaultTarget.Minute;
        _clockMinute.Enabled = false;
        _clockMinute.AccessibleName = "Minuto alvo";

        var clockRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            BackColor = Theme.Bg,
            Margin = new Padding(18, 0, 0, 10),
            Padding = Padding.Empty,
        };
        clockRow.Controls.AddRange([_clockHour, Theme.Caption(":"), _clockMinute]);

        _preview = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(Theme.Scale(PreviewLogicalMaxWidth, _currentDpi), 0),
            ForeColor = Theme.Muted,
            AccessibleRole = AccessibleRole.StaticText,
            Margin = new Padding(0, 2, 0, 12),
        };

        _ok = Theme.Button("Ativar", 96);
        _ok.Height = 32;
        Theme.Highlight(_ok, true);
        _ok.Click += (_, _) => ConfirmSelection();

        var cancel = Theme.Button("Cancelar", 96);
        cancel.Height = 32;
        cancel.DialogResult = DialogResult.Cancel;

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            BackColor = Theme.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        buttons.Controls.AddRange([cancel, _ok]);

        _byDuration.CheckedChanged += (_, _) => SyncMode();
        _byClock.CheckedChanged += (_, _) => SyncMode();
        _hours.ValueChanged += (_, _) => UpdatePreview();
        _minutes.ValueChanged += (_, _) => UpdatePreview();
        _clockHour.ValueChanged += (_, _) => UpdatePreview();
        _clockMinute.ValueChanged += (_, _) => UpdatePreview();

        root.Controls.Add(_byDuration);
        root.Controls.Add(durationRow);
        root.Controls.Add(_byClock);
        root.Controls.Add(clockRow);
        root.Controls.Add(_preview);
        root.Controls.Add(buttons);

        Controls.Add(root);
        AcceptButton = _ok;
        CancelButton = cancel;

        HandleCreated += (_, _) => Theme.ApplyDarkTitleBar(Handle);
        SyncMode();
        ResumeLayout(true);
    }

    /// <summary>Calcula a posição centralizada dentro da área útil do monitor alvo, garantindo que não extrapole as bordas.</summary>
    internal static Point ComputeCenteredLocation(Size dialogSize, Rectangle workingArea)
    {
        int x = workingArea.Left + (workingArea.Width - dialogSize.Width) / 2;
        int y = workingArea.Top + (workingArea.Height - dialogSize.Height) / 2;
        int maxX = Math.Max(workingArea.Left, workingArea.Right - dialogSize.Width);
        int maxY = Math.Max(workingArea.Top, workingArea.Bottom - dialogSize.Height);
        return new Point(Math.Clamp(x, workingArea.Left, maxX), Math.Clamp(y, workingArea.Top, maxY));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_targetWorkingArea is { } area)
            Location = ComputeCenteredLocation(Size, area);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RescaleDpi(e.DeviceDpiOld, e.DeviceDpiNew);
    }

    /// <summary>Reescala o limite de quebra do rótulo de prévia ao trocar de DPI.</summary>
    internal void RescaleDpi(int oldDpi, int newDpi)
    {
        if (oldDpi == newDpi) return;
        _currentDpi = Math.Max(96, newDpi);
        _preview.MaximumSize = new Size(Theme.Scale(PreviewLogicalMaxWidth, _currentDpi), 0);
        PerformLayout();
        if (_targetWorkingArea is { } area)
            Location = ComputeCenteredLocation(Size, area);
    }

    private void SyncMode()
    {
        bool useDuration = _byDuration.Checked;
        _hours.Enabled = useDuration;
        _minutes.Enabled = useDuration;
        _clockHour.Enabled = !useDuration;
        _clockMinute.Enabled = !useDuration;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var nowUtc = DateTime.UtcNow;
        if (_byDuration.Checked)
        {
            var duration = TimeSpan.FromHours((int)_hours.Value) + TimeSpan.FromMinutes((int)_minutes.Value);
            bool valid = duration > TimeSpan.Zero;
            _ok.Enabled = valid;
            if (!valid)
            {
                _preview.ForeColor = Theme.TempHot;
                _preview.AccessibleRole = AccessibleRole.Alert;
                _preview.Text = "Escolha pelo menos 1 minuto.";
                return;
            }
            _preview.ForeColor = Theme.Muted;
            _preview.AccessibleRole = AccessibleRole.StaticText;
            var untilUtc = nowUtc + duration;
            _preview.Text = $"Ficará ativo até {BackgroundMode.FormatLocalEndTime(untilUtc)} ({BackgroundMode.FormatRemaining(duration)}).";
            return;
        }

        _ok.Enabled = true;
        _preview.ForeColor = Theme.Muted;
        _preview.AccessibleRole = AccessibleRole.StaticText;
        var targetLocal = new TimeOnly((int)_clockHour.Value, (int)_clockMinute.Value);
        var clockUntilUtc = BackgroundMode.ResolveClockTargetUtc(targetLocal, nowUtc);
        var rem = BackgroundMode.Remaining(clockUntilUtc, nowUtc) ?? TimeSpan.Zero;
        string endText = targetLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        _preview.Text = $"Ficará ativo até {endText} ({BackgroundMode.FormatRemaining(rem)}).";
    }

    internal void ConfirmSelection(DateTime? nowUtcOverride = null)
    {
        var nowUtc = BackgroundMode.ToUtc(nowUtcOverride ?? DateTime.UtcNow);
        if (_byDuration.Checked)
        {
            var duration = TimeSpan.FromHours((int)_hours.Value) + TimeSpan.FromMinutes((int)_minutes.Value);
            if (duration <= TimeSpan.Zero) return;
            SelectedUntilUtc = nowUtc + duration;
        }
        else
        {
            var targetLocal = new TimeOnly((int)_clockHour.Value, (int)_clockMinute.Value);
            SelectedUntilUtc = BackgroundMode.ResolveClockTargetUtc(targetLocal, nowUtc);
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _baseFont.Dispose();
    }
}
