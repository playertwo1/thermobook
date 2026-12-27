using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Aba Ferramentas do painel completo: limpeza (11.2), limpeza automática (14.2), otimização do Windows (11.3) e apps pré-instalados,
/// cada seção com seus próprios botões e status inline, tudo desmarcado por padrão, e o status do Defender no rodapé.
/// Ajustes de HKCU e remoção de apps rodam aqui, sem administrador; limpeza, agendamento, Delivery Optimization e TRIM vão para o processo elevado (11.1).
/// </summary>
internal sealed class ToolsPage : UserControl, IDpiScalable
{
    internal const string RemoveWarning = "Isso não pode ser desfeito pelo ThermoBook; reinstale pela Microsoft Store.";
    internal const string RecycleWarning = "Isto também esvazia a Lixeira de todas as unidades. Não tem volta. Continuar?";
    internal const string TrimUndoWarning = "TRIM é uma ação pontual de disco e não pode ser desfeito.";
    internal const string ScheduleDirtyMessage = "Alterações não salvas — clique em Salvar agendamento para confirmar.";
    internal const string ScheduleUnchangedMessage = "O agendamento já está salvo sem alterações.";
    internal const int ScheduleComboMaxWidth = 130;
    internal const int ScheduleNumberMaxWidth = 52;

    private readonly Dictionary<string, int?> _backup;
    private readonly Action<Dictionary<string, int?>> _persist;
    private readonly RegistryKey _userRoot, _machineRoot;
    private readonly Func<string, Task<TaskReport>> _elevated;
    private readonly Func<IReadOnlyList<BloatApp>> _listApps;
    private readonly Func<string, Task> _removeApp;
    private readonly Func<string> _defenderStatus;
    private readonly Func<string, bool> _confirm;
    private readonly Func<CleanupSchedule?> _getSchedule;
    private readonly Action<CleanupSchedule?> _setSchedule;
    private readonly Func<CleanupLog?> _readLog;
    private bool _syncing, _scheduleDirty, _busy, _appsLoading, _appsLoadFailed, _defenderLoading, _initialLoadStarted;
    private Task _appsLoadTask = Task.CompletedTask, _defenderLoadTask = Task.CompletedTask;

    internal readonly ComboBox ScheduleKind, ScheduleDay;
    internal readonly NumericUpDown ScheduleHour, ScheduleMinute;
    internal readonly Button ScheduleApply;
    internal readonly Label ScheduleLast;

    internal readonly CheckBox Recycle;
    internal readonly Dictionary<Tweak, CheckBox> TweakBoxes = [];
    internal readonly CheckBox Trim;
    internal readonly List<(BloatApp App, CheckBox Box)> AppBoxes = [];
    private readonly FlowLayoutPanel _list, _appsList, _bottom, _scheduleRow;
    private readonly List<Label> _wrapLabels = [];
    private readonly List<FlowLayoutPanel> _wrapRows = [];
    private readonly List<CheckBox> _wrapChecks = [];
    private readonly List<Panel> _separators = [];
    private int _lastViewportWidth = -1, _lastBottomWidth = -1;
    private int _currentDpi;
    private readonly Theme.DpiFontSet _fonts = new();
    private readonly ToolTip _tip = new();
    private string? _lastAppsToolTip, _lastDefenderToolTip;
    private readonly Label _scheduleAt, _scheduleColon, _appsNote, _defender;
    private readonly Label _cleanStatus, _scheduleStatus, _tweaksStatus, _appsStatus;
    private readonly Button _clean, _applyTweaks, _undoTweaks, _selectUnapplied, _removeApps, _retryApps, _retryDefender;

    internal Label CleanStatus => _cleanStatus;
    internal Label ScheduleStatus => _scheduleStatus;
    internal Label TweaksStatus => _tweaksStatus;
    internal Label AppsStatus => _appsStatus;
    internal Label AppsNote => _appsNote;
    internal Label DefenderLabel => _defender;
    internal Control BottomBar => _bottom;
    internal FlowLayoutPanel ListPanel => _list;
    internal FlowLayoutPanel ScheduleRow => _scheduleRow;
    internal IReadOnlyList<Label> WrapLabels => _wrapLabels;
    internal IReadOnlyList<FlowLayoutPanel> WrapRows => _wrapRows;
    internal IReadOnlyList<CheckBox> WrapChecks => _wrapChecks;
    internal IReadOnlyList<Panel> Separators => _separators;
    internal Button CleanButton => _clean;
    internal Button ApplyTweaksButton => _applyTweaks;
    internal Button UndoTweaksButton => _undoTweaks;
    internal Button SelectUnappliedButton => _selectUnapplied;
    internal Button RemoveAppsButton => _removeApps;
    internal Button RetryAppsButton => _retryApps;
    internal Button RetryDefenderButton => _retryDefender;
    internal Task AppsLoadTask => _appsLoadTask;
    internal Task DefenderLoadTask => _defenderLoadTask;
    internal Font HeaderFont => _fonts.Get(Theme.FontRole.Header);
    internal Font SubHeaderFont => _fonts.Get(Theme.FontRole.SubHeader);
    internal int CurrentDpi => _currentDpi;
    internal bool IsScheduleDirty => _scheduleDirty;
    internal string? GetToolTip(Control control) => _tip.GetToolTip(control);

    /// <param name="root">Só nos testes: chave falsa usada no lugar de HKCU e de HKLM.</param>
    public ToolsPage(Dictionary<string, int?> backup, Action<Dictionary<string, int?>> persist, RegistryKey? root = null,
        Func<string, Task<TaskReport>>? elevated = null, Func<IReadOnlyList<BloatApp>>? listApps = null,
        Func<string, Task>? removeApp = null, Func<string>? defenderStatus = null, Func<string, bool>? confirm = null,
        Func<CleanupSchedule?>? getSchedule = null, Action<CleanupSchedule?>? setSchedule = null, Func<CleanupLog?>? readLog = null)
    {
        _getSchedule = getSchedule ?? (() => null);
        _setSchedule = setSchedule ?? (_ => { });
        _readLog = readLog ?? (() => ScheduledCleanup.ReadLog(ScheduledCleanup.LogPath));
        _backup = backup;
        _persist = persist;
        _userRoot = root ?? Registry.CurrentUser;
        _machineRoot = root ?? Registry.LocalMachine;
        _elevated = elevated ?? (task => ElevatedTask.LaunchAsync(task));
        _listApps = listApps ?? Tweaks.InstalledBloat;
        _removeApp = removeApp ?? Tweaks.RemoveApp;
        _defenderStatus = defenderStatus ?? Tweaks.DefenderStatus;
        _confirm = confirm ?? (text => MessageBox.Show(this, text, "ThermoBook", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK);
        _currentDpi = Math.Max(96, DeviceDpi);

        SuspendLayout();
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;

        _list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        Theme.ApplyDarkExplorer(_list);

        Label AddNote(string text)
        {
            var note = Theme.Note(text);
            _wrapLabels.Add(note);
            return note;
        }

        CheckBox AddCheck(string text, bool @checked = false)
        {
            var check = Theme.Check(text, @checked);
            _wrapChecks.Add(check);
            return check;
        }

        // Seção 1: Limpeza
        _list.Controls.Add(Theme.Header("Limpeza", _fonts));
        _list.Controls.Add(AddNote("Temporários, relatórios de erro, cache do Windows Update e cache DNS. Itens em uso são pulados. Pede permissão de administrador."));
        Recycle = AddCheck("Também esvaziar a Lixeira (não tem volta)", @checked: false);
        _list.Controls.Add(Recycle);
        _clean = Theme.Button("Limpar agora (administrador)");
        _clean.Click += async (_, _) => await CleanAsync();
        _cleanStatus = InlineStatus();
        _list.Controls.Add(ActionRow(_clean, _cleanStatus));
        _list.Controls.Add(Separator());

        // Seção 2: Limpeza automática
        _list.Controls.Add(Theme.Header("Limpeza automática", _fonts));
        _list.Controls.Add(AddNote("Roda sozinha pelo Agendador de Tarefas, só na tomada, sem esvaziar a Lixeira. Ligar e desligar pedem administrador (uma vez). Guarda uma cópia do app em Arquivos de Programas."));
        ScheduleKind = Theme.Combo(ScheduleComboMaxWidth, "Desligada", "Toda semana", "Todo mês");
        ScheduleKind.AccessibleName = "Frequência da limpeza automática";
        ScheduleDay = Theme.Combo(ScheduleComboMaxWidth);
        ScheduleDay.AccessibleName = "Dia da limpeza automática";
        ScheduleHour = Theme.Number(0, 23, width: ScheduleNumberMaxWidth);
        ScheduleHour.AccessibleName = "Hora da limpeza automática";
        ScheduleMinute = Theme.Number(0, 59, width: ScheduleNumberMaxWidth);
        ScheduleMinute.AccessibleName = "Minuto da limpeza automática";
        ScheduleKind.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            try { FillDays(); }
            finally { _syncing = false; }
            UpdateScheduleDirtyState();
        };
        ScheduleDay.SelectedIndexChanged += (_, _) => { if (!_syncing) UpdateScheduleDirtyState(); };
        ScheduleHour.ValueChanged += (_, _) => { if (!_syncing) UpdateScheduleDirtyState(); };
        ScheduleMinute.ValueChanged += (_, _) => { if (!_syncing) UpdateScheduleDirtyState(); };
        ScheduleApply = Theme.Button("Salvar agendamento (administrador)");
        ScheduleApply.Click += async (_, _) => await ApplyScheduleAsync();
        _scheduleAt = Theme.Caption("às");
        _scheduleColon = Theme.Caption(":");
        _scheduleRow = Theme.WrapRow(ScheduleKind, ScheduleDay, _scheduleAt, ScheduleHour, _scheduleColon, ScheduleMinute);
        _wrapRows.Add(_scheduleRow);
        _list.Controls.Add(_scheduleRow);
        _scheduleStatus = InlineStatus();
        _list.Controls.Add(ActionRow(ScheduleApply, _scheduleStatus));
        ScheduleLast = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.Muted, Margin = new Padding(12, 2, 3, 6) };
        _wrapLabels.Add(ScheduleLast);
        _list.Controls.Add(ScheduleLast);
        ShowSchedule();
        _list.Controls.Add(Separator());

        // Seção 3: Otimização do Windows
        _list.Controls.Add(Theme.Header("Otimização do Windows", _fonts));
        foreach (var group in Tweaks.All.GroupBy(t => t.Group))
        {
            _list.Controls.Add(SubHeader(group.Key));
            foreach (var t in group)
            {
                var box = AddCheck(t.Label, @checked: false);
                TweakBoxes[t] = box;
                _list.Controls.Add(box);
            }
        }
        _list.Controls.Add(SubHeader("Disco"));
        Trim = AddCheck("TRIM nos SSDs (administrador)", @checked: false);
        _list.Controls.Add(Trim);
        _applyTweaks = Theme.Button("Aplicar ajustes");
        _undoTweaks = Theme.Button("Desfazer ajustes");
        _selectUnapplied = Theme.Button("Marcar não aplicados");
        _applyTweaks.Click += async (_, _) => await ApplyTweaksAsync();
        _undoTweaks.Click += async (_, _) => await UndoAsync();
        _selectUnapplied.Click += (_, _) => SelectUnappliedTweaks();
        _tweaksStatus = InlineStatus();
        _list.Controls.Add(ActionRow(_applyTweaks, _undoTweaks, _selectUnapplied, _tweaksStatus));
        _list.Controls.Add(Separator());

        // Seção 4: Apps pré-instalados
        _list.Controls.Add(Theme.Header("Apps pré-instalados", _fonts));
        _appsNote = AddNote("Procurando apps...");
        _retryApps = Theme.Button("Tentar novamente");
        _retryApps.Visible = false;
        _retryApps.Enabled = false;
        _retryApps.Click += (_, _) => _ = LoadAppsAsync();
        var appsNoteRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, MaximumSize = new Size(640, 0), Margin = Padding.Empty };
        appsNoteRow.Controls.Add(_appsNote);
        appsNoteRow.Controls.Add(_retryApps);
        _wrapRows.Add(appsNoteRow);
        _list.Controls.Add(appsNoteRow);
        _appsList = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        _list.Controls.Add(_appsList);
        _removeApps = Theme.Button("Remover apps selecionados");
        _removeApps.Click += async (_, _) => await RemoveAppsAsync();
        _appsStatus = InlineStatus();
        _list.Controls.Add(ActionRow(_removeApps, _appsStatus));

        // Rodapé fixo: apenas status somente leitura do Defender (com botão de nova tentativa só quando falhar)
        _defender = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.Muted, Margin = new Padding(3, 6, 3, 0) };
        _retryDefender = Theme.Button("Tentar novamente");
        _retryDefender.Visible = false;
        _retryDefender.Enabled = false;
        _retryDefender.Click += (_, _) => _ = LoadDefenderAsync();
        _bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(12, 6, 12, 12) };
        _bottom.Controls.Add(_defender);

        _list.SizeChanged += (_, _) => UpdateWrap();
        _bottom.SizeChanged += (_, _) => UpdateWrap();

        Controls.Add(_list);
        Controls.Add(_bottom);
        RefreshApplied();
        UpdateActionStates();
        ResumeLayout();
        UpdateWrap();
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
            foreach (var (_, box) in AppBoxes)
                box.MaximumSize = new Size(ComputeWrapWidth(viewportW, padH, box.Margin.Horizontal), 0);
            foreach (var row in _wrapRows)
                row.MaximumSize = new Size(ComputeWrapWidth(viewportW, padH, row.Margin.Horizontal), 0);
            ClampRowInputWidth(ScheduleKind, ScheduleComboMaxWidth, viewportW, padH);
            ClampRowInputWidth(ScheduleDay, ScheduleComboMaxWidth, viewportW, padH);
            ClampRowInputWidth(ScheduleHour, ScheduleNumberMaxWidth, viewportW, padH);
            ClampRowInputWidth(ScheduleMinute, ScheduleNumberMaxWidth, viewportW, padH);
            foreach (var sep in _separators)
                sep.Width = ComputeWrapWidth(viewportW, padH, sep.Margin.Horizontal);
            _list.ResumeLayout(true);
        }

        int bottomW = _bottom.ClientSize.Width > 0 ? _bottom.ClientSize.Width : ClientSize.Width;
        if (bottomW > 0 && (force || bottomW != _lastBottomWidth))
        {
            _lastBottomWidth = bottomW;
            _bottom.SuspendLayout();
            _defender.MaximumSize = new Size(ComputeWrapWidth(bottomW, _bottom.Padding.Horizontal, _defender.Margin.Horizontal), 0);
            _bottom.ResumeLayout(true);
        }
    }

    private void ClampRowInputWidth(Control control, int logicalMaxWidth, int viewportW, int listPaddingH)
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
        if (disposing && _retryDefender.Parent is null && !_retryDefender.IsDisposed)
            _retryDefender.Dispose();
        base.Dispose(disposing);
        if (!disposing) return;
        _tip.Dispose();
        _fonts.Dispose();
    }

    private enum StatusTone { Neutral, Active, Ok, Warm, Error }

    private static void SetStatus(Label label, string text, StatusTone tone)
    {
        label.Text = text;
        label.ForeColor = tone switch
        {
            StatusTone.Active => Theme.Accent,
            StatusTone.Ok => Theme.TempOk,
            StatusTone.Warm => Theme.TempWarm,
            StatusTone.Error => Theme.TempHot,
            _ => Theme.Muted,
        };
    }

    private static StatusTone ToneFor(TaskOutcome outcome) => outcome switch
    {
        TaskOutcome.Ok => StatusTone.Ok,
        TaskOutcome.Cancelled => StatusTone.Warm,
        _ => StatusTone.Error,
    };

    private Label SubHeader(string text) =>
        _fonts.Bind(new Label { Text = text, AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(8, 8, 0, 2) }, Theme.FontRole.SubHeader);

    private Label InlineStatus()
    {
        var label = new Label { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Theme.Muted, Margin = new Padding(8, 9, 3, 3) };
        _wrapLabels.Add(label);
        return label;
    }

    private FlowLayoutPanel ActionRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, MaximumSize = new Size(640, 0), Margin = new Padding(8, 6, 0, 6) };
        row.Controls.AddRange(controls);
        _wrapRows.Add(row);
        return row;
    }

    private Panel Separator()
    {
        var sep = new Panel { Height = 1, Width = 620, BackColor = Theme.Border, Margin = new Padding(0, 8, 0, 2) };
        _separators.Add(sep);
        return sep;
    }

    /// <summary>Dias da lista conforme a frequência: dias da semana (semanal) ou 1–28 (mensal); vazia e desligada se "Desligada".</summary>
    private void FillDays()
    {
        int previous = ScheduleDay.SelectedIndex;
        ScheduleDay.Items.Clear();
        if (ScheduleKind.SelectedIndex == 1)
        {
            var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat;
            for (int d = 0; d < 7; d++) ScheduleDay.Items.Add(pt.GetDayName((DayOfWeek)d));
        }
        else if (ScheduleKind.SelectedIndex == 2)
            for (int d = 1; d <= 28; d++) ScheduleDay.Items.Add($"dia {d}");
        bool active = ScheduleKind.SelectedIndex > 0;
        ScheduleDay.Enabled = ScheduleHour.Enabled = ScheduleMinute.Enabled = active;
        ScheduleDay.Visible = _scheduleAt.Visible = ScheduleHour.Visible = _scheduleColon.Visible = ScheduleMinute.Visible = active;
        if (ScheduleDay.Items.Count > 0) ScheduleDay.SelectedIndex = Math.Clamp(previous, 0, ScheduleDay.Items.Count - 1);
    }

    /// <summary>O que o usuário escolheu na tela, ou null se "Desligada".</summary>
    internal CleanupSchedule? ChosenSchedule() => ScheduleKind.SelectedIndex switch
    {
        1 => new(ScheduleFrequency.Weekly, ScheduleDay.SelectedIndex, (int)ScheduleHour.Value, (int)ScheduleMinute.Value),
        2 => new(ScheduleFrequency.Monthly, ScheduleDay.SelectedIndex + 1, (int)ScheduleHour.Value, (int)ScheduleMinute.Value),
        _ => null,
    };

    private void SetControlToolTip(Control control, ref string? appliedTip, string? nextTip)
    {
        if (string.Equals(appliedTip, nextTip, StringComparison.Ordinal)) return;
        appliedTip = nextTip;
        _tip.SetToolTip(control, nextTip);
    }

    internal static string FormatLoadErrorReason(Exception ex) => ex switch
    {
        UnauthorizedAccessException or SecurityException => "acesso negado",
        TimeoutException => "tempo esgotado",
        ManagementException => "erro na consulta WMI",
        COMException => "erro de comunicação com o Windows",
        IOException => "erro de leitura",
        _ => "erro inesperado",
    };

    internal static string FormatLoadErrorDetail(Exception ex)
    {
        string message = string.IsNullOrWhiteSpace(ex.Message)
            ? "Sem detalhes adicionais."
            : ex.Message.Trim();
        return $"{ex.GetType().Name}: {message}";
    }

    private void UpdateScheduleDirtyState()
    {
        _scheduleDirty = !Equals(ChosenSchedule(), _getSchedule());
        SetStatus(
            _scheduleStatus,
            _scheduleDirty ? ScheduleDirtyMessage : "Agendamento igual ao salvo.",
            _scheduleDirty ? StatusTone.Warm : StatusTone.Neutral);
    }

    /// <summary>Mostra o que está salvo e a última limpeza automática; não dispara nada.</summary>
    internal void ShowSchedule(bool preserveStatus = false)
    {
        _syncing = true;
        try
        {
            var s = _getSchedule();
            ScheduleKind.SelectedIndex = s is null ? 0 : s.Frequency == ScheduleFrequency.Weekly ? 1 : 2;
            FillDays();
            if (s is not null)
            {
                ScheduleDay.SelectedIndex = s.Frequency == ScheduleFrequency.Weekly ? s.Day : s.Day - 1;
                ScheduleHour.Value = s.Hour;
                ScheduleMinute.Value = s.Minute;
            }
            else { ScheduleHour.Value = CleanupSchedule.Default.Hour; ScheduleMinute.Value = CleanupSchedule.Default.Minute; }
        }
        finally { _syncing = false; }
        _scheduleDirty = false;
        if (!preserveStatus) SetStatus(_scheduleStatus, "", StatusTone.Neutral);
        ShowLast();
    }

    internal void ShowLast()
    {
        var log = _readLog();
        ScheduleLast.Text = log is null
            ? "Última limpeza automática: ainda não rodou."
            : $"Última limpeza automática: {log.When:dd/MM/yyyy HH:mm}, " + (log.Outcome == TaskOutcome.Ok ? log.Message : $"falhou ({log.Message})");
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
        {
            ShowLast(); // o resultado muda sem o app: lê o arquivo de novo ao mostrar a aba
            UpdateWrap();
        }
    }

    /// <summary>Liga, troca ou desliga a tarefa no Agendador (UAC). Só guarda o horário se deu certo.</summary>
    internal async Task ApplyScheduleAsync()
    {
        var chosen = ChosenSchedule();
        var current = _getSchedule();
        if (Equals(chosen, current))
        {
            _scheduleDirty = false;
            SetStatus(_scheduleStatus, chosen is null
                ? "A limpeza automática já está desligada."
                : ScheduleUnchangedMessage, StatusTone.Neutral);
            return;
        }
        SetBusy(true, _scheduleStatus);
        try
        {
            var report = await _elevated(chosen is null ? "limpeza-desagendar" : ElevatedTask.SchedulePrefix + chosen.Format());
            if (report.Outcome == TaskOutcome.Ok) _setSchedule(chosen);
            if (IsDisposed || Disposing) return;
            SetStatus(_scheduleStatus, report.Message, ToneFor(report.Outcome));
        }
        finally { SetBusy(false); }
        if (IsDisposed || Disposing) return;
        ShowSchedule(preserveStatus: true); // volta ao que ficou valendo (se cancelou ou falhou, o anterior)
    }

    // Roda só quando a aba aparece pela primeira vez: abrir o painel não lista apps nem consulta o Defender.
    // Criar o handle no meio de uma carga (botão de retry) também dispara OnLoad; não recomeça a carga.
    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_initialLoadStarted) return;
        _initialLoadStarted = true;
        await LoadInitialDataAsync();
    }

    internal Task LoadInitialDataAsync()
    {
        if (IsDisposed || Disposing) return Task.CompletedTask;
        _initialLoadStarted = true;
        return Task.WhenAll(LoadAppsAsync(), LoadDefenderAsync());
    }

    /// <summary>Descobre os apps pré-instalados fora da thread da interface, com nova tentativa inline em caso de falha.</summary>
    internal Task LoadAppsAsync()
    {
        if (IsDisposed || Disposing || _appsLoading) return _appsLoadTask;
        _appsLoadTask = LoadAppsCoreAsync();
        return _appsLoadTask;
    }

    private async Task LoadAppsCoreAsync()
    {
        _appsLoading = true;
        _appsLoadFailed = false;
        _retryApps.Enabled = false;
        UpdateActionStates();
        SetControlToolTip(_appsNote, ref _lastAppsToolTip, null);
        SetStatus(_appsNote, "Procurando apps...", StatusTone.Active);
        try
        {
            var apps = await Task.Run(_listApps); // PackageManager nunca na thread da interface
            if (IsDisposed || Disposing) return;
            _appsLoading = false;
            ShowApps(apps);
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            _appsLoading = false;
            _appsLoadFailed = true;
            SetStatus(_appsNote, $"Não foi possível listar os apps pré-instalados ({FormatLoadErrorReason(ex)}).", StatusTone.Error);
            SetControlToolTip(_appsNote, ref _lastAppsToolTip, FormatLoadErrorDetail(ex));
            _retryApps.Visible = true;
            _retryApps.Enabled = true;
            UpdateActionStates();
        }
    }

    /// <summary>Consulta o status do Defender fora da thread da interface, com nova tentativa inline em caso de falha.</summary>
    internal Task LoadDefenderAsync()
    {
        if (IsDisposed || Disposing || _defenderLoading) return _defenderLoadTask;
        _defenderLoadTask = LoadDefenderCoreAsync();
        return _defenderLoadTask;
    }

    private async Task LoadDefenderCoreAsync()
    {
        _defenderLoading = true;
        _retryDefender.Enabled = false;
        SetControlToolTip(_defender, ref _lastDefenderToolTip, null);
        SetStatus(_defender, "Defender: lendo...", StatusTone.Active);
        try
        {
            string status = await Task.Run(_defenderStatus); // WMI nunca na thread da interface
            if (IsDisposed || Disposing) return;
            _defenderLoading = false;
            _retryDefender.Visible = false;
            _retryDefender.Enabled = false;
            if (_bottom.Controls.Contains(_retryDefender))
                _bottom.Controls.Remove(_retryDefender);
            SetControlToolTip(_defender, ref _lastDefenderToolTip, null);
            SetStatus(_defender, status, StatusTone.Neutral);
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            _defenderLoading = false;
            SetStatus(_defender, $"Defender: não foi possível verificar o status ({FormatLoadErrorReason(ex)}).", StatusTone.Error);
            SetControlToolTip(_defender, ref _lastDefenderToolTip, FormatLoadErrorDetail(ex));
            // Invisível na hora de entrar na árvore: Add de um botão visível cria o HWND no thread do pool.
            _retryDefender.Visible = false;
            if (!_bottom.Controls.Contains(_retryDefender))
                _bottom.Controls.Add(_retryDefender);
            _retryDefender.Enabled = true;
            _retryDefender.Visible = true;
        }
    }

    /// <summary>Mostra os apps encontrados, todos desmarcados.</summary>
    internal void ShowApps(IReadOnlyList<BloatApp> apps)
    {
        _appsLoadFailed = false;
        _retryApps.Visible = false;
        _retryApps.Enabled = false;
        SetControlToolTip(_appsNote, ref _lastAppsToolTip, null);
        int viewportW = _list.ClientSize.Width > 0 ? _list.ClientSize.Width : ClientSize.Width;
        _appsList.SuspendLayout();
        foreach (var (_, box) in AppBoxes) { _appsList.Controls.Remove(box); box.Dispose(); }
        AppBoxes.Clear();
        foreach (var app in apps)
        {
            var box = Theme.Check(app.DisplayName, @checked: false);
            if (viewportW > 0)
                box.MaximumSize = new Size(ComputeWrapWidth(viewportW, _list.Padding.Horizontal, box.Margin.Horizontal), 0);
            AppBoxes.Add((app, box));
            _appsList.Controls.Add(box);
        }
        SetStatus(_appsNote, apps.Count == 0 ? "Nenhum dos apps da lista está instalado." : $"Marque só o que quiser remover. {RemoveWarning}", StatusTone.Neutral);
        _appsList.ResumeLayout(true);
        UpdateWrap(force: true);
        UpdateActionStates();
    }

    /// <summary>Marca com "(aplicado)" os ajustes que estão no backup.</summary>
    private void RefreshApplied()
    {
        var machine = Tweaks.LoadMachineBackup(_machineRoot);
        _list.SuspendLayout();
        foreach (var (t, box) in TweakBoxes)
            box.Text = (t.Machine ? machine : _backup).ContainsKey(t.Key) ? $"{t.Label} (aplicado)" : t.Label;
        _list.ResumeLayout(true);
        UpdateWrap(force: true);
    }

    private void Persist() => _persist(new(_backup));

    /// <summary>Marca apenas os ajustes da conta (HKCU) ainda não aplicados, sem marcar itens que pedem administrador.</summary>
    internal void SelectUnappliedTweaks()
    {
        int selected = 0;
        foreach (var (t, box) in TweakBoxes)
        {
            if (t.Machine || _backup.ContainsKey(t.Key)) continue;
            box.Checked = true;
            selected++;
        }
        SetStatus(_tweaksStatus, selected > 0
            ? $"{selected} ajuste(s) da conta marcado(s) (sem administrador)."
            : "Todos os ajustes da conta já estão aplicados.", StatusTone.Neutral);
    }

    /// <summary>Limpeza no processo elevado; a Lixeira só com a caixa marcada e depois de confirmar.</summary>
    internal async Task CleanAsync()
    {
        bool recycle = Recycle.Checked;
        if (recycle && !_confirm(RecycleWarning)) return;
        SetBusy(true, _cleanStatus);
        try
        {
            var report = await _elevated(recycle ? "limpeza-lixeira" : "limpeza");
            if (IsDisposed || Disposing) return;
            SetStatus(_cleanStatus, report.Message, ToneFor(report.Outcome));
        }
        finally { SetBusy(false); }
    }

    /// <summary>Aplica apenas os ajustes de registro e/ou TRIM marcados; nunca mexe nos apps pré-instalados.</summary>
    internal async Task ApplyTweaksAsync()
    {
        bool hasUser = TweakBoxes.Any(x => !x.Key.Machine && x.Value.Checked);
        bool delivery = TweakBoxes.Any(x => x.Key.Machine && x.Value.Checked);
        bool trim = Trim.Checked;
        if (!hasUser && !delivery && !trim)
        {
            SetStatus(_tweaksStatus, "Nada marcado.", StatusTone.Neutral);
            return;
        }

        SetBusy(true, _tweaksStatus);
        try
        {
            var lines = new List<string>();
            int applied = 0, failedUser = 0;
            foreach (var (t, box) in TweakBoxes)
            {
                if (t.Machine || !box.Checked) continue;
                if (Tweaks.Apply(_userRoot, t, _backup, Persist))
                {
                    applied++;
                    box.Checked = false;
                }
                else
                {
                    failedUser++;
                    lines.Add($"Não aplicado: {t.Label}.");
                }
            }
            if (applied > 0) lines.Insert(0, $"{applied} ajuste(s) aplicado(s). Alguns só aparecem depois de sair e entrar na conta.");

            TaskOutcome? elevatedOutcome = null;
            if (delivery || trim)
            {
                var report = await _elevated("otimizacao" + (delivery ? "-entrega" : "") + (trim ? "-trim" : ""));
                if (IsDisposed || Disposing) return;
                elevatedOutcome = report.Outcome;
                lines.Add(report.Message);
                if (report.Outcome == TaskOutcome.Ok)
                {
                    if (delivery)
                        foreach (var (t, box) in TweakBoxes)
                            if (t.Machine && box.Checked) box.Checked = false;
                    if (trim) Trim.Checked = false;
                }
            }

            StatusTone tone;
            if (elevatedOutcome is { } outcome)
            {
                tone = outcome switch
                {
                    TaskOutcome.Failed => StatusTone.Error,
                    TaskOutcome.Cancelled => StatusTone.Warm,
                    _ => failedUser > 0 ? StatusTone.Warm : StatusTone.Ok,
                };
            }
            else
            {
                tone = failedUser == 0
                    ? (applied > 0 ? StatusTone.Ok : StatusTone.Neutral)
                    : (applied > 0 ? StatusTone.Warm : StatusTone.Error);
            }

            SetStatus(_tweaksStatus, lines.Count == 0 ? "Nada marcado." : string.Join(Environment.NewLine, lines), tone);
            RefreshApplied();
        }
        finally { SetBusy(false); }
    }

    /// <summary>Desfaz ajustes aplicados: só os marcados (se houver) ou todos do backup, sempre com confirmação.</summary>
    internal async Task UndoAsync()
    {
        var machineBackup = Tweaks.LoadMachineBackup(_machineRoot);
        bool trimChecked = Trim.Checked;
        bool anyChecked = TweakBoxes.Values.Any(b => b.Checked);
        var checkedApplied = TweakBoxes
            .Where(x => x.Value.Checked && (x.Key.Machine ? machineBackup : _backup).ContainsKey(x.Key.Key))
            .Select(x => x.Key)
            .ToList();

        List<Tweak> userToUndo;
        bool undoMachine;
        if (checkedApplied.Count > 0)
        {
            userToUndo = checkedApplied.Where(t => !t.Machine).ToList();
            undoMachine = checkedApplied.Any(t => t.Machine);
            string trimNote = trimChecked ? $"\n\n{TrimUndoWarning}" : "";
            string uacNote = undoMachine
                ? "\n\nVai pedir permissão de administrador (UAC) para desfazer o ajuste de máquina."
                : "\n\nNão pede permissão de administrador.";
            if (!_confirm($"Desfazer {checkedApplied.Count} ajuste(s) marcado(s)?{trimNote}{uacNote}"))
                return;
        }
        else if (anyChecked)
        {
            string msg = trimChecked
                ? $"Nenhum dos ajustes marcados está aplicado. {TrimUndoWarning}"
                : "Nenhum dos ajustes marcados está aplicado.";
            SetStatus(_tweaksStatus, msg, StatusTone.Warm);
            return;
        }
        else if (trimChecked)
        {
            SetStatus(_tweaksStatus, TrimUndoWarning, StatusTone.Warm);
            return;
        }
        else
        {
            userToUndo = Tweaks.All.Where(t => !t.Machine && _backup.ContainsKey(t.Key)).ToList();
            undoMachine = Tweaks.All.Any(t => t.Machine && machineBackup.ContainsKey(t.Key));
            int total = userToUndo.Count + (undoMachine ? Tweaks.All.Count(t => t.Machine && machineBackup.ContainsKey(t.Key)) : 0);
            if (total == 0)
            {
                SetStatus(_tweaksStatus, "Nenhum ajuste aplicado para desfazer.", StatusTone.Neutral);
                return;
            }
            string uacNote = undoMachine
                ? "\n\nVai pedir permissão de administrador (UAC) para desfazer ajustes de máquina."
                : "\n\nNão pede permissão de administrador.";
            if (!_confirm($"Nenhum ajuste aplicado está marcado. Desfazer todos os {total} ajuste(s) aplicados?{uacNote}"))
                return;
        }

        SetBusy(true, _tweaksStatus);
        try
        {
            var lines = new List<string>();
            int undone = 0;
            if (userToUndo.Count > 0)
            {
                undone = Tweaks.Undo(_userRoot, userToUndo, _backup, Persist);
                lines.Add(undone > 0 ? $"{undone} ajuste(s) desfeito(s)." : "Nenhum ajuste da conta para desfazer.");
                foreach (var t in userToUndo)
                    if (!_backup.ContainsKey(t.Key) && TweakBoxes.TryGetValue(t, out var box))
                        box.Checked = false;
            }
            TaskOutcome? elevatedOutcome = null;
            if (undoMachine)
            {
                var report = await _elevated("otimizacao-desfazer");
                if (IsDisposed || Disposing) return;
                elevatedOutcome = report.Outcome;
                lines.Add(report.Message);
                if (report.Outcome == TaskOutcome.Ok)
                    foreach (var (t, box) in TweakBoxes)
                        if (t.Machine) box.Checked = false;
            }
            if (trimChecked)
                lines.Add(TrimUndoWarning);

            var tone = elevatedOutcome is { } outcome
                ? ToneFor(outcome)
                : undone > 0 ? StatusTone.Ok : StatusTone.Neutral;
            SetStatus(_tweaksStatus, string.Join(Environment.NewLine, lines), tone);
            RefreshApplied();
        }
        finally { SetBusy(false); }
    }

    /// <summary>Remove apenas os apps pré-instalados marcados, sem tocar em registro nem pedir administrador.</summary>
    internal async Task RemoveAppsAsync()
    {
        var apps = AppBoxes.Where(a => a.Box.Checked).Select(a => a.App).ToList();
        if (apps.Count == 0)
        {
            SetStatus(_appsStatus, "Nenhum app marcado.", StatusTone.Neutral);
            return;
        }
        if (!_confirm($"Remover {apps.Count} app(s): {string.Join(", ", apps.Select(a => a.DisplayName))}?\n\n{RemoveWarning}"))
            return;

        SetBusy(true, _appsStatus);
        try
        {
            var lines = new List<string>();
            int removed = 0, failed = 0;
            for (int i = 0; i < apps.Count; i++)
            {
                var app = apps[i];
                if (IsDisposed || Disposing) return;
                SetStatus(_appsStatus, $"Removendo {i + 1} de {apps.Count}: {app.DisplayName}...", StatusTone.Active);
                try
                {
                    await _removeApp(app.FullName);
                    if (IsDisposed || Disposing) return;
                    removed++;
                    lines.Add($"Removido: {app.DisplayName}.");
                    var entry = AppBoxes.First(a => a.App == app);
                    AppBoxes.Remove(entry);
                    _appsList.Controls.Remove(entry.Box);
                    entry.Box.Dispose();
                }
                catch
                {
                    if (IsDisposed || Disposing) return;
                    failed++;
                    lines.Add($"Não foi possível remover: {app.DisplayName}.");
                }
            }

            if (IsDisposed || Disposing) return;
            var tone = failed == 0 ? StatusTone.Ok : removed > 0 ? StatusTone.Warm : StatusTone.Error;
            SetStatus(_appsStatus, string.Join(Environment.NewLine, lines), tone);
            if (AppBoxes.Count == 0) SetStatus(_appsNote, "Nenhum dos apps da lista está instalado.", StatusTone.Neutral);
        }
        finally { SetBusy(false); }
    }

    private void UpdateActionStates()
    {
        if (IsDisposed || Disposing) return;
        _clean.Enabled = ScheduleApply.Enabled = _applyTweaks.Enabled = _undoTweaks.Enabled = _selectUnapplied.Enabled = !_busy; // um UAC por vez
        _removeApps.Enabled = !_busy && !_appsLoading && !_appsLoadFailed && AppBoxes.Count > 0;
    }

    private void SetBusy(bool busy, Label? activeStatus = null)
    {
        if (IsDisposed || Disposing) return;
        _busy = busy;
        UpdateActionStates();
        if (busy && activeStatus is not null) SetStatus(activeStatus, "Trabalhando...", StatusTone.Active);
    }
}
