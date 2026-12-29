namespace ThermoBook;

/// <summary>
/// Conjunto imutável e normalizado das dicas de atalhos globais ativos,
/// compartilhado entre o menu da bandeja, o painel rápido e o painel principal.
/// </summary>
internal sealed record HotkeyHintSet(
    string? DisplayOff = null,
    string? CycleMode = null,
    string? CycleModeBackward = null,
    string? QuickPanel = null,
    string? TogglePill = null,
    string? TogglePillClickThrough = null,
    string? ToggleBackground = null,
    string? ModeEconomia = null,
    string? ModeFrio = null,
    string? ModeEficiencia = null,
    string? ModeEquilibrado = null,
    string? ModeAlto = null,
    string? ModeMaximo = null)
{
    public static readonly HotkeyHintSet Empty = new();

    public static string? Normalize(string? shortcut) =>
        string.IsNullOrWhiteSpace(shortcut) ? null : shortcut.Trim();

    public HotkeyHintSet Normalized() => new(
        DisplayOff: Normalize(DisplayOff),
        CycleMode: Normalize(CycleMode),
        CycleModeBackward: Normalize(CycleModeBackward),
        QuickPanel: Normalize(QuickPanel),
        TogglePill: Normalize(TogglePill),
        TogglePillClickThrough: Normalize(TogglePillClickThrough),
        ToggleBackground: Normalize(ToggleBackground),
        ModeEconomia: Normalize(ModeEconomia),
        ModeFrio: Normalize(ModeFrio),
        ModeEficiencia: Normalize(ModeEficiencia),
        ModeEquilibrado: Normalize(ModeEquilibrado),
        ModeAlto: Normalize(ModeAlto),
        ModeMaximo: Normalize(ModeMaximo));

    public string? ForMode(string modeName)
    {
        if (string.Equals(modeName, "Economia", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeEconomia);
        if (string.Equals(modeName, "Frio", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeFrio);
        if (string.Equals(modeName, "Eficiência", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeEficiencia);
        if (string.Equals(modeName, "Equilibrado", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeEquilibrado);
        if (string.Equals(modeName, "Alto", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeAlto);
        if (string.Equals(modeName, "Máximo", StringComparison.OrdinalIgnoreCase)) return Normalize(ModeMaximo);
        return null;
    }

    public IReadOnlyDictionary<string, string?> ToDirectModeDictionary() =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Economia"] = Normalize(ModeEconomia),
            ["Frio"] = Normalize(ModeFrio),
            ["Eficiência"] = Normalize(ModeEficiencia),
            ["Equilibrado"] = Normalize(ModeEquilibrado),
            ["Alto"] = Normalize(ModeAlto),
            ["Máximo"] = Normalize(ModeMaximo),
        };
}
