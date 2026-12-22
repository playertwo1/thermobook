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
    private readonly bool _includeCustomTimer;
    private readonly bool _includeKeepScreenOn;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _offItem;
    private readonly ToolStripMenuItem _customTimerItem;
    private readonly ToolStripMenuItem _keepScreenOnItem;
    private readonly ToolStripMenuItem[] _extendItems;
    private readonly ToolStripMenuItem[] _presetItems;
    private readonly ToolStripSeparator _sep1 = new();
    private readonly ToolStripSeparator _sep2 = new();
    private readonly ToolStripSeparator _sep3 = new();
    private readonly ToolStripSeparator _sep4 = new();
    private LayoutKind _layout = LayoutKind.None;

    public BackgroundMenuItems(
        ToolStripItemCollection items,
        Action<TimeSpan?> onEnable,
        Action<TimeSpan> onExtend,
        Action onDisable,
        bool includeOffWhenInactive,
        Action? onCustomTimer = null,
        Action? onToggleKeepScreenOn = null)
    {
        _items = items;
        _includeOffWhenInactive = includeOffWhenInactive;
        _includeCustomTimer = onCustomTimer is not null;
        _includeKeepScreenOn = onToggleKeepScreenOn is not null;
        _statusItem = new ToolStripMenuItem { Enabled = false };
        _offItem = new ToolStripMenuItem("Desligar", null, (_, _) => onDisable());
        _customTimerItem = new ToolStripMenuItem("Personalizado / Até horário...", null, (_, _) => onCustomTimer?.Invoke());
        _keepScreenOnItem = new ToolStripMenuItem("Manter tela ligada", null, (_, _) => onToggleKeepScreenOn?.Invoke());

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

    public void Sync(
        bool isOn,
        DateTime? untilUtc,
        DateTime? nowUtc = null,
        TimeZoneInfo? timeZone = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null)
    {
        var entries = BackgroundMode.BuildMenuEntries(
            isOn,
            untilUtc,
            nowUtc,
            _includeOffWhenInactive,
            timeZone,
            keepScreenOn,
            _includeKeepScreenOn,
            _includeCustomTimer,
            isAutoProcessLease,
            autoProcessName);
        LayoutKind targetLayout = !isOn
            ? LayoutKind.Inactive
            : untilUtc is not null ? LayoutKind.ActiveTimed : LayoutKind.ActiveIndefinite;

        int extendIndex = 0;
        int presetIndex = 0;
        int sepIndex = 0;
        ToolStripSeparator[] seps = [_sep1, _sep2, _sep3, _sep4];

        bool rebuild = _layout != targetLayout;
        if (rebuild)
        {
            _items.Clear();
            _layout = targetLayout;
        }

        foreach (var entry in entries)
        {
            ToolStripItem item = entry.Kind switch
            {
                BackgroundMenuItemKind.Status => Apply(_statusItem, entry),
                BackgroundMenuItemKind.Off => Apply(_offItem, entry),
                BackgroundMenuItemKind.Extend => Apply(_extendItems[extendIndex++], entry),
                BackgroundMenuItemKind.Preset => Apply(_presetItems[presetIndex++], entry),
                BackgroundMenuItemKind.CustomTimer => Apply(_customTimerItem, entry),
                BackgroundMenuItemKind.KeepScreenOn => Apply(_keepScreenOnItem, entry),
                BackgroundMenuItemKind.Separator => seps[sepIndex++],
                _ => throw new InvalidOperationException($"Tipo de item desconhecido: {entry.Kind}"),
            };

            if (rebuild) _items.Add(item);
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
        _customTimerItem.Dispose();
        _keepScreenOnItem.Dispose();
        foreach (var item in _extendItems) item.Dispose();
        foreach (var item in _presetItems) item.Dispose();
        _sep1.Dispose();
        _sep2.Dispose();
        _sep3.Dispose();
        _sep4.Dispose();
    }
}
