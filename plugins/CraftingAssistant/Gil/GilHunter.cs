using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;

namespace CraftingAssistant.Gil;

/// <summary>Resumo de um lado (NQ ou HQ) de um item: o seu mundo e a área onde você compra.</summary>
public sealed record PriceSide(double? Lowest, double? Average, double PerDay, double? NearLowest, double? NearAverage)
{
    /// <summary>Preço de venda cauteloso no seu mundo. Null = sem vendas recentes.</summary>
    public double? SellPrice
    {
        get
        {
            if (Average is not { } avg) return null;
            var p = Lowest is { } low ? Math.Min(low, avg) : avg;
            return NearAverage is { } near ? Math.Min(p, near * 3) : p;   // média local fora da realidade (venda absurda)
        }
    }

    /// <summary>Preço de compra: o menor da área, desde que não seja uma oferta isca de poucas unidades.</summary>
    public double? Buy => NearLowest is { } low ? Math.Max(low, (NearAverage ?? 0) * 0.6) : null;
}

public sealed record PriceSummary(PriceSide Nq, PriceSide Hq)
{
    public double? BuyPrice => Nq.Buy is { } n ? Math.Min(n, Hq.Buy ?? n) : Hq.Buy;
}

/// <summary>
/// Primeira peneira do caçador: com os preços resumidos do Universalis, estima o lucro de todas as receitas e separa
/// as mais promissoras. A análise completa de cada uma vem depois; aqui o que importa é não gastar consulta à toa.
/// </summary>
public static class GilHunter
{
    public const int Finalists = 60;
    const double MinPerDay = 0.1;     // menos que isso é uma venda a cada 10 dias ou mais

    public sealed record Candidate(uint Id, EntryKind Kind, bool Hq, double PerDay);

    /// <summary>O que entra direto no produto: ingredientes da receita ou tudo o que o projeto do workshop pede.</summary>
    static IEnumerable<(uint ItemId, int Amount)> Parts(uint id, EntryKind kind, GameData data) => kind == EntryKind.Workshop ? data.WorkshopSupplies(id) : data.Ingredients(id);

    /// <summary>Todos os itens cujo preço é preciso: os produtos e tudo o que entra neles.</summary>
    public static HashSet<uint> WithIngredients(IEnumerable<(uint Id, EntryKind Kind)> products, GameData data)
    {
        var all = products.Select(p => p.Id).ToHashSet(); var seen = new HashSet<uint>();
        var stack = new Stack<uint>(products.SelectMany(p => Parts(p.Id, p.Kind, data)).Select(p => p.ItemId));
        while (stack.TryPop(out var id))
            if (seen.Add(id)) { all.Add(id); foreach (var (child, _) in data.Ingredients(id)) stack.Push(child); }
        return all;
    }

    public static List<Candidate> Shortlist(IEnumerable<(uint Id, EntryKind Kind)> products, GameData data, IReadOnlyDictionary<uint, PriceSummary> prices,
        Func<uint, long?> npc, IReadOnlySet<uint>? known, bool quickSynth, long budget)
    {
        var memo = new Dictionary<uint, double>();

        // custo por unidade: o mais barato entre comprar, NPC e craftar
        double Unit(uint id)
        {
            if (memo.TryGetValue(id, out var c)) return c;
            memo[id] = double.PositiveInfinity;   // receita que depende dela mesma não conta
            double best = double.PositiveInfinity;
            if (prices.TryGetValue(id, out var p) && p.BuyPrice is { } buy) best = MarketTax.WithBuyerTax((long)Math.Ceiling(buy));
            if (npc(id) is { } n) best = Math.Min(best, n);
            if (data.Craftable(id) && known?.Contains(id) != false) best = Math.Min(best, Craft(id, EntryKind.Recipe));
            return memo[id] = best;
        }
        double Craft(uint id, EntryKind kind) => Parts(id, kind, data).Sum(x => Unit(x.ItemId) * x.Amount) / (kind == EntryKind.Workshop ? 1 : data.Yield(id));

        var found = new List<Candidate>();
        foreach (var (id, kind) in products)
        {
            if (!prices.TryGetValue(id, out var p)) continue;
            bool hq = !quickSynth && data.GetItem(id)?.CanBeHq == true;
            var side = hq ? p.Hq : p.Nq;
            if (side.PerDay < MinPerDay || side.SellPrice is not { } sell) continue;
            double cost = Craft(id, kind);
            if (double.IsInfinity(cost) || cost <= 0 || (budget > 0 && cost > budget)) continue;
            double profit = sell * (1 - MarketTax.Percent / 100.0) - cost;
            if (profit < cost * 0.05) continue;
            found.Add(new Candidate(id, kind, hq, profit * side.PerDay));
        }
        return found.OrderByDescending(c => c.PerDay).Take(Finalists).ToList();
    }
}
