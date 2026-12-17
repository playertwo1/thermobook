using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Aba Configurações: pílula, atalho, alerta e iniciar com o Windows. Não guarda estado: cada mudança vai para o TrayApp,
/// que salva e devolve o resultado por <see cref="Show"/> (o mesmo caminho do menu da bandeja).
/// </summary>
internal sealed class SettingsPage : UserControl
{
    private readonly Func<Func<Settings, Settings>, string?> _change;
    private Settings _shown = new();
    private bool _syncing;

    internal readonly CheckBox Pill, Startup, AutoCool, AutoOn, History, CheckUpdates, UpdateBeta;
    internal readonly Label UpdateStatus;
    internal readonly UpdateProgressBar UpdateProgress;
    internal readonly Button CheckNow, UpdateNow;
    internal readonly ComboBox OnBattery, OnAc, ProgramName, ProgramMode;
    internal readonly ListBox Programs;
    internal readonly Button ProgramAdd, ProgramRemove;
    internal readonly NumericUpDown AlertCelsius, AlertSeconds;
    internal readonly TextBox Hotkey;
    internal readonly Button HotkeyApply;
    internal readonly Label HotkeyStatus;

    /// <param name="change">Aplica uma mudança nas configurações; devolve a mensagem de erro, ou null.</param>
    /// <param name="setStartup">Liga/desliga a Run key (não fica no settings.json).</param>
    /// <param name="installUpdate">Inicia o download e a instalação da atualização disponível.</param>
    /// <param name="checkUpdate">Dispara uma verificação manual de atualização ignorando o intervalo diário.</param>
    public SettingsPage(Func<Func<Settings, Settings>, string?> change, Action<bool> setStartup, Action? installUpdate = null, Action? checkUpdate = null)
    {
        _change = change;
        SuspendLayout();
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;

        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        Theme.ApplyDarkExplorer(list);

        list.Controls.Add(Theme.Header("Pílula"));
        Pill = Theme.Check("Mostrar a pílula flutuante");
        Pill.CheckedChanged += (_, _) => Change(s => s with { ShowPill = Pill.Checked });
        list.Controls.Add(Pill);
        list.Controls.Add(Theme.Note("Some sozinha quando um app está em tela cheia. Arraste para mudar de borda."));

        list.Controls.Add(Theme.Header("Atalho para desligar a tela"));
        Hotkey = new TextBox { Width = 200, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(12, 6, 4, 3), AccessibleName = "Atalho para desligar a tela" };
        HotkeyApply = Theme.Button("Usar este atalho");
        HotkeyApply.Click += (_, _) => ApplyHotkey();
        Hotkey.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { ApplyHotkey(); e.SuppressKeyPress = true; } };
        HotkeyStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(8, 10, 3, 0) };
        var hotkeyRow = Theme.Row(Hotkey, HotkeyApply, HotkeyStatus);
        list.Controls.Add(hotkeyRow);
        list.Controls.Add(Theme.Note("Ctrl, Alt, Shift ou Win + uma letra, número ou F1–F24. Exemplo: Ctrl+Alt+Shift+D. Vazio desliga o atalho."));

        list.Controls.Add(Theme.Header("Alerta de temperatura"));
        AlertCelsius = Theme.Number(60, 105);
        AlertCelsius.AccessibleName = "Temperatura limite do alerta em graus Celsius";
        AlertSeconds = Theme.Number(5, 600);
        AlertSeconds.AccessibleName = "Duração do alerta em segundos";
        AlertCelsius.ValueChanged += (_, _) => Change(s => s with { AlertCelsius = (double)AlertCelsius.Value });
        AlertSeconds.ValueChanged += (_, _) => Change(s => s with { AlertSeconds = (int)AlertSeconds.Value });
        list.Controls.Add(Theme.Row(Theme.Caption("Avisar acima de"), AlertCelsius, Theme.Caption("°C por"), AlertSeconds, Theme.Caption("segundos seguidos")));
        AutoCool = Theme.Check("No aviso, trocar sozinho para o modo Frio");
        AutoCool.CheckedChanged += (_, _) => Change(s => s with { AutoCool = AutoCool.Checked });
        list.Controls.Add(AutoCool);

        list.Controls.Add(Theme.Header("Modo automático"));
        AutoOn = Theme.Check("Trocar de modo sozinho");
        AutoOn.CheckedChanged += (_, _) => ChangeRules(r => r with { Enabled = AutoOn.Checked });
        list.Controls.Add(AutoOn);
        OnBattery = ModeBox(true);
        OnBattery.AccessibleName = "Modo na bateria";
        OnAc = ModeBox(true);
        OnAc.AccessibleName = "Modo na tomada";
        OnBattery.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnBattery = ModeOf(OnBattery) });
        OnAc.SelectedIndexChanged += (_, _) => ChangeRules(r => r with { OnAc = ModeOf(OnAc) });
        list.Controls.Add(Theme.Row(Theme.Caption("Na bateria:"), OnBattery, Theme.Caption("Na tomada:"), OnAc));
        Programs = new ListBox { Width = 330, Height = 84, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(12, 6, 3, 3), AccessibleName = "Regras por programa" };
        Theme.ApplyDarkExplorer(Programs);
        Programs.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) RemoveProgram(); };
        list.Controls.Add(Programs);
        ProgramName = new ComboBox { Width = 150, BackColor = Theme.Raised, ForeColor = Theme.Fg, FlatStyle = FlatStyle.Flat, Margin = new Padding(12, 6, 4, 3), AccessibleName = "Nome do programa" };
        Theme.ApplyDarkComboBox(ProgramName);
        ProgramName.DropDown += (_, _) => FillRunning();
        ProgramMode = ModeBox(false);
        ProgramMode.AccessibleName = "Modo para o programa";
        ProgramMode.SelectedIndex = 1; // Frio
        ProgramAdd = Theme.Button("Adicionar");
        ProgramAdd.Click += (_, _) => AddProgram();
        ProgramRemove = Theme.Button("Remover");
        ProgramRemove.Click += (_, _) => RemoveProgram();
        list.Controls.Add(Theme.Row(ProgramName, Theme.Caption("→"), ProgramMode, ProgramAdd, ProgramRemove));
        list.Controls.Add(Theme.Note("Programa aberto vence tomada/bateria; o primeiro da lista vale. Escreva o nome do .exe ou abra a lista para escolher um processo aberto. Trocar o modo à mão vale até as regras pedirem outro."));

        list.Controls.Add(Theme.Header("Histórico"));
        History = Theme.Check("Gravar o histórico (um minuto por linha, 30 dias)");
        History.CheckedChanged += (_, _) => Change(s => s with { History = History.Checked });
        list.Controls.Add(History);
        list.Controls.Add(Theme.Note("Arquivos CSV em %AppData%\\ThermoBook\\historico, um por dia. Abrem direto no Excel."));

        list.Controls.Add(Theme.Header("Atualizações"));
        CheckUpdates = Theme.Check("Procurar versão nova ao abrir e uma vez por dia");
        CheckUpdates.CheckedChanged += (_, _) => Change(s => s with { CheckUpdates = CheckUpdates.Checked });
        UpdateBeta = Theme.Check("Receber também versões beta (pré-lançamento)");
        UpdateBeta.CheckedChanged += (_, _) => Change(s => s with { UpdateBeta = UpdateBeta.Checked });
        list.Controls.AddRange([CheckUpdates, UpdateBeta]);
        UpdateStatus = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.Muted, Margin = new Padding(12, 4, 3, 2) };
        UpdateProgress = new UpdateProgressBar
        {
            Width = 420,
            Height = 3,
            Margin = new Padding(12, 2, 3, 4),
            Visible = false,
            AccessibleName = "Progresso do download da atualização",
        };
        CheckNow = Theme.Button("Verificar agora");
        CheckNow.Click += (_, _) => checkUpdate?.Invoke();
        UpdateNow = Theme.Button("Atualizar agora");
        UpdateNow.Click += (_, _) => installUpdate?.Invoke();
        list.Controls.AddRange([UpdateStatus, UpdateProgress, Theme.Row(CheckNow, UpdateNow)]);
        list.Controls.Add(Theme.Note("Só consulta a página de Releases do GitHub, sem enviar dado seu. Nada é baixado sem o seu clique; o instalador é conferido pelo SHA-256 da Release."));
        ShowUpdate(UpdateUiState.Idle());

        list.Controls.Add(Theme.Header("Inicialização"));
        Startup = Theme.Check("Iniciar com o Windows");
        Startup.CheckedChanged += (_, _) => { if (!_syncing) setStartup(Startup.Checked); };
        list.Controls.Add(Startup);

        Controls.Add(list);
        ResumeLayout();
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
            Select(OnBattery, rules.OnBattery);
            Select(OnAc, rules.OnAc);
            Programs.Items.Clear();
            foreach (var p in rules.Programs ?? []) Programs.Items.Add($"{p.Process} → {p.Mode}");
            AlertCelsius.Value = Math.Clamp((decimal)s.AlertCelsius, AlertCelsius.Minimum, AlertCelsius.Maximum);
            AlertSeconds.Value = Math.Clamp(s.AlertSeconds, AlertSeconds.Minimum, AlertSeconds.Maximum);
            if (!Hotkey.Focused) Hotkey.Text = s.Hotkey;
        }
        finally { _syncing = false; }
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

    internal void AddProgram()
    {
        string name = ProgramName.Text.Trim();
        if (name.Length == 0 || ProgramMode.SelectedItem is not string mode) return;
        ChangeRules(r =>
        {
            var list = (r.Programs ?? []).Where(p => !SameProcess(p.Process, name)).ToList();
            list.Add(new(name, mode));
            return r with { Programs = list };
        });
        ProgramName.Text = "";
    }

    internal void RemoveProgram()
    {
        int i = Programs.SelectedIndex;
        if (i < 0) return;
        ChangeRules(r => r with { Programs = (r.Programs ?? []).Where((_, k) => k != i).ToList() });
        if (Programs.Items.Count > 0) Programs.SelectedIndex = Math.Min(i, Programs.Items.Count - 1);
    }

    private static bool SameProcess(string a, string b) =>
        string.Equals(a.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), b.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);

    /// <summary>Preenche a lista com os processos abertos (uma vez, ao abrir a lista; não é consulta de sensor).</summary>
    private void FillRunning()
    {
        var processes = System.Diagnostics.Process.GetProcesses();
        try
        {
            var names = processes.Select(p => p.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            ProgramName.Items.Clear();
            ProgramName.Items.AddRange(names);
        }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    internal void ApplyHotkey()
    {
        string text = Hotkey.Text.Trim();
        if (text.Length > 0 && !HotkeyService.TryParse(text, out _, out _))
        {
            HotkeyStatus.Text = "Atalho inválido.";
            return;
        }
        string? error = _change(s => s with { Hotkey = text });
        HotkeyStatus.Text = error ?? (text.Length == 0 ? "Atalho desligado." : "Atalho registrado.");
        Hotkey.Text = _shown.Hotkey; // o que ficou valendo (o anterior, se o novo falhou)
    }
}
