using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Item = Lumina.Excel.Sheets.Item;
using CraftingAssistant.UI;
using static CraftingAssistant.UI.Kit;
namespace CraftingAssistant.Buying;

/// <summary>Aba Comprar: rota, cristais e compra automática (o antigo Teamcraft Buyer).</summary>
public class BuyerView
{
    enum Page { Items, Crystals, Run }

    readonly AutoBuyer buyer; readonly BuyerConfig cfg; readonly CrystalTracker crystals; readonly Action saveCfg;

    // estado da UI
    Page page = Page.Items;
    string input = "", homeDc = "Dynamis", homeWorld = "", status = "";
    bool loading, crossDc, metaLoading;
    DateTime metaRetryAt;
    int dcPenalty = 200_000, worldPenalty = 20_000, maxOverspend = 5_000;
    PlanResult? plan; List<Need> needs = new(); RunKind planKind = RunKind.Items;
    string scrolledTo = "";

    // salvamento automatico
    string lastSig = ""; DateTime lastChange; bool dirty;

    static float S => Theme.Scale;

    public BuyerView(AutoBuyer b, BuyerConfig c, CrystalTracker t, Action save)
    {
        buyer = b; cfg = c; crystals = t; saveCfg = save;
        LoadConfig();
        lastSig = Signature();
    }

    // ---------- persistencia ----------
    void LoadConfig()
    {
        homeDc = cfg.HomeDc; homeWorld = cfg.HomeWorld; crossDc = cfg.CrossDc;
        dcPenalty = cfg.DcPenalty; worldPenalty = cfg.WorldPenalty; maxOverspend = cfg.MaxOverspend;
        input = cfg.Input;
        buyer.Tolerance = cfg.Tolerance; buyer.MaxGilPerItem = cfg.MaxGilPerItem;
        buyer.UseDelays = cfg.UseDelays; buyer.MaxReplans = cfg.MaxReplans;
        buyer.WorldDelay.MinMs = cfg.WorldMin; buyer.WorldDelay.MaxMs = cfg.WorldMax;
        buyer.SearchDelay.MinMs = cfg.SearchMin; buyer.SearchDelay.MaxMs = cfg.SearchMax;
        buyer.BuyDelay.MinMs = cfg.BuyMin; buyer.BuyDelay.MaxMs = cfg.BuyMax;
        buyer.CrystalCap = cfg.CrystalCap; buyer.CrystalMargin = cfg.CrystalMargin;
    }

    void StoreConfig()
    {
        cfg.HomeDc = homeDc; cfg.HomeWorld = homeWorld; cfg.CrossDc = crossDc;
        cfg.DcPenalty = dcPenalty; cfg.WorldPenalty = worldPenalty; cfg.MaxOverspend = maxOverspend;
        cfg.Input = input;
        cfg.Tolerance = buyer.Tolerance; cfg.MaxGilPerItem = buyer.MaxGilPerItem;
        cfg.UseDelays = buyer.UseDelays; cfg.MaxReplans = buyer.MaxReplans;
        cfg.WorldMin = buyer.WorldDelay.MinMs; cfg.WorldMax = buyer.WorldDelay.MaxMs;
        cfg.SearchMin = buyer.SearchDelay.MinMs; cfg.SearchMax = buyer.SearchDelay.MaxMs;
        cfg.BuyMin = buyer.BuyDelay.MinMs; cfg.BuyMax = buyer.BuyDelay.MaxMs;
        cfg.CrystalMargin = buyer.CrystalMargin;
    }

    string Signature() =>
        $"{homeDc}|{homeWorld}|{crossDc}|{dcPenalty}|{worldPenalty}|{maxOverspend}|{buyer.Tolerance}|{buyer.MaxGilPerItem}|{buyer.UseDelays}|{buyer.MaxReplans}|" +
        $"{buyer.WorldDelay.MinMs}|{buyer.WorldDelay.MaxMs}|{buyer.SearchDelay.MinMs}|{buyer.SearchDelay.MaxMs}|{buyer.BuyDelay.MinMs}|{buyer.BuyDelay.MaxMs}|" +
        $"{buyer.CrystalMargin}|{cfg.UseVendors}|{cfg.RouteNames}|{cfg.AvoidWorlds}|{string.Join(",", cfg.CrystalTargets.Select(kv => $"{kv.Key}:{kv.Value}"))}|{input}";

    // grava 1s depois da ultima alteracao (evita escrever a cada tecla)
    public void AutoSave()
    {
        var sig = Signature();
        if (sig != lastSig) { lastSig = sig; lastChange = DateTime.UtcNow; dirty = true; }
        if (dirty && DateTime.UtcNow - lastChange > TimeSpan.FromSeconds(1)) FlushSave();
    }

    public void FlushSave()
    {
        try { StoreConfig(); saveCfg(); dirty = false; } catch { }
    }

    internal static string FmtGil(long g) => g >= 1_000_000 ? $"{g / 1_000_000.0:0.##}M" : g >= 10_000 ? $"{g / 1000.0:0.#}k" : g.ToString("N0");

    void EnsureMeta()
    {
        if (Universalis.WorldDc.Count > 0 || metaLoading || DateTime.UtcNow < metaRetryAt) return;
        metaLoading = true;
        _ = Task.Run(async () =>
        {
            try { await Universalis.LoadMeta(); }
            catch (Exception e) { status = Loc.T("Erro ao carregar servidores: ") + e.Message; metaRetryAt = DateTime.UtcNow.AddSeconds(15); }
            finally { metaLoading = false; }
        });
    }

    // ===================== layout =====================
    public void Draw()
    {
        EnsureMeta();
        int sel = (int)page, missing = CrystalsMissingKinds();
        var tabs = new (FontAwesomeIcon, string, string?, Vector4)[]
        {
            (FontAwesomeIcon.Route, T("List and route", "Lista e rota"), null, default),
            (FontAwesomeIcon.Gem, Loc.T("Cristais"), missing > 0 ? missing.ToString() : null, Theme.TextMute),
            (FontAwesomeIcon.Play, Loc.T("Execução"), null, default),
        };
        var mine = status != "" && planKind == (page == Page.Crystals ? RunKind.Crystals : RunKind.Items) && page != Page.Run;
        var sub = page switch
        {
            Page.Run => buyer.State == Step.Idle ? T("Follow the purchase here.", "Acompanhe a compra por aqui.") : StepText(buyer.State),
            _ when mine => status,
            Page.Crystals => T("Keep your crystals always stocked.", "Mantenha os seus cristais sempre abastecidos."),
            _ => T("The cheapest route through the worlds.", "A rota mais barata entre os servidores."),
        };
        if (Cover("buyPages", T("Buy", "Comprar"), sub, tabs, ref sel)) page = (Page)sel;
        var wide = DeskWide;
        switch (page)
        {
            case Page.Crystals: Desk("##crys", DrawCrystals, CrystalActs(), DrawWhere); break;
            case Page.Run: Page("##run", DrawRun); break;
            default: Desk("##items", () => DrawItems(wide), ItemActs(), DrawWhere, TripOptions); break;
        }
    }

    // ===================== lista e limites =====================
    bool HasRoute => plan != null && (plan.Stops.Count > 0 || plan.Vendor.Count > 0);
    bool RouteReady => HasRoute && planKind == RunKind.Items && buyer.State == Step.Idle;   // com rota pronta, o botão principal é o de iniciar
    string StartText => buyer.DryRun ? Loc.T("Iniciar simulação") : Loc.T("Iniciar compra");
    string CalcText => loading ? Loc.T("Calculando...") : HasRoute && planKind == RunKind.Items ? T("Calculate again", "Calcular de novo") : T("Calculate route", "Calcular rota");
    List<Act> ItemActs()
    {
        var acts = new List<Act>();
        if (RouteReady) acts.Add(new Act("startRoute", StartText, ButtonKind.Primary, () => StartRun()));
        var ready = !loading && !string.IsNullOrWhiteSpace(input) && HomeReady && Universalis.WorldDc.Count > 0 && buyer.State == Step.Idle;
        acts.Add(new Act("calc", CalcText, RouteReady ? ButtonKind.Secondary : ButtonKind.Primary, CalculateItems, !ready, buyer.State != Step.Idle ? Loc.T("Espere a execução atual terminar.") : null));
        return acts;
    }

    void TripOptions()
    {
        Title(T("When a trip is worth it", "Quando a viagem compensa"));
        IntField(T("Gil saved per extra world", "Gil economizado por servidor extra"), ref worldPenalty, 5_000, 50_000, Avail,
            Loc.T("Só visita um servidor extra se ele economizar pelo menos isso. Quanto maior, menos viagens."));
        if (crossDc)
            IntField(T("Gil saved per extra data center", "Gil economizado por Data Center extra"), ref dcPenalty, 50_000, 500_000, Avail);
        IntField(T("Extra gil accepted for larger stacks", "Gil a mais aceito por pilhas maiores"), ref maxOverspend, 1_000, 10_000, Avail,
            Loc.T("Quanto a mais você aceita pagar por comprar pilhas maiores que o necessário."));
        Gap(4);
        var dry = buyer.DryRun;
        using (ImRaii.Disabled(buyer.State != Step.Idle))
            if (Widgets.Toggle("dryOpt", Loc.T("Simulação (não compra nada)"), ref dry, Loc.T("Percorre a rota sem comprar. Desligada por padrão."))) buyer.DryRun = dry;
    }

    void DrawItems(bool wide)
    {
        // na janela larga, "onde comprar" fica no painel ao lado
        if (wide) Panel("##in", DrawList); else Panels("##in", 720, (1.5f, DrawList), (1, DrawWhere));
        DrawSources();
        DrawRoute();
    }

    // a lista colada, lida só quando o texto muda
    string parsedFrom = "\0"; List<Need> parsed = new(); bool editing;

    void DrawList()
    {
        if (parsedFrom != input) { parsedFrom = input; try { parsed = TeamcraftParser.Parse(input, Plugin.Data.GetExcelSheet<Item>()); } catch { parsed = new(); } }
        var empty = string.IsNullOrWhiteSpace(input);
        Title(T("What to buy", "O que comprar") + (parsed.Count > 0 ? $" ({parsed.Count})" : ""), T("Paste the Teamcraft list, one item per line: 10x Iron Ore", "Cole a lista do Teamcraft, um item por linha: 10x Iron Ore"));
        if (editing || empty)
        {
            ImGui.InputTextMultiline("##input", ref input, 16000, new Vector2(-1, 132 * S));
            if (empty) Widgets.Muted(T("Paste here, one item per line: 10x Iron Ore", "Cole aqui, um item por linha: 10x Iron Ore"));
            else if (Widgets.Button("doneEdit", null, T("Done", "Pronto"), ButtonKind.Primary)) editing = false;
            if (empty) editing = true;   // continua aberto enquanto você digita
            return;
        }
        var lines = input.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
        if (parsed.Count <= (HasRoute ? 24 : 60) && Avail > 420 * S) ItemGrid("need", parsed.Select(n => new Tile(IconOf(n.Id), n.Name, FmtGil(n.Qty), $"{n.Qty:N0}x")).ToList());
        else Art.Mosaic("need", parsed.Select(n => new Tile(IconOf(n.Id), n.Name, FmtGil(n.Qty), $"{n.Qty:N0}x")).ToList(), 56, Math.Max(8, 4 * (int)((Avail + 6 * S) / (62 * S))));
        if (parsed.Count < lines) Widgets.Muted(T($"{lines} lines read", $"{lines} linhas lidas"));
        Gap(2);
        if (Widgets.Button("edit", null, T("Edit list", "Editar lista"))) editing = true;
        ImGui.SameLine(0, 4 * S);
        if (Widgets.Button("wipe", null, Loc.T("Limpar"), ButtonKind.Ghost)) { input = ""; status = ""; }
        if (replaced == null) return;
        SameLineIf(Widgets.ButtonWidth(null, T("Previous list", "Lista anterior")), 4 * S);
        if (Widgets.Button("undoList", null, T("Previous list", "Lista anterior"), ButtonKind.Ghost, 0, T("Brings back what was here before.", "Traz de volta o que estava aqui antes."))) { input = replaced; replaced = null; status = ""; }
    }

    void DrawWhere()
    {
        Title(T("Where to buy", "Onde comprar"));
        if (Universalis.WorldDc.Count == 0) { Widgets.Muted(metaLoading ? Loc.T("Carregando servidores...") : Loc.T("Servidores indisponíveis. Tentando novamente...")); return; }
        var half = (Avail - 8 * S) / 2;
        DcCombo(half);
        Tip(Loc.T("Seu Data Center de origem."));
        ImGui.SameLine(0, 8 * S);
        using (ImRaii.Disabled(string.IsNullOrEmpty(homeDc)))
            WorldCombo(half);
        Tip(Loc.T("Seu mundo de origem. A viagem para ele é gratuita no cálculo; os depósitos de cristais são feitos aqui."));
        Gap(2);
        Widgets.Toggle("cross", T("Include other data centers", "Incluir outros Data Centers"), ref crossDc, Loc.T("Permite comprar em outros DCs quando compensar."));
        var vend = cfg.UseVendors;
        if (Widgets.Toggle("vendors", Loc.T("Comparar com vendedores NPC"), ref vend,
                Loc.T("Se um NPC vende o item por gil mais barato que o Market Board, compra no NPC (teleporte + vnavmesh)."))) cfg.UseVendors = vend;
    }

    void DcCombo(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##dc", string.IsNullOrEmpty(homeDc) ? "Data Center" : homeDc))
        {
            foreach (var region in Universalis.DcRegion.GroupBy(kv => kv.Value).OrderBy(g => g.Key))
            {
                Widgets.Muted(region.Key);
                foreach (var dc in region.Select(kv => kv.Key).OrderBy(x => x))
                    if (ImGui.Selectable("   " + dc + "##dc_" + dc, dc == homeDc))
                    {
                        if (dc != homeDc) homeWorld = "";
                        homeDc = dc;
                    }
            }
            ImGui.EndCombo();
        }
    }

    void WorldCombo(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##world", string.IsNullOrEmpty(homeWorld) ? Loc.T("Mundo") : homeWorld))
        {
            foreach (var wd in Universalis.WorldDc.Where(kv => kv.Value == homeDc).Select(kv => kv.Key).OrderBy(x => x))
                if (ImGui.Selectable(wd + "##w_" + wd, wd == homeWorld)) homeWorld = wd;
            ImGui.EndCombo();
        }
    }

    // ===================== sem rota: de onde tirar a lista =====================
    /// <summary>O que falta na lista aberta em Planejar: nome da lista e itens (definido pela MainWindow).</summary>
    public Func<(string Name, List<(uint Id, string Name, uint Icon, long Missing)> Items)>? PlannerMissing { get; set; }

    string? replaced;   // a lista que estava aqui antes de trocar pela do Planejar

    void DrawSources()
    {
        if (HasRoute || loading || buyer.State != Step.Idle) return;
        if (PlannerMissing?.Invoke() is { Items.Count: > 0 } from)
        {
            var text = string.Join("\n", from.Items.Select(i => $"{i.Missing}x {i.Name}"));
            if (text != input)
                Panel("##fromPlan", () =>
                {
                    Title(T($"Missing in Plan: {from.Name}", $"O que falta em Planejar: {from.Name}") + $" ({from.Items.Count})", T("Materials and crystals you still do not have for the list open in the Plan tab.", "Materiais e cristais que você ainda não tem para a lista aberta na aba Planejar."));
                    if (Widgets.Button("usePlan", null, T("Use these items", "Usar estes itens"), ButtonKind.Secondary, MathF.Min(260 * S, Avail),
                            T("Puts these items in the list above, in place of what is there.", "Coloca estes itens na lista de cima, no lugar do que está lá."), false, null, 46 * S))
                    {
                        replaced = string.IsNullOrWhiteSpace(input) ? null : input;
                        input = text; editing = false; status = "";
                    }
                    Gap(4);
                    ItemGrid("plan", from.Items.Select(i => new Tile(i.Icon, i.Name, T($"{i.Missing:N0} missing", $"faltam {i.Missing:N0}"))).ToList());
                });
        }
        var goals = cfg.CrystalTargets.Select(kv => (Id: kv.Key, Missing: kv.Value - crystals.Total(kv.Key))).Where(c => c.Missing > 0).OrderBy(c => c.Id).ToList();
        if (goals.Count > 0)
            Panel("##fromCrys", () =>
            {
                Title(T("Crystal goals", "Metas de cristais") + $" ({goals.Count})", T("What is missing to reach the goals of the Crystals page.", "O que falta para chegar nas metas da página Cristais."));
                if (ItemGrid("goals", goals.Select(c => new Tile(IconOf(c.Id), CrystalTracker.NameOf(c.Id), T($"{c.Missing:N0} missing", $"faltam {c.Missing:N0}"))).ToList()) >= 0) page = Page.Crystals;
                Gap(4);
                if (Widgets.Button("goCrys", null, T("Open crystals", "Abrir cristais"), ButtonKind.Secondary, MathF.Min(260 * S, Avail), null, false, null, 46 * S)) page = Page.Crystals;
            });
    }

    // ===================== Rota =====================
    (PlanResult Of, DateTime At, BuyTime Time)? routeTime;
    BuyTime RouteTime(PlanResult p)
    {
        if (routeTime is { } r && ReferenceEquals(r.Of, p) && DateTime.UtcNow - r.At < TimeSpan.FromSeconds(5)) return r.Time;
        var time = buyer.Forecast(p);
        routeTime = (p, DateTime.UtcNow, time);
        return time;
    }

    static string TimeParts(BuyTime t) => T("Traveling", "Viagens") + $": {About(t.Travel)}\n" + T("Buying", "Compras") + $": {About(t.Buy)}"
        + (t.Retainers > 0 ? $"\nRetainers: {About(t.Retainers)}" : "") + "\n" + TimeSource;

    void DrawRoute()
    {
        if (plan == null) return;
        var running = buyer.State != Step.Idle;
        var stops = running ? buyer.CurrentRoute.ToList() : plan.Stops;      // durante a execucao mostra a rota real (inclui re-checagem)
        var curWorld = running ? buyer.CurrentWorldName : "";
        if (!running) scrolledTo = "";

        var items = stops.SelectMany(s => s.Buys).Select(b => b.Item.Id).Concat(plan.Vendor.Select(v => v.Item.Id)).Distinct().Count();
        long saved = plan.Vendor.Where(v => v.MbCost != long.MaxValue).Sum(v => v.MbCost - v.Vendor.Price * v.Item.Qty);
        int trips = running ? 0 : plan.Deposits.Count + buyer.VendorTrips(plan.Vendor);
        Gap(4);
        var pos = ImGui.GetCursorPosY();
        Widgets.FontText(Plugin.Fonts.Huge, FmtGil(plan.Total), Theme.Text);
        Tip($"{plan.Total:N0} gil, " + Loc.T("com a taxa de 5%"));
        ImGui.SameLine(0, 10 * S);
        ImGui.SetCursorPosY(pos + Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y * 0.55f);
        var facts = new List<string> { "gil", T($"{items} item(s)", $"{items} item(ns)"), T($"{stops.Count} world(s)", $"{stops.Count} servidor(es)") };
        if (plan.Vendor.Count > 0) facts.Add(T($"{plan.Vendor.Count} at NPCs", $"{plan.Vendor.Count} em NPC") + (saved > 0 ? $" ({Loc.F("economia {0}", FmtGil(saved))})" : ""));
        if (trips > 0) facts.Add(Loc.F("{0} depósito(s)", trips));
        if (!running) facts.Insert(1, "~" + About(RouteTime(plan).Total));
        Wrap(string.Join("   ", facts), Theme.TextDim);
        if (!running) Tip(TimeParts(RouteTime(plan)));
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), pos + Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y));
        Gap(2);

        if (plan.Skipped.Count > 0)
            Panel("##skip", () =>
            {
                Title(Loc.T("Fora do plano"), Loc.T("Não couberam nos limites. No fim da rota o plugin re-checa no Universalis com dados novos."));
                Art.Mosaic("skipped", plan.Skipped.Select(s => new Tile(IconOf(s.Item.Id), s.Item.Name, FmtGil(s.Item.Qty), $"{s.Item.Qty:N0}x\n{s.Reason}", Theme.Warning)).ToList(), 48);
            });

        var cards = new List<RouteCards.Card>();
        if (plan.Vendor.Count > 0)
        {
            var all = plan.Vendor.All(v => buyer.VendorStatus.GetValueOrDefault(v.Item.Id) is ItemStatus.Done or ItemStatus.Skipped);
            cards.Add(new RouteCards.Card("npc", Loc.T("Vendedores NPC"), T("fixed price, bought first", "preço fixo, comprados primeiro"), FmtGil(plan.Vendor.Sum(v => (long)v.Vendor.Price * v.Item.Qty)),
                plan.Vendor.Select(v => new RouteCards.Entry(IconOf(v.Item.Id), v.Item.Name, v.Item.Qty, (long)v.Vendor.Price * v.Item.Qty, buyer.VendorStatus.GetValueOrDefault(v.Item.Id),
                    $"{v.Item.Qty:N0} un., {v.Vendor.Price * v.Item.Qty:N0} gil\n{v.Vendor.NpcName}\n{v.Vendor.Place}\n{Loc.T("No Market Board")}: {(v.MbCost == long.MaxValue ? Loc.T("sem estoque") : v.MbCost.ToString("N0"))}")).ToList(),
                cfg.RouteNames || running && buyer.State == Step.Vendor, running && buyer.State == Step.Vendor, all));
        }
        for (int si = 0; si < stops.Count; si++)
        {
            var stop = stops[si];
            bool isCur = running && stop.World == curWorld && buyer.State != Step.Vendor;
            var groups = stop.Buys.GroupBy(b => b.Item.Id).ToList();
            ItemStatus St(uint id) => buyer.StopStatus.GetValueOrDefault((stop.World, id));
            bool allDone = groups.Count > 0 && groups.All(g => St(g.Key) is ItemStatus.Done or ItemStatus.Skipped);
            var deposits = running ? new List<DepositPoint>() : plan.Deposits.Where(d => d.Stop == si).ToList();
            var now = isCur ? groups.FirstOrDefault(g => St(g.Key) == ItemStatus.Buying) : null;
            Action? body = now == null && deposits.Count == 0 ? null : () =>
            {
                Gap(2);
                foreach (var d in deposits)
                    Notice(Loc.F("{0} chega ao limite: /li binn, deposita e volta", groups.FirstOrDefault(g => g.Key == d.ItemId)?.First().Item.Name ?? ""), Theme.Info, FontAwesomeIcon.Archive);
                if (now != null) { Widgets.Dim(Widgets.Ellipsize(now.First().Item.Name, Avail)); DrawOffers(stop, now.Key, now.OrderBy(b => b.Offer.Price).ToList()); }
            };
            cards.Add(new RouteCards.Card(stop.World, stop.World, stop.Dc, FmtGil(stop.Buys.Sum(b => b.Offer.Total)),
                groups.Select(g => new RouteCards.Entry(IconOf(g.Key), g.First().Item.Name, g.Sum(b => (long)b.Offer.Qty), g.Sum(b => b.Offer.Total), St(g.Key), OfferTip(g.ToList()))).ToList(),
                cfg.RouteNames || isCur, isCur, allDone, stop.Dc != homeDc, body));
        }
        // o placar da viagem inteira e a escolha entre só ícones ou com os nomes
        var entries = cards.SelectMany(c => c.Items).ToList();
        if (entries.Any(e => e.Status != ItemStatus.Pending)) RouteCards.Summary(entries);
        var names = cfg.RouteNames;
        if (Widgets.Toggle("routeNames", T("Show item names", "Mostrar os nomes dos itens"), ref names)) cfg.RouteNames = names;
        Gap(4);
        RouteCards.Draw("##stops", cards, c =>
        {
            if (!c.Current || scrolledTo == c.Id) return false;
            scrolledTo = c.Id;
            return true;
        });
    }

    static string OfferTip(List<Buy> buys) => T($"{buys.Sum(b => b.Offer.Qty):N0} units, {buys.Sum(b => b.Offer.Total):N0} gil", $"{buys.Sum(b => b.Offer.Qty):N0} unidades, {buys.Sum(b => b.Offer.Total):N0} gil") + "\n"
        + string.Join("\n", buys.OrderBy(b => b.Offer.Price).GroupBy(b => (b.Offer.Qty, b.Offer.Price)).Take(20).Select(g => (g.Count() > 1 ? $"{g.Count()}x  " : "") + $"{g.Key.Qty} un. x {g.Key.Price:N0}"));

    static uint IconOf(uint id) => Plugin.Data.GetExcelSheet<Item>().TryGetRow(id, out var it) ? it.Icon : 0u;

    // ofertas do item sendo comprado ("99x175 + 20x180"): verde = ja comprada, dourado = agora, claro = pendente
    void DrawOffers(RouteStop stop, uint item, List<Buy> buys)
    {
        int n = buys.Count;
        var state = new int[n];
        var done = buyer.BoughtOffers.TryGetValue((stop.World, item), out var d) ? new List<(int Qty, long Price)>(d) : new();
        for (int k = 0; k < n; k++)
        {
            int di = done.FindIndex(x => x.Qty == buys[k].Offer.Qty && x.Price == buys[k].Offer.Price);
            if (di >= 0) { done.RemoveAt(di); state[k] = 1; }
        }
        for (int k = 0; k < n && done.Count > 0; k++)
            if (state[k] == 0) { state[k] = 1; done.RemoveAt(0); }
        var cur = buyer.CurrentBuy;
        if (cur.HasValue && cur.Value.World == stop.World && cur.Value.Item == item)
        {
            int ci = Enumerable.Range(0, n).FirstOrDefault(k => state[k] == 0 && buys[k].Offer.Qty == cur.Value.Qty && buys[k].Offer.Price == cur.Value.Price, -1);
            if (ci < 0) ci = Enumerable.Range(0, n).FirstOrDefault(k => state[k] == 0, -1);
            if (ci >= 0) state[ci] = 2;
        }
        float cellW = ImGui.GetContentRegionAvail().X, used = 0;
        for (int k = 0; k < n; k++)
        {
            var text = $"{buys[k].Offer.Qty}x{buys[k].Offer.Price:N0}" + (k < n - 1 ? " + " : "");
            float w = ImGui.CalcTextSize(text).X;
            var col = state[k] == 1 ? Theme.Success : state[k] == 2 ? Theme.Accent : Theme.Text;
            if (k > 0) { if (used + w <= cellW) ImGui.SameLine(0, 0); else used = 0; }
            ImGui.TextColored(col, text);
            used += w;
        }
    }

    // ===================== Cristais =====================
    int CrystalsMissingKinds()
    {
        int n = 0;
        foreach (var (id, target) in cfg.CrystalTargets) if (target > crystals.Total(id)) n++;
        return n;
    }

    string CrysText => loading ? Loc.T("Calculando...") : T("Calculate crystal route", "Calcular rota de cristais");
    bool CrysRoute => HasRoute && planKind == RunKind.Crystals && buyer.State == Step.Idle;
    List<Act> CrystalActs()
    {
        var acts = new List<Act>();
        if (CrysRoute) acts.Add(new Act("startCrys", StartText, ButtonKind.Primary, () => StartRun()));
        bool ready = !loading && buyer.State == Step.Idle && CrystalsMissingKinds() > 0 && HomeReady && Universalis.WorldDc.Count > 0;
        acts.Add(new Act("calcCrys", CrysText, CrysRoute ? ButtonKind.Secondary : ButtonKind.Primary, CalculateCrystals, !ready,
            string.IsNullOrEmpty(homeWorld) ? Loc.T("Escolha o mundo de origem na página Lista.") : null));
        if (!CrysRoute) acts.Add(new Act("importCrys", Loc.T("Importar da lista"), ButtonKind.Secondary, ImportCrystalsFromList, false,
            Loc.T("Copia as linhas de cristais da lista colada na página Lista para as metas.")));
        return acts;
    }

    void DrawCrystals()
    {
        Panel("##crysGrid", DrawCrystalGrid);
        Panel("##crysRet", DrawRetainers);
    }

    // os 18 cristais como no jogo: uma coluna por elemento, uma linha por tamanho; a meta fica embaixo de cada um
    void DrawCrystalGrid()
    {
        long need = 0, missing = 0;
        foreach (var (id, target) in cfg.CrystalTargets) { need += target; missing += Math.Max(0, target - crystals.Total(id)); }
        Title(T("Goal of each crystal", "Meta de cada cristal"), Loc.T("1. Abra cada retainer uma vez no sino: o plugin lê os cristais dele.") + "\n" + Loc.T("2. Defina as metas e calcule a rota. Os pontos de depósito aparecem na Rota.") + "\n"
            + Loc.T("3. Antes de uma pilha passar do limite, o plugin usa /li binn (pousada + sino do mundo de origem), deposita nos retainers com espaço e volta para a rota."));
        if (need > 0)
        {
            Widgets.Progress((float)(need - missing) / need, missing == 0 ? Theme.Success : Theme.Accent, -1, 8);
            ImGui.AlignTextToFramePadding();
            Widgets.Dim(missing == 0 ? T("You have everything.", "Você tem tudo.") : T($"{missing:N0} still to buy", $"faltam {missing:N0}"));
            var zero = Loc.T("Zerar metas");
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Avail - Widgets.ButtonWidth(null, zero)));
            if (Widgets.Button("zeroCrys", null, zero, ButtonKind.Ghost, 0, T("Hold Ctrl and click to clear all goals.", "Segure Ctrl e clique para zerar todas as metas.")) && ImGui.GetIO().KeyCtrl) cfg.CrystalTargets.Clear();
        }
        Gap(4);
        var gap = 10 * S;
        var avail = Avail;
        int cols = avail >= 560 * S ? 6 : 3;
        var cw = (avail - gap * (cols - 1)) / cols;
        var icon = MathF.Min(64 * S, cw - 8 * S);
        var line = ImGui.GetTextLineHeight();
        var frame = ImGui.GetFrameHeight();
        var h = icon + 6 * S + line + 4 * S + frame;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (int k = 0; k < 18; k++)
        {
            // 6 colunas: tamanho por linha; 3 colunas: elemento por linha
            int tier = cols == 6 ? k / 6 : k % 3, el = cols == 6 ? k % 6 : k / 3;
            var id = CrystalTracker.IdOf(tier, el);
            var target = cfg.CrystalTargets.GetValueOrDefault(id);
            var inv = crystals.InInventory(id); var ret = crystals.InRetainers(id); var tot = inv + ret;
            var miss = Math.Max(0, target - tot);
            var p = start + new Vector2(k % cols * (cw + gap), k / cols * (h + 14 * S));
            var at = p + new Vector2((cw - icon) / 2, 0);
            ImGui.SetCursorScreenPos(at);
            ImGui.InvisibleButton($"##cr{id}", new Vector2(icon));
            var name = CrystalTracker.NameOf(id);
            Art.DrawTile(dl, at, icon, new Tile(IconOf(id), name, FmtGil(tot), "", null, target > 0 ? (float)tot / target : null, target > 0 && miss == 0, target == 0), ImGui.IsItemHovered());
            if (ImGui.IsItemHovered())
                Art.ItemTip(IconOf(id), name, Loc.F("Inventário: {0}\nRetainers: {1}", inv.ToString("N0"), ret.ToString("N0")) + (inv >= cfg.CrystalCap ? "\n" + T("The inventory stack is full.", "A pilha do inventário está cheia.") : ""));
            var text = target == 0 ? T("no goal", "sem meta") : miss == 0 ? "ok" : T($"{FmtGil(miss)} missing", $"faltam {FmtGil(miss)}");
            text = Widgets.Ellipsize(text, cw);
            dl.AddText(p + new Vector2((cw - ImGui.CalcTextSize(text).X) / 2, icon + 6 * S), (target == 0 ? Theme.TextMute : miss == 0 ? Theme.Success : Theme.Warning).U32(), text);
            var fw = MathF.Min(cw, 96 * S);
            ImGui.SetCursorScreenPos(p + new Vector2((cw - fw) / 2, icon + 10 * S + line));
            ImGui.SetNextItemWidth(fw);
            if (ImGui.InputInt($"##tg{id}", ref target, 0, 0))
            {
                target = Math.Clamp(target, 0, 999_999);
                if (target == 0) cfg.CrystalTargets.Remove(id); else cfg.CrystalTargets[id] = target;
            }
            Tip(Loc.T("Meta"));
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, (h + 14 * S) * (18 / cols) - 14 * S));
    }

    void DrawRetainers()
    {
        var rets = crystals.Retainers;
        Title(Loc.T("Retainers"), Loc.T("Cristais lidos da última vez que cada um foi aberto."));
        if (rets.Count == 0) { Wrap(Loc.T("Nenhum lido ainda: abra cada um no sino."), Theme.TextMute); return; }
        ulong? forget = null;
        var top = Math.Max(1, rets.Values.Max(r => r.Counts.Values.Sum()));
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var total = r.Counts.Values.Sum();
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? Loc.T("agora") : age.TotalHours < 1 ? Loc.F("há {0} min", (int)age.TotalMinutes) : age.TotalDays < 1 ? Loc.F("há {0} h", (int)age.TotalHours) : Loc.F("há {0} d", (int)age.TotalDays);
            if (RetainerRow(rid.ToString(), r.Name, $"{total:N0}, {ageText}", (float)total / top, Loc.T("Esquecer este retainer (volta quando você abrir de novo)"))) forget = rid;
        }
        if (forget is { } f) crystals.Forget(f);
    }

    void ImportCrystalsFromList()
    {
        var parsed = TeamcraftParser.Parse(input, Plugin.Data.GetExcelSheet<Item>());
        int n = 0;
        foreach (var g in parsed.Where(p => CrystalTracker.IsCrystal(p.Id)).GroupBy(p => p.Id))
        { cfg.CrystalTargets[g.Key] = g.Sum(x => x.Qty); n++; }
        planKind = RunKind.Crystals;
        status = n == 0 ? Loc.T("Nenhum cristal na lista.") : Loc.F("{0} cristal(is) importado(s) da lista.", n);
    }

    // ===================== Execucao =====================
    void DrawRun()
    {
        var running = buyer.State != Step.Idle;
        var progs = buyer.Progress.Values.ToList();
        int needU = progs.Sum(p => p.Need), boughtU = progs.Sum(p => Math.Min(p.Bought, p.Need));
        long spent = progs.Sum(p => p.Spent);
        var frac = needU == 0 ? 0 : (float)boughtU / needU;
        Panels("##now", 560,
            (0.8f, () => BigGauge(frac, running ? Theme.Accent : frac >= 1 ? Theme.Success : Theme.TextMute, $"{frac * 100:0}%", needU == 0 ? "" : $"{boughtU:N0}/{needU:N0}")),
            (1.6f, () =>
            {
                var (txt, col) = !running ? (plan == null ? Loc.T("Parado") : Loc.T("Pronto para começar."), Theme.Text)
                    : buyer.Paused ? (Loc.T("Pausado"), Theme.Warning)
                    : buyer.PauseRequested ? (Loc.T("Pausando no próximo ponto seguro..."), Theme.Warning)
                    : (StepText(buyer.State), Theme.Text);
                Widgets.FontText(Plugin.Fonts.Title, txt, col);
                if (buyer.CurrentLabel != "") Wrap(buyer.CurrentLabel, Theme.TextDim);
                else if (running || plan == null) Widgets.Muted(running ? Loc.T("Preparando...") : Loc.T("Calcule uma rota para começar."));
                if (buyer.Summary != "") Wrap(buyer.Summary, Theme.Text);
                if (buyer.BlockedWorlds.Count > 0) Notice(Loc.F("Mundos ignorados nesta execução: {0}", string.Join(", ", buyer.BlockedWorlds)), Theme.Warning);
                Gap(4);
                if (progs.Count > 0)
                    Facts((63, FmtGil(spent), plan != null ? Loc.F("de ~{0}", FmtGil(plan.Cost + plan.VendorCost)) : Loc.T("Gil gasto")),
                        (112, Dur(buyer.Elapsed), running ? Loc.F("restam ~{0}", About(buyer.Remaining())) : Loc.T("Tempo")),
                        (32, buyer.Deposits.ToString(), buyer.PlannedDeposits > 0 ? Loc.F("de ~{0} previstos", buyer.PlannedDeposits) : Loc.T("Depósitos")));
                if (running) { Widgets.Muted(T("Ends ", "Termina ") + EndsAt(buyer.Remaining())); Tip(TimeSource); return; }
                if (Widgets.Button("start", null, StartText, ButtonKind.Primary, MathF.Min(320 * S, Avail), HasRoute ? null : Loc.T("Calcule uma rota primeiro."), !HasRoute, null, 52 * S)) StartRun();
                var dry = buyer.DryRun;
                if (Widgets.Toggle("dry", Loc.T("Simulação (não compra nada)"), ref dry, Loc.T("Percorre a rota sem comprar. Desligada por padrão."))) buyer.DryRun = dry;
            }));
        if (progs.Count == 0) return;
        Panel("##bag", () =>
        {
            Title(T("In the bag", "Na sacola"));
            Art.Mosaic("prog", buyer.Progress.OrderBy(kv => kv.Value.Bought >= kv.Value.Need).ThenBy(kv => kv.Value.Name).Select(kv =>
            {
                var p = kv.Value;
                return new Tile(IconOf(kv.Key), p.Name, FmtGil(p.Bought), $"{p.Bought:N0}/{p.Need:N0}, {p.Spent:N0} gil\n" + (p.Vendor ? Loc.T("vendedor") : Loc.T("Market Board")) + (p.Skipped ? "\n" + Loc.T("Pulado") : ""),
                    p.Skipped && p.Bought < p.Need ? Theme.Danger : null, p.Need == 0 ? 0 : (float)p.Bought / p.Need, p.Bought >= p.Need, Badge: p.Skipped ? FontAwesomeIcon.Forward : FontAwesomeIcon.None);
            }).ToList(), 60);
        });
        if (running) DrawRoute();
    }

    static string StepText(Step s) => s switch
    {
        Step.Travel => Loc.T("Viajando para o mundo"),
        Step.Search => Loc.T("Indo até o Market Board"),
        Step.Buying => Loc.T("Pesquisando e comprando"),
        Step.Confirm => Loc.T("Confirmando a compra"),
        Step.Replan => Loc.T("Re-checando o que faltou"),
        Step.Vendor => Loc.T("Comprando de vendedores NPC"),
        Step.Deposit => Loc.T("Depositando nos retainers"),
        _ => Loc.T("Executando")
    };

    public void StartRun()
    {
        if (plan == null) return;
        buyer.HomeDc = homeDc; buyer.HomeWorld = homeWorld;
        buyer.Cross = crossDc; buyer.WorldPenalty = worldPenalty; buyer.DcPenalty = dcPenalty;
        buyer.Scope = crossDc && Universalis.DcRegion.TryGetValue(homeDc, out var rg) ? rg : homeDc;
        buyer.MaxOverspend = maxOverspend;
        buyer.CrystalCap = cfg.CrystalCap;
        buyer.NeverWorlds = AutoBuyer.ParseWorlds(cfg.AvoidWorlds);
        buyer.Start(plan, needs, planKind);
        page = Page.Run;
    }

    // ===================== Configuracoes =====================
    static void DelayRow(string label, string tip, DelayRange r, string id)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label); Tip(tip);
        var fieldsW = 120 * S * 2 + ImGui.CalcTextSize("até ms").X + 40 * S;
        if (Avail >= 190 * S + fieldsW) ImGui.SameLine(190 * S);   // estreito: campos na linha de baixo
        int min = r.MinMs;
        ImGui.SetNextItemWidth(120 * S);
        if (ImGui.InputInt("##min" + id, ref min, 100, 500)) { r.MinMs = Math.Max(0, min); if (r.MaxMs < r.MinMs) r.MaxMs = r.MinMs; }
        ImGui.SameLine(); Widgets.Muted(Loc.T("até")); ImGui.SameLine();
        int max = r.MaxMs;
        ImGui.SetNextItemWidth(120 * S);
        if (ImGui.InputInt("##max" + id, ref max, 100, 500)) r.MaxMs = Math.Max(r.MinMs, max);
        ImGui.SameLine(); Widgets.Muted("ms");
    }

    /// <summary>Opções desta aba, mostradas na página de Configurações do plugin.</summary>
    public void DrawSettings()
    {
        Section("##limits", () =>
        {
            Heading(Loc.T("Limites de preço"));
            var tol = (buyer.Tolerance - 1f) * 100f;
            if (Labeled(Loc.T("Tolerância de preço por unidade (%)"), 240 * S, id => ImGui.SliderFloat(id, ref tol, 0, 50, "%.0f%%"),
                    Loc.T("O plugin ignora ofertas acima do preço planejado mais esta tolerância."))) buyer.Tolerance = 1f + tol / 100f;
            var max = buyer.MaxGilPerItem;
            if (IntField(Loc.T("Teto de gil por unidade"), ref max, 10_000, 100_000, 240 * S, Loc.T("Nunca compra uma unidade acima deste valor."))) buyer.MaxGilPerItem = max;
        });

        Section("##avoid", () =>
        {
            Heading(Loc.T("Mundos proibidos"), Loc.T("O plugin nunca compra nem viaja para estes mundos. Separe por vírgula. Vale no próximo cálculo de rota."));
            var txt = cfg.AvoidWorlds;
            ImGui.SetNextItemWidth(Math.Min(Avail, 360 * S));
            if (ImGui.InputTextWithHint("##avoidWorlds", "Balmung, Gilgamesh", ref txt, 400)) cfg.AvoidWorlds = txt;
            if (Universalis.WorldDc.Count > 0)
            {
                var unknown = AutoBuyer.ParseWorlds(txt).Where(x => !Universalis.WorldDc.Keys.Any(k => k.Equals(x, StringComparison.OrdinalIgnoreCase))).ToList();
                if (unknown.Count > 0) ImGui.TextColored(Theme.Warning, Loc.F("Mundo não reconhecido: {0}", string.Join(", ", unknown)));
            }
        });

        Section("##recheck", () =>
        {
            Heading(Loc.T("Itens pulados"), Loc.T("No fim da compra, todos os itens que faltaram (inclusive os pulados) são re-checados de uma vez no Universalis, com dados novos, pelo mais barato entre os mundos."));
            var rp = buyer.MaxReplans;
            if (Labeled(Loc.T("Re-checagens no fim da rota"), 240 * S, id => ImGui.SliderInt(id, ref rp, 0, 6))) buyer.MaxReplans = rp;
        });

        Section("##crys", () =>
        {
            Heading(Loc.T("Cristais"));
            var margin = buyer.CrystalMargin;
            if (IntField(Loc.T("Folga antes do limite de 9.999"), ref margin, 100, 1000, 240 * S,
                    Loc.T("Deposita quando faltar menos que isso para o limite. 0 = usa o limite inteiro."))) buyer.CrystalMargin = Math.Min(margin, 9000);
        });

        Section("##delays", () =>
        {
            Heading(Loc.T("Atrasos entre ações"), Loc.T("Cada ação espera um tempo sorteado entre o mínimo e o máximo."));
            var use = buyer.UseDelays;
            if (Widgets.Toggle("useDelays", Loc.T("Usar atrasos aleatórios"), ref use)) buyer.UseDelays = use;
            ImGui.Dummy(new Vector2(0, 2 * S));
            using (ImRaii.Disabled(!buyer.UseDelays))
            {
                DelayRow(Loc.T("Entre mundos"), Loc.T("Espera ao terminar uma parada, antes de viajar para o próximo mundo."), buyer.WorldDelay, "world");
                DelayRow(Loc.T("Pesquisar item"), Loc.T("Espera antes de digitar a busca e antes de escolher o item na lista."), buyer.SearchDelay, "search");
                DelayRow(Loc.T("Comprar item"), "Espera antes de clicar na oferta e antes de confirmar o “Sim”.", buyer.BuyDelay, "buy");
            }
        });

        Section("##about", () =>
        {
            Heading(Loc.T("Comandos e créditos"));
            foreach (var (cmd, what) in new[] { ("/tcbuy", Loc.T("abre ou fecha esta janela")), ("/tcbuy pause", Loc.T("pausa ou continua")),
                                                ("/tcbuy stop", Loc.T("para a execução")), ("/tcbuy dry", Loc.T("liga/desliga a simulação")) })
            {
                ImGui.TextUnformatted(cmd);
                if (Avail >= 140 * S + ImGui.CalcTextSize(what).X) { ImGui.SameLine(140 * S); Widgets.Muted(what); }
                else { ImGui.Indent(12 * S); Widgets.Muted(what); ImGui.Unindent(12 * S); }   // estreito: descrição embaixo
            }
            ImGui.Dummy(new Vector2(0, 4 * S));
            Wrap(Loc.T("Preços: Universalis. Viagem: Lifestream. Caminhada até vendedores: vnavmesh."), Theme.TextMute);
            var log = buyer.LogCallbacks;
            if (Widgets.Toggle("log", Loc.T("Diagnóstico: gravar callbacks em tcbuy-callbacks.txt (Área de Trabalho)"), ref log)) buyer.LogCallbacks = log;
        });
    }

    // ===================== calculo =====================
    /// <summary>Rota mais barata para 'list' com o servidor e os limites desta aba. Também usada pela aba Fazer tudo.</summary>
    /// <summary>Preços de vários itens para comparar combinações, com os servidores e limites desta aba.</summary>
    public async Task<Flow.PriceBook> PricesAsync(List<Need> list)
    {
        await Universalis.LoadMeta();
        if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) throw new InvalidOperationException(Loc.F("DC '{0}' não encontrado.", homeDc));
        var offers = AutoBuyer.WithoutWorlds(await Universalis.Fetch(crossDc ? region : homeDc, list), AutoBuyer.ParseWorlds(cfg.AvoidWorlds));
        return new Flow.PriceBook(offers, NpcPrice(Game.Territory));
    }

    /// <summary>Quanto as viagens da rota "custam", pelos valores definidos nesta aba.</summary>
    public long TripCost(PlanResult p) =>
        (long)worldPenalty * p.Stops.Count(s => s.World != homeWorld) + (long)dcPenalty * p.Stops.Select(s => s.Dc).Where(d => d != homeDc).Distinct().Count();

    /// <summary>Preço por unidade num vendedor NPC, se a opção estiver ligada.</summary>
    public Func<uint, long?> NpcPrice(uint territory) => id => !cfg.UseVendors || CrystalTracker.IsCrystal(id) ? null : Vendors.Find(id, territory)?.Price;

    public bool CrossDc => crossDc;

    public async Task<PlanResult> PlanAsync(List<Need> list, Action<string> progress, bool anyOverspend = false)
    {
        await Universalis.LoadMeta();
        if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) throw new InvalidOperationException(Loc.F("DC '{0}' não encontrado.", homeDc));
        var scope = crossDc ? region : homeDc;
        var offers = AutoBuyer.WithoutWorlds(await Universalis.Fetch(scope, list), AutoBuyer.ParseWorlds(cfg.AvoidWorlds));
        Func<uint, VendorOffer?>? vendorFor = null;
        if (cfg.UseVendors)
        {
            progress(Loc.T("Procurando vendedores NPC..."));
            var terr = Game.Territory;
            vendorFor = id => CrystalTracker.IsCrystal(id) ? null : Vendors.Find(id, terr);
        }
        var p = Planner.Build(list, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => anyOverspend ? long.MaxValue : maxOverspend, vendorFor);
        return p with { Deposits = Planner.PlanDeposits(p.Stops, crystals.InInventory, cfg.CrystalCap - buyer.CrystalMargin) };
    }

    /// <summary>Quanto custa comprar o item já pronto no seu data center (ou região), com a taxa. Null = não há essa quantidade.</summary>
    public async Task<(long Cost, string Worlds)?> ReadyMadeAsync(uint id, int qty, bool hq)
    {
        await Universalis.LoadMeta();
        if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) return null;
        var avoid = AutoBuyer.ParseWorlds(cfg.AvoidWorlds);
        var offers = (await Universalis.Offers(crossDc ? region : homeDc, id, hq)).Where(l => !avoid.Contains(l.World)).ToList();
        if (Planner.Cheapest(offers, qty) is not { } best) return null;
        return (MarketTax.WithBuyerTax(best.cost), string.Join(", ", best.idx.Select(i => offers[i].World).Distinct()));
    }

    public string HomeWorld => homeWorld;
    public bool HomeReady => homeDc != "" && homeWorld != "";
    public string HomeLabel => HomeReady ? $"{homeWorld} ({homeDc})" : "";

    /// <summary>Mostra nesta aba uma rota calculada pela aba Fazer tudo.</summary>
    public void Adopt(PlanResult p, List<Need> list)
    {
        if (buyer.State == Step.Idle) SetPlan(p, list, RunKind.Items);
    }

    void CalculateItems() => _ = Task.Run(async () =>
    {
        loading = true; planKind = RunKind.Items;
        try
        {
            status = Loc.T("Consultando Universalis...");
            var parsed = TeamcraftParser.Parse(input, Plugin.Data.GetExcelSheet<Item>());
            var p = await PlanAsync(parsed, s => status = s);
            SetPlan(p, parsed, RunKind.Items);
            status = Loc.F("{0} itens lidos: {1} servidores, {2} no vendedor, {3} fora do plano.", parsed.Count, p.Stops.Count, p.Vendor.Count, p.Skipped.Count);
            page = Page.Items;
        }
        catch (Exception e) { status = Loc.T("Erro: ") + e.Message; }
        finally { loading = false; }
    });

    void CalculateCrystals() => _ = Task.Run(async () =>
    {
        loading = true; planKind = RunKind.Crystals;
        try
        {
            status = Loc.T("Consultando Universalis...");
            var names = Plugin.Data.GetExcelSheet<Item>();
            var list = cfg.CrystalTargets
                .Select(kv => (Id: kv.Key, Missing: kv.Value - crystals.Total(kv.Key)))
                .Where(x => x.Missing > 0)
                .Select(x => new Need(x.Id, names.TryGetRow(x.Id, out var it) ? it.Name.ExtractText() : CrystalTracker.NameOf(x.Id), x.Missing))
                .ToList();
            if (list.Count == 0) { status = Loc.T("Nada faltando: inventário + retainers já cobrem as metas."); return; }
            await Universalis.LoadMeta();
            if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) { status = Loc.F("DC '{0}' não encontrado.", homeDc); return; }
            var scope = crossDc ? region : homeDc;
            var offers = AutoBuyer.WithoutWorlds(await Universalis.Fetch(scope, list), AutoBuyer.ParseWorlds(cfg.AvoidWorlds));
            var p = Planner.Build(list, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => maxOverspend);
            p = p with { Deposits = Planner.PlanDeposits(p.Stops, crystals.InInventory, cfg.CrystalCap - buyer.CrystalMargin) };
            SetPlan(p, list, RunKind.Crystals);
            status = Loc.F("{0} cristal(is): {1} servidores, {2} depósito(s) previsto(s).", list.Count, p.Stops.Count, p.Deposits.Count);
            page = Page.Items;
        }
        catch (Exception e) { status = Loc.T("Erro: ") + e.Message; }
        finally { loading = false; }
    });

    void SetPlan(PlanResult p, List<Need> n, RunKind kind)
    {
        needs = n; plan = p; planKind = kind;
        buyer.Progress.Clear(); buyer.StopStatus.Clear(); buyer.BoughtOffers.Clear(); buyer.VendorStatus.Clear();
        foreach (var s in p.Stops) foreach (var b in s.Buys) buyer.StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending;
    }
}
