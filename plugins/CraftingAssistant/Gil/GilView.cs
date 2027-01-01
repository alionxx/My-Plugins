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
    int makeQty = 1; GilReport? makeFor;
    bool useStock;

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

    static (string Text, Vector4 Color) VerdictText(Verdict v) => v switch
    {
        Verdict.Good => (T("Good to make gil", "Bom para fazer gil"), Theme.Success),
        Verdict.Caution => (T("Worth it, with care", "Vale, com cautela"), Theme.Warning),
        Verdict.Risky => (T("Risky", "Arriscado"), Theme.Warning),
        Verdict.Bad => (T("Not worth it", "Não compensa"), Theme.Danger),
        _ => (T("Not enough data", "Sem dados suficientes"), Theme.TextDim),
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
        int sel = (int)mode;
        var open = history.Mine.Count(r => !r.Finished);
        var tabs = new (FontAwesomeIcon, string, string?, Vector4)[]
        {
            (FontAwesomeIcon.ChartLine, T("Analyze", "Analisar"), null, default),
            (FontAwesomeIcon.Binoculars, T("Hunter", "Caçador"), null, default),
            (FontAwesomeIcon.History, T("My sales", "Minhas vendas"), open > 0 ? open.ToString() : null, Theme.TextMute),
        };
        var sub = mode switch
        {
            Mode.Analyze => T("Is it worth crafting to sell?", "Vale a pena craftar para vender?"),
            Mode.Hunt => T("Finds what gives the most gil among everything you can craft.", "Acha o que mais dá gil entre tudo o que você pode craftar."),
            _ => T("What was forecast and what you really earned.", "O que estava previsto e o que você ganhou de verdade."),
        };
        if (Cover("gilMode", "Gil Making", sub, tabs, ref sel)) mode = (Mode)sel;
        var wide = DeskWide;
        switch (mode)
        {
            case Mode.Analyze: Page("##an", DrawAnalysis); break;
            case Mode.Hunt: Desk("##hu", () => DrawHunt(wide), HuntActs(), wide ? HuntWhere : null, HuntOptions); break;
            default: Page("##hi", DrawHistory); break;
        }
    }

    bool HomeMissing()
    {
        if (buyer.HomeReady) return false;
        Panel("##home", () =>
        {
            Title(T("Choose your home world", "Escolha o seu mundo"));
            Wrap(T("Prices are different in each world.", "Os preços mudam de mundo para mundo."), Theme.TextDim);
            Gap(4);
            if (Widgets.Button("goBuy", null, T("Choose world", "Escolher mundo"), ButtonKind.Primary)) OpenTab(Tab.Buy);
        });
        return true;
    }

    /// <summary>Andamento e erros da análise. Verdadeiro enquanto está calculando.</summary>
    bool DrawBusy()
    {
        if (service.Busy)
            Panel("##busy", () =>
            {
                Widgets.FontText(Plugin.Fonts.Title, service.Hunting ? T("Comparing prices and sales", "Comparando preços e vendas") : T("Reading the market", "Lendo o mercado"), Theme.Text);
                if (service.Status != "") Wrap(service.Status, Theme.TextDim);
                Gap(2);
                if (service.Hunting) Widgets.Progress(service.Progress, Theme.Accent, -1, 8);
            });
        else if (service.Status != "" && (service.Failed || service.Reports.Count == 0)) { Notice(service.Status, service.Failed ? Theme.Danger : Theme.Warning); Gap(6); }
        return service.Busy;
    }

    // ===================== escolher =====================
    // busca grande, na largura da tela, com as opções do cálculo ao lado
    void DrawSearch()
    {
        var text = T("Options", "Opções");
        var h = 48 * S;
        var ow = Widgets.ButtonWidth(null, text) + 16 * S;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, (h - ImGui.GetTextLineHeight()) / 2));
        Widgets.SearchBox("gilSearch", ref search, T("Search an item to analyze...", "Busque um item para analisar..."), Avail - ow - 8 * S);
        ImGui.PopStyleVar();
        ImGui.SameLine(0, 8 * S);
        if (Widgets.Button("gilOpt", null, text, ButtonKind.Secondary, ow, height: h)) ImGui.OpenPopup("##gilOptPop");
        ImGui.SetNextWindowPos(ImGui.GetItemRectMax() + new Vector2(0, 4 * S), ImGuiCond.Appearing, new Vector2(1, 0));
        ImGui.SetNextWindowSize(new Vector2(340 * S, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14) * S);
        if (ImGui.BeginPopup("##gilOptPop")) { CostOptions(); ImGui.EndPopup(); }
        ImGui.PopStyleVar();
        Gap(4);
    }

    void CostOptions()
    {
        Title(T("How to calculate the cost", "Como calcular o custo"));
        Widgets.Toggle("own", T("Count my materials as free", "Contar meus materiais como grátis"), ref useStock,
            T("Off: calculates the cost of buying everything now, which is the real cost of the item (you could sell those materials instead).",
              "Desligado: calcula o custo de comprar tudo agora, que é o custo real do item (você poderia vender esses materiais)."));
        var cmp = cfg.BuyIntermediates;
        if (Widgets.Toggle("cmp", T("Buy ready-made when cheaper", "Comprar pronto se for mais barato"), ref cmp,
                T("Buys each intermediate instead of crafting it when it costs less. Same option as in the Do it all tab.", "Compra cada intermediário em vez de craftar quando sai mais barato. É a mesma opção da aba Fazer tudo."))) { cfg.BuyIntermediates = cmp; save(); }
        Gap(2);
        if (service.Current is { } rep && Widgets.Button("again", null, T("Calculate again", "Calcular de novo"), ButtonKind.Primary, Avail, null, service.Busy))
        {
            Analyze(rep.ItemId, rep.Kind, rep.Result.In.Hq);
            ImGui.CloseCurrentPopup();
        }
    }

    void Analyze(uint id, EntryKind kind, bool hq) => service.Analyze(new[] { (id, kind, hq) }, useStock);

    // quick synth só faz NQ
    bool SellHq(uint id) => service.CanBeHq(id) && !cfg.QuickSynth;

    static string KindText(SearchEntry e) => e.Kind == EntryKind.Workshop ? "Workshop" : $"{e.Job} {e.Level}";

    string foundFor = ""; List<SearchEntry> found = new();   // refeito só quando o texto muda

    void DrawResults()
    {
        var q = search.Trim();
        if (q != foundFor) (foundFor, found) = (q, data.Searchable.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && service.Sellable(e.ItemId))
            .OrderBy(e => !e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(24).ToList());
        Panel("##found", () =>
        {
            Title(found.Count == 0 ? T("Nothing found", "Nada encontrado") : T("Choose the item", "Escolha o item"), T("Only items that can be crafted and sold on the Market Board.", "Só itens que dá para craftar e vender no Market Board."));
            if (PickCards("res", found.Select(e => (e.ItemId, e.Kind, (uint)e.Icon, e.Name, KindText(e))).ToList()) is { } p) { search = ""; Analyze(p.Id, p.Kind, SellHq(p.Id)); }
        });
    }

    // itens para escolher: ícone grande e nome, em colunas
    (uint Id, EntryKind Kind)? PickCards(string id, List<(uint Id, EntryKind Kind, uint Icon, string Name, string Sub)> items)
    {
        var hit = ItemGrid(id, items.Select(i => new Tile(i.Icon, i.Name, i.Sub)).ToList(), 220);
        return hit >= 0 && !service.Busy ? (items[hit].Id, items[hit].Kind) : null;
    }

    void DrawLanding()
    {
        var list = planner.View.CurrentList.Entries.Where(e => service.Sellable(e.ItemId)).ToList();
        Panel("##land", () =>
        {
            Title(T("From your list", "Da sua lista") + $": {Planning.Loc.ListName(planner.View.CurrentList.Name)}");
            if (list.Count == 0) { Wrap(T("Nothing to sell in the list open in the Plan tab. Search an item above.", "Nada para vender na lista aberta na aba Planejar. Busque um item ali em cima."), Theme.TextDim); return; }
            if (PickCards("mine", list.Take(24).Select(e => (e.ItemId, (EntryKind)(int)e.Kind, (uint)data.Icon(e.ItemId), data.Name(e.ItemId), $"{e.Quantity:N0}x")).ToList()) is { } p) Analyze(p.Id, p.Kind, SellHq(p.Id));
            if (list.Count < 2) return;
            Gap(6);
            if (Widgets.Button("analyzeList", null, T("Compare all of them", "Comparar todos"), ButtonKind.Primary, MathF.Min(260 * S, Avail), T("Analyzes every item of the list and ranks them.", "Analisa todos os itens da lista e faz um ranking."), service.Busy, null, 46 * S))
                service.Analyze(list.Select(e => (e.ItemId, (EntryKind)(int)e.Kind, SellHq(e.ItemId))).ToList(), useStock);
        });
        DrawIntermediates();
        var recent = history.Mine.Take(8).ToList();
        if (recent.Count > 0)
            Panel("##landSales", () =>
            {
                Title(T("Your last items", "Seus últimos itens"), T("Click to analyze again with today's prices.", "Clique para analisar de novo com os preços de hoje."));
                if (PickCards("recent", recent.Select(r => (r.ItemId, r.Kind, (uint)data.Icon(r.ItemId), data.Name(r.ItemId) + (r.Hq ? " HQ" : ""), T($"{r.Sold:N0} of {r.Qty:N0} sold", $"{r.Sold:N0} de {r.Qty:N0} vendidos"))).ToList()) is { } p) Analyze(p.Id, p.Kind, SellHq(p.Id));
            });
        Panel("##landHunt", () =>
        {
            Title(T("No idea what to sell?", "Sem ideia do que vender?"), T("The hunter compares everything you can craft and shows what gives the most gil per day.", "O caçador compara tudo o que você pode craftar e mostra o que dá mais gil por dia."));
            HuntWhere();
            Gap(4);
            var act = HuntActs()[0];
            if (Widgets.Button("goHunt", null, act.Label, ButtonKind.Secondary, MathF.Min(260 * S, Avail), act.Tip, act.Disabled, null, 46 * S)) { mode = Mode.Hunt; act.Do(); }
        });
    }

    // os intermediários da lista também se vendem: mais opções para analisar
    void DrawIntermediates()
    {
        var kinds = recipeKinds ??= data.Searchable.GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => g.First().Kind);
        var mids = planner.View.IntermediatesOf(planner.View.CurrentList).Where(i => kinds.ContainsKey(i.Id) && service.Sellable(i.Id)).Take(30).ToList();
        if (mids.Count == 0) return;
        Panel("##landMid", () =>
        {
            Title(T("Intermediates of this list", "Intermediários desta lista"), T("What you craft along the way can also be sold.", "O que você crafta no caminho também dá para vender."));
            if (PickCards("mid", mids.Select(i => (i.Id, kinds[i.Id], (uint)data.Icon(i.Id), data.Name(i.Id), T($"{i.Required:N0} in the list", $"{i.Required:N0} na lista"))).ToList()) is { } p) Analyze(p.Id, p.Kind, SellHq(p.Id));
            Gap(6);
            if (Widgets.Button("analyzeMid", null, T("Compare all of them", "Comparar todos"), ButtonKind.Secondary, MathF.Min(260 * S, Avail), T("Analyzes all of these and ranks them.", "Analisa todos estes e faz um ranking."), service.Busy, null, 46 * S))
                service.Analyze(mids.Select(i => (i.Id, kinds[i.Id], SellHq(i.Id))).ToList(), useStock);
        });
    }

    Dictionary<uint, EntryKind>? recipeKinds;

    // ===================== análise =====================
    void DrawAnalysis()
    {
        if (HomeMissing()) return;
        DrawSearch();
        if (search.Trim().Length >= 2) { DrawResults(); return; }
        if (DrawBusy()) return;
        if (service.Current is not { } rep) { DrawLanding(); return; }
        if (service.Reports.Count > 1) DrawOthers(rep);
        Panel("##hero", () => DrawHero(rep));
        Panels("##row1", 760, (1.75f, () => DrawPrices(rep)), (1, () => DrawSafety(rep)));
        Panels("##row2", 760, (1, () => DrawWhereGilGoes(rep)), (1, () => DrawQuantities(rep)));
        Panel("##mats", () => DrawCosts(rep));
    }

    // os outros itens analisados: um clique troca
    void DrawOthers(GilReport current)
    {
        var all = service.Ranked.Take(40).ToList();
        var tiles = all.Select(r => new Tile(data.Icon(r.ItemId), Name(r), Short((long)r.Result.GilPerDay), T($"{Signed((long)r.Result.GilPerDay)} gil per day", $"{Signed((long)r.Result.GilPerDay)} gil por dia"), r == current ? Theme.Accent : null)).ToList();
        var hit = Art.Mosaic("others", tiles, 46, Math.Max(2, (int)((Avail + 6 * S) / (52 * S))));
        if (hit >= 0) service.Current = all[hit];
        Gap(4);
    }

    string Name(GilReport r) => data.Name(r.ItemId) + (r.Result.In.Hq ? " HQ" : "");

    static FontAwesomeIcon VerdictIcon(Verdict v) => v switch
    {
        Verdict.Good => FontAwesomeIcon.Check, Verdict.Bad => FontAwesomeIcon.Times, Verdict.Unknown => FontAwesomeIcon.Question, _ => FontAwesomeIcon.Exclamation,
    };

    void DrawHero(GilReport rep)
    {
        var r = rep.Result;
        var (text, col) = VerdictText(r.Verdict);
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = Avail;
        var narrow = w < 640 * S;
        var icon = (narrow ? 72 : 112) * S;
        Art.DrawTile(dl, pos, icon, new Tile(data.Icon(rep.ItemId), Name(rep)));
        ImGui.SetCursorScreenPos(pos);
        ImGui.InvisibleButton("##heroIcon", new Vector2(icon));
        Tip($"{buyer.HomeWorld}, {rep.At:HH:mm}\n{DataAge(r)}");

        // selo do veredito, nome e escolha NQ/HQ
        var x = icon + 20 * S;
        var seal = 11 * S;
        var line = ImGui.GetTextLineHeight();
        var c = pos + new Vector2(x + seal, seal);
        dl.AddCircleFilled(c, seal, col.U32());
        Widgets.DrawIconCentered(dl, c, VerdictIcon(r.Verdict), Theme.Hex(0x14100E));
        dl.AddText(pos + new Vector2(x + seal * 2 + 8 * S, seal - line / 2), col.U32(), text);
        var titleY = seal * 2 + 4 * S;
        using (Plugin.Fonts.Title.Push()) dl.AddText(pos + new Vector2(x, titleY), Theme.Text.U32(), Widgets.Ellipsize(data.Name(rep.ItemId), w - x));
        var titleH = Widgets.FontTextSize(Plugin.Fonts.Title, "A").Y;
        if (service.CanBeHq(rep.ItemId))
        {
            var hqSel = r.In.Hq ? 1 : 0;
            ImGui.SetCursorScreenPos(pos + new Vector2(w - 92 * S, -3 * S));
            if (Widgets.Segmented("hq", new (FontAwesomeIcon, string, string?, Vector4)[] { (FontAwesomeIcon.Circle, "NQ", null, default), (FontAwesomeIcon.Star, "HQ", null, default) }, ref hqSel))
                Analyze(rep.ItemId, rep.Kind, hqSel == 1);
        }

        // o número que decide tudo e os três que o explicam
        var perDay = (long)r.GilPerDay;
        var y = narrow ? icon + 12 * S : titleY + titleH + 4 * S;
        var bx = narrow ? 0 : x;
        float bigW;
        var big = Signed(perDay);
        var hugeH = Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y;
        using (Plugin.Fonts.Huge.Push()) { bigW = ImGui.CalcTextSize(big).X; dl.AddText(pos + new Vector2(bx, y), GilColor(perDay).U32(), big); }
        var unit = T("gil per day", "gil por dia");
        dl.AddText(pos + new Vector2(bx + bigW + 8 * S, y + hugeH * 0.60f), Theme.TextDim.U32(), unit);
        ImGui.SetCursorScreenPos(pos + new Vector2(bx, y));
        ImGui.InvisibleButton("##perDay", new Vector2(bigW + 8 * S + ImGui.CalcTextSize(unit).X, hugeH));
        Tip(T($"The world buys about {PerDay(r.UnitsPerDay)} per day. Split with {r.CompetingSellers} other seller(s) near your price, you sell about {PerDay(r.YourPerDay)}, with {Signed((long)r.UnitProfit)} on each.",
              $"O mundo compra cerca de {PerDay(r.UnitsPerDay)} por dia. Dividindo com {r.CompetingSellers} outro(s) vendedor(es) perto do seu preço, você vende cerca de {PerDay(r.YourPerDay)}, com {Signed((long)r.UnitProfit)} em cada."));

        var facts = new (uint Icon, string Value, string Label, string Tip)[]
        {
            (65002, Signed((long)r.UnitProfit), T("profit each", "lucro em cada"), r.In.Cost > 0 ? T($"{r.Roi:P0} over the cost.", $"{r.Roi:P0} sobre o custo.") : ""),
            (2, PerDay(r.YourPerDay), T("sold per day", "vendidos por dia"), T($"Your share of the {PerDay(r.UnitsPerDay)} the world buys per day.", $"A sua parte dos {PerDay(r.UnitsPerDay)} que o mundo compra por dia.")),
            (95, PerDay(rep.CraftsPerDay), T("crafts per day", "crafts por dia"), T("Crafts needed to keep up, counting the intermediates.", "Crafts necessários para manter o ritmo, contando os intermediários.")),
            (112, r.DaysToRecover is { } d ? Days(d) : "-", T("to get the gil back", "para o gil voltar"), T($"Time for the sales to cover the {r.Invested:N0} gil of the purchase.", $"Tempo até as vendas cobrirem os {r.Invested:N0} gil da compra.")),
        };
        var fx = narrow ? 0 : bx + MathF.Max(bigW + 8 * S + ImGui.CalcTextSize(unit).X + 28 * S, 250 * S);
        var fy = narrow ? y + hugeH + 4 * S : y + 4 * S;
        var room = w - fx;
        var fcols = room >= 580 * S ? 4 : 2;
        var fw = room / fcols;
        var dispH = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        var fh = MathF.Max(dispH + line, 34 * S) + 10 * S;
        for (int i = 0; i < facts.Length; i++)
        {
            var f = facts[i];
            var p = pos + new Vector2(fx + fw * (i % fcols), fy + fh * (i / fcols));
            var isz = 32 * S;
            var withIcon = fw > 116 * S;
            if (withIcon) Widgets.DrawGameIcon(dl, f.Icon, p + new Vector2(0, 5 * S), isz, 6, 0.999f);
            var tx = withIcon ? isz + 9 * S : 0;
            using (Plugin.Fonts.Display.Push()) dl.AddText(p + new Vector2(tx, 0), Theme.Text.U32(), Widgets.Ellipsize(f.Value, fw - tx - 6 * S));
            dl.AddText(p + new Vector2(tx, dispH - 1 * S), Theme.TextDim.U32(), Widgets.Ellipsize(f.Label, fw - tx - 4 * S));
            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##fact{i}", new Vector2(fw - 4 * S, fh - 8 * S));
            if (ImGui.IsItemHovered()) Widgets.Tooltip($"{f.Value} {f.Label}" + (f.Tip == "" ? "" : "\n" + f.Tip));
        }

        var bottom = MathF.Max(icon, MathF.Max(y + hugeH, fy + fh * ((facts.Length + fcols - 1) / fcols)));
        ImGui.SetCursorScreenPos(pos + new Vector2(0, bottom + 8 * S));
        if (!rep.CanCraft) Notice(T("You cannot craft this yet: job level or master book missing.", "Você ainda não consegue craftar isto: falta nível no job ou o livro de mestre."), Theme.Danger);
        if (!r.In.CostComplete) Notice(T("A material is not for sale, so the cost is incomplete.", "Um material não está à venda, então o custo está incompleto."), Theme.Danger);
        if (makeFor != rep) { makeFor = rep; makeQty = r.In.Qty; }
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, (46 * S - ImGui.GetTextLineHeight()) / 2));
        Widgets.Stepper("makeQty", ref makeQty, 1, 9999, 160 * S);
        Tip(T("How many to make now", "Quantos fazer agora"));
        ImGui.SameLine(0, 8 * S);
        if (Widgets.Button("make", null, T("Make this item", "Fazer este item"), r.Verdict is Verdict.Good or Verdict.Caution ? ButtonKind.Primary : ButtonKind.Secondary, MathF.Min(220 * S, Avail),
                T("Puts the item in the \"Gil Making\" list and opens the Do it all tab.", "Coloca o item na lista \"Gil Making\" e abre a aba Fazer tudo."))) Make(rep);
        var track = T("I already made it", "Já fiz este item");
        SameLineIf(Widgets.ButtonWidth(null, track), 4 * S);
        if (Widgets.Button("track", null, track, ButtonKind.Ghost, 0,
                T("Adds it to My sales, to compare this forecast with what you sell.", "Coloca em Minhas vendas, para comparar esta previsão com o que você vender."))) { history.Track(rep, makeQty, made: true); mode = Mode.History; }
        ImGui.PopStyleVar();
    }

    static string DataAge(GilResult r)
    {
        var age = r.In.Now - r.In.Market.Updated;
        return T("Universalis data from ", "Dados do Universalis de ") + (age.TotalMinutes < 2 ? T("now", "agora") : age.TotalHours < 1 ? T($"{(int)age.TotalMinutes} min ago", $"{(int)age.TotalMinutes} min atrás") : T($"{(int)age.TotalHours} h ago", $"{(int)age.TotalHours} h atrás"));
    }

    static string PerDay(double v) => v <= 0 ? "-" : v >= 10 ? v.ToString("N0") : v >= 0.1 ? v.ToString("0.#") : $"< {0.1:0.0}";

    // ---------- preço ----------
    int period = 3;   // posição em GilAnalyzer.Days

    void DrawPrices(GilReport rep)
    {
        var r = rep.Result;
        var days = GilAnalyzer.Days[period];
        var win = r.Window(days);
        Title(T("Sales in ", "Vendas em ") + buyer.HomeWorld, T("Each dot is a sale (bigger = more units) and the line is the median. The bars show the units sold. ", "Cada ponto é uma venda (maior = mais unidades) e a linha é a mediana. As barras mostram as unidades vendidas. ")
            + T("In red, prices where you lose gil.", "Em vermelho, preços em que você perde gil.") + "\n" + (r.In.Hq ? T("HQ only.", "Só HQ.") : T("NQ only.", "Só NQ."))
            + (r.OutliersIgnored > 0 ? " " + T($"{r.OutliersIgnored} sale(s) at absurd prices were ignored.", $"{r.OutliersIgnored} venda(s) com preço absurdo foram ignoradas.") : "") + "\n" + DataAge(r));
        Widgets.Segmented("period", GilAnalyzer.Days.Select(d => (FontAwesomeIcon.Clock, d == 1 ? T("1 day", "1 dia") : T($"{d} days", $"{d} dias"), (string?)null, default(Vector4))).ToArray(), ref period);
        Gap(2);
        Charts.Prices("prices", r.Sales.Where(s => r.In.Now - s.Time <= TimeSpan.FromDays(days)).Select(s => new Dot(s.Time, s.Price, s.Qty)).ToList(), r.In.Now, days,
            r.ExpectedPrice, T("You sell at", "Você vende a"), r.BreakEven, T("You break even at", "Você empata a"), 250);
        string N(double v) => win.Sales == 0 ? "-" : v.ToString("N0");
        Numbers((T("average", "média"), N(win.Avg)), (T("median", "mediana"), N(win.Median)), (T("units", "unidades"), win.Units.ToString("N0")), (T("sales", "vendas"), win.Sales.ToString("N0")));
    }

    // números pequenos em linha, com o nome embaixo
    static void Numbers(params (string Label, string Value)[] items)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var w = Avail / items.Length;
        var h = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        for (int i = 0; i < items.Length; i++)
        {
            using (Plugin.Fonts.Display.Push())
            {
                var v = items[i].Value;
                if (ImGui.CalcTextSize(v).X > w - 6 * S && long.TryParse(v, System.Globalization.NumberStyles.AllowThousands, null, out var n)) v = Short(n);
                dl.AddText(p + new Vector2(w * i, 0), Theme.Text.U32(), Widgets.Ellipsize(v, w - 6 * S));
            }
            dl.AddText(p + new Vector2(w * i, h - 1 * S), Theme.TextDim.U32(), Widgets.Ellipsize(items[i].Label, w - 6 * S));
        }
        ImGui.Dummy(new Vector2(Avail, h + ImGui.GetTextLineHeight()));
    }

    // ---------- segurança ----------
    void DrawSafety(GilReport rep)
    {
        var r = rep.Result;
        var (st, sc) = SafetyText(r.Level);
        Title(T("Safety", "Segurança"), string.Join("\n", r.Reasons.OrderBy(x => x.Good).Select(x => (x.Good ? "+ " : "- ") + x.Text)));
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = Avail;
        var radius = MathF.Min(74 * S, w / 2);
        Charts.Gauge(pos + new Vector2(w / 2, radius), radius, r.Safety / 100f, sc, r.Safety.ToString(), st);
        ImGui.Dummy(new Vector2(w, radius * 1.85f));
        var line = ImGui.GetTextLineHeight();
        var labelW = r.Parts.Max(p => ImGui.CalcTextSize(p.Name).X) + 14 * S;
        foreach (var part in r.Parts)
        {
            var p = ImGui.GetCursorScreenPos();
            var c = part.Value >= 0.66 ? Theme.Success : part.Value >= 0.33 ? Theme.Warning : Theme.Danger;
            dl.AddText(p, Theme.TextDim.U32(), part.Name);
            // cinco casas: dá para ler sem depender da cor
            var cell = (w - labelW - 4 * 4 * S) / 5;
            for (int i = 0; i < 5; i++)
            {
                var a = p + new Vector2(labelW + i * (cell + 4 * S), line / 2 - 4 * S);
                dl.AddRectFilled(a, a + new Vector2(cell, 8 * S), (part.Value * 5 >= i + 0.5 ? c : Theme.Surface3).U32(), 2 * S);
            }
            ImGui.Dummy(new Vector2(w, line + 3 * S));
            Tip(part.Tip);
        }
        var bad = r.Reasons.FirstOrDefault(x => !x.Good);
        if (bad != null) { Gap(2); Notice(bad.Text, Theme.Warning); }
    }

    // ---------- para onde vai o gil ----------
    void DrawWhereGilGoes(GilReport rep)
    {
        var r = rep.Result;
        double price = r.ExpectedPrice, net = r.UnitProfit + r.UnitCost, tax = Math.Max(0, price - net);
        Title(T("Where the gil of each sale goes", "Para onde vai o gil de cada venda"), T("The price is the smallest between 1 gil below the cheapest offer, the 7-day median and the 3-day median.", "O preço é o menor entre 1 gil abaixo da oferta mais barata, a mediana de 7 dias e a de 3 dias."));
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var head = T("Usual price", "Preço provável");
        var ph = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        float pw;
        using (Plugin.Fonts.Display.Push()) { var t = price.ToString("N0"); pw = ImGui.CalcTextSize(t).X; dl.AddText(p, Theme.Text.U32(), t); }
        dl.AddText(p + new Vector2(pw + 8 * S, ph - ImGui.GetTextLineHeight() - 4 * S), Theme.TextDim.U32(), head);
        ImGui.Dummy(new Vector2(Avail, ph));
        Tip(T($"Selling now, 1 gil below the cheapest offer: {r.ListPrice:N0}, with {Signed((long)r.UnitProfitNow)} of profit.", $"Vendendo agora, 1 gil abaixo da oferta mais barata: {r.ListPrice:N0}, com {Signed((long)r.UnitProfitNow)} de lucro."));
        var parts = new List<(string, double, Vector4, string)>
        {
            (T("Materials", "Materiais"), r.UnitCost, Theme.Hex(0xB9A58F), T("With the 5% tax on what you buy.", "Já com a taxa de 5% do que você compra.")),
            (T("Tax", "Taxa"), tax, Theme.Hex(0x7F8FA6), T("The Market Board keeps 5% of the sale.", "O Market Board fica com 5% da venda.")),
        };
        parts.Add(r.UnitProfit >= 0 ? (T("Profit", "Lucro"), r.UnitProfit, Theme.Success, T("What is left for you.", "O que sobra para você."))
                                    : (T("Loss", "Prejuízo"), -r.UnitProfit, Theme.Danger, T("The cost is higher than what you receive.", "O custo é maior do que você recebe.")));
        Charts.Parts(parts);

        // quem disputa a venda
        Gap(2);
        if (r.Lowest is { } low)
            Mini(2, r.CompetingSellers == 1 ? T("1 seller near your price", "1 vendedor perto do seu preço") : T($"{r.CompetingSellers} sellers near your price", $"{r.CompetingSellers} vendedores perto do seu preço"), T($"{r.CompetingUnits:N0} for sale, from {low:N0} gil", $"{r.CompetingUnits:N0} à venda, a partir de {low:N0} gil"));
        else Mini(2, T("Nobody is selling it now", "Ninguém está vendendo agora"), T("You set the price.", "Você define o preço."));
        if (r.MyUnits > 0) Mini(32, T($"You have {r.MyUnits:N0} for sale", $"Você tem {r.MyUnits:N0} à venda"), T("Not counted as competition.", "Não contam como concorrência."));
        if (rep.ReadyMade is { } total && total / r.In.Qty is var ready && r.In.Cost > 0 && r.In.CostComplete && ready < r.UnitCost)
            Mini(65, T($"Cheaper ready-made: {ready:N0} each", $"Mais barato pronto: {ready:N0} cada"), T($"Reselling gives {Signed((long)(net - ready))} each. {rep.ReadyMadeWorlds}", $"Revender dá {Signed((long)(net - ready))} em cada. {rep.ReadyMadeWorlds}"));
    }

    static void Mini(uint icon, string title, string sub)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = 34 * S; var line = ImGui.GetTextLineHeight();
        Widgets.DrawGameIcon(dl, icon, p, size, 6, 0.999f);
        var room = Avail - size - 10 * S;
        var y = MathF.Max(0, (size - line * 2) / 2);
        dl.AddText(p + new Vector2(size + 10 * S, y), Theme.Text.U32(), Widgets.Ellipsize(title, room));
        dl.AddText(p + new Vector2(size + 10 * S, y + line), Theme.TextMute.U32(), Widgets.Ellipsize(sub, room));
        ImGui.Dummy(new Vector2(Avail, MathF.Max(size, line * 2)));
        if (ImGui.CalcTextSize(sub).X > room || ImGui.CalcTextSize(title).X > room) Tip($"{title}\n{sub}");
    }

    // ---------- quantidade ----------
    void DrawQuantities(GilReport rep)
    {
        Title(T("How many to make at a time", "Quantos fazer de cada vez"), T("Profit on each unit. Buying materials for more units at once usually makes each one cheaper, but ties up more gil.",
            "Lucro em cada unidade. Comprar material para mais unidades de uma vez costuma baratear cada uma, mas prende mais gil."));
        if (rep.Curve.Count == 0) { Wrap(T("Nothing to compare for this item.", "Nada para comparar neste item."), Theme.TextMute); return; }
        // destaca a quantidade usada na análise, ou a mais próxima
        var hi = Enumerable.Range(0, rep.Curve.Count).MinBy(i => Math.Abs(rep.Curve[i].Qty - rep.Result.In.Qty));
        Charts.Columns("qty", rep.Curve.Select(p => (p.Qty.ToString("N0"), p.UnitProfit, Signed((long)p.UnitProfit),
            T($"{p.Qty:N0} unit(s)\nProfit each: {Signed((long)p.UnitProfit)}\nCost each: {p.UnitCost:N0}\nGil needed: {p.Invested:N0}", $"{p.Qty:N0} unidade(s)\nLucro em cada: {Signed((long)p.UnitProfit)}\nCusto de cada: {p.UnitCost:N0}\nGil necessário: {p.Invested:N0}")
            + (p.Days > 0 ? T($"\nLasts {Days(p.Days)}", $"\nDura {Days(p.Days)}") : ""))).ToList(), 190, hi);
        var at = rep.Curve[hi];
        Numbers((T("units", "unidades"), at.Qty.ToString("N0")), (T("gil needed", "gil necessário"), Short(at.Invested)), (T("lasts", "duram"), at.Days > 0 ? Days(at.Days) : "-"));
    }

    // ---------- materiais ----------
    void DrawCosts(GilReport rep)
    {
        var r = rep.Result;
        var help = (rep.UsedStock ? T("Only what you do not have yet.", "Só o que você ainda não tem.") : T("With the worlds and the trip values set in the Buy tab.", "Com os servidores e o valor de cada viagem definidos na aba Comprar."))
            + (r.Leftover > 0 ? "\n" + T($"{r.Leftover:N0} gil is left over from whole stacks and serves the next purchase, so it is not in the cost of each unit.", $"{r.Leftover:N0} gil são sobras de pilhas inteiras. Elas servem para a próxima compra, então não entram no custo de cada unidade.") : "")
            + (rep.BoughtReady.Count > 0 ? "\n" + T("Bought ready-made because it is cheaper than crafting: ", "Comprados prontos por sair mais barato que craftar: ") + string.Join(", ", rep.BoughtReady.Select(data.Name).Order()) + (rep.Saved > 0 ? T($". Saves {rep.Saved:N0} gil.", $". Economia de {rep.Saved:N0} gil.") : ".") : "");
        Title(T($"Materials for {r.In.Qty:N0}: {Short(r.Invested)} gil", $"Materiais para {r.In.Qty:N0}: {Short(r.Invested)} gil"), help);
        if (rep.Costs.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        var costs = rep.Costs.OrderByDescending(c => c.Missing).ThenByDescending(c => c.Gil).ToList();
        string Tips(CostLine c) => c.Missing ? T($"Needs {c.Needed:N0}, but there is not enough for sale.", $"Precisa de {c.Needed:N0}, mas não há o bastante à venda.")
            : T($"{c.Units:N0} units, {c.Gil:N0} gil", $"{c.Units:N0} unidades, {c.Gil:N0} gil") + $"\n{c.Where}" + (c.Units > c.Needed ? "\n" + T($"You need {c.Needed:N0}; stacks are bought whole.", $"Você precisa de {c.Needed:N0}; a pilha é comprada inteira.") : "");
        // os que pesam no custo viram barras; o resto fica só como ícones
        var sum = Math.Max(1, costs.Sum(c => c.Gil));
        var main = costs.Where((c, i) => i < 8 && (c.Missing || c.Gil >= sum * 0.03 || i < 3)).ToList();
        List<Bar> ToBars(IEnumerable<CostLine> xs) => xs.Select(c => new Bar(data.Icon(c.ItemId), data.Name(c.ItemId), c.Missing ? 0 : c.Gil, c.Missing ? T("not for sale", "sem oferta") : Short(c.Gil), Tips(c), Theme.Hex(0xB9A58F),
            $"{(c.Missing ? c.Needed : c.Units):N0}x" + (rep.BoughtReady.Contains(c.ItemId) ? T(", ready-made", ", pronto") : ""))).ToList();
        if (Avail < 700 * S || main.Count < 4) Charts.Bars("mat", ToBars(main));
        else
        {
            var half = (main.Count + 1) / 2;
            // as duas colunas usam a mesma escala
            var bars = ToBars(main);
            var top = bars.Max(b => b.Value);
            if (ImGui.BeginTable("##matcols", 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.PadOuterX))
            {
                ImGui.TableNextColumn(); Charts.Bars("matA", bars.Take(half).ToList(), 34, false, top);
                ImGui.TableNextColumn(); Charts.Bars("matB", bars.Skip(half).ToList(), 34, false, top);
                ImGui.EndTable();
            }
        }
        var rest = costs.Except(main).ToList();
        if (rest.Count == 0) return;
        Gap(4);
        Art.Mosaic("rest", rest.Select(c => new Tile(data.Icon(c.ItemId), data.Name(c.ItemId), Short(c.Units), Tips(c), c.Missing ? Theme.Danger : null)).ToList(), 42);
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

    // ===================== caçador =====================
    static string HuntText => T("Find opportunities", "Procurar oportunidades");
    List<Act> HuntActs()
    {
        if (service.Hunting) return new() { new Act("stopHunt", T("Stop", "Parar"), ButtonKind.Danger, () => service.Cancel()) };
        bool nothing = gil.JobMask == 0 && !gil.Workshop;
        return new()
        {
            new Act("hunt", HuntText, ButtonKind.Primary, () => service.Hunt(gil.JobMask, gil.MinLevel, gil.Budget, gil.Workshop), service.Busy || nothing || !buyer.HomeReady,
                nothing ? T("Choose at least one job.", "Escolha pelo menos um job.") : T("Takes a minute or two.", "Leva um ou dois minutos.")),
        };
    }

    void HuntOptions()
    {
        Title(T("Limits", "Limites"));
        int min = gil.MinLevel, budget = gil.Budget;
        if (IntField(T("Minimum recipe level", "Nível mínimo da receita"), ref min, 1, 10, Avail)) { gil.MinLevel = Math.Clamp(min, 1, 100); save(); }
        if (IntField(T("Most gil per purchase (0 = no limit)", "Máximo de gil por compra (0 = sem limite)"), ref budget, 10_000, 100_000, Avail, T("How much you accept to spend on materials at a time.", "Quanto você aceita gastar em materiais de cada vez."))) { gil.Budget = Math.Max(0, budget); save(); }
    }

    void HuntWhere()
    {
            using (ImRaii.Disabled(service.Busy))
            {
                Title(T("Where to look", "Onde procurar"));
                int mask = gil.JobMask;
                if (JobPicker("hj", ref mask, GameData.JobAbbr, GameData.JobIcon, false, 48)) { gil.JobMask = mask; save(); }
                var label = T("Company workshop", "Workshop da FC");
                SameLineIf(ImGui.CalcTextSize(label).X + 40 * S, 18 * S);
                if (Avail > 0 && ImGui.GetCursorPosX() > 60 * S) ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 15 * S);
                var ws = gil.Workshop;
                if (Widgets.Toggle("ws", label, ref ws, T("Submersible and airship parts, house walls and so on.", "Peças de submarino e de dirigível, paredes de casa etc."))) { gil.Workshop = ws; save(); }
            }
    }

    void DrawHunt(bool wide)
    {
        if (HomeMissing()) return;
        // na janela larga, "onde procurar" fica no painel ao lado
        if (!wide) Panel("##where", HuntWhere);
        DrawBusy();
        DrawRanking();
    }

    void DrawRanking()
    {
        if (service.Reports.Count == 0) return;
        var ranked = service.Ranked.ToList();
        void Open(GilReport r) { service.Current = r; mode = Mode.Analyze; }

        // pódio: os três melhores
        var top = ranked.Take(3).ToList();
        Panels("##podium", 460, top.Select((r, i) => (1f, (Action)(() => { if (DrawPodium(r, i)) Open(r); }))).ToArray());
        var rest = ranked.Skip(3).ToList();
        if (rest.Count > 0)
            Panel("##rank", () =>
            {
                Title(T("The others, by gil per day", "Os outros, por gil por dia"), T("Income per day selling all the time. Click an item to see the analysis.", "Renda por dia vendendo sempre. Clique num item para ver a análise."));
                var hit = Charts.Bars("rk", rest.Select(r => new Bar(data.Icon(r.ItemId), Name(r), Math.Max(0, r.Result.GilPerDay), Signed((long)r.Result.GilPerDay), RankTip(r), VerdictText(r.Result.Verdict).Color,
                    T($"{PerDay(r.CraftsPerDay)} crafts/day", $"{PerDay(r.CraftsPerDay)} crafts/dia"))).ToList(), 36);
                if (hit >= 0) Open(rest[hit]);
            });
        if (Widgets.Button("clearRk", null, T("Clear", "Limpar"), ButtonKind.Ghost, 0, null, service.Busy)) { service.Reports.Clear(); service.Current = null; }
    }

    string RankTip(GilReport r) => VerdictText(r.Result.Verdict).Text + $"\n{Signed((long)r.Result.UnitProfit)} " + T("profit each", "de lucro em cada") + $"\n{PerDay(r.Result.YourPerDay)} " + T("sold per day", "vendidos por dia")
        + $"\n{PerDay(r.CraftsPerDay)} " + T("crafts per day", "crafts por dia") + "\n" + T("Safety: ", "Segurança: ") + $"{r.Result.Safety}/100";

    bool DrawPodium(GilReport rep, int place)
    {
        var r = rep.Result;
        var medal = new[] { Theme.Hex(0xE9C46A), Theme.Hex(0xC9CED6), Theme.Hex(0xCB8E5E) }[place];
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = Avail;
        var line = ImGui.GetTextLineHeight();
        var icon = 76 * S;
        var hugeH = Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y;
        var h = icon + 10 * S + line * 2 + hugeH + line + 8 * S;
        var clicked = ImGui.InvisibleButton("##pod", new Vector2(w, h));
        var hovered = ImGui.IsItemHovered();
        var cx = pos.X + w / 2;
        Art.DrawTile(dl, new Vector2(cx - icon / 2, pos.Y), icon, new Tile(data.Icon(rep.ItemId), "", Mark: medal), hovered);
        var c = new Vector2(cx - icon / 2, pos.Y + 4 * S);
        dl.AddCircleFilled(c, 14 * S, medal.U32());
        using (Plugin.Fonts.Section.Push()) { var n = (place + 1).ToString(); dl.AddText(c - ImGui.CalcTextSize(n) / 2, Theme.Hex(0x1A1408).U32(), n); }
        // segurança como anel, no canto do ícone
        var g = new Vector2(cx + icon / 2 + 24 * S, pos.Y + icon / 2);
        if (w > icon + 100 * S)
        {
            var col = SafetyText(r.Level).Color;
            dl.AddCircle(g, 16 * S, Theme.Surface3.U32(), 32, 4 * S);
            dl.PathArcTo(g, 16 * S, -MathF.PI / 2, -MathF.PI / 2 + MathF.PI * 2 * r.Safety / 100f, 32);
            dl.PathStroke(col.U32(), ImDrawFlags.None, 4 * S);
            var n = r.Safety.ToString(); dl.AddText(g - ImGui.CalcTextSize(n) / 2, Theme.Text.U32(), n);
        }
        var y = pos.Y + icon + 10 * S;
        void Center(string t, Vector4 col, ref float at) { t = Widgets.Ellipsize(t, w); dl.AddText(new Vector2(cx - ImGui.CalcTextSize(t).X / 2, at), col.U32(), t); at += line; }
        Center(Name(rep), Theme.Text, ref y);
        using (Plugin.Fonts.Huge.Push()) { var t = Signed((long)r.GilPerDay); dl.AddText(new Vector2(cx - ImGui.CalcTextSize(t).X / 2, y), GilColor((long)r.GilPerDay).U32(), t); }
        y += hugeH;
        Center(T("gil per day", "gil por dia"), Theme.TextDim, ref y);
        y += 4 * S;
        Center(T($"{PerDay(rep.CraftsPerDay)} crafts per day", $"{PerDay(rep.CraftsPerDay)} crafts por dia"), Theme.TextMute, ref y);
        if (hovered) Art.ItemTip(data.Icon(rep.ItemId), Name(rep), RankTip(rep));
        return clicked;
    }

    // ===================== minhas vendas =====================
    SaleRecord? selling; int sellQty = 1, sellGil;

    void DrawHistory()
    {
        var all = history.Mine;
        if (all.Count == 0)
        {
            Panel("##hnone", () =>
            {
                Title(T("No sales followed yet", "Nenhuma venda acompanhada ainda"));
                Mini(63, T("Choose \"Make this item\" on an analysis", "Escolha \"Fazer este item\" numa análise"), T("Your retainers' sales show up here by themselves.", "As vendas dos seus retainers aparecem aqui sozinhas."));
                if (Widgets.Button("goAn", null, T("Analyze an item", "Analisar um item"), ButtonKind.Primary)) mode = Mode.Analyze;
            });
            return;
        }
        var sold = all.Where(r => r.Sold > 0).ToList();
        long real = sold.Sum(r => r.ProfitSoFar), predicted = sold.Sum(r => r.PredictedSoFar);
        Panels("##hsum", 560,
            (1, () =>
            {
                Title(T("Real profit", "Lucro real"), T("On what was already sold.", "Do que já vendeu."));
                Widgets.FontText(Plugin.Fonts.Huge, Signed(real), GilColor(real));
                Widgets.Dim(T($"forecast: {Signed(predicted)}", $"previsto: {Signed(predicted)}"));
            }),
            (1, () =>
            {
                Title(T("Gil received", "Gil recebido"));
                Widgets.FontText(Plugin.Fonts.Huge, Short(all.Sum(r => r.Revenue)), Theme.Text);
                Widgets.Dim(T($"{all.Count(r => !r.Finished):N0} item(s) still to sell", $"{all.Count(r => !r.Finished):N0} item(ns) ainda por vender"));
            }));
        for (int i = 0; i < all.Count; i++) { var r = all[i]; Panel($"##rec{r.ItemId}{r.At.Ticks}", () => DrawRecord(r)); }
    }

    void DrawRecord(SaleRecord r)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = Avail; var line = ImGui.GetTextLineHeight();
        var icon = 64 * S;
        Art.DrawTile(dl, pos, icon, new Tile(data.Icon(r.ItemId), "", $"{r.Sold:N0}/{r.Qty:N0}", Bar: r.Qty <= 0 ? 0 : (float)r.Sold / r.Qty));
        var x = icon + 16 * S;
        dl.AddText(pos + new Vector2(x, 0), Theme.Text.U32(), Widgets.Ellipsize(data.Name(r.ItemId) + (r.Hq ? " HQ" : ""), w - x - 60 * S));
        var date = r.At.ToLocalTime().ToString("dd/MM");
        dl.AddText(pos + new Vector2(w - ImGui.CalcTextSize(date).X, 0), Theme.TextMute.U32(), date);

        // previsto e real na mesma escala
        var days = ((r.LastSale ?? r.At) - (r.MadeAt ?? r.At)).TotalDays;
        var rows = new (string Name, long Value, Vector4 Color)[] { (T("Forecast", "Previsto"), r.PredictedProfit, Theme.TextMute), (r.Finished ? "Real" : T("So far", "Até agora"), r.ProfitSoFar, r.ProfitSoFar < 0 ? Theme.Danger : Theme.Success) };
        var top = Math.Max(1, rows.Max(v => Math.Abs(v.Value)));
        var nameW = rows.Max(v => ImGui.CalcTextSize(v.Name).X) + 12 * S;
        var valueW = rows.Max(v => ImGui.CalcTextSize(Signed(v.Value)).X) + 10 * S;
        for (int i = 0; i < 2; i++)
        {
            var p = pos + new Vector2(x, line + 6 * S + i * (line + 4 * S));
            dl.AddText(p, Theme.TextDim.U32(), rows[i].Name);
            var full = w - x - nameW - valueW;
            var bw = MathF.Max(2 * S, (float)Math.Abs(rows[i].Value) / top * full);
            dl.AddRectFilled(p + new Vector2(nameW, line / 2 - 5 * S), p + new Vector2(nameW + bw, line / 2 + 5 * S), rows[i].Color.U32(), 3 * S);
            var t = r.Sold == 0 && i == 1 ? "-" : Signed(rows[i].Value);
            dl.AddText(p + new Vector2(nameW + full + valueW - ImGui.CalcTextSize(t).X, 0), Theme.Text.U32(), t);
        }
        ImGui.Dummy(new Vector2(w, MathF.Max(icon, line * 3 + 14 * S)));
        Tip(T($"Cost: {r.Cost:N0}", $"Custo: {r.Cost:N0}") + (r.CostIsReal ? T(" (spent)", " (gasto)") : T(" (estimate)", " (estimado)")) + "\n" + T($"Forecast to sell in {Days(r.PredictedDays)}", $"Previsão de vender em {Days(r.PredictedDays)}")
            + (r.Sold > 0 ? T($"\nSelling for {Days(days)}", $"\nVendendo há {Days(days)}") + T($"\nForecast for what was sold: {Signed(r.PredictedSoFar)}", $"\nPrevisto para o que já vendeu: {Signed(r.PredictedSoFar)}") : r.MadeAt == null ? T("\nNot crafted yet.", "\nAinda não craftado.") : ""));

        if (selling == r)
        {
            ImGui.AlignTextToFramePadding(); Widgets.Dim(T("Units", "Unidades")); ImGui.SameLine(0, 8 * S);
            Widgets.Stepper("sq", ref sellQty, 1, Math.Max(1, r.Qty - r.Sold), 120 * S);
            IntField(T("Gil received in total", "Gil recebido no total"), ref sellGil, 1000, 10_000, 170 * S, T("What you received, after the tax.", "O que você recebeu, já sem a taxa."));
            if (Widgets.Button("okSale", null, T("Save", "Salvar"), ButtonKind.Primary, 0, null, sellGil <= 0)) { history.AddSale(r, sellQty, sellGil); selling = null; }
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("noSale", null, T("Cancel", "Cancelar"), ButtonKind.Ghost)) selling = null;
            return;
        }
        if (!r.Finished)
        {
            if (Widgets.Button("addSale", null, T("Add sale", "Adicionar venda"), ButtonKind.Secondary, 0, T("For sales made while you were offline. The others are added by themselves.", "Para vendas feitas com você offline. As outras entram sozinhas."))) { selling = r; sellQty = 1; sellGil = 0; }
            ImGui.SameLine(0, 8 * S);
        }
        if (Widgets.Button("delRec", null, T("Remove", "Remover"), ButtonKind.Ghost, 0, T("Hold Ctrl and click to remove.", "Segure Ctrl e clique para remover.")) && ImGui.GetIO().KeyCtrl) history.Remove(r);
    }
}
