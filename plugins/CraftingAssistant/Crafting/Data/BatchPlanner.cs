namespace CraftingAssistant.Crafting.Data;

/// <summary>Uma receita a mandar para o Artisan: 'Crafts' vezes, rendendo 'Crafts * Yield' unidades.</summary>
public sealed record CraftStep(uint ItemId, uint RecipeId, int Crafts, int Yield, int Depth, int Job);

/// <summary>Uma etapa: o que entra no inventário, o que é craftado (na ordem) e o que sai para os retainers.</summary>
public sealed class Batch
{
    public int Index { get; init; }
    /// <summary>Produtos da etapa (vão para os retainers no fim).</summary>
    public Dictionary<uint, long> Outputs { get; } = new();
    /// <summary>Materiais que precisam estar no inventário antes de craftar (inclui cristais e intermediários prontos).</summary>
    public Dictionary<uint, long> Materials { get; } = new();
    /// <summary>Intermediários já prontos (do estoque) que entram nesta etapa em vez de serem craftados.</summary>
    public Dictionary<uint, long> FromStock { get; } = new();
    /// <summary>Receitas na ordem de execução (as mais básicas primeiro).</summary>
    public List<CraftStep> Crafts { get; } = new();
    /// <summary>Pico estimado de espaços ocupados no inventário durante a etapa.</summary>
    public int PeakSlots { get; set; }

    public long CrystalNeed(uint id) => GameData.IsCrystal(id) ? Materials.GetValueOrDefault(id) : 0;
    public long MaxCrystal => Materials.Where(kv => GameData.IsCrystal(kv.Key)).Select(kv => kv.Value).DefaultIfEmpty(0).Max();
    public int TotalCrafts => Crafts.Sum(c => c.Crafts);
}

public sealed class BatchPlan
{
    public List<Batch> Batches { get; } = new();
    /// <summary>O que vai ser craftado no total (produto -> unidades).</summary>
    public Dictionary<uint, long> Targets { get; } = new();
    /// <summary>Produtos que você já tinha (descontados).</summary>
    public Dictionary<uint, long> AlreadyHave { get; } = new();
    /// <summary>Intermediários prontos usados em vez de craftar (soma das etapas).</summary>
    public Dictionary<uint, long> IntermediatesFromStock { get; } = new();
    /// <summary>Itens do workshop que não têm receita (precisam ser comprados/coletados à parte).</summary>
    public Dictionary<uint, long> NotCraftable { get; } = new();
    /// <summary>Materiais base que faltam no inventário + retainers lidos.</summary>
    public Dictionary<uint, long> Missing { get; } = new();
    /// <summary>Soma de materiais de todas as etapas.</summary>
    public Dictionary<uint, long> TotalMaterials { get; } = new();
    /// <summary>Intermediários que serão comprados prontos em vez de craftados.</summary>
    public IReadOnlySet<uint> Buy { get; init; } = new HashSet<uint>();
    /// <summary>Se os intermediários que você já tem entram no plano.</summary>
    public bool UsesOwnIntermediates { get; init; }
    public int SlotBudget { get; init; }
    public int CrystalBudget { get; init; }
    public string? Error { get; set; }
    public DateTime Created { get; } = DateTime.Now;
}

/// <summary>
/// Divide a lista no menor número de etapas em que cada uma cabe no inventário:
/// - cada cristal até o limite (9.999 menos a folga);
/// - pico de espaços ocupados (materiais + produtos ao longo da ordem de craft) até os espaços livres.
/// Cada produto é dividido igualmente entre as etapas, então todas ficam parecidas.
/// </summary>
public static class BatchPlanner
{
    const int MaxDepth = 30;

    public static BatchPlan Build(IReadOnlyList<CraftEntry> entries, GameData data, Dictionary<uint, long> stock,
                                  bool useFinals, bool useIntermediates, int slotBudget, int crystalBudget, IReadOnlySet<uint>? buy = null)
    {
        var plan = new BatchPlan { SlotBudget = slotBudget, CrystalBudget = crystalBudget, Buy = buy ?? new HashSet<uint>(), UsesOwnIntermediates = useIntermediates };
        // o que você já tem (inventário + retainers lidos); cada unidade só é usada uma vez
        var pool = new Dictionary<uint, long>(stock);

        // 1) produtos -> receitas craftáveis (projetos do workshop viram os itens que as fases pedem)
        var wanted = new Dictionary<uint, long>();
        foreach (var e in entries)
        {
            if (e.Quantity <= 0) continue;
            if (e.Kind == EntryKind.Workshop)
            {
                foreach (var (id, amount) in data.WorkshopSupplies(e.ItemId))
                {
                    var q = (long)amount * e.Quantity;
                    if (data.Craftable(id)) wanted[id] = wanted.GetValueOrDefault(id) + q;
                    else plan.NotCraftable[id] = plan.NotCraftable.GetValueOrDefault(id) + q;
                }
            }
            else if (data.Craftable(e.ItemId)) wanted[e.ItemId] = wanted.GetValueOrDefault(e.ItemId) + e.Quantity;
        }

        // 2) desconta produtos que você já tem
        foreach (var (id, q) in wanted)
        {
            var have = useFinals ? Math.Min(q, pool.GetValueOrDefault(id)) : 0;
            if (have > 0) { plan.AlreadyHave[id] = have; pool[id] -= have; }
            if (q - have > 0) plan.Targets[id] = q - have;
        }
        if (plan.Targets.Count == 0) return plan;
        // sem "usar intermediários": nada do estoque entra na árvore, tudo é craftado do zero
        if (!useIntermediates) pool = new Dictionary<uint, long>();

        // 3) menor número de etapas que cabe nos limites
        var targets = plan.Targets.OrderBy(kv => kv.Key).ToList();
        long maxUnits = targets.Max(t => t.Value);
        // estimativa inicial: cristais totais / limite
        var whole = Expand(targets.ToDictionary(t => t.Key, t => t.Value), data, new Dictionary<uint, long>(pool), 0, buy);
        long worstCrystal = whole.Materials.Where(kv => GameData.IsCrystal(kv.Key)).Select(kv => kv.Value).DefaultIfEmpty(0).Max();
        int k = (int)Math.Max(1, Math.Min(maxUnits, (worstCrystal + crystalBudget - 1) / Math.Max(1, crystalBudget)));
        // e pelos espaços: o pico da lista inteira dividido pelos espaços livres
        k = (int)Math.Max(k, Math.Min(maxUnits, (whole.PeakSlots + slotBudget - 1) / Math.Max(1, slotBudget)));

        for (; k <= maxUnits; k++)
        {
            var trial = Split(targets, k, data, pool, buy);
            if (trial.All(b => Fits(b, slotBudget, crystalBudget)))
            {
                plan.Batches.AddRange(trial);
                break;
            }
        }
        if (plan.Batches.Count == 0)
        {
            // nem uma unidade de cada por etapa cabe: monta uma etapa por unidade do maior e avisa
            plan.Error = T("Even split as much as possible, a step does not fit the limits. Free inventory space or lower the margin.", "Mesmo dividindo ao máximo, uma etapa não cabe nos limites. Libere espaço no inventário ou reduza a folga.");
            plan.Batches.AddRange(Split(targets, (int)maxUnits, data, pool, buy));
        }

        // 4) totais e o que falta no estoque
        foreach (var b in plan.Batches)
        {
            foreach (var (id, q) in b.Materials)
                plan.TotalMaterials[id] = plan.TotalMaterials.GetValueOrDefault(id) + q;
            foreach (var (id, q) in b.FromStock)
                plan.IntermediatesFromStock[id] = plan.IntermediatesFromStock.GetValueOrDefault(id) + q;
        }
        foreach (var (id, q) in plan.TotalMaterials)
        {
            if (data.Craftable(id) && !plan.Buy.Contains(id)) continue;      // intermediários tirados do estoque já foram conferidos
            var miss = q - stock.GetValueOrDefault(id);
            if (miss > 0) plan.Missing[id] = miss;
        }
        return plan;
    }

    // divide cada produto em k partes iguais; as sobras da divisão vão para etapas diferentes (rodízio)
    static List<Batch> Split(List<KeyValuePair<uint, long>> targets, int k, GameData data, Dictionary<uint, long> pool, IReadOnlySet<uint>? buy)
    {
        var parts = new List<Dictionary<uint, long>>();
        for (int i = 0; i < k; i++) parts.Add(new());
        int offset = 0;
        foreach (var (id, q) in targets)
        {
            long baseQ = q / k, extra = q % k;
            for (int i = 0; i < k; i++)
            {
                long n = baseQ + (((i - offset) % k + k) % k < extra ? 1 : 0);
                if (n > 0) parts[i][id] = n;
            }
            offset = (int)((offset + extra) % k);
        }
        var batchPool = new Dictionary<uint, long>(pool);   // intermediários prontos são consumidos em ordem
        var list = new List<Batch>();
        foreach (var p in parts.Where(p => p.Count > 0))
        {
            var b = Expand(p, data, batchPool, list.Count, buy);
            list.Add(b);
        }
        return list;
    }

    static bool Fits(Batch b, int slotBudget, int crystalBudget) =>
        b.MaxCrystal <= crystalBudget && b.PeakSlots <= slotBudget;

    /// <summary>Árvore de materiais de uma etapa (estilo Teamcraft, rendimento arredondado uma vez por item).</summary>
    public static Batch Expand(Dictionary<uint, long> outputs, GameData data, Dictionary<uint, long> pool, int index = 0, IReadOnlySet<uint>? buy = null)
    {
        var b = new Batch { Index = index };
        foreach (var (id, q) in outputs) b.Outputs[id] = q;

        var demand = new Dictionary<uint, long>(outputs);
        var depth = new Dictionary<uint, int>();
        void Mark(uint id, int d)
        {
            if (d > MaxDepth || (depth.TryGetValue(id, out var e) && e >= d)) return;
            depth[id] = d;
            foreach (var (child, _) in data.Ingredients(id)) Mark(child, d + 1);
        }
        foreach (var id in outputs.Keys) Mark(id, 0);

        foreach (var id in depth.OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList())
        {
            var need = demand.GetValueOrDefault(id);
            if (need <= 0) continue;
            bool isOutput = outputs.ContainsKey(id);
            if (!data.Craftable(id) || (!isOutput && buy?.Contains(id) == true))
            {
                b.Materials[id] = b.Materials.GetValueOrDefault(id) + need;
                continue;
            }
            if (!isOutput)
            {
                // intermediário que você já tem: retira do retainer em vez de craftar
                var take = Math.Min(need, pool.GetValueOrDefault(id));
                if (take > 0)
                {
                    pool[id] -= take; need -= take;
                    b.Materials[id] = b.Materials.GetValueOrDefault(id) + take;
                    b.FromStock[id] = b.FromStock.GetValueOrDefault(id) + take;
                }
                if (need <= 0) continue;
            }
            var y = data.Yield(id);
            var crafts = (need + y - 1) / y;
            b.Crafts.Add(new CraftStep(id, data.RecipeId(id), (int)crafts, y, depth[id], data.Job(id)));
            foreach (var (child, amount) in data.Ingredients(id))
                demand[child] = demand.GetValueOrDefault(child) + amount * crafts;
        }

        // mais fundo primeiro (sub-componentes antes de quem os usa); depois agrupa por job para trocar menos de classe
        var ordered = b.Crafts.OrderByDescending(c => c.Depth).ThenBy(c => c.Job).ThenBy(c => c.ItemId).ToList();
        b.Crafts.Clear(); b.Crafts.AddRange(ordered);
        b.PeakSlots = PeakSlots(b, data);
        return b;
    }

    static int Slots(Dictionary<uint, long> inv, GameData data)
    {
        int n = 0;
        foreach (var (id, q) in inv)
            if (q > 0 && !GameData.IsCrystal(id)) n += (int)((q + data.StackSize(id) - 1) / data.StackSize(id));
        return n;
    }

    // simula a etapa: começa com os materiais, cada receita consome ingredientes e gera produtos
    static int PeakSlots(Batch b, GameData data)
    {
        var inv = new Dictionary<uint, long>(b.Materials);
        int peak = Slots(inv, data);
        foreach (var c in b.Crafts)
        {
            var size = data.StackSize(c.ItemId);
            var outStacks = (int)(((long)c.Crafts * c.Yield + size - 1) / size);
            peak = Math.Max(peak, Slots(inv, data) + outStacks);   // durante a receita: ingredientes ainda + produtos novos
            foreach (var (child, amount) in data.Ingredients(c.ItemId))
                inv[child] = Math.Max(0, inv.GetValueOrDefault(child) - (long)amount * c.Crafts);
            inv[c.ItemId] = inv.GetValueOrDefault(c.ItemId) + (long)c.Crafts * c.Yield;
            peak = Math.Max(peak, Slots(inv, data));
        }
        return peak;
    }
}
