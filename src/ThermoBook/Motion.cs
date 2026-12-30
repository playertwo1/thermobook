using System.Runtime.InteropServices;

namespace ThermoBook;

/// <summary>Durações e curva das animações da pílula (DESIGN.md). Respeita "Efeitos de animação" do Windows.</summary>
internal static partial class Motion
{
    public const int OpenMs = 260, CloseMs = 200, DockMs = 200, RingMs = 240;

    /// <summary>Variação mínima, em pontos percentuais, para o anel animar em vez de pular direto (poupa CPU em repouso).</summary>
    public const int RingMinDelta = 5;

    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    /// <summary>Força ligado/desligado (testes); null usa a preferência do Windows.</summary>
    internal static bool? Override { get; set; }

    /// <summary>false com as animações do Windows desligadas ou em Área de Trabalho Remota: tudo muda direto para o fim.</summary>
    public static bool Enabled
    {
        get
        {
            if (Override is { } forced) return forced;
            if (SystemInformation.TerminalServerSession) return false;
            return !SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, out int on, 0) || on != 0;
        }
    }

    /// <summary>Saída rápida e chegada suave (ease-out quíntico); fora de 0..1 é limitado.</summary>
    public static float Ease(double t) => (float)(1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 5));

    /// <summary>Trecho linear: 0 até <paramref name="from"/>, 1 a partir de <paramref name="to"/>.</summary>
    public static float Ramp(double t, double from, double to) => (float)Math.Clamp((t - from) / (to - from), 0, 1);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoW(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);
}
