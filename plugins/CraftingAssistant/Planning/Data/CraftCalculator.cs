namespace CraftingAssistant.Planning.Data;

public sealed class FinalLine
{
    public CraftListEntry Entry { get; init; } = null!;
    public long Have { get; set; }
    public long Remaining => Math.Max(0, Entry.Quantity - Have);
}

public sealed class MaterialLine
{
    public uint ItemId { get; init; }
    public int Level { get; set; }
    /// <summary>Quantidade total necessária deste item.</summary>
    public long Required { get; set; }
    /// <summary>Quantidade coberta pelo que você já tem.</summary>
    public long Have { get; set; }
    /// <summary>Quantidade que você ainda vai produzir via craft (múltiplo do rendimento da receita).</summary>
    public long ToCraft { get; set; }
    public bool Craftable { get; init; }
    public long Missing => Math.Max(0, Required - Have);
    public bool Done => Missing == 0;
}

public sealed class CalcResult
{
    public List<FinalLine> Finals { get; } = new();
    /// <summary>Itens que você precisa craftar no caminho (ordenados do mais próximo do produto final ao mais básico).</summary>
    public List<MaterialLine> Intermediates { get; } = new();
    /// <summary>Materiais base: coletáveis, comprados, drops etc.</summary>
    public List<MaterialLine> Raw { get; } = new();
    public List<MaterialLine> Crystals { get; } = new();
}

/// <summary>
/// Expande a lista em árvore de materiais, estilo Teamcraft:
/// 1) desconta o que você já tem dos produtos finais;
/// 2) agrega a demanda por item processando em ordem topológica (pai antes do filho),
///    assim rendimentos de receita (ex.: 3 por craft) são arredondados uma vez só;
/// 3) intermediários que você já tem são consumidos antes de expandir os materiais deles.
/// </summary>
public static class CraftCalculator
{
    private const int MaxDepth = 30;

    public static CalcResult Calculate(CraftList list, GameData data, Dictionary<uint, long> inventory, bool useIntermediates)
    {
        var result = new CalcResult();
        var pool = new Dictionary<uint, long>(inventory);

        long Take(uint id, long qty)
        {
            var available = pool.GetValueOrDefault(id);
            var taken = Math.Min(available, qty);
            pool[id] = available - taken;
            return taken;
        }

        var demand = new Dictionary<uint, long>();
        var level = new Dictionary<uint, int>();

        void Mark(uint id, int depth)
        {
            if (depth > MaxDepth)
                return;
            if (level.TryGetValue(id, out var existing) && existing >= depth)
                return;
            level[id] = depth;
            foreach (var (child, _) in data.ProduceIngredients(id))
                Mark(child, depth + 1);
        }

        // 1) Produtos finais
        foreach (var entry in list.Entries)
        {
            if (entry.Quantity <= 0)
                continue;

            var final = new FinalLine { Entry = entry };
            final.Have = Take(entry.ItemId, entry.Quantity);
            result.Finals.Add(final);

            var remaining = final.Remaining;
            if (remaining == 0)
                continue;

            IEnumerable<(uint ItemId, int Amount)> ingredients;
            long multiplier;
            if (entry.Kind == EntryKind.Workshop)
            {
                ingredients = data.WorkshopIngredients(entry.ItemId);
                multiplier = remaining;
            }
            else
            {
                ingredients = data.RecipeIngredients(entry.ItemId);
                var yield = data.RecipeYield(entry.ItemId);
                multiplier = (remaining + yield - 1) / yield;
            }

            foreach (var (id, amount) in ingredients)
            {
                demand[id] = demand.GetValueOrDefault(id) + amount * multiplier;
                Mark(id, 1);
            }
        }

        // 2) Processa por nível (o maior caminho a partir da raiz garante que todos os pais vêm antes)
        var lines = new Dictionary<uint, MaterialLine>();
        foreach (var id in level.OrderBy(kv => kv.Value).Select(kv => kv.Key))
        {
            var need = demand.GetValueOrDefault(id);
            if (need <= 0)
                continue;

            var craftable = data.IsProducible(id);
            var line = new MaterialLine { ItemId = id, Level = level[id], Craftable = craftable, Required = need };
            lines[id] = line;

            if (!craftable || useIntermediates)
                line.Have = Take(id, need);

            var missing = need - line.Have;
            if (!craftable || missing <= 0)
                continue;

            var yield = data.ProduceYield(id);
            var crafts = (missing + yield - 1) / yield;
            line.ToCraft = crafts * yield;
            foreach (var (child, amount) in data.ProduceIngredients(id))
                demand[child] = demand.GetValueOrDefault(child) + amount * crafts;
        }

        foreach (var line in lines.Values.OrderBy(l => l.Level).ThenBy(l => data.ItemName(l.ItemId)))
        {
            if (data.IsCrystal(line.ItemId))
                result.Crystals.Add(line);
            else if (line.Craftable)
                result.Intermediates.Add(line);
            else
                result.Raw.Add(line);
        }

        result.Raw.Sort((a, b) => string.Compare(data.ItemName(a.ItemId), data.ItemName(b.ItemId), StringComparison.OrdinalIgnoreCase));
        result.Crystals.Sort((a, b) => a.ItemId.CompareTo(b.ItemId));
        return result;
    }
}
