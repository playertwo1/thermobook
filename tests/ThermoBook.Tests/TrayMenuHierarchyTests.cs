using System.Windows.Forms;
using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class TrayMenuHierarchyTests
{
    [Fact]
    public void RebuildProfileMenuCore_mantem_integrados_na_raiz_e_agrupa_personalizados_em_submenu()
    {
        using var menu = new ContextMenuStrip();
        var status = new ToolStripMenuItem("Lendo sensores...") { Enabled = false };
        var separator = new ToolStripSeparator();
        var customSubmenu = new ToolStripMenuItem("Perfis personalizados") { Visible = false };
        var tailSeparator = new ToolStripSeparator();

        menu.Items.Add(status);
        menu.Items.Add(separator);
        menu.Items.Add(customSubmenu);
        menu.Items.Add(tailSeparator);

        var builtInItems = new List<ToolStripMenuItem>();
        var customItems = new List<ToolStripMenuItem>();
        var profileItems = new Dictionary<PowerMode, ToolStripMenuItem>();
        PowerMode? selected = null;

        // 1. Sem perfis personalizados: submenu oculto, apenas 6 modos integrados na raiz
        TrayApp.RebuildProfileMenuCore(
            menu.Items, separator, customSubmenu, builtInItems, customItems, profileItems,
            customProfiles: [],
            activeMode: PowerService.ModeByName("Frio"),
            onSelect: m => selected = m);

        Assert.Equal(PowerService.Modes.Length, builtInItems.Count);
        Assert.Empty(customItems);
        Assert.False(customSubmenu.Available);
        Assert.False(customSubmenu.Checked);
        Assert.True(profileItems[PowerService.ModeByName("Frio")!].Checked);
        // Itens na raiz: status + separator + 6 integrados + customSubmenu + tailSeparator = 10
        Assert.Equal(4 + PowerService.Modes.Length, menu.Items.Count);

        // 2. Com perfis personalizados: aparecem no submenu sem inflar a raiz
        var custom = new CustomPowerProfile("Reunião", Turbo: 0, CpuMax: 65);
        var customMode = PowerService.ToPowerMode(custom);
        var oldBuiltIn = builtInItems[0];
        bool oldBuiltInDisposed = false;
        oldBuiltIn.Disposed += (_, _) => oldBuiltInDisposed = true;
        bool customSubmenuDisposed = false;
        customSubmenu.Disposed += (_, _) => customSubmenuDisposed = true;

        TrayApp.RebuildProfileMenuCore(
            menu.Items, separator, customSubmenu, builtInItems, customItems, profileItems,
            customProfiles: [custom, new CustomPowerProfile("Render", Turbo: 2, CpuMax: 95)],
            activeMode: customMode,
            onSelect: m => selected = m);

        Assert.True(oldBuiltInDisposed);
        Assert.False(menu.Items.Contains(oldBuiltIn));
        Assert.False(customSubmenuDisposed);
        Assert.True(customSubmenu.Available);
        Assert.True(customSubmenu.Checked);
        Assert.Equal(2, customItems.Count);
        Assert.Equal(2, customSubmenu.DropDownItems.Count);
        // Contagem na raiz permanece inalterada mesmo com perfis personalizados
        Assert.Equal(4 + PowerService.Modes.Length, menu.Items.Count);

        // Clique em item personalizado dispara o callback correto
        customItems[0].PerformClick();
        Assert.Equal("Reunião", selected?.Name);

        // 3. Ao remover todos os perfis personalizados, submenu volta a ficar oculto e sem marcação
        var oldCustom = customItems[0];
        bool oldCustomDisposed = false;
        oldCustom.Disposed += (_, _) => oldCustomDisposed = true;
        TrayApp.RebuildProfileMenuCore(
            menu.Items, separator, customSubmenu, builtInItems, customItems, profileItems,
            customProfiles: [],
            activeMode: PowerService.ModeByName("Equilibrado"),
            onSelect: m => selected = m);

        Assert.True(oldCustomDisposed);
        Assert.False(customSubmenu.DropDownItems.Contains(oldCustom));
        Assert.False(customSubmenu.Available);
        Assert.False(customSubmenu.Checked);
        Assert.Empty(customSubmenu.DropDownItems);
    }

    [Fact]
    public void BuildPillOpacityMenuCore_e_SyncPillOpacityMenuCore_sincronizam_presets_e_selecao()
    {
        using var submenu = new ToolStripMenuItem("Opacidade da pílula");
        var items = new Dictionary<int, ToolStripMenuItem>();
        int? selected = null;

        TrayApp.BuildPillOpacityMenuCore(submenu, items, p => selected = p);

        Assert.Equal([100, 80, 60, 40], items.Keys.ToArray());
        Assert.Equal(4, submenu.DropDownItems.Count);
        Assert.Equal("100%", items[100].Text);
        Assert.Equal("40%", items[40].Text);

        TrayApp.SyncPillOpacityMenuCore(items, 80);
        Assert.False(items[100].Checked);
        Assert.True(items[80].Checked);
        Assert.False(items[60].Checked);
        Assert.False(items[40].Checked);

        // Valor fora do intervalo (ex.: 10) limita para 40% e marca 40%.
        TrayApp.SyncPillOpacityMenuCore(items, 10);
        Assert.True(items[40].Checked);
        Assert.False(items[80].Checked);

        // Valor intermediário (ex.: 75%) não marca nenhum preset fixo.
        TrayApp.SyncPillOpacityMenuCore(items, 75);
        Assert.All(items.Values, i => Assert.False(i.Checked));

        items[60].PerformClick();
        Assert.Equal(60, selected);
    }
}
