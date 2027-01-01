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
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 380), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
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
        $"{buyer.CrystalMargin}|{cfg.UseVendors}|{cfg.AccentColor}|{cfg.BackgroundColor}|{cfg.WindowOpacity}|{cfg.UiScale}|{cfg.SidebarMode}|{cfg.Language}|{cfg.AvoidWorlds}|{string.Join(",", cfg.CrystalTargets.Select(kv => $"{kv.Key}:{kv.Value}"))}|{input}";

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

    IDisposable? bodyFont;

    public override void PreDraw()
    {
        Loc.Lang = cfg.Language;
        Theme.Configure(cfg.AccentColor, cfg.BackgroundColor, cfg.WindowOpacity, cfg.UiScale);
        Plugin.Fonts.EnsureScale(cfg.UiScale);
        Theme.Push();
        bodyFont = Plugin.Fonts.Body.Push();
        Theme.PushTitleBar();
    }

    public override void PostDraw()
    {
        bodyFont?.Dispose(); bodyFont = null;
        Theme.Pop();
    }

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

    // KPIs em grade: 4 por linha quando cabe, senão 2 ou 1 (nunca espreme o texto)
    static void KpiRow(params (FontAwesomeIcon Icon, Vector4 Color, string Label, string Value, string Caption, float? Progress)[] k)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var gap = 12 * S;
        var h = 96 * S;
        int cols = Math.Clamp((int)((avail + gap) / (175 * S + gap)), 1, k.Length);
        if (cols == 3 && k.Length == 4) cols = 2;
        int rows = (k.Length + cols - 1) / cols;
        var w = (avail - gap * (cols - 1)) / cols;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < k.Length; i++)
            Kpi(dl, start + new Vector2((w + gap) * (i % cols), (h + gap) * (i / cols)), w, h, k[i].Icon, k[i].Color, k[i].Label, k[i].Value, k[i].Caption, k[i].Progress);
        ImGui.Dummy(new Vector2(avail, h * rows + gap * (rows - 1)));
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    static float Avail => ImGui.GetContentRegionAvail().X;

    // Campo com rótulo: ao lado quando cabe, em cima quando a janela está estreita.
    static bool Labeled(string label, float width, Func<string, bool> item, string? tip = null)
    {
        var avail = Avail;
        var lw = ImGui.CalcTextSize(label).X;
        var id = "##" + label;
        if (avail < width + lw + 14 * S)
        {
            ImGui.PushTextWrapPos(0); ImGui.TextColored(Theme.TextDim, label); ImGui.PopTextWrapPos();
            if (tip != null) Tip(tip);
            ImGui.SetNextItemWidth(Math.Min(width, avail));
            var c = item(id);
            if (tip != null) Tip(tip);
            return c;
        }
        ImGui.SetNextItemWidth(width);
        var changed = item(id);
        if (tip != null) Tip(tip);
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (tip != null) Tip(tip);
        return changed;
    }

    static bool IntField(string label, ref int v, int step, int stepFast, float width, string? tip = null)
    {
        int tmp = v;
        var changed = Labeled(label, width, id => ImGui.InputInt(id, ref tmp, step, stepFast), tip);
        if (changed) v = Math.Max(0, tmp);
        return changed;
    }

    // SameLine só se o próximo item couber na mesma linha; senão desce.
    static void SameLineIf(float nextWidth, float spacing = -1)
    {
        var sp = spacing < 0 ? ImGui.GetStyle().ItemSpacing.X : spacing;
        ImGui.SameLine(0, sp);
        if (ImGui.GetContentRegionAvail().X < nextWidth) ImGui.NewLine();
    }

    static string FmtGil(long g) => g >= 1_000_000 ? $"{g / 1_000_000.0:0.##}M" : g >= 10_000 ? $"{g / 1000.0:0.#}k" : g.ToString("N0");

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
    bool compactSidebar;

    public override void Draw()
    {
        using var content = Theme.Content();
        EnsureMeta();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var avail = ImGui.GetContentRegionAvail();
        compactSidebar = cfg.SidebarMode == "compact" || (cfg.SidebarMode != "full" && avail.X < 820 * S);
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
            // margens menores em janelas pequenas
            var pad = (contentW < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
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
    string? NavBadge(Page pg) =>
        pg == Page.Route && plan != null ? (plan.Stops.Count + (plan.Vendor.Count > 0 ? 1 : 0)).ToString()
        : pg == Page.Crystals && CrystalsMissingKinds() is var m && m > 0 ? m.ToString()
        : null;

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
        var textW = innerW - logo - 12 * S;
        float th;
        using (Plugin.Fonts.Heading.Push())
        {
            dl.AddText(new Vector2(tx, p.Y - 2 * S), Theme.Text.U32(), Widgets.Ellipsize("TEAMCRAFT BUYER", textW));
            th = ImGui.GetTextLineHeight();
        }
        dl.AddText(new Vector2(tx, p.Y + th - 4 * S), Theme.TextMute.U32(), Widgets.Ellipsize(Loc.T("Rota de compras mais barata"), textW));
        ImGui.Dummy(new Vector2(innerW, logo));
        ImGui.Dummy(new Vector2(0, 14 * S));

        ImGui.SetCursorPosX(pad);
        Widgets.Overline(Loc.T("Navegação"));

        foreach (var (pg, icon, title, hint) in Nav) DrawNav(pg, icon, title, hint, pad, innerW);

        // rodape: estado da execucao (fica embaixo; se a janela for baixa, logo abaixo do menu)
        var footerH = buyer.State == Step.Idle ? 86 * S : 130 * S;
        ImGui.SetCursorPos(new Vector2(pad, MathF.Max(ImGui.GetCursorPosY() + 8 * S, full.Y - footerH)));
        DrawRunStatus(innerW, footerH - 14 * S);
    }

    void DrawNav(Page pg, FontAwesomeIcon icon, string title, string hint, float pad, float innerW)
    {
        title = Loc.T(title); hint = Loc.T(hint);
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

        // contador a direita
        var badge = NavBadge(pg);
        var badgeW = 0f;
        if (badge != null)
        {
            var ps = Widgets.PillSize(badge);
            badgeW = ps.X + 8 * S;
            Widgets.DrawPill(dl, new Vector2(max.X - 12 * S - ps.X, pos.Y + (h - ps.Y) / 2), badge, pg == Page.Crystals ? Theme.Teal : Theme.TextDim);
        }
        var textW = w - 62 * S - badgeW;
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 8 * S), (selected ? Theme.Text : Theme.TextDim).U32(), Widgets.Ellipsize(title, textW));
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 27 * S), Theme.TextMute.U32(), Widgets.Ellipsize(hint, textW));
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    // barra lateral só com ícones (janela estreita ou escolhida nas Configurações)
    void DrawSidebarCompact()
    {
        var full = ImGui.GetContentRegionAvail();
        var dl = ImGui.GetWindowDrawList();
        var size = 40 * S;
        var x = (full.X - size) / 2;

        ImGui.SetCursorPos(new Vector2(x, 18 * S));
        var p = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(p, p + new Vector2(size), Theme.Accent.U32(), 10 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(size / 2), FontAwesomeIcon.ShoppingCart, Theme.AccentText);
        ImGui.Dummy(new Vector2(size));
        ImGui.Dummy(new Vector2(0, 10 * S));

        foreach (var (pg, icon, title, hint) in Nav)
        {
            ImGui.SetCursorPosX(x);
            var pos = ImGui.GetCursorScreenPos();
            var selected = page == pg;
            if (ImGui.InvisibleButton($"##cnav{pg}", new Vector2(size))) page = pg;
            var hovered = ImGui.IsItemHovered();
            if (hovered) Widgets.Tooltip($"{Loc.T(title)}\n{Loc.T(hint)}");
            if (selected || hovered)
                dl.AddRectFilled(pos, pos + new Vector2(size), (selected ? Theme.Surface2 : Theme.Surface).U32(), 8 * S);
            if (selected)
                dl.AddRectFilled(new Vector2(pos.X - x + 2 * S, pos.Y + 10 * S), new Vector2(pos.X - x + 5 * S, pos.Y + size - 10 * S), Theme.Accent.U32(), 2 * S);
            Widgets.DrawIconCentered(dl, pos + new Vector2(size / 2), icon, selected ? Theme.Accent : Theme.TextDim);
            if (NavBadge(pg) != null)
                dl.AddCircleFilled(pos + new Vector2(size - 6 * S, 6 * S), 4 * S, (pg == Page.Crystals ? Theme.Teal : Theme.Accent).U32());
            ImGui.Dummy(new Vector2(0, 2 * S));
        }

        // estado + pausar/parar
        var running = buyer.State != Step.Idle;
        var (txt, col, sicon) = !running ? (Loc.T("Parado"), Theme.TextMute, FontAwesomeIcon.Stop)
            : buyer.Paused ? (Loc.T("Pausado"), Theme.Warning, FontAwesomeIcon.Pause)
            : buyer.PauseRequested ? (Loc.T("Pausando..."), Theme.Warning, FontAwesomeIcon.Pause)
            : (Loc.T("Executando"), Theme.Success, FontAwesomeIcon.Play);
        var footerH = (running ? 3 : 1) * (size + 6 * S) + 10 * S;
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY() + 8 * S, full.Y - footerH));
        ImGui.SetCursorPosX(x);
        var sp = ImGui.GetCursorScreenPos();
        dl.AddCircleFilled(sp + new Vector2(size / 2), 15 * S, col.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, sp + new Vector2(size / 2), sicon, col);
        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(running ? $"{txt}: {Loc.F("restam ~{0}", Dur(buyer.Remaining()))}" : buyer.DryRun ? Loc.T("Parado (simulação ligada)") : Loc.T("Parado"));
        if (running)
        {
            ImGui.SetCursorPosX(x);
            if (buyer.Paused || buyer.PauseRequested)
            { if (Widgets.Button("csPause", FontAwesomeIcon.Play, null, ButtonKind.Primary, size, Loc.T("Continuar"))) buyer.Resume(); }
            else if (Widgets.Button("csPause", FontAwesomeIcon.Pause, null, ButtonKind.Secondary, size, Loc.T("Pausar"))) buyer.Pause();
            ImGui.SetCursorPosX(x);
            if (Widgets.Button("csStop", FontAwesomeIcon.Stop, null, ButtonKind.Danger, size, Loc.T("Parar"))) buyer.Stop();
        }
    }

    void DrawRunStatus(float w, float h)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        Widgets.DrawCard(dl, pos, max);

        var running = buyer.State != Step.Idle;
        var (txt, col, icon) = !running ? (Loc.T("Parado"), Theme.TextMute, FontAwesomeIcon.Stop)
            : buyer.Paused ? (Loc.T("Pausado"), Theme.Warning, FontAwesomeIcon.Pause)
            : buyer.PauseRequested ? (Loc.T("Pausando..."), Theme.Warning, FontAwesomeIcon.Pause)
            : (Loc.T("Executando"), Theme.Success, FontAwesomeIcon.Play);

        var c = pos + new Vector2(24 * S, 30 * S);
        dl.AddCircleFilled(c, 14 * S, col.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, col);
        var x = pos.X + 48 * S;
        var tw = w - 56 * S;
        dl.AddText(new Vector2(x, pos.Y + 12 * S), Theme.Text.U32(), Widgets.Ellipsize(txt, tw));
        var sub = !running ? (buyer.DryRun ? Loc.T("simulação ligada") : Loc.T("pronto para comprar")) : $"{Loc.F("restam ~{0}", Dur(buyer.Remaining()))}";
        dl.AddText(new Vector2(x, pos.Y + 32 * S), (buyer.DryRun ? Theme.Warning : Theme.TextMute).U32(), Widgets.Ellipsize(sub, tw));

        if (running)
        {
            int total = Math.Max(1, buyer.ClicksTotal);
            Widgets.DrawProgress(dl, new Vector2(pos.X + 14 * S, pos.Y + 58 * S), new Vector2(w - 28 * S, 4 * S), Math.Min(1f, (float)buyer.ClicksDone / total), col);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 14 * S, pos.Y + 72 * S));
            var bw = (w - 28 * S - 8 * S) / 2;
            DrawPauseButton("sbPause", bw);
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("sbStop", FontAwesomeIcon.Stop, Loc.T("Parar"), ButtonKind.Danger, bw)) buyer.Stop();
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
    }

    void DrawPauseButton(string id, float width)
    {
        if (buyer.Paused || buyer.PauseRequested)
        {
            if (Widgets.Button(id, FontAwesomeIcon.Play, Loc.T("Continuar"), ButtonKind.Primary, width,
                    buyer.PauseRequested ? Loc.T("Cancela a pausa pedida.") : Loc.T("Continua de onde parou."))) buyer.Resume();
        }
        else if (Widgets.Button(id, FontAwesomeIcon.Pause, Loc.T("Pausar"), ButtonKind.Secondary, width,
                     Loc.T("Pausa no próximo ponto seguro (nunca no meio de uma compra). Continuar retoma de onde parou.")))
            buyer.Pause();
    }

    // ===================== Lista =====================
    void DrawList()
    {
        PageHeader(Loc.T("Lista de compras"), Loc.T("Escolha seu servidor, defina os limites e cole a lista do Teamcraft."));
        var worldsReady = Universalis.WorldDc.Count > 0;

        Card("##srv", () =>
        {
            CardTitle(Loc.T("Servidor e limites"));
            if (!worldsReady) { Widgets.Muted(metaLoading ? Loc.T("Carregando servidores...") : Loc.T("Servidores indisponíveis. Tentando novamente...")); return; }
            DcCombo(200 * S);
            Tip(Loc.T("Seu Data Center de origem."));
            SameLineIf(200 * S + ImGui.CalcTextSize(Loc.T("Mundo")).X + 16 * S, 24 * S);
            using (ImRaii.Disabled(string.IsNullOrEmpty(homeDc)))
                WorldCombo(200 * S);
            Tip(Loc.T("Seu mundo de origem. A viagem para ele é gratuita no cálculo; os depósitos de cristais são feitos aqui."));

            IntField(Loc.T("Gasto extra máximo por item (gil)"), ref maxOverspend, 1_000, 10_000, 200 * S,
                Loc.T("Quanto a mais você aceita pagar por comprar pilhas maiores que o necessário."));
            IntField(Loc.T("Economia mínima por servidor extra (gil)"), ref worldPenalty, 5_000, 50_000, 200 * S,
                Loc.T("Só visita um servidor extra se ele economizar pelo menos isso. Quanto maior, menos viagens."));
            ImGui.Dummy(new Vector2(0, 2 * S));
            Widgets.Toggle("cross", Loc.T("Incluir outros Data Centers da região (cross-DC)"), ref crossDc, Loc.T("Permite comprar em outros DCs quando compensar."));
            if (crossDc)
                IntField(Loc.T("Economia mínima por Data Center extra (gil)"), ref dcPenalty, 50_000, 500_000, 200 * S);
            var vend = cfg.UseVendors;
            if (Widgets.Toggle("vendors", Loc.T("Comparar com vendedores NPC"), ref vend,
                    Loc.T("Se um NPC vende o item por gil mais barato que o Market Board, compra no NPC (teleporte + vnavmesh)."))) cfg.UseVendors = vend;
        });

        var lines = input.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
        var boxH = Math.Max(160 * S, ImGui.GetContentRegionAvail().Y - 140 * S);   // espaco livre da pagina menos titulo do cartao e botoes
        Card("##lst", () =>
        {
            CardTitle(Loc.T("Lista do Teamcraft"), Loc.F("{0} linha(s). Formato: “10x Iron Ore” por linha. Cristais na lista também entram na rota.", lines));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Bg);
            ImGui.InputTextMultiline("##input", ref input, 16000, new Vector2(-1, boxH));
            ImGui.PopStyleColor();
        });

        var ready = !loading && !string.IsNullOrWhiteSpace(input) && !string.IsNullOrEmpty(homeDc) && !string.IsNullOrEmpty(homeWorld) && worldsReady
                    && buyer.State == Step.Idle;
        if (Widgets.Button("calc", FontAwesomeIcon.Route, loading ? Loc.T("Calculando...") : Loc.T("Calcular rota mais barata"), ButtonKind.Primary, 0,
                buyer.State != Step.Idle ? Loc.T("Espere a execução atual terminar.") : null, !ready))
            CalculateItems();
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Eraser, Loc.T("Limpar")), 8 * S);
        if (Widgets.Button("clear", FontAwesomeIcon.Eraser, Loc.T("Limpar"), ButtonKind.Ghost)) { input = ""; status = ""; }
        if (status != "" && planKind == RunKind.Items) { ImGui.PushTextWrapPos(0); Widgets.Dim(status); ImGui.PopTextWrapPos(); }
    }

    // largura do combo sem empurrar o rótulo para fora da janela
    static float ComboWidth(float width, string label) => Math.Min(width, Math.Max(110 * S, Avail - ImGui.CalcTextSize(label).X - 14 * S));

    void DcCombo(float width)
    {
        ImGui.SetNextItemWidth(ComboWidth(width, Loc.T("Data Center")));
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
        ImGui.SetNextItemWidth(ComboWidth(width, Loc.T("Mundo")));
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
        PageHeader(planKind == RunKind.Crystals ? Loc.T("Rota de cristais") : Loc.T("Rota"), Loc.T("Vendedores, servidores a visitar e o que comprar em cada um."));

        if (plan == null)
        {
            Widgets.EmptyState(FontAwesomeIcon.Route, Loc.T("Nenhuma rota calculada"),
                Loc.T("Cole sua lista em Lista (ou defina metas em Cristais) e calcule a rota."), ImGui.GetContentRegionAvail().Y - 60 * S);
            return;
        }

        var stops = running ? buyer.CurrentRoute.ToList() : plan.Stops;      // durante a execucao mostra a rota real (inclui re-checagem)
        var curWorld = running ? buyer.CurrentWorldName : "";
        if (!running) scrolledTo = "";

        var items = stops.SelectMany(s => s.Buys).Select(b => b.Item.Id).Concat(plan.Vendor.Select(v => v.Item.Id)).Distinct().Count();
        var dcs = stops.Select(s => s.Dc).Distinct().Count();
        long saved = plan.Vendor.Where(v => v.MbCost != long.MaxValue).Sum(v => v.MbCost - v.Vendor.Price * v.Item.Qty);
        int trips = running ? 0 : plan.Deposits.Count + buyer.VendorTrips(plan.Vendor);
        KpiRow(
            (FontAwesomeIcon.Boxes, Theme.Info, Loc.T("Itens"), items.ToString(), plan.Skipped.Count > 0 ? Loc.F("{0} fora do plano", plan.Skipped.Count) : Loc.T("todos no plano"), null),
            (FontAwesomeIcon.Globe, dcs > 1 ? Theme.Warning : Theme.Accent, Loc.T("Servidores"), stops.Count.ToString(), $"{dcs} Data Center(s)", null),
            (FontAwesomeIcon.Store, Theme.Violet, Loc.T("Vendedores NPC"), plan.Vendor.Count.ToString(), saved > 0 ? Loc.F("economia {0}", FmtGil(saved)) : "", null),
            (FontAwesomeIcon.Coins, Theme.Success, Loc.T("Gil estimado"), FmtGil(plan.Cost + plan.VendorCost),
                running ? $"{Loc.F("restam ~{0}", Dur(buyer.Remaining()))}" : trips > 0 ? Loc.F("{0} depósito(s)", trips) : "", null));

        if (!ImGui.BeginChild("##stops", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        if (plan.Skipped.Count > 0)
            Card("##skip", () =>
            {
                CardTitle(Loc.T("Fora do plano"), Loc.T("Não couberam nos limites. No fim da rota o plugin re-checa no Universalis com dados novos."));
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
                CardTitle(Loc.T("Vendedores NPC"), Loc.T("Comprados primeiro: o preço fixo do NPC sai mais barato (ou igual) que o Market Board."));
                bool narrow = Avail < 600 * S;   // estreito: preço vai para baixo do item e o status vira ícone
                if (!ImGui.BeginTable("##vt", narrow ? 3 : 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
                ImGui.TableSetupColumn(Loc.T("Item"), ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn(Loc.T("Vendedor"), ImGuiTableColumnFlags.WidthStretch, 2.4f);
                if (!narrow)
                {
                    ImGui.TableSetupColumn(Loc.T("Preço"), ImGuiTableColumnFlags.WidthFixed, 90 * S);
                    ImGui.TableSetupColumn(Loc.T("No Market Board"), ImGuiTableColumnFlags.WidthFixed, 120 * S);
                }
                ImGui.TableSetupColumn(Loc.T("Status"), ImGuiTableColumnFlags.WidthFixed, StatusColW(narrow));
                ImGui.TableHeadersRow();
                foreach (var v in plan.Vendor)
                {
                    var st = buyer.VendorStatus.GetValueOrDefault(v.Item.Id);
                    var mb = v.MbCost == long.MaxValue ? Loc.T("sem estoque") : v.MbCost.ToString("N0");
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); Wrap($"{v.Item.Qty:N0}x {v.Item.Name}", StatusColor(st, Theme.Text));
                    if (narrow) Wrap($"{v.Vendor.Price * v.Item.Qty:N0} gil · MB {mb}", Theme.TextMute);
                    ImGui.TableNextColumn(); Wrap(v.Vendor.NpcName, Theme.Text); Wrap(v.Vendor.Place, Theme.TextMute);
                    if (!narrow)
                    {
                        ImGui.TableNextColumn(); ImGui.TextUnformatted($"{v.Vendor.Price * v.Item.Qty:N0}");
                        ImGui.TableNextColumn(); Widgets.Muted(mb);
                    }
                    ImGui.TableNextColumn(); StatusCell(st, narrow);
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
                if (isCur) { ImGui.SameLine(0, 6 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill(Loc.T("agora"), Theme.Accent, FontAwesomeIcon.MapMarkerAlt); }
                else if (allDone) { ImGui.SameLine(0, 6 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill(Loc.T("concluída"), Theme.Success, FontAwesomeIcon.Check); }
                var right = Loc.F("{0} itens  ·  {1} gil", groups.Count, stopCost.ToString("N0"));
                // resumo alinhado à direita só se couber; senão vai para a linha de baixo
                var rw = ImGui.CalcTextSize(right).X;
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X >= rw + 8 * S)
                {
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - rw);
                    ImGui.SetCursorPosY(y0 + 4 * S);
                }
                else ImGui.NewLine();
                Widgets.Muted(right);

                if (isCur && scrolledTo != stop.World) { ImGui.SetScrollHereY(0.1f); scrolledTo = stop.World; }

                bool narrow = Avail < 560 * S;   // estreito: total vai para baixo do item e o status vira ícone
                if (!ImGui.BeginTable($"##t{stop.World}", narrow ? 3 : 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
                ImGui.TableSetupColumn(Loc.T("Item"), ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableSetupColumn(Loc.T("Ofertas"), ImGuiTableColumnFlags.WidthStretch, 3f);
                if (!narrow) ImGui.TableSetupColumn(Loc.T("Total"), ImGuiTableColumnFlags.WidthFixed, 100 * S);
                ImGui.TableSetupColumn(Loc.T("Status"), ImGuiTableColumnFlags.WidthFixed, StatusColW(narrow));
                ImGui.TableHeadersRow();
                foreach (var grp in groups)
                {
                    if (deposits.Any(d => d.ItemId == grp.Key))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Theme.Teal.Alpha(0.10f).U32());
                        ImGui.TableNextColumn();
                        Widgets.Icon(FontAwesomeIcon.Archive, Theme.Teal); ImGui.SameLine();
                        ImGui.TextColored(Theme.Teal, Loc.T("Depositar nos retainers"));
                        ImGui.TableNextColumn(); Wrap(Loc.F("{0} chega ao limite: /li binn, deposita e volta", grp.First().Item.Name), Theme.TextMute);
                        ImGui.TableNextColumn(); if (!narrow) ImGui.TableNextColumn();
                    }
                    var buys = grp.OrderBy(b => b.Offer.Price).ToList();
                    int units = buys.Sum(b => b.Offer.Qty);
                    long cost = buys.Sum(b => b.Offer.Price * b.Offer.Qty);
                    var st = buyer.StopStatus.GetValueOrDefault((stop.World, grp.Key));
                    bool buying = st == ItemStatus.Buying;
                    ImGui.TableNextRow();
                    if (buying) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Theme.Accent.Alpha(0.14f).U32());
                    ImGui.TableNextColumn(); Wrap($"{units:N0}x {buys[0].Item.Name}", StatusColor(st, Theme.Text));
                    if (narrow) Widgets.Muted($"{cost:N0} gil");
                    ImGui.TableNextColumn(); DrawOffers(stop, grp.Key, buys, buying);
                    if (!narrow) { ImGui.TableNextColumn(); ImGui.TextUnformatted($"{cost:N0}"); }
                    ImGui.TableNextColumn(); StatusCell(st, narrow);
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

    // texto que quebra dentro da coluna (em vez de ser cortado)
    static void Wrap(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    static float StatusColW(bool narrow) => narrow ? 26 * S : 110 * S;

    // status: pílula com texto, ou só o ícone (com dica) quando a tabela está estreita
    static void StatusCell(ItemStatus st, bool iconOnly)
    {
        if (!iconOnly) { StatusPill(st); return; }
        var (txt, col, icon) = st switch
        {
            ItemStatus.Done => (Loc.T("Comprado"), Theme.Success, FontAwesomeIcon.Check),
            ItemStatus.Buying => (Loc.T("Comprando"), Theme.Accent, FontAwesomeIcon.ShoppingCart),
            ItemStatus.Skipped => (Loc.T("Pulado"), Theme.Danger, FontAwesomeIcon.Forward),
            _ => (Loc.T("Pendente"), Theme.TextMute, FontAwesomeIcon.Clock)
        };
        Widgets.Icon(icon, col);
        if (ImGui.IsItemHovered()) Widgets.Tooltip(txt);
    }

    static void StatusPill(ItemStatus st)
    {
        var (txt, col, icon) = st switch
        {
            ItemStatus.Done => (Loc.T("Comprado"), Theme.Success, FontAwesomeIcon.Check),
            ItemStatus.Buying => (Loc.T("Comprando"), Theme.Accent, FontAwesomeIcon.ShoppingCart),
            ItemStatus.Skipped => (Loc.T("Pulado"), Theme.Danger, FontAwesomeIcon.Forward),
            _ => (Loc.T("Pendente"), Theme.TextMute, FontAwesomeIcon.Clock)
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
        PageHeader(Loc.T("Cristais"), Loc.T("Defina quanto precisa de cada cristal. O plugin soma inventário + retainers, compra só o que falta e deposita nos retainers quando o inventário chega ao limite."));

        long need = 0, have = 0, missing = 0;
        foreach (var (id, target) in cfg.CrystalTargets)
        {
            if (target <= 0) continue;
            need += target; var t = crystals.Total(id); have += Math.Min(t, target); missing += Math.Max(0, target - t);
        }
        var rets = crystals.Retainers;
        TimeSpan? oldest = rets.Count == 0 ? null : DateTime.UtcNow - rets.Values.Min(r => r.Updated);
        KpiRow(
            (FontAwesomeIcon.Bullseye, Theme.Accent, Loc.T("Meta total"), need.ToString("N0"), Loc.T("unidades"), need == 0 ? null : (float)have / need),
            (FontAwesomeIcon.Gem, Theme.Teal, Loc.T("Faltam comprar"), missing.ToString("N0"), Loc.F("{0} tipo(s)", CrystalsMissingKinds()), null),
            (FontAwesomeIcon.Users, Theme.Info, Loc.T("Retainers lidos"), rets.Count.ToString(),
                oldest is { } o ? Loc.F("mais antigo há {0}", o.TotalHours >= 1 ? $"{(int)o.TotalHours} h" : $"{(int)o.TotalMinutes} min") : Loc.T("abra-os no sino"), null),
            (FontAwesomeIcon.Box, Theme.Warning, Loc.T("Limite no inventário"), $"{cfg.CrystalCap - buyer.CrystalMargin:N0}", Loc.T("por tipo"), null));

        // larga: tabela à esquerda e retainers à direita; estreita: tudo em uma coluna
        bool twoCols = ImGui.GetContentRegionAvail().X >= 860 * S;
        if (twoCols)
        {
            var avail = ImGui.GetContentRegionAvail();
            var rightW = MathF.Min(340 * S, avail.X * 0.34f);
            if (ImGui.BeginChild("##crysL", new Vector2(avail.X - rightW - 16 * S, avail.Y), false))
                DrawCrystalMain(missing);
            ImGui.EndChild();
            ImGui.SameLine(0, 16 * S);
            if (ImGui.BeginChild("##crysR", new Vector2(rightW, avail.Y), false))
                DrawCrystalSide();
            ImGui.EndChild();
        }
        else
        {
            DrawCrystalMain(missing);
            ImGui.Dummy(new Vector2(0, 6 * S));
            DrawCrystalSide();
        }
    }

    void DrawCrystalMain(long missing)
    {
        Card("##crysTable", DrawCrystalTable);
        bool ready = !loading && buyer.State == Step.Idle && missing > 0 && !string.IsNullOrEmpty(homeDc) && !string.IsNullOrEmpty(homeWorld) && Universalis.WorldDc.Count > 0;
        if (Widgets.Button("calcCrys", FontAwesomeIcon.Route, loading ? Loc.T("Calculando...") : "Calcular rota de cristais", ButtonKind.Primary, 0,
                string.IsNullOrEmpty(homeWorld) ? Loc.T("Escolha o mundo de origem na página Lista.") : null, !ready))
            CalculateCrystals();
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.FileImport, Loc.T("Importar da lista")), 8 * S);
        if (Widgets.Button("importCrys", FontAwesomeIcon.FileImport, Loc.T("Importar da lista"), ButtonKind.Secondary, 0,
                Loc.T("Copia as linhas de cristais da lista colada na página Lista para as metas.")))
            ImportCrystalsFromList();
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Eraser, Loc.T("Zerar metas")), 8 * S);
        if (Widgets.Button("zeroCrys", FontAwesomeIcon.Eraser, Loc.T("Zerar metas"), ButtonKind.Ghost)) cfg.CrystalTargets.Clear();
        if (status != "" && planKind == RunKind.Crystals) { ImGui.PushTextWrapPos(0); Widgets.Dim(status); ImGui.PopTextWrapPos(); }
    }

    void DrawCrystalSide()
    {
        Card("##rets", DrawRetainers);
        Card("##crysHow", () =>
        {
            CardTitle(Loc.T("Como funciona"));
            ImGui.PushTextWrapPos(0);
            Widgets.Dim(Loc.T("1. Abra cada retainer uma vez no sino: o plugin lê os cristais dele."));
            Widgets.Dim(Loc.T("2. Defina as metas e calcule a rota. Os pontos de depósito aparecem na Rota."));
            Widgets.Dim(Loc.T("3. Antes de uma pilha passar do limite, o plugin usa /li binn (pousada + sino do mundo de origem), deposita nos retainers com espaço e volta para a rota."));
            ImGui.PopTextWrapPos();
        });
    }

    // Colunas conforme a largura: nome nunca é cortado; Inventário/Retainers somem primeiro
    // (continuam na dica do Total), e em janelas bem estreitas o nome vira só o ícone.
    void DrawCrystalTable()
    {
        CardTitle(Loc.T("Metas por cristal"), Loc.T("Deixe 0 no que não precisa."));
        var avail = Avail;
        bool showSplit = avail >= 600 * S;
        bool showName = avail >= 380 * S;
        var icon = 22 * S;
        var nameW = 0f;
        if (showName)
            for (uint id = 8; id <= 19; id++) nameW = MathF.Max(nameW, ImGui.CalcTextSize(CrystalTracker.NameOf(id)).X);
        var firstW = icon + (showName ? 8 * S + nameW : 0) + 4 * S;

        if (!ImGui.BeginTable("##ct", showSplit ? 6 : 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(showName ? Loc.T("Cristal") : "", ImGuiTableColumnFlags.WidthFixed, firstW);
        ImGui.TableSetupColumn(Loc.T("Meta"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
        if (showSplit)
        {
            ImGui.TableSetupColumn(Loc.T("Inventário"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(Loc.T("Retainers"), ImGuiTableColumnFlags.WidthStretch, 1f);
        }
        ImGui.TableSetupColumn(Loc.T("Total"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn(Loc.T("Faltam"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableHeadersRow();
        var items = Plugin.Data.GetExcelSheet<Item>();
        for (int tier = 0; tier < 3; tier++)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); Widgets.Overline(showName ? CrystalTracker.Tiers[tier] + "s" : CrystalTracker.Tiers[tier][..1]);
            for (int el = 0; el < 6; el++)
            {
                var id = CrystalTracker.IdOf(tier, el);
                var target = cfg.CrystalTargets.GetValueOrDefault(id);
                var inv = crystals.InInventory(id); var ret = crystals.InRetainers(id); var tot = inv + ret;
                var miss = Math.Max(0, target - tot);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var ic = items.TryGetRow(id, out var it) ? (uint)it.Icon : 0;
                Widgets.GameIcon(ic, icon, 4);
                if (!showName && ImGui.IsItemHovered()) Widgets.Tooltip(CrystalTracker.NameOf(id));
                if (showName)
                {
                    ImGui.SameLine(0, 8 * S);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(target > 0 ? Theme.Text : Theme.TextDim, CrystalTracker.NameOf(id));
                }
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt($"##tg{id}", ref target, 0, 0))
                {
                    target = Math.Clamp(target, 0, 999_999);
                    if (target == 0) cfg.CrystalTargets.Remove(id); else cfg.CrystalTargets[id] = target;
                }
                if (showSplit)
                {
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(inv >= cfg.CrystalCap ? Theme.Warning : Theme.TextDim, inv.ToString("N0"));
                    ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Theme.TextDim, ret.ToString("N0"));
                }
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
                ImGui.TextColored(!showSplit && inv >= cfg.CrystalCap ? Theme.Warning : Theme.Text, tot.ToString("N0"));
                if (!showSplit && ImGui.IsItemHovered()) Widgets.Tooltip(Loc.F("Inventário: {0}\nRetainers: {1}", inv.ToString("N0"), ret.ToString("N0")));
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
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
        CardTitle(Loc.T("Retainers"), rets.Count == 0 ? Loc.T("Nenhum lido ainda: abra cada um no sino.") : Loc.T("Cristais lidos da última vez que cada um foi aberto."));
        ulong? forget = null;
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var total = r.Counts.Values.Sum();
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? Loc.T("agora") : age.TotalHours < 1 ? Loc.F("há {0} min", (int)age.TotalMinutes) : age.TotalDays < 1 ? Loc.F("há {0} h", (int)age.TotalHours) : Loc.F("há {0} d", (int)age.TotalDays);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(r.Name);
            ImGui.SameLine(); Widgets.Muted($"{total:N0} · {ageText}");
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.GetFrameHeight());
            if (Widgets.Button($"fr{rid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, Loc.T("Esquecer este retainer (volta quando você abrir de novo)"))) forget = rid;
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
        PageHeader(Loc.T("Execução"), Loc.T("Acompanhe, pause e continue a compra."));
        var running = buyer.State != Step.Idle;
        var progs = buyer.Progress.Values.ToList();
        int needU = progs.Sum(p => p.Need), boughtU = progs.Sum(p => Math.Min(p.Bought, p.Need));
        long spent = progs.Sum(p => p.Spent);
        KpiRow(
            (FontAwesomeIcon.ChartPie, Theme.Accent, Loc.T("Progresso"), needU == 0 ? "—" : $"{100.0 * boughtU / needU:0}%", $"{boughtU:N0}/{needU:N0}", needU == 0 ? null : (float)boughtU / needU),
            (FontAwesomeIcon.Coins, Theme.Success, Loc.T("Gil gasto"), FmtGil(spent), plan != null ? Loc.F("de ~{0}", FmtGil(plan.Cost + plan.VendorCost)) : "", null),
            (FontAwesomeIcon.Clock, Theme.Info, Loc.T("Tempo"), Dur(buyer.Elapsed), running ? $"{Loc.F("restam ~{0}", Dur(buyer.Remaining()))}" : "", null),
            (FontAwesomeIcon.Archive, Theme.Teal, Loc.T("Depósitos"), buyer.Deposits.ToString(), buyer.PlannedDeposits > 0 ? Loc.F("de ~{0} previstos", buyer.PlannedDeposits) : "", null));

        Card("##now", () =>
        {
            var (txt, col) = !running ? (Loc.T("Parado"), Theme.TextMute)
                : buyer.Paused ? (Loc.T("Pausado"), Theme.Warning)
                : buyer.PauseRequested ? (Loc.T("Pausando no próximo ponto seguro..."), Theme.Warning)
                : (StepText(buyer.State), Theme.Success);
            Widgets.FontText(Plugin.Fonts.Title, txt, col);
            if (buyer.CurrentLabel != "") Widgets.Dim(buyer.CurrentLabel);
            else Widgets.Muted(running ? Loc.T("Preparando...") : plan == null ? Loc.T("Calcule uma rota para começar.") : Loc.T("Pronto para começar."));
            if (buyer.Summary != "") ImGui.TextColored(Theme.Accent, buyer.Summary);
            if (buyer.BlockedWorlds.Count > 0) ImGui.TextColored(Theme.Warning, Loc.F("Mundos ignorados nesta execução: {0}", string.Join(", ", buyer.BlockedWorlds)));
            if (running) Widgets.Muted(Loc.F("Termina por volta de {0}", (DateTime.Now + buyer.Remaining()).ToString("HH:mm")));
            ImGui.Dummy(new Vector2(0, 4 * S));

            if (!running)
            {
                var canStart = plan != null && (plan.Stops.Count > 0 || plan.Vendor.Count > 0);
                if (Widgets.Button("start", FontAwesomeIcon.Play, buyer.DryRun ? Loc.T("Iniciar simulação") : Loc.T("Iniciar compra"), ButtonKind.Primary, 200 * S,
                        canStart ? null : Loc.T("Calcule uma rota primeiro."), !canStart))
                    StartRun();
            }
            else
            {
                DrawPauseButton("runPause", 160 * S);
                SameLineIf(120 * S, 8 * S);
                if (Widgets.Button("runStop", FontAwesomeIcon.Stop, Loc.T("Parar"), ButtonKind.Danger, 120 * S, Loc.T("Para de vez (não dá para continuar depois)."))) buyer.Stop();
            }
            var dryLabel = Loc.T("Simulação (não compra nada)");
            var btnH = ImGui.GetItemRectSize().Y;
            SameLineIf(ImGui.CalcTextSize(dryLabel).X + 50 * S, 18 * S);
            if (ImGui.GetCursorPosX() > ImGui.GetStyle().WindowPadding.X + 1) ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (btnH - 18 * S) / 2);
            var dry = buyer.DryRun;
            using (ImRaii.Disabled(running))
                if (Widgets.Toggle("dry", Loc.T("Simulação (não compra nada)"), ref dry, Loc.T("Percorre a rota sem comprar. Desligada por padrão."))) buyer.DryRun = dry;
        }, running ? (buyer.Paused ? Theme.Warning : Theme.Success) : null);

        if (progs.Count == 0) return;
        if (!ImGui.BeginChild("##progs", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }
        Card("##items", () =>
        {
            CardTitle(Loc.T("Itens"));
            bool narrow = Avail < 600 * S;   // estreito: gil e origem vão para baixo do nome, status vira ícone
            if (!ImGui.BeginTable("##pt", narrow ? 3 : 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn(Loc.T("Item"), ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableSetupColumn(Loc.T("Comprado"), ImGuiTableColumnFlags.WidthStretch, 1.6f);
            if (!narrow)
            {
                ImGui.TableSetupColumn(Loc.T("Gil"), ImGuiTableColumnFlags.WidthFixed, 100 * S);
                ImGui.TableSetupColumn(Loc.T("Onde"), ImGuiTableColumnFlags.WidthFixed, 110 * S);
            }
            ImGui.TableSetupColumn(Loc.T("Status"), ImGuiTableColumnFlags.WidthFixed, StatusColW(narrow));
            ImGui.TableHeadersRow();
            foreach (var p in progs.OrderBy(p => p.Bought >= p.Need).ThenBy(p => p.Name))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); Wrap(p.Name, Theme.Text);
                if (narrow) Widgets.Muted($"{p.Spent:N0} gil · {(p.Vendor ? Loc.T("vendedor") : Loc.T("Market Board"))}");
                ImGui.TableNextColumn();
                var y = ImGui.GetCursorPosY();
                var count = $"{p.Bought:N0}/{p.Need:N0}";
                var barW = MathF.Min(90 * S, Avail - ImGui.CalcTextSize(count).X - 8 * S);
                if (barW >= 30 * S)
                {
                    ImGui.SetCursorPosY(y + 6 * S);
                    Widgets.Progress(p.Need == 0 ? 0 : (float)p.Bought / p.Need, p.Bought >= p.Need ? Theme.Success : Theme.Accent, barW, 5);
                    ImGui.SameLine(0, 8 * S); ImGui.SetCursorPosY(y);
                }
                Widgets.Dim(count);
                if (!narrow)
                {
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Spent.ToString("N0"));
                    ImGui.TableNextColumn(); Widgets.Muted(p.Vendor ? Loc.T("vendedor") : Loc.T("Market Board"));
                }
                ImGui.TableNextColumn();
                StatusCell(p.Bought >= p.Need ? ItemStatus.Done : p.Skipped ? ItemStatus.Skipped : ItemStatus.Pending, narrow);
            }
            ImGui.EndTable();
        });
        ImGui.EndChild();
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

    void StartRun()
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

    void DrawSettings()
    {
        PageHeader(Loc.T("Configurações"), Loc.T("Tudo é salvo automaticamente."));
        if (!ImGui.BeginChild("##set", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        Card("##look", DrawAppearance, Theme.Accent);

        Card("##limits", () =>
        {
            CardTitle(Loc.T("Limites de preço"));
            var tol = (buyer.Tolerance - 1f) * 100f;
            if (Labeled(Loc.T("Tolerância de preço por unidade (%)"), 240 * S, id => ImGui.SliderFloat(id, ref tol, 0, 50),
                    Loc.T("O plugin ignora ofertas acima do preço planejado mais esta tolerância."))) buyer.Tolerance = 1f + tol / 100f;
            var max = buyer.MaxGilPerItem;
            if (IntField(Loc.T("Teto de gil por unidade"), ref max, 10_000, 100_000, 240 * S, Loc.T("Nunca compra uma unidade acima deste valor."))) buyer.MaxGilPerItem = max;
        });

        Card("##avoid", () =>
        {
            CardTitle(Loc.T("Mundos proibidos"), Loc.T("O plugin nunca compra nem viaja para estes mundos. Separe por vírgula. Vale no próximo cálculo de rota."));
            var txt = cfg.AvoidWorlds;
            ImGui.SetNextItemWidth(Math.Min(Avail, 360 * S));
            if (ImGui.InputTextWithHint("##avoidWorlds", "Balmung, Gilgamesh", ref txt, 400)) cfg.AvoidWorlds = txt;
            if (Universalis.WorldDc.Count > 0)
            {
                var unknown = AutoBuyer.ParseWorlds(txt).Where(x => !Universalis.WorldDc.Keys.Any(k => k.Equals(x, StringComparison.OrdinalIgnoreCase))).ToList();
                if (unknown.Count > 0) ImGui.TextColored(Theme.Warning, Loc.F("Mundo não reconhecido: {0}", string.Join(", ", unknown)));
            }
        });

        Card("##recheck", () =>
        {
            CardTitle(Loc.T("Itens pulados"), Loc.T("No fim da compra, todos os itens que faltaram (inclusive os pulados) são re-checados de uma vez no Universalis, com dados novos, pelo mais barato entre os mundos."));
            var rp = buyer.MaxReplans;
            if (Labeled(Loc.T("Re-checagens no fim da rota"), 240 * S, id => ImGui.SliderInt(id, ref rp, 0, 6))) buyer.MaxReplans = rp;
        });

        Card("##crys", () =>
        {
            CardTitle(Loc.T("Cristais"));
            var margin = buyer.CrystalMargin;
            if (IntField(Loc.T("Folga antes do limite de 9.999"), ref margin, 100, 1000, 240 * S,
                    Loc.T("Deposita quando faltar menos que isso para o limite. 0 = usa o limite inteiro."))) buyer.CrystalMargin = Math.Min(margin, 9000);
        });

        Card("##delays", () =>
        {
            CardTitle(Loc.T("Atrasos entre ações"), Loc.T("Cada ação espera um tempo sorteado entre o mínimo e o máximo."));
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

        Card("##about", () =>
        {
            CardTitle(Loc.T("Comandos e créditos"));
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
        ImGui.EndChild();
    }

    // ===================== Aparência =====================
    float? pendingScale;   // o tamanho só é aplicado ao soltar o controle (senão a janela muda embaixo do mouse)

    static readonly (string Label, float Value)[] SizePresets = { ("Pequeno", 0.85f), ("Normal", 1f), ("Grande", 1.15f), ("Enorme", 1.3f) };
    static readonly (string Mode, FontAwesomeIcon Icon, string Label)[] SidebarModes =
    {
        ("auto", FontAwesomeIcon.Magic, "Automática"), ("full", FontAwesomeIcon.Columns, "Completa"), ("compact", FontAwesomeIcon.Bars, "Só ícones"),
    };

    void DrawAppearance()
    {
        CardTitle(Loc.T("Aparência"), Loc.T("Muda na hora e fica salvo."));

        Widgets.Dim(Loc.T("Idioma"));
        if (Widgets.Button("langEn", null, "English", cfg.Language == "en" ? ButtonKind.Primary : ButtonKind.Secondary)) cfg.Language = "en";
        SameLineIf(Widgets.ButtonWidth(null, "Português (Brasil)"), 6 * S);
        if (Widgets.Button("langPt", null, "Português (Brasil)", cfg.Language == "pt-BR" ? ButtonKind.Primary : ButtonKind.Secondary)) cfg.Language = "pt-BR";
        ImGui.Dummy(new Vector2(0, 6 * S));

        // cor de destaque
        Widgets.Dim(Loc.T("Cor de destaque"));
        Swatches("acc", Theme.AccentPresets, cfg.AccentColor, c => cfg.AccentColor = c);
        CustomColor("accCustom", cfg.AccentColor, c => cfg.AccentColor = c);
        ImGui.Dummy(new Vector2(0, 2 * S));

        // fundo
        Widgets.Dim(Loc.T("Fundo"));
        Swatches("bg", Theme.BackgroundPresets, cfg.BackgroundColor, c => cfg.BackgroundColor = c);
        CustomColor("bgCustom", cfg.BackgroundColor, c => cfg.BackgroundColor = c);
        ImGui.Dummy(new Vector2(0, 2 * S));

        var op = cfg.WindowOpacity * 100f;
        if (Labeled(Loc.T("Opacidade da janela (%)"), 240 * S, id => ImGui.SliderFloat(id, ref op, 50, 100, "%.0f"),
                Loc.T("Deixa o fundo da janela transparente para ver o jogo atrás."))) cfg.WindowOpacity = op / 100f;

        // tamanho do texto e da interface
        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(Loc.T("Tamanho do texto e da interface"));
        for (int i = 0; i < SizePresets.Length; i++)
        {
            var (label, value) = SizePresets[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(null, Loc.T(label)), 6 * S);
            var on = Math.Abs(cfg.UiScale - value) < 0.01f;
            if (Widgets.Button("sz" + label, null, Loc.T(label), on ? ButtonKind.Primary : ButtonKind.Secondary)) { cfg.UiScale = value; pendingScale = null; }
        }
        var pct = (pendingScale ?? cfg.UiScale) * 100f;
        Labeled(Loc.T("Ajuste fino (%)"), 240 * S, id =>
        {
            var changed = ImGui.SliderFloat(id, ref pct, 70, 160, "%.0f%%");
            if (ImGui.IsItemActive()) pendingScale = pct / 100f;
            if (ImGui.IsItemDeactivated() && pendingScale.HasValue)
            {
                cfg.UiScale = MathF.Round(pendingScale.Value * 20f) / 20f;   // passos de 5%
                pendingScale = null;
            }
            return changed;
        }, Loc.T("Arraste e solte: o tamanho muda quando você solta."));

        // barra lateral
        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(Loc.T("Barra lateral"));
        for (int i = 0; i < SidebarModes.Length; i++)
        {
            var (mode, icon, label) = SidebarModes[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(icon, Loc.T(label)), 6 * S);
            var on = cfg.SidebarMode == mode;
            if (Widgets.Button("sb" + mode, icon, Loc.T(label), on ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                    mode == "auto" ? Loc.T("Vira só ícones quando a janela fica estreita.") : null)) cfg.SidebarMode = mode;
        }

        ImGui.Dummy(new Vector2(0, 4 * S));
        if (Widgets.Button("lookReset", FontAwesomeIcon.Undo, Loc.T("Restaurar padrão"), ButtonKind.Ghost))
        {
            var d = new Configuration();
            cfg.AccentColor = d.AccentColor; cfg.BackgroundColor = d.BackgroundColor;
            cfg.WindowOpacity = d.WindowOpacity; cfg.UiScale = d.UiScale; cfg.SidebarMode = d.SidebarMode;
            pendingScale = null;
        }
    }

    // bolinhas de cor; a escolhida ganha um anel
    static void Swatches(string id, (string Name, uint Rgb)[] presets, uint current, Action<uint> set)
    {
        var d = 24 * S;
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < presets.Length; i++)
        {
            if (i > 0) SameLineIf(d, 8 * S);
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(d))) set(presets[i].Rgb);
            var hovered = ImGui.IsItemHovered();
            if (hovered) Widgets.Tooltip(Loc.T(presets[i].Name));
            var c = pos + new Vector2(d / 2);
            var col = Theme.Hex(presets[i].Rgb);
            dl.AddCircleFilled(c, d / 2 - 3 * S, col.U32());
            dl.AddCircle(c, d / 2 - 3 * S, Vector4.One.Alpha(0.15f).U32(), 0, 1);
            if (presets[i].Rgb == current) dl.AddCircle(c, d / 2, Theme.Text.U32(), 0, 2 * S);
            else if (hovered) dl.AddCircle(c, d / 2, Theme.TextMute.U32(), 0, 1.5f * S);
        }
    }

    // seletor livre de cor (abre o seletor do ImGui)
    static void CustomColor(string id, uint current, Action<uint> set)
    {
        SameLineIf(24 * S + 70 * S, 12 * S);
        var v = Theme.Hex(current);
        var rgb = new Vector3(v.X, v.Y, v.Z);
        if (ImGui.ColorEdit3("##" + id, ref rgb, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha))
            set(Theme.ToRgb(new Vector4(rgb, 1)));
        Tip(Loc.T("Escolher outra cor"));
        ImGui.SameLine(0, 6 * S); ImGui.AlignTextToFramePadding(); Widgets.Muted(Loc.T("outra"));
    }

    // ===================== calculo =====================
    void CalculateItems() => _ = Task.Run(async () =>
    {
        loading = true; planKind = RunKind.Items;
        try
        {
            status = Loc.T("Consultando Universalis...");
            var parsed = TeamcraftParser.Parse(input, Plugin.Data.GetExcelSheet<Item>());
            await Universalis.LoadMeta();
            if (!Universalis.DcRegion.TryGetValue(homeDc, out var region)) { status = Loc.F("DC '{0}' não encontrado.", homeDc); return; }
            var scope = crossDc ? region : homeDc;
            var offers = AutoBuyer.WithoutWorlds(await Universalis.Fetch(scope, parsed), AutoBuyer.ParseWorlds(cfg.AvoidWorlds));
            Func<uint, VendorOffer?>? vendorFor = null;
            if (cfg.UseVendors)
            {
                status = Loc.T("Procurando vendedores NPC...");
                var terr = Game.Territory;
                vendorFor = id => CrystalTracker.IsCrystal(id) ? null : Vendors.Find(id, terr);
            }
            var p = Planner.Build(parsed, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => maxOverspend, vendorFor);
            p = p with { Deposits = Planner.PlanDeposits(p.Stops, crystals.InInventory, cfg.CrystalCap - buyer.CrystalMargin) };
            SetPlan(p, parsed, RunKind.Items);
            status = Loc.F("{0} itens lidos: {1} servidores, {2} no vendedor, {3} fora do plano.", parsed.Count, p.Stops.Count, p.Vendor.Count, p.Skipped.Count);
            page = Page.Route;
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
            page = Page.Route;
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
