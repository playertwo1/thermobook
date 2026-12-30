namespace ThermoBook;

/// <summary>Forma a desenhar: corpo em coordenadas da janela, borda da tela, raio e curva das pontas.</summary>
internal readonly record struct ShapeState(RectangleF Body, DockEdges Edge, float Radius, float Ear);

/// <summary>
/// Fundo do painel rápido: a forma preta com curvas lisas, logo atrás dele. O recorte de uma janela com controles
/// (<see cref="Region"/>) é sempre serrilhado; aqui ele fica escondido no preto. Não tem conteúdo nem recebe foco.
/// </summary>
internal sealed class ShapeBackdrop : FloatingForm
{
    private ShapeState _shape;

    public ShapeBackdrop()
    {
        AutoScaleMode = AutoScaleMode.None; // as medidas já chegam prontas do painel
        StartPosition = FormStartPosition.Manual;
        AccessibleRole = AccessibleRole.None;
    }

    protected override bool UsesAlphaSurface => true;
    protected override bool CanActivate => false;
    protected override RectangleF BodyBounds => _shape.Body;
    protected override DockEdges AttachedEdge => _shape.Edge;
    protected override float ShapeRadius => _shape.Radius;
    protected override float ShapeEar => _shape.Ear;
    protected override Color? BorderColor => _shape.Edge == DockEdges.None ? Theme.Border : null;

    internal ShapeState Shape => _shape;

    /// <summary>Copia lugar e forma do painel e fica logo atrás dele.</summary>
    public void Follow(nint front, Rectangle bounds, ShapeState shape)
    {
        bool changed = shape != _shape;
        _shape = shape;
        if (!Visible)
        {
            Bounds = bounds;
            Show();
        }
        PlaceBehind(front, bounds);
        if (changed) RefreshShape();
    }
}
