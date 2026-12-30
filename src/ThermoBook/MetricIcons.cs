using System.Drawing.Drawing2D;

namespace ThermoBook;

/// <summary>Ícones de traço dos indicadores, desenhados numa malha de 12×12 e escalados para o retângulo pedido.</summary>
internal static class MetricIcons
{
    private const float Grid = 12f;

    /// <summary>Desenha o ícone do indicador; o modo não tem ícone.</summary>
    public static void Draw(Graphics g, PillMetric metric, RectangleF box, Color color)
    {
        using var path = Path(metric);
        if (path is null) return;
        float k = Math.Min(box.Width, box.Height) / Grid;
        using var map = new Matrix(k, 0, 0, k, box.X, box.Y);
        path.Transform(map);
        using var pen = new Pen(color, Math.Max(1f, 1.1f * k)) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
    }

    internal static GraphicsPath? Path(PillMetric metric)
    {
        var p = new GraphicsPath();
        void Line(float x1, float y1, float x2, float y2) { p.StartFigure(); p.AddLine(x1, y1, x2, y2); }
        void Box(float x, float y, float w, float h) => p.AddRectangle(new RectangleF(x, y, w, h));
        switch (metric)
        {
            case PillMetric.Cpu: // chip com pinos nos quatro lados
                Box(3.5f, 3.5f, 5, 5);
                foreach (float at in new[] { 5f, 7f })
                {
                    Line(at, 1, at, 2.5f);
                    Line(at, 9.5f, at, 11);
                    Line(1, at, 2.5f, at);
                    Line(9.5f, at, 11, at);
                }
                return p;
            case PillMetric.Gpu: // placa com ventoinha
                Box(1, 2.5f, 10, 7);
                p.AddEllipse(4.2f, 4.2f, 3.6f, 3.6f);
                return p;
            case PillMetric.Ram: // pente de memória
                Box(1, 3.5f, 10, 4.5f);
                Line(3, 8, 3, 10);
                Line(6, 8, 6, 10);
                Line(9, 8, 9, 10);
                return p;
            case PillMetric.Disk: // cilindro
                p.AddEllipse(2, 1.4f, 8, 3.2f);
                p.StartFigure();
                p.AddLine(2, 3, 2, 9);
                p.AddArc(2, 7.4f, 8, 3.2f, 180, -180);
                p.AddLine(10, 9, 10, 3);
                return p;
            case PillMetric.Battery:
                Box(1, 3.5f, 8.5f, 5);
                Line(11, 5, 11, 7);
                return p;
            case PillMetric.Temp: // termômetro
                p.AddArc(4.5f, 1, 3, 3, 180, 180);
                p.AddLine(7.5f, 2.5f, 7.5f, 6.8f);
                p.AddArc(3.5f, 6.3f, 5, 5, -53, 286);
                p.CloseFigure();
                return p;
            case PillMetric.Network: // seta para baixo e seta para cima
                Line(4, 2, 4, 10);
                p.StartFigure();
                p.AddLines([new PointF(1.8f, 7.8f), new PointF(4, 10), new PointF(6.2f, 7.8f)]);
                Line(8.5f, 10, 8.5f, 2);
                p.StartFigure();
                p.AddLines([new PointF(6.3f, 4.2f), new PointF(8.5f, 2), new PointF(10.7f, 4.2f)]);
                return p;
            default:
                p.Dispose();
                return null;
        }
    }
}
