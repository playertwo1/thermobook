namespace ThermoBook;

/// <summary>Indicadores suportados na pílula flutuante, em ordem canônica fixa.</summary>
internal enum PillMetric
{
    Temp,
    Cpu,
    Gpu,
    Ram,
    Disk,
    Battery,
    Network,
    Mode,
}

/// <summary>Catálogo, ordem canônica e sanitização dos indicadores visíveis na pílula.</summary>
internal static class PillMetrics
{
    /// <summary>Todos os indicadores suportados na ordem fixa de exibição.</summary>
    public static readonly PillMetric[] All =
    [
        PillMetric.Temp,
        PillMetric.Cpu,
        PillMetric.Gpu,
        PillMetric.Ram,
        PillMetric.Disk,
        PillMetric.Battery,
        PillMetric.Network,
        PillMetric.Mode,
    ];

    /// <summary>Conjunto padrão de 6 indicadores (mantém o comportamento existente ao atualizar).</summary>
    public static readonly PillMetric[] Default =
    [
        PillMetric.Temp,
        PillMetric.Cpu,
        PillMetric.Gpu,
        PillMetric.Ram,
        PillMetric.Disk,
        PillMetric.Mode,
    ];

    /// <summary>Identificadores JSON do conjunto padrão de 6 indicadores.</summary>
    public static readonly string[] DefaultIds = [.. Default.Select(Id)];

    public static string Id(PillMetric metric) => metric switch
    {
        PillMetric.Temp => "temp",
        PillMetric.Cpu => "cpu",
        PillMetric.Gpu => "gpu",
        PillMetric.Ram => "ram",
        PillMetric.Disk => "disk",
        PillMetric.Battery => "battery",
        PillMetric.Network => "network",
        PillMetric.Mode => "mode",
        _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, null),
    };

    public static bool TryParse(string? id, out PillMetric metric)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            metric = default;
            return false;
        }
        switch (id.Trim().ToLowerInvariant())
        {
            case "temp": metric = PillMetric.Temp; return true;
            case "cpu": metric = PillMetric.Cpu; return true;
            case "gpu": metric = PillMetric.Gpu; return true;
            case "ram": metric = PillMetric.Ram; return true;
            case "disk": metric = PillMetric.Disk; return true;
            case "battery": metric = PillMetric.Battery; return true;
            case "network": metric = PillMetric.Network; return true;
            case "mode": metric = PillMetric.Mode; return true;
            default: metric = default; return false;
        }
    }

    /// <summary>Rótulo curto em português do Brasil para checkboxes e submenu da pílula.</summary>
    public static string DisplayName(PillMetric metric) => metric switch
    {
        PillMetric.Temp => "Temperatura",
        PillMetric.Cpu => "CPU",
        PillMetric.Gpu => "GPU",
        PillMetric.Ram => "RAM",
        PillMetric.Disk => "Disco",
        PillMetric.Battery => "Bateria",
        PillMetric.Network => "Rede",
        PillMetric.Mode => "Modo de energia",
        _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, null),
    };

    /// <summary>Rótulo descritivo lido por leitores de tela para cada indicador.</summary>
    public static string AccessibleLabel(PillMetric metric) => metric switch
    {
        PillMetric.Temp => "Temperatura",
        PillMetric.Cpu => "Processador",
        PillMetric.Gpu => "GPU",
        PillMetric.Ram => "Memória RAM",
        PillMetric.Disk => "Disco",
        PillMetric.Battery => "Bateria",
        PillMetric.Network => "Rede",
        PillMetric.Mode => "Modo de energia",
        _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, null),
    };

    /// <summary>Normaliza uma coleção de métricas para a ordem canônica sem duplicatas; cai no padrão se vazia.</summary>
    public static PillMetric[] Normalize(IEnumerable<PillMetric>? metrics)
    {
        if (metrics is null) return [.. Default];
        var selected = new HashSet<PillMetric>();
        foreach (var m in metrics)
        {
            if (Enum.IsDefined(m))
                selected.Add(m);
        }
        if (selected.Count == 0) return [.. Default];
        return All.Where(selected.Contains).ToArray();
    }

    /// <summary>Resolve os IDs persistidos em <c>settings.json</c> para a lista ativa em ordem canônica.</summary>
    public static PillMetric[] Resolve(IEnumerable<string>? ids)
    {
        if (ids is null) return [.. Default];
        var selected = new HashSet<PillMetric>();
        foreach (var id in ids)
        {
            if (TryParse(id, out var metric))
                selected.Add(metric);
        }
        if (selected.Count == 0) return [.. Default];
        return All.Where(selected.Contains).ToArray();
    }

    /// <summary>Normaliza IDs brutos para lista canônica de strings; restaura os 6 padrões quando nenhum ID é válido.</summary>
    public static List<string> NormalizeToIds(IEnumerable<string>? ids) =>
        ToIds(Resolve(ids));

    /// <summary>Converte métricas para IDs JSON canônicos em ordem fixa.</summary>
    public static List<string> ToIds(IEnumerable<PillMetric>? metrics) =>
        [.. Normalize(metrics).Select(Id)];

    /// <summary>Alterna um indicador mantendo a ordem canônica; retorna <c>null</c> se tentarem remover o último ativo.</summary>
    public static List<string>? Toggle(IEnumerable<string>? currentIds, PillMetric metric)
    {
        var current = Resolve(currentIds);
        bool enabled = Contains(current, metric);
        if (enabled && current.Length <= 1)
            return null;

        var next = enabled
            ? current.Where(m => m != metric)
            : current.Append(metric);
        return ToIds(next);
    }

    public static bool Contains(IReadOnlyList<PillMetric> metrics, PillMetric target)
    {
        for (int i = 0; i < metrics.Count; i++)
        {
            if (metrics[i] == target)
                return true;
        }
        return false;
    }
}

/// <summary>Uma linha da pílula: retângulo total, onde vai o valor e (nas métricas) o medidor de 3 px.</summary>
internal readonly record struct PillItem(Rectangle Row, Rectangle Value, Rectangle? Meter);

/// <summary>
/// Layout da pílula (DESIGN.md): vertical com 40 px de largura e linhas de 32 px, ou horizontal com os mesmos
/// itens lado a lado. Um só código para as duas orientações; tudo em pixels de 96 DPI vezes <c>scale</c>.
/// Itens padrão: 0 temperatura, 1 CPU, 2 GPU, 3 RAM, 4 disco, 5 modo (o ponto fica em <see cref="PillItem.Value"/>).
/// </summary>
internal static class PillLayout
{
    public const int ItemCount = 6, Temp = 0, Cpu = 1, Gpu = 2, Ram = 3, Disk = 4, Mode = 5;

    private const int Thickness = 40, MetricLong = 32, ModeLong = 22, HorizontalMetric = 36, HorizontalNetwork = 46, HorizontalMode = 26, MeterPx = 3, DotPx = 7;

    public static (Size Size, PillItem[] Items) Compute(Orientation orientation, float scale) =>
        Compute(orientation, scale, PillMetrics.Default);

    public static (Size Size, PillItem[] Items) Compute(Orientation orientation, float scale, IReadOnlyList<PillMetric>? metrics)
    {
        var active = metrics is { Count: > 0 } ? metrics : PillMetrics.Default;
        int S(int v) => (int)Math.Round(v * scale);
        bool vertical = orientation == Orientation.Vertical;
        int thick = S(Thickness), meter = Math.Max(1, S(MeterPx)), pad = S(2);
        var items = new PillItem[active.Count];
        int pos = 0;
        for (int i = 0; i < active.Count; i++)
        {
            var metric = active[i];
            bool isMode = metric == PillMetric.Mode;
            int len = S(vertical
                ? (isMode ? ModeLong : MetricLong)
                : (isMode ? HorizontalMode : metric == PillMetric.Network ? HorizontalNetwork : HorizontalMetric));
            var row = vertical ? new Rectangle(0, pos, thick, len) : new Rectangle(pos, 0, len, thick);
            pos += len;
            if (isMode)
            {
                int d = S(DotPx);
                items[i] = new PillItem(row, new Rectangle(row.X + (row.Width - d) / 2, row.Y + (row.Height - d) / 2, d, d), null);
            }
            else if (metric is PillMetric.Temp or PillMetric.Network)
                items[i] = new PillItem(row, Rectangle.Inflate(row, -pad, -pad), null);
            else if (vertical) // medidor embaixo do número
                items[i] = new PillItem(row,
                    new Rectangle(row.X + pad, row.Y + pad, row.Width - 2 * pad, row.Height - 3 * pad - meter),
                    new Rectangle(row.X + S(6), row.Bottom - pad - meter, row.Width - S(12), meter));
            else // medidor à esquerda do número
                items[i] = new PillItem(row,
                    new Rectangle(row.X + pad + meter + pad, row.Y + pad, row.Width - 3 * pad - meter, row.Height - 2 * pad),
                    new Rectangle(row.X + pad, row.Y + S(6), meter, row.Height - S(12)));
        }
        var size = vertical ? new Size(thick, pos) : new Size(pos, thick);
        return (size, items);
    }
}
