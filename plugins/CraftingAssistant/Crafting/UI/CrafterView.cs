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
    enum Page { List, Plan, Stock, Run }

    static (Page Page, FontAwesomeIcon Icon, string Title, string Hint)[] Nav => new[]
    {
        (Page.List, FontAwesomeIcon.ListUl, T("Products", "Produtos"), T("What to craft", "O que craftar")),
        (Page.Plan, FontAwesomeIcon.LayerGroup, T("Steps", "Etapas"), T("Split and materials", "Divisão e materiais")),
        (Page.Stock, FontAwesomeIcon.Warehouse, T("Stock", "Estoque"), T("Retainers and shortages", "Retainers e faltas")),
        (Page.Run, FontAwesomeIcon.Play, T("Run", "Execução"), T("Progress and control", "Andamento e controle")),
    };

    readonly CrafterConfig cfg; readonly GameData data; readonly StockTracker stock; readonly Runner runner;

    Page page = Page.List;
    string search = "", status = "";
    bool calculating;
    int startFrom;
    BatchPlan? plan;
    string planSig = "";
    volatile Tuple<BatchPlan, string>? pendingBox;
    bool adopted;   // plano vindo da aba Fazer tudo: não depende da lista desta aba

    static float S => Theme.Scale;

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

    // "por volta de sáb 16:13 (daqui a ~32 h 09 min)"; hoje mostra só a hora
    static string When(TimeSpan left)
    {
        var at = DateTime.Now + left;
        var day = at.Date == DateTime.Today ? "" : at.Date == DateTime.Today.AddDays(1) ? T("tomorrow ", "amanhã ") : at.ToString("ddd ", new System.Globalization.CultureInfo(Loc.Pt ? "pt-BR" : "en-US"));
        return T($"around {day}{at:HH:mm} (in ~{Dur(left)})", $"por volta de {day}{at:HH:mm} (daqui a ~{Dur(left)})");
    }

    static string Fmt(long n) => n >= 10_000 ? $"{n / 1000.0:0.#}k" : n.ToString("N0");

    // ícone + nome do item numa célula de tabela
    void ItemCell(uint id, Vector4? color = null)
    {
        Widgets.GameIcon(data.Icon(id), 20 * S, 4);
        ImGui.SameLine(0, 8 * S);
        ImGui.AlignTextToFramePadding();
        ImGui.PushStyleColor(ImGuiCol.Text, color ?? Theme.Text);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(data.Name(id));
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    // ===================== layout =====================
    bool compactSidebar;

    public void Draw()
    {
        if (pendingBox is { } pb && !runner.Running)
        {
            pendingBox = null;
            plan = pb.Item1; planSig = pb.Item2; startFrom = 0; adopted = false;
            runner.SetPlan(plan);
        }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var avail = ImGui.GetContentRegionAvail();
        compactSidebar = Plugin.Cfg.SidebarMode == "compact" || (Plugin.Cfg.SidebarMode != "full" && avail.X < 820 * S);
        var sidebarW = (compactSidebar ? 64 : 250) * S;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Sidebar);
        if (ImGui.BeginChild("##sidebar", new Vector2(sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
        {
            if (compactSidebar) DrawSidebarCompact(); else DrawSidebar();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        var dl = ImGui.GetWindowDrawList();
        var sbMax = ImGui.GetItemRectMax();
        dl.AddLine(new Vector2(sbMax.X, ImGui.GetItemRectMin().Y), sbMax, Theme.Border.U32());

        ImGui.SameLine(0, 0);
        var contentW = avail.X - sidebarW;
        if (ImGui.BeginChild("##content", new Vector2(contentW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
        {
            var pad = (contentW < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
            ImGui.SetCursorPos(pad);
            if (ImGui.BeginChild("##contentInner", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
            {
                switch (page)
                {
                    case Page.Plan: DrawPlan(); break;
                    case Page.Stock: DrawStock(); break;
                    case Page.Run: DrawRun(); break;
                    default: DrawList(); break;
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    // ===================== barra lateral =====================
    bool PlanStale => plan != null && !adopted && planSig != PlanInputsSig() && !runner.Running;

    // o que muda o resultado do cálculo: a lista e os checks de estoque
    string PlanInputsSig() => $"{EntriesSig()}|{cfg.UseFinalsFromStock}|{cfg.UseIntermediatesFromStock}";

    (string? Text, Vector4 Color) NavBadge(Page pg) =>
        pg == Page.List && cfg.Entries.Count > 0 ? (cfg.Entries.Count.ToString(), Theme.TextDim)
        : pg == Page.Plan && plan != null ? (plan.Batches.Count.ToString(), PlanStale ? Theme.Warning : Theme.Accent)
        : pg == Page.Stock && plan != null && plan.Missing.Count > 0 ? (plan.Missing.Count.ToString(), Theme.Danger)
        : (null, Theme.TextDim);

    void DrawSidebar()
    {
        var pad = 16 * S;
        var full = ImGui.GetContentRegionAvail();
        ImGui.SetCursorPos(new Vector2(pad, 14 * S));
        var innerW = full.X - pad * 2;

        ImGui.SetCursorPosX(pad);
        Widgets.Overline(T("Navigation", "Navegação"));
        foreach (var (pg, icon, title, hint) in Nav) DrawNav(pg, icon, title, hint, pad, innerW);

        var footerH = runner.Running ? 130 * S : 86 * S;
        ImGui.SetCursorPos(new Vector2(pad, MathF.Max(ImGui.GetCursorPosY() + 8 * S, full.Y - footerH)));
        DrawRunStatus(innerW, footerH - 14 * S);
    }

    void DrawNav(Page pg, FontAwesomeIcon icon, string title, string hint, float pad, float innerW)
    {
        var selected = page == pg;
        var dl = ImGui.GetWindowDrawList();
        ImGui.SetCursorPosX(pad - 6 * S);
        var pos = ImGui.GetCursorScreenPos();
        var w = innerW + 12 * S; var h = 50 * S;
        var max = pos + new Vector2(w, h);
        if (ImGui.InvisibleButton($"##nav{pg}", new Vector2(w, h))) page = pg;
        var hovered = ImGui.IsItemHovered();
        if (selected)
        {
            dl.AddRectFilled(pos, max, Theme.Surface2.U32(), 8 * S);
            dl.AddRectFilled(pos + new Vector2(0, 12 * S), new Vector2(pos.X + 3 * S, max.Y - 12 * S), Theme.Accent.U32(), 2 * S);
        }
        else if (hovered) dl.AddRectFilled(pos, max, Theme.Surface.U32(), 8 * S);

        var c = pos + new Vector2(26 * S, h / 2);
        dl.AddCircleFilled(c, 13 * S, (selected ? Theme.Accent : Theme.TextMute).Alpha(0.14f).U32());
        Widgets.DrawIconCentered(dl, c, icon, selected ? Theme.Accent : Theme.TextDim);

        var (badge, badgeCol) = NavBadge(pg);
        var badgeW = 0f;
        if (badge != null)
        {
            var ps = Widgets.PillSize(badge);
            badgeW = ps.X + 8 * S;
            Widgets.DrawPill(dl, new Vector2(max.X - 12 * S - ps.X, pos.Y + (h - ps.Y) / 2), badge, badgeCol);
        }
        var textW = w - 62 * S - badgeW;
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 8 * S), (selected ? Theme.Text : Theme.TextDim).U32(), Widgets.Ellipsize(title, textW));
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 27 * S), Theme.TextMute.U32(), Widgets.Ellipsize(hint, textW));
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    void DrawSidebarCompact()
    {
        var full = ImGui.GetContentRegionAvail();
        var dl = ImGui.GetWindowDrawList();
        var size = 40 * S;
        var x = (full.X - size) / 2;

        ImGui.SetCursorPos(new Vector2(x, 14 * S));

        foreach (var (pg, icon, title, hint) in Nav)
        {
            ImGui.SetCursorPosX(x);
            var pos = ImGui.GetCursorScreenPos();
            var selected = page == pg;
            if (ImGui.InvisibleButton($"##cnav{pg}", new Vector2(size))) page = pg;
            var hovered = ImGui.IsItemHovered();
            if (hovered) Widgets.Tooltip($"{title}\n{hint}");
            if (selected || hovered)
                dl.AddRectFilled(pos, pos + new Vector2(size), (selected ? Theme.Surface2 : Theme.Surface).U32(), 8 * S);
            if (selected)
                dl.AddRectFilled(new Vector2(pos.X - x + 2 * S, pos.Y + 10 * S), new Vector2(pos.X - x + 5 * S, pos.Y + size - 10 * S), Theme.Accent.U32(), 2 * S);
            Widgets.DrawIconCentered(dl, pos + new Vector2(size / 2), icon, selected ? Theme.Accent : Theme.TextDim);
            var (badge, badgeCol) = NavBadge(pg);
            if (badge != null) dl.AddCircleFilled(pos + new Vector2(size - 6 * S, 6 * S), 4 * S, badgeCol.U32());
            ImGui.Dummy(new Vector2(0, 2 * S));
        }

        var running = runner.Running;
        var (txt, col, sicon) = RunState();
        var footerH = (running ? 3 : 1) * (size + 6 * S) + 10 * S;
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY() + 8 * S, full.Y - footerH));
        ImGui.SetCursorPosX(x);
        var sp = ImGui.GetCursorScreenPos();
        dl.AddCircleFilled(sp + new Vector2(size / 2), 15 * S, col.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, sp + new Vector2(size / 2), sicon, col);
        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsItemHovered()) Widgets.Tooltip(running ? $"{txt}: " + T("step", "etapa") + $" {runner.BatchIndex + 1}" : txt);
        if (running)
        {
            ImGui.SetCursorPosX(x);
            if (runner.Paused || runner.PauseRequested)
            { if (Widgets.Button("csPause", FontAwesomeIcon.Play, null, ButtonKind.Primary, size, T("Resume", "Continuar"))) runner.Resume(); }
            else if (Widgets.Button("csPause", FontAwesomeIcon.Pause, null, ButtonKind.Secondary, size, T("Pause", "Pausar"))) runner.Pause();
            ImGui.SetCursorPosX(x);
            if (Widgets.Button("csStop", FontAwesomeIcon.Stop, null, ButtonKind.Danger, size, T("Stop", "Parar"))) runner.Stop();
        }
    }

    (string, Vector4, FontAwesomeIcon) RunState() =>
        !runner.Running ? (runner.Phase == Phase.Finished ? T("Finished", "Concluído") : T("Stopped", "Parado"), runner.Phase == Phase.Finished ? Theme.Success : Theme.TextMute,
                           runner.Phase == Phase.Finished ? FontAwesomeIcon.Check : FontAwesomeIcon.Stop)
        : runner.Paused ? (T("Paused", "Pausado"), Theme.Warning, FontAwesomeIcon.Pause)
        : runner.PauseRequested ? (T("Pausing...", "Pausando..."), Theme.Warning, FontAwesomeIcon.Pause)
        : (T("Running", "Executando"), Theme.Success, FontAwesomeIcon.Play);

    void DrawRunStatus(float w, float h)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        Widgets.DrawCard(dl, pos, pos + new Vector2(w, h));
        var running = runner.Running;
        var (txt, col, icon) = RunState();

        var c = pos + new Vector2(24 * S, 30 * S);
        dl.AddCircleFilled(c, 14 * S, col.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, col);
        var x = pos.X + 48 * S;
        var tw = w - 56 * S;
        dl.AddText(new Vector2(x, pos.Y + 12 * S), Theme.Text.U32(), Widgets.Ellipsize(txt, tw));
        var total = runner.Plan?.Batches.Count ?? 0;
        var sub = !running ? (runner.DryRun ? T("simulation on", "simulação ligada") : !ArtisanIpc.Available ? T("Artisan not loaded", "Artisan não carregado") : T("ready", "pronto"))
            : runner.PullMode ? T("pulling finished items from retainers", "puxando prontos dos retainers")
            : !runner.HasEstimate ? T($"step {runner.BatchIndex + 1}/{total}", $"etapa {runner.BatchIndex + 1}/{total}")
            : T($"step {runner.BatchIndex + 1}/{total} · ~{Dur(runner.Remaining())} left", $"etapa {runner.BatchIndex + 1}/{total} · restam ~{Dur(runner.Remaining())}");
        dl.AddText(new Vector2(x, pos.Y + 32 * S), (runner.DryRun || !ArtisanIpc.Available ? Theme.Warning : Theme.TextMute).U32(), Widgets.Ellipsize(sub, tw));

        if (running)
        {
            float frac = runner.TotalCrafts == 0 ? 0 : (float)runner.CraftsFinished / runner.TotalCrafts;
            Widgets.DrawProgress(dl, new Vector2(pos.X + 14 * S, pos.Y + 58 * S), new Vector2(w - 28 * S, 4 * S), frac, col);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 14 * S, pos.Y + 72 * S));
            var bw = (w - 28 * S - 8 * S) / 2;
            DrawPauseButton("sbPause", bw);
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("sbStop", FontAwesomeIcon.Stop, T("Stop", "Parar"), ButtonKind.Danger, bw)) runner.Stop();
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
    }

    void DrawPauseButton(string id, float width)
    {
        if (runner.Paused || runner.PauseRequested)
        {
            if (Widgets.Button(id, FontAwesomeIcon.Play, T("Resume", "Continuar"), ButtonKind.Primary, width,
                    runner.PauseRequested ? T("Cancels the requested pause.", "Cancela a pausa pedida.") : T("Continues where it stopped.", "Continua de onde parou."))) runner.Resume();
        }
        else if (Widgets.Button(id, FontAwesomeIcon.Pause, T("Pause", "Pausar"), ButtonKind.Secondary, width,
                     T("Pauses at the next safe point (between retainers or between recipes).", "Pausa no próximo ponto seguro (entre retainers ou entre receitas).")))
            runner.Pause();
    }

    // ===================== Produtos =====================
    void DrawList()
    {
        PageHeader(T("Products", "Produtos"), T("Add what you want to craft. Workshop projects (submarine parts, airship...) become the items their phases ask for.", "Adicione o que quer craftar. Projetos do workshop (peças de submarino, airship...) viram os itens que as fases pedem."));

        Card("##add", () =>
        {
            CardTitle(T("Add", "Adicionar"));
            var w = MathF.Min(420 * S, Avail);
            Widgets.SearchBox("search", ref search, T("Search recipe or workshop project...", "Buscar receita ou projeto do workshop..."), w);
            SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.FileImport, T("Import from Plan", "Importar do Planejar")), 8 * S);
            if (Widgets.Button("importCp", FontAwesomeIcon.FileImport, T("Import from Plan", "Importar do Planejar"), ButtonKind.Secondary, 0,
                    T("Copies one of the lists from the Plan tab.", "Copia uma das listas da aba Planejar."))) ImGui.OpenPopup("##cpLists");
            DrawPlannerListsPopup();

            if (search.Trim().Length >= 2)
            {
                var q = search.Trim();
                var results = data.Searchable.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => !e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(30).ToList();
                ImGui.Dummy(new Vector2(0, 2 * S));
                if (results.Count == 0) Widgets.Muted(T("Nothing found.", "Nada encontrado."));
                if (ImGui.BeginTable("##res", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
                    ImGui.TableSetupColumn(T("Type", "Tipo"), ImGuiTableColumnFlags.WidthFixed, 110 * S);
                    ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4 * S);
                    foreach (var r in results)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ItemCell(r.ItemId);
                        ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
                        Widgets.Pill(r.Kind == EntryKind.Workshop ? "Workshop" : $"{r.Job} {r.Level}", r.Kind == EntryKind.Workshop ? Theme.Violet : Theme.TextDim);
                        ImGui.TableNextColumn();
                        if (Widgets.Button($"add{r.ItemId}{r.Kind}", FontAwesomeIcon.Plus, null, ButtonKind.Primary, 0, T("Add", "Adicionar")))
                            AddEntry(r.ItemId, r.Kind, 1);
                    }
                    ImGui.EndTable();
                }
            }
        });

        Card("##entries", () =>
        {
            CardTitle(T("List", "Lista"), cfg.Entries.Count == 0 ? T("Empty. Search above or import from the Plan tab.", "Vazia. Busque acima ou importe da aba Planejar.") : T($"{cfg.Entries.Count} product(s). Shift + click on -/+ changes by 10.", $"{cfg.Entries.Count} produto(s). Shift + clique em -/+ muda de 10 em 10."));
            if (cfg.Entries.Count == 0) return;
            if (!ImGui.BeginTable("##ent", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn(T("Product", "Produto"), ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(T("Type", "Tipo"), ImGuiTableColumnFlags.WidthFixed, 110 * S);
            ImGui.TableSetupColumn(T("Quantity", "Quantidade"), ImGuiTableColumnFlags.WidthFixed, 130 * S);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4 * S);
            ImGui.TableHeadersRow();
            CraftEntry? remove = null;
            for (int i = 0; i < cfg.Entries.Count; i++)
            {
                var e = cfg.Entries[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ItemCell(e.ItemId);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
                Widgets.Pill(e.Kind == EntryKind.Workshop ? "Workshop" : data.JobOf(e.ItemId), e.Kind == EntryKind.Workshop ? Theme.Violet : Theme.TextDim);
                ImGui.TableNextColumn();
                var q = e.Quantity;
                using (ImRaii.Disabled(runner.Running))
                    if (Widgets.Stepper($"q{i}", ref q, 1, 99_999, 124 * S)) e.Quantity = q;
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(runner.Running))
                    if (Widgets.Button($"rm{i}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, T("Remove", "Remover"))) remove = e;
            }
            ImGui.EndTable();
            if (remove != null) cfg.Entries.Remove(remove);
        });

        if (cfg.Entries.Count > 0) Card("##stockList", DrawHaveCard);

        var ready = cfg.Entries.Count > 0 && !calculating && !runner.Running;
        if (Widgets.Button("calc", FontAwesomeIcon.LayerGroup, calculating ? T("Calculating...", "Calculando...") : T("Calculate steps", "Calcular etapas"), ButtonKind.Primary, 0,
                runner.Running ? T("Wait for the current run to finish.", "Espere a execução atual terminar.") : null, !ready))
            Calculate();
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Eraser, T("Clear list", "Limpar lista")), 8 * S);
        using (ImRaii.Disabled(runner.Running))
            if (Widgets.Button("clear", FontAwesomeIcon.Eraser, T("Clear list", "Limpar lista"), ButtonKind.Ghost) && ImGui.GetIO().KeyCtrl) cfg.Entries.Clear();
        Tip(T("Hold Ctrl and click to clear the whole list.", "Segure Ctrl e clique para apagar a lista inteira."));
        if (status != "") { ImGui.PushTextWrapPos(0); Widgets.Dim(status); ImGui.PopTextWrapPos(); }
    }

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
    List<(uint Id, long Target, long ToPull)> PullCandidates()
    {
        var list = new List<(uint, long, long)>();
        foreach (var (id, req) in Deliverables())
        {
            var inv = StockTracker.InInventory(id);
            var ret = stock.InRetainers(id);
            var target = Math.Min(req, inv + ret);
            if (target > inv) list.Add((id, target, target - inv));
        }
        return list;
    }

    void DrawHaveCard()
    {
        var rets = stock.Retainers.Count;
        CardTitle(T("What I already have", "O que já tenho"), rets == 0
            ? T("Counts inventory + read retainers. No retainer read yet: open each one at the bell once.", "Conta inventário + retainers lidos. Nenhum retainer lido ainda: abra cada um no sino uma vez.")
            : T($"Counts inventory + {rets} read retainer(s). Something changed? Recalculate the steps.", $"Conta inventário + {rets} retainer(s) lido(s). Mudou algo? Recalcule as etapas."));
        using (ImRaii.Disabled(runner.Running)) StockToggles("list");

        ImGui.Dummy(new Vector2(0, 4 * S));
        var cands = PullCandidates();
        long units = cands.Sum(c => c.ToPull);
        int slotsNeeded = cands.Sum(c => (int)((c.ToPull + data.StackSize(c.Id) - 1) / data.StackSize(c.Id)));
        int free = Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots() : 0;
        var tip = cands.Count == 0
            ? T("No finished list items in the read retainers.", "Nenhum item pronto da lista nos retainers lidos.")
            : T($"Goes to the bell and withdraws from the retainers the finished items the list delivers (for workshop projects, the phase items), up to the requested amount.\n\n{cands.Count} item(s), {units:N0} unit(s), ~{slotsNeeded} slot(s); you have {free} free. Brings what fits.", $"Vai ao sino e retira dos retainers os itens prontos que a lista entrega (para projetos do workshop, os itens das fases), até a quantidade pedida.\n\n{cands.Count} item(ns), {units:N0} unidade(s), ~{slotsNeeded} espaço(s); você tem {free} livre(s). Traz o que couber.");
        if (Widgets.Button("pull", FontAwesomeIcon.Download, T("Pull finished items to inventory", "Puxar prontos para o inventário"), ButtonKind.Secondary, 0, tip,
                runner.Running || cands.Count == 0))
        {
            runner.StartPull(cands.ToDictionary(c => c.Id, c => c.Target));
            page = Page.Run;
        }
        ImGui.SameLine(0, 10 * S); ImGui.AlignTextToFramePadding();
        if (cands.Count == 0) Widgets.Muted(T("nothing finished in the retainers", "nada pronto nos retainers"));
        else Widgets.Muted(T($"{cands.Count} item(s) · {Fmt(units)} units · ~{slotsNeeded} slots", $"{cands.Count} item(ns) · {Fmt(units)} un. · ~{slotsNeeded} espaços") + (slotsNeeded > free ? T(" (not everything fits)", " (não cabe tudo)") : ""));
        if (cands.Count > 0 && ImGui.TreeNodeEx(T("See what comes", "Ver o que vem") + "##pullList", ImGuiTreeNodeFlags.SpanAvailWidth))
        {
            ItemQtyList(cands.ToDictionary(c => c.Id, c => c.ToPull), Theme.Text);
            ImGui.TreePop();
        }
    }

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
                if (p.Targets.Count > 0) page = Page.Plan;
            }
            catch (Exception e) { status = T("Error: ", "Erro: ") + e.Message; Plugin.Log.Error(e, "Crafting Assistant: cálculo"); }
            finally { calculating = false; }
        });
    }

    // ===================== Etapas =====================
    void DrawPlan()
    {
        PageHeader(T("Steps", "Etapas"), T("Each step fits the inventory: the plugin stores what is done, withdraws only that step's materials and sends the recipes to Artisan.", "Cada etapa cabe no inventário: o plugin guarda o que terminou, retira só os materiais dela e manda as receitas ao Artisan."));
        var p = runner.Running ? runner.Plan : plan;
        if (p == null || p.Batches.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.LayerGroup, T("No split calculated", "Nenhuma divisão calculada"), T("Build the list in Products and click Calculate steps.", "Monte a lista em Produtos e clique em Calcular etapas."), height: ImGui.GetContentRegionAvail().Y - 60 * S);
            return;
        }

        var worst = p.Batches.OrderByDescending(b => b.MaxCrystal).First();
        var worstId = worst.Materials.Where(kv => GameData.IsCrystal(kv.Key)).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
        long totalCrystal = p.TotalMaterials.Where(kv => GameData.IsCrystal(kv.Key)).Sum(kv => kv.Value);
        KpiRow(
            (FontAwesomeIcon.LayerGroup, Theme.Accent, T("Steps", "Etapas"), p.Batches.Count.ToString(), runner.Running ? T($"{runner.DoneBatches.Count} done", $"{runner.DoneBatches.Count} feitas") : T("the fewest that fit", "o mínimo que cabe"), runner.Running ? (float)runner.DoneBatches.Count / p.Batches.Count : null),
            (FontAwesomeIcon.Hammer, Theme.Info, "Crafts", Fmt(p.Batches.Sum(b => b.TotalCrafts)), T($"{p.Targets.Count} product(s)", $"{p.Targets.Count} produto(s)"), null),
            (FontAwesomeIcon.Gem, Theme.Teal, T("Crystals per step", "Cristal por etapa"), Fmt(worst.MaxCrystal), (worstId != 0 ? $"{data.Name(worstId)} · " : "") + T("limit ", "limite ") + Fmt(p.CrystalBudget), p.CrystalBudget == 0 ? null : (float)worst.MaxCrystal / p.CrystalBudget),
            (FontAwesomeIcon.Box, Theme.Warning, T("Slots per step", "Espaços por etapa"), p.Batches.Max(b => b.PeakSlots).ToString(), T($"of {p.SlotBudget} free", $"de {p.SlotBudget} livres"), (float)p.Batches.Max(b => b.PeakSlots) / Math.Max(1, p.SlotBudget)));

        if (!ImGui.BeginChild("##batches", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        if (PlanStale)
            Card("##stale", () =>
            {
                CardTitle(T("The list changed", "A lista mudou"), T("Calculate again to update the steps.", "Calcule de novo para atualizar as etapas."));
                if (Widgets.Button("recalc", FontAwesomeIcon.Sync, T("Recalculate", "Recalcular"), ButtonKind.Primary, 0, null, calculating)) Calculate();
            }, Theme.Warning);

        if (p.Error != null) Card("##err", () => { CardTitle(T("Did not fit", "Não coube")); Wrap(p.Error, Theme.Danger); }, Theme.Danger);

        if (p.Missing.Count > 0)
            Card("##miss", () =>
            {
                CardTitle(T("Missing materials", "Faltam materiais"), T("Compared with inventory + retainers already read. Open the retainers at the bell to update, or buy what is missing (Buy tab).", "Comparado com inventário + retainers já lidos. Abra os retainers no sino para atualizar, ou compre o que falta (aba Comprar)."));
                ItemQtyList(p.Missing, Theme.Danger);
            }, Theme.Danger);

        if (p.NotCraftable.Count > 0)
            Card("##nc", () =>
            {
                CardTitle(T("No recipe", "Sem receita"), T("The workshop asks for these items, but they are not crafted: get them separately.", "O workshop pede estes itens, mas eles não são craftados: separe-os à parte."));
                ItemQtyList(p.NotCraftable, Theme.TextDim);
            }, Theme.Violet);

        if (p.AlreadyHave.Count > 0)
            Card("##have", () =>
            {
                CardTitle(T("Products already done", "Produtos já prontos"), T("You already have these; they will not be crafted again.", "Você já tem estes; não serão craftados de novo."));
                ItemQtyList(p.AlreadyHave, Theme.Success);
            }, Theme.Success);

        if (p.IntermediatesFromStock.Count > 0)
            Card("##haveInt", () =>
            {
                CardTitle(T("Intermediates from stock", "Intermediários do estoque"), T("You already have these finished: they are used in the steps instead of crafted (and their materials are not needed).", "Você já tem estes prontos: entram nas etapas no lugar do craft (e os materiais deles não são pedidos)."));
                ItemQtyList(p.IntermediatesFromStock, Theme.Success);
            }, Theme.Success);

        foreach (var b in p.Batches) DrawBatch(b);
        ImGui.EndChild();
    }

    void ItemQtyList(Dictionary<uint, long> items, Vector4 qtyColor)
    {
        bool two = Avail >= 640 * S;
        if (!ImGui.BeginTable($"##iq{items.GetHashCode()}", two ? 4 : 2, ImGuiTableFlags.SizingStretchProp)) return;
        for (int c = 0; c < (two ? 2 : 1); c++)
        {
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(T("Qty", "Qtd"), ImGuiTableColumnFlags.WidthFixed, 80 * S);
        }
        int i = 0;
        foreach (var (id, q) in items.OrderBy(kv => data.Name(kv.Key)))
        {
            if (i++ % (two ? 2 : 1) == 0) ImGui.TableNextRow();
            ImGui.TableNextColumn(); ItemCell(id);
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(qtyColor, q.ToString("N0"));
        }
        ImGui.EndTable();
    }

    void DrawBatch(Batch b)
    {
        bool isCur = runner.Running && runner.BatchIndex == b.Index && !runner.FinalSession;
        bool done = runner.DoneBatches.Contains(b.Index);
        Card($"##batch{b.Index}", () =>
        {
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            var r = 13 * S;
            var col = isCur ? Theme.Accent : done ? Theme.Success : Theme.TextDim;
            dl.AddCircleFilled(p + new Vector2(r, r), r, col.Alpha(0.18f).U32());
            var num = (b.Index + 1).ToString(); var ns = ImGui.CalcTextSize(num);
            dl.AddText(p + new Vector2(r, r) - ns / 2, col.U32(), num);
            ImGui.Dummy(new Vector2(2 * r, 2 * r));
            ImGui.SameLine(0, 10 * S);
            var y0 = ImGui.GetCursorPosY();
            using (Plugin.Fonts.Title.Push()) ImGui.TextColored(Theme.Text, T("Step ", "Etapa ") + (b.Index + 1));
            if (isCur)
            {
                ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y0 + 3 * S);
                Widgets.Pill(runner.Phase == Phase.Craft ? T("crafting", "craftando") : T("at the retainers", "nos retainers"), Theme.Accent, runner.Phase == Phase.Craft ? FontAwesomeIcon.Hammer : FontAwesomeIcon.Warehouse);
            }
            else if (done) { ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill(T("done", "concluída"), Theme.Success, FontAwesomeIcon.Check); }

            var right = T($"{b.TotalCrafts:N0} crafts  ·  {b.PeakSlots} slots  ·  {Fmt(b.MaxCrystal)} crystals", $"{b.TotalCrafts:N0} crafts  ·  {b.PeakSlots} espaços  ·  {Fmt(b.MaxCrystal)} cristais");
            var rw = ImGui.CalcTextSize(right).X;
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X >= rw + 8 * S)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - rw);
                ImGui.SetCursorPosY(y0 + 4 * S);
            }
            else ImGui.NewLine();
            Widgets.Muted(right);

            Wrap(T("Makes: ", "Produz: ") + string.Join(", ", b.Outputs.OrderBy(kv => data.Name(kv.Key)).Select(kv => $"{kv.Value:N0}x {data.Name(kv.Key)}")), Theme.TextDim);

            ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
            if (ImGui.TreeNodeEx(T("Materials to have in inventory", "Materiais a ter no inventário") + $" ({b.Materials.Count})##m{b.Index}", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                ItemQtyList(b.Materials, Theme.Text);
                ImGui.TreePop();
            }
            if (ImGui.TreeNodeEx(T($"Craft order ({b.Crafts.Count} recipes)", $"Ordem de craft ({b.Crafts.Count} receitas)") + $"##c{b.Index}", ImGuiTreeNodeFlags.SpanAvailWidth | (isCur ? ImGuiTreeNodeFlags.DefaultOpen : 0)))
            {
                DrawCraftTable(b);
                ImGui.TreePop();
            }
            ImGui.PopStyleColor();
        }, isCur ? Theme.Accent : done ? Theme.Success : null);
    }

    void DrawCraftTable(Batch b)
    {
        bool narrow = Avail < 520 * S;
        if (!ImGui.BeginTable($"##ct{b.Index}", narrow ? 3 : 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(T("Recipe", "Receita"), ImGuiTableColumnFlags.WidthStretch, 3f);
        if (!narrow) ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 60 * S);
        ImGui.TableSetupColumn("Crafts", ImGuiTableColumnFlags.WidthFixed, 110 * S);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, narrow ? 26 * S : 110 * S);
        ImGui.TableHeadersRow();
        for (int i = 0; i < b.Crafts.Count; i++)
        {
            var c = b.Crafts[i];
            var st = runner.Steps.GetValueOrDefault((b.Index, i));
            if (runner.DoneBatches.Contains(b.Index)) st = StepState.Done;
            ImGui.TableNextRow();
            if (st == StepState.Crafting) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Theme.Accent.Alpha(0.14f).U32());
            ImGui.TableNextColumn(); ItemCell(c.ItemId, st == StepState.Done ? Theme.Success : st == StepState.Failed ? Theme.Danger : null);
            if (!narrow)
            {
                ImGui.TableNextColumn();
                if (c.Job >= 0) { Widgets.GameIcon(GameData.JobIcon(c.Job), 20 * S, 4); Tip(GameData.JobAbbr[c.Job]); }
            }
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
            var doneN = runner.DoneOf(b.Index, i);
            Widgets.Dim(st is StepState.Pending ? $"{c.Crafts:N0}x" + (c.Yield > 1 ? $" (={c.Crafts * c.Yield:N0})" : "") : $"{Math.Min(doneN, c.Crafts):N0}/{c.Crafts:N0}");
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
            var (txt, col, icon) = st switch
            {
                StepState.Done => (T("Done", "Feito"), Theme.Success, FontAwesomeIcon.Check),
                StepState.Crafting => (T("Crafting", "Craftando"), Theme.Accent, FontAwesomeIcon.Hammer),
                StepState.Failed => (T("Short", "Faltou"), Theme.Danger, FontAwesomeIcon.ExclamationTriangle),
                _ => (T("Pending", "Pendente"), Theme.TextMute, FontAwesomeIcon.Clock),
            };
            if (narrow) { Widgets.Icon(icon, col); Tip(txt); } else Widgets.Pill(txt, col, icon);
        }
        ImGui.EndTable();
    }

    // ===================== Estoque =====================
    void DrawStock()
    {
        PageHeader(T("Stock", "Estoque"), T("The game only shows what a retainer has when it is opened. Open each one at the bell once; the plugin updates by itself during the run.", "O jogo só mostra o que um retainer tem quando ele é aberto. Abra cada um no sino uma vez; o plugin atualiza sozinho durante a execução."));
        var rets = stock.Retainers;
        TimeSpan? oldest = rets.Count == 0 ? null : DateTime.UtcNow - rets.Values.Min(r => r.Updated);
        var p = runner.Running ? runner.Plan : plan;
        KpiRow(
            (FontAwesomeIcon.Users, Theme.Info, T("Retainers read", "Retainers lidos"), rets.Count.ToString(),
                oldest is { } o ? T("oldest ", "mais antigo há ") + (o.TotalHours >= 1 ? $"{(int)o.TotalHours} h" : $"{(int)o.TotalMinutes} min") + T(" ago", "") : T("open them at the bell", "abra-os no sino"), null),
            (FontAwesomeIcon.Box, Theme.Warning, T("Free slots", "Espaços livres"), Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots().ToString() : "—", T("reserve ", "reserva ") + cfg.ReserveSlots, null),
            (FontAwesomeIcon.ExclamationTriangle, p?.Missing.Count > 0 ? Theme.Danger : Theme.Success, T("Missing materials", "Materiais faltando"), (p?.Missing.Count ?? 0).ToString(), p == null ? T("calculate the steps", "calcule as etapas") : T("kinds", "tipos"), null),
            (FontAwesomeIcon.Archive, Theme.Teal, T("Retainer space", "Espaço nos retainers"), rets.Values.Where(r => r.FreeSlots >= 0).Sum(r => r.FreeSlots).ToString(), T("free slots", "espaços livres"), null));

        bool twoCols = ImGui.GetContentRegionAvail().X >= 860 * S;
        if (twoCols)
        {
            var avail = ImGui.GetContentRegionAvail();
            var rightW = MathF.Min(340 * S, avail.X * 0.34f);
            if (ImGui.BeginChild("##stL", new Vector2(avail.X - rightW - 16 * S, avail.Y), false)) DrawMaterialsTable(p);
            ImGui.EndChild();
            ImGui.SameLine(0, 16 * S);
            if (ImGui.BeginChild("##stR", new Vector2(rightW, avail.Y), false)) Card("##rets", DrawRetainers);
            ImGui.EndChild();
        }
        else
        {
            if (!ImGui.BeginChild("##st", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }
            DrawMaterialsTable(p);
            Card("##rets", DrawRetainers);
            ImGui.EndChild();
        }
    }

    void DrawMaterialsTable(BatchPlan? p)
    {
        Card("##mats", () =>
        {
            CardTitle(T("Plan materials", "Materiais do plano"), p == null ? T("Calculate the steps to see the materials.", "Calcule as etapas para ver os materiais.") : T("Total of all steps compared with what you have.", "Total de todas as etapas comparado com o que você tem."));
            if (p == null) return;
            bool split = Avail >= 600 * S;
            if (!ImGui.BeginTable("##mt", split ? 5 : 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn("Material", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(T("Needed", "Precisa"), ImGuiTableColumnFlags.WidthStretch, 1f);
            if (split)
            {
                ImGui.TableSetupColumn(T("Inventory", "Inventário"), ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Retainers", ImGuiTableColumnFlags.WidthStretch, 1f);
            }
            ImGui.TableSetupColumn(T("Missing", "Falta"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableHeadersRow();
            foreach (var (id, q) in p.TotalMaterials.OrderBy(kv => GameData.IsCrystal(kv.Key) ? 0 : 1).ThenBy(kv => data.Name(kv.Key)))
            {
                var inv = StockTracker.InInventory(id); var ret = stock.InRetainers(id);
                var miss = Math.Max(0, q - inv - ret);
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ItemCell(id);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(q.ToString("N0"));
                if (split)
                {
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim(inv.ToString("N0"));
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Widgets.Dim(ret.ToString("N0"));
                }
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
                if (miss == 0) Widgets.Pill("ok", Theme.Success, FontAwesomeIcon.Check);
                else ImGui.TextColored(Theme.Danger, miss.ToString("N0"));
                if (!split && ImGui.IsItemHovered()) Widgets.Tooltip(T("Inventory", "Inventário") + $": {inv:N0}\nRetainers: {ret:N0}");
            }
            ImGui.EndTable();
        });
    }

    void DrawRetainers()
    {
        var rets = stock.Retainers;
        CardTitle("Retainers", rets.Count == 0 ? T("None read yet: open each one at the bell.", "Nenhum lido ainda: abra cada um no sino.") : T("Last read of each one.", "Última leitura de cada um."));
        ulong? forget = null;
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? T("now", "agora") : age.TotalHours < 1 ? T($"{(int)age.TotalMinutes} min ago", $"há {(int)age.TotalMinutes} min") : age.TotalDays < 1 ? T($"{(int)age.TotalHours} h ago", $"há {(int)age.TotalHours} h") : T($"{(int)age.TotalDays} d ago", $"há {(int)age.TotalDays} d");
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(r.Name);
            ImGui.SameLine(); Widgets.Muted($"{r.Items.Count} " + T("items", "itens") + " · " + (r.FreeSlots >= 0 ? $"{r.FreeSlots} " + T("free", "livres") + " · " : "") + ageText);
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.GetFrameHeight());
            if (Widgets.Button($"fr{rid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, T("Forget this retainer (comes back when you open it again)", "Esquecer este retainer (volta quando você abrir de novo)"))) forget = rid;
        }
        if (forget is { } f) stock.Forget(f);
    }

    // ===================== Execução =====================
    void DrawRun()
    {
        PageHeader(T("Run", "Execução"), T("Follow, pause and resume. Stay near a summoning bell, with Artisan loaded.", "Acompanhe, pause e continue. Fique perto de um sino de retainer, com o Artisan carregado."));
        var p = runner.Plan;
        var running = runner.Running;
        int batches = p?.Batches.Count ?? 0;
        KpiRow(
            (FontAwesomeIcon.LayerGroup, Theme.Accent, T("Steps", "Etapas"), batches == 0 ? "—" : $"{runner.DoneBatches.Count}/{batches}", running ? T("now: ", "agora: ") + (runner.BatchIndex + 1) : "", batches == 0 ? null : (float)runner.DoneBatches.Count / batches),
            (FontAwesomeIcon.Hammer, Theme.Info, "Crafts", Fmt(runner.CraftsFinished), T("of ", "de ") + Fmt(runner.TotalCrafts), runner.TotalCrafts == 0 ? null : (float)runner.CraftsFinished / runner.TotalCrafts),
            (FontAwesomeIcon.Clock, Theme.Violet, T("Time", "Tempo"), Dur(runner.Elapsed), running && runner.HasEstimate ? T($"~{Dur(runner.Remaining())} left", $"restam ~{Dur(runner.Remaining())}") : "", null),
            (FontAwesomeIcon.Warehouse, Theme.Teal, "Retainers", $"{runner.Withdrawals}", T($"withdrawn · {runner.DepositsMade} stored", $"retiradas · {runner.DepositsMade} guardados"), null));

        Card("##now", () =>
        {
            var (txt, col, _) = RunState();
            var head = running && !runner.Paused && !runner.PauseRequested ? PhaseText() : txt;
            Widgets.FontText(Plugin.Fonts.Title, head, running ? col : Theme.Text);
            if (runner.CurrentLabel != "") Widgets.Dim(runner.CurrentLabel);
            else Widgets.Muted(p == null ? T("Calculate the steps to start.", "Calcule as etapas para começar.") : runner.Phase == Phase.Finished ? T("Everything crafted and stored.", "Tudo craftado e guardado.") : T("Ready to start.", "Pronto para começar."));
            if (running && !runner.PullMode && !runner.HasEstimate)
                Widgets.Muted(T("The estimate appears after the first crafts.", "A estimativa aparece depois dos primeiros crafts."));
            if (running && runner.HasEstimate && !runner.PullMode)
            {
                if (p != null && p.Batches.Count > 1)
                    Widgets.Muted(T("This step ends ", "Esta etapa termina ") + When(runner.BatchRemaining()));
                Widgets.Muted(T("Everything ends ", "Tudo termina ") + When(runner.Remaining()));
            }
            if (!ArtisanIpc.Available) Wrap(T("Artisan is not loaded: install/enable it to craft.", "O Artisan não está carregado: instale/ative para craftar."), Theme.Danger);
            if (!running && p?.Missing.Count > 0) Wrap(T($"Warning: {p.Missing.Count} material(s) missing in the read stock (see Steps).", $"Atenção: faltam {p.Missing.Count} material(is) no estoque lido (veja Etapas)."), Theme.Warning);
            ImGui.Dummy(new Vector2(0, 4 * S));

            if (!running)
            {
                var canStart = p != null && p.Batches.Count > 0 && (runner.DryRun || ArtisanIpc.Available) && !PlanStale;
                if (Widgets.Button("start", FontAwesomeIcon.Play, runner.DryRun ? T("Start simulation", "Iniciar simulação") : T("Start", "Iniciar"), ButtonKind.Primary, 180 * S,
                        canStart ? null : PlanStale ? T("The list changed: recalculate the steps.", "A lista mudou: recalcule as etapas.") : T("Calculate the steps and load Artisan.", "Calcule as etapas e carregue o Artisan."), !canStart))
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
            else
            {
                DrawPauseButton("runPause", 160 * S);
                SameLineIf(120 * S, 8 * S);
                if (Widgets.Button("runStop", FontAwesomeIcon.Stop, T("Stop", "Parar"), ButtonKind.Danger, 120 * S, T("Stops for good. To resume later, use \"Start at step\".", "Para de vez. Para retomar depois, use \"Começar na etapa\"."))) runner.Stop();
            }
            ImGui.Dummy(new Vector2(0, 2 * S));
            var dry = runner.DryRun;
            using (ImRaii.Disabled(running))
                if (Widgets.Toggle("dry", T("Simulation (no retainer actions, no crafting)", "Simulação (não mexe nos retainers nem crafta)"), ref dry, T("Goes through the steps only writing in chat what it would do.", "Percorre as etapas só escrevendo no chat o que faria."))) runner.DryRun = dry;
            QuickSynthToggle("runQs");
        }, running ? (runner.Paused ? Theme.Warning : Theme.Success) : null);

        if (!ImGui.BeginChild("##log", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }
        Card("##logc", () =>
        {
            CardTitle(T("Log", "Registro"), runner.Log.Count == 0 ? T("Nothing yet.", "Nada ainda.") : null);
            for (int i = runner.Log.Count - 1, n = 0; i >= 0 && n < 120; i--, n++)
            {
                var l = runner.Log[i];
                var c = l.Kind switch { LogKind.Good => Theme.Success, LogKind.Warn => Theme.Warning, LogKind.Error => Theme.Danger, _ => Theme.TextDim };
                Widgets.Muted(l.Time.ToString("HH:mm:ss")); ImGui.SameLine(0, 10 * S);
                Wrap(l.Text, c);
            }
        });
        ImGui.EndChild();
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
        if (!ImGui.BeginChild("##set", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        Card("##limits", () =>
        {
            CardTitle(T("Inventory limits", "Limites do inventário"), T("Steps are split to never go over these.", "As etapas são divididas para nunca passar disso."));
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

        Card("##behav", () =>
        {
            CardTitle(T("Behavior", "Comportamento"));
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

        Card("##delays", () =>
        {
            CardTitle(T("Delays between retainers", "Atrasos entre retainers"), T("When switching retainers (and between steps) the plugin waits a random time between the minimum and maximum. Inside each retainer withdrawals are fast, like Artisan.", "Ao trocar de retainer (e entre etapas) o plugin espera um tempo sorteado entre o mínimo e o máximo. Dentro de cada retainer as retiradas são rápidas, como no Artisan."));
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

        Card("##about", () =>
        {
            CardTitle(T("Commands and dependencies", "Comandos e dependências"));
            foreach (var (cmd, what) in new[] { ("/aassist", T("opens or closes this window", "abre ou fecha esta janela")), ("/aassist pause", T("pauses or resumes", "pausa ou continua")),
                                                ("/aassist stop", T("stops the run", "para a execução")), ("/aassist dry", T("toggles simulation", "liga/desliga a simulação")) })
            {
                ImGui.TextUnformatted(cmd);
                if (Avail >= 150 * S + ImGui.CalcTextSize(what).X) { ImGui.SameLine(150 * S); Widgets.Muted(what); }
                else { ImGui.Indent(12 * S); Widgets.Muted(what); ImGui.Unindent(12 * S); }
            }
            ImGui.Dummy(new Vector2(0, 4 * S));
            foreach (var (name, internalName, need, required) in new[] { ("Artisan", "Artisan", T("required: does the crafts", "obrigatório: faz os crafts"), true), ("Lifestream", "Lifestream", T("optional: go to the bell", "opcional: ir ao sino"), false) })
            {
                var ok = Game.PluginLoaded(internalName);
                Widgets.Pill(ok ? T("loaded", "carregado") : T("missing", "ausente"), ok ? Theme.Success : (required ? Theme.Danger : Theme.TextMute), ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times);
                ImGui.SameLine(0, 8 * S); ImGui.TextUnformatted(name); ImGui.SameLine(); Widgets.Muted(need);
            }
            ImGui.Dummy(new Vector2(0, 2 * S));
            Wrap(T("In Artisan, set up the solver, food/potion and repair: Crafting Assistant only says what to craft and how many.", "No Artisan, deixe configurados o solver, comida/poção e reparo: o Crafting Assistant só diz o que craftar e quanto."), Theme.TextMute);
        });
        ImGui.EndChild();
    }
}
