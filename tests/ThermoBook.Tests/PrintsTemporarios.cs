using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

// Temporário: tira os prints do README no Windows do CI. Sai antes do PR.
public class PrintsTemporarios
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string Dir = Environment.GetEnvironmentVariable("PRINTS_DIR") ?? "";

    [Fact]
    public void Tirar()
    {
        if (Dir.Length == 0) return;
        Exception? error = null;
        var t = new Thread(() => { try { Run(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    private static void Wait(int ms)
    {
        var s = Stopwatch.StartNew();
        while (s.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(5); }
    }

    private static void Shot(string name, Rectangle r)
    {
        using var b = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
        b.Save(Path.Combine(Dir, name + ".png"));
    }

    private static void Scale2(PillForm p)
    {
        typeof(PillForm).GetField("_scale", F)!.SetValue(p, 2f);
        typeof(PillForm).GetMethod("ApplyFonts", F)!.Invoke(p, null);
        typeof(PillForm).GetMethod("Relayout", F)!.Invoke(p, null);
    }

    private static void Run()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("pt-BR");
        var scr = Screen.PrimaryScreen!.Bounds;
        var wa = Screen.PrimaryScreen.WorkingArea;
        Console.WriteLine($"tela {scr} área {wa}");
        using var bg = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = scr, TopMost = true, ShowInTaskbar = false };
        bg.Paint += (_, e) =>
        {
            using var br = new LinearGradientBrush(bg.ClientRectangle, Color.FromArgb(44, 62, 88), Color.FromArgb(94, 74, 107), 30f);
            e.Graphics.FillRectangle(br, bg.ClientRectangle);
        };
        bg.Show();
        var mode = PowerService.ModeByName("Frio");
        var snap = new Snapshot(12, 2.1, 90, 3, 2, 0, 0, 9.8e9, 16e9, 8, 1e6, 2e6, 500e9, [54, 51]);

        PillForm Pill(Orientation o)
        {
            var p = new PillForm();
            p.Show();
            p.Push(snap);
            p.SetMode(mode, true);
            p.PillOrientation = o;
            return p;
        }

        using (var top = Pill(Orientation.Horizontal))
        using (var side = Pill(Orientation.Vertical))
        {
            Scale2(top);
            Scale2(side);
            top.Location = new Point(wa.Right - 900 + 60, wa.Top);
            side.Location = new Point(wa.Right - side.Width, wa.Top + 90);
            top.Invalidate();
            side.Invalidate();
            Wait(700);
            Shot("pilula", new Rectangle(wa.Right - 900, wa.Top, 900, 660));
            Console.WriteLine($"topo {top.Bounds} {top.DockEdge} lado {side.Bounds} {side.DockEdge}");
        }

        using var pill = Pill(Orientation.Horizontal);
        pill.Location = new Point(wa.Left + (wa.Width - pill.Width) / 2, wa.Top);
        Wait(200);
        int cx = pill.Left + pill.Width / 2;
        using var fly = new PillFlyout(pill);
        fly.Update(snap);
        typeof(PillFlyout).GetMethod("ShowNow", F)!.Invoke(fly, null);
        Wait(700);
        Shot("flyout", new Rectangle(cx - 210, wa.Top, 420, 380));
        Motion.Override = true;
        using var q = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        q.SetState(mode, true);
        q.SetTemperature(54, MetricThresholds.Default);
        q.SetRefreshRate(new RefreshRateInfo(120, 60, 120, [60, 120]));
        q.SetEdge(pill.DockEdge);
        q.PerformLayout();
        q.Location = FlyoutPlacement.Cover(pill.Bounds, pill.DockEdge, q.Size, wa);
        for (int k = 0; k < 3; k++)
        {
            if (k > 0) { typeof(PillFlyout).GetMethod("ShowNow", F)!.Invoke(fly, null); Wait(500); }
            var origin = fly.OpenBody ?? pill.ScreenBody;
            if (k == 2) { fly.Hide(); Wait(400); origin = pill.ScreenBody; }
            var t = Stopwatch.StartNew();
            q.PrepareOpen(origin);
            q.Show();
            long show = t.ElapsedMilliseconds;
            q.OpenFrom(origin);
            pill.CoverByPanel(true);
            fly.Hide();
            q.Activate();
            long ready = t.ElapsedMilliseconds;
            var log = new System.Text.StringBuilder();
            int last = -1, frames = 0;
            bool shot = false;
            while (t.ElapsedMilliseconds < ready + 400)
            {
                Application.DoEvents();
                int h = (int)(q.Backdrop.Shape.Body.Height * 10);
                if (h == last) { Thread.Sleep(1); continue; }
                last = h;
                frames++;
                log.Append(string.Create(CultureInfo.InvariantCulture, $"{t.ElapsedMilliseconds}:{h / 10} "));
                if (k == 2 && !shot && t.ElapsedMilliseconds > ready + 25) { shot = true; Shot("flyout", new Rectangle(cx - 210, wa.Top, 420, 372)); }
            }
            Console.WriteLine($"MEDIDA {k} show={show} pronto={ready} quadros={frames} {log}");
            if (k == 2) Shot("painel-rapido", new Rectangle(cx - 210, wa.Top, 420, 372));
            q.Hide();
            pill.CoverByPanel(false);
            Wait(100);
        }
    }
}
