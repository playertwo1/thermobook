using System.Drawing.Drawing2D;

namespace ThermoBook;

/// <summary>
/// Forma única da pílula, dos detalhes e do painel rápido (DESIGN.md): presa a uma borda, sai dela com duas curvas côncavas
/// ("orelhas") e tem os cantos de dentro arredondados; solta, é um retângulo arredondado. Lógica pura, sem janela.
/// </summary>
internal static class PillShape
{
    /// <summary>Raio das curvas côncavas que ligam a forma à borda da tela, em pixels de 96 DPI.</summary>
    public const int EarLogical = 12;

    /// <summary>Raio dos cantos da pílula em repouso e das formas abertas (detalhes e painel rápido).</summary>
    public const int RestRadiusLogical = 17, OpenRadiusLogical = 22;

    /// <summary>Corpo da forma dentro da janela: desconta a sobra reservada para as orelhas ao longo da borda.</summary>
    public static RectangleF Body(SizeF window, bool earsHorizontal, float ear) => earsHorizontal
        ? new RectangleF(ear, 0, Math.Max(0, window.Width - 2 * ear), window.Height)
        : new RectangleF(0, ear, window.Width, Math.Max(0, window.Height - 2 * ear));

    /// <summary>Caminho da forma para o <paramref name="body"/> encostado em <paramref name="edge"/> (uma borda só, ou nenhuma).</summary>
    public static GraphicsPath Create(RectangleF body, DockEdges edge, float radius, float ear)
    {
        if (body.Width <= 0 || body.Height <= 0) return new GraphicsPath();
        if (edge is not (DockEdges.Left or DockEdges.Top or DockEdges.Right or DockEdges.Bottom))
        {
            float round = Math.Clamp(radius, 0, Math.Min(body.Width, body.Height) / 2);
            return FloatingForm.CreateRoundedPath(body, round, round, round, round);
        }

        bool lying = edge is DockEdges.Top or DockEdges.Bottom;
        float length = lying ? body.Width : body.Height, depth = lying ? body.Height : body.Width;
        float e = Math.Clamp(ear, 0, depth / 2);
        float r = Math.Clamp(radius, 0, Math.Min(length / 2, depth - e));

        // Desenha como se a borda fosse o topo (u ao longo da borda, v para dentro da tela) e depois gira/espelha.
        var path = new GraphicsPath();
        if (e > 0) path.AddArc(-2 * e, 0, 2 * e, 2 * e, 270, 90);
        else path.AddLine(0, 0, 0, depth - r);
        if (r > 0) path.AddArc(0, depth - 2 * r, 2 * r, 2 * r, 180, -90);
        else path.AddLine(0, depth, length, depth);
        if (r > 0) path.AddArc(length - 2 * r, depth - 2 * r, 2 * r, 2 * r, 90, -90);
        if (e > 0) path.AddArc(length, 0, 2 * e, 2 * e, 180, 90);
        else path.AddLine(length, depth - r, length, 0);
        path.CloseFigure();

        using var map = edge switch
        {
            DockEdges.Bottom => new Matrix(1, 0, 0, -1, body.Left, body.Bottom),
            DockEdges.Left => new Matrix(0, 1, 1, 0, body.Left, body.Top),
            DockEdges.Right => new Matrix(0, 1, -1, 0, body.Right, body.Top),
            _ => new Matrix(1, 0, 0, 1, body.Left, body.Top),
        };
        path.Transform(map);
        return path;
    }

    public static RectangleF Lerp(RectangleF a, RectangleF b, float t) => RectangleF.FromLTRB(
        a.Left + (b.Left - a.Left) * t, a.Top + (b.Top - a.Top) * t,
        a.Right + (b.Right - a.Right) * t, a.Bottom + (b.Bottom - a.Bottom) * t);
}
