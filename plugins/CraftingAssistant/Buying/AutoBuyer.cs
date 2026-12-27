using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Network.Structures;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace CraftingAssistant.Buying;

// Intervalo de atraso definido pelo usuario: sorteia um valor entre MinMs e MaxMs a cada uso.
public class DelayRange
{
    public int MinMs = 500, MaxMs = 1500;
    public int Roll()
    {
        var lo = Math.Max(0, Math.Min(MinMs, MaxMs));
        var hi = Math.Max(lo, Math.Max(MinMs, MaxMs));
        return Random.Shared.Next(lo, hi + 1);
    }
}

public unsafe partial class AutoBuyer : IDisposable
{
    enum Sub { Type, PickRow, WaitResult, WaitOffers, Decide, Click }
    // Extra = gasto extra ja realizado neste item (so o excesso por comprar pilhas inteiras)
    public sealed class Prog
    {
        public uint Id; public string Name = ""; public int Need, Bought; public long Spent, Ref, Extra;
        public bool Skipped, Vendor;
    }
    record Goal(Need Item, int Units, long MaxPrice);
    record Live(long Price, int Qty, int Order);

    readonly Action<string> cmd;
    readonly CrystalTracker crystals;

    // ---- configuracao (definida pela UI) ----
    public Step State = Step.Idle;
    public RunKind Kind = RunKind.Items;
    public bool DryRun;                         // simulacao: desligada por padrao
    public float Tolerance = 1.15f;
    public int MaxGilPerItem = 500_000;
    public long MaxOverspend = 5_000;
    public int MaxReplans = 3;
    public int CrystalCap = 9999, CrystalMargin;
    public string HomeDc = "", HomeWorld = "", Scope = "";
    public bool Cross; public long WorldPenalty = 20_000, DcPenalty = 200_000;
    public bool LogCallbacks;                   // diagnostico: grava callbacks.txt na Area de Trabalho

    // atrasos aleatorios definidos pelo usuario (ms)
    public bool UseDelays = true;
    public DelayRange WorldDelay = new() { MinMs = 1500, MaxMs = 3500 };    // entre uma parada e o proximo mundo
    public DelayRange SearchDelay = new() { MinMs = 400, MaxMs = 1200 };    // antes de cada acao de pesquisa
    public DelayRange BuyDelay = new() { MinMs = 500, MaxMs = 1500 };       // antes de clicar na oferta e de confirmar
    int Roll(DelayRange r) => UseDelays ? r.Roll() : 0;
    DateTime Ms(double sec, DelayRange? r = null) => DateTime.UtcNow.AddSeconds(sec).AddMilliseconds(r == null ? 0 : Roll(r));
    double AvgDelay(DelayRange r) => UseDelays ? (r.MinMs + r.MaxMs) / 2000.0 : 0;

    // ---- pausa ----
    public bool Paused { get; private set; }
    public bool PauseRequested { get; private set; }
    DateTime pausedAt;

    // ---- estado exposto a UI ----
    public readonly Dictionary<uint, Prog> Progress = new();
    public readonly Dictionary<(string World, uint Item), ItemStatus> StopStatus = new();
    public readonly Dictionary<(string World, uint Item), List<(int Qty, long Price)>> BoughtOffers = new();
    public readonly Dictionary<uint, ItemStatus> VendorStatus = new();
    public string CurrentLabel = "", Summary = "";
    public int Deposits;                                       // depositos feitos nesta execucao
    public IReadOnlyList<RouteStop> CurrentRoute => route;
    public IReadOnlyList<VendorBuy> CurrentVendors => vendors;
    public string CurrentWorldName => State != Step.Idle && State != Step.Vendor && w < route.Count ? route[w].World : "";
    // oferta (pilha) que esta sendo comprada neste instante
    public (uint Item, string World, int Qty, long Price)? CurrentBuy =>
        intended != null && State != Step.Idle && goals.Count > gi && w < route.Count
            ? (goals[gi].Item.Id, route[w].World, intended.Qty, intended.Price) : null;

    // ---- tempo estimado ----
    public DateTime? StartedAt; public int ClicksTotal, ClicksDone;
    double avgCycle, avgSetup, avgMoveSame, avgMoveDc; int nCycle, nSetup, nMoveSame, nMoveDc;
    DateTime goalT0, moveT0, lastClickT; bool goalClicked, stopReached; int chunkClicks;
    TimeSpan pausedTotal;
    static void Upd(ref double avg, ref int n, double v) { avg = n == 0 ? v : avg * 0.6 + v * 0.4; n++; }

    public TimeSpan Elapsed => StartedAt.HasValue
        ? DateTime.UtcNow - StartedAt.Value - pausedTotal - (Paused ? DateTime.UtcNow - pausedAt : TimeSpan.Zero)
        : TimeSpan.Zero;

    // Estimativa do que falta: tempo por compra (clique+confirmacao+espera), por item (pesquisa+escolha)
    // e por viagem (viajar + andar ate o balcao). Usa a media REAL medida na execucao; antes disso, valores padrao + seus atrasos.
    public TimeSpan Remaining()
    {
        if (State == Step.Idle) return TimeSpan.Zero;
        double cycle = nCycle > 0 ? avgCycle : 2 * AvgDelay(BuyDelay) + 4.0;
        double setup = nSetup > 0 ? avgSetup : 2 * AvgDelay(SearchDelay) + 7.0;
        double moveSame = nMoveSame > 0 ? avgMoveSame : AvgDelay(WorldDelay) + 40;
        double moveDc = nMoveDc > 0 ? avgMoveDc : AvgDelay(WorldDelay) + 140;
        double t = 0;
        // vendedores que faltam: cada compra, caminhada e ida ao retainer
        bool inVendors = vi < vendors.Count;
        t += VendorSeconds();
        for (int s = w; s < route.Count && s >= 0; s++)
        {
            var stop = route[s]; bool cur = s == w && !inVendors;
            if (!cur || !stopReached) t += stop.Dc == HomeDc ? moveSame : moveDc;
            var groups = stop.Buys.GroupBy(b => b.Item.Id).ToList();
            for (int k = 0; k < groups.Count; k++)
            {
                int clicks = groups[k].Count();
                if (cur && k < gi) continue;
                if (cur && k == gi && stopReached)
                {
                    clicks = Math.Max(0, clicks - chunkClicks);
                    if (!goalClicked) t += setup;
                }
                else t += setup;
                t += clicks * cycle;
            }
        }
        // depositos de cristais que ainda faltam: ~3 min cada (ida ao sino + retainers + volta)
        t += Math.Max(0, crystalDepositsPlanned - crystalDeposits) * 180;
        return TimeSpan.FromSeconds(t);
    }
    public int PlannedDeposits;           // cristais + idas ao retainer da compra em NPC
    int crystalDepositsPlanned, crystalDeposits;

    List<RouteStop> route = new(); List<Goal> goals = new();
    int w, gi, replans;
    DateTime wait;
    int chunkBought, closeTries;
    long chunkSpent, chunkIdeal = -1;     // gasto real da etapa e custo ideal (sem excesso de pilhas)
    Task<PlanResult>? replanTask;
    bool resuming;                        // voltando de pausa/deposito: mantem o progresso da etapa atual

    // ---- viagem ("/li <mundo> mb") ----
    string originWorld = "";                // mundo em que estavamos ao enviar o comando
    string knownWorld = "";                 // mundo onde o Market Board JA abriu (confiavel; nao depende de ler o nome do jogo)
    bool sentTravel, departed, inTransit;   // comando enviado / ja saimos do mundo de origem / em tela de loading
    DateTime cmdSentAt; int travelCmdCount;

    DateTime searchStart, nextInteract, lastCmd, lastMove; Vector3 lastPos;
    AtkUnitBase* searchAddon, resultAddon, yesAddon;
    uint resultItemId;
    Sub sub; int rowTry, pendingRow; DateTime subStart, needOffersAfter, yesAt, confirmDeadline;
    readonly List<Live> listings = new(); DateTime offeringsAt; int arrival;
    bool ignoreOffers;
    Live? intended;

    static string Desk(string f) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), f);

    delegate byte FireCbDelegate(AtkUnitBase* addon, uint count, AtkValue* values, byte close);
    Hook<FireCbDelegate>? fireHook;

    public AutoBuyer(Action<string> command, CrystalTracker crystalTracker)
    {
        cmd = command; crystals = crystalTracker;
        var life = Plugin.Life;
        life.RegisterListener(AddonEvent.PostSetup, "ItemSearch", OnSearchOpen);
        life.RegisterListener(AddonEvent.PreFinalize, "ItemSearch", OnSearchClose);
        life.RegisterListener(AddonEvent.PostSetup, "ItemSearchResult", OnResultOpen);
        life.RegisterListener(AddonEvent.PreFinalize, "ItemSearchResult", OnResultClose);
        life.RegisterListener(AddonEvent.PostSetup, "SelectYesno", OnYesNo);
        life.RegisterListener(AddonEvent.PreFinalize, "SelectYesno", OnYesNoClose);
        life.RegisterListener(AddonEvent.PostSetup, "InputNumeric", OnNumeric);

        try
        {
            fireHook = Plugin.Hooks.HookFromAddress<FireCbDelegate>(AtkUnitBase.Addresses.FireCallback.Value, FireDetour);
            fireHook.Enable();
        }
        catch (Exception e) { Plugin.Log.Warning("[TCBuy] FireCallback hook failed: " + e.Message); }

        Plugin.Mb.ItemPurchased += OnPurchased;
        Plugin.Mb.OfferingsReceived += OnOfferings;
        Plugin.Fw.Update += Tick;
        Plugin.Chat.ChatMessage += OnChat;
    }

    void OnSearchOpen(AddonEvent t, AddonArgs a) => searchAddon = (AtkUnitBase*)a.Addon.Address;
    void OnSearchClose(AddonEvent t, AddonArgs a) => searchAddon = null;
    void OnResultClose(AddonEvent t, AddonArgs a) { resultAddon = null; resultItemId = 0; }
    void OnYesNoClose(AddonEvent t, AddonArgs a) => yesAddon = null;

    // log de callbacks (diagnostico, desligado por padrao)
    byte FireDetour(AtkUnitBase* addon, uint count, AtkValue* values, byte close)
    {
        if (LogCallbacks)
            try
            {
                var name = addon->NameString;
                var sb = new StringBuilder();
                sb.Append($"{DateTime.Now:HH:mm:ss.fff} FireCallback addon={name} count={count} close={close} :");
                for (uint k = 0; k < count && k < 16; k++)
                {
                    var v = values[k];
                    string s = v.Type switch
                    {
                        AtkValueType.Int => v.Int.ToString(),
                        AtkValueType.UInt => v.UInt.ToString(),
                        AtkValueType.Bool => v.Byte.ToString(),
                        AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString => "\"" + v.String.ToString() + "\"",
                        _ => "?"
                    };
                    sb.Append($" [{k}]{v.Type}={s}");
                }
                File.AppendAllText(Desk("tcbuy-callbacks.txt"), sb.AppendLine().ToString());
            }
            catch { }
        return fireHook!.Original(addon, count, values, close);
    }

    // ---------- callbacks do jogo ----------
    void FireInts(AtkUnitBase* addon, params int[] ints)
    {
        var v = stackalloc AtkValue[ints.Length];
        NativeMemory.Clear(v, (nuint)(sizeof(AtkValue) * ints.Length));
        for (int k = 0; k < ints.Length; k++) { v[k].Type = AtkValueType.Int; v[k].Int = ints[k]; }
        addon->FireCallback((uint)ints.Length, v, true);
    }

    void FireSearchText(AtkUnitBase* addon, string text)
    {
        const int n = 8;
        var v = stackalloc AtkValue[n];
        NativeMemory.Clear(v, (nuint)(sizeof(AtkValue) * n));
        v[0].Type = AtkValueType.Int; v[0].Int = 9;
        var bytes = Encoding.UTF8.GetBytes(text);
        for (int idx = 3; idx <= 4; idx++)
        {
            var p = (byte*)Marshal.AllocHGlobal(bytes.Length + 1);
            for (int b = 0; b < bytes.Length; b++) p[b] = bytes[b];
            p[bytes.Length] = 0;
            v[idx].Type = AtkValueType.String;
            v[idx].String = p;
        }
        addon->FireCallback(n, v, true);
    }

    void SelectSearchRow(int row) => FireInts(searchAddon, 5, row);
    void ClickResultRow(int row) => FireInts(resultAddon, 2, row);
    void CloseResult() { if (resultAddon != null) FireInts(resultAddon, -1); }

    // fecha a lista de ofertas E a janela do Market Board (necessario para o Lifestream conseguir viajar)
    void CloseMb()
    {
        if (resultAddon != null) FireInts(resultAddon, -1);
        if (searchAddon != null) searchAddon->Close(true);
    }

    // diagnostico da viagem (aparece no chat)
    void Trip(string msg) => Plugin.Chat.Print(Loc.T("[TCBuy][viagem] ") + msg);

    // ---------- controle ----------
    /// <summary>Comprando de verdade agora (pausado não conta).</summary>
    public bool Active => State != Step.Idle && !Paused;

    public void Start(PlanResult plan, List<Need> needs, RunKind kind)
    {
        if (Plugin.CrafterBusy()) return;
        Kind = kind;
        route = plan.Stops; replans = 0; replanTask = null; Summary = ""; closeTries = 0;
        yesAddon = null; yesAt = default; knownWorld = ""; Paused = PauseRequested = false; pausedTotal = TimeSpan.Zero;
        resuming = false; Deposits = crystalDeposits = 0; dVendor = dRoute = false;
        crystalDepositsPlanned = plan.Deposits.Count;
        PlannedDeposits = crystalDepositsPlanned + (DryRun ? 0 : VendorTrips(plan.Vendor));
        Progress.Clear(); StopStatus.Clear(); BoughtOffers.Clear(); VendorStatus.Clear();
        BlockedWorlds.Clear(); blockReplan = false;
        foreach (var n in needs.GroupBy(x => x.Id))
            Progress[n.Key] = new Prog
            {
                Id = n.Key, Name = n.First().Name, Need = n.Sum(x => x.Qty),
                Ref = plan.Ref.GetValueOrDefault(n.Key),
                Skipped = plan.Skipped.Any(s => s.Item.Id == n.Key),
                Vendor = plan.Vendor.Any(v => v.Item.Id == n.Key)
            };
        foreach (var s in route) foreach (var b in s.Buys) StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending;
        vendors = plan.Vendor.OrderBy(v => v.Vendor.Territory).ThenBy(v => v.Vendor.NpcId).ToList();
        foreach (var v in vendors) VendorStatus[v.Item.Id] = ItemStatus.Pending;
        ClicksTotal = route.Sum(s => s.Buys.Count) + vendors.Sum(v => (v.Item.Qty + BatchOf(v.Item.Id) - 1) / BatchOf(v.Item.Id)); ClicksDone = 0;
        StartedAt = DateTime.UtcNow; moveT0 = DateTime.UtcNow;
        w = 0; vi = 0; wait = default;
        if (route.Count > 0) BeginStop();
        if (vendors.Count > 0) { State = Step.Vendor; vs = VSub.Start; }
        else if (route.Count > 0) State = Step.Travel;
        else AfterRoute();
    }

    public void Stop()
    {
        if (State is Step.Vendor or Step.Deposit) cmd("/vnav stop");
        State = Step.Idle; replanTask = null; yesAddon = null; yesAt = default; sentTravel = false;
        Paused = PauseRequested = false; CurrentLabel = "";
    }

    // Pausa no proximo ponto seguro (nunca no meio de um clique de compra ou de uma confirmacao).
    public void Pause()
    {
        if (State == Step.Idle || Paused) return;
        PauseRequested = true;
        Plugin.Chat.Print(Loc.T("[TCBuy] Pausando no próximo ponto seguro..."));
    }

    public void Resume()
    {
        if (State == Step.Idle) return;
        if (PauseRequested && !Paused) { PauseRequested = false; Plugin.Chat.Print(Loc.T("[TCBuy] Pausa cancelada.")); return; }
        if (!Paused || Plugin.CrafterBusy()) return;
        Paused = false; PauseRequested = false;
        pausedTotal += DateTime.UtcNow - pausedAt;
        var now = DateTime.UtcNow;
        // o jogador pode ter se mexido ou trocado de mundo durante a pausa: retoma a partir de um estado conhecido
        var cw = CurrentWorld();
        if (cw != null && cw != knownWorld) knownWorld = "";
        switch (State)
        {
            case Step.Vendor: vs = VSub.Start; vTries = 0; break;           // refaz o caminho até o vendedor (pula o que ja foi feito)
            case Step.Deposit: ds = DSub.Start; ri = 0; dQueue = null; dTries = 0; break;   // volta ao sino e tenta todos os retainers de novo
            case Step.Replan: break;
            default:
                resuming = State is Step.Buying or Step.Confirm or Step.Search;
                closeTries = 0; State = Step.Travel; break;     // confere o mundo e volta ao Market Board
        }
        searchStart = default; cmdSentAt = now; subStart = now; wait = now.AddSeconds(0.5);
        Plugin.Chat.Print(Loc.T("[TCBuy] Continuando de onde parou."));
    }

    bool AtSafePoint => State switch
    {
        Step.Confirm => false,
        Step.Buying => sub != Sub.Click,
        Step.Vendor => vs != VSub.WaitBuy,
        Step.Deposit => ds is not (DSub.WaitMove or DSub.Context or DSub.WaitContext),
        _ => true
    };

    void Finish(string msg)
    {
        var el = Elapsed;
        Summary = msg + Loc.F(" Tempo total: {0}.", el.TotalHours >= 1 ? $"{(int)el.TotalHours} h {el.Minutes:00} min" : $"{(int)el.TotalMinutes} min {el.Seconds:00} s");
        Plugin.Chat.Print("[TCBuy] " + Summary); State = Step.Idle; CurrentLabel = ""; sentTravel = false;
        Paused = PauseRequested = false;
        CloseMb();   // nao deixa o Market Board aberto ao terminar
    }

    Goal Cur => goals[gi];

    void BeginStop()
    {
        goals = route[w].Buys.GroupBy(b => b.Item.Id)
            .Select(g => new Goal(g.First().Item, g.Sum(b => b.Offer.Qty), g.Max(b => b.Offer.Price))).ToList();
        gi = 0; searchStart = default; stopReached = false; goalClicked = false; chunkClicks = 0;
    }

    void EndStop()
    {
        w++;
        if (w >= route.Count) { AfterRoute(); return; }
        BeginStop(); closeTries = 0; State = Step.Travel; moveT0 = DateTime.UtcNow;
        wait = Ms(1, WorldDelay);   // atraso entre terminar uma parada e viajar para o proximo mundo
    }

    // Fim da rota: o que faltou (inclusive o que foi pulado) e re-checado no Universalis com dados novos.
    void AfterRoute()
    {
        if (DryRun) { Finish(Loc.T("Simulação concluída.")); return; }
        var left = Progress.Values.Where(p => !p.Vendor && p.Bought < p.Need).ToList();
        if (left.Count == 0)
        {
            var vendorLeft = Progress.Values.Count(p => p.Vendor && p.Bought < p.Need);
            Finish(vendorLeft == 0 ? Loc.T("Compra concluída.") : Loc.F("Concluído; {0} item(ns) de vendedor incompleto(s).", vendorLeft));
            return;
        }
        if (replans >= MaxReplans) { Finish(Loc.F("Concluído com pendências: {0} item(ns) incompleto(s).", left.Count)); return; }
        State = Step.Replan; wait = Ms(1);
    }

    // soma ao item o gasto extra REAL desta etapa (so o excesso de pilhas)
    void BookChunk()
    {
        if (chunkBought > 0 && chunkIdeal >= 0 && goals.Count > 0)
            Progress[Cur.Item.Id].Extra += Math.Max(0, chunkSpent - chunkIdeal);
        chunkSpent = 0; chunkIdeal = -1;
    }

    void FinishGoal(ItemStatus st)
    {
        BookChunk();
        StopStatus[(route[w].World, Cur.Item.Id)] = st;
        CloseResult();
        goalClicked = false; chunkClicks = 0;
        gi++;
        if (gi >= goals.Count) { EndStop(); return; }
        searchStart = default; State = Step.Search; wait = Ms(1.2, SearchDelay);
    }

    void SkipCurrent(string why)
    {
        Plugin.Chat.PrintError(Loc.F("[TCBuy] {0} em {1}: {2}. Pulando (re-checo no fim da rota).", Cur.Item.Name, route[w].World, why));
        FinishGoal(ItemStatus.Skipped);
    }

    void StartGoal()
    {
        bool keep = resuming; resuming = false;
        if (!keep) { chunkBought = 0; chunkSpent = 0; chunkIdeal = -1; chunkClicks = 0; }
        rowTry = 0; sub = Sub.Type;
        if (!stopReached)
        {   // mede quanto levou para chegar a este servidor e abrir o Market Board
            stopReached = true;
            var dur = (DateTime.UtcNow - moveT0).TotalSeconds;
            if (route[w].Dc == HomeDc) Upd(ref avgMoveSame, ref nMoveSame, dur); else Upd(ref avgMoveDc, ref nMoveDc, dur);
            var cw = CurrentWorld();
            Trip($"Market Board aberto. Esperado='{route[w].World}', o jogo informa='{cw ?? "?"}', tempo {dur:0}s.");
        }
        knownWorld = route[w].World;      // a partir daqui sabemos onde estamos, sem depender de ler o nome do jogo
        sentTravel = false;
        goalT0 = DateTime.UtcNow; goalClicked = false;
        StopStatus[(route[w].World, Cur.Item.Id)] = ItemStatus.Buying;
        CurrentLabel = Loc.F("{0} x{1} em {2}", Cur.Item.Name, Cur.Units, route[w].World);
        State = Step.Buying; wait = Ms(0.5, SearchDelay);
    }

    string? CurrentWorld() => Plugin.Objs.LocalPlayer?.CurrentWorld.Value.Name.ExtractText();

    IGameObject? FindBoard() => Plugin.Objs
        .Where(o => o.ObjectKind == ObjectKind.EventObj && o.Name.TextValue == Loc.T("Market Board"))
        .OrderBy(o => Plugin.Objs.LocalPlayer == null ? 0 : Vector3.Distance(Plugin.Objs.LocalPlayer.Position, o.Position))
        .FirstOrDefault();

    // ja estamos no mundo certo: so falta chegar ao balcao
    void Arrived()
    {
        sentTravel = false; departed = true; inTransit = false;
        searchStart = default; State = Step.Search;
        wait = Ms(resuming ? 0.3 : 1.5);
    }

    // ---------- loop principal ----------
    void Tick(IFramework _)
    {
        if (State == Step.Idle || Paused || DateTime.UtcNow < wait) return;
        var now = DateTime.UtcNow;
        if (PauseRequested && AtSafePoint)
        {
            Paused = true; PauseRequested = false; pausedAt = now;
            if (State is Step.Vendor or Step.Deposit) cmd("/vnav stop");
            CurrentLabel = Loc.T("Pausado: ") + CurrentLabel;
            Plugin.Chat.Print(Loc.T("[TCBuy] Pausado. Use Continuar (ou /tcbuy pause) para seguir de onde parou."));
            return;
        }
        var cs = Plugin.Client; var objs = Plugin.Objs; var targets = Plugin.Targets;
        switch (State)
        {
            case Step.Travel:
            {
                var stop = route[w];
                var cw = CurrentWorld() ?? "";
                // onde estamos: se ja abrimos um Market Board nesta execucao, isso e mais confiavel que ler o nome do mundo
                originWorld = knownWorld != "" ? knownWorld : cw;

                // ja estamos la: NAO manda "/li <mundo>" (o Lifestream responde "Already in this world"); so vai ao balcao
                if (originWorld == stop.World) { Trip(Loc.F("ja estou em '{0}': vou ao Market Board.", stop.World)); Arrived(); break; }

                // 1) fecha o Market Board (senao o Lifestream nao consegue viajar)
                if ((resultAddon != null || searchAddon != null) && closeTries < 6)
                { closeTries++; CloseMb(); wait = Ms(0.8); break; }

                Trip($"proxima parada '{stop.World}'. Origem='{originWorld}' (jogo informa '{cw}').");
                // 2) UM comando faz tudo: viaja (inclusive entre Data Centers) e vai ate o Market Board
                resuming = false;   // mudou de mundo: a etapa recomeca (o que ja foi comprado continua contado)
                CurrentLabel = Loc.F("Viajando para {0}", stop.World);
                cmd($"/li {stop.World} mb");
                Trip($"enviado: /li {stop.World} mb");
                cmdSentAt = lastCmd = now; travelCmdCount = 1;
                sentTravel = true; departed = false; inTransit = false;
                searchStart = default; State = Step.Search; wait = Ms(3);
                break;
            }

            case Step.Search:
            {
                var me = objs.LocalPlayer;
                var target = route[w].World;

                // tela de loading / logout (travessia de mundo ou de Data Center)
                if (me == null || !cs.IsLoggedIn)
                {
                    if (sentTravel && !departed) Trip("loading/logout detectado: a viagem comecou.");
                    if (sentTravel) departed = true;
                    inTransit = true; lastMove = now; wait = Ms(1); break;
                }
                var curW = CurrentWorld();
                if (sentTravel && !departed && originWorld != "" && curW != null && curW != originWorld)
                { departed = true; Trip(Loc.F("mundo mudou de '{0}' para '{1}'.", originWorld, curW)); }
                if (inTransit) { inTransit = false; searchStart = default; Trip(Loc.F("de volta ao jogo (mundo '{0}').", curW ?? "")); }   // reinicia o timeout

                // ainda no mundo de origem: NAO interage com o balcao de la; so reenvia o comando se nada acontecer
                if (sentTravel && !departed)
                {
                    if (CheckTravelDialog()) break;
                    // o Lifestream desistiu (parado ha 20s sem sair do mundo) ou nada aconteceu em 90s: a tentativa falhou
                    if (Game.LifestreamBusyOr(true)) idleSince = default;
                    else if (idleSince == default) idleSince = now;
                    bool gaveUp = idleSince != default && now - idleSince > TimeSpan.FromSeconds(20) && now - cmdSentAt > TimeSpan.FromSeconds(20);
                    if (gaveUp || now - cmdSentAt > TimeSpan.FromSeconds(90))
                    {
                        idleSince = default;
                        if (travelCmdCount >= 2) { BlockWorld(target, Loc.T("a viagem não começou depois de 2 tentativas")); break; }
                        Trip($"viagem nao comecou; reenviando /li {target} mb ({travelCmdCount + 1}/2).");
                        cmd($"/li {target} mb"); cmdSentAt = lastCmd = now; travelCmdCount++;
                    }
                    wait = Ms(1); break;
                }

                if (searchStart == default)
                {
                    searchStart = now; lastPos = me.Position;
                    lastMove = sentTravel ? now : now.AddSeconds(-10);
                    if (!sentTravel) lastCmd = DateTime.MinValue;
                }
                if (now - searchStart > TimeSpan.FromSeconds(240))
                { Plugin.Chat.PrintError(Loc.T("[TCBuy] Não consegui chegar ao Market Board (timeout 240s). Parando.")); Stop(); break; }

                if (searchAddon != null) { StartGoal(); break; }

                CurrentLabel = Loc.F("Indo ao Market Board de {0}", target);
                if (Vector3.Distance(me.Position, lastPos) > 0.5f) { lastMove = now; lastPos = me.Position; }

                // perto de um Market Board (ou ja mirando nele): abre
                var board = FindBoard();
                var tgt = targets.Target;
                var targetingBoard = tgt != null && tgt.Name.TextValue == Loc.T("Market Board")
                                     && Vector3.Distance(me.Position, tgt.Position) < 6f;
                var near = targetingBoard || (board != null && Vector3.Distance(me.Position, board.Position) < 4.5f);
                if (near)
                {
                    if (now >= nextInteract) { Game.Interact(targetingBoard ? tgt! : board!); nextInteract = now.AddSeconds(3); }
                }
                // parado ha muito tempo e longe do balcao: reenvia SO "/li mb" (nunca "/li <mundo>": ja chegamos, daria "Already in this world")
                else if (now - lastMove > TimeSpan.FromSeconds(sentTravel ? 15 : 4) && now - lastCmd > TimeSpan.FromSeconds(sentTravel ? 30 : 8))
                {
                    Trip(Loc.T("parado longe do balcao; enviando /li mb."));
                    cmd("/li mb"); lastCmd = now;
                }
                wait = Ms(1); break;
            }

            case Step.Buying:
                if (searchAddon == null && resultAddon == null) { searchStart = default; State = Step.Search; break; }
                switch (sub)
                {
                    case Sub.Type:
                        if (searchAddon == null) break;
                        FireSearchText(searchAddon, Cur.Item.Name);
                        sub = Sub.PickRow; wait = Ms(1.5, SearchDelay); break;

                    case Sub.PickRow:
                        if (searchAddon == null) { wait = Ms(1); break; }
                        if (rowTry > 8) { SkipCurrent(Loc.T("item não encontrado na lista")); break; }
                        needOffersAfter = now; ignoreOffers = false;
                        SelectSearchRow(rowTry);
                        subStart = now; sub = Sub.WaitResult; wait = Ms(1.5); break;

                    case Sub.WaitResult:
                        if (resultAddon != null && resultItemId == Cur.Item.Id)
                        { subStart = now; sub = Sub.WaitOffers; break; }
                        if (resultAddon != null) { CloseResult(); rowTry++; sub = Sub.PickRow; wait = Ms(1, SearchDelay); break; }
                        if (now - subStart > TimeSpan.FromSeconds(6)) { rowTry++; sub = Sub.PickRow; wait = Ms(0, SearchDelay); }
                        break;

                    case Sub.WaitOffers:
                        if (resultAddon == null) { sub = Sub.PickRow; break; }
                        // lista nova chegou do servidor e assentou
                        if (offeringsAt >= needOffersAfter && now - offeringsAt >= TimeSpan.FromSeconds(1.2))
                        { sub = Sub.Decide; break; }
                        // depois de uma compra, sem pacote novo: segue com a lista local (SEM fechar nem pesquisar de novo)
                        if (chunkBought > 0 && now - subStart > TimeSpan.FromSeconds(2.5))
                        { ignoreOffers = true; sub = Sub.Decide; break; }
                        if (now - subStart > TimeSpan.FromSeconds(8)) SkipCurrent(Loc.T("sem resposta do servidor"));
                        break;

                    case Sub.Decide: Decide(now); break;

                    case Sub.Click:
                        if (resultAddon == null) { sub = Sub.PickRow; break; }
                        needOffersAfter = now; ignoreOffers = false;     // pacotes depois do clique sao "frescos"
                        // medicao de tempo: 1o clique do item => preparo (pesquisa); demais => ciclo entre compras
                        if (!goalClicked) { goalClicked = true; Upd(ref avgSetup, ref nSetup, (now - goalT0).TotalSeconds); }
                        else Upd(ref avgCycle, ref nCycle, (now - lastClickT).TotalSeconds);
                        lastClickT = now;
                        ClickResultRow(pendingRow);
                        State = Step.Confirm; yesAt = default; confirmDeadline = now.AddSeconds(8);
                        break;
                }
                break;

            case Step.Confirm:
                if (yesAddon != null)
                {
                    if (yesAt == default) yesAt = now.AddMilliseconds(Roll(BuyDelay));   // atraso antes de confirmar
                    if (now >= yesAt)
                    {
                        FireInts(yesAddon, 0);   // 0 = Sim
                        yesAddon = null; yesAt = default;
                        confirmDeadline = now.AddSeconds(8);
                    }
                    wait = now.AddMilliseconds(50);
                    break;
                }
                if (now > confirmDeadline) SkipCurrent(Loc.T("nenhuma confirmação apareceu"));
                break;

            case Step.Replan: DoReplan(now); break;
            case Step.Vendor: VendorTick(now); break;
            case Step.Deposit: DepositTick(now); break;
        }
    }

    // ---------- decisao de compra neste mundo ----------
    void Decide(DateTime now)
    {
        var g = Cur; var p = Progress[g.Item.Id];
        int remGlobal = p.Need - p.Bought;
        int target = Math.Min(remGlobal, g.Units - chunkBought);
        if (target <= 0) { FinishGoal(ItemStatus.Done); return; }

        // lista como aparece no jogo (preco crescente) -> indice da linha = posicao aqui
        var all = listings.OrderBy(l => l.Price).ThenBy(l => l.Order).ToList();
        double limit = g.MaxPrice * Tolerance;
        var cand = new List<(int row, Listing l)>();
        for (int r = 0; r < all.Count; r++)
            if (all[r].Price <= limit && all[r].Price <= MaxGilPerItem)
                cand.Add((r, new Listing(route[w].World, route[w].Dc, all[r].Price, all[r].Qty)));

        int avail = cand.Sum(c => c.l.Qty);
        if (avail <= 0) { SkipCurrent(Loc.F("nenhuma oferta dentro do limite de preço (≤ {0})", limit.ToString("N0"))); return; }
        int tgt = Math.Min(target, avail);
        var candL = cand.Select(c => c.l).ToList();
        var plan = Planner.Cheapest(candL, tgt);
        if (plan == null) { SkipCurrent(Loc.T("não consegui montar a combinação de ofertas")); return; }

        var picks = plan.Value.idx;
        long idealNow = Planner.FracCost(candL, tgt);                 // custo ideal (pilhas divisiveis) do que falta nesta etapa
        if (chunkIdeal < 0) chunkIdeal = idealNow;                    // referencia da etapa inteira (1a decisao)
        long extraAfter = p.Extra + Math.Max(0, chunkSpent + plan.Value.cost - chunkIdeal);
        string desc = string.Join(" + ", picks.Select(i => $"{candL[i].Qty}x{candL[i].Price:N0}"));
        Plugin.Chat.Print(Loc.F("[TCBuy] {0} @ {1}: faltam {2} (aqui {3}); combinação {4} = {5} gil, gasto extra projetado {6} (limite {7}).", g.Item.Name, route[w].World, remGlobal, target, desc, plan.Value.cost.ToString("N0"), extraAfter.ToString("N0"), MaxOverspend.ToString("N0")));

        if (extraAfter > MaxOverspend) { SkipCurrent(Loc.F("gasto extra {0} passa do limite {1}", extraAfter.ToString("N0"), MaxOverspend.ToString("N0"))); return; }

        if (DryRun)
        {
            Plugin.Chat.Print(Loc.T("[TCBuy][SIMULAÇÃO] não comprou nada."));
            FinishGoal(ItemStatus.Done); return;
        }

        pendingRow = picks.Select(i => cand[i].row).Min();     // compra a mais barata do plano; depois reavalia
        intended = all[pendingRow];

        // cristais: o inventário guarda no máximo 9999 de cada tipo. Se esta pilha não cabe, deposita nos retainers antes.
        if (CrystalTracker.IsCrystal(g.Item.Id))
        {
            int have = crystals.LiveInventory(g.Item.Id);
            if (have + intended.Qty > CrystalCap - CrystalMargin)
            {
                Plugin.Chat.Print(Loc.F("[TCBuy] {0}: {1} no inventário + {2} passaria de {3}. Indo depositar nos retainers.", g.Item.Name, have.ToString("N0"), intended.Qty.ToString("N0"), (CrystalCap - CrystalMargin).ToString("N0")));
                intended = null;
                StartDeposit(g.Item.Id, have);
                return;
            }
        }

        // sem espaço vazio nas bolsas o jogo recusa a compra: guarda nos retainers o que já foi comprado
        else if (EmptySlots() == 0)
        {
            Plugin.Chat.Print(Loc.T("[TCBuy] Inventário cheio. Depositando nos retainers e voltando à rota."));
            intended = null;
            StartRouteDeposit();
            return;
        }

        sub = Sub.Click;
        wait = Ms(0, BuyDelay);                                // atraso antes de clicar na oferta
    }

    // ---------- reprogramacao: o que faltou e comprado em outros servidores ----------
    void DoReplan(DateTime now)
    {
        if (replanTask == null)
        {
            var left = Progress.Values.Where(p => !p.Vendor && p.Bought < p.Need).ToList();
            if (left.Count == 0) { Finish(Loc.T("Compra concluída.")); return; }
            if (!blockReplan) replans++;
            foreach (var p in left) p.Skipped = false;      // re-checa inclusive o que foi pulado
            var needs = left.Select(p => new Need(p.Id, p.Name, p.Need - p.Bought)).ToList();
            var extraLeft = left.ToDictionary(p => p.Id, p => Math.Max(0, MaxOverspend - p.Extra));
            var curWorld = knownWorld != "" ? knownWorld : (CurrentWorld() ?? HomeWorld);
            var avoid = BlockedWorlds.Concat(NeverWorlds).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scope = Scope; var hdc = HomeDc; var cross = Cross; var wp = WorldPenalty; var dp = DcPenalty;
            CurrentLabel = Loc.T("Re-checando o que faltou no Universalis");
            Plugin.Chat.Print(Loc.F("[TCBuy] Re-checando no Universalis ({0}/{1}): {2}", replans, MaxReplans, string.Join(", ", left.Select(p => $"{p.Need - p.Bought}x {p.Name}"))));
            replanTask = Task.Run(() => Replanner.RunAsync(scope, needs, hdc, curWorld, cross, wp, dp, extraLeft, avoid));
            wait = now.AddSeconds(1); return;
        }
        if (!replanTask.IsCompleted) { wait = now.AddSeconds(1); return; }
        if (replanTask.IsFaulted) { blockReplan = false; Finish(Loc.T("Erro ao re-checar: ") + replanTask.Exception?.GetBaseException().Message); replanTask = null; return; }

        var np = replanTask.Result; replanTask = null; blockReplan = false;
        foreach (var s in np.Skipped)
            if (Progress.TryGetValue(s.Item.Id, out var pr))
            {
                pr.Skipped = true;
                Plugin.Chat.PrintError($"[TCBuy] {s.Item.Name}: {s.Reason}.");
            }
        foreach (var kv in np.Ref) if (Progress.TryGetValue(kv.Key, out var pr2) && pr2.Ref == 0) pr2.Ref = kv.Value;
        if (np.Stops.Count == 0) { Finish(Loc.T("Sobraram itens sem ofertas dentro dos limites.")); return; }

        route = np.Stops;
        foreach (var s in route) foreach (var b in s.Buys) { StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending; BoughtOffers.Remove((s.World, b.Item.Id)); }
        ClicksTotal = ClicksDone + route.Sum(s => s.Buys.Count);
        w = 0; BeginStop(); closeTries = 0; State = Step.Travel; moveT0 = now; wait = Ms(1, WorldDelay);
    }

    // ---------- eventos do jogo ----------
    void OnResultOpen(AddonEvent t, AddonArgs a)
    {
        resultAddon = (AtkUnitBase*)a.Addon.Address;
        resultItemId = resultAddon->AtkValuesCount > 0 ? (uint)resultAddon->AtkValues[0].Int : 0;
    }

    // pacotes de ofertas nao vem ordenados: acumula todas as ofertas desta busca
    void OnOfferings(IMarketBoardCurrentOfferings o)
    {
        if (ignoreOffers) return;
        var l = o.ItemListings;
        if (l == null || l.Count == 0) return;
        if (offeringsAt < needOffersAfter) { listings.Clear(); arrival = 0; }   // 1o pacote depois do clique/da busca
        foreach (var x in l) listings.Add(new Live(x.PricePerUnit, (int)x.ItemQuantity, arrival++));
        offeringsAt = DateTime.UtcNow;
    }

    void OnYesNo(AddonEvent t, AddonArgs a)
    {
        if (State != Step.Confirm) return;
        yesAddon = (AtkUnitBase*)a.Addon.Address;   // o clique em "Sim" acontece no Tick, apos o atraso
        yesAt = default;
    }

    void OnNumeric(AddonEvent t, AddonArgs a)
    {
        if (State != Step.Confirm) return;
        Plugin.Chat.PrintError(Loc.T("[TCBuy] O jogo pediu uma quantidade (InputNumeric). Ainda não sei responder: parando."));
        Stop();
    }

    void OnPurchased(IMarketBoardPurchase p)
    {
        if (State == Step.Idle || goals.Count == 0 || State is Step.Vendor or Step.Deposit) return;
        int qty = (int)p.ItemQuantity;
        var bought = intended; intended = null;
        if (bought != null && bought.Qty != qty)
        {
            Plugin.Chat.PrintError(Loc.F("[TCBuy] Comprou {0} unidades, mas o plano era {1}. A ordem da lista não bate: PARANDO por segurança.", qty, bought.Qty));
            Stop(); return;
        }
        var g = Cur; var pr = Progress[g.Item.Id];
        long paid = (bought?.Price ?? 0) * qty;
        pr.Spent += MarketTax.WithBuyerTax(paid); chunkSpent += paid;
        pr.Bought += qty; chunkBought += qty;
        ClicksDone++; chunkClicks++;
        var key = (route[w].World, g.Item.Id);
        if (!BoughtOffers.TryGetValue(key, out var done)) BoughtOffers[key] = done = new();
        done.Add((qty, bought?.Price ?? 0));
        if (pr.Bought >= pr.Need || chunkBought >= g.Units)
        {
            // FinishGoal contabiliza o gasto extra real da etapa antes de seguir
            Plugin.Chat.Print(Loc.F("[TCBuy] {0}: {1}/{2} no total, gasto {3} gil.", g.Item.Name, pr.Bought, pr.Need, pr.Spent.ToString("N0")));
            FinishGoal(ItemStatus.Done);
        }
        else
        {
            // mesmo item: mantem a janela aberta. Se o servidor ainda nao mandou a lista nova, tira a oferta comprada da lista local.
            if (offeringsAt < needOffersAfter && bought != null) listings.RemoveAll(l => l.Order == bought.Order);
            subStart = DateTime.UtcNow; sub = Sub.WaitOffers; State = Step.Buying; wait = Ms(0.8);
        }
    }

    public void Dispose()
    {
        Plugin.Fw.Update -= Tick; Plugin.Chat.ChatMessage -= OnChat; Plugin.Mb.ItemPurchased -= OnPurchased; Plugin.Mb.OfferingsReceived -= OnOfferings;
        fireHook?.Dispose();
        Plugin.Life.UnregisterListener(OnSearchOpen, OnSearchClose, OnResultOpen, OnResultClose, OnYesNo, OnYesNoClose, OnNumeric);
    }
}
