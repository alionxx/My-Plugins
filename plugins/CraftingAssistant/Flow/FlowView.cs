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
    public void Draw()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var avail = ImGui.GetContentRegionAvail();
        var pad = (avail.X < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
        ImGui.SetCursorPos(pad);
        if (ImGui.BeginChild("##flow", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
        {
            PageHeader(T("Do it all", "Fazer tudo"), T("Choose what to craft and calculate. The plugin works out the materials, the price and the crafting steps; then it buys and crafts in sequence.",
                "Escolha o que craftar e calcule. O plugin descobre os materiais, o preço e as etapas de craft; depois compra e crafta em sequência."));
            Card("##what", DrawProducts);
            if (flow.Phase != FlowPhase.Idle)
            {
                Card("##status", DrawStatus, StatusColor());
                if (flow.Plan != null) DrawKpis();
                StageCard(Stage.Materials, T("Materials", "Materiais"), DrawMaterials);
                StageCard(Stage.Price, T("Price and route", "Preço e rota"), DrawPrice);
                StageCard(Stage.Steps, T("Crafting steps", "Etapas de craft"), DrawSteps);
                StageCard(Stage.Buy, T("Buy", "Comprar"), DrawBuying);
                StageCard(Stage.Craft, T("Craft", "Craftar"), DrawCrafting);
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    // ===================== o que craftar =====================
    void DrawProducts()
    {
        var list = List;
        CardTitle(T("What to craft", "O que craftar"), T("Same lists as the Plan tab.", "As mesmas listas da aba Planejar."));
        using (ImRaii.Disabled(Busy))
        {
            ImGui.SetNextItemWidth(MathF.Min(280 * S, Avail));
            if (ImGui.BeginCombo("##list", Planning.Loc.ListName(list.Name)))
            {
                var lists = planner.Config.Lists;
                for (int i = 0; i < lists.Count; i++)
                    if (ImGui.Selectable($"{Planning.Loc.ListName(lists[i].Name)}  ({lists[i].Entries.Count})##l{i}", i == planner.Config.SelectedList))
                    {
                        planner.Config.SelectedList = i;
                        planner.Config.Save();
                    }
                ImGui.EndCombo();
            }
            SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Plus, T("Add items", "Adicionar itens")), 8 * S);
            if (Widgets.Button("add", FontAwesomeIcon.Plus, T("Add items", "Adicionar itens"), list.Entries.Count == 0 ? ButtonKind.Primary : ButtonKind.Secondary))
                planner.AddItemWindow.IsOpen = true;

            list = List;
            if (list.Entries.Count == 0) { Widgets.Muted(T("The list is empty. Add what you want to craft.", "A lista está vazia. Adicione o que quer craftar.")); return; }

            if (ImGui.BeginTable("##prod", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
                ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 130 * S);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4 * S);
                CraftListEntry? remove = null;
                for (int i = 0; i < list.Entries.Count; i++)
                {
                    var e = list.Entries[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ItemCell(e.ItemId);
                    ImGui.TableNextColumn();
                    var q = e.Quantity;
                    if (Widgets.Stepper($"q{i}", ref q, 1, 9999, 124 * S)) { e.Quantity = q; planner.View.MarkChanged(); }
                    ImGui.TableNextColumn();
                    if (Widgets.Button($"rm{i}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, T("Remove from the list", "Remover da lista"))) remove = e;
                }
                ImGui.EndTable();
                if (remove != null) { list.Entries.Remove(remove); planner.View.MarkChanged(); }
            }

            var f = cfg.UseFinalsFromStock;
            if (Widgets.Toggle("fin", T("Count products I already have", "Descontar produtos que já tenho"), ref f)) cfg.UseFinalsFromStock = f;
            var n = cfg.UseIntermediatesFromStock;
            if (Widgets.Toggle("int", T("Use intermediates I already have", "Usar intermediários que já tenho"), ref n)) cfg.UseIntermediatesFromStock = n;
            var c = cfg.BuyIntermediates;
            if (Widgets.Toggle("cmp", T("Buy intermediates ready-made when cheaper", "Comprar intermediários prontos quando sair mais barato"), ref c,
                    T("Compares buying each sub-component with crafting it. Bought ones may be NQ, which lowers the starting quality of HQ crafts.", "Compara comprar cada sub-componente com craftá-lo. Os comprados podem vir NQ, o que reduz a qualidade inicial de crafts HQ."))) cfg.BuyIntermediates = c;
        }
        if (stock.Retainers.Count == 0)
            Wrap(T("No retainer read yet: only your inventory will be counted. Open each one at the bell once.", "Nenhum retainer lido ainda: só o inventário vai ser contado. Abra cada um no sino uma vez."), Theme.Warning);

        ImGui.Dummy(new Vector2(0, 2 * S));
        if (!buyerView.HomeReady)
        {
            Wrap(T("Choose your home world in the Buy tab first.", "Escolha primeiro o seu mundo na aba Comprar."), Theme.Warning);
            if (Widgets.Button("goBuy", FontAwesomeIcon.Globe, T("Choose world", "Escolher mundo"), ButtonKind.Primary)) OpenTab(Tab.Buy);
            return;
        }
        var calculating = flow.Phase == FlowPhase.Calculating;
        var blocked = flow.OthersBusy || flow.Running;
        // depois de calculado, o botão principal passa a ser o de iniciar
        var kind = flow.Phase == FlowPhase.Ready && !Stale ? ButtonKind.Secondary : ButtonKind.Primary;
        if (Widgets.Button("calc", FontAwesomeIcon.LayerGroup, calculating ? T("Calculating...", "Calculando...") : flow.Phase == FlowPhase.Idle ? T("Calculate steps", "Calcular etapas") : T("Calculate again", "Calcular de novo"),
                kind, 0, blocked ? T("Wait for the current purchase or craft to finish.", "Espere a compra ou o craft atual terminar.") : null, calculating || blocked))
            flow.Calculate(List.Entries.Select(e => new CraftEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = (Crafting.EntryKind)(int)e.Kind }).ToList(), Signature());
        var world = T("Buying from ", "Comprando a partir de ") + buyerView.HomeLabel;
        SameLineIf(ImGui.CalcTextSize(world).X, 12 * S);
        ImGui.AlignTextToFramePadding(); Widgets.Muted(world);
        Tip(T("World, limits and data centers are set in the Buy tab.", "Mundo, limites e data centers são definidos na aba Comprar."));
    }

    // ===================== situação e controle =====================
    Vector4 StatusColor() => Stale ? Theme.Warning : flow.Phase switch
    {
        FlowPhase.Done => Theme.Success,
        FlowPhase.Stopped => Theme.Warning,
        _ => flow.Paused ? Theme.Warning : Theme.Accent,
    };

    void DrawStatus()
    {
        if (Stale)
        {
            Widgets.FontText(Plugin.Fonts.Title, T("The list changed", "A lista mudou"), Theme.Text);
            Wrap(T("Calculate again to update the steps.", "Calcule de novo para atualizar as etapas."), Theme.TextDim);
            return;
        }
        var title = flow.Paused ? T("Paused", "Pausado") : flow.Phase switch
        {
            FlowPhase.Calculating => T("Calculating", "Calculando"),
            FlowPhase.Ready => T("Ready to start", "Pronto para iniciar"),
            FlowPhase.Buying => T("Buying", "Comprando"),
            FlowPhase.Crafting => T("Crafting", "Craftando"),
            FlowPhase.Done => T("Done", "Concluído"),
            _ => T("Needs your attention", "Precisa de você"),
        };
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        var label = flow.Phase == FlowPhase.Buying ? buyer.CurrentLabel : flow.Phase == FlowPhase.Crafting ? runner.CurrentLabel : "";
        Wrap(label != "" ? label : flow.Message, Theme.TextDim);

        if (flow.Phase == FlowPhase.Ready)
        {
            var gil = StockTracker.Gil();
            if (gil > 0 && flow.TotalGil > gil)
                Wrap(T($"You have {gil:N0} gil and the purchase needs about {flow.TotalGil:N0}.", $"Você tem {gil:N0} gil e a compra precisa de cerca de {flow.TotalGil:N0}."), Theme.Danger);
            if (flow.Route?.Skipped.Count > 0)
                Wrap(T($"{flow.Route.Skipped.Count} item(s) are outside the route (see Price). The purchase tries them again at the end; if any is still missing, it stops before crafting.",
                       $"{flow.Route.Skipped.Count} item(ns) ficaram fora da rota (veja em Preço). A compra tenta de novo no fim; se ainda faltar algum, para antes de craftar."), Theme.Warning);
            ImGui.Dummy(new Vector2(0, 4 * S));
            var why = flow.Blocker();
            var text = flow.Dry ? T("Start simulation", "Iniciar simulação")
                : flow.ToBuy.Count > 0 ? T($"Buy and craft (~{Gil(flow.TotalGil)} gil)", $"Comprar e craftar (~{Gil(flow.TotalGil)} gil)") : T("Craft", "Craftar");
            if (Widgets.Button("start", FontAwesomeIcon.Play, text, ButtonKind.Primary, 0, why, why != null)) flow.Start();
            if (why != null) Wrap(why, Theme.Danger);
            var dry = flow.Dry;
            if (Widgets.Toggle("dry", T("Simulation (does not buy or craft)", "Simulação (não compra nem crafta)"), ref dry,
                    T("Travels the route and goes through the crafting steps without spending anything.", "Percorre a rota e passa pelas etapas de craft sem gastar nada."))) flow.Dry = dry;
        }
        else if (flow.Running)
        {
            ImGui.Dummy(new Vector2(0, 4 * S));
            if (flow.Paused) { if (Widgets.Button("pause", FontAwesomeIcon.Play, T("Resume", "Continuar"), ButtonKind.Primary)) flow.Resume(); }
            else if (Widgets.Button("pause", FontAwesomeIcon.Pause, T("Pause", "Pausar"), ButtonKind.Secondary, 0, T("Pauses at the next safe point.", "Pausa no próximo ponto seguro."))) flow.Pause();
            SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Stop, T("Stop", "Parar")), 8 * S);
            if (Widgets.Button("stop", FontAwesomeIcon.Stop, T("Stop", "Parar"), ButtonKind.Danger)) flow.Stop();
        }
    }

    void DrawKpis()
    {
        var p = flow.Plan!; var r = flow.Route;
        KpiRow(
            (FontAwesomeIcon.ShoppingCart, Theme.Info, T("To buy", "A comprar"), flow.ToBuy.Count.ToString(), T("item(s)", "item(ns)"), null),
            (FontAwesomeIcon.Coins, Theme.Success, T("Estimated gil", "Gil estimado"), r == null ? flow.ToBuy.Count == 0 ? "0" : "—" : Gil(flow.TotalGil), r?.Skipped.Count > 0 ? T("partial", "parcial") : "", null),
            (FontAwesomeIcon.Globe, Theme.Violet, T("Worlds", "Servidores"), r == null ? "—" : r.Stops.Count.ToString(), r?.Vendor.Count > 0 ? T($"+ {r.Vendor.Count} at NPCs", $"+ {r.Vendor.Count} em NPC") : "", null),
            (FontAwesomeIcon.Hammer, Theme.Accent, "Crafts", p.Batches.Sum(b => b.TotalCrafts).ToString("N0"), T($"in {p.Batches.Count} step(s)", $"em {p.Batches.Count} etapa(s)"), null));
    }

    // ===================== etapas =====================
    void StageCard(Stage stage, string title, Action body)
    {
        var st = flow[stage];
        var (text, col, icon) = st switch
        {
            StageState.Working => flow.Paused ? (T("paused", "pausado"), Theme.Warning, FontAwesomeIcon.Pause) : (T("working", "em andamento"), Theme.Accent, FontAwesomeIcon.Sync),
            StageState.Done => (T("done", "concluído"), Theme.Success, FontAwesomeIcon.Check),
            StageState.Attention => (T("check", "confira"), Theme.Warning, FontAwesomeIcon.ExclamationTriangle),
            StageState.Failed => (T("failed", "falhou"), Theme.Danger, FontAwesomeIcon.Times),
            _ => (T("waiting", "aguardando"), Theme.TextMute, FontAwesomeIcon.Clock),
        };
        Card($"##stage{stage}", () =>
        {
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            var r = 13 * S;
            dl.AddCircleFilled(p + new Vector2(r, r), r, col.Alpha(0.18f).U32());
            if (st == StageState.Done) Widgets.DrawIconCentered(dl, p + new Vector2(r, r), FontAwesomeIcon.Check, col);
            else
            {
                var num = ((int)stage + 1).ToString();
                dl.AddText(p + new Vector2(r, r) - ImGui.CalcTextSize(num) / 2, col.U32(), num);
            }
            ImGui.Dummy(new Vector2(2 * r, 2 * r));
            ImGui.SameLine(0, 10 * S);
            var y = ImGui.GetCursorPosY();
            using (Plugin.Fonts.Title.Push()) ImGui.TextColored(st == StageState.Waiting ? Theme.TextDim : Theme.Text, title);
            ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y + 3 * S);
            Widgets.Pill(text, col, icon);
            if (st != StageState.Waiting) body();
        }, st == StageState.Waiting ? null : col);
    }

    static bool Tree(string label, string id, bool open = false)
    {
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        var r = ImGui.TreeNodeEx($"{label}##{id}", ImGuiTreeNodeFlags.SpanAvailWidth | (open ? ImGuiTreeNodeFlags.DefaultOpen : 0));
        ImGui.PopStyleColor();
        return r;
    }

    void ItemCell(uint id, Vector4? color = null)
    {
        Widgets.GameIcon(data.Icon(id), 20 * S, 4);
        ImGui.SameLine(0, 8 * S);
        ImGui.AlignTextToFramePadding();
        Wrap(data.Name(id), color ?? Theme.Text);
    }

    void DrawMaterials()
    {
        if (flow.Plan is not { } p) return;
        int kinds = p.TotalMaterials.Keys.Concat(p.NotCraftable.Keys).Distinct().Count();
        Wrap(flow.ToBuy.Count == 0
            ? T($"You already have all {kinds} material(s).", $"Você já tem todos os {kinds} material(is).")
            : T($"{kinds} material(s) in total; {flow.ToBuy.Count} missing.", $"{kinds} material(is) no total; faltam {flow.ToBuy.Count}."), Theme.TextDim);
        if (p.AlreadyHave.Count > 0)
            Wrap(T("Already done: ", "Já prontos: ") + string.Join(", ", p.AlreadyHave.Select(kv => $"{kv.Value:N0}x {data.Name(kv.Key)}")), Theme.Success);
        var ready = p.Buy.Where(p.TotalMaterials.ContainsKey).Select(data.Name).Order().ToList();
        if (ready.Count > 0)
            Wrap(T("Bought ready-made: ", "Comprados prontos: ") + string.Join(", ", ready) + (flow.Saved > 0 ? T($". Saves about {flow.Saved:N0} gil.", $". Economia de cerca de {flow.Saved:N0} gil.") : "."), Theme.Teal);
        if (flow.ToBuy.Count > 0 && Tree(T("What is missing", "O que falta") + $" ({flow.ToBuy.Count})", "miss"))
        {
            if (ImGui.BeginTable("##mt", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
                ImGui.TableSetupColumn(T("Needed", "Precisa"), ImGuiTableColumnFlags.WidthFixed, 80 * S);
                ImGui.TableSetupColumn(T("Missing", "Falta"), ImGuiTableColumnFlags.WidthFixed, 80 * S);
                ImGui.TableHeadersRow();
                foreach (var n in flow.ToBuy)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ItemCell(n.Id);
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim((p.TotalMaterials.GetValueOrDefault(n.Id) + p.NotCraftable.GetValueOrDefault(n.Id)).ToString("N0"));
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Theme.Warning, n.Qty.ToString("N0"));
                }
                ImGui.EndTable();
            }
            ImGui.TreePop();
        }
    }

    void DrawPrice()
    {
        if (flow[Stage.Price] == StageState.Done && flow.ToBuy.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        if (flow.Route is not { } r) { if (flow[Stage.Price] == StageState.Working) Widgets.Muted(flow.Message); return; }

        Widgets.FontText(Plugin.Fonts.Title, $"~{flow.TotalGil:N0} gil", Theme.Success);
        Widgets.Muted(T("Includes the 5% Market Board tax.", "Já inclui a taxa de 5% do Market Board."));
        foreach (var (item, reason) in r.Skipped) Wrap($"{item.Qty:N0}x {item.Name}: {reason}", Theme.Warning);

        if (Tree(T("Price per item", "Preço por item"), "prices", true))
        {
            var bought = r.Stops.SelectMany(s => s.Buys).GroupBy(b => b.Item.Id).ToDictionary(g => g.Key, g => g.ToList());
            bool narrow = Avail < 560 * S;   // estreito: onde comprar vai para baixo do nome
            if (ImGui.BeginTable("##pt", narrow ? 3 : 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2.4f);
                ImGui.TableSetupColumn(T("Qty", "Qtd"), ImGuiTableColumnFlags.WidthFixed, 64 * S);
                if (!narrow) ImGui.TableSetupColumn(T("Where", "Onde"), ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn("Gil", ImGuiTableColumnFlags.WidthFixed, 96 * S);
                ImGui.TableHeadersRow();
                foreach (var n in flow.ToBuy)
                {
                    var npc = r.Vendor.FirstOrDefault(v => v.Item.Id == n.Id);
                    var mb = bought.GetValueOrDefault(n.Id);
                    long cost = npc != null ? npc.Vendor.Price * n.Qty : mb?.Sum(b => b.Offer.Total) ?? 0;
                    long units = npc != null || mb == null ? n.Qty : mb.Sum(b => (long)b.Offer.Qty);
                    var where = npc != null ? $"NPC {npc.Vendor.NpcName}" : mb == null ? T("not on the route", "fora da rota") : string.Join(", ", mb.Select(b => b.Offer.World).Distinct());
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ItemCell(n.Id, npc == null && mb == null ? Theme.Warning : null);
                    if (narrow) Wrap(where, Theme.TextMute);
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim(units.ToString("N0"));
                    if (units > n.Qty) Tip(T($"You need {n.Qty:N0}; Market Board stacks are bought whole.", $"Você precisa de {n.Qty:N0}; no Market Board a pilha é comprada inteira."));
                    if (!narrow) { ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Wrap(where, Theme.TextDim); }
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(cost == 0 ? "—" : cost.ToString("N0"));
                }
                ImGui.EndTable();
            }
            ImGui.TreePop();
        }
        if (r.Stops.Count > 0 && Tree(T("Route", "Rota") + $" ({r.Stops.Count})", "route"))
        {
            for (int i = 0; i < r.Stops.Count; i++)
            {
                var s = r.Stops[i];
                Wrap($"{i + 1}. {s.World} ({s.Dc}): {T($"{s.Buys.Select(b => b.Item.Id).Distinct().Count()} item(s)", $"{s.Buys.Select(b => b.Item.Id).Distinct().Count()} item(ns)")}, {s.Buys.Sum(b => b.Offer.Total):N0} gil", Theme.TextDim);
            }
            ImGui.TreePop();
        }
    }

    void DrawSteps()
    {
        if (flow.Plan is not { } p) return;
        if (p.Error != null) { Wrap(p.Error, Theme.Danger); return; }
        if (p.Batches.Count == 0) { Widgets.Muted(T("Nothing to craft.", "Nada para craftar.")); return; }
        Wrap(T("Each step fits your inventory; retainers are used between them.", "Cada etapa cabe no seu inventário; entre elas o plugin usa os retainers."), Theme.TextDim);
        foreach (var b in p.Batches)
        {
            if (!Tree(T($"Step {b.Index + 1}: {b.TotalCrafts:N0} crafts, {b.Crafts.Count} recipe(s)", $"Etapa {b.Index + 1}: {b.TotalCrafts:N0} crafts, {b.Crafts.Count} receita(s)"), $"b{b.Index}", p.Batches.Count == 1)) continue;
            if (ImGui.BeginTable($"##ct{b.Index}", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn(T("Recipe", "Receita"), ImGuiTableColumnFlags.WidthStretch, 3f);
                ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 50 * S);
                ImGui.TableSetupColumn("Crafts", ImGuiTableColumnFlags.WidthFixed, 90 * S);
                ImGui.TableHeadersRow();
                foreach (var c in b.Crafts)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ItemCell(c.ItemId, b.Outputs.ContainsKey(c.ItemId) ? Theme.Accent : null);
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim(c.Job >= 0 ? Crafting.Data.GameData.JobAbbr[c.Job] : "");
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim($"{c.Crafts:N0}x");
                }
                ImGui.EndTable();
            }
            ImGui.TreePop();
        }
    }

    void DrawBuying()
    {
        if (flow.ToBuy.Count == 0) { Widgets.Muted(T("Nothing to buy.", "Nada para comprar.")); return; }
        var progs = buyer.Progress.Values.ToList();
        int need = progs.Sum(p => p.Need), got = progs.Sum(p => Math.Min(p.Bought, p.Need));
        if (need > 0) Widgets.Progress((float)got / need, Theme.Accent);
        Wrap(T($"{got:N0} of {need:N0} units, {progs.Sum(p => p.Spent):N0} gil spent", $"{got:N0} de {need:N0} unidades, {progs.Sum(p => p.Spent):N0} gil gastos")
             + (flow.Phase == FlowPhase.Buying && buyer.State != Buying.Step.Idle ? T($", ~{Dur(buyer.Remaining())} left", $", restam ~{Dur(buyer.Remaining())}") : ""), Theme.TextDim);
        if (Widgets.Button("seeBuy", FontAwesomeIcon.ShoppingCart, T("See details", "Ver detalhes"), ButtonKind.Ghost)) OpenTab(Tab.Buy);
    }

    void DrawCrafting()
    {
        if (flow.Plan == null || flow.Plan.Batches.Count == 0) { Widgets.Muted(T("Nothing to craft.", "Nada para craftar.")); return; }
        if (runner.TotalCrafts > 0) Widgets.Progress((float)runner.CraftsFinished / runner.TotalCrafts, Theme.Accent);
        Wrap(T($"Step {Math.Min(runner.BatchIndex + 1, flow.Plan.Batches.Count)} of {flow.Plan.Batches.Count}, {runner.CraftsFinished:N0} of {runner.TotalCrafts:N0} crafts", $"Etapa {Math.Min(runner.BatchIndex + 1, flow.Plan.Batches.Count)} de {flow.Plan.Batches.Count}, {runner.CraftsFinished:N0} de {runner.TotalCrafts:N0} crafts")
             + (runner.Running && runner.HasEstimate ? T($", ~{Dur(runner.Remaining())} left", $", restam ~{Dur(runner.Remaining())}") : ""), Theme.TextDim);
        if (Widgets.Button("seeCraft", FontAwesomeIcon.Hammer, T("See details", "Ver detalhes"), ButtonKind.Ghost)) OpenTab(Tab.Craft);
    }
}
