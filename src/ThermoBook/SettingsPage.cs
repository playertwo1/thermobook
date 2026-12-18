using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Aba Configurações: pílula, atalho, alerta e iniciar com o Windows. Não guarda estado: cada mudança vai para o TrayApp,
/// que salva e devolve o resultado por <see cref="Show"/> (o mesmo caminho do menu da bandeja).
/// </summary>
internal sealed class SettingsPage : UserControl, IDpiScalable
{
    private readonly Func<Func<Settings, Settings>, string?> _change;
    private readonly Func<TrayApp.HotkeyAction, Func<Settings, Settings>, string?>? _applyHotkey;
    private readonly Theme.DpiFontSet _fonts = new();
    private readonly FlowLayoutPanel _list;
    private readonly List<Label> _wrapLabels = [];
    private readonly List<FlowLayoutPanel> _wrapRows = [];
    private Settings _shown = new();
    private bool _syncing;
    private int _lastViewportWidth = -1;
    private readonly HotkeyBinding _displayHotkey, _cycleModeHotkey, _quickPanelHotkey;
    private readonly HotkeyBinding[] _hotkeyBindings;

    internal const int ProgramsMaxWidth = 330;
    internal const int UpdateProgressMaxWidth = 420;

    internal readonly CheckBox Pill, Startup, AutoCool, AutoOn, AutoRefreshRate, History, CheckUpdates, UpdateBeta;
    internal readonly Label UpdateStatus, RefreshRateStatus;
    internal readonly UpdateProgressBar UpdateProgress;
    internal readonly Button CheckNow, UpdateNow;
    internal readonly ComboBox OnBattery, OnAc, ProgramName, ProgramMode;
    internal readonly ListBox Programs;
    internal readonly Button ProgramAdd, ProgramRemove, ProgramMoveUp, ProgramMoveDown;
    internal readonly NumericUpDown AlertCelsius, AlertSeconds;
    internal readonly TextBox Hotkey, CycleModeHotkey, QuickPanelHotkey;
    internal readonly Button HotkeyApply, CycleModeHotkeyApply, QuickPanelHotkeyApply;
    internal readonly Label HotkeyStatus, CycleModeHotkeyStatus, QuickPanelHotkeyStatus;
    internal Font HeaderFont => _fonts.Get(Theme.FontRole.Header);
    internal FlowLayoutPanel ListPanel => _list;
    internal IReadOnlyList<FlowLayoutPanel> WrapRows => _wrapRows;

    /// <param name="change">Aplica uma mudança nas configurações; devolve a mensagem de erro, ou null.</param>
    /// <param name="setStartup">Liga/desliga a Run key (não fica no settings.json).</param>
    /// <param name="installUpdate">Inicia o download e a instalação da atualização disponível.</param>
    /// <param name="checkUpdate">Dispara uma verificação manual de atualização ignorando o intervalo diário.</param>
    /// <param name="applyHotkey">Aplica uma mudança de atalho indicando qual ação foi acionada (permite tentar novamente um atalho não registrado).</param>
    public SettingsPage(
        Func<Func<Settings, Settings>, string?> change,
        Action<bool> setStartup,
        Action? installUpdate = null,
        Action? checkUpdate = null,
        Func<TrayApp.HotkeyAction, Func<Settings, Settings>, string?>? applyHotkey = null)
    {
        _change = change;
        _applyHotkey = applyHotkey;
        SuspendLayout();
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;

        _list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        Theme.ApplyDarkExplorer(_list);

        Label AddNote(string text)
        {
            var note = Theme.Note(text);
            _wrapLabels.Add(note);
            _list.Controls.Add(note);
            return note;
        }

        FlowLayoutPanel AddWrapRow(params Control[] controls)
        {
            var row = Theme.WrapRow(controls);
            _wrapRows.Add(row);
            _list.Controls.Add(row);
            return row;
        }

        _list.Controls.Add(Theme.Header("Pílula", _fonts));
        Pill = Theme.Check("Mostrar a pílula flutuante");
        Pill.CheckedChanged += (_, _) => Change(s => s with { ShowPill = Pill.Checked });
        _list.Controls.Add(Pill);
        AddNote("Some sozinha quando um app está em tela cheia. Arraste para mudar de borda.");

        _list.Controls.Add(Theme.Header("Atalhos globais", _fonts));

        HotkeyBinding AddHotkeyRow(
            TrayApp.HotkeyAction action,
            string caption,
            string accessibleName,
            Func<Settings, string> get,
            Func<Settings, string, Settings> set)
        {
            _list.Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(12, 6, 3, 0) });
            var input = new TextBox
            {
                Width = 200,
                BackColor = Theme.Raised,
                ForeColor = Theme.Fg,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(12, 4, 4, 3),
                AccessibleName = accessibleName,
            };
            var apply = Theme.Button("Usar este atalho");
            var status = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(640, 0),
                ForeColor = Theme.Muted,
                Margin = new Padding(12, 2, 3, 2),
                Visible = false,
            };
            var binding = new HotkeyBinding(action, input, apply, status, get, set);
            apply.Click += (_, _) => ApplyHotkeyBinding(binding);
            input.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { ApplyHotkeyBinding(binding); e.SuppressKeyPress = true; } };
            _list.Controls.Add(Theme.Row(input, apply));
            _wrapLabels.Add(status);
            _list.Controls.Add(status);
            return binding;
        }

        _displayHotkey = AddHotkeyRow(TrayApp.HotkeyAction.DisplayOff, "Desligar a tela", "Atalho para desligar a tela", s => s.Hotkey, (s, v) => s with { Hotkey = v });
        _cycleModeHotkey = AddHotkeyRow(TrayApp.HotkeyAction.CycleMode, "Alternar modo de energia", "Atalho para alternar modo de energia", s => s.CycleModeHotkey, (s, v) => s with { CycleModeHotkey = v });
        _quickPanelHotkey = AddHotkeyRow(TrayApp.HotkeyAction.QuickPanel, "Abrir/fechar painel rápido", "Atalho para abrir ou fechar o painel rápido", s => s.QuickPanelHotkey, (s, v) => s with { QuickPanelHotkey = v });
        _hotkeyBindings = [_displayHotkey, _cycleModeHotkey, _quickPanelHotkey];
        (Hotkey, HotkeyApply, HotkeyStatus) = (_displayHotkey.Input, _displayHotkey.Apply, _displayHotkey.Status);
        (CycleModeHotkey, CycleModeHotkeyApply, CycleModeHotkeyStatus) = (_cycleModeHotkey.Input, _cycleModeHotkey.Apply, _cycleModeHotkey.Status);
        (QuickPanelHotkey, QuickPanelHotkeyApply, QuickPanelHotkeyStatus) = (_quickPanelHotkey.Input, _quickPanelHotkey.Apply, _quickPanelHotkey.Status);
        AddNote("Ctrl, Alt, Shift ou Win + uma letra, número ou F1–F24. Exemplos: Ctrl+Alt+Shift+D, M ou P. Vazio desliga o atalho.");

        _list.Controls.Add(Theme.Header("Alerta de temperatura", _fonts));
        AlertCelsius = Theme.Number(60, 105);
        AlertCelsius.AccessibleName = "Temperatura limite do alerta em graus Celsius";
        AlertSeconds = Theme.Number(5, 600);
        AlertSeconds.AccessibleName = "Duração do alerta em segundos";
        AlertCelsius.ValueChanged += (_, _) => Change(s => s with { AlertCelsius = (double)AlertCelsius.Value });
        AlertSeconds.ValueChanged += (_, _) => Change(s => s with { AlertSeconds = (int)AlertSeconds.Value });
        AddWrapRow(Theme.Caption("Avisar acima de"), AlertCelsius, Theme.Caption("°C por"), AlertSeconds, Theme.Caption("segundos seguidos"));
        AutoCool = Theme.Check("No aviso, trocar sozinho para o modo Frio");
        AutoCool.CheckedChanged += (_, _) => Change(s => s with { AutoCool = AutoCool.Checked });
        _list.Controls.Add(AutoCool);

        _list.Controls.Add(Theme.Header("Modo automático", _fonts));
        AutoOn = Theme.Check("Trocar de modo sozinho");
        AutoOn.CheckedChanged += (_, _) => ChangeRules(r => r with { Enabled = AutoOn.Checked });
        _list.Controls.Add(AutoOn);
        OnBattery = ModeBox(true);
        OnBattery.AccessibleName = "Modo na bateria";
        OnAc = ModeBox(true);
        OnAc.AccessibleName = "Modo na tomada";
        OnBattery.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnBattery = ModeOf(OnBattery) });
        OnAc.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnAc = ModeOf(OnAc) });
        AddWrapRow(Theme.Caption("Na bateria:"), OnBattery, Theme.Caption("Na tomada:"), OnAc);
        Programs = new ListBox { Width = ProgramsMaxWidth, Height = 84, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(12, 6, 3, 3), AccessibleName = "Regras por programa" };
        Theme.ApplyDarkExplorer(Programs);
        Programs.SelectedIndexChanged += (_, _) => SyncProgramButtons();
        Programs.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                RemoveProgram();
            }
            else if (e.Alt && e.KeyCode == Keys.Up)
            {
                MoveProgram(-1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Down)
            {
                MoveProgram(1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        _list.Controls.Add(Programs);
        ProgramName = new ComboBox { Width = 150, BackColor = Theme.Raised, ForeColor = Theme.Fg, FlatStyle = FlatStyle.Flat, Margin = new Padding(12, 6, 4, 3), AccessibleName = "Nome do programa" };
        Theme.ApplyDarkComboBox(ProgramName);
        ProgramName.DropDown += (_, _) => FillRunning();
        ProgramName.TextChanged += (_, _) => SyncProgramButtons();
        ProgramName.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { AddProgram(); e.SuppressKeyPress = true; } };
        ProgramMode = ModeBox(false);
        ProgramMode.AccessibleName = "Modo para o programa";
        ProgramMode.SelectedIndex = 1; // Frio
        ProgramMode.SelectedIndexChanged += (_, _) => SyncProgramButtons();
        ProgramAdd = Theme.Button("Adicionar");
        ProgramAdd.Click += (_, _) => AddProgram();
        ProgramRemove = Theme.Button("Remover");
        ProgramRemove.Click += (_, _) => RemoveProgram();
        ProgramMoveUp = Theme.Button("Subir");
        ProgramMoveUp.AccessibleName = "Subir prioridade do programa";
        ProgramMoveUp.Click += (_, _) => MoveProgram(-1);
        ProgramMoveDown = Theme.Button("Descer");
        ProgramMoveDown.AccessibleName = "Descer prioridade do programa";
        ProgramMoveDown.Click += (_, _) => MoveProgram(1);
        AddWrapRow(ProgramName, Theme.Caption("→"), ProgramMode, ProgramAdd, ProgramRemove, ProgramMoveUp, ProgramMoveDown);
        AddNote("Programa aberto vence tomada/bateria; o primeiro da lista vale. Escreva o nome do .exe ou abra a lista para escolher um processo aberto. Trocar o modo à mão vale até as regras pedirem outro.");
        AutoRefreshRate = Theme.Check("Trocar taxa da tela automaticamente (60 Hz na bateria, máxima na tomada)");
        AutoRefreshRate.CheckedChanged += (_, _) => Change(s => s with { AutoRefreshRate = AutoRefreshRate.Checked });
        _list.Controls.Add(AutoRefreshRate);
        RefreshRateStatus = AddNote("Usa 60 Hz na bateria e a taxa máxima na tomada. Trocar à mão no painel rápido vale até a energia mudar.");

        _list.Controls.Add(Theme.Header("Histórico", _fonts));
        History = Theme.Check("Gravar o histórico (um minuto por linha, 30 dias)");
        History.CheckedChanged += (_, _) => Change(s => s with { History = History.Checked });
        _list.Controls.Add(History);
        AddNote("Arquivos CSV em %AppData%\\ThermoBook\\historico, um por dia. Abrem direto no Excel.");

        _list.Controls.Add(Theme.Header("Atualizações", _fonts));
        CheckUpdates = Theme.Check("Procurar versão nova ao abrir e uma vez por dia");
        CheckUpdates.CheckedChanged += (_, _) => Change(s => s with { CheckUpdates = CheckUpdates.Checked });
        UpdateBeta = Theme.Check("Receber também versões beta (pré-lançamento)");
        UpdateBeta.CheckedChanged += (_, _) => Change(s => s with { UpdateBeta = UpdateBeta.Checked });
        _list.Controls.AddRange([CheckUpdates, UpdateBeta]);
        UpdateStatus = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.Muted, Margin = new Padding(12, 4, 3, 2) };
        _wrapLabels.Add(UpdateStatus);
        UpdateProgress = new UpdateProgressBar
        {
            Width = UpdateProgressMaxWidth,
            Height = 3,
            Margin = new Padding(12, 2, 3, 4),
            Visible = false,
            AccessibleName = "Progresso do download da atualização",
        };
        CheckNow = Theme.Button("Verificar agora");
        CheckNow.Click += (_, _) => checkUpdate?.Invoke();
        UpdateNow = Theme.Button("Atualizar agora");
        UpdateNow.Click += (_, _) => installUpdate?.Invoke();
        _list.Controls.AddRange([UpdateStatus, UpdateProgress, Theme.Row(CheckNow, UpdateNow)]);
        AddNote("Só consulta a página de Releases do GitHub, sem enviar dado seu. Nada é baixado sem o seu clique; o instalador é conferido pelo SHA-256 da Release.");
        ShowUpdate(UpdateUiState.Idle());

        _list.Controls.Add(Theme.Header("Inicialização", _fonts));
        Startup = Theme.Check("Iniciar com o Windows");
        Startup.CheckedChanged += (_, _) => { if (!_syncing) setStartup(Startup.Checked); };
        _list.Controls.Add(Startup);

        _list.SizeChanged += (_, _) => UpdateWrap();
        VisibleChanged += (_, _) => { if (Visible) UpdateWrap(); };

        Controls.Add(_list);
        SyncProgramButtons();
        ResumeLayout();
        UpdateWrap();
    }

    /// <summary>Calcula a largura máxima de quebra de um rótulo dentro do viewport sem ativar rolagem horizontal.</summary>
    internal static int ComputeWrapWidth(int viewportWidth, int paddingHorizontal, int labelMarginHorizontal) =>
        Math.Max(120, viewportWidth - paddingHorizontal - labelMarginHorizontal);

    internal void UpdateWrap(bool force = false)
    {
        int viewportW = _list.ClientSize.Width > 0 ? _list.ClientSize.Width : ClientSize.Width;
        if (viewportW <= 0 || (!force && viewportW == _lastViewportWidth)) return;
        _lastViewportWidth = viewportW;

        _list.SuspendLayout();
        foreach (var label in _wrapLabels)
            label.MaximumSize = new Size(ComputeWrapWidth(viewportW, _list.Padding.Horizontal, label.Margin.Horizontal), 0);
        foreach (var row in _wrapRows)
            row.MaximumSize = new Size(ComputeWrapWidth(viewportW, _list.Padding.Horizontal, row.Margin.Horizontal), 0);
        Programs.Width = Math.Min(ProgramsMaxWidth, ComputeWrapWidth(viewportW, _list.Padding.Horizontal, Programs.Margin.Horizontal));
        UpdateProgress.Width = Math.Min(UpdateProgressMaxWidth, ComputeWrapWidth(viewportW, _list.Padding.Horizontal, UpdateProgress.Margin.Horizontal));
        _list.ResumeLayout(true);
    }

    public void RescaleDpi(int oldDpi, int newDpi)
    {
        if (!_fonts.Rescale(oldDpi, newDpi)) return;
        UpdateWrap(force: true);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _fonts.Dispose();
    }

    /// <summary>Mostra as configurações salvas sem disparar mudanças.</summary>
    public void Show(Settings s, bool startup)
    {
        _syncing = true;
        try
        {
            _shown = s;
            Pill.Checked = s.ShowPill;
            AutoCool.Checked = s.AutoCool;
            History.Checked = s.History;
            CheckUpdates.Checked = s.CheckUpdates;
            UpdateBeta.Checked = s.UpdateBeta;
            Startup.Checked = startup;
            var rules = s.Auto ?? AutoRules.Default;
            AutoOn.Checked = rules.Enabled;
            AutoRefreshRate.Checked = s.AutoRefreshRate;
            Select(OnBattery, rules.OnBattery);
            Select(OnAc, rules.OnAc);
            Programs.Items.Clear();
            foreach (var p in rules.Programs ?? []) Programs.Items.Add($"{p.Process} → {p.Mode}");
            AlertCelsius.Value = Math.Clamp((decimal)s.AlertCelsius, AlertCelsius.Minimum, AlertCelsius.Maximum);
            AlertSeconds.Value = Math.Clamp(s.AlertSeconds, AlertSeconds.Minimum, AlertSeconds.Maximum);
            foreach (var binding in _hotkeyBindings)
            {
                if (!binding.Input.Focused)
                {
                    binding.Input.Text = binding.Get(s) ?? "";
                    if (binding.HasError)
                        SetHotkeyStatus(binding, "", isError: false);
                }
            }
            SyncProgramButtons();
        }
        finally { _syncing = false; }
    }

    /// <summary>Atualiza a nota de status da taxa de atualização conforme o monitor atual.</summary>
    public void ShowRefreshRate(RefreshRateInfo? info) =>
        RefreshRateStatus.Text = FormatRefreshRateStatus(info);

    internal static string FormatRefreshRateStatus(RefreshRateInfo? info)
    {
        if (info is not { } rates)
            return "Não foi possível ler a taxa de atualização do monitor atual.";
        if (!rates.CanToggle)
            return $"O monitor atual só suporta {rates.CurrentHz} Hz nesta resolução; nenhuma troca será feita.";
        return $"Monitor atual: {rates.CurrentHz} Hz (alterna entre {rates.LowHz} Hz na bateria e {rates.HighHz} Hz na tomada). Trocar à mão no painel rápido vale até a energia mudar.";
    }

    /// <summary>Mostra o estado atual da verificação/download de atualização e ajusta os botões inline.</summary>
    public void ShowUpdate(UpdateUiState state, bool installing = false)
    {
        switch (state.Kind)
        {
            case UpdateUiKind.Disabled:
                UpdateStatus.Text = "Verificação automática desativada.";
                UpdateStatus.ForeColor = Theme.Muted;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = false;
                UpdateNow.Enabled = false;
                break;

            case UpdateUiKind.Idle:
                UpdateStatus.Text = "Ainda não verificado.";
                UpdateStatus.ForeColor = Theme.Muted;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = false;
                UpdateNow.Enabled = false;
                break;

            case UpdateUiKind.Checking:
                UpdateStatus.Text = "Verificando atualizações...";
                UpdateStatus.ForeColor = Theme.Muted;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = false;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = false;
                UpdateNow.Enabled = false;
                break;

            case UpdateUiKind.UpToDate:
                UpdateStatus.Text = FormatUpToDate(state.CurrentVersion, state.CheckedAt);
                UpdateStatus.ForeColor = Theme.Muted;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = false;
                UpdateNow.Enabled = false;
                break;

            case UpdateUiKind.Available:
                UpdateStatus.Text = state.Info is { } available
                    ? $"Versão {available.Version} disponível."
                    : "Nova versão disponível.";
                UpdateStatus.ForeColor = Theme.Accent;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = true;
                UpdateNow.Enabled = !installing;
                break;

            case UpdateUiKind.CheckFailed:
                UpdateStatus.Text = string.IsNullOrWhiteSpace(state.Error)
                    ? "Não foi possível verificar atualizações."
                    : state.Error;
                UpdateStatus.ForeColor = Theme.TempHot;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Tentar novamente";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = state.Info is not null;
                UpdateNow.Enabled = state.Info is not null && !installing;
                break;

            case UpdateUiKind.Downloading:
                int pct = Math.Clamp(state.ProgressPercent ?? 0, 0, 100);
                UpdateStatus.Text = state.Info is { } downloading
                    ? $"Versão {downloading.Version} disponível · Baixando atualização... {pct}%"
                    : $"Baixando atualização... {pct}%";
                UpdateStatus.ForeColor = Theme.Accent;
                UpdateProgress.Percent = pct;
                UpdateProgress.Visible = true;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = false;
                UpdateNow.Text = $"Baixando {pct}%...";
                UpdateNow.Visible = true;
                UpdateNow.Enabled = false;
                break;

            case UpdateUiKind.InstallFailed:
                UpdateStatus.Text = string.IsNullOrWhiteSpace(state.Error)
                    ? "Não foi possível instalar a atualização."
                    : state.Error;
                UpdateStatus.ForeColor = Theme.TempHot;
                UpdateProgress.Visible = false;
                UpdateProgress.Percent = 0;
                CheckNow.Text = "Verificar agora";
                CheckNow.Enabled = !installing;
                UpdateNow.Text = "Atualizar agora";
                UpdateNow.Visible = state.Info is not null;
                UpdateNow.Enabled = state.Info is not null && !installing;
                break;
        }
    }

    private static string FormatUpToDate(string? currentVersion, DateTime? checkedAt)
    {
        string? cleanVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? null
            : AppVersion.Parse(currentVersion)?.ToString() ?? currentVersion.Trim();
        string baseText = cleanVersion is not null
            ? $"Versão {cleanVersion} está em dia"
            : "Você está na versão mais recente";
        if (checkedAt is not { } at) return baseText + ".";
        string when = at.Date == DateTime.Today
            ? $"verificado às {at:HH:mm}"
            : $"verificado em {at:dd/MM} às {at:HH:mm}";
        return $"{baseText} ({when}).";
    }

    /// <summary>Barra de progresso fina (3 px) em <see cref="Theme.Accent"/> sobre trilho escuro para o download inline.</summary>
    internal sealed class UpdateProgressBar : Control
    {
        private int _percent;

        public UpdateProgressBar()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Percent
        {
            get => _percent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (_percent == clamped) return;
                _percent = clamped;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new UpdateProgressBarAccessibleObject(this);

        protected override void OnPaint(PaintEventArgs e)
        {
            using var track = new SolidBrush(Theme.Border);
            e.Graphics.FillRectangle(track, ClientRectangle);
            if (_percent <= 0 || Width <= 0 || Height <= 0) return;
            int fillWidth = (int)Math.Round(Width * (_percent / 100.0));
            if (fillWidth <= 0) return;
            using var fill = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(fill, new Rectangle(0, 0, fillWidth, Height));
        }

        private sealed class UpdateProgressBarAccessibleObject(UpdateProgressBar owner) : ControlAccessibleObject(owner)
        {
            public override string? Value => $"{owner._percent}%";
        }
    }

    private void Change(Func<Settings, Settings> edit)
    {
        if (!_syncing) _change(edit);
    }

    private void ChangeRules(Func<AutoRules, AutoRules> edit) => Change(s => s with { Auto = edit(s.Auto ?? AutoRules.Default) });

    /// <summary>Caixa de modos; com <paramref name="none"/>, o primeiro item é "(nenhum)" (sem regra).</summary>
    private static ComboBox ModeBox(bool none)
    {
        var box = Theme.Combo(110);
        if (none) box.Items.Add("(nenhum)");
        foreach (var m in PowerService.Modes) box.Items.Add(m.Name);
        return box;
    }

    private static string? ModeOf(ComboBox box) => box.SelectedIndex <= 0 && box.Items[0] is "(nenhum)" ? null : (string?)box.SelectedItem;

    private static void Select(ComboBox box, string? mode) =>
        box.SelectedIndex = mode is null ? 0 : Math.Max(0, box.Items.IndexOf(mode));

    internal void SyncProgramButtons()
    {
        int index = Programs.SelectedIndex;
        int count = Programs.Items.Count;
        ProgramAdd.Enabled = ProgramName.Text.Trim().Length > 0 && ProgramMode.SelectedItem is string;
        ProgramRemove.Enabled = index >= 0 && index < count;
        ProgramMoveUp.Enabled = index > 0 && index < count;
        ProgramMoveDown.Enabled = index >= 0 && index < count - 1;
    }

    internal void AddProgram()
    {
        string name = ProgramName.Text.Trim();
        if (name.Length == 0 || ProgramMode.SelectedItem is not string mode) return;
        ChangeRules(r =>
        {
            var list = new List<ProgramRule>(r.Programs ?? []);
            int existing = list.FindIndex(p => SameProcess(p.Process, name));
            var updated = new ProgramRule(name, mode);
            if (existing >= 0)
            {
                list[existing] = updated;
                for (int i = list.Count - 1; i > existing; i--)
                    if (SameProcess(list[i].Process, name))
                        list.RemoveAt(i);
            }
            else
            {
                list.Add(updated);
            }
            return r with { Programs = list };
        });
        ProgramName.Text = "";
        SyncProgramButtons();
    }

    internal void RemoveProgram()
    {
        int i = Programs.SelectedIndex;
        if (i < 0) return;
        ChangeRules(r => r with { Programs = (r.Programs ?? []).Where((_, k) => k != i).ToList() });
        if (Programs.Items.Count > 0) Programs.SelectedIndex = Math.Min(i, Programs.Items.Count - 1);
        SyncProgramButtons();
    }

    internal void MoveProgram(int delta)
    {
        if (delta == 0) return;
        int from = Programs.SelectedIndex;
        int to = from + delta;
        if (from < 0 || to < 0 || to >= Programs.Items.Count) return;

        ChangeRules(r =>
        {
            var list = new List<ProgramRule>(r.Programs ?? []);
            if (from < 0 || from >= list.Count || to < 0 || to >= list.Count) return r;
            (list[from], list[to]) = (list[to], list[from]);
            return r with { Programs = list };
        });

        if (to >= 0 && to < Programs.Items.Count)
            Programs.SelectedIndex = to;
        SyncProgramButtons();
    }

    private static bool SameProcess(string a, string b) =>
        string.Equals(a.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), b.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);

    /// <summary>Preenche a lista com os processos abertos (uma vez, ao abrir a lista; não é consulta de sensor).</summary>
    internal void FillRunning() => FillRunning(ReadRunningProcessNames);

    internal void FillRunning(Func<IEnumerable<string>> enumerateProcesses)
    {
        try
        {
            var names = enumerateProcesses()
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            ProgramName.Items.Clear();
            ProgramName.Items.AddRange(names);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static List<string> ReadRunningProcessNames() =>
        ProcessSnapshotReader.Shared.ReadProcessNames();

    private sealed class HotkeyBinding(
        TrayApp.HotkeyAction action,
        TextBox input,
        Button apply,
        Label status,
        Func<Settings, string> get,
        Func<Settings, string, Settings> set)
    {
        public TrayApp.HotkeyAction Action { get; } = action;
        public TextBox Input { get; } = input;
        public Button Apply { get; } = apply;
        public Label Status { get; } = status;
        public Func<Settings, string> Get { get; } = get;
        public Func<Settings, string, Settings> Set { get; } = set;
        public bool HasError { get; set; }
    }

    private static void SetHotkeyStatus(HotkeyBinding binding, string text, bool isError)
    {
        binding.HasError = isError;
        binding.Status.Text = text;
        binding.Status.ForeColor = isError ? Theme.TempHot : Theme.Muted;
        binding.Status.Visible = text.Length > 0;
    }

    private void ApplyHotkeyBinding(HotkeyBinding binding)
    {
        string text = binding.Input.Text.Trim();
        if (text.Length > 0 && !HotkeyService.TryParse(text, out _, out _))
        {
            SetHotkeyStatus(binding, "Atalho inválido.", isError: true);
            return;
        }
        string? error = _applyHotkey is not null
            ? _applyHotkey(binding.Action, s => binding.Set(s, text))
            : _change(s => binding.Set(s, text));
        if (error is not null)
            SetHotkeyStatus(binding, error, isError: true);
        else
            SetHotkeyStatus(binding, text.Length == 0 ? "Atalho desligado." : "Atalho registrado.", isError: false);
        binding.Input.Text = binding.Get(_shown) ?? ""; // o que ficou valendo (o anterior, se o novo falhou)
    }

    internal void ApplyHotkey() => ApplyHotkeyBinding(_displayHotkey);

    internal void ApplyCycleModeHotkey() => ApplyHotkeyBinding(_cycleModeHotkey);

    internal void ApplyQuickPanelHotkey() => ApplyHotkeyBinding(_quickPanelHotkey);
}
