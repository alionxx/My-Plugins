using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;

namespace CraftingAssistant.Flow;

/// <summary>Preços já consultados, para comparar muitas combinações sem repetir consulta.</summary>
public sealed class PriceBook
{
    const int ExactUpTo = 500;   // acima disso, conta as unidades em grupos para a busca não ficar lenta

    readonly IReadOnlyDictionary<uint, List<Listing>> offers;
    readonly Func<uint, long?> npcPrice;
    readonly Dictionary<(uint, int), long?> costs = new();
    readonly Dictionary<uint, long?> npc = new();

    /// <param name="offers">Ofertas por item, da mais barata para a mais cara.</param>
    /// <param name="npcPrice">Preço por unidade num vendedor NPC (null = nenhum vende).</param>
    public PriceBook(IReadOnlyDictionary<uint, List<Listing>> offers, Func<uint, long?> npcPrice) { this.offers = offers; this.npcPrice = npcPrice; }

    // Pedido grande: a mesma busca, com as unidades em grupos (arredondando as pilhas para baixo, então nunca falta).
    // Compara com pegar as pilhas da mais barata para a mais cara, que é melhor quando há muitas pilhas pequenas.
    static long? Large(List<Listing> list, int qty)
    {
        int group = (qty + ExactUpTo - 1) / ExactUpTo;
        var lots = list.Where(l => l.Qty >= group).ToList();
        var grouped = lots.Select(l => l with { Price = (l.Price * l.Qty + l.Qty / group - 1) / (l.Qty / group), Qty = l.Qty / group }).ToList();
        long? best = Planner.Cheapest(grouped, (qty + group - 1) / group) is { } pick ? pick.idx.Sum(i => lots[i].Price * lots[i].Qty) : null;

        long sum = 0; int left = qty;
        foreach (var l in list) { if (left <= 0) break; sum += l.Price * l.Qty; left -= l.Qty; }
        return left <= 0 && (best == null || sum < best) ? sum : best;
    }

    /// <summary>Gil para comprar 'qty' unidades, com a taxa (null = não há essa quantidade à venda).</summary>
    public long? Cost(uint id, int qty)
    {
        if (qty <= 0) return 0;
        if (costs.TryGetValue((id, qty), out var known)) return known;
        long? best = null;
        if (offers.TryGetValue(id, out var list))
        {
            best = qty <= ExactUpTo ? Planner.Cheapest(list, qty)?.cost : Large(list, qty);
            if (best is { } b) best = MarketTax.WithBuyerTax(b);
        }
        if (!npc.TryGetValue(id, out var unit)) npc[id] = unit = npcPrice(id);
        if (unit is { } u && (best == null || u * qty <= best)) best = u * qty;
        return costs[(id, qty)] = best;
    }
}

/// <summary>O que calcular e com quais limites.</summary>
public sealed record CraftRequest(IReadOnlyList<CraftEntry> Entries, IReadOnlyDictionary<uint, long> Stock, bool UseFinals, bool UseIntermediates, int Slots, int Crystals)
{
    /// <summary>Comparar o preço de comprar cada intermediário pronto com o de craftá-lo.</summary>
    public bool Compare { get; init; }
    /// <summary>Intermediários que o personagem não consegue craftar: só dá para comprar.</summary>
    public IReadOnlySet<uint> CannotCraft { get; init; } = new HashSet<uint>();

    public BatchPlan Build(GameData data, IReadOnlySet<uint>? buy) => BatchPlanner.Build(Entries, data, new Dictionary<uint, long>(Stock), UseFinals, UseIntermediates, Slots, Crystals, buy);
}

/// <summary>Plano de craft com a rota de compra. Saved = gil a menos que craftando todos os intermediários.</summary>
public sealed record MadePlan(BatchPlan Plan, List<Need> ToBuy, PlanResult? Route, long Saved);

/// <summary>Decide, para cada intermediário, se sai mais barato comprar pronto ou craftar.</summary>
public static class MakeOrBuy
{
    // (itens que não dá para comprar, gil): menos faltas ganha; no empate, menos gil
    static (int Missing, long Gil) Price(CraftRequest q, GameData data, PriceBook prices, IReadOnlySet<uint>? buy)
    {
        int missing = 0; long gil = 0;
        foreach (var n in FlowEngine.BuyList(q.Build(data, buy), q.Stock, data))
            if (prices.Cost(n.Id, n.Qty) is { } c) gil += c; else missing++;
        return (missing, gil);
    }

    /// <summary>Intermediários (da receita mais básica à mais próxima do produto) que podem ser comprados prontos.</summary>
    public static List<Need> Candidates(BatchPlan all, GameData data) =>
        all.Batches.SelectMany(b => b.Crafts).Where(c => !all.Targets.ContainsKey(c.ItemId) && data.Sellable(c.ItemId)).GroupBy(c => c.ItemId)
            .OrderByDescending(g => g.Max(c => c.Depth)).ThenBy(g => g.Key)
            .Select(g => new Need(g.Key, data.Name(g.Key), g.Sum(c => c.Crafts * c.Yield))).ToList();

    /// <summary>
    /// Escolhe o que comprar pronto. Vai do mais básico ao mais próximo do produto, então cada item é comparado com
    /// o jeito mais barato de craftá-lo; repete até nada mais melhorar.
    /// </summary>
    public static (HashSet<uint> Buy, int Missing, long Gil) Choose(CraftRequest q, GameData data, PriceBook prices, IEnumerable<uint> candidates)
    {
        q = q with { Slots = 1_000_000, Crystals = 100_000_000 };   // para o preço, a divisão em etapas não importa
        var buy = q.CannotCraft.ToHashSet();
        var best = Price(q, data, prices, buy);
        var order = candidates.Where(id => !buy.Contains(id)).ToList();
        for (int pass = 0; pass < 3; pass++)
        {
            bool changed = false;
            foreach (var id in order)
            {
                if (!buy.Remove(id)) buy.Add(id);
                var trial = Price(q, data, prices, buy);
                if (trial.CompareTo(best) < 0) { best = trial; changed = true; }
                else if (!buy.Remove(id)) buy.Add(id);
            }
            if (!changed) break;
        }
        return (buy, best.Missing, best.Gil);
    }

    /// <summary>Plano + rota. Com 'Compare', monta as duas rotas (tudo craftado e a escolhida) e fica com a melhor.</summary>
    public static async Task<MadePlan> Decide(CraftRequest q, GameData data, BuyerView buyer, Action<string> progress, bool anyOverspend = false)
    {
        var all = q.Build(data, null);
        var need = FlowEngine.BuyList(all, q.Stock, data);
        if (need.Count == 0) return new MadePlan(all, need, null, 0);

        var candidates = q.Compare ? Candidates(all, data) : new();
        if (candidates.Count == 0) return new MadePlan(all, need, await buyer.PlanAsync(need, progress, anyOverspend), 0);

        progress(T("Comparing buying and crafting the intermediates...", "Comparando comprar e craftar os intermediários..."));
        var prices = await buyer.PricesAsync(need.Concat(candidates).ToList());
        var buy = Choose(q, data, prices, candidates.Select(c => c.Id)).Buy;
        var plainRoute = await buyer.PlanAsync(need, progress, anyOverspend);
        if (buy.Count == 0) return new MadePlan(all, need, plainRoute, 0);

        var plan = q.Build(data, buy);
        var toBuy = FlowEngine.BuyList(plan, q.Stock, data);
        var route = toBuy.Count == 0 ? null : await buyer.PlanAsync(toBuy, progress, anyOverspend);
        long plainGil = plainRoute.Total, gil = route?.Total ?? 0;
        // a rota real conta viagens e limites; se a escolha não se confirmar nela (gil + viagens), crafta tudo.
        // o que o personagem não sabe craftar continua sendo comprado
        bool worse = (route?.Skipped.Count ?? 0, gil + (route == null ? 0 : buyer.TripCost(route))).CompareTo((plainRoute.Skipped.Count, plainGil + buyer.TripCost(plainRoute))) >= 0;
        if (worse && q.CannotCraft.Count == 0) return new MadePlan(all, need, plainRoute, 0);
        return new MadePlan(plan, toBuy, route, plainRoute.Skipped.Count == 0 ? Math.Max(0, plainGil - gil) : 0);
    }

    /// <summary>Intermediários da árvore que o personagem não pode craftar (nível ou receita), pela lista de GameData.KnownRecipes.</summary>
    public static HashSet<uint> CannotCraft(IEnumerable<CraftEntry> entries, GameData data, IReadOnlySet<uint>? known)
    {
        var blocked = new HashSet<uint>(); var seen = new HashSet<uint>();
        if (known == null) return blocked;   // sem personagem logado: não sabe dizer
        void Walk(uint id)
        {
            foreach (var (child, _) in data.Ingredients(id))
            {
                if (!data.Craftable(child) || !seen.Add(child)) continue;
                if (!known.Contains(child) && data.Sellable(child)) blocked.Add(child); else Walk(child);
            }
        }
        foreach (var e in entries)
            if (e.Kind == EntryKind.Workshop) foreach (var (id, _) in data.WorkshopSupplies(e.ItemId)) Walk(id); else Walk(e.ItemId);
        return blocked;
    }
}
