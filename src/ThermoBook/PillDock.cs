namespace ThermoBook;

/// <summary>Posição salva da pílula num monitor (canto superior esquerdo em coordenadas de tela).</summary>
internal sealed record PillPosition(int X, int Y, bool Horizontal);

internal readonly record struct DockResult(Point Location, Orientation Orientation);

/// <summary>Bordas da área de trabalho que a janela toca.</summary>
[Flags]
internal enum DockEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

/// <summary>Encaixe e restauração da posição da pílula. Lógica pura, sem janela: testável.</summary>
internal static class PillDock
{
    public const int ThresholdLogical = 24;

    /// <summary>Distância do cursor até a borda em que o arraste gruda.</summary>
    public const int DragThresholdLogical = 56;

    public static string MonitorKey(string deviceName, Rectangle bounds) => $"{deviceName}|{bounds.Width}x{bounds.Height}";

    /// <summary>
    /// Solta a pílula em <paramref name="topLeft"/>: a até <paramref name="threshold"/> de uma borda encaixa nela
    /// (borda lateral → vertical, topo/base → horizontal); perto de duas, encaixa no canto. Longe de tudo, só mantém dentro da área.
    /// </summary>
    public static DockResult Snap(Point topLeft, Size current, Orientation currentOrientation, Size vertical, Size horizontal, Rectangle area, int threshold)
    {
        int dl = topLeft.X - area.Left, dr = area.Right - (topLeft.X + current.Width);
        int dt = topLeft.Y - area.Top, db = area.Bottom - (topLeft.Y + current.Height);
        bool left = dl <= threshold && dl <= dr, right = dr <= threshold && dr < dl;
        bool top = dt <= threshold && dt <= db, bottom = db <= threshold && db < dt;

        var o = currentOrientation;
        bool side = left || right, edge = top || bottom;
        if (side && !edge) o = Orientation.Vertical;
        else if (edge && !side) o = Orientation.Horizontal;
        else if (side && edge) // canto: vale a borda mais próxima; empate fica vertical
            o = (left ? dl : dr) <= (top ? dt : db) ? Orientation.Vertical : Orientation.Horizontal;

        var size = o == Orientation.Vertical ? vertical : horizontal;
        int x = left ? area.Left : right ? area.Right - size.Width : topLeft.X;
        int y = top ? area.Top : bottom ? area.Bottom - size.Height : topLeft.Y;
        return new DockResult(Clamp(new Point(x, y), size, area), o);
    }

    /// <summary>
    /// Posição ao abrir: a salva do monitor atual se ele ainda existe; senão o canto padrão do monitor principal
    /// (borda direita, centro vertical). Devolve também o monitor usado.
    /// </summary>
    public static (string Monitor, DockResult Result) Resolve(
        string? monitor, IReadOnlyDictionary<string, PillPosition>? positions,
        IReadOnlyList<(string Key, Rectangle Area)> screens, string primaryKey, Size vertical, Size horizontal)
    {
        if (monitor is not null && positions is not null && positions.TryGetValue(monitor, out var saved)
            && screens.FirstOrDefault(s => s.Key == monitor) is { Key: not null } scr)
        {
            var o = saved.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
            var size = saved.Horizontal ? horizontal : vertical;
            var at = Clamp(new Point(saved.X, saved.Y), size, scr.Area);
            // Posição salva por versão antiga, com a pílula mais alta: ao soltar ela sempre encaixa a até 24 px, então uma folga menor é encaixe na base.
            if (saved.Horizontal && at.Y > scr.Area.Top && scr.Area.Bottom - (at.Y + size.Height) <= ThresholdLogical)
                at.Y = scr.Area.Bottom - size.Height;
            return (monitor, new DockResult(at, o));
        }
        var primary = screens.FirstOrDefault(s => s.Key == primaryKey);
        var area = primary.Key is null ? screens[0].Area : primary.Area;
        var key = primary.Key ?? screens[0].Key;
        return (key, new DockResult(new Point(area.Right - vertical.Width, area.Top + (area.Height - vertical.Height) / 2), Orientation.Vertical));
    }

    /// <summary>Bordas que a janela toca (encaixe rente, sem folga).</summary>
    public static DockEdges Edges(Rectangle bounds, Rectangle area) =>
        (bounds.Left <= area.Left ? DockEdges.Left : 0) | (bounds.Top <= area.Top ? DockEdges.Top : 0)
        | (bounds.Right >= area.Right ? DockEdges.Right : 0) | (bounds.Bottom >= area.Bottom ? DockEdges.Bottom : 0);

    /// <summary>Borda única em que a pílula está presa: topo/base na horizontal, laterais na vertical (no canto vale só essa).</summary>
    public static DockEdges MainEdge(DockEdges touched, Orientation orientation)
    {
        var (first, second) = orientation == Orientation.Horizontal ? (DockEdges.Top, DockEdges.Bottom) : (DockEdges.Right, DockEdges.Left);
        return touched.HasFlag(first) ? first : touched.HasFlag(second) ? second : DockEdges.None;
    }

    /// <summary>
    /// Pílula sob o cursor durante o arraste: a até <paramref name="threshold"/> da borda mais próxima gruda nela já com a orientação certa;
    /// longe de todas fica solta, na horizontal.
    /// </summary>
    public static DockResult Drag(Point cursor, Size vertical, Size horizontal, Rectangle area, int threshold)
    {
        int left = cursor.X - area.Left, right = area.Right - cursor.X, top = cursor.Y - area.Top, bottom = area.Bottom - cursor.Y;
        int near = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        bool docked = near <= threshold;
        bool side = docked && (near == left || near == right);
        var size = side ? vertical : horizontal;
        int x = side ? (near == left ? area.Left : area.Right - size.Width) : cursor.X - size.Width / 2;
        int y = !docked || side ? cursor.Y - size.Height / 2 : near == top ? area.Top : area.Bottom - size.Height;
        return new DockResult(Clamp(new Point(x, y), size, area), side ? Orientation.Vertical : Orientation.Horizontal);
    }

    private static Point Clamp(Point p, Size size, Rectangle area) => new(
        Math.Clamp(p.X, area.Left, Math.Max(area.Left, area.Right - size.Width)),
        Math.Clamp(p.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));
}
