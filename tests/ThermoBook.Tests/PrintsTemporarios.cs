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
        fly.Hide();

        using var q = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        q.SetState(mode, true);
        q.SetTemperature(54, MetricThresholds.Default);
        q.SetRefreshRate(new RefreshRateInfo(120, 60, 120, [60, 120]));
        q.SetEdge(pill.DockEdge);
        q.PerformLayout();
        q.Location = FlyoutPlacement.Cover(pill.Bounds, pill.DockEdge, q.Size, wa);
        q.Show();
        pill.CoverByPanel(true);
        q.Activate();
        q.FocusActiveMode();
        Wait(700);
        Shot("painel-rapido", new Rectangle(cx - 210, wa.Top, 420, 372));
        q.OpenFrom(pill.ScreenBody);
        Wait(45);
        Shot("flyout", new Rectangle(cx - 210, wa.Top, 420, 372));
        Wait(500);
        q.Hide();
        q.SetEdge(DockEdges.None);
        q.PerformLayout();
        q.Location = new Point(cx - q.Width / 2, 200);
        q.Show();
        Wait(400);
        Shot("pilula", new Rectangle(cx - 210, 180, 420, 372));
    }
}
