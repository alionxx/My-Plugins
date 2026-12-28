using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Timing;
namespace CraftingAssistant.Crafting.Automation;

/// <summary>Quanto leva um plano de craft: tempo no sino antes de cada etapa, craft de cada etapa e a ida final aos retainers.</summary>
public sealed record CraftTime(double[] Bell, double[] Craft, double Final)
{
    public double Bells => Bell.Sum() + Final;
    public double Crafts => Craft.Sum();
    public double Total => Bells + Crafts;
}

// Previsão do tempo de craft (antes de começar e durante) e medição de cada ação.
public sealed unsafe partial class Runner
{
    static TimeBook Times => Plugin.Times;
    double Delay => cfg.UseDelays ? (cfg.DelayMin + Math.Max(cfg.DelayMin, cfg.DelayMax)) / 2000.0 : 0;
    const double JobSwitch = 4;         // trocar de job entre duas receitas
    const double DrySeconds = 0.5;      // simulação: só passa pelas receitas

    // ---------- craft ----------
    bool Quick(CraftStep s) => cfg.QuickSynth && data.CanQuick(s.ItemId);
    double Each(CraftStep s) => Quick(s) ? Times.Get(Act.Quick, s.RecipeId) : Times.Get(Act.Craft, s.RecipeId, data.CraftSeconds(s.ItemId));
    double Order(CraftStep s) => Times.Get(Quick(s) ? Act.QuickOrder : Act.CraftOrder) + Delay;
    int Orders(int crafts) => cfg.QuickSynth ? (crafts + MaxQuickSynth - 1) / MaxQuickSynth : crafts > 0 ? 1 : 0;

    double StepSeconds(CraftStep s, int crafts, int lastJob, double? each = null) =>
        crafts <= 0 ? 0 : crafts * (each ?? Each(s)) + Orders(crafts) * Order(s) + (s.Job != lastJob ? JobSwitch : 0);

    // ---------- sino ----------
    static double Stacks(long units, int stack) => Math.Ceiling((double)units / Math.Max(1, stack));

    /// <summary>Uma ida ao sino: chegar, abrir os retainers necessários, guardar e retirar pilhas.</summary>
    double BellSeconds(Act trip, double deposits, double takes, int retainers) =>
        deposits + takes <= 0 ? 2 : Times.Get(trip) + 3 * Delay + InsideSeconds(deposits, takes, retainers);

    double InsideSeconds(double deposits, double takes, int retainers) =>
        deposits + takes <= 0 ? 0 : Math.Max(1, retainers) * (Times.Get(Act.Retainer) + Delay) + deposits * Times.Get(Act.Move) + takes * Times.Get(Act.Take);

    /// <summary>Quantos retainers abrir para juntar estes itens, pela última leitura de cada um.</summary>
    int Holding(IEnumerable<uint> ids)
    {
        var left = ids.ToHashSet(); int n = 0;
        foreach (var r in stock.Retainers.Values)
        {
            if (left.Count == 0) break;
            if (left.RemoveWhere(id => r.Items.GetValueOrDefault(id) > 0) > 0) n++;
        }
        return n;
    }

    /// <summary>Como se chega ao sino saindo deste mundo ("" = o mundo de agora).</summary>
    public static Act BellTrip(string world = "")
    {
        var me = Plugin.Objs.LocalPlayer;
        if (world == "")
        {
            if (me == null) return Act.BellHome;
            if (Plugin.OnHomeWorld) return Game.NearestBell() is { } bell && Game.Dist(bell.Position) < 4.5f ? Act.BellNear : Act.BellHome;
            world = me.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "";
        }
        return Buying.AutoBuyer.HomeTrip(world);
    }

    // ---------- plano inteiro ----------
    /// <summary>
    /// Percorre o plano como a execução faria. 'inventory' é o que estará nas bolsas ao começar (muda durante a conta).
    /// 'trip' é a primeira ida ao sino; as outras saem de onde se crafta, ao lado dele.
    /// </summary>
    public CraftTime Forecast(BatchPlan plan, Dictionary<uint, long> inventory, Act trip, bool storeLeftovers, int from = 0, bool dry = false)
    {
        int n = plan.Batches.Count;
        var bell = new double[n]; var craft = new double[n];
        if (dry)
        {
            for (int b = from; b < n; b++) craft[b] = 1 + plan.Batches[b].Crafts.Count * DrySeconds;
            return new CraftTime(bell, craft, 1);
        }
        // o que o plugin guarda: produtos sempre; materiais e intermediários quando a opção de sobras vale
        var outputs = plan.Batches.SelectMany(b => b.Outputs.Keys).ToHashSet();
        var others = plan.Batches.SelectMany(b => b.Materials.Keys.Concat(b.Crafts.Select(c => c.ItemId))).Where(id => !GameData.IsCrystal(id)).ToHashSet();
        double Store(Dictionary<uint, long>? keep, bool all)
        {
            double stacks = 0;
            foreach (var id in all ? outputs.Union(others) : outputs)
            {
                var extra = inventory.GetValueOrDefault(id) - (keep?.GetValueOrDefault(id) ?? 0);
                if (extra <= 0) continue;
                stacks += Stacks(extra, data.StackSize(id));
                inventory[id] = keep?.GetValueOrDefault(id) ?? 0;
            }
            return stacks;
        }

        int job = -1;
        for (int b = from; b < n; b++)
        {
            var batch = plan.Batches[b];
            var deposits = Store(batch.Materials, storeLeftovers);
            double takes = 0; var fetch = new List<uint>();
            foreach (var (id, q) in batch.Materials)
            {
                var miss = q - inventory.GetValueOrDefault(id);
                if (miss > 0) { takes += Stacks(miss, data.StackSize(id)); fetch.Add(id); }
                inventory[id] = Math.Max(0, inventory.GetValueOrDefault(id) - q);   // gasto no craft
            }
            bell[b] = BellSeconds(trip, deposits, takes, Holding(fetch));
            if (deposits + takes > 0) trip = Act.BellNear;
            foreach (var s in batch.Crafts) { craft[b] += StepSeconds(s, s.Crafts, job); job = s.Job; }
            foreach (var (id, q) in batch.Outputs) inventory[id] = inventory.GetValueOrDefault(id) + q;
        }
        return new CraftTime(bell, craft, BellSeconds(trip, Store(null, true), 0, 1));
    }

    /// <summary>Previsão para começar agora na etapa 'from', com o que está nas bolsas.</summary>
    public CraftTime Forecast(BatchPlan plan, int from = 0, bool guided = false) =>
        Forecast(plan, Carried(plan), BellTrip(), guided || cfg.DepositLeftovers, from);

    /// <summary>O que há nas bolsas dos itens deste plano.</summary>
    public static Dictionary<uint, long> Carried(BatchPlan plan)
    {
        var have = StockTracker.InventorySnapshot();
        return plan.Batches.SelectMany(b => b.Materials.Keys.Concat(b.Outputs.Keys).Concat(b.Crafts.Select(c => c.ItemId))).Distinct()
            .Where(have.ContainsKey).ToDictionary(id => id, id => (long)have[id]);
    }

    // ---------- durante a execução ----------
    readonly Countdown whole = new(), current = new();

    /// <summary>Há um plano em andamento com tempo previsto (puxar prontos não tem).</summary>
    public bool HasEstimate => Running && !PullMode && Plan != null && BatchIndex < Plan.Batches.Count;
    public TimeSpan Remaining() => !HasEstimate ? TimeSpan.Zero : whole.Get((StartedRun, "tudo"), Paused, () => { var (now, later) = Left(); return now + later; });
    /// <summary>O que falta da etapa atual: sino (se ainda não craftou) e craft.</summary>
    public TimeSpan BatchRemaining() => !HasEstimate ? TimeSpan.Zero : current.Get((StartedRun, BatchIndex, FinalSession), Paused, () => Left().Now);
    /// <summary>Segundos que faltam, sem suavizar (o Fazer tudo suaviza o total dele).</summary>
    public double SecondsLeft() { if (!HasEstimate) return 0; var (now, later) = Left(); return now + later; }

    int StartedRun;      // muda a cada execução

    (double Now, double Later) Left()
    {
        var plan = Plan!;
        if (FinalSession) return (DryRun ? 1 : BellLeft(), 0);
        var batch = plan.Batches[BatchIndex];
        double now = 0;
        if (DryRun) now = (batch.Crafts.Count - (Phase == Phase.Craft ? StepIndex : 0)) * DrySeconds;
        else
        {
            if (Phase != Phase.Craft) now += BellLeft();
            for (int i = 0, job = lastJob; i < batch.Crafts.Count; i++)
            {
                var s = batch.Crafts[i];
                if (Phase == Phase.Craft && i < StepIndex) continue;
                if (Phase == Phase.Craft && i == StepIndex && cs != CSub.Start) { now += OrderLeft(s); job = s.Job; continue; }
                var left = Math.Max(0, s.Crafts - CraftsDone.GetValueOrDefault((BatchIndex, i)));
                now += StepSeconds(s, left, job);
                if (left > 0) job = s.Job;
            }
        }
        var after = new Dictionary<uint, long>(batch.Outputs);
        var rest = Forecast(plan, after, Act.BellNear, guided || cfg.DepositLeftovers, BatchIndex + 1, DryRun);
        return (now, rest.Total);
    }

    // o pedido em andamento no Artisan: o que falta dele + os próximos pedidos da mesma receita
    double OrderLeft(CraftStep s)
    {
        var now = DateTime.UtcNow;
        var each = LivePace(s);
        double over = Order(s), lead = over * 0.4;       // abrir a receita | fechar e o plugin perceber
        double t = liveMade == 0 ? Math.Max(0, lead - (now - cT0).TotalSeconds) : 0;
        if (cs != CSub.Check)
        {
            t += Math.Max(0, stepAsked - liveMade) * each;
            if (liveMade > 0 && liveMade < stepAsked) t -= Math.Min(each * 0.9, (now - lastSeenAt).TotalSeconds);
            t += over - lead;
        }
        var later = s.Crafts - CraftsDone.GetValueOrDefault((BatchIndex, StepIndex)) - (cs == CSub.Check ? 0 : stepAsked);
        return t + StepSeconds(s, Math.Max(0, later), s.Job, each);
    }

    // ritmo desta receita: a previsão, puxada pelo que este pedido já mostrou
    double LivePace(CraftStep s)
    {
        var each = Each(s);
        double seen = lastSeen - firstSeen;
        if (seen < 1) return each;
        double trust = Quick(s) ? 10 : 2;
        return (each * trust + (lastSeenAt - firstSeenAt).TotalSeconds) / (trust + seen);
    }

    // o que falta nesta ida ao sino, pelo que ainda há para mover
    double BellLeft()
    {
        double dep = 0, take = 0; var fetch = new List<uint>();
        foreach (var id in depositIds) if (DepositLeft(id) is > 0 and var d) dep += Stacks(d, data.StackSize(id));
        foreach (var id in need.Keys) if (NeedLeft(id) is > 0 and var q) { take += Stacks(q, data.StackSize(id)); fetch.Add(id); }
        if (Phase == Phase.LeaveCraft && !bellReady && !FinalSession)
        {
            // as listas desta ida ainda não foram montadas
            var batch = CurrentBatch; dep = take = 0; fetch.Clear();
            foreach (var (id, q) in batch.Materials)
                if (q - StockTracker.InInventory(id) is > 0 and var miss) { take += Stacks(miss, data.StackSize(id)); fetch.Add(id); }
            if (BatchIndex > 0) foreach (var (id, _) in Plan!.Batches[BatchIndex - 1].Outputs) dep += Stacks(StockTracker.InInventory(id), data.StackSize(id));
        }
        var inside = InsideSeconds(dep, take, Holding(fetch));
        if (bellOpen) return inside + 2;
        if (dep + take <= 0) return 2;
        var trip = Times.Get(bellTrip) + 3 * Delay;
        return Math.Max(trip * 0.05, trip - (DateTime.UtcNow - bellT0).TotalSeconds) + inside;
    }

    // ---------- medição ----------
    // craft: primeiro e último item vistos chegando no pedido atual
    int firstSeen, lastSeen, lastJob = -1; bool switched; DateTime firstSeenAt, lastSeenAt;
    // sino
    DateTime bellT0, visitT0, moveT0; Act bellTrip; bool bellReady, bellOpen; double visitMoves; int visitDeposits, visitTakes; double depositSecs, takeSecs;

    void OrderStarted(CraftStep s) { firstSeen = lastSeen = 0; switched = s.Job != lastJob; lastJob = s.Job; }

    void SawCrafts(int made)
    {
        if (made <= lastSeen) return;
        var now = DateTime.UtcNow;
        if (lastSeen == 0) { firstSeen = made; firstSeenAt = now; }
        lastSeen = made; lastSeenAt = now;
    }

    // separa o pedido em duas medidas: o ritmo por item e o custo fixo de abrir e fechar
    void OrderFinished(CraftStep s, int made, DateTime now)
    {
        SawCrafts(made);
        if (made <= 0) return;
        bool quick = Quick(s);
        double prior = quick ? 0 : data.CraftSeconds(s.ItemId);
        var each = Each(s);
        double seen = lastSeen - firstSeen, secs = (lastSeenAt - firstSeenAt).TotalSeconds;
        var kind = quick ? Act.Quick : Act.Craft;
        if (seen >= (quick ? 5 : 1) && secs > 0) { Times.Add(kind, secs, (int)seen, 0, s.RecipeId, prior, $"nv{data.RecipeLevel(s.ItemId)}"); each = secs / seen; }
        // pedido incompleto (faltou material, falha): o tempo fixo não representa um pedido normal
        if (made < stepAsked) return;
        var extra = (switched ? JobSwitch : 0) + Delay;
        Times.Add(quick ? Act.QuickOrder : Act.CraftOrder, Math.Max(0.5, (now - cT0).TotalSeconds + 1 + Delay - made * each), 1, extra, 0, 0, $"{made}x{(switched ? " job" : "")}");
    }

    void BellStarted() { bellT0 = DateTime.UtcNow; bellTrip = BellTrip(); bellReady = bellOpen = false; }

    void BellListOpen()
    {
        if (bellOpen) return;
        bellOpen = true;
        Times.Add(bellTrip, (DateTime.UtcNow - bellT0).TotalSeconds, 1, 3 * Delay);
    }

    void VisitStarted() { visitT0 = DateTime.UtcNow; visitMoves = depositSecs = takeSecs = 0; visitDeposits = visitTakes = 0; }

    void Moved(bool deposit)
    {
        var s = (DateTime.UtcNow - moveT0).TotalSeconds + 0.15;      // + a espera curta até a próxima
        visitMoves += s;
        if (deposit) { visitDeposits++; depositSecs += s; } else { visitTakes++; takeSecs += s; }
    }

    void VisitFinished()
    {
        if (visitT0 == default) return;
        Times.Add(Act.Retainer, Math.Max(0.5, (DateTime.UtcNow - visitT0).TotalSeconds + Delay - visitMoves), 1, Delay);
        Times.Add(Act.Move, depositSecs, visitDeposits);
        Times.Add(Act.Take, takeSecs, visitTakes);
        visitT0 = default;
    }
}
