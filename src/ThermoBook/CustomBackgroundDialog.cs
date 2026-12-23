using System.Globalization;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Diálogo escuro compacto para escolher uma duração personalizada (horas e minutos)
/// ou um horário local alvo no formato 24h (ex.: 18:30) para o modo segundo plano.
/// </summary>
internal sealed class CustomBackgroundDialog : Form
{
    private readonly RadioButton _byDuration;
    private readonly RadioButton _byClock;
    private readonly NumericUpDown _hours;
    private readonly NumericUpDown _minutes;
    private readonly DateTimePicker _clockTime;
    private readonly Label _preview;
    private readonly Button _ok;

    public DateTime? SelectedUntilUtc { get; private set; }

    public CustomBackgroundDialog(DateTime? nowUtc = null)
    {
        var utcNow = BackgroundMode.ToUtc(nowUtc ?? DateTime.UtcNow);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.Local);

        Text = "Modo segundo plano personalizado";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        Font = Theme.UiFont(9.5f);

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
        _hours = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 24,
            Value = 1,
            Width = 60,
            BackColor = Theme.Raised,
            ForeColor = Theme.Fg,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Horas",
        };
        _minutes = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 59,
            Value = 30,
            Width = 60,
            BackColor = Theme.Raised,
            ForeColor = Theme.Fg,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Minutos",
        };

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
        _clockTime = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "HH:mm",
            ShowUpDown = true,
            Value = defaultTarget,
            Width = 90,
            Enabled = false,
            AccessibleName = "Horário alvo",
        };

        var clockRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            BackColor = Theme.Bg,
            Margin = new Padding(18, 0, 0, 10),
            Padding = Padding.Empty,
        };
        clockRow.Controls.Add(_clockTime);

        _preview = new Label
        {
            AutoSize = true,
            ForeColor = Theme.Muted,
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
        _clockTime.ValueChanged += (_, _) => UpdatePreview();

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
    }

    private void SyncMode()
    {
        bool useDuration = _byDuration.Checked;
        _hours.Enabled = useDuration;
        _minutes.Enabled = useDuration;
        _clockTime.Enabled = !useDuration;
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
                _preview.Text = "Escolha pelo menos 1 minuto.";
                return;
            }
            var untilUtc = nowUtc + duration;
            _preview.Text = $"Ficará ativo até {BackgroundMode.FormatLocalEndTime(untilUtc)} ({BackgroundMode.FormatRemaining(duration)}).";
            return;
        }

        _ok.Enabled = true;
        var targetLocal = TimeOnly.FromDateTime(_clockTime.Value);
        var clockUntilUtc = BackgroundMode.ResolveClockTargetUtc(targetLocal, nowUtc);
        var rem = BackgroundMode.Remaining(clockUntilUtc, nowUtc) ?? TimeSpan.Zero;
        string endText = targetLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        _preview.Text = $"Ficará ativo até {endText} ({BackgroundMode.FormatRemaining(rem)}).";
    }

    private void ConfirmSelection()
    {
        var nowUtc = DateTime.UtcNow;
        if (_byDuration.Checked)
        {
            var duration = TimeSpan.FromHours((int)_hours.Value) + TimeSpan.FromMinutes((int)_minutes.Value);
            if (duration <= TimeSpan.Zero) return;
            SelectedUntilUtc = nowUtc + duration;
        }
        else
        {
            var targetLocal = TimeOnly.FromDateTime(_clockTime.Value);
            SelectedUntilUtc = BackgroundMode.ResolveClockTargetUtc(targetLocal, nowUtc);
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
