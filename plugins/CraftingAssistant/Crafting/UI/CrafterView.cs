using System.Numerics;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Crafting.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using static CraftingAssistant.UI.Kit;
namespace CraftingAssistant.Crafting.UI;

/// <summary>Aba Craftar: etapas, retainers e execução com o Artisan (o antigo Artisan Assister).</summary>
public class CrafterView
{
    enum Page { Steps, Stock, Run }

    readonly CrafterConfig cfg; readonly GameData data; readonly StockTracker stock; readonly Runner runner;

    Page page = Page.Steps;
    string search = "", status = "";
    bool calculating;
    int startFrom;
    BatchPlan? plan;
    string planSig = "";
    volatile Tuple<BatchPlan, string>? pendingBox;
    bool adopted;   // plano vindo da aba Fazer tudo: não depende da lista desta aba

    static float S => Theme.Scale;

    /// <summary>Mostra os materiais dos produtos antes do cálculo (definido pela MainWindow).</summary>
    public Action<IReadOnlyList<CraftEntry>, string>? DrawNeeds { get; set; }

    public CrafterView(CrafterConfig c, GameData d, StockTracker s, Runner r)
    {
        cfg = c; data = d; stock = s; runner = r;
        lastSig = Signature();
    }

    // ---------- salvamento automático (1 s depois da última mudança) ----------
    string lastSig; DateTime lastChange; bool dirty;

    string Signature() =>
        $"{cfg.CrystalCap}|{cfg.CrystalMargin}|{cfg.ReserveSlots}|{cfg.UseLiveFreeSlots}|{cfg.UseFinalsFromStock}|{cfg.UseIntermediatesFromStock}|{cfg.BuyIntermediates}|{cfg.DepositLeftovers}|{cfg.DepositCrystalsAtEnd}|" +
        $"{cfg.UseLifestreamBell}|{cfg.MaxCraftRetries}|{cfg.QuickSynth}|{cfg.UseDelays}|{cfg.DelayMin}|{cfg.DelayMax}|{EntriesSig()}";

    string EntriesSig() => string.Join(",", cfg.Entries.Select(e => $"{e.ItemId}:{e.Quantity}:{(int)e.Kind}"));

    public void AutoSave()
    {
        var sig = Signature();
        if (sig != lastSig) { lastSig = sig; lastChange = DateTime.UtcNow; dirty = true; }
        if (dirty && DateTime.UtcNow - lastChange > TimeSpan.FromSeconds(1)) { try { cfg.Save(); } catch { } dirty = false; }
    }

    // "por volta de sáb 16:13 (daqui a ~32 h 09 min)"
    static string When(TimeSpan left) => EndsAt(left) + T($" (in ~{About(left)})", $" (daqui a ~{About(left)})");

    static string Fmt(long n) => n >= 10_000 ? $"{n / 1000.0:0.#}k" : n.ToString("N0");


    // ===================== layout =====================
    public void Draw()
    {
        if (pendingBox is { } pb && !runner.Running)
        {
            pendingBox = null;
            plan = pb.Item1; planSig = pb.Item2; startFrom = 0; adopted = false;
            runner.SetPlan(plan);
        }
        int sel = (int)page;
        var missing = plan?.Missing.Count ?? 0;
        var tabs = new (FontAwesomeIcon, string, string?, Vector4)[]
        {
            (FontAwesomeIcon.LayerGroup, T("Products and steps", "Produtos e etapas"), null, default),
            (FontAwesomeIcon.Warehouse, T("Stock", "Estoque"), missing > 0 ? missing.ToString() : null, Theme.Warning),
            (FontAwesomeIcon.Play, T("Run", "Execução"), null, default),
        };
        var sub = runner.Running ? PhaseText() : page == Page.Steps && PlanStale ? T("The list changed: calculate again.", "A lista mudou: calcule de novo.")
            : page == Page.Steps && status != "" ? status : T("Steps that fit your inventory, crafted by Artisan.", "Etapas que cabem no seu inventário, craftadas pelo Artisan.");
        if (Cover("craftPages", T("Craft", "Craftar"), sub, tabs, ref sel)) page = (Page)sel;
        switch (page)
        {
            case Page.Stock: Page("##stock", DrawStock); break;
            case Page.Run: Page("##run", DrawRun); break;
            default: Desk("##steps", () => { DrawList(); Gap(10); DrawPlan(); }, Acts(), DrawInfo, DrawOptions); break;
        }
    }

    string CalcText => calculating ? T("Calculating...", "Calculando...") : plan != null ? T("Calculate again", "Calcular de novo") : T("Calculate steps", "Calcular etapas");
    static string GoText => T("Go to the run", "Ir para a execução");
    bool Fresh => plan is { Batches.Count: > 0 } && !PlanStale && !runner.Running;
    List<Act> Acts()
    {
        var acts = new List<Act>();
        if (Fresh) acts.Add(new Act("goRun", GoText, ButtonKind.Primary, () => page = Page.Run));
        acts.Add(new Act("calc", CalcText, Fresh ? ButtonKind.Secondary : ButtonKind.Primary, () => Calculate(), cfg.Entries.Count == 0 || calculating || runner.Running,
            runner.Running ? T("Wait for the current run to finish.", "Espere a execução atual terminar.") : null));
        return acts;
    }

    void DrawInfo()
    {
        var p = runner.Running ? runner.Plan : plan;
        if (p == null || p.Batches.Count == 0 || PlanStale)
        {
            var count = cfg.Entries.Count;
            Widgets.FontText(Plugin.Fonts.Title, count == 0 ? T("Choose what to craft", "Escolha o que craftar") : PlanStale ? T("The list changed", "A lista mudou")
                : T($"{count} product(s)", count == 1 ? "1 produto" : $"{count} produtos"), Theme.Text);
            Wrap(T("Splits the crafts into steps that fit your inventory.", "Divide os crafts em etapas que cabem no seu inventário."), Theme.TextDim);
            return;
        }
        Widgets.FontText(Plugin.Fonts.Huge, Fmt(p.Batches.Sum(b => (long)b.TotalCrafts)), Theme.Text);
        Widgets.Dim("crafts");
        Gap(4);
        if (runner.HasEstimate)
        {
            var left = runner.Remaining();
            Widgets.FontText(Plugin.Fonts.Title, T($"~{About(left)} left", $"restam ~{About(left)}"), Theme.Text);
            Tip(TimeSource);
            Wrap(T("Everything ends ", "Tudo termina ") + EndsAt(left), Theme.TextDim);
        }
        else if (!runner.Running && PlanTime(p) is { Total: > 0 } time)
        {
            Widgets.FontText(Plugin.Fonts.Title, "~" + About(time.Total), Theme.Text);
            Tip($"Craft: {About(time.Crafts)}\nRetainers: {About(time.Bells)}\n{TimeSource}");
            Wrap(T("Ends ", "Termina ") + EndsAt(TimeSpan.FromSeconds(time.Total)), Theme.TextDim);
        }
        Gap(4);
        Facts((47, p.Batches.Count.ToString(), T("steps", "etapas")), (32, p.Missing.Count.ToString(), T("materials missing", "materiais em falta")));
    }

    // o tempo do plano da tela; refeito a cada poucos segundos, porque o que há nas bolsas muda
    (BatchPlan Of, int From, DateTime At, CraftTime Time)? planTime;
    CraftTime? PlanTime(BatchPlan? p)
    {
        if (p == null || p.Error != null || p.Batches.Count == 0) return null;
        var from = Math.Clamp(startFrom, 0, p.Batches.Count - 1);
        if (planTime is { } t && ReferenceEquals(t.Of, p) && t.From == from && DateTime.UtcNow - t.At < TimeSpan.FromSeconds(5)) return t.Time;
        var time = runner.Forecast(p, from);
        planTime = (p, from, DateTime.UtcNow, time);
        return time;
    }

    void DrawOptions()
    {
        Title(T("What I already have", "O que já tenho"));
        using (ImRaii.Disabled(runner.Running)) StockToggles("list");
        Gap(4);
        Title(T("Crafting", "Craft"));
        QuickSynthToggle("optQs");
    }

    bool PlanStale => plan != null && !adopted && planSig != PlanInputsSig() && !runner.Running;

    // o que muda o resultado do cálculo: a lista e os checks de estoque
    string PlanInputsSig() => $"{EntriesSig()}|{cfg.UseFinalsFromStock}|{cfg.UseIntermediatesFromStock}";

    (string, Vector4) RunState() =>
        !runner.Running ? runner.Phase == Phase.Finished ? (T("Finished", "Concluído"), Theme.Success) : (T("Stopped", "Parado"), Theme.Text)
        : runner.Paused ? (T("Paused", "Pausado"), Theme.Warning)
        : runner.PauseRequested ? (T("Pausing...", "Pausando..."), Theme.Warning)
        : (T("Running", "Executando"), Theme.Text);

    // ===================== Produtos =====================
    void DrawList()
    {
        using (ImRaii.Disabled(runner.Running))
        {
            var openSearch = false;
            CraftEntry? remove = null;
            Shelf("cp", cfg.Entries.Select(e => new Product(data.Icon(e.ItemId), data.Name(e.ItemId), e.Kind == EntryKind.Workshop ? "Workshop" : data.JobOf(e.ItemId), e.Quantity)).ToList(), 99_999,
                (i, q) => cfg.Entries[i].Quantity = q, i => remove = cfg.Entries[i], () => openSearch = true, T("Add item", "Adicionar item"));
            if (remove != null) cfg.Entries.Remove(remove);
            if (openSearch) { search = ""; focusSearch = true; ImGui.OpenPopup("##addCraft"); }
            DrawSearchPopup();

            if (Widgets.Button("importCp", null, T("Import from Plan", "Importar do Planejar"), ButtonKind.Secondary, 0,
                    T("Copies one of the lists from the Plan tab.", "Copia uma das listas da aba Planejar."))) ImGui.OpenPopup("##cpLists");
            DrawPlannerListsPopup();
            if (cfg.Entries.Count == 0) return;
            SameLineIf(Widgets.ButtonWidth(null, T("Clear list", "Limpar lista")), 4 * S);
            if (Widgets.Button("clear", null, T("Clear list", "Limpar lista"), ButtonKind.Ghost, 0, T("Hold Ctrl and click to clear the whole list.", "Segure Ctrl e clique para apagar a lista inteira.")) && ImGui.GetIO().KeyCtrl) cfg.Entries.Clear();
        }
        DrawPull();
    }

    bool focusSearch;

    void DrawSearchPopup()
    {
        ImGui.SetNextWindowSize(new Vector2(380 * S, 420 * S));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 14) * S);
        if (ImGui.BeginPopup("##addCraft"))
        {
            if (focusSearch) { ImGui.SetKeyboardFocusHere(); focusSearch = false; }
            Widgets.SearchBox("search", ref search, T("Recipe or workshop project...", "Receita ou projeto do workshop..."), Avail);
            Gap(2);
            if (ImGui.BeginChild("##found", ImGui.GetContentRegionAvail()))
            {
                var q = search.Trim();
                if (q.Length < 2) Widgets.Muted(T("Type at least 2 letters.", "Digite pelo menos 2 letras."));
                else
                {
                    if (q != foundFor) (foundFor, found) = (q, data.Searchable.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => !e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(20).ToList());
                    if (found.Count == 0) Widgets.Muted(T("Nothing found.", "Nada encontrado."));
                    var dl = ImGui.GetWindowDrawList(); var line = ImGui.GetTextLineHeight();
                    foreach (var r in found)
                    {
                        var p = ImGui.GetCursorScreenPos(); var w = Avail; var h = 48 * S;
                        if (ImGui.InvisibleButton($"##add{r.ItemId}{r.Kind}", new Vector2(w, h))) { AddEntry(r.ItemId, r.Kind, 1); ImGui.CloseCurrentPopup(); }
                        if (ImGui.IsItemHovered()) dl.AddRectFilled(p, p + new Vector2(w, h), Theme.Surface3.U32(), 6 * S);
                        Art.DrawTile(dl, p + new Vector2(4, 4) * S, 40 * S, new Tile(r.Icon, r.Name));
                        dl.AddText(p + new Vector2(54 * S, h / 2 - line), Theme.Text.U32(), Widgets.Ellipsize(r.Name, w - 60 * S));
                        dl.AddText(p + new Vector2(54 * S, h / 2), Theme.TextMute.U32(), r.Kind == EntryKind.Workshop ? "Workshop" : $"{r.Job} {r.Level}");
                    }
                }
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    string foundFor = ""; List<SearchEntry> found = new();   // resultado da busca, refeito só quando o texto muda

    // ---------- quick synth ----------
    bool? artisanQs; DateTime artisanQsAt;

    // estado do quick synth no Artisan (lido no máximo a cada 2 s: a leitura usa reflexão)
    bool? ArtisanQs()
    {
        if (DateTime.UtcNow - artisanQsAt > TimeSpan.FromSeconds(2))
        {
            artisanQsAt = DateTime.UtcNow;
            artisanQs = ArtisanIpc.Available ? ArtisanIpc.QuickSynthMode : null;
        }
        return artisanQs;
    }

    void QuickSynthToggle(string id)
    {
        var q = cfg.QuickSynth;
        if (Widgets.Toggle(id, T("Craft everything with quick synth (NQ items)", "Craftar tudo por quick synth (itens NQ)"), ref q,
                T("Much faster. Good when quality does not matter (e.g. submarine parts).\n\n" +
                "The plugin turns on Artisan's \"Use Quick Synthesis where possible\" during the run and restores it at the end " +
                "(or when pausing/stopping). Recipes never crafted before are made once normally to unlock quick synth; " +
                "recipes the game does not allow as quick synth are crafted normally. Quick synth can fail and waste materials " +
                "if your craftsmanship/control is low for the recipe.",
                "Muito mais rápido. Bom quando a qualidade não importa (ex.: peças de submarino).\n\n" +
                "O plugin liga o \"Use Quick Synthesis where possible\" do Artisan durante a execução e devolve como estava no fim " +
                "(ou ao pausar/parar). Receitas nunca craftadas antes são feitas 1x normal para liberar o quick synth; " +
                "receitas que o jogo não deixa fazer por quick synth são craftadas normal. Quick synth pode falhar e gastar material " +
                "se o seu craftsmanship/control estiver baixo para a receita.")))
            cfg.QuickSynth = q;
        if (!cfg.QuickSynth) return;
        var st = ArtisanQs();
        ImGui.Indent(42 * S);
        if (st == null) Widgets.Muted(ArtisanIpc.Available
            ? T("Could not read Artisan: turn on \"Use Quick Synthesis where possible\" there (Endurance).", "Não consegui ler o Artisan: ligue \"Use Quick Synthesis where possible\" nele (Endurance).")
            : T("Artisan not loaded.", "Artisan não carregado."));
        else Widgets.Muted(st == true ? T("Artisan: quick synth on.", "Artisan: quick synth ligado.") : T("Artisan: quick synth off (the plugin turns it on when crafting).", "Artisan: quick synth desligado (o plugin liga ao craftar)."));
        ImGui.Unindent(42 * S);
    }

    // ---------- o que já tenho ----------
    void StockToggles(string id)
    {
        var f = cfg.UseFinalsFromStock;
        if (Widgets.Toggle(id + "fin", T("Count products I already have", "Descontar produtos que já tenho"), ref f,
                T("List items (or items the workshop asks for) already in the inventory or retainers are not crafted again.", "Itens da lista (ou que o workshop pede) que já estão no inventário ou nos retainers não são craftados de novo.")))
            cfg.UseFinalsFromStock = f;
        var i = cfg.UseIntermediatesFromStock;
        if (Widgets.Toggle(id + "int", T("Use intermediates I already have", "Usar intermediários que já tenho"), ref i,
                T("Finished sub-components are taken from the retainers instead of crafted, and their materials are no longer needed.", "Sub-componentes prontos são retirados dos retainers no lugar do craft, e os materiais deles deixam de ser pedidos.")))
            cfg.UseIntermediatesFromStock = i;
    }

    // O que a lista entrega: para projetos do workshop, os itens que as fases pedem; para receitas, o próprio item.
    Dictionary<uint, long> Deliverables()
    {
        var d = new Dictionary<uint, long>();
        foreach (var e in cfg.Entries)
        {
            if (e.Quantity <= 0) continue;
            if (e.Kind == EntryKind.Workshop)
                foreach (var (id, amount) in data.WorkshopSupplies(e.ItemId)) d[id] = d.GetValueOrDefault(id) + (long)amount * e.Quantity;
            else d[e.ItemId] = d.GetValueOrDefault(e.ItemId) + e.Quantity;
        }
        return d;
    }

    // Quanto de cada item prontos dá para ter no inventário: até o que a lista pede, limitado ao que existe.
    List<(uint Id, long Target, long ToPull)> PullCandidates(bool live = false)
    {
        var list = new List<(uint, long, long)>();
        foreach (var (id, req) in Deliverables())
        {
            var inv = live ? StockTracker.InInventory(id) : StockTracker.Shown(id);
            var ret = stock.InRetainers(id);
            var target = Math.Min(req, inv + ret);
            if (target > inv) list.Add((id, target, target - inv));
        }
        return list;
    }

    // itens da lista que já estão prontos nos retainers: só aparece quando há algum
    void DrawPull()
    {
        var cands = PullCandidates();
        if (cands.Count == 0) return;
        long units = cands.Sum(c => c.ToPull);
        int slotsNeeded = cands.Sum(c => (int)((c.ToPull + data.StackSize(c.Id) - 1) / data.StackSize(c.Id)));
        int free = Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots() : 0;
        Gap(4);
        Panel("##pull", () =>
        {
            Title(T("Already finished in your retainers", "Já prontos nos seus retainers"), T($"Goes to the bell and withdraws from the retainers the finished items the list delivers (for workshop projects, the phase items), up to the requested amount.\n\n{cands.Count} item(s), {units:N0} unit(s), ~{slotsNeeded} slot(s); you have {free} free. Brings what fits.", $"Vai ao sino e retira dos retainers os itens prontos que a lista entrega (para projetos do workshop, os itens das fases), até a quantidade pedida.\n\n{cands.Count} item(ns), {units:N0} unidade(s), ~{slotsNeeded} espaço(s); você tem {free} livre(s). Traz o que couber."));
            Mosaic("pullList", cands.ToDictionary(c => c.Id, c => c.ToPull));
            if (slotsNeeded > free) Notice(T($"Needs ~{slotsNeeded} slots and you have {free} free: brings what fits.", $"Precisa de ~{slotsNeeded} espaços e você tem {free} livres: traz o que couber."), Theme.Warning);
            Gap(2);
            if (Widgets.Button("pull", null, T("Pull finished items", "Puxar itens prontos"), ButtonKind.Secondary, 0, null, runner.Running))
            {
                runner.StartPull(PullCandidates(true).ToDictionary(c => c.Id, c => c.Target));
                page = Page.Run;
            }
        });
    }

    void Mosaic(string id, Dictionary<uint, long> items, Vector4? mark = null, bool done = false, float size = 48) =>
        Art.Mosaic(id, items.OrderBy(kv => data.Name(kv.Key)).Select(kv => new Tile(data.Icon(kv.Key), data.Name(kv.Key), Fmt(kv.Value), $"{kv.Value:N0}x", mark, null, done)).ToList(), size);

    void AddEntry(uint id, EntryKind kind, int qty)
    {
        var e = cfg.Entries.FirstOrDefault(x => x.ItemId == id && x.Kind == kind);
        if (e != null) e.Quantity += qty;
        else cfg.Entries.Add(new CraftEntry { ItemId = id, Kind = kind, Quantity = qty });
    }

    // listas da aba Planejar
    List<(string Name, List<CraftEntry> Entries)>? cpLists;

    void DrawPlannerListsPopup()
    {
        if (!ImGui.BeginPopup("##cpLists")) { cpLists = null; return; }
        cpLists ??= ReadPlannerLists();
        if (cpLists.Count == 0) Widgets.Muted(T("No list in the Plan tab.", "Nenhuma lista na aba Planejar."));
        foreach (var (name, entries) in cpLists)
            if (ImGui.Selectable($"{name}  ({entries.Count} " + T("items", "itens") + $")##cp{name}"))
            {
                foreach (var e in entries) AddEntry(e.ItemId, e.Kind, e.Quantity);
                status = T($"Imported {entries.Count} product(s) from list \"{name}\".", $"Importados {entries.Count} produto(s) da lista \"{name}\".");
            }
        ImGui.EndPopup();
    }

    static List<(string, List<CraftEntry>)> ReadPlannerLists() =>
        Plugin.Cfg.Planner.Lists
            .Select(l => (Planning.Loc.ListName(l.Name),
                          l.Entries.Select(e => new CraftEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = (EntryKind)(int)e.Kind }).ToList()))
            .ToList();

    // ===================== cálculo =====================
    /// <summary>Mostra (e deixa pronto para rodar) um plano calculado pela aba Fazer tudo.</summary>
    public void Adopt(BatchPlan p)
    {
        if (runner.Running) return;
        pendingBox = null;
        plan = p; adopted = true; startFrom = 0;
        runner.SetPlan(p);
    }

    public int SlotBudget() => Math.Max(1, (cfg.UseLiveFreeSlots && Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots() : 140) - cfg.ReserveSlots);
    public int CrystalBudget() => Math.Max(1, cfg.CrystalCap - cfg.CrystalMargin);

    void Calculate()
    {
        // tudo o que lê o jogo acontece aqui (thread do jogo); o resto vai para outra thread
        var entries = cfg.Entries.Select(e => new CraftEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = e.Kind }).ToList();
        var totals = stock.Totals();
        int slots = SlotBudget(), crystals = CrystalBudget();
        var sig = PlanInputsSig();
        bool useFinals = cfg.UseFinalsFromStock, useInter = cfg.UseIntermediatesFromStock;
        calculating = true; status = T("Calculating...", "Calculando...");
        _ = Task.Run(() =>
        {
            try
            {
                var p = BatchPlanner.Build(entries, data, totals, useFinals, useInter, slots, crystals);
                pendingBox = Tuple.Create(p, sig);   // aplicado no próximo desenho (thread do jogo)
                status = p.Targets.Count == 0
                    ? T("Nothing to craft: you already have everything (or no item has a recipe).", "Nada para craftar: você já tem tudo (ou nenhum item tem receita).")
                    : T($"{p.Batches.Count} step(s), {p.Batches.Sum(b => b.TotalCrafts):N0} craft(s). Limits: {crystals:N0} per crystal, {slots} slots.", $"{p.Batches.Count} etapa(s), {p.Batches.Sum(b => b.TotalCrafts):N0} craft(s). Limites: {crystals:N0} por cristal, {slots} espaços.");
                if (p.Targets.Count > 0) page = Page.Steps;
            }
            catch (Exception e) { status = T("Error: ", "Erro: ") + e.Message; Plugin.Log.Error(e, "Crafting Assistant: cálculo"); }
            finally { calculating = false; }
        });
    }

    // ===================== Etapas =====================
    void DrawPlan()
    {
        var p = runner.Running ? runner.Plan : plan;
        if (p == null) { DrawNeeds?.Invoke(cfg.Entries, EntriesSig()); return; }
        if (p.Batches.Count == 0) return;
        if (p.Error != null) { Notice(p.Error, Theme.Danger); Gap(6); }

        var blocks = new List<(float, Action)>();
        void Block(string id, string title, string help, Dictionary<uint, long> items, Vector4? mark, bool done = false)
        {
            if (items.Count > 0) blocks.Add((1, () => { Title($"{title} ({items.Count})", help); Mosaic(id, items, mark, done); }));
        }
        Block("miss", T("Missing materials", "Faltam materiais"), T("Compared with inventory + retainers already read. Open the retainers at the bell to update, or buy what is missing (Buy tab).", "Comparado com inventário + retainers já lidos. Abra os retainers no sino para atualizar, ou compre o que falta (aba Comprar)."), p.Missing, Theme.Warning);
        Block("nc", T("No recipe", "Sem receita"), T("The workshop asks for these items, but they are not crafted: get them separately.", "O workshop pede estes itens, mas eles não são craftados: separe-os à parte."), p.NotCraftable, null);
        Block("have", T("Products already done", "Produtos já prontos"), T("You already have these; they will not be crafted again.", "Você já tem estes; não serão craftados de novo."), p.AlreadyHave, null, true);
        Block("haveInt", T("Intermediates from stock", "Intermediários do estoque"), T("You already have these finished: they are used in the steps instead of crafted (and their materials are not needed).", "Você já tem estes prontos: entram nas etapas no lugar do craft (e os materiais deles não são pedidos)."), p.IntermediatesFromStock, null, true);
        for (int i = 0; i < blocks.Count; i += 2) Panels($"##blk{i}", 700, blocks.Skip(i).Take(2).ToArray());

        foreach (var b in p.Batches) DrawBatch(b, p);
    }

    void DrawBatch(Batch b, BatchPlan p)
    {
        bool isCur = runner.Running && runner.BatchIndex == b.Index && !runner.FinalSession;
        bool done = runner.DoneBatches.Contains(b.Index);
        Panel($"##batch{b.Index}", () =>
        {
            var dl = ImGui.GetWindowDrawList();
            var pos = ImGui.GetCursorScreenPos();
            var w = Avail; var line = ImGui.GetTextLineHeight();
            var r = 17 * S;
            var c = pos + new Vector2(r);
            dl.AddCircleFilled(c, r, (isCur ? Theme.Accent : done ? Theme.Success : Theme.Surface3).U32());
            if (done) Widgets.DrawIconCentered(dl, c, FontAwesomeIcon.Check, Theme.Hex(0x0B1A12));
            else using (Plugin.Fonts.Section.Push()) { var n = (b.Index + 1).ToString(); dl.AddText(c - ImGui.CalcTextSize(n) / 2, (isCur ? Theme.AccentText : Theme.Text).U32(), n); }
            var length = done || runner.Running && b.Index < runner.BatchIndex ? "" : isCur ? T($", ~{About(runner.BatchRemaining())} left", $", restam ~{About(runner.BatchRemaining())}")
                : PlanTime(p) is { } pt && pt.Bell[b.Index] + pt.Craft[b.Index] is > 0 and var secs ? $", ~{About(secs)}" : "";
            var state = isCur ? runner.Phase == Phase.Craft ? T("crafting", "craftando") : T("at the retainers", "nos retainers") : done ? T("done", "concluída") : "";
            float h;
            using (Plugin.Fonts.Section.Push()) { h = ImGui.GetTextLineHeight(); dl.AddText(pos + new Vector2(r * 2 + 12 * S, 0), Theme.Text.U32(), T("Step ", "Etapa ") + (b.Index + 1)); }
            dl.AddText(pos + new Vector2(r * 2 + 12 * S, h), (isCur ? Theme.Accent : Theme.TextDim).U32(), Widgets.Ellipsize($"{b.TotalCrafts:N0} crafts{length}" + (state != "" ? $", {state}" : ""), w * 0.5f));

            // o quanto a etapa enche o inventário e o maior cristal
            var mw = MathF.Min(150 * S, w * 0.3f);
            void Meter(float y, float frac, string text) { Widgets.DrawProgress(dl, pos + new Vector2(w - mw, y + 6 * S), new Vector2(mw, 5 * S), frac, frac > 0.95f ? Theme.Warning : Theme.TextMute); dl.AddText(pos + new Vector2(w - mw - 8 * S - ImGui.CalcTextSize(text).X, y), Theme.TextMute.U32(), text); }
            if (w > 460 * S)
            {
                Meter(0, (float)b.PeakSlots / Math.Max(1, p.SlotBudget), T("slots", "espaços"));
                Meter(line + 2 * S, (float)b.MaxCrystal / Math.Max(1, p.CrystalBudget), T("crystals", "cristais"));
            }
            ImGui.Dummy(new Vector2(w, MathF.Max(r * 2, h + line)));
            Tip(T($"{b.PeakSlots} of {p.SlotBudget} slots\nLargest crystal: {Fmt(b.MaxCrystal)} of {Fmt(p.CrystalBudget)}", $"{b.PeakSlots} de {p.SlotBudget} espaços\nMaior cristal: {Fmt(b.MaxCrystal)} de {Fmt(p.CrystalBudget)}"));
            Gap(2);
            Art.Mosaic($"cr{b.Index}", b.Crafts.Select((s, i) => CraftTile(b, s, i)).ToList(), 56);
            Gap(2);
            if (Fold(T("Materials to have in inventory", "Materiais a ter no inventário") + $" ({b.Materials.Count})", $"m{b.Index}")) Mosaic($"mt{b.Index}", b.Materials, null, false, 42);
        });
    }

    // na ordem de craft; os produtos da etapa ficam com a borda destacada
    Tile CraftTile(Batch b, CraftStep c, int i)
    {
        var st = runner.DoneBatches.Contains(b.Index) ? StepState.Done : runner.Steps.GetValueOrDefault((b.Index, i));
        var text = st switch { StepState.Done => T("Done", "Feito"), StepState.Crafting => T("Crafting", "Craftando"), StepState.Failed => T("Short", "Faltou"), _ => T("Pending", "Pendente") };
        var made = Math.Min(runner.DoneOf(b.Index, i), c.Crafts);
        var output = b.Outputs.TryGetValue(c.ItemId, out var units);
        return new Tile(data.Icon(c.ItemId), data.Name(c.ItemId), Fmt(c.Crafts),
            $"{i + 1}. {text}" + (c.Job >= 0 ? $", {GameData.JobAbbr[c.Job]}" : "") + $"\n{c.Crafts:N0} crafts" + (c.Yield > 1 ? $" (={c.Crafts * c.Yield:N0})" : "") + (st == StepState.Pending ? "" : $"\n{made:N0}/{c.Crafts:N0}")
            + (output ? "\n" + T($"Product: {units:N0}", $"Produto: {units:N0}") : ""),
            st == StepState.Failed ? Theme.Danger : st == StepState.Crafting ? Theme.Text : output ? Theme.Accent : null, st == StepState.Crafting ? (float)made / Math.Max(1, c.Crafts) : null, st == StepState.Done);
    }

    // ===================== Estoque =====================
    void DrawStock()
    {
        var p = runner.Running ? runner.Plan : plan;
        Panels("##stk", 720,
            (1, () =>
            {
                Title(T("Space", "Espaço"));
                Facts((2, Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots().ToString() : "-", T("free in inventory", "livres no inventário")),
                    (43, stock.Retainers.Values.Where(r => r.FreeSlots >= 0).Sum(r => r.FreeSlots).ToString("N0"), T("free in retainers", "livres nos retainers")));
            }),
            (1.4f, DrawRetainers));
        Panel("##mats", () => DrawPlanMaterials(p));
    }

    void DrawPlanMaterials(BatchPlan? p)
    {
        Title(T("Plan materials", "Materiais do plano"), T("Total of all steps compared with what you have.", "Total de todas as etapas comparado com o que você tem."));
        if (p == null) { Wrap(T("Calculate the steps to see the materials.", "Calcule as etapas para ver os materiais."), Theme.TextMute); return; }
        var all = p.TotalMaterials.Select(kv =>
        {
            var inv = StockTracker.Shown(kv.Key); var ret = stock.InRetainers(kv.Key);
            return (Id: kv.Key, Need: kv.Value, Inv: (long)inv, Ret: (long)ret, Miss: Math.Max(0, kv.Value - inv - ret));
        }).OrderByDescending(m => m.Miss > 0).ThenBy(m => GameData.IsCrystal(m.Id) ? 0 : 1).ThenBy(m => data.Name(m.Id)).ToList();
        var short_ = all.Count(m => m.Miss > 0);
        Widgets.Dim(short_ == 0 ? T("You have everything.", "Você tem tudo.") : T($"{short_} of {all.Count} missing", $"faltam {short_} de {all.Count}"));
        Art.Mosaic("planMats", all.Select(m => new Tile(data.Icon(m.Id), data.Name(m.Id), Fmt(m.Miss > 0 ? m.Miss : m.Need),
            T($"Needed: {m.Need:N0}", $"Precisa: {m.Need:N0}") + (m.Miss > 0 ? T($"\nMissing: {m.Miss:N0}", $"\nFalta: {m.Miss:N0}") : "") + "\n" + T("Inventory", "Inventário") + $": {m.Inv:N0}\nRetainers: {m.Ret:N0}",
            m.Miss > 0 ? Theme.Warning : null, m.Miss > 0 ? (float)(m.Need - m.Miss) / m.Need : null, m.Miss == 0)).ToList(), 56);
    }

    void DrawRetainers()
    {
        var rets = stock.Retainers;
        Title("Retainers", T("Last read of each one. Open them at the bell to update.", "Última leitura de cada um. Abra-os no sino para atualizar."));
        if (rets.Count == 0) { Wrap(T("None read yet: open each one at the bell.", "Nenhum lido ainda: abra cada um no sino."), Theme.TextMute); return; }
        ulong? forget = null;
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? T("now", "agora") : age.TotalHours < 1 ? T($"{(int)age.TotalMinutes} min ago", $"há {(int)age.TotalMinutes} min") : age.TotalDays < 1 ? T($"{(int)age.TotalHours} h ago", $"há {(int)age.TotalHours} h") : T($"{(int)age.TotalDays} d ago", $"há {(int)age.TotalDays} d");
            if (RetainerRow(rid.ToString(), r.Name, (r.FreeSlots >= 0 ? $"{r.FreeSlots} " + T("free", "livres") + ", " : "") + ageText, r.FreeSlots >= 0 ? 1 - r.FreeSlots / 175f : 0,
                    T("Forget this retainer (comes back when you open it again)", "Esquecer este retainer (volta quando você abrir de novo)"))) forget = rid;
        }
        if (forget is { } f) stock.Forget(f);
    }

    // ===================== Execução =====================
    void DrawRun()
    {
        var p = runner.Plan;
        var running = runner.Running;
        int batches = p?.Batches.Count ?? 0;
        var part = runner.TotalCrafts == 0 ? 0 : (float)runner.CraftsFinished / runner.TotalCrafts;
        Panels("##now", 560,
            (0.8f, () => BigGauge(part, running ? Theme.Accent : part >= 1 ? Theme.Success : Theme.TextMute, $"{part * 100:0}%", runner.TotalCrafts == 0 ? "" : $"{Fmt(runner.CraftsFinished)}/{Fmt(runner.TotalCrafts)}")),
            (1.6f, () =>
        {
            var (txt, col) = RunState();
            var head = running && !runner.Paused && !runner.PauseRequested ? PhaseText() : txt;
            Widgets.FontText(Plugin.Fonts.Title, head, col);
            if (runner.CurrentLabel != "") Wrap(runner.CurrentLabel, Theme.TextDim);
            else Widgets.Muted(p == null ? T("Calculate the steps to start.", "Calcule as etapas para começar.") : runner.Phase == Phase.Finished ? T("Everything crafted and stored.", "Tudo craftado e guardado.") : T("Ready to start.", "Pronto para começar."));
            if (runner.HasEstimate)
            {
                if (p != null && p.Batches.Count > 1)
                    Widgets.Muted(T("This step ends ", "Esta etapa termina ") + When(runner.BatchRemaining()));
                Widgets.Muted(T("Everything ends ", "Tudo termina ") + When(runner.Remaining()));
                Tip(TimeSource);
            }
            if (!ArtisanIpc.Available) Wrap(T("Artisan is not loaded: install/enable it to craft.", "O Artisan não está carregado: instale/ative para craftar."), Theme.Danger);
            if (!running && p?.Missing.Count > 0) Wrap(T($"Warning: {p.Missing.Count} material(s) missing in the read stock (see Steps).", $"Atenção: faltam {p.Missing.Count} material(is) no estoque lido (veja Etapas)."), Theme.Warning);
            ImGui.Dummy(new Vector2(0, 4 * S));

            if (!running)
            {
                var canStart = p != null && p.Batches.Count > 0 && (runner.DryRun || ArtisanIpc.Available) && !PlanStale;
                if (Widgets.Button("start", null, runner.DryRun ? T("Start simulation", "Iniciar simulação") : T("Start", "Iniciar"), ButtonKind.Primary, MathF.Min(320 * S, Avail),
                        canStart ? null : PlanStale ? T("The list changed: recalculate the steps.", "A lista mudou: recalcule as etapas.") : T("Calculate the steps and load Artisan.", "Calcule as etapas e carregue o Artisan."), !canStart, null, 52 * S))
                {
                    runner.Start(startFrom);
                }
                if (batches > 1)
                {
                    SameLineIf(250 * S, 16 * S);
                    ImGui.AlignTextToFramePadding(); Widgets.Dim(T("Start at step", "Começar na etapa")); ImGui.SameLine();
                    var sf = startFrom + 1;
                    if (Widgets.Stepper("from", ref sf, 1, batches, 112 * S)) startFrom = sf - 1;
                }
            }
            Gap(2);
            var dry = runner.DryRun;
            using (ImRaii.Disabled(running))
                if (Widgets.Toggle("dry", T("Simulation (no retainer actions, no crafting)", "Simulação (não mexe nos retainers nem crafta)"), ref dry, T("Goes through the steps only writing in chat what it would do.", "Percorre as etapas só escrevendo no chat o que faria."))) runner.DryRun = dry;
            QuickSynthToggle("runQs");
        }));

        if (running || runner.CraftsFinished > 0)
            Panel("##facts", () => Facts(
                (47, batches == 0 ? "-" : $"{runner.DoneBatches.Count}/{batches}", T("steps", "etapas")),
                (112, Dur(runner.Elapsed), running && runner.HasEstimate ? T($"~{About(runner.Remaining())} left", $"restam ~{About(runner.Remaining())}") : T("time", "tempo")),
                (43, $"{runner.Withdrawals}", T($"withdrawn, {runner.DepositsMade} stored", $"retiradas, {runner.DepositsMade} guardados"))));
        if (p != null && running && runner.BatchIndex >= 0 && runner.BatchIndex < p.Batches.Count) DrawBatch(p.Batches[runner.BatchIndex], p);
        if (runner.Log.Count == 0) return;
        Panel("##logc", () =>
        {
            Title(T("Log", "Registro"));
            for (int i = runner.Log.Count - 1, n = 0; i >= 0 && n < 120; i--, n++)
            {
                var l = runner.Log[i];
                var c = l.Kind switch { LogKind.Good => Theme.Success, LogKind.Warn => Theme.Warning, LogKind.Error => Theme.Danger, _ => Theme.TextDim };
                Widgets.Muted(l.Time.ToString("HH:mm:ss")); ImGui.SameLine(0, 10 * S);
                Wrap(l.Text, c);
            }
        });
    }

    string PhaseText() => runner.Phase switch
    {
        Phase.Bell when runner.PullMode => T("Pulling finished items from retainers", "Puxando prontos dos retainers"),
        Phase.Bell => runner.FinalSession ? T("Storing everything in the retainers", "Guardando tudo nos retainers") : T($"Step {runner.BatchIndex + 1}: retainers", $"Etapa {runner.BatchIndex + 1}: retainers"),
        Phase.LeaveCraft => T("Leaving crafting", "Saindo do craft"),
        Phase.Craft => T($"Step {runner.BatchIndex + 1}: crafting with Artisan", $"Etapa {runner.BatchIndex + 1}: craftando com o Artisan"),
        _ => T("Running", "Executando"),
    };

    // ===================== Configurações =====================
    /// <summary>Opções desta aba, mostradas na página de Configurações do plugin.</summary>
    public void DrawSettings()
    {
        Section("##limits", () =>
        {
            Heading(T("Inventory limits", "Limites do inventário"), T("Steps are split to never go over these.", "As etapas são divididas para nunca passar disso."));
            var cap = cfg.CrystalCap;
            if (IntField(T("Limit per crystal", "Limite por cristal"), ref cap, 100, 1000, 200 * S, T("The game lets you carry up to 9,999 of each crystal.", "O jogo deixa carregar até 9.999 de cada cristal."))) cfg.CrystalCap = Math.Clamp(cap, 100, 9999);
            var m = cfg.CrystalMargin;
            if (IntField(T("Margin below the limit", "Folga abaixo do limite"), ref m, 100, 1000, 200 * S, T("Leaves room for crystals you already carry for other reasons.", "Deixa espaço para cristais que você já carrega por outros motivos."))) cfg.CrystalMargin = Math.Clamp(m, 0, 9000);
            var rs = cfg.ReserveSlots;
            if (IntField(T("Reserved inventory slots", "Espaços do inventário reservados"), ref rs, 1, 5, 200 * S, T("Slots the plugin never uses (for loot, cards, etc.).", "Espaços que o plugin nunca usa (para loot, cartas, etc.)."))) cfg.ReserveSlots = Math.Clamp(rs, 0, 130);
            var live = cfg.UseLiveFreeSlots;
            if (Widgets.Toggle("live", T("Use the current free slots", "Usar os espaços livres de agora"), ref live, T("On: counts the empty inventory slots at calculation time. Off: assumes all 140.", "Ligado: conta os espaços vazios do inventário no momento do cálculo. Desligado: considera os 140."))) cfg.UseLiveFreeSlots = live;
            Widgets.Muted(T($"Now: {CrystalBudget():N0} per crystal and {SlotBudget()} slots per step.", $"Agora: {CrystalBudget():N0} por cristal e {SlotBudget()} espaços por etapa."));
        });

        Section("##behav", () =>
        {
            Heading(T("Behavior", "Comportamento"));
            StockToggles("set");
            var dl = cfg.DepositLeftovers;
            if (Widgets.Toggle("left", T("Store leftovers between steps", "Guardar sobras entre etapas"), ref dl, T("Materials and intermediates the next step does not use go back to the retainers (keeps the inventory clean).", "Materiais e intermediários que a próxima etapa não usa voltam para os retainers (mantém o inventário limpo)."))) cfg.DepositLeftovers = dl;
            var dc = cfg.DepositCrystalsAtEnd;
            if (Widgets.Toggle("crys", T("Store crystals at the end", "Guardar os cristais no fim"), ref dc, T("When everything is done, returns leftover crystals to the retainers.", "Ao terminar tudo, devolve aos retainers os cristais que sobraram."))) cfg.DepositCrystalsAtEnd = dc;
            var lb = cfg.UseLifestreamBell;
            if (Widgets.Toggle("lb", T("Go to a bell with Lifestream (/li binn) if none is nearby", "Ir ao sino com Lifestream (/li binn) se não houver sino perto"), ref lb, T("Needs Lifestream. Off: the plugin pauses asking you to stand near a bell.", "Precisa do Lifestream. Desligado: o plugin pausa pedindo para você ficar perto de um sino."))) cfg.UseLifestreamBell = lb;
            QuickSynthToggle("setQs");
            var rt = cfg.MaxCraftRetries;
            if (Labeled(T("Retries if crafts are missing", "Novas tentativas se faltar craft"), 200 * S, id => ImGui.SliderInt(id, ref rt, 0, 3))) cfg.MaxCraftRetries = rt;
        });

        Section("##delays", () =>
        {
            Heading(T("Delays between retainers", "Atrasos entre retainers"), T("When switching retainers (and between steps) the plugin waits a random time between the minimum and maximum. Inside each retainer withdrawals are fast, like Artisan.", "Ao trocar de retainer (e entre etapas) o plugin espera um tempo sorteado entre o mínimo e o máximo. Dentro de cada retainer as retiradas são rápidas, como no Artisan."));
            var use = cfg.UseDelays;
            if (Widgets.Toggle("useDelays", T("Use random delays", "Usar atrasos aleatórios"), ref use)) cfg.UseDelays = use;
            using (ImRaii.Disabled(!cfg.UseDelays))
            {
                int min = cfg.DelayMin, max = cfg.DelayMax;
                ImGui.SetNextItemWidth(120 * S);
                if (ImGui.InputInt("##dmin", ref min, 100, 500)) { cfg.DelayMin = Math.Max(0, min); if (cfg.DelayMax < cfg.DelayMin) cfg.DelayMax = cfg.DelayMin; }
                ImGui.SameLine(); Widgets.Muted(T("to", "até")); ImGui.SameLine();
                ImGui.SetNextItemWidth(120 * S);
                if (ImGui.InputInt("##dmax", ref max, 100, 500)) cfg.DelayMax = Math.Max(cfg.DelayMin, max);
                ImGui.SameLine(); Widgets.Muted("ms");
            }
        });

        Section("##about", () =>
        {
            Heading(T("Commands", "Comandos"));
            foreach (var (cmd, what) in new[] { ("/aassist", T("opens or closes this window", "abre ou fecha esta janela")), ("/aassist pause", T("pauses or resumes", "pausa ou continua")),
                                                ("/aassist stop", T("stops the run", "para a execução")), ("/aassist dry", T("toggles simulation", "liga/desliga a simulação")) })
            {
                ImGui.TextUnformatted(cmd);
                if (Avail >= 150 * S + ImGui.CalcTextSize(what).X) { ImGui.SameLine(150 * S); Widgets.Muted(what); }
                else { ImGui.Indent(12 * S); Widgets.Muted(what); ImGui.Unindent(12 * S); }
            }
            ImGui.Dummy(new Vector2(0, 2 * S));
            Wrap(T("In Artisan, set up the solver, food/potion and repair: Crafting Assistant only says what to craft and how many.", "No Artisan, deixe configurados o solver, comida/poção e reparo: o Crafting Assistant só diz o que craftar e quanto."), Theme.TextMute);
        });
    }
}
