using System.Collections.Concurrent;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Flow;

namespace CraftingAssistant.Gil;

/// <summary>Um material (ou grupo) do custo.</summary>
public sealed record CostLine(uint ItemId, long Units, long Needed, long Gil, string Where, bool Missing);

/// <summary>Resultado para uma quantidade, com a rota de compra real.</summary>
public sealed record QtyPoint(int Qty, long Cost, long Profit, double Days, double PerDay, int Safety, Verdict Verdict);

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
    /// <summary>Intermediários comprados prontos por sair mais barato, e quanto isso economiza.</summary>
    public List<uint> BoughtReady { get; init; } = new();
    public long Saved { get; init; }
    public List<QtyPoint> Curve { get; init; } = new();
    /// <summary>Menor quantidade que chega perto do melhor lucro por dia (null = nenhuma compensa).</summary>
    public int? BestQty { get; init; }
    /// <summary>Falso se falta nível ou livro para craftar este item.</summary>
    public bool CanCraft { get; init; } = true;
    public DateTime At { get; } = DateTime.Now;
}

/// <summary>Busca os dados (receita, custo de compra, mercado) e chama o GilAnalyzer. Uma análise ou busca por vez.</summary>
public sealed class GilService
{
    static readonly int[] Steps = { 1, 2, 3, 5, 7, 10, 15, 20, 30, 40, 50, 75, 99, 150, 200, 300, 500, 999 };
    const int CurveDays = 7;            // não sugere mais do que o mundo compra em uma semana
    const double NearBest = 0.9;        // prefere menos unidades se já rendem 90% do melhor lucro por dia

    readonly BuyerView buyer; readonly GameData data; readonly StockTracker stock; readonly CrafterConfig crafter;
    readonly ConcurrentQueue<Action> results = new();   // aplicado no desenho da tela (thread do jogo)
    CancellationTokenSource? cancel;

    public GilService(BuyerView buyer, GameData data, StockTracker stock, CrafterConfig crafter) { this.buyer = buyer; this.data = data; this.stock = stock; this.crafter = crafter; }

    public bool Busy { get; private set; }
    public bool Hunting { get; private set; }
    /// <summary>Andamento do caçador, de 0 a 1.</summary>
    public float Progress { get; private set; }
    public string Status { get; private set; } = "";
    public bool Failed { get; private set; }
    public GilReport? Current { get; set; }
    /// <summary>Tudo o que foi analisado nesta sessão (a análise nova de um item substitui a anterior).</summary>
    public List<GilReport> Reports { get; } = new();

    public void Apply() { while (results.TryDequeue(out var a)) a(); }
    public void Cancel() => cancel?.Cancel();

    /// <summary>Dá para vender no Market Board?</summary>
    public bool Sellable(uint id) => data.Sellable(id);
    public bool CanBeHq(uint id) => data.GetItem(id)?.CanBeHq ?? false;

    sealed record Item(uint Id, EntryKind Kind, int Qty, bool Hq);

    // tudo o que é lido do jogo, antes de sair da thread dele
    sealed record Context(bool UseStock, Dictionary<uint, long> Owned, HashSet<string> Mine, string World, HashSet<uint>? Known, bool Compare)
    {
        public long Budget { get; init; }
        /// <summary>Troca a quantidade pedida pela ideal.</summary>
        public bool PickBest { get; init; }
    }

    Context Read(bool useStock) => new(useStock, useStock ? stock.Totals() : new(), stock.Retainers.Values.Select(r => r.Name).Where(n => n != "").ToHashSet(),
        buyer.HomeWorld, data.KnownRecipes(), crafter.BuyIntermediates);

    void Begin(bool hunting)
    {
        Busy = true; Hunting = hunting; Failed = false; Progress = 0; Status = "";
        cancel?.Dispose(); cancel = new CancellationTokenSource();
    }

    void End(string status, bool failed) => results.Enqueue(() => { Busy = false; Hunting = false; Status = status; Failed = failed; });

    void Add(GilReport rep)
    {
        Reports.RemoveAll(o => o.ItemId == rep.ItemId && o.Kind == rep.Kind && o.Result.In.Hq == rep.Result.In.Hq);
        Reports.Add(rep);
    }

    public void Analyze(IReadOnlyList<(uint Id, EntryKind Kind, int Qty, bool Hq)> items, bool useStock)
    {
        if (Busy || items.Count == 0) return;
        Begin(false);
        var ctx = Read(useStock); var stop = cancel!.Token;
        _ = Task.Run(async () =>
        {
            int failed = 0; string error = "";
            for (int i = 0; i < items.Count && !stop.IsCancellationRequested; i++)
            {
                var it = items[i];
                var prefix = items.Count > 1 ? $"({i + 1}/{items.Count}) " : "";
                results.Enqueue(() => Status = prefix + T("Analyzing ", "Analisando ") + data.Name(it.Id) + "...");
                try
                {
                    var rep = await Run(new Item(it.Id, it.Kind, it.Qty, it.Hq), ctx);
                    results.Enqueue(() => { Add(rep); Current = rep; });
                }
                catch (Exception e) { failed++; error = e.Message; Plugin.Log.Error(e, "Crafting Assistant: análise de gil"); }
            }
            // lista inteira: mostra a melhor no fim
            results.Enqueue(() => { if (items.Count > 1 && Reports.Count > 0) Current = Reports.OrderByDescending(Rank).First(); });
            End(failed == 0 ? "" : T($"{failed} item(s) could not be analyzed: ", $"{failed} item(ns) não puderam ser analisados: ") + error, failed > 0);
        });
    }

    /// <summary>Receitas que o caçador olha com esses filtros. Null = sem personagem logado.</summary>
    public List<uint>? HuntPool(int jobMask, int minLevel) => data.KnownRecipes() is { } known ? Pool(known, jobMask, minLevel) : null;

    List<uint> Pool(IReadOnlySet<uint> known, int jobMask, int minLevel) =>
        known.Where(id => (jobMask >> data.Job(id) & 1) != 0 && data.RecipeLevel(id) >= minLevel && data.Sellable(id)).ToList();

    /// <summary>Procura, entre as receitas que você sabe fazer, as que mais rendem gil.</summary>
    public void Hunt(int jobMask, int minLevel, long budget)
    {
        if (Busy) return;
        var ctx = Read(false) with { Budget = budget, PickBest = true };
        if (ctx.Known == null) { Status = T("Log in with your character first.", "Entre com o seu personagem primeiro."); Failed = true; return; }
        var pool = Pool(ctx.Known, jobMask, minLevel);
        if (pool.Count == 0) { Status = T("None of your recipes match these filters.", "Nenhuma receita sua passa nesses filtros."); Failed = true; return; }
        StartHunt(ctx, pool);
    }

    void StartHunt(Context ctx, List<uint> pool)
    {
        Begin(true);
        var stop = cancel!.Token; var quick = crafter.QuickSynth; var npc = buyer.NpcPrice(Game.Territory);
        _ = Task.Run(async () =>
        {
            try
            {
                results.Enqueue(() => Status = T($"Looking up prices for {pool.Count:N0} recipes...", $"Consultando os preços de {pool.Count:N0} receitas..."));
                var ids = GilHunter.WithIngredients(pool, data).Where(data.Sellable).ToList();
                await Universalis.LoadMeta();
                var prices = await Universalis.Summaries(ctx.World, ids, buyer.CrossDc, f => results.Enqueue(() => Progress = f * 0.6f), stop);
                var finalists = GilHunter.Shortlist(pool, data, prices, npc, ctx.Known, quick, ctx.Budget);

                int done = 0, failed = 0, good = 0;
                await Parallel.ForEachAsync(finalists, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop }, async (c, _) =>
                {
                    try
                    {
                        var rep = await Run(new Item(c.Id, EntryKind.Recipe, 1, c.Hq), ctx);
                        if (rep.Result.Verdict >= Verdict.Caution) { Interlocked.Increment(ref good); results.Enqueue(() => Add(rep)); }
                    }
                    catch (Exception e) { Interlocked.Increment(ref failed); Plugin.Log.Error(e, "Crafting Assistant: caçador"); }
                    int n = Interlocked.Increment(ref done);
                    results.Enqueue(() => { Progress = 0.6f + 0.4f * n / finalists.Count; Status = T($"Analyzing the best ones: {n} of {finalists.Count}...", $"Analisando as melhores: {n} de {finalists.Count}..."); });
                });
                End((good > 0 ? T($"{pool.Count:N0} recipes checked, {good} worth it.", $"{pool.Count:N0} receitas olhadas, {good} valem a pena.")
                              : T($"{pool.Count:N0} recipes checked, none worth it with these filters.", $"{pool.Count:N0} receitas olhadas, nenhuma vale a pena com esses filtros."))
                    + (failed > 0 ? T($" {failed} could not be analyzed.", $" {failed} não puderam ser analisadas.") : ""), failed > 0);
            }
            catch (OperationCanceledException) { End(T("Stopped.", "Parado."), false); }
            catch (Exception e) { Plugin.Log.Error(e, "Crafting Assistant: caçador"); End(T("Error: ", "Erro: ") + e.Message, true); }
        });
    }

    /// <summary>Ordem do ranking: primeiro o veredito, depois o lucro por dia.</summary>
    public static double Rank(GilReport r) => (int)r.Result.Verdict * 1e12 + Math.Clamp(r.Result.GilPerDay, -1e11, 1e11);

    // receita que rende várias unidades: o que sai a mais também é vendido
    int Round(Item it, int qty) { if (it.Kind != EntryKind.Recipe) return qty; var y = data.Yield(it.Id); return (qty + y - 1) / y * y; }

    async Task<GilReport> Run(Item it, Context ctx)
    {
        var market = await Universalis.Market(ctx.World, it.Id);
        GilResult Result(int qty, long cost, long? used, bool complete) => GilAnalyzer.Analyze(new GilInput
        {
            Qty = qty, Hq = it.Hq, Cost = cost, UsedCost = used, CostComplete = complete, Market = market, MyRetainers = ctx.Mine,
        });
        // os mesmos materiais e a mesma rota da aba Fazer tudo (limites enormes = uma etapa só)
        CraftRequest Request(int qty)
        {
            var entries = new[] { new CraftEntry { ItemId = it.Id, Quantity = qty, Kind = it.Kind } };
            return new CraftRequest(entries, ctx.Owned, false, ctx.UseStock, 1_000_000, 100_000_000)
            { Compare = ctx.Compare, CannotCraft = ctx.Compare ? MakeOrBuy.CannotCraft(entries, data, ctx.Known) : new HashSet<uint>() };
        }

        // ---------- quantidade ideal ----------
        int qty = Round(it, it.Qty);
        int most = Round(it, (int)Math.Clamp(Math.Ceiling(Result(1, 0, null, true).UnitsPerDay * CurveDays), 1, Steps[^1]));
        // busca de uma vez as ofertas para a maior quantidade; as rotas abaixo aproveitam
        var biggest = Request(Math.Max(most, qty)).Build(data, null);
        await buyer.PricesAsync(FlowEngine.BuyList(biggest, ctx.Owned, data).Concat(ctx.Compare ? MakeOrBuy.Candidates(biggest, data) : new()).ToList());
        Task<MadePlan> Decide(int q) => MakeOrBuy.Decide(Request(q), data, buyer, _ => { }, anyOverspend: true);
        var plans = new Dictionary<int, MadePlan>();
        var curve = new List<QtyPoint>();
        foreach (var q in Steps.Append(most).Select(s => Round(it, s)).Where(q => q <= most).Distinct().Order())
        {
            var plan = plans[q] = await Decide(q);
            var gil = plan.Route?.Total ?? 0;
            if (plan.Route?.Skipped.Count > 0 || (ctx.Budget > 0 && gil > ctx.Budget)) break;   // quantidades maiores também não dariam
            var p = Result(q, gil, null, true);
            curve.Add(new QtyPoint(q, gil, p.ProfitExpected, p.DaysLikely, p.GilPerDay, p.Safety, p.Verdict));
        }
        var fit = curve.Where(p => p.Verdict >= Verdict.Caution && p.Days <= CurveDays).ToList();
        int? best = fit.Count == 0 ? null : fit.First(p => p.PerDay >= fit.Max(o => o.PerDay) * NearBest).Qty;
        if (ctx.PickBest) qty = best ?? Round(it, 1);

        // ---------- detalhes da quantidade escolhida ----------
        var ready = buyer.ReadyMadeAsync(it.Id, qty, it.Hq);
        var made = plans.GetValueOrDefault(qty) ?? await Decide(qty);
        var costs = new List<CostLine>();
        if (made.Route is { } route)
        {
            var bought = route.Stops.SelectMany(s => s.Buys).ToLookup(b => b.Item.Id);
            foreach (var n in made.ToBuy)
            {
                var npc = route.Vendor.FirstOrDefault(o => o.Item.Id == n.Id);
                if (npc != null) { costs.Add(new(n.Id, n.Qty, n.Qty, npc.Vendor.Price * n.Qty, "NPC " + npc.Vendor.NpcName, false)); continue; }
                var b = bought[n.Id].ToList();
                costs.Add(new(n.Id, b.Sum(o => (long)o.Offer.Qty), n.Qty, b.Sum(o => o.Offer.Total), string.Join(", ", b.Select(o => o.Offer.World).Distinct()), b.Count == 0));
            }
        }
        var r = await ready;
        var usedCost = costs.Sum(c => c.Units > c.Needed ? (long)Math.Ceiling((double)c.Gil * c.Needed / c.Units) : c.Gil);
        return new GilReport
        {
            ItemId = it.Id, Kind = it.Kind, Result = Result(qty, costs.Sum(c => c.Gil), usedCost, costs.All(c => !c.Missing)), Costs = costs, UsedStock = ctx.UseStock,
            ReadyMade = r?.Cost, ReadyMadeWorlds = r?.Worlds ?? "", Curve = curve, BestQty = best, Saved = made.Saved,
            BoughtReady = made.ToBuy.Select(n => n.Id).Where(made.Plan.Buy.Contains).ToList(),
            CanCraft = it.Kind == EntryKind.Workshop || ctx.Known?.Contains(it.Id) != false,
        };
    }
}
