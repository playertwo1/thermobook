using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Desenha a temperatura como ícone da bandeja e calcula cores de aviso por métrica.</summary>
internal static partial class TrayIconRenderer
{
    internal const double WarmOffsetCelsius = 15;
    internal const double RamWarmOffsetPercent = 10;
    internal const double BatteryWarmOffsetPercent = 10;

    public static Color TempColor(double celsius, double alertCelsius = SettingsStore.DefaultAlertCelsius)
    {
        double limit = double.IsFinite(alertCelsius) ? alertCelsius : SettingsStore.DefaultAlertCelsius;
        if (celsius >= limit) return Theme.TempHot;
        if (celsius >= limit - WarmOffsetCelsius) return Theme.TempWarm;
        return Theme.TempOk;
    }

    /// <summary>Retorna cor de aviso para a temperatura da GPU quando o limite está configurado e atingido.</summary>
    public static Color? GpuWarningColor(double gpuCelsius, double? gpuAlertCelsius)
    {
        if (gpuAlertCelsius is not { } limit || !double.IsFinite(limit) || !double.IsFinite(gpuCelsius))
            return null;
        if (gpuCelsius >= limit) return Theme.TempHot;
        if (gpuCelsius >= limit - WarmOffsetCelsius) return Theme.TempWarm;
        return null;
    }

    /// <summary>Retorna cor de aviso para o uso de RAM quando o limite está configurado e atingido.</summary>
    public static Color? RamWarningColor(double ramPercent, int? ramAlertPercent)
    {
        if (ramAlertPercent is not { } limit || !double.IsFinite(ramPercent))
            return null;
        if (ramPercent >= limit) return Theme.TempHot;
        if (ramPercent >= limit - RamWarmOffsetPercent) return Theme.TempWarm;
        return null;
    }

    /// <summary>Retorna cor de aviso para bateria baixa fora da tomada quando o limite está configurado e atingido.</summary>
    public static Color? BatteryWarningColor(double batteryPercent, bool plugged, int? lowBatteryAlertPercent)
    {
        if (plugged || lowBatteryAlertPercent is not { } limit || !double.IsFinite(batteryPercent))
            return null;
        if (batteryPercent <= limit) return Theme.TempHot;
        if (batteryPercent <= limit + BatteryWarmOffsetPercent) return Theme.TempWarm;
        return null;
    }

    /// <param name="celsius">null enquanto ainda não houver leitura.</param>
    /// <param name="background">Proteção de tampa ativa (modo segundo plano ou tampa fechada automática): pontinho azul no canto.</param>
    /// <param name="alertCelsius">Limite de alerta de temperatura da CPU usado para escolher a cor do número.</param>
    public static Icon Render(double? celsius, int size, bool background = false, double alertCelsius = SettingsStore.DefaultAlertCelsius)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            // Fundo escuro arredondado: o número fica legível em barra de tarefas clara ou escura.
            using (var bg = new SolidBrush(Color.FromArgb(235, 28, 28, 32)))
            using (var path = RoundedRect(new RectangleF(0, 0, size - 1, size - 1), size * 0.22f))
                g.FillPath(bg, path);

            string text = celsius is null ? "--" : Math.Round(celsius.Value).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            using var fmt = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
            };
            // Maior fonte que cabe na largura: 2 dígitos ficam grandes, "100" encolhe.
            float fontPx = size * 0.8f;
            Font font = new("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
            while (fontPx > 6 && g.MeasureString(text, font, int.MaxValue, fmt).Width > size * 0.92f)
            {
                font.Dispose();
                fontPx -= 0.5f;
                font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
            }
            using (font)
            using (var brush = new SolidBrush(celsius is null ? Color.Gainsboro : TempColor(celsius.Value, alertCelsius)))
                g.DrawString(text, font, brush, new RectangleF(0, size * 0.03f, size, size), fmt);
            if (background)
            {
                float d = size * 0.34f;
                using var dot = new SolidBrush(Theme.Accent);
                using var ring = new Pen(Color.FromArgb(28, 28, 32), Math.Max(1f, size * 0.06f));
                g.FillEllipse(dot, size - d - 1, size - d - 1, d, d);
                g.DrawEllipse(ring, size - d - 1, size - d - 1, d, d);
            }
        }

        // Icon.FromHandle não copia: clona e libera o HICON para não vazar a cada atualização.
        IntPtr hIcon = bmp.GetHicon();
        try { using var tmp = Icon.FromHandle(hIcon); return (Icon)tmp.Clone(); }
        finally { DestroyIcon(hIcon); }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);
}
