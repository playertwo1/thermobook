using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Atalhos globais ("Ctrl+Alt+Shift+D"): lê o texto do settings.json e registra com RegisterHotKey.</summary>
internal static partial class HotkeyService
{
    public const string Default = "Ctrl+Alt+Shift+D";
    public const string DefaultCycleMode = "Ctrl+Alt+Shift+M";
    public const string DefaultQuickPanel = "Ctrl+Alt+Shift+P";
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    /// <summary>Aceita Ctrl/Alt/Shift/Win + uma letra, dígito ou F1–F24. Exige ao menos um modificador.</summary>
    public static bool TryParse(string? text, out uint modifiers, out uint vk)
        => TryParse(text, out modifiers, out vk, out _);

    /// <summary>Valida e interpreta o atalho, retornando o motivo específico em <paramref name="error"/> quando inválido.</summary>
    public static bool TryParse(string? text, out uint modifiers, out uint vk, out string? error)
    {
        modifiers = 0; vk = 0; error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Informe um atalho com modificador e tecla (ex.: Ctrl+Alt+D).";
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            string only = parts[0];
            error = IsModifierToken(only)
                ? "Falta uma tecla principal (letra, número ou F1–F24) após o modificador."
                : "Inclua ao menos um modificador (Ctrl, Alt, Shift ou Win) antes da tecla.";
            return false;
        }

        foreach (var mod in parts[..^1])
        {
            uint bit = ParseModifierToken(mod);
            if (bit == 0)
            {
                error = string.IsNullOrEmpty(mod)
                    ? "Modificador vazio. Use Ctrl, Alt, Shift ou Win."
                    : $"Modificador desconhecido: \"{mod}\". Use Ctrl, Alt, Shift ou Win.";
                return false;
            }
            modifiers |= bit;
        }

        string rawKey = parts[^1];
        if (string.IsNullOrEmpty(rawKey))
        {
            error = "Falta uma tecla principal (letra, número ou F1–F24) após o modificador.";
            return false;
        }

        if (IsModifierToken(rawKey))
        {
            error = "Falta uma tecla principal (letra, número ou F1–F24) além dos modificadores.";
            return false;
        }

        string key = rawKey.ToUpperInvariant();
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            vk = key[0];
        }
        else if (key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out int n) && n is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + n - 1);
        }
        else
        {
            error = $"Tecla não suportada: \"{rawKey}\". Use uma letra (A–Z), número (0–9) ou F1–F24.";
            return false;
        }

        return true;
    }

    private static uint ParseModifierToken(string token) => token.ToLowerInvariant() switch
    {
        "ctrl" or "control" => MOD_CONTROL,
        "alt" => MOD_ALT,
        "shift" => MOD_SHIFT,
        "win" => MOD_WIN,
        _ => 0,
    };

    private static bool IsModifierToken(string token) => ParseModifierToken(token) != 0;

    /// <summary>Formata modificadores e tecla virtual no formato canônico (ex.: "Ctrl+Alt+Shift+D").</summary>
    public static string Format(uint modifiers, uint vk)
    {
        List<string> parts = [];
        if ((modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatKey(vk));
        return string.Join("+", parts);
    }

    private static string FormatKey(uint vk)
    {
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x70 + 1}";
        return ((char)vk).ToString();
    }

    /// <summary>Valida e devolve o atalho no formato canônico, ou o motivo específico de rejeição.</summary>
    public static bool TryFormat(string? text, out string normalized, out string? error)
    {
        if (!TryParse(text, out uint mods, out uint vk, out error))
        {
            normalized = "";
            return false;
        }
        normalized = Format(mods, vk);
        return true;
    }

    /// <summary>Indica se a tecla pressionada é apenas um modificador (Ctrl, Alt, Shift ou Win).</summary>
    public static bool IsModifierKey(Keys keyCode) => keyCode is
        Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or
        Keys.Menu or Keys.LMenu or Keys.RMenu or
        Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or
        Keys.LWin or Keys.RWin;

    /// <summary>Converte um evento de teclado WinForms em texto canônico de atalho, ou retorna o motivo específico de erro.</summary>
    public static bool TryFromKeyEvent(Keys keyCode, Keys modifiers, bool winDown, out string formatted, out string? error)
    {
        formatted = "";
        error = null;

        if (IsModifierKey(keyCode))
        {
            error = "Falta uma tecla principal (letra, número ou F1–F24) além dos modificadores.";
            return false;
        }

        uint modBits = 0;
        if (modifiers.HasFlag(Keys.Control)) modBits |= MOD_CONTROL;
        if (modifiers.HasFlag(Keys.Alt)) modBits |= MOD_ALT;
        if (modifiers.HasFlag(Keys.Shift)) modBits |= MOD_SHIFT;
        if (winDown) modBits |= MOD_WIN;

        if (modBits == 0)
        {
            error = "Inclua ao menos um modificador (Ctrl, Alt, Shift ou Win) antes da tecla.";
            return false;
        }

        uint vk;
        if (keyCode is >= Keys.A and <= Keys.Z)
        {
            vk = (uint)keyCode;
        }
        else if (keyCode is >= Keys.D0 and <= Keys.D9)
        {
            vk = (uint)('0' + (keyCode - Keys.D0));
        }
        else if (keyCode is >= Keys.F1 and <= Keys.F24)
        {
            vk = (uint)(0x70 + (keyCode - Keys.F1));
        }
        else
        {
            error = $"Tecla não suportada: \"{keyCode}\". Use uma letra (A–Z), número (0–9) ou F1–F24.";
            return false;
        }

        formatted = Format(modBits, vk);
        return true;
    }

    /// <summary>Verifica se alguma tecla Win (esquerda ou direita) está pressionada no momento.</summary>
    public static bool IsWinKeyPressed() =>
        (GetKeyState(0x5B /* VK_LWIN */) & 0x8000) != 0 || (GetKeyState(0x5C /* VK_RWIN */) & 0x8000) != 0;

    /// <summary>true quando os dois textos são atalhos válidos e representam a mesma combinação (independente de maiúsculas ou ordem dos modificadores).</summary>
    public static bool SameBinding(string? a, string? b)
        => TryParse(a, out uint modsA, out uint vkA)
        && TryParse(b, out uint modsB, out uint vkB)
        && modsA == modsB
        && vkA == vkB;

    /// <summary>false se o texto for inválido ou o atalho já estiver em uso por outro programa.</summary>
    public static bool Register(IntPtr hwnd, int id, string? text)
        => TryParse(text, out uint mods, out uint vk) && RegisterHotKey(hwnd, id, mods | MOD_NOREPEAT, vk);

    public static void Unregister(IntPtr hwnd, int id) => UnregisterHotKey(hwnd, id);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int nVirtKey);
}
