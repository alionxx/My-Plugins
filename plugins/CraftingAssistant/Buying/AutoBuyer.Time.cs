using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Timing;
namespace CraftingAssistant.Buying;

/// <summary>Quanto leva uma compra: viagens, pesquisa e compra, e idas aos retainers. Em segundos.</summary>
public sealed record BuyTime(double Travel, double Buy, double Retainers)
{
    public double Total => Travel + Buy + Retainers;
}

// Previsão do tempo da compra (antes de começar e durante) e medição de cada ação.
public unsafe partial class AutoBuyer
{
    static TimeBook Times => Plugin.Times;

    // ---------- viagens ----------
    /// <summary>Tipo de viagem até o Market Board de um mundo.</summary>
    Act Trip(string from, string to)
    {
        if (from == "") from = HomeWorld;
        if (from == to) return Act.MbHere;
        string a = DcOf(from), b = DcOf(to);
        return a == b ? Act.MbWorld : a != HomeDc && b != HomeDc ? Act.MbHop : Act.MbDc;     // entre dois DCs de fora, passa por casa
    }

    string DcOf(string world) => Universalis.WorldDc.TryGetValue(world, out var dc) ? dc : route.FirstOrDefault(s => s.World == world)?.Dc ?? HomeDc;

    /// <summary>Como se volta deste mundo até o sino de casa.</summary>
    public static Act HomeTrip(string world)
    {
        var home = Plugin.Cfg.Buyer.HomeWorld;
        if (world == "" || home == "" || world == home) return Act.BellHome;
        return Universalis.WorldDc.GetValueOrDefault(world) == Universalis.WorldDc.GetValueOrDefault(home) ? Act.BellWorld : Act.BellDc;
    }

    // voltando de um depósito (ou de uma pausa) para terminar uma parada que já tinha começado
    bool Returning => stopReached && knownWorld == "" && (State is Step.Travel or Step.Search);

    string Here => knownWorld != "" ? knownWorld : CurrentWorld() ?? HomeWorld;

    // ---------- custo de cada parte (com os atrasos configurados) ----------
    double TravelTime(Act trip) => Times.Get(trip) + AvgDelay(WorldDelay);
    double SearchTime => Times.Get(Act.Search) + SearchDelays;
    double SearchDelays => 3 * AvgDelay(SearchDelay) + AvgDelay(BuyDelay);
    double BuyCycle => Times.Get(Act.Buy) + 2 * AvgDelay(BuyDelay);
    // depois do último clique não há a espera pela lista nova
    double ItemTime(int clicks) => SearchTime + (DryRun ? 0 : Math.Max(0, clicks - 0.5) * BuyCycle);
    /// <summary>Um depósito no meio da rota: ida ao sino, menus e a volta.</summary>
    double DepositTrip(string world, int stacks) => Times.Get(HomeTrip(world)) + Times.Get(Act.Deposit) + stacks * MoveTime + TravelTime(Trip(HomeWorld, world));

    // ---------- antes de começar ----------
    public BuyTime Forecast(PlanResult plan)
    {
        double travel = 0, buy = 0, ret = 0;
        var at = CurrentWorld() ?? HomeWorld;
        var npc = plan.Vendor.OrderBy(v => v.Vendor.Territory).ThenBy(v => v.Vendor.NpcId).ToList();
        for (int k = 0; k < npc.Count; k++)
        {
            if (k == 0 || npc[k - 1].Vendor.NpcId != npc[k].Vendor.NpcId) travel += VendorMoveTime;
            buy += (npc[k].Item.Qty + BatchOf(npc[k].Item.Id) - 1) / BatchOf(npc[k].Item.Id) * VendorBuyTime;
        }
        if (npc.Count > 0) ret += VendorTrips(npc) * (Times.Get(Act.BellHome) + Times.Get(Act.Deposit) + VendorMoveTime);

        for (int s = 0; s < plan.Stops.Count; s++)
        {
            var stop = plan.Stops[s];
            travel += TravelTime(Trip(at, stop.World));
            at = stop.World;
            foreach (var g in stop.Buys.GroupBy(b => b.Item.Id)) buy += SearchTime + Math.Max(0, g.Count() - 0.5) * BuyCycle;
        }
        var free = StockTracker.FreeBagSlots();
        ret += BagDeposits(plan.Stops, free, free);
        foreach (var d in plan.Deposits) ret += DepositTrip(d.Stop < plan.Stops.Count ? plan.Stops[d.Stop].World : at, 3);
        return new BuyTime(travel, buy, ret);
    }

    /// <summary>Pilhas que não cabem nas bolsas viram idas aos retainers no meio da rota. 'emptied' = espaços livres depois de guardar tudo.</summary>
    double BagDeposits(IEnumerable<RouteStop> stops, int free, int emptied)
    {
        if (emptied <= 0) return 0;
        double t = 0;
        foreach (var stop in stops)
            foreach (var g in stop.Buys.GroupBy(b => b.Item.Id).Where(g => !CrystalTracker.IsCrystal(g.Key)))
                for (free -= (int)Math.Ceiling((double)g.Sum(b => b.Offer.Qty) / StackOf(g.Key)); free < 0; free += emptied) t += DepositTrip(stop.World, emptied);
        return t;
    }

    // ---------- durante ----------
    readonly Countdown countdown = new(); int startedRun, startFree;
    List<string> depositWorlds = new();     // mundo de cada depósito de cristais previsto, na ordem

    void ForecastStarted(PlanResult plan)
    {
        startedRun++; startFree = StockTracker.FreeBagSlots();
        depositWorlds = plan.Deposits.OrderBy(d => d.Stop).Select(d => d.Stop < plan.Stops.Count ? plan.Stops[d.Stop].World : HomeWorld).ToList();
    }

    /// <summary>Tempo que falta, já suavizado para a tela.</summary>
    public TimeSpan Remaining() => State == Step.Idle ? TimeSpan.Zero : countdown.Get(startedRun, Paused, SecondsLeft);

    /// <summary>Segundos que faltam, sem suavizar.</summary>
    public double SecondsLeft()
    {
        if (State == Step.Idle) return 0;
        var now = DateTime.UtcNow;
        bool inVendors = vi < vendors.Count, depositing = State == Step.Deposit;
        double t = VendorSeconds();
        var at = Here;
        for (int s = w; s < route.Count; s++)
        {
            var stop = route[s]; bool cur = s == w && !inVendors;
            if (!cur) t += TravelTime(inVendors && s == w ? Act.MbHere : Trip(at, stop.World));
            else if (!depositing && (!stopReached || Returning))
            {
                // a viagem de agora: o previsto menos o que já passou
                var trip = TravelTime(State == Step.Search ? moveAct : Trip(at, stop.World));
                t += Math.Max(trip * 0.06, trip - (now - moveT0).TotalSeconds);
            }
            at = stop.World;
            var groups = stop.Buys.GroupBy(b => b.Item.Id).ToList();
            for (int k = cur ? gi : 0; k < groups.Count; k++)
            {
                int clicks = groups[k].Count();
                if (!cur || k > gi || !stopReached) { t += ItemTime(clicks); continue; }
                var left = Math.Max(0.5, clicks - chunkClicks - 0.5) * (DryRun ? 0 : BuyCycle);
                t += goalClicked ? left : Math.Max(1, SearchTime - (depositing || !goalOk ? 0 : (now - goalT0).TotalSeconds)) + left;
            }
        }
        // depósitos de cristais que ainda faltam (o de agora entra logo abaixo)
        bool crystal = depositing && !dVendor;
        var where = w < route.Count ? route[w].World : HomeWorld;
        foreach (var world in depositWorlds.Skip(crystalDeposits + (crystal ? 1 : 0))) t += DepositTrip(world, 3);
        // só as paradas seguintes: a de agora já está em parte nas bolsas
        if (!DryRun) t += BagDeposits(route.Skip(inVendors ? w : w + 1), depositing && dVendor ? startFree : StockTracker.FreeBagSlots(), startFree);
        if (depositing && (crystal || dRoute))
        {
            var trip = dOpen ? 0 : Math.Max(3, Times.Get(dTrip) - (now - dBellT).TotalSeconds);
            var menus = dOpen ? Math.Max(4, Times.Get(Act.Deposit) - (now - dOpenT).TotalSeconds) : Times.Get(Act.Deposit);
            t += trip + menus + TravelTime(Trip(HomeWorld, where));
        }
        return t;
    }

    // ---------- medição ----------
    // 'Ok' = começou e segue sem pausa no meio; uma medida interrompida não é gravada
    DateTime moveT0, goalT0, lastClickT, dBellT, dOpenT; Act moveAct, dTrip; bool moveOk, goalOk, goalClicked, stopReached, dOpen; double moveDelay;
    int chunkClicks, dMovedBefore;

    /// <summary>Começou a ir para o próximo Market Board.</summary>
    void MoveStarted(bool delayed) { moveT0 = DateTime.UtcNow; moveOk = true; moveDelay = delayed ? AvgDelay(WorldDelay) : 0; }

    double MoveFinished(string world)
    {
        var took = (DateTime.UtcNow - moveT0).TotalSeconds;
        if (moveOk) Times.Add(moveAct, took, 1, moveDelay, 0, 0, world);
        moveOk = false;
        return took;
    }

    /// <summary>Começou a procurar um item (chegando ao servidor ou logo depois de terminar o anterior).</summary>
    void GoalStarted() { goalT0 = DateTime.UtcNow; goalOk = true; goalClicked = false; }

    void Clicked(DateTime now)
    {
        if (!goalClicked) { if (goalOk) Times.Add(Act.Search, (now - goalT0).TotalSeconds, 1, SearchDelays); }
        else if (lastClickT != default) Times.Add(Act.Buy, (now - lastClickT).TotalSeconds, 1, 2 * AvgDelay(BuyDelay));
        goalClicked = true; lastClickT = now;
    }

    void DepositStarted() { dBellT = DateTime.UtcNow; dOpen = false; dTrip = Crafting.Automation.Runner.BellTrip(); dMovedBefore = dMoved; }

    void DepositListOpen()
    {
        if (dOpen) return;
        dOpen = true; dOpenT = DateTime.UtcNow;
        Times.Add(dTrip, (dOpenT - dBellT).TotalSeconds, 1, AvgDelay(SearchDelay));
    }

    void DepositFinished(DateTime now)
    {
        if (dOpen) Times.Add(Act.Deposit, Math.Max(1, (now - dOpenT).TotalSeconds - (dMoved - dMovedBefore) * MoveTime), 1, 0, 0, 0, $"{dMoved - dMovedBefore} pilhas");
        dOpen = false;
    }

    /// <summary>Pausou ou o jogador mexeu: descarta as medidas em andamento.</summary>
    void ForgetTimers() { moveT0 = DateTime.UtcNow; moveOk = goalOk = dOpen = false; lastClickT = vStartT = vLastBuy = default; }
}
