using System.Collections.Concurrent;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Flow;

namespace CraftingAssistant.Gil;

/// <summary>Um material (ou grupo) do custo.</summary>
public sealed record CostLine(uint ItemId, long Units, long Needed, long Gil, string Where, bool Missing);

public sealed class GilReport
{
    public required uint ItemId { get; init; }
    public required EntryKind Kind { get; init; }
    public required GilResult Result { get; init; }
    public required List<CostLine> Costs { get; init; }
    public bool UsedStock { get; init; }
    /// <summary>Comprar o item já pronto na sua região, com taxa (null = não há essa quantidade à venda).</summary>
    public long? ReadyMade { get; init; }
    public string ReadyMadeWorlds { get; init; } = "";
    public DateTime At { get; } = DateTime.Now;
}

/// <summary>Busca os dados (receita, custo de compra, mercado) e chama o GilAnalyzer. Uma análise por vez.</summary>
public sealed class GilService
{
    readonly BuyerView buyer; readonly GameData data; readonly StockTracker stock;
    readonly ConcurrentQueue<Action> results = new();   // aplicado no desenho da tela (thread do jogo)

    public GilService(BuyerView buyer, GameData data, StockTracker stock) { this.buyer = buyer; this.data = data; this.stock = stock; }

    public bool Busy { get; private set; }
    public string Status { get; private set; } = "";
    public GilReport? Current { get; set; }
    /// <summary>Tudo o que foi analisado nesta sessão (a análise nova de um item substitui a anterior).</summary>
    public List<GilReport> Reports { get; } = new();

    public void Apply() { while (results.TryDequeue(out var a)) a(); }

    /// <summary>Dá para vender no Market Board?</summary>
    public bool Sellable(uint id) => data.GetItem(id) is { } it && it.ItemSearchCategory.RowId != 0 && !it.IsUntradable;
    public bool CanBeHq(uint id) => data.GetItem(id)?.CanBeHq ?? false;

    public void Analyze(IReadOnlyList<(uint Id, EntryKind Kind, int Qty, bool Hq)> items, bool useStock)
    {
        if (Busy || items.Count == 0) return;
        Busy = true;
        // tudo o que lê o jogo acontece aqui (thread do jogo)
        var owned = useStock ? stock.Totals() : new Dictionary<uint, long>();
        var mine = stock.Retainers.Values.Select(r => r.Name).Where(n => n != "").ToHashSet();
        var world = buyer.HomeWorld;
        _ = Task.Run(async () =>
        {
            int failed = 0; string error = "";
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var prefix = items.Count > 1 ? $"({i + 1}/{items.Count}) " : "";
                results.Enqueue(() => Status = prefix + T("Analyzing ", "Analisando ") + data.Name(it.Id) + "...");
                try
                {
                    var rep = await Run(it.Id, it.Kind, it.Qty, it.Hq, useStock, owned, mine, world);
                    results.Enqueue(() =>
                    {
                        Reports.RemoveAll(o => o.ItemId == rep.ItemId && o.Kind == rep.Kind && o.Result.In.Hq == rep.Result.In.Hq);
                        Reports.Add(rep); Current = rep;
                    });
                }
                catch (Exception e)
                {
                    failed++; error = e.Message;
                    Plugin.Log.Error(e, "Crafting Assistant: análise de gil");
                }
            }
            results.Enqueue(() =>
            {
                Busy = false;
                Status = failed == 0 ? "" : T($"{failed} item(s) could not be analyzed: ", $"{failed} item(ns) não puderam ser analisados: ") + error;
                // lista inteira: mostra a melhor no fim
                if (items.Count > 1 && Reports.Count > 0) Current = Reports.OrderByDescending(Rank).First();
            });
        });
    }

    /// <summary>Ordem do ranking: primeiro o veredito, depois o lucro por dia.</summary>
    public static double Rank(GilReport r) => (int)r.Result.Verdict * 1e12 + Math.Clamp(r.Result.GilPerDay, -1e11, 1e11);

    async Task<GilReport> Run(uint id, EntryKind kind, int qty, bool hq, bool useStock, Dictionary<uint, long> owned, HashSet<string> mine, string world)
    {
        // receita que rende várias unidades: o que sai a mais também é vendido
        if (kind == EntryKind.Recipe) { var y = data.Yield(id); qty = (qty + y - 1) / y * y; }
        // custo: os mesmos materiais e a mesma rota da aba Fazer tudo (limites enormes = uma etapa só)
        var entry = new CraftEntry { ItemId = id, Quantity = qty, Kind = kind };
        var plan = BatchPlanner.Build(new[] { entry }, data, owned, false, useStock, 1_000_000, 100_000_000);
        var need = FlowEngine.BuyList(plan, owned, data);
        var market = Universalis.Market(world, id);
        var ready = buyer.ReadyMadeAsync(id, qty, hq);
        var route = need.Count > 0 ? await buyer.PlanAsync(need, _ => { }, anyOverspend: true) : null;

        var costs = new List<CostLine>();
        if (route != null)
        {
            var bought = route.Stops.SelectMany(s => s.Buys).ToLookup(b => b.Item.Id);
            foreach (var n in need)
            {
                var npc = route.Vendor.FirstOrDefault(o => o.Item.Id == n.Id);
                if (npc != null) { costs.Add(new(n.Id, n.Qty, n.Qty, npc.Vendor.Price * n.Qty, "NPC " + npc.Vendor.NpcName, false)); continue; }
                var b = bought[n.Id].ToList();
                costs.Add(new(n.Id, b.Sum(o => (long)o.Offer.Qty), n.Qty, GilAnalyzer.WithBuyerTax(b.Sum(o => o.Offer.Price * o.Offer.Qty)),
                    string.Join(", ", b.Select(o => o.Offer.World).Distinct()), b.Count == 0));
            }
        }
        var r = await ready;
        var result = GilAnalyzer.Analyze(new GilInput
        {
            Qty = qty, Hq = hq, Cost = costs.Sum(c => c.Gil), UsedCost = costs.Sum(c => c.Units > c.Needed ? (long)Math.Ceiling((double)c.Gil * c.Needed / c.Units) : c.Gil), CostComplete = costs.All(c => !c.Missing), Market = await market, MyRetainers = mine,
        });
        return new GilReport { ItemId = id, Kind = kind, Result = result, Costs = costs, UsedStock = useStock, ReadyMade = r?.Cost, ReadyMadeWorlds = r?.Worlds ?? "" };
    }
}
