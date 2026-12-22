using ThermoBook.Services;

namespace ThermoBook;

/// <summary>
/// Mantém os itens do menu de modo segundo plano sincronizados entre a bandeja e o painel rápido,
/// reutilizando instâncias de <see cref="ToolStripItem"/> para evitar descarte durante cliques ou piscadas ao atualizar o texto.
/// </summary>
internal sealed class BackgroundMenuItems : IDisposable
{
    private enum LayoutKind
    {
        None,
        Inactive,
        ActiveTimed,
        ActiveIndefinite,
    }

    private readonly ToolStripItemCollection _items;
    private readonly bool _includeOffWhenInactive;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _offItem;
    private readonly ToolStripMenuItem[] _extendItems;
    private readonly ToolStripMenuItem[] _presetItems;
    private readonly ToolStripSeparator[] _separators = [new(), new(), new()];
    private LayoutKind _layout = LayoutKind.None;

    internal int MenuBuildCount { get; private set; }

    public BackgroundMenuItems(
        ToolStripItemCollection items,
        Action<TimeSpan?> onEnable,
        Action<TimeSpan> onExtend,
        Action onDisable,
        bool includeOffWhenInactive)
    {
        _items = items;
        _includeOffWhenInactive = includeOffWhenInactive;
        _statusItem = new ToolStripMenuItem { Enabled = false };
        _offItem = new ToolStripMenuItem("Desligar", null, (_, _) => onDisable());

        _extendItems = new ToolStripMenuItem[BackgroundMode.Extensions.Length];
        for (int i = 0; i < BackgroundMode.Extensions.Length; i++)
        {
            var (label, extra) = BackgroundMode.Extensions[i];
            var captured = extra;
            _extendItems[i] = new ToolStripMenuItem(label, null, (_, _) => onExtend(captured));
        }

        _presetItems = new ToolStripMenuItem[BackgroundMode.Presets.Length];
        for (int i = 0; i < BackgroundMode.Presets.Length; i++)
        {
            var (label, duration) = BackgroundMode.Presets[i];
            var captured = duration;
            _presetItems[i] = new ToolStripMenuItem(label, null, (_, _) => onEnable(captured));
        }
    }

    public void Sync(bool isOn, DateTime? untilUtc, DateTime? nowUtc = null, TimeZoneInfo? timeZone = null)
    {
        LayoutKind targetLayout = !isOn
            ? LayoutKind.Inactive
            : untilUtc is not null ? LayoutKind.ActiveTimed : LayoutKind.ActiveIndefinite;

        if (_layout == targetLayout)
        {
            if (targetLayout == LayoutKind.ActiveTimed && untilUtc is { } until)
            {
                string statusText = BackgroundMode.FormatMenuStatusText(until, nowUtc, timeZone);
                if (!string.Equals(_statusItem.Text, statusText, StringComparison.Ordinal))
                    _statusItem.Text = statusText;
            }
            return;
        }

        var entries = BackgroundMode.BuildMenuEntries(isOn, untilUtc, nowUtc, _includeOffWhenInactive, timeZone);
        MenuBuildCount++;

        int extendIndex = 0;
        int presetIndex = 0;
        int sepIndex = 0;

        _items.Clear();
        _layout = targetLayout;

        foreach (var entry in entries)
        {
            ToolStripItem item = entry.Kind switch
            {
                BackgroundMenuItemKind.Status => Apply(_statusItem, entry),
                BackgroundMenuItemKind.Off => Apply(_offItem, entry),
                BackgroundMenuItemKind.Extend => Apply(_extendItems[extendIndex++], entry),
                BackgroundMenuItemKind.Preset => Apply(_presetItems[presetIndex++], entry),
                BackgroundMenuItemKind.Separator => _separators[sepIndex++],
                _ => throw new InvalidOperationException($"Tipo de item desconhecido: {entry.Kind}"),
            };

            _items.Add(item);
        }
    }

    private static ToolStripMenuItem Apply(ToolStripMenuItem item, BackgroundMenuEntry entry)
    {
        if (!string.Equals(item.Text, entry.Text, StringComparison.Ordinal))
            item.Text = entry.Text;
        if (item.Enabled != entry.Enabled)
            item.Enabled = entry.Enabled;
        if (item.Checked != entry.Checked)
            item.Checked = entry.Checked;
        return item;
    }

    public void Dispose()
    {
        _statusItem.Dispose();
        _offItem.Dispose();
        foreach (var item in _extendItems) item.Dispose();
        foreach (var item in _presetItems) item.Dispose();
        foreach (var sep in _separators) sep.Dispose();
    }
}
