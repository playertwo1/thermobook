using System.Globalization;

namespace ThermoBook.Services;

/// <summary>Valores em tomada (AC) e bateria (DC).</summary>
internal sealed record PairValue(uint Ac, uint Dc);

/// <summary>Tipo de item exibido nos menus de modo segundo plano (bandeja e painel rápido).</summary>
internal enum BackgroundMenuItemKind
{
    Status,
    Separator,
    Extend,
    Preset,
    CustomTimer,
    KeepScreenOn,
    Off,
}

/// <summary>Descrição imutável de um item de menu do modo segundo plano compartilhada entre bandeja e painel rápido.</summary>
internal sealed record BackgroundMenuEntry(
    BackgroundMenuItemKind Kind,
    string Text = "",
    bool Enabled = true,
    bool Checked = false,
    TimeSpan? Duration = null);

/// <summary>
/// Modo segundo plano: tampa fechada e inatividade não suspendem o PC. Guarda o que havia antes (por plano)
/// e devolve exatamente isso ao desligar. A lógica é pura: leitura, gravação e salvamento vêm de fora.
/// </summary>
internal static class BackgroundMode
{
    public delegate (uint Ac, uint Dc)? ReadFn(Guid plan, Guid sub, Guid setting);
    public delegate bool WriteFn(Guid plan, Guid sub, Guid setting, uint ac, uint dc);

    public static readonly (string Key, Guid Sub, Guid Setting)[] Items =
    [
        ("lid", PowerService.SubButtons, PowerService.LidAction),
        ("standby", PowerService.SubSleep, PowerService.StandbyIdle),
        ("hibernate", PowerService.SubSleep, PowerService.HibernateIdle),
    ];

    public static readonly (string Label, TimeSpan? Duration)[] Presets =
    [
        ("30 min", TimeSpan.FromMinutes(30)),
        ("1 hora", TimeSpan.FromHours(1)),
        ("2 horas", TimeSpan.FromHours(2)),
        ("Indefinido", null),
    ];

    public static readonly (string Label, TimeSpan Duration)[] Extensions =
    [
        ("+30 min", TimeSpan.FromMinutes(30)),
        ("+1 hora", TimeSpan.FromHours(1)),
    ];

    public static bool IsOn(Settings s) => s.BackgroundPlans is { Count: > 0 };

    public static bool IsAutoLease(Settings s) => IsOn(s) && s.BackgroundIsAutoLease;

    public static bool IsExpired(Settings s, DateTime? nowUtc = null) =>
        IsOn(s) && s.BackgroundUntilUtc is { } until && ToUtc(nowUtc ?? DateTime.UtcNow) >= ToUtc(until);

    public static TimeSpan? Remaining(Settings s, DateTime? nowUtc = null) =>
        IsOn(s) ? Remaining(s.BackgroundUntilUtc, nowUtc) : null;

    public static TimeSpan? Remaining(DateTime? untilUtc, DateTime? nowUtc = null)
    {
        if (untilUtc is not { } until) return null;
        var diff = ToUtc(until) - ToUtc(nowUtc ?? DateTime.UtcNow);
        return diff <= TimeSpan.Zero ? TimeSpan.Zero : diff;
    }

    /// <summary>Formata o tempo restante de forma compacta (ex.: "1h 30m", "2h", "30 min", "&lt; 1 min").</summary>
    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "0 min";
        if (remaining < TimeSpan.FromMinutes(1)) return "< 1 min";
        int totalMinutes = (int)Math.Ceiling(remaining.TotalMinutes);
        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        if (hours == 0) return $"{minutes} min";
        return minutes == 0 ? $"{hours}h" : $"{hours}h {minutes:00}m";
    }

    /// <summary>Formata o horário local de término no padrão 24h (ex.: "15:30").</summary>
    public static string FormatLocalEndTime(DateTime untilUtc, TimeZoneInfo? timeZone = null)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(ToUtc(untilUtc), timeZone ?? TimeZoneInfo.Local);
        return local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Converte um horário local 24h escolhido pelo usuário (ex.: 18:30) para o próximo instante UTC correspondente.
    /// Se o horário já passou (ou é igual ao instante atual) no dia local de <paramref name="nowUtc"/>, avança para o dia seguinte.
    /// Em transições de horário de verão, avança horários inexistentes até o primeiro instante válido e escolhe a ocorrência
    /// futura mais cedo em horários ambíguos.
    /// </summary>
    public static DateTime ResolveClockTargetUtc(TimeOnly targetLocal, DateTime nowUtc, TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var utcNow = ToUtc(nowUtc);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
        var todayCandidate = localNow.Date.Add(targetLocal.ToTimeSpan());

        if (TryResolveLocalCandidateUtc(todayCandidate, utcNow, tz, out var resolvedUtc))
            return resolvedUtc;

        var tomorrowCandidate = todayCandidate.AddDays(1);
        if (TryResolveLocalCandidateUtc(tomorrowCandidate, utcNow, tz, out resolvedUtc))
            return resolvedUtc;

        var fallback = DateTime.SpecifyKind(todayCandidate.AddDays(2), DateTimeKind.Unspecified);
        while (tz.IsInvalidTime(fallback))
            fallback = fallback.AddMinutes(1);
        return TimeZoneInfo.ConvertTimeToUtc(fallback, tz);
    }

    private static bool TryResolveLocalCandidateUtc(DateTime localDateTime, DateTime utcNow, TimeZoneInfo tz, out DateTime resolvedUtc)
    {
        var unspecified = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
        while (tz.IsInvalidTime(unspecified))
            unspecified = unspecified.AddMinutes(1);

        if (tz.IsAmbiguousTime(unspecified))
        {
            DateTime? earliest = null;
            foreach (var offset in tz.GetAmbiguousTimeOffsets(unspecified))
            {
                var candidateUtc = new DateTimeOffset(unspecified, offset).UtcDateTime;
                if (candidateUtc > utcNow && (earliest is null || candidateUtc < earliest.Value))
                    earliest = candidateUtc;
            }

            if (earliest is { } found)
            {
                resolvedUtc = found;
                return true;
            }

            resolvedUtc = default;
            return false;
        }

        var convertedUtc = TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
        if (convertedUtc > utcNow)
        {
            resolvedUtc = convertedUtc;
            return true;
        }

        resolvedUtc = default;
        return false;
    }

    /// <summary>Formata o tooltip dinâmico do botão de segundo plano com estado, horário local de término e dica do menu.</summary>
    public static string FormatToolTip(
        bool isOn,
        DateTime? untilUtc,
        DateTime? nowUtc = null,
        TimeZoneInfo? timeZone = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null)
    {
        if (!isOn)
            return "Segundo plano desligado. Tampa fechada e inatividade não suspendem o PC quando ativo.\nClique para escolher a duração.";

        string extras = FormatActiveExtras(keepScreenOn, isAutoProcessLease, autoProcessName);
        if (untilUtc is not { } until)
            return $"Segundo plano ligado ({(isAutoProcessLease ? FormatAutoLeaseLabel(autoProcessName) : "indefinido")}){extras}. Tampa fechada e inatividade não suspendem o PC.\nClique para abrir as opções ou desligar.";
        var rem = Remaining(until, nowUtc) ?? TimeSpan.Zero;
        string remText = FormatRemaining(rem);
        string restPrefix = remText is "1 min" or "< 1 min" ? "resta" : "restam";
        string endTime = FormatLocalEndTime(until, timeZone);
        return $"Segundo plano ligado até {endTime} ({restPrefix} {remText}){extras}. Tampa fechada e inatividade não suspendem o PC.\nClique para estender, trocar ou desligar.";
    }

    private static string FormatAutoLeaseLabel(string? processName) =>
        string.IsNullOrWhiteSpace(processName) ? "automático" : $"automático: {processName}";

    private static string FormatActiveExtras(bool keepScreenOn, bool isAutoProcessLease, string? autoProcessName)
    {
        if (!keepScreenOn) return "";
        return " · tela ligada";
    }

    /// <summary>Formata a linha de status do menu de segundo plano quando há prazo definido.</summary>
    internal static string FormatMenuStatusText(DateTime untilUtc, DateTime? nowUtc = null, TimeZoneInfo? timeZone = null, bool keepScreenOn = false)
    {
        var rem = Remaining(untilUtc, nowUtc) ?? TimeSpan.Zero;
        string screenSuffix = keepScreenOn ? " · tela ligada" : "";
        return $"Ativo até {FormatLocalEndTime(untilUtc, timeZone)} ({FormatRemaining(rem)}){screenSuffix}";
    }

    internal static string FormatAutoLeaseStatusText(string? autoProcessName, bool keepScreenOn = false) =>
        $"Ativo · {FormatAutoLeaseLabel(autoProcessName)}{(keepScreenOn ? " · tela ligada" : "")}";

    internal static string FormatIndefiniteStatusText(bool keepScreenOn = false) =>
        $"Ativo · Indefinido{(keepScreenOn ? " · tela ligada" : "")}";

    /// <summary>Monta a lista coerente de itens do menu de segundo plano para a bandeja e o painel rápido.</summary>
    public static IReadOnlyList<BackgroundMenuEntry> BuildMenuEntries(
        bool isOn,
        DateTime? untilUtc,
        DateTime? nowUtc = null,
        bool includeOffWhenInactive = false,
        TimeZoneInfo? timeZone = null,
        bool keepScreenOn = false,
        bool includeKeepScreenOn = false,
        bool includeCustomTimer = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null)
    {
        var entries = new List<BackgroundMenuEntry>();
        if (!isOn)
        {
            if (includeOffWhenInactive)
            {
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Off, "Desligado", Enabled: true, Checked: true));
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));
            }
            foreach (var (label, duration) in Presets)
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Preset, label, Enabled: true, Checked: false, Duration: duration));
            if (includeCustomTimer)
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.CustomTimer, "Personalizado / Até horário...", Enabled: true, Checked: false));
            if (includeKeepScreenOn)
            {
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.KeepScreenOn, "Manter tela ligada", Enabled: true, Checked: keepScreenOn));
            }
            return entries;
        }

        bool isTimed = untilUtc is not null;
        if (untilUtc is { } until)
        {
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Status, FormatMenuStatusText(until, nowUtc, timeZone, keepScreenOn), Enabled: false, Checked: true));
        }
        else if (isAutoProcessLease)
        {
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Status, FormatAutoLeaseStatusText(autoProcessName, keepScreenOn), Enabled: false, Checked: true));
        }
        else
        {
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Status, FormatIndefiniteStatusText(keepScreenOn), Enabled: false, Checked: false));
        }

        entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));

        if (isTimed)
        {
            foreach (var (label, extra) in Extensions)
                entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Extend, label, Enabled: true, Checked: false, Duration: extra));
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));
        }

        foreach (var (label, duration) in Presets)
        {
            bool isChecked = !isTimed && !isAutoProcessLease && duration is null;
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Preset, label, Enabled: true, Checked: isChecked, Duration: duration));
        }
        if (includeCustomTimer)
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.CustomTimer, "Personalizado / Até horário...", Enabled: true, Checked: false));

        if (includeKeepScreenOn)
        {
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));
            entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.KeepScreenOn, "Manter tela ligada", Enabled: true, Checked: keepScreenOn));
        }

        entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Separator));
        entries.Add(new BackgroundMenuEntry(BackgroundMenuItemKind.Off, "Desligar", Enabled: true, Checked: false));
        return entries;
    }

    internal static DateTime ToUtc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Unspecified => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
        _ => dt.ToUniversalTime(),
    };

    /// <summary>Liga no plano (por tempo determinado ou indefinido). O snapshot é salvo ANTES de gravar e nunca é sobrescrito se o plano já tem um.</summary>
    public static Settings Enable(Settings s, Guid plan, ReadFn read, WriteFn write, Action<Settings> save,
        TimeSpan? duration = null, DateTime? nowUtc = null, Action? commit = null, bool isAutoLease = false)
    {
        DateTime? untilUtc = duration is { } d ? ToUtc(nowUtc ?? DateTime.UtcNow) + d : null;
        return EnableUntil(s, plan, read, write, save, untilUtc, commit, isAutoLease);
    }

    /// <summary>Estende o prazo ativo somando <paramref name="extra"/> ao prazo atual sem sobrescrever snapshots salvos.</summary>
    public static Settings Extend(Settings s, Guid plan, ReadFn read, WriteFn write, Action<Settings> save,
        TimeSpan extra, DateTime? nowUtc = null, Action? commit = null)
    {
        if (extra <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(extra), "A extensão precisa ser positiva.");

        var now = ToUtc(nowUtc ?? DateTime.UtcNow);
        DateTime baseUtc = IsOn(s) && s.BackgroundUntilUtc is { } currentUntil
            ? (ToUtc(currentUntil) > now ? ToUtc(currentUntil) : now)
            : now;
        return EnableUntil(s, plan, read, write, save, baseUtc + extra, commit);
    }

    /// <summary>Liga ou reaplica no plano mantendo ou atualizando o prazo UTC informado sem sobrescrever snapshots existentes.</summary>
    public static Settings EnableUntil(Settings s, Guid plan, ReadFn read, WriteFn write, Action<Settings> save, DateTime? untilUtc, Action? commit = null, bool isAutoLease = false)
    {
        var previous = s;
        DateTime? normalizedUntil = untilUtc is { } u ? ToUtc(u) : null;
        var plans = new Dictionary<string, Dictionary<string, PairValue>>(s.BackgroundPlans ?? [], StringComparer.OrdinalIgnoreCase);
        string key = plan.ToString();
        bool capturedNewPlan = !plans.ContainsKey(key);
        bool changed = false;
        Dictionary<string, PairValue> planSnapshot;
        if (capturedNewPlan)
        {
            var snap = new Dictionary<string, PairValue>();
            foreach (var (k, sub, setting) in Items)
                if (ResolveOriginalPair(previous, plan, key, k, sub, setting, read) is { } pair) snap[k] = pair;
            plans[key] = snap;
            planSnapshot = snap;
            s = s with { BackgroundPlans = plans, BackgroundUntilUtc = normalizedUntil, BackgroundIsAutoLease = isAutoLease };
            changed = true;
        }
        else
        {
            planSnapshot = plans[key];
            if (s.BackgroundUntilUtc != normalizedUntil || s.BackgroundIsAutoLease != isAutoLease)
            {
                s = s with { BackgroundUntilUtc = normalizedUntil, BackgroundIsAutoLease = isAutoLease };
                changed = true;
            }
        }
        if (changed) save(s);

        var attempted = new List<(string Key, Guid Sub, Guid Setting)>();
        try
        {
            foreach (var item in Items)
            {
                // Num plano novo, não altere valores que não puderam ser guardados.
                if (capturedNewPlan && !planSnapshot.ContainsKey(item.Key)) continue;

                // A escrita em tomada pode ocorrer antes de a escrita em bateria lançar.
                attempted.Add(item);
                if (!write(plan, item.Sub, item.Setting, 0, 0)) // 0 = não fazer nada / nunca
                    attempted.RemoveAt(attempted.Count - 1);
            }
            commit?.Invoke();
        }
        catch
        {
            bool restored = true;
            if (capturedNewPlan)
            {
                bool clamshellOwnsPlan = TryGetClamshellOriginalAc(previous, key, out _);
                for (int i = attempted.Count - 1; i >= 0; i--)
                {
                    var item = attempted[i];
                    var original = planSnapshot[item.Key];
                    uint rollbackAc = item.Key == "lid" && clamshellOwnsPlan
                        ? ClamshellMode.LidActionDoNothing
                        : original.Ac;
                    try
                    {
                        if (!write(plan, item.Sub, item.Setting, rollbackAc, original.Dc))
                            restored = false;
                    }
                    catch
                    {
                        restored = false;
                    }
                }
            }

            // Se a restauração falhar, mantém o snapshot salvo para o usuário poder tentar Desligar depois.
            if (restored && changed)
            {
                try { save(previous); }
                catch { }
            }
            throw;
        }
        return s;
    }

    /// <summary>Desliga: restaura os valores guardados de todos os planos, aplica o plano e só então apaga o snapshot e o prazo (se falhar, continuam salvos).</summary>
    public static Settings Disable(Settings s, WriteFn write, Action<Settings> save, Action? commit = null)
    {
        foreach (var (key, snap) in s.BackgroundPlans ?? [])
        {
            if (!Guid.TryParse(key, out var plan)) continue;
            bool clamshellOwnsPlan = TryGetClamshellOriginalAc(s, key, out _);
            foreach (var (k, sub, setting) in Items)
            {
                if (!snap.TryGetValue(k, out var v)) continue;
                uint ac = k == "lid" && clamshellOwnsPlan
                    ? ClamshellMode.LidActionDoNothing
                    : v.Ac;
                write(plan, sub, setting, ac, v.Dc);
            }
        }
        commit?.Invoke();
        s = s with { BackgroundPlans = null, BackgroundUntilUtc = null, BackgroundIsAutoLease = false };
        save(s);
        return s;
    }

    /// <summary>
    /// Se o modo tampa fechada automático já estiver ativo neste plano, usa o valor AC original salvo em
    /// <see cref="Settings.ClamshellPlans"/> combinado com o valor DC atual para não capturar 0 como original.
    /// </summary>
    private static PairValue? ResolveOriginalPair(Settings s, Guid plan, string planKey, string itemKey, Guid sub, Guid setting, ReadFn read)
    {
        if (read(plan, sub, setting) is not { } v) return null;
        if (itemKey == "lid" && TryGetClamshellOriginalAc(s, planKey, out var clamshellAc))
            return new PairValue(clamshellAc, v.Dc);
        return new PairValue(v.Ac, v.Dc);
    }

    private static bool TryGetClamshellOriginalAc(Settings s, string planKey, out uint originalAc)
    {
        if (s.ClamshellPlans is not null)
        {
            foreach (var (clamshellKey, ac) in s.ClamshellPlans)
            {
                if (string.Equals(clamshellKey, planKey, StringComparison.OrdinalIgnoreCase))
                {
                    originalAc = ac;
                    return true;
                }
            }
        }
        originalAc = default;
        return false;
    }
}
