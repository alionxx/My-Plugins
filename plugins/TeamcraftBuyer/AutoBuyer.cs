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
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace TeamcraftBuyer;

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

public unsafe class AutoBuyer : IDisposable
{
    enum Sub { Type, PickRow, WaitResult, WaitOffers, Decide, Click }
    // Extra = gasto extra ja realizado neste item (so o excesso por comprar pilhas inteiras)
    public sealed class Prog { public uint Id; public string Name = ""; public int Need, Bought; public long Spent, Ref, Extra; public bool Skipped; }
    record Goal(Need Item, int Units, long MaxPrice);
    record Live(long Price, int Qty, int Order);

    readonly IAddonLifecycle life; readonly IMarketBoard mb; readonly IFramework fw;
    readonly IClientState cs; readonly IChatGui chat; readonly IObjectTable objs;
    readonly ITargetManager targets; readonly Action<string> cmd;

    // ---- configuracao (definida pela UI) ----
    public Step State = Step.Idle;
    public bool DryRun = true;
    public float Tolerance = 1.15f;
    public int MaxGilPerItem = 500_000;
    public long MaxOverspend = 5_000;
    public string HomeDc = "", HomeWorld = "", Scope = "";
    public bool Cross; public long WorldPenalty = 20_000, DcPenalty = 200_000;

    // atrasos aleatorios definidos pelo usuario (ms)
    public bool UseDelays = true;
    public DelayRange WorldDelay = new() { MinMs = 1500, MaxMs = 3500 };    // entre uma parada e o proximo mundo
    public DelayRange SearchDelay = new() { MinMs = 400, MaxMs = 1200 };    // antes de cada acao de pesquisa
    public DelayRange BuyDelay = new() { MinMs = 500, MaxMs = 1500 };       // antes de clicar na oferta e de confirmar
    int Roll(DelayRange r) => UseDelays ? r.Roll() : 0;
    DateTime Ms(double sec, DelayRange? r = null) => DateTime.UtcNow.AddSeconds(sec).AddMilliseconds(r == null ? 0 : Roll(r));
    double AvgDelay(DelayRange r) => UseDelays ? (r.MinMs + r.MaxMs) / 2000.0 : 0;

    // ---- estado exposto a UI ----
    public readonly Dictionary<uint, Prog> Progress = new();
    public readonly Dictionary<(string World, uint Item), ItemStatus> StopStatus = new();
    public readonly Dictionary<(string World, uint Item), List<(int Qty, long Price)>> BoughtOffers = new();
    public string CurrentLabel = "", Summary = "";
    public IReadOnlyList<RouteStop> CurrentRoute => route;
    public string CurrentWorldName => State != Step.Idle && w < route.Count ? route[w].World : "";
    // oferta (pilha) que esta sendo comprada neste instante
    public (uint Item, string World, int Qty, long Price)? CurrentBuy =>
        intended != null && State != Step.Idle && goals.Count > gi && w < route.Count
            ? (goals[gi].Item.Id, route[w].World, intended.Qty, intended.Price) : null;

    // ---- tempo estimado ----
    public DateTime? StartedAt; public int ClicksTotal, ClicksDone;
    double avgCycle, avgSetup, avgMoveSame, avgMoveDc; int nCycle, nSetup, nMoveSame, nMoveDc;
    DateTime goalT0, moveT0, lastClickT; bool goalClicked, stopReached; int chunkClicks;
    static void Upd(ref double avg, ref int n, double v) { avg = n == 0 ? v : avg * 0.6 + v * 0.4; n++; }

    public TimeSpan Elapsed => StartedAt.HasValue ? DateTime.UtcNow - StartedAt.Value : TimeSpan.Zero;

    // Estimativa do que falta: tempo por compra (clique+confirmacao+espera), por item (pesquisa+escolha)
    // e por viagem (viajar + andar ate o balcao). Usa a media REAL medida na execucao; antes disso, valores padrao + seus atrasos.
    public TimeSpan Remaining()
    {
        if (State == Step.Idle || route.Count == 0) return TimeSpan.Zero;
        double cycle = nCycle > 0 ? avgCycle : 2 * AvgDelay(BuyDelay) + 4.0;
        double setup = nSetup > 0 ? avgSetup : 2 * AvgDelay(SearchDelay) + 7.0;
        double moveSame = nMoveSame > 0 ? avgMoveSame : AvgDelay(WorldDelay) + 40;
        double moveDc = nMoveDc > 0 ? avgMoveDc : AvgDelay(WorldDelay) + 140;
        double t = 0;
        for (int s = w; s < route.Count && s >= 0; s++)
        {
            var stop = route[s]; bool cur = s == w;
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
        return TimeSpan.FromSeconds(t);
    }

    List<RouteStop> route = new(); List<Goal> goals = new();
    int w, gi, replans;
    DateTime wait;
    int chunkBought, closeTries;
    long chunkSpent, chunkIdeal = -1;     // gasto real da etapa e custo ideal (sem excesso de pilhas)
    Task<PlanResult>? replanTask;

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

    public AutoBuyer(IAddonLifecycle l, IMarketBoard m, IFramework f, IClientState c,
                     IChatGui ch, IObjectTable o, ITargetManager tg, IGameInteropProvider hooks,
                     Action<string> command)
    {
        life = l; mb = m; fw = f; cs = c; chat = ch; objs = o; targets = tg; cmd = command;
        life.RegisterListener(AddonEvent.PostSetup, "ItemSearch", (_, a) => searchAddon = (AtkUnitBase*)a.Addon.Address);
        life.RegisterListener(AddonEvent.PreFinalize, "ItemSearch", (_, _) => searchAddon = null);
        life.RegisterListener(AddonEvent.PostSetup, "ItemSearchResult", OnResultOpen);
        life.RegisterListener(AddonEvent.PreFinalize, "ItemSearchResult", (_, _) => { resultAddon = null; resultItemId = 0; });
        life.RegisterListener(AddonEvent.PostSetup, "SelectYesno", OnYesNo);
        life.RegisterListener(AddonEvent.PreFinalize, "SelectYesno", (_, _) => yesAddon = null);
        life.RegisterListener(AddonEvent.PostSetup, "InputNumeric", OnNumeric);

        try
        {
            fireHook = hooks.HookFromAddress<FireCbDelegate>(AtkUnitBase.Addresses.FireCallback.Value, FireDetour);
            fireHook.Enable();
        }
        catch (Exception e) { chat.PrintError("[TCBuy] Hook do FireCallback falhou: " + e.Message); }

        mb.ItemPurchased += OnPurchased;
        mb.OfferingsReceived += OnOfferings;
        fw.Update += Tick;
    }

    // log de callbacks (diagnostico)
    byte FireDetour(AtkUnitBase* addon, uint count, AtkValue* values, byte close)
    {
        try
        {
            var name = addon->NameString;
            if (name is "ItemSearch" or "ItemSearchResult" or "SelectYesno" or "InputNumeric")
            {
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
                File.AppendAllText(Desk("callbacks.txt"), sb.AppendLine().ToString());
            }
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
    void Trip(string msg) => chat.Print("[TCBuy][viagem] " + msg);

    // ---------- controle ----------
    public void Start(PlanResult plan, List<Need> needs)
    {
        route = plan.Stops; replans = 0; replanTask = null; Summary = ""; closeTries = 0;
        yesAddon = null; yesAt = default; knownWorld = "";
        Progress.Clear(); StopStatus.Clear(); BoughtOffers.Clear();
        foreach (var n in needs.GroupBy(x => x.Id))
            Progress[n.Key] = new Prog
            {
                Id = n.Key, Name = n.First().Name, Need = n.Sum(x => x.Qty),
                Ref = plan.Ref.GetValueOrDefault(n.Key),
                Skipped = plan.Skipped.Any(s => s.Item.Id == n.Key)
            };
        foreach (var s in route) foreach (var b in s.Buys) StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending;
        ClicksTotal = route.Sum(s => s.Buys.Count); ClicksDone = 0;
        StartedAt = DateTime.UtcNow; moveT0 = DateTime.UtcNow;
        w = 0; BeginStop(); State = Step.Travel; wait = default;
    }

    public void Stop() { State = Step.Idle; replanTask = null; yesAddon = null; yesAt = default; sentTravel = false; }

    void Finish(string msg)
    {
        var el = Elapsed;
        Summary = msg + $" Tempo total: {(el.TotalHours >= 1 ? $"{(int)el.TotalHours} h {el.Minutes:00} min" : $"{(int)el.TotalMinutes} min {el.Seconds:00} s")}.";
        chat.Print("[TCBuy] " + Summary); State = Step.Idle; CurrentLabel = ""; sentTravel = false;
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

    void AfterRoute()
    {
        if (DryRun) { Finish("Simulação concluída."); return; }
        var left = Progress.Values.Where(p => !p.Skipped && p.Bought < p.Need).ToList();
        if (left.Count == 0) { Finish("Compra concluída."); return; }
        if (replans >= 2) { Finish($"Concluído com pendências: {left.Count} item(ns) incompleto(s)."); return; }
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
        chat.PrintError($"[TCBuy] {Cur.Item.Name} em {route[w].World}: {why}. Pulando.");
        FinishGoal(ItemStatus.Skipped);
    }

    void StartGoal()
    {
        chunkBought = 0; chunkSpent = 0; chunkIdeal = -1; chunkClicks = 0; rowTry = 0; sub = Sub.Type;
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
        CurrentLabel = $"{Cur.Item.Name} x{Cur.Units} em {route[w].World}";
        State = Step.Buying; wait = Ms(0.5, SearchDelay);
    }

    string? CurrentDc() => objs.LocalPlayer?.CurrentWorld.Value.DataCenter.Value.Name.ExtractText();
    string? CurrentWorld() => objs.LocalPlayer?.CurrentWorld.Value.Name.ExtractText();

    IGameObject? FindBoard() => objs
        .Where(o => o.ObjectKind == ObjectKind.EventObj && o.Name.TextValue == "Market Board")
        .OrderBy(o => objs.LocalPlayer == null ? 0 : Vector3.Distance(objs.LocalPlayer.Position, o.Position))
        .FirstOrDefault();

    void Interact(IGameObject o)
    {
        targets.Target = o;
        var ts = TargetSystem.Instance();
        if (ts != null) ts->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)o.Address, false);
    }

    // ja estamos no mundo certo: so falta chegar ao balcao
    void Arrived()
    {
        sentTravel = false; departed = true; inTransit = false;
        searchStart = default; State = Step.Search;
        wait = Ms(1.5);
    }

    // ---------- loop principal ----------
    void Tick(IFramework _)
    {
        if (State == Step.Idle || DateTime.UtcNow < wait) return;
        var now = DateTime.UtcNow;
        switch (State)
        {
            case Step.Travel:
            {
                // 1) fecha o Market Board (senao o Lifestream nao consegue viajar)
                if ((resultAddon != null || searchAddon != null) && closeTries < 6)
                { closeTries++; CloseMb(); wait = Ms(0.8); break; }

                var stop = route[w];
                var cw = CurrentWorld() ?? "";
                // onde estamos: se ja abrimos um Market Board nesta execucao, isso e mais confiavel que ler o nome do mundo
                originWorld = knownWorld != "" ? knownWorld : cw;
                Trip($"proxima parada '{stop.World}'. Origem='{originWorld}' (jogo informa '{cw}').");

                // ja estamos la: NAO manda "/li <mundo>" (o Lifestream responde "Already in this world"); so vai ao balcao
                if (originWorld == stop.World) { Trip("ja estou neste mundo: so vou ao Market Board."); Arrived(); break; }

                // 2) UM comando faz tudo: viaja (inclusive entre Data Centers) e vai ate o Market Board
                CurrentLabel = $"Viajando para {stop.World}";
                cmd($"/li {stop.World} mb");
                Trip($"enviado: /li {stop.World} mb");
                cmdSentAt = lastCmd = now; travelCmdCount = 1;
                sentTravel = true; departed = false; inTransit = false;
                searchStart = default; State = Step.Search; wait = Ms(3);
                break;
            }

            // (Step.WaitWorld nao e mais usado: a chegada e detectada pelo Market Board, nao pelo nome do mundo)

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
                { departed = true; Trip($"mundo mudou de '{originWorld}' para '{curW}'."); }
                if (inTransit) { inTransit = false; searchStart = default; Trip($"de volta ao jogo (mundo '{curW}')."); }   // reinicia o timeout

                // ainda no mundo de origem: NAO interage com o balcao de la; so reenvia o comando se nada acontecer
                if (sentTravel && !departed)
                {
                    if (now - cmdSentAt > TimeSpan.FromSeconds(90))
                    {
                        if (travelCmdCount >= 3)
                        { chat.PrintError($"[TCBuy] A viagem para {target} não começou depois de 3 tentativas. Parando."); Stop(); break; }
                        Trip($"viagem nao comecou; reenviando /li {target} mb ({travelCmdCount + 1}/3).");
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
                { chat.PrintError("[TCBuy] Não consegui chegar ao Market Board (timeout 240s). Parando."); Stop(); break; }

                if (searchAddon != null) { StartGoal(); break; }

                CurrentLabel = $"Indo ao Market Board de {target}";
                if (Vector3.Distance(me.Position, lastPos) > 0.5f) { lastMove = now; lastPos = me.Position; }

                // perto de um Market Board (ou ja mirando nele): abre
                var board = FindBoard();
                var tgt = targets.Target;
                var targetingBoard = tgt != null && tgt.Name.TextValue == "Market Board"
                                     && Vector3.Distance(me.Position, tgt.Position) < 6f;
                var near = targetingBoard || (board != null && Vector3.Distance(me.Position, board.Position) < 4.5f);
                if (near)
                {
                    if (now >= nextInteract) { Interact(targetingBoard ? tgt! : board!); nextInteract = now.AddSeconds(3); }
                }
                // parado ha muito tempo e longe do balcao: reenvia SO "/li mb" (nunca "/li <mundo>": ja chegamos, daria "Already in this world")
                else if (now - lastMove > TimeSpan.FromSeconds(sentTravel ? 15 : 4) && now - lastCmd > TimeSpan.FromSeconds(sentTravel ? 30 : 8))
                {
                    Trip("parado longe do balcao; enviando /li mb.");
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
                        if (rowTry > 8) { SkipCurrent("item não encontrado na lista"); break; }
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
                        if (now - subStart > TimeSpan.FromSeconds(8)) SkipCurrent("sem resposta do servidor");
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
                if (now > confirmDeadline) SkipCurrent("nenhuma confirmação apareceu");
                break;

            case Step.Replan: DoReplan(now); break;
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
        if (avail <= 0) { SkipCurrent($"nenhuma oferta dentro do limite de preço (≤ {limit:N0})"); return; }
        int tgt = Math.Min(target, avail);
        var candL = cand.Select(c => c.l).ToList();
        var plan = Planner.Cheapest(candL, tgt);
        if (plan == null) { SkipCurrent("não consegui montar a combinação de ofertas"); return; }

        var picks = plan.Value.idx;
        long idealNow = Planner.FracCost(candL, tgt);                 // custo ideal (pilhas divisiveis) do que falta nesta etapa
        if (chunkIdeal < 0) chunkIdeal = idealNow;                    // referencia da etapa inteira (1a decisao)
        long extraAfter = p.Extra + Math.Max(0, chunkSpent + plan.Value.cost - chunkIdeal);
        string desc = string.Join(" + ", picks.Select(i => $"{candL[i].Qty}x{candL[i].Price:N0}"));
        chat.Print($"[TCBuy] {g.Item.Name} @ {route[w].World}: faltam {remGlobal} (aqui {target}); combinação {desc} = {plan.Value.cost:N0} gil, gasto extra projetado {extraAfter:N0} (limite {MaxOverspend:N0}).");

        if (extraAfter > MaxOverspend) { SkipCurrent($"gasto extra {extraAfter:N0} passa do limite {MaxOverspend:N0}"); return; }

        if (DryRun)
        {
            chat.Print("[TCBuy][SIMULAÇÃO] não comprou nada.");
            FinishGoal(ItemStatus.Done); return;
        }

        pendingRow = picks.Select(i => cand[i].row).Min();     // compra a mais barata do plano; depois reavalia
        intended = all[pendingRow];
        sub = Sub.Click;
        wait = Ms(0, BuyDelay);                                // atraso antes de clicar na oferta
    }

    // ---------- reprogramacao: o que faltou e comprado em outros servidores ----------
    void DoReplan(DateTime now)
    {
        if (replanTask == null)
        {
            var left = Progress.Values.Where(p => !p.Skipped && p.Bought < p.Need).ToList();
            if (left.Count == 0) { Finish("Compra concluída."); return; }
            replans++;
            var needs = left.Select(p => new Need(p.Id, p.Name, p.Need - p.Bought)).ToList();
            var extraLeft = left.ToDictionary(p => p.Id, p => Math.Max(0, MaxOverspend - p.Extra));
            var curWorld = knownWorld != "" ? knownWorld : (CurrentWorld() ?? HomeWorld);
            var scope = Scope; var hdc = HomeDc; var cross = Cross; var wp = WorldPenalty; var dp = DcPenalty;
            chat.Print($"[TCBuy] Reprogramando ({replans}/2): faltam {left.Count} item(ns): {string.Join(", ", left.Select(p => p.Name))}");
            replanTask = Task.Run(() => Replanner.RunAsync(scope, needs, hdc, curWorld, cross, wp, dp, extraLeft));
            wait = now.AddSeconds(1); return;
        }
        if (!replanTask.IsCompleted) { wait = now.AddSeconds(1); return; }
        if (replanTask.IsFaulted) { Finish("Erro ao reprogramar: " + replanTask.Exception?.GetBaseException().Message); replanTask = null; return; }

        var np = replanTask.Result; replanTask = null;
        foreach (var s in np.Skipped) if (Progress.TryGetValue(s.Item.Id, out var pr)) pr.Skipped = true;
        foreach (var kv in np.Ref) if (Progress.TryGetValue(kv.Key, out var pr2) && pr2.Ref == 0) pr2.Ref = kv.Value;
        if (np.Stops.Count == 0) { Finish("Sobraram itens sem ofertas dentro dos limites."); return; }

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
        chat.PrintError("[TCBuy] O jogo pediu uma quantidade (InputNumeric). Ainda não sei responder: parando. Veja o callbacks.txt.");
        Stop();
    }

    void OnPurchased(IMarketBoardPurchase p)
    {
        if (State == Step.Idle || goals.Count == 0) return;
        int qty = (int)p.ItemQuantity;
        var bought = intended; intended = null;
        if (bought != null && bought.Qty != qty)
        {
            chat.PrintError($"[TCBuy] Comprou {qty} unidades, mas o plano era {bought.Qty}. A ordem da lista não bate: PARANDO por segurança.");
            Stop(); return;
        }
        var g = Cur; var pr = Progress[g.Item.Id];
        long paid = (bought?.Price ?? 0) * qty;
        pr.Spent += paid; chunkSpent += paid;
        pr.Bought += qty; chunkBought += qty;
        ClicksDone++; chunkClicks++;
        var key = (route[w].World, g.Item.Id);
        if (!BoughtOffers.TryGetValue(key, out var done)) BoughtOffers[key] = done = new();
        done.Add((qty, bought?.Price ?? 0));
        if (pr.Bought >= pr.Need || chunkBought >= g.Units)
        {
            // FinishGoal contabiliza o gasto extra real da etapa antes de seguir
            chat.Print($"[TCBuy] {g.Item.Name}: {pr.Bought}/{pr.Need} no total, gasto {pr.Spent:N0} gil.");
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
        fw.Update -= Tick; mb.ItemPurchased -= OnPurchased; mb.OfferingsReceived -= OnOfferings;
        fireHook?.Dispose();
        life.UnregisterListener(OnResultOpen, OnYesNo, OnNumeric);
    }
}
