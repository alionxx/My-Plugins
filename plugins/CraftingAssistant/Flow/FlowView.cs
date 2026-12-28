using System.Numerics;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Planning;
using CraftingAssistant.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using static CraftingAssistant.UI.Kit;

namespace CraftingAssistant.Flow;

/// <summary>Aba Fazer tudo: escolher os produtos, calcular etapa por etapa e rodar a compra e o craft em sequência.</summary>
public sealed class FlowView
{
    readonly FlowEngine flow; readonly PlannerModule planner;
    readonly AutoBuyer buyer; readonly BuyerView buyerView; readonly Runner runner;
    readonly Crafting.Data.GameData data; readonly StockTracker stock; readonly CrafterConfig cfg;

    /// <summary>Troca a aba da janela (definido pela MainWindow).</summary>
    public Action<Tab> OpenTab { get; set; } = _ => { };

    static float S => Theme.Scale;

    public FlowView(FlowEngine flow, PlannerModule planner, AutoBuyer buyer, BuyerView buyerView, Runner runner,
                    Crafting.Data.GameData data, StockTracker stock, CrafterConfig cfg)
    {
        this.flow = flow; this.planner = planner; this.buyer = buyer; this.buyerView = buyerView; this.runner = runner;
        this.data = data; this.stock = stock; this.cfg = cfg;
    }

    CraftList List => planner.View.CurrentList;
    bool Busy => flow.Running || flow.Phase == FlowPhase.Calculating;
    static string Gil(long g) => g >= 1_000_000 ? $"{g / 1_000_000.0:0.##}M" : g >= 10_000 ? $"{g / 1000.0:0.#}k" : g.ToString("N0");

    // o que, se mudar, invalida o cálculo
    string Signature() => string.Join(",", List.Entries.Select(e => $"{e.ItemId}:{e.Quantity}:{(int)e.Kind}")) + $"|{cfg.UseFinalsFromStock}|{cfg.UseIntermediatesFromStock}|{cfg.BuyIntermediates}";
    bool Stale => flow.Phase is FlowPhase.Ready or FlowPhase.Done or FlowPhase.Stopped && flow.Signature != Signature();

    // ===================== layout =====================
    Stage? picked; FlowPhase lastPhase;

    public void Draw()
    {
        if (flow.Phase != lastPhase) { lastPhase = flow.Phase; picked = null; }   // mudou de fase: volta a acompanhar a etapa atual
        int none = 0;
        Cover("flow", T("Do it all", "Fazer tudo"), StatusText(), Array.Empty<(FontAwesomeIcon, string, string?, Vector4)>(), ref none);
        Desk("##flow", () =>
        {
            // embaixo dos produtos: os avisos somem quando a lista muda, e os cartões não podem pular sob o mouse
            DrawProducts();
            Gap(8);
            DrawNotices();
            Gap(6);
            Panel("##journey", DrawJourney);
            // antes do cálculo: o que a lista usa
            if (!Busy && (flow.Phase == FlowPhase.Idle || Stale)) planner.View.DrawNeeds(List);
        }, Acts(), DrawInfo, DrawOptions);
    }

    string StatusText()
    {
        if (Stale) return T("The list changed: calculate again.", "A lista mudou: calcule de novo.");
        if (flow.Paused) return T("Paused", "Pausado");
        return flow.Phase switch
        {
            FlowPhase.Idle => T("From the list to the finished item.", "Da lista ao item pronto."),
            FlowPhase.Ready => T("Everything calculated. Check it and start.", "Tudo calculado. Confira e comece."),
            FlowPhase.Buying when buyer.CurrentLabel != "" => buyer.CurrentLabel,
            FlowPhase.Crafting when runner.CurrentLabel != "" => runner.CurrentLabel,
            FlowPhase.Done => T("Done!", "Concluído!"),
            FlowPhase.Stopped => T("Needs your attention.", "Precisa de você."),
            _ => flow.Message,
        };
    }

    // ===================== ações =====================
    string CalcText => flow.Phase == FlowPhase.Calculating ? T("Calculating...", "Calculando...") : flow.Phase == FlowPhase.Idle ? T("Calculate steps", "Calcular etapas") : T("Calculate again", "Calcular de novo");
    string StartText => flow.Dry ? T("Start simulation", "Iniciar simulação")
        : flow.ToBuy.Count > 0 ? T($"Buy and craft (~{Gil(flow.TotalGil)})", $"Comprar e craftar (~{Gil(flow.TotalGil)})") : T("Craft", "Craftar");
    bool CanStart => flow.Phase == FlowPhase.Ready && !Stale;

    List<Act> Acts()
    {
        var acts = new List<Act>();
        if (flow.Running) return acts;
        if (!buyerView.HomeReady)
        {
            acts.Add(new Act("goBuy", T("Choose world", "Escolher mundo"), ButtonKind.Primary, () => OpenTab(Tab.Buy)));
            return acts;
        }
        if (CanStart)
        {
            var why = flow.Blocker();
            acts.Add(new Act("start", StartText, ButtonKind.Primary, () => flow.Start(), why != null, why));
        }
        // depois de calculado, o botão principal passa a ser o de iniciar
        acts.Add(new Act("calc", CalcText, CanStart ? ButtonKind.Secondary : ButtonKind.Primary,
            () => flow.Calculate(List.Entries.Select(e => new CraftEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = (Crafting.EntryKind)(int)e.Kind }).ToList(), Signature()),
            flow.Phase == FlowPhase.Calculating || flow.OthersBusy || List.Entries.Count == 0,
            flow.OthersBusy ? T("Wait for the current purchase or craft to finish.", "Espere a compra ou o craft atual terminar.") : null));
        return acts;
    }

    // resumo do painel: antes, o que o botão faz; depois, o preço e o tamanho do trabalho; rodando, o andamento
    void DrawInfo()
    {
        if (flow.Running)
        {
            var (got, need) = BuyProgress();
            var buying = flow.Phase == FlowPhase.Buying;
            var part = buying ? need == 0 ? 0 : (float)got / need : runner.TotalCrafts == 0 ? 0 : (float)runner.CraftsFinished / runner.TotalCrafts;
            Title(buying ? T("Buying", "Comprando") : T("Crafting", "Craftando"));
            BigGauge(part, flow.Paused ? Theme.Warning : Theme.Accent, $"{part * 100:0}%", buying ? $"{Gil(got)}/{Gil(need)}" : $"{Gil(runner.CraftsFinished)}/{Gil(runner.TotalCrafts)}");
            Gap(2);
            var left = flow.Remaining();
            Widgets.FontText(Plugin.Fonts.Title, T($"~{About(left)} left", $"restam ~{About(left)}"), Theme.Text);
            Tip(TimeSource);
            Wrap(T("Everything ends ", "Tudo termina ") + EndsAt(left), Theme.TextDim);
            return;
        }
        if (flow.Plan is not { } p || flow.Phase == FlowPhase.Calculating || Stale)
        {
            var count = List.Entries.Count;
            Widgets.FontText(Plugin.Fonts.Title, flow.Phase == FlowPhase.Calculating ? T("Calculating...", "Calculando...") : count == 0 ? T("Choose what to craft", "Escolha o que craftar")
                : Stale ? T("The list changed", "A lista mudou") : T($"{count} product(s)", count == 1 ? "1 produto" : $"{count} produtos"), Theme.Text);
            Wrap(T("Calculates materials, price and steps. Nothing is bought yet.", "Calcula materiais, preço e etapas. Nada é comprado ainda."), Theme.TextDim);
            return;
        }
        Widgets.FontText(Plugin.Fonts.Huge, Gil(flow.TotalGil), Theme.Text);
        Widgets.Dim(T("gil, with the 5% tax", "gil, já com a taxa de 5%"));
        Gap(4);
        DrawTime();
        Facts(122, (32, flow.ToBuy.Count.ToString(), T("to buy", "a comprar")), (47, p.Batches.Count.ToString(), T("steps", "etapas")),
            (95, Gil(p.Batches.Sum(b => b.TotalCrafts)), "crafts"), (65, (flow.Route?.Stops.Count ?? 0).ToString(), T("worlds", "servidores")));
    }

    // quanto vai levar, somando tudo
    void DrawTime()
    {
        var (buy, craft) = flow.Forecast();
        var total = (buy?.Total ?? 0) + (craft?.Total ?? 0);
        if (total <= 0) return;
        Widgets.FontText(Plugin.Fonts.Title, "~" + About(total), Theme.Text);
        Tip(TimeSource);
        Wrap(T("Ends ", "Termina ") + EndsAt(TimeSpan.FromSeconds(total)), Theme.TextDim);
        Gap(4);
    }

    // para onde o tempo vai
    void DrawTimeParts()
    {
        if (!CanStart) return;
        var (buy, craft) = flow.Forecast();
        if (buy == null && craft == null) return;
        Title(T("Where the time goes", "Para onde vai o tempo"), TimeSource);
        void Part(string name, double seconds)
        {
            if (seconds <= 0) return;
            var time = About(seconds);
            Widgets.Muted(name);
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Avail - ImGui.CalcTextSize(time).X));
            Widgets.Dim(time);
        }
        Part(T("Traveling", "Viagens"), buy?.Travel ?? 0);
        Part(T("Buying", "Compras"), buy?.Buy ?? 0);
        Part("Retainers", (buy?.Retainers ?? 0) + (craft?.Bells ?? 0));
        Part("Craft", craft?.Crafts ?? 0);
        Gap(6);
    }

    void DrawOptions()
    {
        DrawTimeParts();
        using (ImRaii.Disabled(Busy))
        {
            Title(T("What I already have", "O que já tenho"));
            var f = cfg.UseFinalsFromStock;
            if (Widgets.Toggle("fin", T("Count products I already have", "Descontar produtos que já tenho"), ref f)) cfg.UseFinalsFromStock = f;
            var n = cfg.UseIntermediatesFromStock;
            if (Widgets.Toggle("int", T("Use intermediates I already have", "Usar intermediários que já tenho"), ref n)) cfg.UseIntermediatesFromStock = n;
            Gap(4);
            Title(T("Buying", "Compra"));
            var c = cfg.BuyIntermediates;
            if (Widgets.Toggle("cmp", T("Buy ready-made when cheaper", "Comprar pronto se for mais barato"), ref c,
                    T("Compares buying each sub-component with crafting it. Bought ones may be NQ, which lowers the starting quality of HQ crafts.", "Compara comprar cada sub-componente com craftá-lo. Os comprados podem vir NQ, o que reduz a qualidade inicial de crafts HQ."))) cfg.BuyIntermediates = c;
            var dry = flow.Dry;
            if (Widgets.Toggle("dry", T("Simulation (does not buy or craft)", "Simulação (não compra nem crafta)"), ref dry,
                    T("Travels the route and goes through the crafting steps without spending anything.", "Percorre a rota e passa pelas etapas de craft sem gastar nada."))) flow.Dry = dry;
        }
        Gap(2);
        Wrap(T("Buying from ", "Comprando a partir de ") + buyerView.HomeLabel, Theme.TextMute);
        Tip(T("World, limits and data centers are set in the Buy tab.", "Mundo, limites e data centers são definidos na aba Comprar."));
    }

    void DrawNotices()
    {
        var any = false;
        void Show(string text, Vector4 color) { Notice(text, color); any = true; }
        if (flow.Phase == FlowPhase.Stopped && !Stale) Show(flow.Message, Theme.Warning);
        if (CanStart)
        {
            var gil = StockTracker.Gil();
            if (flow.Blocker() is { } why) Show(why, Theme.Danger);
            if (gil > 0 && flow.TotalGil > gil)
                Show(T($"You have {gil:N0} gil and the purchase needs about {flow.TotalGil:N0}.", $"Você tem {gil:N0} gil e a compra precisa de cerca de {flow.TotalGil:N0}."), Theme.Danger);
            if (flow.Route?.Skipped.Count > 0)
                Show(T($"{flow.Route.Skipped.Count} item(s) outside the route. The purchase tries them again at the end; if any is still missing, it stops before crafting.",
                       $"{flow.Route.Skipped.Count} item(ns) fora da rota. A compra tenta de novo no fim; se ainda faltar algum, para antes de craftar."), Theme.Warning);
        }
        if (stock.Retainers.Count == 0)
            Show(T("No retainer read yet: only your inventory counts. Open each one at the bell once.", "Nenhum retainer lido ainda: só o inventário conta. Abra cada um no sino uma vez."), Theme.Warning);
        if (any) Gap(6);
    }

    // ===================== o que craftar =====================
    void DrawProducts()
    {
        using var off = ImRaii.Disabled(Busy);
        var lists = planner.Config.Lists;
        ImGui.SetNextItemWidth(MathF.Min(280 * S, Avail));
        if (ImGui.BeginCombo("##list", Planning.Loc.ListName(List.Name)))
        {
            for (int i = 0; i < lists.Count; i++)
                if (ImGui.Selectable($"{Planning.Loc.ListName(lists[i].Name)}  ({lists[i].Entries.Count})##l{i}", i == planner.Config.SelectedList))
                {
                    planner.Config.SelectedList = i;
                    planner.Config.Save();
                }
            ImGui.EndCombo();
        }
        Tip(T("Same lists as the Plan tab.", "As mesmas listas da aba Planejar."));
        Gap(2);
        var list = List;
        CraftListEntry? gone = null;
        Shelf("prod", list.Entries.Select(e => new Product(data.Icon(e.ItemId), data.Name(e.ItemId), e.Kind == Planning.EntryKind.Workshop ? "Workshop" : data.JobOf(e.ItemId), e.Quantity, Done: flow.Phase == FlowPhase.Done && !Stale)).ToList(), 9999,
            (i, q) => { list.Entries[i].Quantity = q; planner.View.MarkChanged(); },
            i => gone = list.Entries[i],
            () => planner.AddItemWindow.IsOpen = true, T("Add item", "Adicionar item"));
        if (gone != null) { list.Entries.Remove(gone); planner.View.MarkChanged(); }
    }

    // ===================== a jornada =====================
    (uint Icon, string Name, string Value, string Hint) Node(Stage s) => s switch
    {
        Stage.Materials => (32, T("Materials", "Materiais"), flow.Plan == null ? "" : flow.ToBuy.Count == 0 ? T("all here", "tudo aqui") : T($"{flow.ToBuy.Count} missing", $"faltam {flow.ToBuy.Count}"),
            T("Finds out what is missing in your inventory and retainers.", "Descobre o que falta no seu inventário e nos retainers.")),
        Stage.Price => (63, T("Price", "Preço"), flow.Route != null ? Gil(flow.TotalGil) : flow.Plan != null && flow.ToBuy.Count == 0 ? "0" : "",
            T("Finds the cheapest route through the worlds.", "Acha a rota mais barata entre os servidores.")),
        Stage.Steps => (47, T("Steps", "Etapas"), flow.Plan is { } p ? T($"{p.Batches.Count} step(s)", $"{p.Batches.Count} etapa(s)") : "",
            T("Splits the crafts into steps that fit your inventory.", "Divide os crafts em etapas que cabem no seu inventário.")),
        Stage.Buy => (2, T("Buy", "Comprar"), BuyProgress() is var (got, need) && need > 0 && flow[Stage.Buy] != StageState.Waiting ? $"{100.0 * got / need:0}%" : flow.Phase == FlowPhase.Ready && flow.Forecast().Buy is { } bt ? "~" + About(bt.Total) : "",
            T("Travels and buys everything by itself.", "Viaja e compra tudo sozinho.")),
        _ => (95, T("Craft", "Craftar"), flow.Phase == FlowPhase.Ready && flow.Forecast().Craft is { } ct ? "~" + About(ct.Total) : flow.Plan is { } p ? $"{p.Batches.Sum(b => b.TotalCrafts):N0} crafts" : "",
            T("Takes the materials from the retainers and crafts with Artisan.", "Tira os materiais dos retainers e crafta com o Artisan.")),
    };

    (int Got, int Need) BuyProgress()
    {
        var progs = buyer.Progress.Values;
        return (progs.Sum(p => Math.Min(p.Bought, p.Need)), progs.Sum(p => p.Need));
    }

    // a etapa que merece atenção agora
    Stage Current()
    {
        foreach (var s in Enum.GetValues<Stage>()) if (flow[s] is StageState.Working or StageState.Failed) return s;
        foreach (var s in Enum.GetValues<Stage>()) if (flow[s] is StageState.Attention) return s;
        return flow.Phase == FlowPhase.Done ? Stage.Craft : flow.ToBuy.Count > 0 ? Stage.Price : Stage.Steps;
    }

    static (string Text, Vector4 Color) StateText(StageState st, bool paused) => st switch
    {
        StageState.Working => paused ? (T("paused", "pausado"), Theme.Warning) : (T("working", "em andamento"), Theme.Accent),
        StageState.Done => (T("done", "concluído"), Theme.Success),
        StageState.Attention => (T("check", "confira"), Theme.Warning),
        StageState.Failed => (T("failed", "falhou"), Theme.Danger),
        _ => (T("waiting", "aguardando"), Theme.TextMute),
    };

    void DrawJourney()
    {
        var idle = flow.Phase == FlowPhase.Idle;
        var show = idle ? (Stage?)null : picked ?? Current();
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = Avail; var line = ImGui.GetTextLineHeight();
        var stages = Enum.GetValues<Stage>();
        var slot = w / stages.Length;
        var icon = MathF.Min((idle ? 84 : 68) * S, slot - 14 * S);
        // antes de calcular, cada passo explica o que faz
        var hints = stages.Select(s => idle && slot > 120 * S ? Widgets.WrapLines(Node(s).Hint, slot - 24 * S) : new List<string>()).ToArray();
        var top = 8 * S;
        var h = top + icon + 10 * S + line * (hints.Max(l => l.Count) + 2) + 12 * S;
        var midY = start.Y + top + icon / 2;

        // o caminho: fica colorido até onde já chegou
        for (int i = 1; i < stages.Length; i++)
        {
            var a = new Vector2(start.X + slot * (i - 0.5f) + icon / 2 + 8 * S, midY);
            var b = new Vector2(start.X + slot * (i + 0.5f) - icon / 2 - 8 * S, midY);
            if (b.X <= a.X) continue;
            var reached = flow[stages[i - 1]] is StageState.Done or StageState.Attention;
            for (var x = a.X; x < b.X; x += 10 * S)
                dl.AddCircleFilled(new Vector2(MathF.Min(x, b.X), midY), 2.2f * S, (reached ? Theme.Success : Theme.Surface3.Mix(Vector4.One, 0.1f)).U32());
        }

        for (int i = 0; i < stages.Length; i++)
        {
            var s = stages[i];
            var st = flow[s];
            var (iconId, name, value, hint) = Node(s);
            var (stateText, col) = StateText(st, flow.Paused);
            var cx = start.X + slot * (i + 0.5f);
            ImGui.SetCursorScreenPos(new Vector2(start.X + slot * i, start.Y));
            if (ImGui.InvisibleButton($"##node{i}", new Vector2(slot, h)) && !idle) picked = s;
            var hovered = ImGui.IsItemHovered();
            var active = show == s;
            if (active) dl.AddRectFilled(new Vector2(cx - slot / 2 + 3 * S, start.Y), new Vector2(cx + slot / 2 - 3 * S, start.Y + h + 6 * S), Theme.Surface3.Alpha(0.6f).U32(), 8 * S, ImDrawFlags.RoundCornersTop);
            var p = new Vector2(cx - icon / 2, start.Y + top);
            Widgets.DrawGameIcon(dl, iconId, p, icon, 14, st == StageState.Waiting && !idle ? 0.40f : 0.999f);
            if (st != StageState.Waiting) dl.AddRect(p - new Vector2(3 * S), p + new Vector2(icon + 3 * S), col.U32(), 16 * S, ImDrawFlags.None, 2.5f * S);
            if (st is StageState.Done or StageState.Attention or StageState.Failed)
            {
                var c = p + new Vector2(icon, 0);
                dl.AddCircleFilled(c, 10 * S, col.U32());
                Widgets.DrawIconCentered(dl, c, st == StageState.Done ? FontAwesomeIcon.Check : st == StageState.Failed ? FontAwesomeIcon.Times : FontAwesomeIcon.Exclamation, Theme.Hex(0x14100E));
            }
            void Center(string t, float y, Vector4 color) { t = Widgets.Ellipsize(t, slot - 4 * S); dl.AddText(new Vector2(cx - ImGui.CalcTextSize(t).X / 2, y), color.U32(), t); }
            var ty = p.Y + icon + 10 * S;
            Center(name, ty, st == StageState.Waiting && !idle && !hovered ? Theme.TextDim : Theme.Text);
            if (hints[i].Count > 0) for (var k = 0; k < hints[i].Count; k++) Center(hints[i][k], ty + line * (k + 1) + 4 * S, Theme.TextDim);
            else Center(value != "" ? value : idle ? $"{i + 1}" : stateText, ty + line, value != "" && st == StageState.Working ? Theme.Accent : Theme.TextMute);
            if (hovered) Widgets.Tooltip(idle ? hint : $"{name}: {stateText}\n{hint}");
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(w, h));
        if (show is not { } open) return;

        var y0 = ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y + 6 * S;
        dl.AddRectFilled(new Vector2(start.X, y0), new Vector2(start.X + w, y0 + 2 * S), Theme.Surface3.Alpha(0.6f).U32());
        Gap(8);
        if (flow[open] == StageState.Waiting) { Wrap(Node(open).Hint, Theme.TextMute); return; }
        switch (open)
        {
            case Stage.Materials: DrawMaterials(); break;
            case Stage.Price: DrawPrice(); break;
            case Stage.Steps: DrawSteps(); break;
            case Stage.Buy: DrawBuying(); break;
            default: DrawCrafting(); break;
        }
    }

    // ===================== detalhes =====================
    Tile TileOf(uint id, long qty, string tip = "", Vector4? mark = null, bool done = false) => new(data.Icon(id), data.Name(id), Gil(qty), tip, mark, null, done);

    void DrawMaterials()
    {
        if (flow.Plan is not { } p) return;
        long Total(uint id) => p.TotalMaterials.GetValueOrDefault(id) + p.NotCraftable.GetValueOrDefault(id);
        var missing = flow.ToBuy.ToDictionary(n => n.Id, n => n.Qty);
        if (missing.Count > 0)
        {
            Title(T("Missing", "Faltam") + $" ({missing.Count})", flow.Saved > 0 ? T($"Buying some of them ready-made saves about {flow.Saved:N0} gil.", $"Comprar alguns deles prontos economiza cerca de {flow.Saved:N0} gil.") : null);
            Art.Mosaic("miss", flow.ToBuy.Select(n => TileOf(n.Id, n.Qty, T($"Missing {n.Qty:N0} of {Total(n.Id):N0}", $"Faltam {n.Qty:N0} de {Total(n.Id):N0}")
                + (p.Buy.Contains(n.Id) ? "\n" + T("Bought ready-made: cheaper than crafting.", "Comprado pronto: mais barato que craftar.") : ""), p.Buy.Contains(n.Id) ? Theme.Info : null)).ToList(), 52);
            Gap(8);
        }
        var have = p.TotalMaterials.Keys.Concat(p.NotCraftable.Keys).Distinct().Where(id => !missing.ContainsKey(id)).ToList();
        if (have.Count > 0)
        {
            Title(T("You already have", "Você já tem") + $" ({have.Count})");
            Art.Mosaic("have", have.OrderBy(data.Name).Select(id => TileOf(id, Total(id), T($"Needs {Total(id):N0}", $"Precisa de {Total(id):N0}"), done: true)).ToList(), 52);
            Gap(8);
        }
        if (p.AlreadyHave.Count > 0)
        {
            Title(T("Products already done", "Produtos já prontos"));
            Art.Mosaic("ready", p.AlreadyHave.Select(kv => TileOf(kv.Key, kv.Value, done: true)).ToList(), 52);
        }
    }

    void DrawPrice()
    {
        if (flow[Stage.Price] == StageState.Done && flow.ToBuy.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        if (flow.Route is not { } r) { if (flow[Stage.Price] == StageState.Working) Widgets.Muted(flow.Message); return; }

        Widgets.FontText(Plugin.Fonts.Huge, Gil(flow.TotalGil), Theme.Text);
        Tip($"{flow.TotalGil:N0} gil");
        ImGui.SameLine(0, 10 * S);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y * 0.55f);
        Widgets.Dim(T("gil, with the 5% tax", "gil, já com a taxa de 5%"));
        foreach (var (item, reason) in r.Skipped) Notice($"{item.Qty:N0}x {item.Name}: {reason}", Theme.Warning);

        var bought = r.Stops.SelectMany(s => s.Buys).GroupBy(b => b.Item.Id).ToDictionary(g => g.Key, g => g.ToList());
        var lines = flow.ToBuy.Select(n =>
        {
            var npc = r.Vendor.FirstOrDefault(v => v.Item.Id == n.Id);
            var mb = bought.GetValueOrDefault(n.Id);
            long cost = npc != null ? npc.Vendor.Price * n.Qty : mb?.Sum(b => b.Offer.Total) ?? 0;
            long units = npc != null || mb == null ? n.Qty : mb.Sum(b => (long)b.Offer.Qty);
            var where = npc != null ? $"NPC {npc.Vendor.NpcName}" : mb == null ? T("not on the route", "fora da rota") : string.Join(", ", mb.Select(b => b.Offer.World).Distinct());
            var tip = $"{units:N0}x, {cost:N0} gil\n{where}" + (units > n.Qty ? "\n" + T($"You need {n.Qty:N0}; Market Board stacks are bought whole.", $"Você precisa de {n.Qty:N0}; no Market Board a pilha é comprada inteira.") : "");
            return (n.Id, Cost: cost, Units: units, Tip: tip, Off: npc == null && mb == null);
        }).OrderByDescending(l => l.Cost).ToList();

        Gap(4);
        Title(T("What weighs the most", "O que mais pesa"));
        Charts.Bars("cost", lines.Take(5).Select(l => new Bar(data.Icon(l.Id), data.Name(l.Id), l.Cost, l.Off ? "-" : Gil(l.Cost), l.Tip, null, $"{l.Units:N0}x")).ToList());
        if (lines.Count > 5) { Gap(4); Art.Mosaic("costRest", lines.Skip(5).Select(l => TileOf(l.Id, l.Cost, l.Tip, l.Off ? Theme.Warning : null)).ToList(), 44); }

        if (r.Stops.Count + r.Vendor.Count == 0) return;
        Gap(10);
        Title(T("The trip", "A viagem"));
        DrawTrip(r);
    }

    // a viagem em miniatura: uma parada por linha, com o número, o nome e os itens
    void DrawTrip(PlanResult r)
    {
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var stops = new List<(string Name, string Sub, long Gil, List<Tile> Items)>();
        if (r.Vendor.Count > 0)
            stops.Add(("NPC", T("fixed price", "preço fixo"), r.Vendor.Sum(v => (long)v.Vendor.Price * v.Item.Qty), r.Vendor.Select(v => TileOf(v.Item.Id, v.Item.Qty, v.Vendor.NpcName + "\n" + v.Vendor.Place)).ToList()));
        stops.AddRange(r.Stops.Select(s => (s.World, s.Dc, s.Buys.Sum(b => b.Offer.Total), s.Buys.GroupBy(b => b.Item.Id).Select(g => TileOf(g.Key, g.Sum(b => (long)b.Offer.Qty), $"{g.Sum(b => b.Offer.Total):N0} gil")).ToList())));
        var nameW = MathF.Max(110 * S, stops.Max(s => MathF.Max(ImGui.CalcTextSize(s.Name).X, ImGui.CalcTextSize(s.Sub).X)) + 14 * S);
        var tile = 38;
        for (int i = 0; i < stops.Count; i++)
        {
            var s = stops[i];
            var p = ImGui.GetCursorScreenPos();
            var w = Avail;
            var rad = 12 * S;
            var c = p + new Vector2(rad, 19 * S);
            if (i < stops.Count - 1) dl.AddLine(c, c + new Vector2(0, 46 * S), Theme.Surface3.U32(), 2 * S);
            dl.AddCircleFilled(c, rad, Theme.Accent.U32());
            var n = (i + 1).ToString();
            dl.AddText(c - ImGui.CalcTextSize(n) / 2, Theme.AccentText.U32(), n);
            dl.AddText(p + new Vector2(34 * S, 19 * S - line), Theme.Text.U32(), s.Name);
            dl.AddText(p + new Vector2(34 * S, 19 * S), Theme.TextMute.U32(), s.Sub);
            var gil = Gil(s.Gil); var gw = ImGui.CalcTextSize(gil).X;
            dl.AddText(p + new Vector2(w - gw, 19 * S - line / 2), Theme.Text.U32(), gil);
            var room = w - 34 * S - nameW - gw - 12 * S;
            ImGui.SetCursorScreenPos(p + new Vector2(34 * S + nameW, 0));
            Art.Mosaic($"trip{i}", s.Items, tile, Math.Max(1, (int)((room + 6 * S) / ((tile + 6) * S))));
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new Vector2(w, tile * S));
        }
    }

    void DrawSteps()
    {
        if (flow.Plan is not { } p) return;
        if (p.Error != null) { Notice(p.Error, Theme.Danger); return; }
        if (p.Batches.Count == 0) { Widgets.Muted(T("Nothing to craft.", "Nada para craftar.")); return; }
        var time = flow.Forecast().Craft;
        foreach (var b in p.Batches)
        {
            Title(T($"Step {b.Index + 1}", $"Etapa {b.Index + 1}") + $", {b.TotalCrafts:N0} crafts" + (time == null ? "" : $", ~{About(time.Bell[b.Index] + time.Craft[b.Index])}"), T("In crafting order. The highlighted ones are your products. Each step fits your inventory; retainers are used between them.", "Na ordem de craft. Os destacados são os seus produtos. Cada etapa cabe no seu inventário; entre elas o plugin usa os retainers."));
            Art.Mosaic($"st{b.Index}", b.Crafts.Select(c => TileOf(c.ItemId, c.Crafts, T($"{c.Crafts:N0} craft(s)", $"{c.Crafts:N0} craft(s)") + (c.Job >= 0 ? $", {Crafting.Data.GameData.JobAbbr[c.Job]}" : ""), b.Outputs.ContainsKey(c.ItemId) ? Theme.Accent : null)).ToList(), 52);
            Gap(8);
        }
    }

    void DrawBuying()
    {
        if (flow.ToBuy.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        var (got, need) = BuyProgress();
        if (need > 0) Widgets.Progress((float)got / need, Theme.Accent, -1, 10);
        Wrap(T($"{got:N0} of {need:N0} units, {buyer.Progress.Values.Sum(p => p.Spent):N0} gil spent", $"{got:N0} de {need:N0} unidades, {buyer.Progress.Values.Sum(p => p.Spent):N0} gil gastos")
             + (flow.Phase == FlowPhase.Buying && buyer.State != Buying.Step.Idle ? T($", ~{About(buyer.Remaining())} left to buy", $", restam ~{About(buyer.Remaining())} de compra") : ""), Theme.TextDim);
        Art.Mosaic("buying", buyer.Progress.OrderBy(kv => kv.Value.Bought >= kv.Value.Need).Select(kv => new Tile(data.Icon(kv.Key), kv.Value.Name, Gil(kv.Value.Need), $"{kv.Value.Bought:N0}/{kv.Value.Need:N0}" + (kv.Value.Skipped ? "\n" + T("Skipped", "Pulado") : ""), kv.Value.Skipped ? Theme.Danger : null,
            kv.Value.Need == 0 ? 1 : (float)kv.Value.Bought / kv.Value.Need, kv.Value.Bought >= kv.Value.Need, Badge: kv.Value.Skipped ? FontAwesomeIcon.Forward : FontAwesomeIcon.None)).ToList(), 52);
        Gap(2);
        if (Widgets.Button("seeBuy", null, T("See the trip", "Ver a viagem"))) OpenTab(Tab.Buy);
    }

    void DrawCrafting()
    {
        if (flow.Plan == null || flow.Plan.Batches.Count == 0) { Widgets.Muted(T("Nothing to craft.", "Nada para craftar.")); return; }
        if (runner.TotalCrafts > 0) Widgets.Progress((float)runner.CraftsFinished / runner.TotalCrafts, Theme.Accent, -1, 10);
        Wrap(T($"Step {Math.Min(runner.BatchIndex + 1, flow.Plan.Batches.Count)} of {flow.Plan.Batches.Count}, {runner.CraftsFinished:N0} of {runner.TotalCrafts:N0} crafts", $"Etapa {Math.Min(runner.BatchIndex + 1, flow.Plan.Batches.Count)} de {flow.Plan.Batches.Count}, {runner.CraftsFinished:N0} de {runner.TotalCrafts:N0} crafts")
             + (runner.Running && runner.HasEstimate ? T($", ~{About(runner.Remaining())} left", $", restam ~{About(runner.Remaining())}") : ""), Theme.TextDim);
        if (Widgets.Button("seeCraft", null, T("See details", "Ver detalhes"))) OpenTab(Tab.Craft);
    }
}
