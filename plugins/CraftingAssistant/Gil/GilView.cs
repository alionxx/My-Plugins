using System.Numerics;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Planning;
using CraftingAssistant.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using static CraftingAssistant.UI.Kit;
using EntryKind = CraftingAssistant.Crafting.EntryKind;
using GameData = CraftingAssistant.Crafting.Data.GameData;
using SearchEntry = CraftingAssistant.Crafting.Data.SearchEntry;

namespace CraftingAssistant.Gil;

/// <summary>Aba Gil Making: escolher um item e ver se vale a pena craftar para vender.</summary>
public sealed class GilView
{
    const string ListName = "Gil Making";

    enum Mode { Analyze, Hunt, History }

    readonly GilService service; readonly GilHistory history; readonly GilConfig gil; readonly Action save; readonly PlannerModule planner; readonly BuyerView buyer; readonly GameData data; readonly CrafterConfig cfg;

    Mode mode;
    string search = "";
    SearchEntry? item;
    int makeQty = 1; GilReport? makeFor;
    bool hq, useStock;

    /// <summary>Troca a aba da janela (definido pela MainWindow).</summary>
    public Action<Tab> OpenTab { get; set; } = _ => { };

    static float S => Theme.Scale;

    public GilView(GilService service, GilHistory history, PlannerModule planner, BuyerView buyer, GameData data, CrafterConfig cfg, GilConfig gil, Action save)
    {
        this.history = history; this.gil = gil; this.save = save;
        this.service = service; this.planner = planner; this.buyer = buyer; this.data = data; this.cfg = cfg;
    }

    // ---------- textos ----------
    static string Short(long g)
    {
        var a = Math.Abs(g);
        return a >= 1_000_000 ? $"{g / 1_000_000.0:0.##}M" : a >= 10_000 ? $"{g / 1000.0:0.#}k" : g.ToString("N0");
    }
    static string Signed(long g) => (g > 0 ? "+" : "") + Short(g);
    static Vector4 GilColor(long g) => g > 0 ? Theme.Success : g < 0 ? Theme.Danger : Theme.TextDim;

    static string Days(double d) =>
        d <= 0 ? "—"
        : d < 1 / 24.0 ? T("< 1 hour", "< 1 hora")
        : d < 1 ? T($"{Math.Ceiling(d * 24):0} h", $"{Math.Ceiling(d * 24):0} h")
        : d > 365 ? T("over 1 year", "mais de 1 ano")
        : Math.Round(d, 1) == 1 ? T("1 day", "1 dia")
        : d < 10 ? T($"{d:0.#} days", $"{d:0.#} dias") : T($"{d:0} days", $"{d:0} dias");

    static (string Text, Vector4 Color, FontAwesomeIcon Icon) VerdictText(Verdict v) => v switch
    {
        Verdict.Good => (T("Good to make gil", "Bom para fazer gil"), Theme.Success, FontAwesomeIcon.ThumbsUp),
        Verdict.Caution => (T("Worth it, with care", "Vale, com cautela"), Theme.Warning, FontAwesomeIcon.BalanceScale),
        Verdict.Risky => (T("Risky", "Arriscado"), Theme.Warning, FontAwesomeIcon.ExclamationTriangle),
        Verdict.Bad => (T("Not worth it", "Não compensa"), Theme.Danger, FontAwesomeIcon.ThumbsDown),
        _ => (T("Not enough data", "Sem dados suficientes"), Theme.TextDim, FontAwesomeIcon.Question),
    };

    static (string Text, Vector4 Color) SafetyText(SafetyLevel l) => l switch
    {
        SafetyLevel.High => (T("high", "alta"), Theme.Success),
        SafetyLevel.Medium => (T("medium", "média"), Theme.Info),
        SafetyLevel.Low => (T("low", "baixa"), Theme.Warning),
        _ => (T("very low", "muito baixa"), Theme.Danger),
    };

    // ===================== layout =====================
    public void Draw()
    {
        service.Apply();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var avail = ImGui.GetContentRegionAvail();
        var pad = (avail.X < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
        ImGui.SetCursorPos(pad);
        if (ImGui.BeginChild("##gil", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
        {
            PageHeader("Gil Making", T("Find out if an item is worth crafting to sell: profit, safety and how long the gil takes to come back.",
                "Descubra se vale a pena craftar um item para vender: lucro, segurança e quanto tempo o gil demora para voltar."));
            DrawModes();
            if (mode == Mode.Analyze) Card("##pick", DrawPicker);
            else if (mode == Mode.Hunt) Card("##hunt", DrawHunter);
            else DrawHistory();
            if (mode == Mode.Analyze && service.Current is { } rep)
            {
                var r = rep.Result;
                Card("##verdict", () => DrawVerdict(rep), VerdictText(r.Verdict).Color);
                DrawKpis(r);
                                Card("##profit", () => DrawProfit(rep));
                Card("##sales", () => DrawSales(r));
                Card("##costs", () => DrawCosts(rep));
                if (rep.Curve.Count > 1) Card("##qty", () => DrawQuantities(rep));
            }
            if (mode != Mode.History && service.Reports.Count > (mode == Mode.Hunt ? 0 : 1)) Card("##rank", DrawRanking);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    void ItemCell(uint id, Vector4? color = null)
    {
        Widgets.GameIcon(data.Icon(id), 20 * S, 4);
        ImGui.SameLine(0, 8 * S);
        ImGui.AlignTextToFramePadding();
        Wrap(data.Name(id), color ?? Theme.Text);
    }

    void DrawModes()
    {
        int sel = (int)mode;
        var open = history.Mine.Count(r => !r.Finished);
        if (Widgets.Segmented("gilMode", new (FontAwesomeIcon, string, string?, Vector4)[]
            {
                (FontAwesomeIcon.ChartLine, T("Analyze", "Analisar"), null, default),
                (FontAwesomeIcon.Binoculars, T("Hunt", "Caçador"), null, default),
                (FontAwesomeIcon.History, T("History", "Histórico"), open > 0 ? open.ToString() : null, Theme.Info),
            }, ref sel)) mode = (Mode)sel;
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    // ===================== caçador =====================
    void DrawHunter()
    {
        CardTitle(T("Opportunity hunter", "Caçador de oportunidades"), T("Checks the recipes you can craft and the workshop projects, and brings the ones that make the most gil. Takes a minute or two.",
            "Olha as receitas que você sabe fazer e os projetos do workshop, e traz as que mais rendem gil. Leva um ou dois minutos."));
        if (!buyer.HomeReady)
        {
            Wrap(T("Choose your home world in the Buy tab first.", "Escolha primeiro o seu mundo na aba Comprar."), Theme.Warning);
            if (Widgets.Button("goBuyH", FontAwesomeIcon.Globe, T("Choose world", "Escolher mundo"), ButtonKind.Primary)) OpenTab(Tab.Buy);
            return;
        }
        for (int j = 0; j < GameData.JobAbbr.Length; j++)
        {
            bool on = (gil.JobMask >> j & 1) != 0;
            if (j > 0) SameLineIf(Widgets.ButtonWidth(null, GameData.JobAbbr[j]), 6 * S);
            if (Widgets.Button($"job{j}", null, GameData.JobAbbr[j], on ? ButtonKind.Primary : ButtonKind.Secondary, 0, null, service.Busy)) { gil.JobMask ^= 1 << j; save(); }
        }
        SameLineIf(Widgets.ButtonWidth(null, "Workshop"), 6 * S);
        if (Widgets.Button("jobWs", null, "Workshop", gil.Workshop ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                T("Free Company workshop projects: submersible and airship parts, and so on.", "Projetos do workshop da FC: peças de submarino, de dirigível etc."), service.Busy)) { gil.Workshop ^= true; save(); }
        ImGui.Dummy(new Vector2(0, 2 * S));
        int min = gil.MinLevel, budget = gil.Budget;
        if (IntField(T("Minimum recipe level", "Nível mínimo da receita"), ref min, 1, 10, 150 * S)) { gil.MinLevel = Math.Clamp(min, 1, 100); save(); }
        if (IntField(T("Most gil per purchase of materials (0 = no limit)", "Máximo de gil por compra de materiais (0 = sem limite)"), ref budget, 10_000, 100_000, 180 * S)) { gil.Budget = Math.Max(0, budget); save(); }

        bool nothing = gil.JobMask == 0 && !gil.Workshop;
        if (service.Hunting)
        {
            Widgets.Progress(service.Progress, Theme.Accent);
            if (Widgets.Button("stopHunt", FontAwesomeIcon.Stop, T("Stop", "Parar"), ButtonKind.Secondary)) service.Cancel();
        }
        else if (Widgets.Button("hunt", FontAwesomeIcon.Binoculars, T("Find opportunities", "Procurar oportunidades"), ButtonKind.Primary, 0,
                     nothing ? T("Choose at least one job.", "Escolha pelo menos um job.") : null, service.Busy || nothing))
            service.Hunt(gil.JobMask, gil.MinLevel, gil.Budget, gil.Workshop);
        if (service.Status != "") Wrap(service.Status, service.Failed ? Theme.Danger : Theme.TextDim);
    }

    // ===================== quantidade =====================
    void DrawQuantities(GilReport rep)
    {
        CardTitle(T("How much to buy at a time", "De quanto em quanto comprar"), T("Buying materials for more units at once usually makes each one cheaper, but ties up more gil.",
            "Comprar material para mais unidades de uma vez costuma baratear cada uma, mas prende mais gil."));
        bool narrow = Avail < 560 * S;
        if (!ImGui.BeginTable("##qt", narrow ? 3 : 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame)) return;
        ImGui.TableSetupColumn(T("Units", "Unidades"));
        ImGui.TableSetupColumn(T("Gil needed", "Gil necessário"));
        if (!narrow) ImGui.TableSetupColumn(T("Cost each", "Custo de cada"));
        ImGui.TableSetupColumn(T("Profit each", "Lucro de cada"));
        if (!narrow) ImGui.TableSetupColumn(T("Lasts", "Dura"));
        ImGui.TableHeadersRow();
        foreach (var p in rep.Curve)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Qty.ToString("N0"));
            ImGui.TableNextColumn(); Widgets.Dim(Short(p.Invested));
            if (!narrow) { ImGui.TableNextColumn(); Widgets.Dim(Short((long)p.UnitCost)); }
            ImGui.TableNextColumn(); ImGui.TextColored(GilColor((long)p.UnitProfit), Signed((long)p.UnitProfit));
            if (!narrow) { ImGui.TableNextColumn(); Widgets.Dim(p.Days > 0 ? Days(p.Days) : "—"); }
        }
        ImGui.EndTable();
    }

    // ===================== histórico =====================
    SaleRecord? selling; int sellQty = 1, sellGil;

    void DrawHistory()
    {
        var all = history.Mine;
        if (all.Count == 0)
        {
            Card("##nohist", () =>
            {
                CardTitle(T("Nothing here yet", "Nada aqui ainda"));
                Wrap(T("Analyze an item and use \"Make this item\". The forecast is saved here and compared with what your retainers sell.",
                       "Analise um item e use \"Fazer este item\". A previsão fica guardada aqui e é comparada com o que os seus retainers venderem."), Theme.TextDim);
            });
            return;
        }
        var sold = all.Where(r => r.Sold > 0).ToList();
        long real = sold.Sum(r => r.ProfitSoFar), predicted = sold.Sum(r => r.PredictedSoFar);
        KpiRow(
            (FontAwesomeIcon.Coins, GilColor(real), T("Real profit", "Lucro real"), Signed(real), T("on what was sold", "do que já vendeu"), null),
            (FontAwesomeIcon.ChartLine, GilColor(predicted), T("Forecast for the same", "Previsto para o mesmo"), Signed(predicted), "", null),
            (FontAwesomeIcon.HandHoldingUsd, Theme.Info, T("Received", "Recebido"), Short(all.Sum(r => r.Revenue)), "", null),
            (FontAwesomeIcon.Hourglass, Theme.Violet, T("Waiting to sell", "Esperando vender"), all.Count(r => !r.Finished).ToString("N0"), "", null));
        Card("##hist", () => DrawRecords(all));
    }

    void DrawRecords(List<SaleRecord> all)
    {
        CardTitle(T("Forecast and real", "Previsto e real"), T("Retainer sales are added by themselves while you are online. For the ones made while you were offline, use Add sale.",
            "As vendas dos retainers entram sozinhas enquanto você está online. Para as feitas com você offline, use Adicionar venda."));
        foreach (var r in all)
        {
            ImGui.PushID($"{r.ItemId}{r.At.Ticks}");
            ItemCell(r.ItemId);
            ImGui.SameLine(0, 8 * S);
            Widgets.Dim($"{(r.Hq ? "HQ  " : "")}{r.Sold:N0}/{r.Qty:N0} " + T("sold", "vendidos") + $"  ·  {r.At.ToLocalTime():dd/MM}");
            Widgets.Progress(r.Qty <= 0 ? 0 : (float)r.Sold / r.Qty, r.Finished ? Theme.Success : Theme.Info);
            if (r.MadeAt == null) Widgets.Muted(T("Not crafted yet.", "Ainda não craftado."));
            Wrap(T($"Forecast: {Signed(r.PredictedProfit)} in about {Days(r.PredictedDays)}. ", $"Previsto: {Signed(r.PredictedProfit)} em cerca de {Days(r.PredictedDays)}. ")
                 + T("Cost: ", "Custo: ") + $"{r.Cost:N0}" + (r.CostIsReal ? T(" (spent)", " (gasto)") : T(" (estimate)", " (estimado)")), Theme.TextDim);
            if (r.Sold > 0)
            {
                var days = ((r.LastSale ?? r.At) - (r.MadeAt ?? r.At)).TotalDays;
                Wrap((r.Finished ? T($"Real: {Signed(r.ProfitSoFar)} in {Days(days)}.", $"Real: {Signed(r.ProfitSoFar)} em {Days(days)}.")
                                 : T($"Real so far: {Signed(r.ProfitSoFar)} (forecast for these units: {Signed(r.PredictedSoFar)}).", $"Real até agora: {Signed(r.ProfitSoFar)} (previsto para essas unidades: {Signed(r.PredictedSoFar)}).")), GilColor(r.ProfitSoFar));
            }
            if (selling == r)
            {
                ImGui.AlignTextToFramePadding(); Widgets.Dim(T("Units", "Unidades")); ImGui.SameLine(0, 8 * S);
                Widgets.Stepper("sq", ref sellQty, 1, Math.Max(1, r.Qty - r.Sold), 120 * S);
                IntField(T("Gil received in total", "Gil recebido no total"), ref sellGil, 1000, 10_000, 170 * S, T("What you received, after the tax.", "O que você recebeu, já sem a taxa."));
                if (Widgets.Button("okSale", FontAwesomeIcon.Check, T("Save", "Salvar"), ButtonKind.Primary, 0, null, sellGil <= 0)) { history.AddSale(r, sellQty, sellGil); selling = null; }
                ImGui.SameLine(0, 8 * S);
                if (Widgets.Button("noSale", null, T("Cancel", "Cancelar"), ButtonKind.Ghost)) selling = null;
            }
            else
            {
                if (!r.Finished)
                {
                    if (Widgets.Button("addSale", FontAwesomeIcon.Plus, T("Add sale", "Adicionar venda"), ButtonKind.Ghost)) { selling = r; sellQty = 1; sellGil = 0; }
                    ImGui.SameLine(0, 8 * S);
                }
                if (Widgets.Button("delRec", FontAwesomeIcon.Trash, T("Remove", "Remover"), ButtonKind.Ghost, 0, T("Hold Ctrl and click to remove.", "Segure Ctrl e clique para remover.")) && ImGui.GetIO().KeyCtrl) history.Remove(r);
            }
            ImGui.Separator();
            ImGui.PopID();
        }
    }

    // ===================== escolher =====================
    void DrawPicker()
    {
        CardTitle(T("Item", "Item"), T("Only items that can be crafted and sold on the Market Board.", "Só itens que dá para craftar e vender no Market Board."));
        if (!buyer.HomeReady)
        {
            Wrap(T("Choose your home world in the Buy tab first.", "Escolha primeiro o seu mundo na aba Comprar."), Theme.Warning);
            if (Widgets.Button("goBuy", FontAwesomeIcon.Globe, T("Choose world", "Escolher mundo"), ButtonKind.Primary)) OpenTab(Tab.Buy);
            return;
        }
        Widgets.SearchBox("gilSearch", ref search, T("Search item...", "Buscar item..."), MathF.Min(420 * S, Avail));
        if (search.Trim().Length >= 2)
        {
            var q = search.Trim();
            var found = data.Searchable.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && service.Sellable(e.ItemId))
                .OrderBy(e => !e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(8).ToList();
            if (found.Count == 0) Widgets.Muted(T("Nothing found.", "Nada encontrado."));
            foreach (var e in found)
            {
                Widgets.GameIcon(e.Icon, 20 * S, 4);
                ImGui.SameLine(0, 8 * S);
                if (ImGui.Selectable($"{e.Name}   {(e.Kind == EntryKind.Workshop ? "Workshop" : $"{e.Job} {e.Level}")}##{e.ItemId}{e.Kind}"))
                {
                    item = e; search = "";
                    hq = service.CanBeHq(e.ItemId) && !cfg.QuickSynth;   // quick synth sai NQ
                }
            }
        }

        if (item is { } it)
        {
            ImGui.Dummy(new Vector2(0, 2 * S));
            Widgets.GameIcon(it.Icon, 32 * S, 6);
            ImGui.SameLine(0, 10 * S);
            Widgets.FontText(Plugin.Fonts.Title, it.Name, Theme.Text);
            if (service.CanBeHq(it.ItemId))
                Widgets.Toggle("hq", T("Sell as HQ", "Vender como HQ"), ref hq, T("HQ and NQ have different prices and buyers. Quick synth only makes NQ.", "HQ e NQ têm preços e compradores diferentes. Quick synth só faz NQ."));
            else hq = false;
        }
        Widgets.Toggle("own", T("Use materials I already have (counted as free)", "Usar materiais que já tenho (contam como grátis)"), ref useStock,
            T("Off: calculates the cost of buying everything now, which is the real cost of the item (you could sell those materials instead).",
              "Desligado: calcula o custo de comprar tudo agora, que é o custo real do item (você poderia vender esses materiais)."));

        var cmp = cfg.BuyIntermediates;
        if (Widgets.Toggle("cmp", T("Buy intermediates ready-made when cheaper", "Comprar intermediários prontos quando sair mais barato"), ref cmp,
                T("Same option as in the Do it all tab.", "É a mesma opção da aba Fazer tudo."))) { cfg.BuyIntermediates = cmp; save(); }

        ImGui.Dummy(new Vector2(0, 2 * S));
        if (Widgets.Button("analyze", FontAwesomeIcon.ChartLine, service.Busy ? T("Analyzing...", "Analisando...") : T("Analyze", "Analisar"), ButtonKind.Primary, 0,
                item == null ? T("Choose an item first.", "Escolha um item primeiro.") : null, item == null || service.Busy) && item is { } a)
            service.Analyze(new[] { (a.ItemId, a.Kind, hq) }, useStock);

        var list = planner.View.CurrentList.Entries.Where(e => service.Sellable(e.ItemId)).ToList();
        var label = T("Analyze my list", "Analisar minha lista") + $" ({list.Count})";
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.ListUl, label), 8 * S);
        if (Widgets.Button("analyzeList", FontAwesomeIcon.ListUl, label, ButtonKind.Secondary, 0,
                T("Analyzes every item of the list open in the Plan tab and ranks them.", "Analisa todos os itens da lista aberta na aba Planejar e faz um ranking."), list.Count == 0 || service.Busy))
            service.Analyze(list.Select(e => (e.ItemId, (EntryKind)(int)e.Kind, service.CanBeHq(e.ItemId) && !cfg.QuickSynth)).ToList(), useStock);
        if (service.Status != "") Wrap(service.Status, service.Failed ? Theme.Danger : Theme.TextDim);
    }

    // ===================== veredito =====================
    void DrawVerdict(GilReport rep)
    {
        var r = rep.Result;
        var (text, col, icon) = VerdictText(r.Verdict);
        Widgets.GameIcon(data.Icon(rep.ItemId), 24 * S, 5);
        ImGui.SameLine(0, 8 * S);
        ImGui.AlignTextToFramePadding();
        Wrap($"{data.Name(rep.ItemId)}{(r.In.Hq ? " HQ" : "")}  ·  {buyer.HomeWorld}  ·  {rep.At:HH:mm}", Theme.TextDim);
        Widgets.Icon(icon, col); ImGui.SameLine(0, 8 * S);
        Widgets.FontText(Plugin.Fonts.Title, text, col);

        var (st, sc) = SafetyText(r.Level);
        ImGui.TextColored(sc, T($"Investment safety: {st} ({r.Safety}/100)", $"Segurança do investimento: {st} ({r.Safety}/100)"));
        Tip(T("Adds up: how much the price can fall before a loss (35), sales speed (25), competition (15), price stability (15) and trend (10). Few sales, old data or a loss limit the score.",
              "Soma: quanto o preço pode cair antes do prejuízo (35), velocidade de venda (25), concorrência (15), estabilidade do preço (15) e tendência (10). Poucas vendas, dados antigos ou prejuízo limitam a nota."));
        Widgets.Progress(r.Safety / 100f, sc);
        ImGui.Dummy(new Vector2(0, 2 * S));
        foreach (var why in r.Reasons.OrderByDescending(x => x.Good))
        {
            Widgets.Icon(why.Good ? FontAwesomeIcon.Check : FontAwesomeIcon.ExclamationTriangle, why.Good ? Theme.Success : Theme.Warning);
            ImGui.SameLine(28 * S + ImGui.GetStyle().WindowPadding.X);
            Wrap(why.Text, Theme.TextDim);
        }

        if (!rep.CanCraft)
        {
            Widgets.Icon(FontAwesomeIcon.Lock, Theme.Danger); ImGui.SameLine(28 * S + ImGui.GetStyle().WindowPadding.X);
            Wrap(T("You cannot craft this yet: the job level or the master book is missing.", "Você ainda não consegue craftar isto: falta nível no job ou o livro de mestre."), Theme.Danger);
        }

        ImGui.Dummy(new Vector2(0, 4 * S));
        if (makeFor != rep) { makeFor = rep; makeQty = r.In.Qty; }
        ImGui.AlignTextToFramePadding(); Widgets.Dim(T("How many to make now", "Quantos fazer agora")); ImGui.SameLine(0, 8 * S);
        Widgets.Stepper("makeQty", ref makeQty, 1, 9999, 130 * S);
        if (Widgets.Button("make", FontAwesomeIcon.Magic, T("Make this item", "Fazer este item"), r.Verdict == Verdict.Good ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                T("Puts the item in the \"Gil Making\" list and opens the Do it all tab.", "Coloca o item na lista \"Gil Making\" e abre a aba Fazer tudo."))) Make(rep);
        var track = T("I already made it", "Já fiz este item");
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.ClipboardCheck, track), 8 * S);
        if (Widgets.Button("track", FontAwesomeIcon.ClipboardCheck, track, ButtonKind.Ghost, 0,
                T("Adds it to the History, to compare this forecast with your sales.", "Coloca no Histórico, para comparar esta previsão com as suas vendas."))) { history.Track(rep, makeQty, made: true); mode = Mode.History; }
    }

    void Make(GilReport rep)
    {
        var lists = planner.Config.Lists;
        var list = lists.FirstOrDefault(l => l.Name == ListName);
        if (list == null) lists.Add(list = new CraftList { Name = ListName });
        list.Entries.Clear();
        list.Entries.Add(new CraftListEntry { ItemId = rep.ItemId, Quantity = makeQty, Kind = (Planning.EntryKind)(int)rep.Kind });
        planner.Config.SelectedList = lists.IndexOf(list);
        planner.View.MarkChanged();
        history.Track(rep, makeQty, made: false);
        OpenTab(Tab.Flow);
    }

    static string PerDay(double v) => v <= 0 ? "—" : v >= 10 ? v.ToString("N0") : v >= 0.1 ? v.ToString("0.#") : $"< {0.1:0.0}";

    void DrawKpis(GilResult r)
    {
        KpiRow(
            (FontAwesomeIcon.CalendarDay, GilColor((long)r.GilPerDay), T("Income per day", "Renda por dia"), Signed((long)r.GilPerDay), "", null),
            (FontAwesomeIcon.Coins, GilColor((long)r.UnitProfit), T("Profit each", "Lucro de cada"), Signed((long)r.UnitProfit), r.In.Cost > 0 ? $"{r.Roi:P0}" : "", null),
            (FontAwesomeIcon.ShoppingBag, Theme.Violet, T("You sell per day", "Você vende por dia"), PerDay(r.YourPerDay), T($"of {PerDay(r.UnitsPerDay)}", $"de {PerDay(r.UnitsPerDay)}"), null),
            (FontAwesomeIcon.Clock, Theme.Info, T("Gil back in", "Gil de volta em"), r.DaysToRecover is { } d ? Days(d) : "—", "", null));
    }

    // ===================== conta =====================
    void DrawProfit(GilReport rep)
    {
        var r = rep.Result; long n = r.In.Qty;
        CardTitle(T("The math for each unit", "A conta de cada unidade"), T("Includes the Market Board taxes: 5% when buying and 5% when selling.", "Inclui as taxas do Market Board: 5% na compra e 5% na venda."));
        if (ImGui.BeginTable("##pf", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn(T("Lowest price", "Menor preço"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(T("Usual price", "Preço provável"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableHeadersRow();
            void Row(string label, double a, double b, bool signed = false, string? tip = null)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); Wrap(label, Theme.TextDim); if (tip != null) Tip(tip);
                foreach (var g in new[] { a, b }) { ImGui.TableNextColumn(); ImGui.TextColored(signed ? GilColor((long)g) : Theme.Text, g.ToString("N0")); }
            }
            Row(T("Your price", "Seu preço"), r.ListPrice, r.ExpectedPrice, false,
                T("Lowest price: 1 gil below the cheapest offer. Usual price: the smallest between that, the 7-day median and the 3-day median.",
                  "Menor preço: 1 gil abaixo da oferta mais barata. Preço provável: o menor entre esse, a mediana de 7 dias e a de 3 dias."));
            Row(T("Sale, after tax", "Venda, já sem a taxa"), r.UnitProfitNow + r.UnitCost, r.UnitProfit + r.UnitCost);
            Row(T("Cost of the materials", "Custo dos materiais"), -r.UnitCost, -r.UnitCost);
            Row(T("Profit or loss", "Lucro ou prejuízo"), r.UnitProfitNow, r.UnitProfit, true);
            ImGui.EndTable();
        }
        if (!r.In.CostComplete) Wrap(T("The cost is incomplete: see the materials below.", "O custo está incompleto: veja os materiais abaixo."), Theme.Danger);
        Wrap(T($"You break even selling at {r.BreakEven:N0}.", $"Você empata vendendo a {r.BreakEven:N0}."), Theme.TextDim);
        if (r.UnitsPerDay > 0)
        {
            Wrap(T($"Income per day: the world buys about {PerDay(r.UnitsPerDay)} per day and there are {r.CompetingSellers} other seller(s) near your price. Splitting equally, you sell about {PerDay(r.YourPerDay)} per day.",
                   $"Renda por dia: o mundo compra cerca de {PerDay(r.UnitsPerDay)} por dia e há {r.CompetingSellers} outro(s) vendedor(es) perto do seu preço. Dividindo por igual, você vende cerca de {PerDay(r.YourPerDay)} por dia."), Theme.TextDim);
            if (rep.CraftsPerUnit > 0)
                Wrap(T($"To keep up: about {PerDay(rep.CraftsPerDay)} crafts per day ({PerDay(rep.CraftsPerUnit)} for each unit).", $"Para manter esse ritmo: cerca de {PerDay(rep.CraftsPerDay)} crafts por dia ({PerDay(rep.CraftsPerUnit)} para cada unidade)."), Theme.TextDim);
        }
        if (rep.ReadyMade is { } total && total / n is var ready && r.In.Cost > 0 && r.In.CostComplete && ready < r.UnitCost)
            Wrap(T($"Tip: buying it ready-made costs {ready:N0} each ({rep.ReadyMadeWorlds}), cheaper than crafting. Reselling would give {r.UnitProfit + r.UnitCost - ready:N0} each.",
                   $"Dica: comprar pronto custa {ready:N0} cada ({rep.ReadyMadeWorlds}), mais barato que craftar. Revender daria {r.UnitProfit + r.UnitCost - ready:N0} cada."), Theme.Teal);
    }

    // ===================== vendas =====================
    void DrawSales(GilResult r)
    {
        CardTitle(T("Market in ", "Mercado em ") + buyer.HomeWorld, r.In.Hq ? T("HQ only", "Só HQ") : T("NQ sales", "Vendas NQ"));
        Wrap(r.Lowest is { } low
            ? T($"Lowest price now: {low:N0}. Near it: {r.CompetingUnits:N0} units from {r.CompetingSellers} seller(s).", $"Menor preço agora: {low:N0}. Perto dele: {r.CompetingUnits:N0} unidades de {r.CompetingSellers} vendedor(es).")
            : T("Nobody else is selling it now.", "Ninguém mais está vendendo agora."), Theme.Text);
        if (r.MyUnits > 0) Wrap(T($"You already have {r.MyUnits:N0} for sale (not counted as competition).", $"Você já tem {r.MyUnits:N0} à venda (não contam como concorrência)."), Theme.TextDim);
        if (ImGui.BeginTable("##sl", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn(T("Period", "Período"), ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn(T("Average", "Média"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(T("Median", "Mediana"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(T("Units", "Unidades"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(T("Sales", "Vendas"), ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableHeadersRow();
            foreach (var w in r.Windows.OrderByDescending(w => w.Days == 30 ? 0 : w.Days))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); Widgets.Dim(w.Days == 1 ? T("1 day", "1 dia") : T($"{w.Days} days", $"{w.Days} dias"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(w.Sales == 0 ? "—" : w.Avg.ToString("N0"));
                ImGui.TableNextColumn(); Widgets.Dim(w.Sales == 0 ? "—" : w.Median.ToString("N0"));
                ImGui.TableNextColumn(); Widgets.Dim(w.Units.ToString("N0"));
                ImGui.TableNextColumn(); Widgets.Dim(w.Sales.ToString("N0"));
            }
            ImGui.EndTable();
        }
        if (r.OutliersIgnored > 0) Widgets.Muted(T($"{r.OutliersIgnored} sale(s) at absurd prices were ignored.", $"{r.OutliersIgnored} venda(s) com preço absurdo foram ignoradas."));
        var age = r.In.Now - r.In.Market.Updated;
        Widgets.Muted(T("Universalis data from ", "Dados do Universalis de ") + (age.TotalMinutes < 2 ? T("now", "agora") : age.TotalHours < 1 ? T($"{(int)age.TotalMinutes} min ago", $"{(int)age.TotalMinutes} min atrás") : T($"{(int)age.TotalHours} h ago", $"{(int)age.TotalHours} h atrás")));
    }

    // ===================== custos =====================
    void DrawCosts(GilReport rep)
    {
        var r = rep.Result;
        CardTitle(T($"Materials for {r.In.Qty:N0}: {r.Invested:N0} gil", $"Materiais para {r.In.Qty:N0}: {r.Invested:N0} gil"),
            (r.In.Qty > 1 ? T("About a week of your sales. ", "Cerca de uma semana das suas vendas. ") : "")
            + (rep.UsedStock ? T("Only what you do not have yet.", "Só o que você ainda não tem.") : T("With the worlds and the trip values set in the Buy tab.", "Com os servidores e o valor de cada viagem definidos na aba Comprar.")));
        if (r.Leftover > 0)
            Wrap(T($"Of this, {r.Leftover:N0} gil is left over from whole stacks and serves the next purchase, so it is not in the cost of each unit.",
                   $"Desse total, {r.Leftover:N0} gil são sobras de pilhas inteiras. Elas servem para a próxima compra, então não entram no custo de cada unidade."), Theme.TextDim);
        if (rep.BoughtReady.Count > 0)
            Wrap(T("Bought ready-made because it is cheaper than crafting: ", "Comprados prontos por sair mais barato que craftar: ") + string.Join(", ", rep.BoughtReady.Select(data.Name).Order())
                 + (rep.Saved > 0 ? T($". Saves {rep.Saved:N0} gil.", $". Economia de {rep.Saved:N0} gil.") : "."), Theme.Teal);
        if (rep.Costs.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        bool narrow = Avail < 560 * S;
        if (!ImGui.BeginTable("##ct", narrow ? 3 : 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableSetupColumn(T("Qty", "Qtd"), ImGuiTableColumnFlags.WidthFixed, 64 * S);
        if (!narrow) ImGui.TableSetupColumn(T("Where", "Onde"), ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Gil", ImGuiTableColumnFlags.WidthFixed, 96 * S);
        ImGui.TableHeadersRow();
        foreach (var c in rep.Costs.OrderByDescending(c => c.Missing).ThenByDescending(c => c.Gil))
        {
            var where = c.Missing ? T("not enough for sale", "não há o bastante à venda") : c.Where;
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ItemCell(c.ItemId, c.Missing ? Theme.Danger : null);
            if (narrow) Wrap(where, Theme.TextMute);
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim((c.Missing ? c.Needed : c.Units).ToString("N0"));
            if (c.Units > c.Needed) Tip(T($"You need {c.Needed:N0}; stacks are bought whole, so some is left over.", $"Você precisa de {c.Needed:N0}; a pilha é comprada inteira, então sobra um pouco."));
            if (!narrow) { ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Wrap(where, c.Missing ? Theme.Danger : Theme.TextDim); }
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(c.Missing ? "—" : c.Gil.ToString("N0"));
        }
        ImGui.EndTable();
    }

    // ===================== ranking =====================
    void DrawRanking()
    {
        CardTitle(T("Best sources of gil", "Melhores fontes de gil"), T("Highest income per day first, making and selling all the time. Click to see the details.", "Maior renda por dia primeiro, fazendo e vendendo sempre. Clique para ver os detalhes."));
        bool narrow = Avail < 560 * S;
        if (ImGui.BeginTable("##rk", narrow ? 3 : 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn(T("Per day", "Por dia"), ImGuiTableColumnFlags.WidthFixed, 80 * S);
            ImGui.TableSetupColumn(T("Profit each", "Lucro de cada"), ImGuiTableColumnFlags.WidthFixed, 105 * S);
            if (!narrow)
            {
                ImGui.TableSetupColumn(T("You sell/day", "Você vende/dia"), ImGuiTableColumnFlags.WidthFixed, 115 * S);
                ImGui.TableSetupColumn(T("Crafts/day", "Crafts/dia"), ImGuiTableColumnFlags.WidthFixed, 85 * S);
                ImGui.TableSetupColumn(T("Safety", "Segurança"), ImGuiTableColumnFlags.WidthFixed, 80 * S);
                ImGui.TableSetupColumn(T("Verdict", "Veredito"), ImGuiTableColumnFlags.WidthStretch, 1.4f);
            }
            ImGui.TableHeadersRow();
            foreach (var rep in service.Ranked.ToList())
            {
                var r = rep.Result; var (vt, vc, _) = VerdictText(r.Verdict);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{data.Name(rep.ItemId)}{(r.In.Hq ? " HQ" : "")}##{rep.ItemId}{rep.Kind}{r.In.Hq}", rep == service.Current, ImGuiSelectableFlags.SpanAllColumns)) { service.Current = rep; mode = Mode.Analyze; }
                if (narrow) Widgets.Muted(PerDay(rep.CraftsPerDay) + T(" crafts/day", " crafts/dia"));
                ImGui.TableNextColumn(); ImGui.TextColored(GilColor((long)r.GilPerDay), Signed((long)r.GilPerDay));
                ImGui.TableNextColumn(); ImGui.TextColored(GilColor((long)r.UnitProfit), Signed((long)r.UnitProfit));
                if (narrow) continue;
                ImGui.TableNextColumn(); Widgets.Dim(PerDay(r.YourPerDay));
                ImGui.TableNextColumn(); Widgets.Dim(PerDay(rep.CraftsPerDay));
                ImGui.TableNextColumn(); ImGui.TextColored(SafetyText(r.Level).Color, $"{r.Safety}/100");
                ImGui.TableNextColumn(); Wrap(vt, vc);
            }
            ImGui.EndTable();
        }
        if (Widgets.Button("clearRk", FontAwesomeIcon.Eraser, T("Clear", "Limpar"), ButtonKind.Ghost, 0, null, service.Busy)) { service.Reports.Clear(); service.Current = null; }
    }
}
