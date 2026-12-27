using System.Collections.Concurrent;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Flow;

namespace CraftingAssistant.Gil;

/// <summary>Um material (ou grupo) do custo.</summary>
public sealed record CostLine(uint ItemId, long Units, long Needed, long Gil, string Where, bool Missing);

/// <summary>Comprar material para 'Qty' unidades de cada vez, com a rota de compra real.</summary>
public sealed record QtyPoint(int Qty, long Invested, double UnitCost, double UnitProfit, double Days);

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
    /// <summary>Crafts para fazer uma unidade, contando os intermediários.</summary>
    public double CraftsPerUnit { get; init; }
    /// <summary>Crafts por dia para repor o que você vende.</summary>
    public double CraftsPerDay => CraftsPerUnit * Result.YourPerDay;
    /// <summary>Falso se falta nível ou livro para craftar este item.</summary>
    public bool CanCraft { get; init; } = true;
    public DateTime At { get; } = DateTime.Now;
}

/// <summary>Busca os dados (receita, custo de compra, mercado) e chama o GilAnalyzer. Uma análise ou busca por vez.</summary>
public sealed class GilService
{
    static readonly int[] Steps = { 1, 2, 3, 5, 7, 10, 15, 20, 30, 40, 50, 75, 99, 150, 200, 300, 500, 999 };
    const int RestockDays = 7;          // a conta supõe repor os materiais uma vez por semana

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

    sealed record Item(uint Id, EntryKind Kind, bool Hq);

    // tudo o que é lido do jogo, antes de sair da thread dele
    sealed record Context(bool UseStock, Dictionary<uint, long> Owned, HashSet<string> Mine, string World, HashSet<uint>? Known, bool Compare)
    {
        public long Budget { get; init; }
        /// <summary>Só o necessário para o ranking: sem comparar tamanhos de compra nem o item pronto.</summary>
        public bool Quick { get; init; }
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

    public void Analyze(IReadOnlyList<(uint Id, EntryKind Kind, bool Hq)> items, bool useStock)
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
                    var rep = await Run(new Item(it.Id, it.Kind, it.Hq), ctx);
                    results.Enqueue(() => { Add(rep); Current = rep; });
                }
                catch (Exception e) { failed++; error = e.Message; Plugin.Log.Error(e, "Crafting Assistant: análise de gil"); }
            }
            // lista inteira: mostra a melhor no fim
            results.Enqueue(() => { if (items.Count > 1 && Reports.Count > 0) Current = Ranked.First(); });
            End(failed == 0 ? "" : T($"{failed} item(s) could not be analyzed: ", $"{failed} item(ns) não puderam ser analisados: ") + error, failed > 0);
        });
    }

    List<(uint Id, EntryKind Kind)> Pool(IReadOnlySet<uint> known, int jobMask, int minLevel, bool workshop)
    {
        var pool = known.Where(id => (jobMask >> data.Job(id) & 1) != 0 && data.RecipeLevel(id) >= minLevel && data.Sellable(id)).Select(id => (id, EntryKind.Recipe)).ToList();
        if (workshop) pool.AddRange(data.Searchable.Where(e => e.Kind == EntryKind.Workshop && data.Sellable(e.ItemId)).Select(e => (e.ItemId, e.Kind)));
        return pool;
    }

    /// <summary>Procura, entre as receitas que você sabe fazer e os projetos do workshop, as que mais rendem gil.</summary>
    public void Hunt(int jobMask, int minLevel, long budget, bool workshop)
    {
        if (Busy) return;
        var ctx = Read(false) with { Budget = budget, Quick = true };
        if (ctx.Known == null) { Status = T("Log in with your character first.", "Entre com o seu personagem primeiro."); Failed = true; return; }
        var pool = Pool(ctx.Known, jobMask, minLevel, workshop);
        if (pool.Count == 0) { Status = T("None of your recipes match these filters.", "Nenhuma receita sua passa nesses filtros."); Failed = true; return; }
        StartHunt(ctx, pool);
    }

    void StartHunt(Context ctx, List<(uint Id, EntryKind Kind)> pool)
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
                        var rep = await Run(new Item(c.Id, c.Kind, c.Hq), ctx);
                        if (rep.Result.Verdict >= Verdict.Caution && (ctx.Budget <= 0 || rep.Result.Invested <= ctx.Budget)) { Interlocked.Increment(ref good); results.Enqueue(() => Add(rep)); }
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

    /// <summary>O que mais rende gil por dia primeiro; os sem dados confiáveis ficam no fim.</summary>
    public IEnumerable<GilReport> Ranked => Reports.OrderByDescending(r => r.Result.Verdict != Verdict.Unknown).ThenByDescending(r => r.Result.GilPerDay);

    // receita que rende várias unidades: o que sai a mais também é vendido
    int Round(Item it, int qty) { if (it.Kind != EntryKind.Recipe) return qty; var y = data.Yield(it.Id); return (qty + y - 1) / y * y; }

    async Task<GilReport> Run(Item it, Context ctx)
    {
        var market = await Universalis.Market(ctx.World, it.Id);
        GilResult Result(int qty, long cost, long invested, bool complete) => GilAnalyzer.Analyze(new GilInput
        {
            Qty = qty, Hq = it.Hq, Cost = cost, Invested = invested, CostComplete = complete, Market = market, MyRetainers = ctx.Mine,
        });
        // os mesmos materiais e a mesma rota da aba Fazer tudo (limites enormes = uma etapa só)
        CraftRequest Request(int qty)
        {
            var entries = new[] { new CraftEntry { ItemId = it.Id, Quantity = qty, Kind = it.Kind } };
            return new CraftRequest(entries, ctx.Owned, false, ctx.UseStock, 1_000_000, 100_000_000)
            { Compare = ctx.Compare, CannotCraft = ctx.Compare ? MakeOrBuy.CannotCraft(entries, data, ctx.Known) : new HashSet<uint>() };
        }

        // ---------- tamanho da compra ----------
        // o custo por unidade é o de repor uma semana das suas vendas: é uma fonte de gil constante, não um lote só
        int week = Round(it, (int)Math.Clamp(Math.Ceiling(Result(1, 0, 0, true).YourPerDay * RestockDays), 1, Steps[^1]));
        // busca de uma vez as ofertas para a maior quantidade; as rotas abaixo aproveitam
        var biggest = Request(week).Build(data, null);
        await buyer.PricesAsync(FlowEngine.BuyList(biggest, ctx.Owned, data).Concat(ctx.Compare ? MakeOrBuy.Candidates(biggest, data) : new()).ToList());
        async Task<(MadePlan Plan, List<CostLine> Costs)> Price(int q)
        {
            var plan = await MakeOrBuy.Decide(Request(q), data, buyer, _ => { }, anyOverspend: true);
            return (plan, Lines(plan));
        }
        static long Used(List<CostLine> l) => l.Sum(c => c.Units > c.Needed ? (long)Math.Ceiling((double)c.Gil * c.Needed / c.Units) : c.Gil);

        var sizes = Steps.Append(week).Select(s => Round(it, s)).Where(q => q <= week).Distinct().OrderDescending().ToList();
        int qty = week; var chosen = await Price(week);
        // material insuficiente ou acima do limite de gil: compra menos por vez
        foreach (var q in sizes.Skip(1))
        {
            if (chosen.Costs.All(c => !c.Missing) && (ctx.Budget <= 0 || chosen.Costs.Sum(c => c.Gil) <= ctx.Budget)) break;
            qty = q; chosen = await Price(q);
        }
        var (made, costs) = chosen;
        var result = Result(qty, Used(costs), costs.Sum(c => c.Gil), costs.All(c => !c.Missing));
        var curve = new List<QtyPoint>();
        if (!ctx.Quick)
            foreach (var q in sizes.Where(q => q <= qty).Order())
            {
                var c = q == qty ? costs : (await Price(q)).Costs;
                if (c.Any(l => l.Missing)) continue;
                double unit = (double)Used(c) / q;
                curve.Add(new QtyPoint(q, c.Sum(l => l.Gil), unit, MarketTax.AfterSale(result.ExpectedPrice * q) / (double)q - unit, result.YourPerDay > 0 ? q / result.YourPerDay : 0));
            }
        var r = ctx.Quick ? null : await buyer.ReadyMadeAsync(it.Id, qty, it.Hq);
        return new GilReport
        {
            ItemId = it.Id, Kind = it.Kind, Result = result, Costs = costs, UsedStock = ctx.UseStock,
            ReadyMade = r?.Cost, ReadyMadeWorlds = r?.Worlds ?? "", Curve = curve, Saved = made.Saved,
            CraftsPerUnit = (double)made.Plan.Batches.SelectMany(b => b.Crafts).Sum(c => (long)c.Crafts) / qty,
            BoughtReady = made.ToBuy.Select(n => n.Id).Where(made.Plan.Buy.Contains).ToList(),
            CanCraft = it.Kind == EntryKind.Workshop || ctx.Known?.Contains(it.Id) != false,
        };
    }

    // uma linha por material: quanto, onde e por quanto
    static List<CostLine> Lines(MadePlan made)
    {
        var costs = new List<CostLine>();
        if (made.Route is not { } route) return costs;
        var bought = route.Stops.SelectMany(s => s.Buys).ToLookup(b => b.Item.Id);
        foreach (var n in made.ToBuy)
        {
            var npc = route.Vendor.FirstOrDefault(o => o.Item.Id == n.Id);
            if (npc != null) { costs.Add(new(n.Id, n.Qty, n.Qty, npc.Vendor.Price * n.Qty, "NPC " + npc.Vendor.NpcName, false)); continue; }
            var b = bought[n.Id].ToList();
            costs.Add(new(n.Id, b.Sum(o => (long)o.Offer.Qty), n.Qty, b.Sum(o => o.Offer.Total), string.Join(", ", b.Select(o => o.Offer.World).Distinct()), b.Count == 0));
        }
        return costs;
    }
}
