using System.Collections.Concurrent;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Crafting.UI;
using Dalamud.Plugin.Services;

namespace CraftingAssistant.Flow;

/// <summary>As etapas do fluxo, na ordem: as três primeiras só calculam, as duas últimas executam.</summary>
public enum Stage { Materials, Price, Steps, Buy, Craft }
public enum StageState { Waiting, Working, Done, Attention, Failed }
public enum FlowPhase { Idle, Calculating, Ready, Buying, Crafting, Done, Stopped }

/// <summary>
/// Liga as três partes do plugin num fluxo só: lista -> materiais -> preço e rota -> etapas de craft -> compra -> craft.
/// Quem compra continua sendo o AutoBuyer e quem crafta o Runner; aqui só se decide o que vem depois.
/// </summary>
public sealed class FlowEngine : IDisposable
{
    readonly AutoBuyer buyer; readonly BuyerView buyerView;
    readonly Runner runner; readonly CrafterView crafterView;
    readonly GameData data; readonly StockTracker stock; readonly CrafterConfig cfg;

    // resultados calculados em outra thread, aplicados na thread do jogo
    readonly ConcurrentQueue<(int Run, Action Apply)> results = new();
    int run;
    DateTime checkAt;

    public FlowEngine(AutoBuyer buyer, BuyerView buyerView, Runner runner, CrafterView crafterView, GameData data, StockTracker stock, CrafterConfig cfg)
    {
        this.buyer = buyer; this.buyerView = buyerView; this.runner = runner; this.crafterView = crafterView;
        this.data = data; this.stock = stock; this.cfg = cfg;
        Plugin.Fw.Update += OnUpdate;
    }

    public void Dispose() => Plugin.Fw.Update -= OnUpdate;

    // ---------- estado lido pela tela ----------
    public FlowPhase Phase { get; private set; } = FlowPhase.Idle;
    public string Message { get; private set; } = "";
    public BatchPlan? Plan { get; private set; }
    /// <summary>O que falta comprar, já descontado o inventário e os retainers lidos.</summary>
    public List<Need> ToBuy { get; private set; } = new();
    public PlanResult? Route { get; private set; }
    /// <summary>Economia por comprar intermediários prontos (0 = nenhuma ou desconhecida).</summary>
    public long Saved { get; private set; }
    /// <summary>Avisa quando um craft de verdade termina: a lista e o gil gasto (0 se parte dos materiais já era sua).</summary>
    public event Action<IReadOnlyList<CraftEntry>, long>? Crafted;
    List<CraftEntry> entries = new();
    /// <summary>Simulação: percorre a compra e o craft sem gastar nada.</summary>
    public bool Dry { get; set; }
    /// <summary>Lista e opções usadas no cálculo (a tela compara para saber se mudou).</summary>
    public string Signature { get; private set; } = "";

    readonly StageState[] states = new StageState[5];
    public StageState this[Stage s] => states[(int)s];
    void Set(Stage s, StageState v) => states[(int)s] = v;

    public bool Running => Phase is FlowPhase.Buying or FlowPhase.Crafting;
    public bool Paused => Phase == FlowPhase.Buying ? buyer.Paused || buyer.PauseRequested
                        : Phase == FlowPhase.Crafting && (runner.Paused || runner.PauseRequested);
    /// <summary>Compra ou craft em andamento, iniciado aqui ou nas outras abas (pausado também conta).</summary>
    public bool OthersBusy => buyer.State != Step.Idle || runner.Running;
    public long TotalGil => Route == null ? 0 : Route.Total;
    bool HasRoute => Route != null && (Route.Stops.Count > 0 || Route.Vendor.Count > 0);

    // ---------- tempo ----------
    readonly Timing.Countdown countdown = new(); int startedRun;
    (object? Of, DateTime At, BuyTime? Buy, CraftTime? Craft) forecast;

    /// <summary>Tempo previsto da compra e do craft calculados (null = sem essa parte). Refeito a cada poucos segundos: o que há nas bolsas muda.</summary>
    public (BuyTime? Buy, CraftTime? Craft) Forecast()
    {
        if (Plan is not { Error: null } p) return default;
        if (forecast.Of == (object)p && DateTime.UtcNow - forecast.At < TimeSpan.FromSeconds(5)) return (forecast.Buy, forecast.Craft);
        var buy = HasRoute && ToBuy.Count > 0 ? buyer.Forecast(Route!) : null;
        var craft = p.Batches.Count == 0 ? null : CraftAfterBuying(p, false);
        forecast = (p, DateTime.UtcNow, buy, craft);
        return (buy, craft);
    }

    // o craft começa com o que já está nas bolsas mais o que ainda vai ser comprado, saindo do último servidor da rota
    CraftTime CraftAfterBuying(BatchPlan p, bool dry)
    {
        var bags = Runner.Carried(p);
        var last = "";
        if (ToBuy.Count > 0 && Route is { } r)
        {
            var running = Phase == FlowPhase.Buying;
            foreach (var n in ToBuy) bags[n.Id] = bags.GetValueOrDefault(n.Id) + (running && buyer.Progress.TryGetValue(n.Id, out var done) ? Math.Max(0, done.Need - done.Bought) : n.Qty);
            last = (running ? buyer.CurrentRoute.LastOrDefault() : r.Stops.LastOrDefault())?.World ?? "";
        }
        return runner.Forecast(p, bags, last == "" ? Runner.BellTrip() : AutoBuyer.HomeTrip(last), true, 0, dry);
    }

    /// <summary>O que falta da compra e do craft juntos.</summary>
    public TimeSpan Remaining() => !Running ? TimeSpan.Zero : countdown.Get((startedRun, Phase), Paused, () => Phase == FlowPhase.Crafting ? runner.SecondsLeft()
        : buyer.SecondsLeft() + (Plan is { Batches.Count: > 0 } p ? CraftAfterBuying(p, Dry).Total : 0));

    // ---------- cálculo ----------
    public void Calculate(List<CraftEntry> entries, string signature)
    {
        if (Phase == FlowPhase.Calculating || Running || OthersBusy || entries.Count == 0) return;
        // tudo o que lê o jogo acontece aqui (thread do jogo)
        var totals = stock.Totals();
        var request = new CraftRequest(entries, totals, cfg.UseFinalsFromStock, cfg.UseIntermediatesFromStock, crafterView.SlotBudget(), crafterView.CrystalBudget())
        {
            Compare = cfg.BuyIntermediates,
            CannotCraft = cfg.BuyIntermediates ? MakeOrBuy.CannotCraft(entries, data, data.KnownRecipes()) : new HashSet<uint>(),
        };
        this.entries = entries;

        var id = ++run;
        void Post(Action a) => results.Enqueue((id, a));
        Plan = null; Route = null; Saved = 0; ToBuy = new(); Signature = signature;
        Array.Clear(states);
        Phase = FlowPhase.Calculating; Set(Stage.Materials, StageState.Working);
        Message = T("Working out the materials...", "Calculando os materiais...");

        _ = Task.Run(async () =>
        {
            var stage = Stage.Materials;
            try
            {
                var plan = request.Build(data, null);
                var buy = BuyList(plan, totals, data);
                var first = (plan, buy);
                Post(() => { Plan = first.plan; ToBuy = first.buy; Set(Stage.Materials, StageState.Done); });

                stage = Stage.Price;
                if (buy.Count > 0)
                {
                    Post(() => { Set(Stage.Price, StageState.Working); Message = T("Looking up prices...", "Consultando os preços..."); });
                    var made = await MakeOrBuy.Decide(request, data, buyerView, s => Post(() => Message = s));
                    plan = made.Plan; buy = made.ToBuy;
                    Post(() => { Plan = made.Plan; ToBuy = made.ToBuy; Route = made.Route; Saved = made.Saved; Set(Stage.Price, made.Route?.Skipped.Count > 0 ? StageState.Attention : StageState.Done); });
                }
                else Post(() => Set(Stage.Price, StageState.Done));

                Post(() => Calculated(plan, buy));
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e, "Crafting Assistant: cálculo do fluxo");
                Post(() => { Set(stage, StageState.Failed); Phase = FlowPhase.Stopped; Message = T("Error: ", "Erro: ") + e.Message; });
            }
        });
    }

    void Calculated(BatchPlan plan, List<Need> buy)
    {
        Set(Stage.Steps, plan.Error != null ? StageState.Failed : StageState.Done);
        if (plan.Error != null) { Phase = FlowPhase.Stopped; Message = plan.Error; return; }
        if (plan.Batches.Count == 0 && buy.Count == 0)
        {
            Phase = FlowPhase.Done;
            Message = T("Nothing to do: you already have everything on this list.", "Nada a fazer: você já tem tudo desta lista.");
            return;
        }
        Phase = FlowPhase.Ready;
        Message = T("All calculated. Check it and start.", "Tudo calculado. Confira e inicie.");
        // as abas Comprar e Craftar mostram este mesmo plano
        if (Route != null) buyerView.Adopt(Route, buy);
        crafterView.Adopt(plan);
    }

    /// <summary>Materiais base do craft + itens do workshop sem receita, menos o que você já tem.</summary>
    public static List<Need> BuyList(BatchPlan plan, IReadOnlyDictionary<uint, long> stock, GameData data)
    {
        var need = new Dictionary<uint, long>(plan.NotCraftable);
        foreach (var (id, q) in plan.TotalMaterials)
            if (!data.Craftable(id) || plan.Buy.Contains(id)) need[id] = need.GetValueOrDefault(id) + q;
        return need.Select(kv => (Id: kv.Key, Miss: kv.Value - (plan.Buy.Contains(kv.Key) && !plan.UsesOwnIntermediates ? 0 : Available(plan, stock, kv.Key)))).Where(x => x.Miss > 0)
            .Select(x => new Need(x.Id, data.Name(x.Id), (int)Math.Min(int.MaxValue, x.Miss))).OrderBy(n => n.Name).ToList();
    }

    // o que há do item, tirando os produtos prontos que já foram descontados da lista
    static long Available(BatchPlan plan, IReadOnlyDictionary<uint, long> stock, uint id) => Math.Max(0, stock.GetValueOrDefault(id) - plan.AlreadyHave.GetValueOrDefault(id));

    /// <summary>O que ainda falta para craftar o plano inteiro com o estoque de agora.</summary>
    public static Dictionary<uint, long> Shortages(BatchPlan plan, IReadOnlyDictionary<uint, long> stock) =>
        plan.TotalMaterials.Select(kv => (kv.Key, Miss: kv.Value - Available(plan, stock, kv.Key))).Where(x => x.Miss > 0)
            .ToDictionary(x => x.Key, x => x.Miss);

    // ---------- execução ----------
    /// <summary>Por que não dá para iniciar agora (null = pode).</summary>
    public string? Blocker()
    {
        if (Phase != FlowPhase.Ready) return T("Calculate the steps first.", "Calcule as etapas primeiro.");
        if (OthersBusy) return T("There is a purchase or craft in progress in the other tabs.", "Há uma compra ou um craft em andamento nas outras abas.");
        if (ToBuy.Count > 0 && !HasRoute) return T("None of the missing items can be bought within your limits. Get them yourself and calculate again.", "Nenhum dos itens que faltam pode ser comprado dentro dos seus limites. Consiga-os por fora e calcule de novo.");
        if (!Dry && Plan?.Batches.Count > 0 && !ArtisanIpc.Available) return T("Artisan is not loaded.", "O Artisan não está carregado.");
        return null;
    }

    public void Start()
    {
        if (Blocker() != null) return;
        startedRun++;
        if (ToBuy.Count == 0) { Set(Stage.Buy, StageState.Done); StartCrafting(); return; }
        buyer.DryRun = Dry;
        buyerView.Adopt(Route!, ToBuy);
        Phase = FlowPhase.Buying; Set(Stage.Buy, StageState.Working); checkAt = default;
        Message = T("Buying what is missing...", "Comprando o que falta...");
        buyerView.StartRun();
    }

    public void Pause() { if (Phase == FlowPhase.Buying) buyer.Pause(); else if (Phase == FlowPhase.Crafting) runner.Pause(); }
    public void Resume() { if (Phase == FlowPhase.Buying) buyer.Resume(); else if (Phase == FlowPhase.Crafting) runner.Resume(); }
    public void Stop()
    {
        if (Phase == FlowPhase.Buying)
        {
            buyer.Stop();
            Halt(Stage.Buy, StoppedText);
        }
        else if (Phase == FlowPhase.Crafting) { runner.Stop(); Halt(Stage.Craft, StoppedText); }
    }

    static string StoppedText => T("Stopped. Calculate again to continue: what was bought or crafted is taken into account.",
                                   "Parado. Calcule de novo para continuar: o que já foi comprado ou craftado é descontado.");

    void OnUpdate(IFramework _)
    {
        while (results.TryDequeue(out var r)) if (r.Run == run) r.Apply();

        if (Phase == FlowPhase.Buying && buyer.State == Step.Idle)
        {
            if (buyer.Summary == "") { Halt(Stage.Buy, StoppedText); return; }   // parada à mão ou por erro (o chat explica)
            // a última compra leva um instante para aparecer no inventário
            if (checkAt == default) { checkAt = DateTime.UtcNow.AddSeconds(3); Message = T("Checking what was bought...", "Conferindo o que foi comprado..."); return; }
            if (DateTime.UtcNow >= checkAt) AfterBuying();
        }
        else if (Phase == FlowPhase.Crafting && !runner.Running)
        {
            if (runner.Phase != Crafting.Automation.Phase.Finished) { Halt(Stage.Craft, StoppedText); return; }
            Set(Stage.Craft, StageState.Done); Finish();
            if (!Dry) Crafted?.Invoke(entries, BoughtAll() ? buyer.Progress.Values.Sum(p => p.Spent) : 0);
        }
    }

    // nada saiu do estoque: o que foi comprado é o custo inteiro
    bool BoughtAll() => ToBuy.Count > 0 && ToBuy.Sum(n => (long)n.Qty) == BuyList(Plan!, new Dictionary<uint, long>(), data).Sum(n => (long)n.Qty);

    // O plano de craft é o mesmo do cálculo: refazer mudaria a divisão e, com ela, os arredondamentos do que foi comprado.
    void AfterBuying()
    {
        var miss = Dry ? new() : Shortages(Plan!, stock.Totals());
        if (miss.Count > 0)
        {
            var names = string.Join(", ", miss.Take(5).Select(kv => $"{kv.Value:N0}x {data.Name(kv.Key)}")) + (miss.Count > 5 ? "..." : "");
            Halt(Stage.Buy, T($"Still missing: {names}. Calculate again to look for new offers, or get them yourself and then calculate.",
                              $"Ainda falta: {names}. Calcule de novo para buscar ofertas novas, ou consiga por fora e depois calcule."));
            return;
        }
        Set(Stage.Buy, StageState.Done);
        StartCrafting();
    }

    void StartCrafting()
    {
        if (Plan!.Batches.Count == 0) { Set(Stage.Craft, StageState.Done); Finish(); return; }
        if (!Dry && !ArtisanIpc.Available) { Halt(Stage.Craft, T("Artisan is not loaded.", "O Artisan não está carregado.")); return; }
        runner.DryRun = Dry;
        crafterView.Adopt(Plan);
        runner.Start(0, guided: true);
        if (!runner.Running) { Halt(Stage.Craft, StoppedText); return; }
        Phase = FlowPhase.Crafting; Set(Stage.Craft, StageState.Working);
        Message = T("Crafting...", "Craftando...");
    }

    void Finish()
    {
        Phase = FlowPhase.Done;
        Message = Dry ? T("Simulation finished: nothing was bought or crafted.", "Simulação concluída: nada foi comprado nem craftado.")
                      : T("All done!", "Tudo pronto!");
        Plugin.Chat.Print("[Crafting Assistant] " + Message);
    }

    void Halt(Stage s, string why)
    {
        Set(s, StageState.Attention);
        Phase = FlowPhase.Stopped; Message = why;
        Plugin.Chat.PrintError("[Crafting Assistant] " + why);
    }
}
