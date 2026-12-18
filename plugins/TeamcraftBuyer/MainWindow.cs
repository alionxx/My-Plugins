using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Item = Lumina.Excel.Sheets.Item;
using TeamcraftBuyer.UI;
namespace TeamcraftBuyer;

public class MainWindow : Window
{
    enum Page { List, Route, Crystals, Run, Settings }

    static readonly (Page Page, FontAwesomeIcon Icon, string Title, string Hint)[] Nav =
    {
        (Page.List, FontAwesomeIcon.ListUl, "Lista", "Servidor e itens"),
        (Page.Route, FontAwesomeIcon.Route, "Rota", "Paradas e preços"),
        (Page.Crystals, FontAwesomeIcon.Gem, "Cristais", "Meta, retainers e limite"),
        (Page.Run, FontAwesomeIcon.Play, "Execução", "Andamento e controle"),
        (Page.Settings, FontAwesomeIcon.Cog, "Configurações", "Limites e atrasos"),
    };

    readonly AutoBuyer buyer; readonly Configuration cfg; readonly CrystalTracker crystals; readonly Action saveCfg;

    // estado da UI
    Page page = Page.List;
    string input = "", homeDc = "Dynamis", homeWorld = "", status = "";
    bool loading, crossDc, metaLoading;
    DateTime metaRetryAt;
    int dcPenalty = 200_000, worldPenalty = 20_000, maxOverspend = 5_000;
    PlanResult? plan; List<Need> needs = new(); RunKind planKind = RunKind.Items;
    string scrolledTo = "";

    // salvamento automatico
    string lastSig = ""; DateTime lastChange; bool dirty;

    static float S => Theme.Scale;

    public MainWindow(AutoBuyer b, Configuration c, CrystalTracker t, Action save)
        : base("Teamcraft Buyer###TCB", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        buyer = b; cfg = c; crystals = t; saveCfg = save;
        Size = new Vector2(1080, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(900, 580), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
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
        $"{buyer.CrystalMargin}|{cfg.UseVendors}|{string.Join(",", cfg.CrystalTargets.Select(kv => $"{kv.Key}:{kv.Value}"))}|{input}";

    // grava 1s depois da ultima alteracao (evita escrever a cada tecla)
    void AutoSave()
    {
        var sig = Signature();
        if (sig != lastSig) { lastSig = sig; lastChange = DateTime.UtcNow; dirty = true; }
        if (dirty && DateTime.UtcNow - lastChange > TimeSpan.FromSeconds(1)) FlushSave();
    }

    public void FlushSave()
    {
        try { StoreConfig(); saveCfg(); dirty = false; } catch { }
    }

    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    // ---------- componentes ----------
    static string Dur(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";

    static void Tip(string text) { if (ImGui.IsItemHovered()) Widgets.Tooltip(text); }

    // Cartao com altura automatica: usa a altura do conteudo medida no frame anterior.
    static readonly Dictionary<string, float> CardHeights = new();

    static void Card(string id, Action body, Vector4? accent = null)
    {
        var pad = new Vector2(18, 14) * S;
        var h = CardHeights.TryGetValue(id, out var known) ? known : 60 * S;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.BorderSoft);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        if (ImGui.BeginChild(id, new Vector2(-1, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (accent is { } a)
            {
                var p = ImGui.GetWindowPos(); var sz = ImGui.GetWindowSize();
                ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(0, 12 * S), new Vector2(p.X + 3 * S, p.Y + sz.Y - 12 * S), a.U32(), 2 * S);
            }
            body();
            CardHeights[id] = MathF.Max(24 * S, ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    static void CardTitle(string title, string? sub = null)
    {
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        if (sub != null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.TextMute, sub);
            ImGui.PopTextWrapPos();
        }
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    static void PageHeader(string title, string sub)
    {
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.TextMute, sub);
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new Vector2(0, 6 * S));
    }

    static void Kpi(ImDrawListPtr dl, Vector2 pos, float w, float h, FontAwesomeIcon icon, Vector4 color,
                    string label, string value, string caption, float? progress)
    {
        var max = pos + new Vector2(w, h);
        Widgets.DrawCard(dl, pos, max);
        var c = pos + new Vector2(30 * S, 28 * S);
        dl.AddCircleFilled(c, 14 * S, color.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, color);
        dl.AddText(new Vector2(pos.X + 52 * S, c.Y - ImGui.GetTextLineHeight() / 2), Theme.TextDim.U32(), Widgets.Ellipsize(label, w - 64 * S));
        Vector2 vs;
        using (Plugin.Fonts.Display.Push())
        {
            vs = ImGui.CalcTextSize(value);
            dl.AddText(new Vector2(pos.X + 16 * S, pos.Y + 44 * S), Theme.Text.U32(), value);
        }
        if (caption.Length > 0)
            dl.AddText(new Vector2(pos.X + 16 * S + vs.X + 8 * S, pos.Y + 44 * S + vs.Y - ImGui.GetTextLineHeight() - 6 * S),
                Theme.TextMute.U32(), Widgets.Ellipsize(caption, w - vs.X - 40 * S));
        if (progress is { } p)
            Widgets.DrawProgress(dl, new Vector2(pos.X + 16 * S, max.Y - 12 * S), new Vector2(w - 32 * S, 4 * S), p, p >= 0.999f ? Theme.Success : color);
    }

    static void KpiRow(params (FontAwesomeIcon Icon, Vector4 Color, string Label, string Value, string Caption, float? Progress)[] k)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var gap = 12 * S; var h = 96 * S;
        var w = (avail - gap * (k.Length - 1)) / k.Length;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < k.Length; i++)
            Kpi(dl, start + new Vector2((w + gap) * i, 0), w, h, k[i].Icon, k[i].Color, k[i].Label, k[i].Value, k[i].Caption, k[i].Progress);
        ImGui.Dummy(new Vector2(avail, h));
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    static bool IntField(string label, ref int v, int step, int stepFast, float width, string? tip = null)
    {
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputInt(label, ref v, step, stepFast);
        if (changed) v = Math.Max(0, v);
        if (tip != null) Tip(tip);
        return changed;
    }

    static string FmtGil(long g) => g >= 1_000_000 ? $"{g / 1_000_000.0:0.##}M" : g >= 10_000 ? $"{g / 1000.0:0.#}k" : g.ToString("N0");

    void EnsureMeta()
    {
        if (Universalis.WorldDc.Count > 0 || metaLoading || DateTime.UtcNow < metaRetryAt) return;
        metaLoading = true;
        _ = Task.Run(async () =>
        {
            try { await Universalis.LoadMeta(); }
            catch (Exception e) { status = "Erro ao carregar servidores: " + e.Message; metaRetryAt = DateTime.UtcNow.AddSeconds(15); }
            finally { metaLoading = false; }
        });
    }

    // ===================== layout =====================
    public override void Draw()
    {
        EnsureMeta();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var avail = ImGui.GetContentRegionAvail();
        var sidebarW = 250 * S;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Sidebar);
        if (ImGui.BeginChild("##sidebar", new Vector2(sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
            DrawSidebar();
        ImGui.EndChild();
        ImGui.PopStyleColor();

        var dl = ImGui.GetWindowDrawList();
        var sbMax = ImGui.GetItemRectMax();
        dl.AddLine(new Vector2(sbMax.X, ImGui.GetItemRectMin().Y), sbMax, Theme.Border.U32());

        ImGui.SameLine(0, 0);
        if (ImGui.BeginChild("##content", new Vector2(avail.X - sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
        {
            var pad = new Vector2(26, 22) * S;
            ImGui.SetCursorPos(pad);
            if (ImGui.BeginChild("##contentInner", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
            {
                switch (page)
                {
                    case Page.Route: DrawRoute(); break;
                    case Page.Crystals: DrawCrystals(); break;
                    case Page.Run: DrawRun(); break;
                    case Page.Settings: DrawSettings(); break;
                    default: DrawList(); break;
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        AutoSave();
    }

    // ===================== barra lateral =====================
    void DrawSidebar()
    {
        var pad = 16 * S;
        var full = ImGui.GetContentRegionAvail();
        ImGui.SetCursorPos(new Vector2(pad, 20 * S));
        var innerW = full.X - pad * 2;

        // marca
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var logo = 38 * S;
        dl.AddRectFilled(p, p + new Vector2(logo), Theme.Accent.U32(), 10 * S);
        dl.AddRectFilled(p, p + new Vector2(logo, logo / 2), Vector4.One.Alpha(0.12f).U32(), 10 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(logo / 2), FontAwesomeIcon.ShoppingCart, Theme.AccentText);
        var tx = p.X + logo + 12 * S;
        float th;
        using (Plugin.Fonts.Heading.Push())
        {
            dl.AddText(new Vector2(tx, p.Y - 2 * S), Theme.Text.U32(), "TEAMCRAFT BUYER");
            th = ImGui.GetTextLineHeight();
        }
        dl.AddText(new Vector2(tx, p.Y + th - 4 * S), Theme.TextMute.U32(), "Rota de compras mais barata");
        ImGui.Dummy(new Vector2(innerW, logo));
        ImGui.Dummy(new Vector2(0, 14 * S));

        ImGui.SetCursorPosX(pad);
        Widgets.Overline("Navegação");

        foreach (var (pg, icon, title, hint) in Nav) DrawNav(pg, icon, title, hint, pad, innerW);

        // rodape: estado da execucao
        var footerH = buyer.State == Step.Idle ? 86 * S : 130 * S;
        ImGui.SetCursorPos(new Vector2(pad, full.Y - footerH));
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
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 8 * S), (selected ? Theme.Text : Theme.TextDim).U32(), title);
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 27 * S), Theme.TextMute.U32(), hint);

        // contador a direita
        string? badge = null;
        if (pg == Page.Route && plan != null) badge = (plan.Stops.Count + (plan.Vendor.Count > 0 ? 1 : 0)).ToString();
        if (pg == Page.Crystals && CrystalsMissingKinds() is var m && m > 0) badge = m.ToString();
        if (badge != null)
        {
            var ps = Widgets.PillSize(badge);
            Widgets.DrawPill(dl, new Vector2(max.X - 12 * S - ps.X, pos.Y + (h - ps.Y) / 2), badge, pg == Page.Crystals ? Theme.Teal : Theme.TextDim);
        }
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    void DrawRunStatus(float w, float h)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        Widgets.DrawCard(dl, pos, max);

        var running = buyer.State != Step.Idle;
        var (txt, col, icon) = !running ? ("Parado", Theme.TextMute, FontAwesomeIcon.Stop)
            : buyer.Paused ? ("Pausado", Theme.Warning, FontAwesomeIcon.Pause)
            : buyer.PauseRequested ? ("Pausando...", Theme.Warning, FontAwesomeIcon.Pause)
            : ("Executando", Theme.Success, FontAwesomeIcon.Play);

        var c = pos + new Vector2(24 * S, 30 * S);
        dl.AddCircleFilled(c, 14 * S, col.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, col);
        var x = pos.X + 48 * S;
        dl.AddText(new Vector2(x, pos.Y + 12 * S), Theme.Text.U32(), txt);
        var sub = !running ? (buyer.DryRun ? "simulação ligada" : "pronto para comprar") : $"restam ~{Dur(buyer.Remaining())}";
        dl.AddText(new Vector2(x, pos.Y + 32 * S), (buyer.DryRun ? Theme.Warning : Theme.TextMute).U32(), sub);

        if (running)
        {
            int total = Math.Max(1, buyer.ClicksTotal);
            Widgets.DrawProgress(dl, new Vector2(pos.X + 14 * S, pos.Y + 58 * S), new Vector2(w - 28 * S, 4 * S), Math.Min(1f, (float)buyer.ClicksDone / total), col);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 14 * S, pos.Y + 72 * S));
            var bw = (w - 28 * S - 8 * S) / 2;
            DrawPauseButton("sbPause", bw);
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("sbStop", FontAwesomeIcon.Stop, "Parar", ButtonKind.Danger, bw)) buyer.Stop();
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
    }

    void DrawPauseButton(string id, float width)
    {
        if (buyer.Paused || buyer.PauseRequested)
        {
            if (Widgets.Button(id, FontAwesomeIcon.Play, "Continuar", ButtonKind.Primary, width,
                    buyer.PauseRequested ? "Cancela a pausa pedida." : "Continua de onde parou.")) buyer.Resume();
        }
        else if (Widgets.Button(id, FontAwesomeIcon.Pause, "Pausar", ButtonKind.Secondary, width,
                     "Pausa no próximo ponto seguro (nunca no meio de uma compra). Continuar retoma de onde parou."))
            buyer.Pause();
    }

    // ===================== Lista =====================
    void DrawList()
    {
        PageHeader("Lista de compras", "Escolha seu servidor, defina os limites e cole a lista do Teamcraft.");
        var worldsReady = Universalis.WorldDc.Count > 0;

        Card("##srv", () =>
        {
            CardTitle("Servidor e limites");
            if (!worldsReady) { Widgets.Muted(metaLoading ? "Carregando servidores..." : "Servidores indisponíveis. Tentando novamente..."); return; }
            DcCombo(200 * S);
            Tip("Seu Data Center de origem.");
            ImGui.SameLine(0, 24 * S);
            using (ImRaii.Disabled(string.IsNullOrEmpty(homeDc)))
                WorldCombo(200 * S);
            Tip("Seu mundo de origem. A viagem para ele é gratuita no cálculo; os depósitos de cristais são feitos aqui.");

            IntField("Gasto extra máximo por item (gil)", ref maxOverspend, 1_000, 10_000, 200 * S,
                "Quanto a mais você aceita pagar por comprar pilhas maiores que o necessário.");
            IntField("Economia mínima por servidor extra (gil)", ref worldPenalty, 5_000, 50_000, 200 * S,
                "Só visita um servidor extra se ele economizar pelo menos isso. Quanto maior, menos viagens.");
            ImGui.Dummy(new Vector2(0, 2 * S));
            Widgets.Toggle("cross", "Incluir outros Data Centers da região (cross-DC)", ref crossDc, "Permite comprar em outros DCs quando compensar.");
            if (crossDc)
                IntField("Economia mínima por Data Center extra (gil)", ref dcPenalty, 50_000, 500_000, 200 * S);
            var vend = cfg.UseVendors;
            if (Widgets.Toggle("vendors", "Comparar com vendedores NPC", ref vend,
                    "Se um NPC vende o item por gil mais barato que o Market Board, compra no NPC (teleporte + vnavmesh).")) cfg.UseVendors = vend;
        });

        var lines = input.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
        var boxH = Math.Max(160 * S, ImGui.GetContentRegionAvail().Y - 140 * S);   // espaco livre da pagina menos titulo do cartao e botoes
        Card("##lst", () =>
        {
            CardTitle("Lista do Teamcraft", $"{lines} linha(s). Formato: \"10x Iron Ore\" por linha. Cristais na lista também entram na rota.");
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Bg);
            ImGui.InputTextMultiline("##input", ref input, 16000, new Vector2(-1, boxH));
            ImGui.PopStyleColor();
        });

        var ready = !loading && !string.IsNullOrWhiteSpace(input) && !string.IsNullOrEmpty(homeDc) && !string.IsNullOrEmpty(homeWorld) && worldsReady
                    && buyer.State == Step.Idle;
        if (Widgets.Button("calc", FontAwesomeIcon.Route, loading ? "Calculando..." : "Calcular rota mais barata", ButtonKind.Primary, 0,
                buyer.State != Step.Idle ? "Espere a execução atual terminar." : null, !ready))
            CalculateItems();
        ImGui.SameLine(0, 8 * S);
        if (Widgets.Button("clear", FontAwesomeIcon.Eraser, "Limpar", ButtonKind.Ghost)) { input = ""; status = ""; }
        if (status != "" && planKind == RunKind.Items) { ImGui.SameLine(0, 12 * S); ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * S); Widgets.Dim(status); }
    }

    void DcCombo(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("Data Center##dc", string.IsNullOrEmpty(homeDc) ? "Selecione..." : homeDc))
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
        if (ImGui.BeginCombo("Mundo##world", string.IsNullOrEmpty(homeWorld) ? "Selecione..." : homeWorld))
        {
            foreach (var wd in Universalis.WorldDc.Where(kv => kv.Value == homeDc).Select(kv => kv.Key).OrderBy(x => x))
                if (ImGui.Selectable(wd + "##w_" + wd, wd == homeWorld)) homeWorld = wd;
            ImGui.EndCombo();
        }
    }

    // ===================== Rota =====================
    void DrawRoute()
    {
        var running = buyer.State != Step.Idle;
        PageHeader(planKind == RunKind.Crystals ? "Rota de cristais" : "Rota", "Vendedores, servidores a visitar e o que comprar em cada um.");

        if (plan == null)
        {
            Widgets.EmptyState(FontAwesomeIcon.Route, "Nenhuma rota calculada",
                "Cole sua lista em Lista (ou defina metas em Cristais) e calcule a rota.", ImGui.GetContentRegionAvail().Y - 60 * S);
            return;
        }

        var stops = running ? buyer.CurrentRoute.ToList() : plan.Stops;      // durante a execucao mostra a rota real (inclui re-checagem)
        var curWorld = running ? buyer.CurrentWorldName : "";
        if (!running) scrolledTo = "";

        var items = stops.SelectMany(s => s.Buys).Select(b => b.Item.Id).Concat(plan.Vendor.Select(v => v.Item.Id)).Distinct().Count();
        var dcs = stops.Select(s => s.Dc).Distinct().Count();
        long saved = plan.Vendor.Where(v => v.MbCost != long.MaxValue).Sum(v => v.MbCost - v.Vendor.Price * v.Item.Qty);
        KpiRow(
            (FontAwesomeIcon.Boxes, Theme.Info, "Itens", items.ToString(), plan.Skipped.Count > 0 ? $"{plan.Skipped.Count} fora do plano" : "todos no plano", null),
            (FontAwesomeIcon.Globe, dcs > 1 ? Theme.Warning : Theme.Accent, "Servidores", stops.Count.ToString(), $"{dcs} Data Center(s)", null),
            (FontAwesomeIcon.Store, Theme.Violet, "Vendedores NPC", plan.Vendor.Count.ToString(), saved > 0 ? $"economia {FmtGil(saved)}" : "", null),
            (FontAwesomeIcon.Coins, Theme.Success, "Gil estimado", FmtGil(plan.Cost + plan.VendorCost),
                running ? $"restam ~{Dur(buyer.Remaining())}" : plan.Deposits.Count > 0 ? $"{plan.Deposits.Count} depósito(s)" : "", null));

        if (!ImGui.BeginChild("##stops", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        if (plan.Skipped.Count > 0)
            Card("##skip", () =>
            {
                CardTitle("Fora do plano", "Não couberam nos limites. No fim da rota o plugin re-checa no Universalis com dados novos.");
                foreach (var (item, reason) in plan.Skipped)
                {
                    ImGui.TextColored(Theme.Warning, $"{item.Qty}x {item.Name}");
                    ImGui.SameLine(); Widgets.Muted(reason);
                }
            }, Theme.Warning);

        if (plan.Vendor.Count > 0)
        {
            Card("##vendors", () =>
            {
                CardTitle("Vendedores NPC", "Comprados primeiro: o preço fixo do NPC sai mais barato (ou igual) que o Market Board.");
                if (!ImGui.BeginTable("##vt", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn("Vendedor", ImGuiTableColumnFlags.WidthStretch, 2.4f);
                ImGui.TableSetupColumn("Preço", ImGuiTableColumnFlags.WidthFixed, 90 * S);
                ImGui.TableSetupColumn("No Market Board", ImGuiTableColumnFlags.WidthFixed, 120 * S);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 110 * S);
                ImGui.TableHeadersRow();
                foreach (var v in plan.Vendor)
                {
                    var st = buyer.VendorStatus.GetValueOrDefault(v.Item.Id);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.TextColored(StatusColor(st, Theme.Text), $"{v.Item.Qty:N0}x {v.Item.Name}");
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(v.Vendor.NpcName); ImGui.SameLine(); Widgets.Muted(v.Vendor.Place);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted($"{v.Vendor.Price * v.Item.Qty:N0}");
                    ImGui.TableNextColumn(); Widgets.Muted(v.MbCost == long.MaxValue ? "sem estoque" : $"{v.MbCost:N0}");
                    ImGui.TableNextColumn(); StatusPill(st);
                }
                ImGui.EndTable();
            }, Theme.Violet);
        }

        for (int si = 0; si < stops.Count; si++)
        {
            var stop = stops[si];
            int order = si + 1;
            bool isCur = running && stop.World == curWorld && buyer.State != Step.Vendor;
            var groups = stop.Buys.GroupBy(b => b.Item.Id).ToList();
            bool allDone = groups.Count > 0 && groups.All(g => buyer.StopStatus.GetValueOrDefault((stop.World, g.Key)) is ItemStatus.Done or ItemStatus.Skipped);
            long stopCost = stop.Buys.Sum(b => b.Offer.Price * b.Offer.Qty);
            var deposits = running ? new List<DepositPoint>() : plan.Deposits.Where(d => d.Stop == si).ToList();

            Card($"##stop{stop.World}", () =>
            {
                // cabecalho da parada
                var dl = ImGui.GetWindowDrawList();
                var p = ImGui.GetCursorScreenPos();
                var r = 13 * S;
                var col = isCur ? Theme.Accent : allDone ? Theme.Success : Theme.TextDim;
                dl.AddCircleFilled(p + new Vector2(r, r), r, col.Alpha(0.18f).U32());
                var num = order.ToString(); var ns = ImGui.CalcTextSize(num);
                dl.AddText(p + new Vector2(r, r) - ns / 2, col.U32(), num);
                ImGui.Dummy(new Vector2(2 * r, 2 * r));
                ImGui.SameLine(0, 10 * S);
                var y0 = ImGui.GetCursorPosY();
                using (Plugin.Fonts.Title.Push()) ImGui.TextColored(Theme.Text, stop.World);
                ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y0 + 3 * S);
                Widgets.Pill(stop.Dc, stop.Dc == homeDc ? Theme.TextDim : Theme.Warning, stop.Dc == homeDc ? null : FontAwesomeIcon.Plane);
                if (isCur) { ImGui.SameLine(0, 6 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill("agora", Theme.Accent, FontAwesomeIcon.MapMarkerAlt); }
                else if (allDone) { ImGui.SameLine(0, 6 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill("concluída", Theme.Success, FontAwesomeIcon.Check); }
                var right = $"{groups.Count} itens  ·  {stopCost:N0} gil";
                ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.CalcTextSize(right).X);
                ImGui.SetCursorPosY(y0 + 4 * S);
                Widgets.Muted(right);

                if (isCur && scrolledTo != stop.World) { ImGui.SetScrollHereY(0.1f); scrolledTo = stop.World; }

                if (!ImGui.BeginTable($"##t{stop.World}", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn("Ofertas", ImGuiTableColumnFlags.WidthStretch, 3f);
                ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 100 * S);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 110 * S);
                ImGui.TableHeadersRow();
                foreach (var grp in groups)
                {
                    if (deposits.Any(d => d.ItemId == grp.Key))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Theme.Teal.Alpha(0.10f).U32());
                        ImGui.TableNextColumn();
                        Widgets.Icon(FontAwesomeIcon.Archive, Theme.Teal); ImGui.SameLine();
                        ImGui.TextColored(Theme.Teal, "Depositar nos retainers");
                        ImGui.TableNextColumn(); Widgets.Muted($"{grp.First().Item.Name} chega ao limite: /li binn, deposita e volta");
                        ImGui.TableNextColumn(); ImGui.TableNextColumn();
                    }
                    var buys = grp.OrderBy(b => b.Offer.Price).ToList();
                    int units = buys.Sum(b => b.Offer.Qty);
                    long cost = buys.Sum(b => b.Offer.Price * b.Offer.Qty);
                    var st = buyer.StopStatus.GetValueOrDefault((stop.World, grp.Key));
                    bool buying = st == ItemStatus.Buying;
                    ImGui.TableNextRow();
                    if (buying) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Theme.Accent.Alpha(0.14f).U32());
                    ImGui.TableNextColumn(); ImGui.TextColored(StatusColor(st, Theme.Text), $"{units:N0}x {buys[0].Item.Name}");
                    ImGui.TableNextColumn(); DrawOffers(stop, grp.Key, buys, buying);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted($"{cost:N0}");
                    ImGui.TableNextColumn(); StatusPill(st);
                }
                ImGui.EndTable();
            }, isCur ? Theme.Accent : allDone ? Theme.Success : null);
        }
        ImGui.EndChild();
    }

    static Vector4 StatusColor(ItemStatus st, Vector4 normal) => st switch
    {
        ItemStatus.Buying => Theme.Accent,
        ItemStatus.Done => Theme.Success,
        ItemStatus.Skipped => Theme.Danger,
        _ => normal
    };

    static void StatusPill(ItemStatus st)
    {
        var (txt, col, icon) = st switch
        {
            ItemStatus.Done => ("Comprado", Theme.Success, FontAwesomeIcon.Check),
            ItemStatus.Buying => ("Comprando", Theme.Accent, FontAwesomeIcon.ShoppingCart),
            ItemStatus.Skipped => ("Pulado", Theme.Danger, FontAwesomeIcon.Forward),
            _ => ("Pendente", Theme.TextMute, FontAwesomeIcon.Clock)
        };
        Widgets.Pill(txt, col, icon);
    }

    // ofertas ("99x175 + 20x180"): verde = ja comprada, dourado = sendo comprada agora, cinza = pendente
    void DrawOffers(RouteStop stop, uint item, List<Buy> buys, bool rowBuying)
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
            var col = state[k] == 1 ? Theme.Success : state[k] == 2 ? Theme.Accent : (rowBuying ? Theme.Text : Theme.TextDim);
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

    void DrawCrystals()
    {
        PageHeader("Cristais", "Defina quanto precisa de cada cristal. O plugin soma inventário + retainers, compra só o que falta e deposita nos retainers quando o inventário chega ao limite.");

        long need = 0, have = 0, missing = 0;
        foreach (var (id, target) in cfg.CrystalTargets)
        {
            if (target <= 0) continue;
            need += target; var t = crystals.Total(id); have += Math.Min(t, target); missing += Math.Max(0, target - t);
        }
        var rets = crystals.Retainers;
        TimeSpan? oldest = rets.Count == 0 ? null : DateTime.UtcNow - rets.Values.Min(r => r.Updated);
        KpiRow(
            (FontAwesomeIcon.Bullseye, Theme.Accent, "Meta total", need.ToString("N0"), "unidades", need == 0 ? null : (float)have / need),
            (FontAwesomeIcon.Gem, Theme.Teal, "Faltam comprar", missing.ToString("N0"), $"{CrystalsMissingKinds()} tipo(s)", null),
            (FontAwesomeIcon.Users, Theme.Info, "Retainers lidos", rets.Count.ToString(),
                oldest is { } o ? $"mais antigo há {(o.TotalHours >= 1 ? $"{(int)o.TotalHours} h" : $"{(int)o.TotalMinutes} min")}" : "abra-os no sino", null),
            (FontAwesomeIcon.Box, Theme.Warning, "Limite no inventário", $"{cfg.CrystalCap - buyer.CrystalMargin:N0}", "por tipo", null));

        var avail = ImGui.GetContentRegionAvail();
        var rightW = 320 * S;
        var leftW = avail.X - rightW - 16 * S;
        if (ImGui.BeginChild("##crysL", new Vector2(leftW, avail.Y), false))
        {
            Card("##crysTable", DrawCrystalTable);
            bool ready = !loading && buyer.State == Step.Idle && missing > 0 && !string.IsNullOrEmpty(homeDc) && !string.IsNullOrEmpty(homeWorld) && Universalis.WorldDc.Count > 0;
            if (Widgets.Button("calcCrys", FontAwesomeIcon.Route, loading ? "Calculando..." : "Calcular rota de cristais", ButtonKind.Primary, 0,
                    string.IsNullOrEmpty(homeWorld) ? "Escolha o mundo de origem na página Lista." : null, !ready))
                CalculateCrystals();
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("importCrys", FontAwesomeIcon.FileImport, "Importar da lista", ButtonKind.Secondary, 0,
                    "Copia as linhas de cristais da lista colada na página Lista para as metas."))
                ImportCrystalsFromList();
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("zeroCrys", FontAwesomeIcon.Eraser, "Zerar metas", ButtonKind.Ghost)) cfg.CrystalTargets.Clear();
            if (status != "" && planKind == RunKind.Crystals) { ImGui.PushTextWrapPos(0); Widgets.Dim(status); ImGui.PopTextWrapPos(); }
        }
        ImGui.EndChild();

        ImGui.SameLine(0, 16 * S);
        if (ImGui.BeginChild("##crysR", new Vector2(rightW, avail.Y), false))
        {
            Card("##rets", DrawRetainers);
            Card("##crysHow", () =>
            {
                CardTitle("Como funciona");
                ImGui.PushTextWrapPos(0);
                Widgets.Dim("1. Abra cada retainer uma vez no sino: o plugin lê os cristais dele.");
                Widgets.Dim("2. Defina as metas e calcule a rota. Os pontos de depósito aparecem na Rota.");
                Widgets.Dim("3. Antes de uma pilha passar do limite, o plugin usa /li binn (pousada + sino do mundo de origem), deposita nos retainers com espaço e volta para a rota.");
                ImGui.PopTextWrapPos();
            });
        }
        ImGui.EndChild();
    }

    void DrawCrystalTable()
    {
        CardTitle("Metas por cristal", "Deixe 0 no que não precisa.");
        if (!ImGui.BeginTable("##ct", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn("Cristal", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Meta", ImGuiTableColumnFlags.WidthFixed, 110 * S);
        ImGui.TableSetupColumn("Inventário", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableSetupColumn("Retainers", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableSetupColumn("Faltam", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableHeadersRow();
        var items = Plugin.Data.GetExcelSheet<Item>();
        for (int tier = 0; tier < 3; tier++)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); Widgets.Overline(CrystalTracker.Tiers[tier] + "s");
            for (int el = 0; el < 6; el++)
            {
                var id = CrystalTracker.IdOf(tier, el);
                var target = cfg.CrystalTargets.GetValueOrDefault(id);
                var inv = crystals.InInventory(id); var ret = crystals.InRetainers(id); var tot = inv + ret;
                var miss = Math.Max(0, target - tot);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var icon = items.TryGetRow(id, out var it) ? (uint)it.Icon : 0;
                Widgets.GameIcon(icon, 22 * S, 4);
                ImGui.SameLine(0, 8 * S);
                ImGui.TextColored(target > 0 ? Theme.Text : Theme.TextDim, CrystalTracker.NameOf(id));
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt($"##tg{id}", ref target, 0, 0))
                {
                    target = Math.Clamp(target, 0, 999_999);
                    if (target == 0) cfg.CrystalTargets.Remove(id); else cfg.CrystalTargets[id] = target;
                }
                ImGui.TableNextColumn(); ImGui.TextColored(inv >= cfg.CrystalCap ? Theme.Warning : Theme.TextDim, inv.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextColored(Theme.TextDim, ret.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(tot.ToString("N0"));
                ImGui.TableNextColumn();
                if (target == 0) Widgets.Muted("—");
                else if (miss == 0) Widgets.Pill("ok", Theme.Success, FontAwesomeIcon.Check);
                else ImGui.TextColored(Theme.Danger, miss.ToString("N0"));
            }
        }
        ImGui.EndTable();
    }

    void DrawRetainers()
    {
        var rets = crystals.Retainers;
        CardTitle("Retainers", rets.Count == 0 ? "Nenhum lido ainda: abra cada um no sino." : "Cristais lidos da última vez que cada um foi aberto.");
        ulong? forget = null;
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var total = r.Counts.Values.Sum();
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? "agora" : age.TotalHours < 1 ? $"há {(int)age.TotalMinutes} min" : age.TotalDays < 1 ? $"há {(int)age.TotalHours} h" : $"há {(int)age.TotalDays} d";
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(r.Name);
            ImGui.SameLine(); Widgets.Muted($"{total:N0} · {ageText}");
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.GetFrameHeight());
            if (Widgets.Button($"fr{rid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, "Esquecer este retainer (volta quando você abrir de novo)")) forget = rid;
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
        status = n == 0 ? "Nenhum cristal na lista." : $"{n} cristal(is) importado(s) da lista.";
    }

    // ===================== Execucao =====================
    void DrawRun()
    {
        PageHeader("Execução", "Acompanhe, pause e continue a compra.");
        var running = buyer.State != Step.Idle;
        var progs = buyer.Progress.Values.ToList();
        int needU = progs.Sum(p => p.Need), boughtU = progs.Sum(p => Math.Min(p.Bought, p.Need));
        long spent = progs.Sum(p => p.Spent);
        KpiRow(
            (FontAwesomeIcon.ChartPie, Theme.Accent, "Progresso", needU == 0 ? "—" : $"{100.0 * boughtU / needU:0}%", $"{boughtU:N0}/{needU:N0}", needU == 0 ? null : (float)boughtU / needU),
            (FontAwesomeIcon.Coins, Theme.Success, "Gil gasto", FmtGil(spent), plan != null ? $"de ~{FmtGil(plan.Cost + plan.VendorCost)}" : "", null),
            (FontAwesomeIcon.Clock, Theme.Info, "Tempo", Dur(buyer.Elapsed), running ? $"restam ~{Dur(buyer.Remaining())}" : "", null),
            (FontAwesomeIcon.Archive, Theme.Teal, "Depósitos", buyer.Deposits.ToString(), buyer.PlannedDeposits > 0 ? $"de ~{buyer.PlannedDeposits} previstos" : "", null));

        Card("##now", () =>
        {
            var (txt, col) = !running ? ("Parado", Theme.TextMute)
                : buyer.Paused ? ("Pausado", Theme.Warning)
                : buyer.PauseRequested ? ("Pausando no próximo ponto seguro...", Theme.Warning)
                : (StepText(buyer.State), Theme.Success);
            Widgets.FontText(Plugin.Fonts.Title, txt, col);
            if (buyer.CurrentLabel != "") Widgets.Dim(buyer.CurrentLabel);
            else Widgets.Muted(running ? "Preparando..." : plan == null ? "Calcule uma rota para começar." : "Pronto para começar.");
            if (buyer.Summary != "") ImGui.TextColored(Theme.Accent, buyer.Summary);
            if (running) Widgets.Muted($"Termina por volta de {DateTime.Now + buyer.Remaining():HH:mm}");
            ImGui.Dummy(new Vector2(0, 4 * S));

            if (!running)
            {
                var canStart = plan != null && (plan.Stops.Count > 0 || plan.Vendor.Count > 0);
                if (Widgets.Button("start", FontAwesomeIcon.Play, buyer.DryRun ? "Iniciar simulação" : "Iniciar compra", ButtonKind.Primary, 200 * S,
                        canStart ? null : "Calcule uma rota primeiro.", !canStart))
                    StartRun();
            }
            else
            {
                DrawPauseButton("runPause", 160 * S);
                ImGui.SameLine(0, 8 * S);
                if (Widgets.Button("runStop", FontAwesomeIcon.Stop, "Parar", ButtonKind.Danger, 120 * S, "Para de vez (não dá para continuar depois).")) buyer.Stop();
            }
            ImGui.SameLine(0, 18 * S); ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * S);
            var dry = buyer.DryRun;
            using (ImRaii.Disabled(running))
                if (Widgets.Toggle("dry", "Simulação (não compra nada)", ref dry, "Percorre a rota sem comprar. Desligada por padrão.")) buyer.DryRun = dry;
        }, running ? (buyer.Paused ? Theme.Warning : Theme.Success) : null);

        if (progs.Count == 0) return;
        if (!ImGui.BeginChild("##progs", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }
        Card("##items", () =>
        {
            CardTitle("Itens");
            if (!ImGui.BeginTable("##pt", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableSetupColumn("Comprado", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn("Gil", ImGuiTableColumnFlags.WidthFixed, 100 * S);
            ImGui.TableSetupColumn("Onde", ImGuiTableColumnFlags.WidthFixed, 110 * S);
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 110 * S);
            ImGui.TableHeadersRow();
            foreach (var p in progs.OrderBy(p => p.Bought >= p.Need).ThenBy(p => p.Name))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Name);
                ImGui.TableNextColumn();
                var y = ImGui.GetCursorPosY();
                ImGui.SetCursorPosY(y + 6 * S);
                Widgets.Progress(p.Need == 0 ? 0 : (float)p.Bought / p.Need, p.Bought >= p.Need ? Theme.Success : Theme.Accent, 90 * S, 5);
                ImGui.SameLine(0, 8 * S); ImGui.SetCursorPosY(y);
                Widgets.Dim($"{p.Bought:N0}/{p.Need:N0}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Spent.ToString("N0"));
                ImGui.TableNextColumn(); Widgets.Muted(p.Vendor ? "vendedor" : "Market Board");
                ImGui.TableNextColumn();
                StatusPill(p.Bought >= p.Need ? ItemStatus.Done : p.Skipped ? ItemStatus.Skipped : ItemStatus.Pending);
            }
            ImGui.EndTable();
        });
        ImGui.EndChild();
    }

    static string StepText(Step s) => s switch
    {
        Step.Travel => "Viajando para o mundo",
        Step.Search => "Indo até o Market Board",
        Step.Buying => "Pesquisando e comprando",
        Step.Confirm => "Confirmando a compra",
        Step.Replan => "Re-checando o que faltou",
        Step.Vendor => "Comprando de vendedores NPC",
        Step.Deposit => "Depositando cristais nos retainers",
        _ => "Executando"
    };

    void StartRun()
    {
        if (plan == null) return;
        buyer.HomeDc = homeDc; buyer.HomeWorld = homeWorld;
        buyer.Cross = crossDc; buyer.WorldPenalty = worldPenalty; buyer.DcPenalty = dcPenalty;
        buyer.Scope = crossDc && Universalis.DcRegion.TryGetValue(homeDc, out var rg) ? rg : homeDc;
        buyer.MaxOverspend = maxOverspend;
        buyer.CrystalCap = cfg.CrystalCap;
        buyer.Start(plan, needs, planKind);
        page = Page.Run;
    }

    // ===================== Configuracoes =====================
    static void DelayRow(string label, string tip, DelayRange r, string id)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label); Tip(tip);
        ImGui.SameLine(190 * S);
        int min = r.MinMs;
        ImGui.SetNextItemWidth(120 * S);
        if (ImGui.InputInt("##min" + id, ref min, 100, 500)) { r.MinMs = Math.Max(0, min); if (r.MaxMs < r.MinMs) r.MaxMs = r.MinMs; }
        ImGui.SameLine(); Widgets.Muted("até"); ImGui.SameLine();
        int max = r.MaxMs;
        ImGui.SetNextItemWidth(120 * S);
        if (ImGui.InputInt("##max" + id, ref max, 100, 500)) r.MaxMs = Math.Max(r.MinMs, max);
        ImGui.SameLine(); Widgets.Muted("ms");
    }

    void DrawSettings()
    {
        PageHeader("Configurações", "Tudo é salvo automaticamente.");
        if (!ImGui.BeginChild("##set", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        Card("##limits", () =>
        {
            CardTitle("Limites de preço");
            var tol = (buyer.Tolerance - 1f) * 100f;
            ImGui.SetNextItemWidth(240 * S);
            if (ImGui.SliderFloat("Tolerância de preço por unidade (%)", ref tol, 0, 50)) buyer.Tolerance = 1f + tol / 100f;
            Tip("O plugin ignora ofertas acima do preço planejado mais esta tolerância.");
            var max = buyer.MaxGilPerItem;
            if (IntField("Teto de gil por unidade", ref max, 10_000, 100_000, 240 * S, "Nunca compra uma unidade acima deste valor.")) buyer.MaxGilPerItem = max;
        });

        Card("##recheck", () =>
        {
            CardTitle("Itens pulados", "No fim da compra, todos os itens que faltaram (inclusive os pulados) são re-checados de uma vez no Universalis, com dados novos, pelo mais barato entre os mundos.");
            var rp = buyer.MaxReplans;
            ImGui.SetNextItemWidth(240 * S);
            if (ImGui.SliderInt("Re-checagens no fim da rota", ref rp, 0, 6)) buyer.MaxReplans = rp;
        });

        Card("##crys", () =>
        {
            CardTitle("Cristais");
            var margin = buyer.CrystalMargin;
            if (IntField("Folga antes do limite de 9.999", ref margin, 100, 1000, 240 * S,
                    "Deposita quando faltar menos que isso para o limite. 0 = usa o limite inteiro.")) buyer.CrystalMargin = Math.Min(margin, 9000);
        });

        Card("##delays", () =>
        {
            CardTitle("Atrasos entre ações", "Cada ação espera um tempo sorteado entre o mínimo e o máximo.");
            var use = buyer.UseDelays;
            if (Widgets.Toggle("useDelays", "Usar atrasos aleatórios", ref use)) buyer.UseDelays = use;
            ImGui.Dummy(new Vector2(0, 2 * S));
            using (ImRaii.Disabled(!buyer.UseDelays))
            {
                DelayRow("Entre mundos", "Espera ao terminar uma parada, antes de viajar para o próximo mundo.", buyer.WorldDelay, "world");
                DelayRow("Pesquisar item", "Espera antes de digitar a busca e antes de escolher o item na lista.", buyer.SearchDelay, "search");
                DelayRow("Comprar item", "Espera antes de clicar na oferta e antes de confirmar o \"Sim\".", buyer.BuyDelay, "buy");
            }
        });

        Card("##about", () =>
        {
            CardTitle("Comandos e créditos");
            ImGui.TextUnformatted("/tcbuy");       ImGui.SameLine(140 * S); Widgets.Muted("abre ou fecha esta janela");
            ImGui.TextUnformatted("/tcbuy pause"); ImGui.SameLine(140 * S); Widgets.Muted("pausa ou continua");
            ImGui.TextUnformatted("/tcbuy stop");  ImGui.SameLine(140 * S); Widgets.Muted("para a execução");
            ImGui.TextUnformatted("/tcbuy dry");   ImGui.SameLine(140 * S); Widgets.Muted("liga/desliga a simulação");
            ImGui.Dummy(new Vector2(0, 4 * S));
            Widgets.Muted("Preços: Universalis. Viagem: Lifestream. Caminhada até vendedores: vnavmesh.");
            var log = buyer.LogCallbacks;
            if (Widgets.Toggle("log", "Diagnóstico: gravar callbacks em tcbuy-callbacks.txt (Área de Trabalho)", ref log)) buyer.LogCallbacks = log;
        });
        ImGui.EndChild();
    }

    // ===================== calculo =====================
    void CalculateItems() => _ = Task.Run(async () =>
    {
        loading = true; planKind = RunKind.Items;
        try
        {
            status = "Consultando Universalis...";
            var parsed = TeamcraftParser.Parse(input, Plugin.Data.GetExcelSheet<Item>());
            await Universalis.LoadMeta();
            if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) { status = $"DC '{homeDc}' não encontrado."; return; }
            var scope = crossDc ? region : homeDc;
            var offers = await Universalis.Fetch(scope, parsed);
            Func<uint, VendorOffer?>? vendorFor = null;
            if (cfg.UseVendors)
            {
                status = "Procurando vendedores NPC...";
                var terr = Game.Territory;
                vendorFor = id => CrystalTracker.IsCrystal(id) ? null : Vendors.Find(id, terr);
            }
            var p = Planner.Build(parsed, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => maxOverspend, vendorFor);
            p = p with { Deposits = Planner.PlanDeposits(p.Stops, crystals.InInventory, cfg.CrystalCap - buyer.CrystalMargin) };
            SetPlan(p, parsed, RunKind.Items);
            status = $"{parsed.Count} itens lidos: {p.Stops.Count} servidores, {p.Vendor.Count} no vendedor, {p.Skipped.Count} fora do plano.";
            page = Page.Route;
        }
        catch (Exception e) { status = "Erro: " + e.Message; }
        finally { loading = false; }
    });

    void CalculateCrystals() => _ = Task.Run(async () =>
    {
        loading = true; planKind = RunKind.Crystals;
        try
        {
            status = "Consultando Universalis...";
            var names = Plugin.Data.GetExcelSheet<Item>();
            var list = cfg.CrystalTargets
                .Select(kv => (Id: kv.Key, Missing: kv.Value - crystals.Total(kv.Key)))
                .Where(x => x.Missing > 0)
                .Select(x => new Need(x.Id, names.TryGetRow(x.Id, out var it) ? it.Name.ExtractText() : CrystalTracker.NameOf(x.Id), x.Missing))
                .ToList();
            if (list.Count == 0) { status = "Nada faltando: inventário + retainers já cobrem as metas."; return; }
            await Universalis.LoadMeta();
            if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) { status = $"DC '{homeDc}' não encontrado."; return; }
            var scope = crossDc ? region : homeDc;
            var offers = await Universalis.Fetch(scope, list);
            var p = Planner.Build(list, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => maxOverspend);
            p = p with { Deposits = Planner.PlanDeposits(p.Stops, crystals.InInventory, cfg.CrystalCap - buyer.CrystalMargin) };
            SetPlan(p, list, RunKind.Crystals);
            status = $"{list.Count} cristal(is): {p.Stops.Count} servidores, {p.Deposits.Count} depósito(s) previsto(s).";
            page = Page.Route;
        }
        catch (Exception e) { status = "Erro: " + e.Message; }
        finally { loading = false; }
    });

    void SetPlan(PlanResult p, List<Need> n, RunKind kind)
    {
        needs = n; plan = p; planKind = kind;
        buyer.Progress.Clear(); buyer.StopStatus.Clear(); buyer.BoughtOffers.Clear(); buyer.VendorStatus.Clear();
        foreach (var s in p.Stops) foreach (var b in s.Buys) buyer.StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending;
    }
}
