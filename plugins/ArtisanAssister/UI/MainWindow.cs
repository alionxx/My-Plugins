using System.Numerics;
using System.Text.Json;
using ArtisanAssister.Automation;
using ArtisanAssister.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
namespace ArtisanAssister.UI;

public class MainWindow : Window
{
    enum Page { List, Plan, Stock, Run, Settings }

    static readonly (Page Page, FontAwesomeIcon Icon, string Title, string Hint)[] Nav =
    {
        (Page.List, FontAwesomeIcon.ListUl, "Produtos", "O que craftar"),
        (Page.Plan, FontAwesomeIcon.LayerGroup, "Etapas", "Divisão e materiais"),
        (Page.Stock, FontAwesomeIcon.Warehouse, "Estoque", "Retainers e faltas"),
        (Page.Run, FontAwesomeIcon.Play, "Execução", "Andamento e controle"),
        (Page.Settings, FontAwesomeIcon.Cog, "Configurações", "Limites e aparência"),
    };

    readonly Configuration cfg; readonly GameData data; readonly StockTracker stock; readonly Runner runner;

    Page page = Page.List;
    string search = "", status = "";
    bool calculating;
    int startFrom;
    BatchPlan? plan;
    string planSig = "";
    volatile Tuple<BatchPlan, string>? pendingBox;

    static float S => Theme.Scale;

    public MainWindow(Configuration c, GameData d, StockTracker s, Runner r)
        : base("Artisan Assister###AASSIST", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        cfg = c; data = d; stock = s; runner = r;
        Size = new Vector2(1080, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 380), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        lastSig = Signature();
    }

    // ---------- salvamento automático (1 s depois da última mudança) ----------
    string lastSig; DateTime lastChange; bool dirty;

    string Signature() =>
        $"{cfg.CrystalCap}|{cfg.CrystalMargin}|{cfg.ReserveSlots}|{cfg.UseLiveFreeSlots}|{cfg.UseFinalsFromStock}|{cfg.UseIntermediatesFromStock}|{cfg.DepositLeftovers}|{cfg.DepositCrystalsAtEnd}|" +
        $"{cfg.UseLifestreamBell}|{cfg.MaxCraftRetries}|{cfg.QuickSynth}|{cfg.UseDelays}|{cfg.DelayMin}|{cfg.DelayMax}|{cfg.AccentColor}|{cfg.BackgroundColor}|" +
        $"{cfg.WindowOpacity}|{cfg.UiScale}|{cfg.SidebarMode}|{EntriesSig()}";

    string EntriesSig() => string.Join(",", cfg.Entries.Select(e => $"{e.ItemId}:{e.Quantity}:{(int)e.Kind}"));

    void AutoSave()
    {
        var sig = Signature();
        if (sig != lastSig) { lastSig = sig; lastChange = DateTime.UtcNow; dirty = true; }
        if (dirty && DateTime.UtcNow - lastChange > TimeSpan.FromSeconds(1)) { try { cfg.Save(); } catch { } dirty = false; }
    }

    IDisposable? bodyFont;

    public override void PreDraw()
    {
        Theme.Configure(cfg.AccentColor, cfg.BackgroundColor, cfg.WindowOpacity, cfg.UiScale);
        Plugin.Fonts.EnsureScale(cfg.UiScale);
        Theme.Push();
        bodyFont = Plugin.Fonts.Body.Push();
    }

    public override void PostDraw()
    {
        bodyFont?.Dispose(); bodyFont = null;
        Theme.Pop();
    }

    // ===================== componentes (iguais aos do Teamcraft Buyer) =====================
    static string Dur(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";

    // "por volta de sáb 16:13 (daqui a ~32 h 09 min)"; hoje mostra só a hora
    static string When(TimeSpan left)
    {
        var at = DateTime.Now + left;
        var day = at.Date == DateTime.Today ? "" : at.Date == DateTime.Today.AddDays(1) ? "amanhã " : at.ToString("ddd ", new System.Globalization.CultureInfo("pt-BR"));
        return $"por volta de {day}{at:HH:mm} (daqui a ~{Dur(left)})";
    }

    static void Tip(string text) { if (ImGui.IsItemHovered()) Widgets.Tooltip(text); }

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
        if (sub != null) { ImGui.PushTextWrapPos(0); ImGui.TextColored(Theme.TextMute, sub); ImGui.PopTextWrapPos(); }
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    static void PageHeader(string title, string sub)
    {
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        ImGui.PushTextWrapPos(0); ImGui.TextColored(Theme.TextMute, sub); ImGui.PopTextWrapPos();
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

    static void SameLineIf(float nextWidth, float spacing = -1)
    {
        var sp = spacing < 0 ? ImGui.GetStyle().ItemSpacing.X : spacing;
        ImGui.SameLine(0, sp);
        if (ImGui.GetContentRegionAvail().X < nextWidth) ImGui.NewLine();
    }

    static void Wrap(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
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

    public override void Draw()
    {
        if (pendingBox is { } pb && !runner.Running)
        {
            pendingBox = null;
            plan = pb.Item1; planSig = pb.Item2; startFrom = 0;
            runner.SetPlan(plan);
        }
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
            var pad = (contentW < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
            ImGui.SetCursorPos(pad);
            if (ImGui.BeginChild("##contentInner", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
            {
                switch (page)
                {
                    case Page.Plan: DrawPlan(); break;
                    case Page.Stock: DrawStock(); break;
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
    bool PlanStale => plan != null && planSig != PlanInputsSig() && !runner.Running;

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
        ImGui.SetCursorPos(new Vector2(pad, 20 * S));
        var innerW = full.X - pad * 2;

        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var logo = 38 * S;
        dl.AddRectFilled(p, p + new Vector2(logo), Theme.Accent.U32(), 10 * S);
        dl.AddRectFilled(p, p + new Vector2(logo, logo / 2), Vector4.One.Alpha(0.12f).U32(), 10 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(logo / 2), FontAwesomeIcon.Hammer, Theme.AccentText);
        var tx = p.X + logo + 12 * S;
        var textW = innerW - logo - 12 * S;
        float th;
        using (Plugin.Fonts.Heading.Push())
        {
            dl.AddText(new Vector2(tx, p.Y - 2 * S), Theme.Text.U32(), Widgets.Ellipsize("ARTISAN ASSISTER", textW));
            th = ImGui.GetTextLineHeight();
        }
        dl.AddText(new Vector2(tx, p.Y + th - 4 * S), Theme.TextMute.U32(), Widgets.Ellipsize("Crafts grandes em etapas", textW));
        ImGui.Dummy(new Vector2(innerW, logo));
        ImGui.Dummy(new Vector2(0, 14 * S));

        ImGui.SetCursorPosX(pad);
        Widgets.Overline("Navegação");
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

        ImGui.SetCursorPos(new Vector2(x, 18 * S));
        var p = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(p, p + new Vector2(size), Theme.Accent.U32(), 10 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(size / 2), FontAwesomeIcon.Hammer, Theme.AccentText);
        ImGui.Dummy(new Vector2(size));
        ImGui.Dummy(new Vector2(0, 10 * S));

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
        if (ImGui.IsItemHovered()) Widgets.Tooltip(running ? $"{txt}: etapa {runner.BatchIndex + 1}" : txt);
        if (running)
        {
            ImGui.SetCursorPosX(x);
            if (runner.Paused || runner.PauseRequested)
            { if (Widgets.Button("csPause", FontAwesomeIcon.Play, null, ButtonKind.Primary, size, "Continuar")) runner.Resume(); }
            else if (Widgets.Button("csPause", FontAwesomeIcon.Pause, null, ButtonKind.Secondary, size, "Pausar")) runner.Pause();
            ImGui.SetCursorPosX(x);
            if (Widgets.Button("csStop", FontAwesomeIcon.Stop, null, ButtonKind.Danger, size, "Parar")) runner.Stop();
        }
    }

    (string, Vector4, FontAwesomeIcon) RunState() =>
        !runner.Running ? (runner.Phase == Phase.Finished ? "Concluído" : "Parado", runner.Phase == Phase.Finished ? Theme.Success : Theme.TextMute,
                           runner.Phase == Phase.Finished ? FontAwesomeIcon.Check : FontAwesomeIcon.Stop)
        : runner.Paused ? ("Pausado", Theme.Warning, FontAwesomeIcon.Pause)
        : runner.PauseRequested ? ("Pausando...", Theme.Warning, FontAwesomeIcon.Pause)
        : ("Executando", Theme.Success, FontAwesomeIcon.Play);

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
        var sub = !running ? (runner.DryRun ? "simulação ligada" : !ArtisanIpc.Available ? "Artisan não carregado" : "pronto")
            : runner.PullMode ? "puxando prontos dos retainers"
            : $"etapa {runner.BatchIndex + 1}/{total} · restam ~{Dur(runner.Remaining())}";
        dl.AddText(new Vector2(x, pos.Y + 32 * S), (runner.DryRun || !ArtisanIpc.Available ? Theme.Warning : Theme.TextMute).U32(), Widgets.Ellipsize(sub, tw));

        if (running)
        {
            float frac = runner.TotalCrafts == 0 ? 0 : (float)runner.CraftsFinished / runner.TotalCrafts;
            Widgets.DrawProgress(dl, new Vector2(pos.X + 14 * S, pos.Y + 58 * S), new Vector2(w - 28 * S, 4 * S), frac, col);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 14 * S, pos.Y + 72 * S));
            var bw = (w - 28 * S - 8 * S) / 2;
            DrawPauseButton("sbPause", bw);
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("sbStop", FontAwesomeIcon.Stop, "Parar", ButtonKind.Danger, bw)) runner.Stop();
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
    }

    void DrawPauseButton(string id, float width)
    {
        if (runner.Paused || runner.PauseRequested)
        {
            if (Widgets.Button(id, FontAwesomeIcon.Play, "Continuar", ButtonKind.Primary, width,
                    runner.PauseRequested ? "Cancela a pausa pedida." : "Continua de onde parou.")) runner.Resume();
        }
        else if (Widgets.Button(id, FontAwesomeIcon.Pause, "Pausar", ButtonKind.Secondary, width,
                     "Pausa no próximo ponto seguro (entre retainers ou entre receitas)."))
            runner.Pause();
    }

    // ===================== Produtos =====================
    void DrawList()
    {
        PageHeader("Produtos", "Adicione o que quer craftar. Projetos do workshop (peças de submarino, airship...) viram os itens que as fases pedem.");

        Card("##add", () =>
        {
            CardTitle("Adicionar");
            var w = MathF.Min(420 * S, Avail);
            Widgets.SearchBox("search", ref search, "Buscar receita ou projeto do workshop...", w);
            SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.FileImport, "Importar do Craft Planner"), 8 * S);
            if (Widgets.Button("importCp", FontAwesomeIcon.FileImport, "Importar do Craft Planner", ButtonKind.Secondary, 0,
                    "Lê as listas salvas pelo plugin Craft Planner.")) ImGui.OpenPopup("##cpLists");
            DrawCraftPlannerPopup();

            if (search.Trim().Length >= 2)
            {
                var q = search.Trim();
                var results = data.Searchable.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => !e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(30).ToList();
                ImGui.Dummy(new Vector2(0, 2 * S));
                if (results.Count == 0) Widgets.Muted("Nada encontrado.");
                if (ImGui.BeginTable("##res", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
                    ImGui.TableSetupColumn("Tipo", ImGuiTableColumnFlags.WidthFixed, 110 * S);
                    ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4 * S);
                    foreach (var r in results)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ItemCell(r.ItemId);
                        ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
                        Widgets.Pill(r.Kind == EntryKind.Workshop ? "Workshop" : $"{r.Job} {r.Level}", r.Kind == EntryKind.Workshop ? Theme.Violet : Theme.TextDim);
                        ImGui.TableNextColumn();
                        if (Widgets.Button($"add{r.ItemId}{r.Kind}", FontAwesomeIcon.Plus, null, ButtonKind.Primary, 0, "Adicionar"))
                            AddEntry(r.ItemId, r.Kind, 1);
                    }
                    ImGui.EndTable();
                }
            }
        });

        Card("##entries", () =>
        {
            CardTitle("Lista", cfg.Entries.Count == 0 ? "Vazia. Busque acima ou importe do Craft Planner." : $"{cfg.Entries.Count} produto(s). Shift + clique em -/+ muda de 10 em 10.");
            if (cfg.Entries.Count == 0) return;
            if (!ImGui.BeginTable("##ent", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn("Produto", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn("Tipo", ImGuiTableColumnFlags.WidthFixed, 110 * S);
            ImGui.TableSetupColumn("Quantidade", ImGuiTableColumnFlags.WidthFixed, 130 * S);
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
                    if (Widgets.Button($"rm{i}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, "Remover")) remove = e;
            }
            ImGui.EndTable();
            if (remove != null) cfg.Entries.Remove(remove);
        });

        if (cfg.Entries.Count > 0) Card("##stockList", DrawHaveCard);

        var ready = cfg.Entries.Count > 0 && !calculating && !runner.Running;
        if (Widgets.Button("calc", FontAwesomeIcon.LayerGroup, calculating ? "Calculando..." : "Calcular etapas", ButtonKind.Primary, 0,
                runner.Running ? "Espere a execução atual terminar." : null, !ready))
            Calculate();
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Eraser, "Limpar lista"), 8 * S);
        using (ImRaii.Disabled(runner.Running))
            if (Widgets.Button("clear", FontAwesomeIcon.Eraser, "Limpar lista", ButtonKind.Ghost) && ImGui.GetIO().KeyCtrl) cfg.Entries.Clear();
        Tip("Segure Ctrl e clique para apagar a lista inteira.");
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
        if (Widgets.Toggle(id, "Craftar tudo por quick synth (itens NQ)", ref q,
                "Muito mais rápido. Bom quando a qualidade não importa (ex.: peças de submarino).\n\n" +
                "O plugin liga o \"Use Quick Synthesis where possible\" do Artisan durante a execução e devolve como estava no fim " +
                "(ou ao pausar/parar). Receitas nunca craftadas antes são feitas 1x normal para liberar o quick synth; " +
                "receitas que o jogo não deixa fazer por quick synth são craftadas normal. Quick synth pode falhar e gastar material " +
                "se o seu craftsmanship/control estiver baixo para a receita."))
            cfg.QuickSynth = q;
        if (!cfg.QuickSynth) return;
        var st = ArtisanQs();
        ImGui.Indent(42 * S);
        if (st == null) Widgets.Muted(ArtisanIpc.Available
            ? "Não consegui ler o Artisan: ligue \"Use Quick Synthesis where possible\" nele (Endurance)."
            : "Artisan não carregado.");
        else Widgets.Muted(st == true ? "Artisan: quick synth ligado." : "Artisan: quick synth desligado (o plugin liga ao craftar).");
        ImGui.Unindent(42 * S);
    }

    // ---------- o que já tenho ----------
    void StockToggles(string id)
    {
        var f = cfg.UseFinalsFromStock;
        if (Widgets.Toggle(id + "fin", "Descontar produtos que já tenho", ref f,
                "Itens da lista (ou que o workshop pede) que já estão no inventário ou nos retainers não são craftados de novo."))
            cfg.UseFinalsFromStock = f;
        var i = cfg.UseIntermediatesFromStock;
        if (Widgets.Toggle(id + "int", "Usar intermediários que já tenho", ref i,
                "Sub-componentes prontos são retirados dos retainers no lugar do craft, e os materiais deles deixam de ser pedidos."))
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
        CardTitle("O que já tenho", rets == 0
            ? "Conta inventário + retainers lidos. Nenhum retainer lido ainda: abra cada um no sino uma vez."
            : $"Conta inventário + {rets} retainer(s) lido(s). Mudou algo? Recalcule as etapas.");
        using (ImRaii.Disabled(runner.Running)) StockToggles("list");

        ImGui.Dummy(new Vector2(0, 4 * S));
        var cands = PullCandidates();
        long units = cands.Sum(c => c.ToPull);
        int slotsNeeded = cands.Sum(c => (int)((c.ToPull + data.StackSize(c.Id) - 1) / data.StackSize(c.Id)));
        int free = Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots() : 0;
        var tip = cands.Count == 0
            ? "Nenhum item pronto da lista nos retainers lidos."
            : $"Vai ao sino e retira dos retainers os itens prontos que a lista entrega (para projetos do workshop, os itens das fases), até a quantidade pedida.\n\n{cands.Count} item(ns), {units:N0} unidade(s), ~{slotsNeeded} espaço(s); você tem {free} livre(s). Traz o que couber.";
        if (Widgets.Button("pull", FontAwesomeIcon.Download, "Puxar prontos para o inventário", ButtonKind.Secondary, 0, tip,
                runner.Running || cands.Count == 0))
        {
            runner.StartPull(cands.ToDictionary(c => c.Id, c => c.Target));
            page = Page.Run;
        }
        ImGui.SameLine(0, 10 * S); ImGui.AlignTextToFramePadding();
        if (cands.Count == 0) Widgets.Muted("nada pronto nos retainers");
        else Widgets.Muted($"{cands.Count} item(ns) · {Fmt(units)} un. · ~{slotsNeeded} espaços" + (slotsNeeded > free ? " (não cabe tudo)" : ""));
        if (cands.Count > 0 && ImGui.TreeNodeEx("Ver o que vem##pullList", ImGuiTreeNodeFlags.SpanAvailWidth))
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

    // listas salvas pelo Craft Planner (pluginConfigs/CraftPlanner.json)
    List<(string Name, List<CraftEntry> Entries)>? cpLists;

    void DrawCraftPlannerPopup()
    {
        if (!ImGui.BeginPopup("##cpLists")) { cpLists = null; return; }
        cpLists ??= ReadCraftPlannerLists();
        if (cpLists.Count == 0) Widgets.Muted("Nenhuma lista do Craft Planner encontrada.");
        foreach (var (name, entries) in cpLists)
            if (ImGui.Selectable($"{name}  ({entries.Count} itens)##cp{name}"))
            {
                foreach (var e in entries) AddEntry(e.ItemId, e.Kind, e.Quantity);
                status = $"Importados {entries.Count} produto(s) da lista \"{name}\".";
            }
        ImGui.EndPopup();
    }

    static List<(string, List<CraftEntry>)> ReadCraftPlannerLists()
    {
        var result = new List<(string, List<CraftEntry>)>();
        try
        {
            var dir = Plugin.PluginInterface.ConfigFile.DirectoryName!;
            var path = Path.Combine(dir, "CraftPlanner.json");
            if (!File.Exists(path)) return result;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("Lists", out var lists)) return result;
            foreach (var l in Values(lists))
            {
                var name = l.TryGetProperty("Name", out var n) ? n.GetString() ?? "Lista" : "Lista";
                var entries = new List<CraftEntry>();
                if (l.TryGetProperty("Entries", out var es))
                    foreach (var e in Values(es))
                    {
                        var kind = EntryKind.Recipe;
                        if (e.TryGetProperty("Kind", out var k))
                            kind = k.ValueKind == JsonValueKind.Number ? (EntryKind)k.GetInt32() : k.GetString() == "Workshop" ? EntryKind.Workshop : EntryKind.Recipe;
                        entries.Add(new CraftEntry { ItemId = e.GetProperty("ItemId").GetUInt32(), Quantity = e.GetProperty("Quantity").GetInt32(), Kind = kind });
                    }
                result.Add((name, entries));
            }
        }
        catch (Exception ex) { Plugin.Log.Warning(ex, "ArtisanAssister: não consegui ler as listas do Craft Planner"); }
        return result;
    }

    // Newtonsoft com TypeNameHandling grava listas como { "$type": ..., "$values": [...] }
    static IEnumerable<JsonElement> Values(JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray()
        : e.ValueKind == JsonValueKind.Object && e.TryGetProperty("$values", out var v) ? v.EnumerateArray()
        : Enumerable.Empty<JsonElement>();

    // ===================== cálculo =====================
    int SlotBudget() => Math.Max(1, (cfg.UseLiveFreeSlots && Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots() : 140) - cfg.ReserveSlots);
    int CrystalBudget() => Math.Max(1, cfg.CrystalCap - cfg.CrystalMargin);

    void Calculate()
    {
        // tudo o que lê o jogo acontece aqui (thread do jogo); o resto vai para outra thread
        var entries = cfg.Entries.Select(e => new CraftEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = e.Kind }).ToList();
        var totals = stock.Totals();
        int slots = SlotBudget(), crystals = CrystalBudget();
        var sig = PlanInputsSig();
        bool useFinals = cfg.UseFinalsFromStock, useInter = cfg.UseIntermediatesFromStock;
        calculating = true; status = "Calculando...";
        _ = Task.Run(() =>
        {
            try
            {
                var p = BatchPlanner.Build(entries, data, totals, useFinals, useInter, slots, crystals);
                pendingBox = Tuple.Create(p, sig);   // aplicado no próximo desenho (thread do jogo)
                status = p.Targets.Count == 0
                    ? "Nada para craftar: você já tem tudo (ou nenhum item tem receita)."
                    : $"{p.Batches.Count} etapa(s), {p.Batches.Sum(b => b.TotalCrafts):N0} craft(s). Limites: {crystals:N0} por cristal, {slots} espaços.";
                if (p.Targets.Count > 0) page = Page.Plan;
            }
            catch (Exception e) { status = "Erro: " + e.Message; Plugin.Log.Error(e, "ArtisanAssister: cálculo"); }
            finally { calculating = false; }
        });
    }

    // ===================== Etapas =====================
    void DrawPlan()
    {
        PageHeader("Etapas", "Cada etapa cabe no inventário: o plugin guarda o que terminou, retira só os materiais dela e manda as receitas ao Artisan.");
        var p = runner.Running ? runner.Plan : plan;
        if (p == null || p.Batches.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.LayerGroup, "Nenhuma divisão calculada", "Monte a lista em Produtos e clique em Calcular etapas.", ImGui.GetContentRegionAvail().Y - 60 * S);
            return;
        }

        var worst = p.Batches.OrderByDescending(b => b.MaxCrystal).First();
        var worstId = worst.Materials.Where(kv => GameData.IsCrystal(kv.Key)).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
        long totalCrystal = p.TotalMaterials.Where(kv => GameData.IsCrystal(kv.Key)).Sum(kv => kv.Value);
        KpiRow(
            (FontAwesomeIcon.LayerGroup, Theme.Accent, "Etapas", p.Batches.Count.ToString(), runner.Running ? $"{runner.DoneBatches.Count} feitas" : "o mínimo que cabe", runner.Running ? (float)runner.DoneBatches.Count / p.Batches.Count : null),
            (FontAwesomeIcon.Hammer, Theme.Info, "Crafts", Fmt(p.Batches.Sum(b => b.TotalCrafts)), $"{p.Targets.Count} produto(s)", null),
            (FontAwesomeIcon.Gem, Theme.Teal, "Cristal por etapa", Fmt(worst.MaxCrystal), worstId != 0 ? $"{data.Name(worstId)} · limite {Fmt(p.CrystalBudget)}" : $"limite {Fmt(p.CrystalBudget)}", p.CrystalBudget == 0 ? null : (float)worst.MaxCrystal / p.CrystalBudget),
            (FontAwesomeIcon.Box, Theme.Warning, "Espaços por etapa", p.Batches.Max(b => b.PeakSlots).ToString(), $"de {p.SlotBudget} livres", (float)p.Batches.Max(b => b.PeakSlots) / Math.Max(1, p.SlotBudget)));

        if (!ImGui.BeginChild("##batches", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        if (PlanStale)
            Card("##stale", () =>
            {
                CardTitle("A lista mudou", "Calcule de novo para atualizar as etapas.");
                if (Widgets.Button("recalc", FontAwesomeIcon.Sync, "Recalcular", ButtonKind.Primary, 0, null, calculating)) Calculate();
            }, Theme.Warning);

        if (p.Error != null) Card("##err", () => { CardTitle("Não coube"); Wrap(p.Error, Theme.Danger); }, Theme.Danger);

        if (p.Missing.Count > 0)
            Card("##miss", () =>
            {
                CardTitle("Faltam materiais", "Comparado com inventário + retainers já lidos. Abra os retainers no sino para atualizar, ou compre o que falta (Teamcraft Buyer).");
                ItemQtyList(p.Missing, Theme.Danger);
            }, Theme.Danger);

        if (p.NotCraftable.Count > 0)
            Card("##nc", () =>
            {
                CardTitle("Sem receita", "O workshop pede estes itens, mas eles não são craftados: separe-os à parte.");
                ItemQtyList(p.NotCraftable, Theme.TextDim);
            }, Theme.Violet);

        if (p.AlreadyHave.Count > 0)
            Card("##have", () =>
            {
                CardTitle("Produtos já prontos", "Você já tem estes; não serão craftados de novo.");
                ItemQtyList(p.AlreadyHave, Theme.Success);
            }, Theme.Success);

        if (p.IntermediatesFromStock.Count > 0)
            Card("##haveInt", () =>
            {
                CardTitle("Intermediários do estoque", "Você já tem estes prontos: entram nas etapas no lugar do craft (e os materiais deles não são pedidos).");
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
            ImGui.TableSetupColumn("Qtd", ImGuiTableColumnFlags.WidthFixed, 80 * S);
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
            using (Plugin.Fonts.Title.Push()) ImGui.TextColored(Theme.Text, $"Etapa {b.Index + 1}");
            if (isCur)
            {
                ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y0 + 3 * S);
                Widgets.Pill(runner.Phase == Phase.Craft ? "craftando" : "nos retainers", Theme.Accent, runner.Phase == Phase.Craft ? FontAwesomeIcon.Hammer : FontAwesomeIcon.Warehouse);
            }
            else if (done) { ImGui.SameLine(0, 10 * S); ImGui.SetCursorPosY(y0 + 3 * S); Widgets.Pill("concluída", Theme.Success, FontAwesomeIcon.Check); }

            var right = $"{b.TotalCrafts:N0} crafts  ·  {b.PeakSlots} espaços  ·  {Fmt(b.MaxCrystal)} cristais";
            var rw = ImGui.CalcTextSize(right).X;
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X >= rw + 8 * S)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - rw);
                ImGui.SetCursorPosY(y0 + 4 * S);
            }
            else ImGui.NewLine();
            Widgets.Muted(right);

            Wrap("Produz: " + string.Join(", ", b.Outputs.OrderBy(kv => data.Name(kv.Key)).Select(kv => $"{kv.Value:N0}x {data.Name(kv.Key)}")), Theme.TextDim);

            ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
            if (ImGui.TreeNodeEx($"Materiais a ter no inventário ({b.Materials.Count})##m{b.Index}", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                ItemQtyList(b.Materials, Theme.Text);
                ImGui.TreePop();
            }
            if (ImGui.TreeNodeEx($"Ordem de craft ({b.Crafts.Count} receitas)##c{b.Index}", ImGuiTreeNodeFlags.SpanAvailWidth | (isCur ? ImGuiTreeNodeFlags.DefaultOpen : 0)))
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
        ImGui.TableSetupColumn("Receita", ImGuiTableColumnFlags.WidthStretch, 3f);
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
            var doneN = runner.CraftsDone.GetValueOrDefault((b.Index, i));
            Widgets.Dim(st is StepState.Pending ? $"{c.Crafts:N0}x" + (c.Yield > 1 ? $" (={c.Crafts * c.Yield:N0})" : "") : $"{Math.Min(doneN, c.Crafts):N0}/{c.Crafts:N0}");
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding();
            var (txt, col, icon) = st switch
            {
                StepState.Done => ("Feito", Theme.Success, FontAwesomeIcon.Check),
                StepState.Crafting => ("Craftando", Theme.Accent, FontAwesomeIcon.Hammer),
                StepState.Failed => ("Faltou", Theme.Danger, FontAwesomeIcon.ExclamationTriangle),
                _ => ("Pendente", Theme.TextMute, FontAwesomeIcon.Clock),
            };
            if (narrow) { Widgets.Icon(icon, col); Tip(txt); } else Widgets.Pill(txt, col, icon);
        }
        ImGui.EndTable();
    }

    // ===================== Estoque =====================
    void DrawStock()
    {
        PageHeader("Estoque", "O jogo só mostra o que um retainer tem quando ele é aberto. Abra cada um no sino uma vez; o plugin atualiza sozinho durante a execução.");
        var rets = stock.Retainers;
        TimeSpan? oldest = rets.Count == 0 ? null : DateTime.UtcNow - rets.Values.Min(r => r.Updated);
        var p = runner.Running ? runner.Plan : plan;
        KpiRow(
            (FontAwesomeIcon.Users, Theme.Info, "Retainers lidos", rets.Count.ToString(),
                oldest is { } o ? $"mais antigo há {(o.TotalHours >= 1 ? $"{(int)o.TotalHours} h" : $"{(int)o.TotalMinutes} min")}" : "abra-os no sino", null),
            (FontAwesomeIcon.Box, Theme.Warning, "Espaços livres", Plugin.Client.IsLoggedIn ? StockTracker.FreeBagSlots().ToString() : "—", $"reserva {cfg.ReserveSlots}", null),
            (FontAwesomeIcon.ExclamationTriangle, p?.Missing.Count > 0 ? Theme.Danger : Theme.Success, "Materiais faltando", (p?.Missing.Count ?? 0).ToString(), p == null ? "calcule as etapas" : "tipos", null),
            (FontAwesomeIcon.Archive, Theme.Teal, "Espaço nos retainers", rets.Values.Where(r => r.FreeSlots >= 0).Sum(r => r.FreeSlots).ToString(), "espaços livres", null));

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
            CardTitle("Materiais do plano", p == null ? "Calcule as etapas para ver os materiais." : "Total de todas as etapas comparado com o que você tem.");
            if (p == null) return;
            bool split = Avail >= 600 * S;
            if (!ImGui.BeginTable("##mt", split ? 5 : 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            ImGui.TableSetupColumn("Material", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn("Precisa", ImGuiTableColumnFlags.WidthStretch, 1f);
            if (split)
            {
                ImGui.TableSetupColumn("Inventário", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Retainers", ImGuiTableColumnFlags.WidthStretch, 1f);
            }
            ImGui.TableSetupColumn("Falta", ImGuiTableColumnFlags.WidthStretch, 1f);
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
                if (!split && ImGui.IsItemHovered()) Widgets.Tooltip($"Inventário: {inv:N0}\nRetainers: {ret:N0}");
            }
            ImGui.EndTable();
        });
    }

    void DrawRetainers()
    {
        var rets = stock.Retainers;
        CardTitle("Retainers", rets.Count == 0 ? "Nenhum lido ainda: abra cada um no sino." : "Última leitura de cada um.");
        ulong? forget = null;
        foreach (var (rid, r) in rets.OrderBy(kv => kv.Value.Name))
        {
            var age = DateTime.UtcNow - r.Updated;
            var ageText = age.TotalMinutes < 2 ? "agora" : age.TotalHours < 1 ? $"há {(int)age.TotalMinutes} min" : age.TotalDays < 1 ? $"há {(int)age.TotalHours} h" : $"há {(int)age.TotalDays} d";
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(r.Name);
            ImGui.SameLine(); Widgets.Muted($"{r.Items.Count} itens · {(r.FreeSlots >= 0 ? $"{r.FreeSlots} livres · " : "")}{ageText}");
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.GetFrameHeight());
            if (Widgets.Button($"fr{rid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, "Esquecer este retainer (volta quando você abrir de novo)")) forget = rid;
        }
        if (forget is { } f) stock.Forget(f);
    }

    // ===================== Execução =====================
    void DrawRun()
    {
        PageHeader("Execução", "Acompanhe, pause e continue. Fique perto de um sino de retainer, com o Artisan carregado.");
        var p = runner.Plan;
        var running = runner.Running;
        int batches = p?.Batches.Count ?? 0;
        KpiRow(
            (FontAwesomeIcon.LayerGroup, Theme.Accent, "Etapas", batches == 0 ? "—" : $"{runner.DoneBatches.Count}/{batches}", running ? $"agora: {runner.BatchIndex + 1}" : "", batches == 0 ? null : (float)runner.DoneBatches.Count / batches),
            (FontAwesomeIcon.Hammer, Theme.Info, "Crafts", Fmt(runner.CraftsFinished), $"de {Fmt(runner.TotalCrafts)}", runner.TotalCrafts == 0 ? null : (float)runner.CraftsFinished / runner.TotalCrafts),
            (FontAwesomeIcon.Clock, Theme.Violet, "Tempo", Dur(runner.Elapsed), running && runner.CraftsFinished > 0 ? $"restam ~{Dur(runner.Remaining())}" : "", null),
            (FontAwesomeIcon.Warehouse, Theme.Teal, "Retainers", $"{runner.Withdrawals}", $"retiradas · {runner.DepositsMade} guardados", null));

        Card("##now", () =>
        {
            var (txt, col, _) = RunState();
            var head = running && !runner.Paused && !runner.PauseRequested ? PhaseText() : txt;
            Widgets.FontText(Plugin.Fonts.Title, head, running ? col : Theme.Text);
            if (runner.CurrentLabel != "") Widgets.Dim(runner.CurrentLabel);
            else Widgets.Muted(p == null ? "Calcule as etapas para começar." : runner.Phase == Phase.Finished ? "Tudo craftado e guardado." : "Pronto para começar.");
            if (running && runner.CraftsFinished > 0 && !runner.PullMode)
            {
                if (p != null && p.Batches.Count > 1)
                    Widgets.Muted($"Esta etapa termina {When(runner.BatchRemaining())}");
                Widgets.Muted($"Tudo termina {When(runner.Remaining())}");
            }
            if (!ArtisanIpc.Available) Wrap("O Artisan não está carregado: instale/ative para craftar.", Theme.Danger);
            if (!running && p?.Missing.Count > 0) Wrap($"Atenção: faltam {p.Missing.Count} material(is) no estoque lido (veja Etapas).", Theme.Warning);
            ImGui.Dummy(new Vector2(0, 4 * S));

            if (!running)
            {
                var canStart = p != null && p.Batches.Count > 0 && (runner.DryRun || ArtisanIpc.Available) && !PlanStale;
                if (Widgets.Button("start", FontAwesomeIcon.Play, runner.DryRun ? "Iniciar simulação" : "Iniciar", ButtonKind.Primary, 180 * S,
                        canStart ? null : PlanStale ? "A lista mudou: recalcule as etapas." : "Calcule as etapas e carregue o Artisan.", !canStart))
                {
                    runner.Start(startFrom);
                }
                if (batches > 1)
                {
                    SameLineIf(250 * S, 16 * S);
                    ImGui.AlignTextToFramePadding(); Widgets.Dim("Começar na etapa"); ImGui.SameLine();
                    var sf = startFrom + 1;
                    if (Widgets.Stepper("from", ref sf, 1, batches, 112 * S)) startFrom = sf - 1;
                }
            }
            else
            {
                DrawPauseButton("runPause", 160 * S);
                SameLineIf(120 * S, 8 * S);
                if (Widgets.Button("runStop", FontAwesomeIcon.Stop, "Parar", ButtonKind.Danger, 120 * S, "Para de vez. Para retomar depois, use \"Começar na etapa\".")) runner.Stop();
            }
            ImGui.Dummy(new Vector2(0, 2 * S));
            var dry = runner.DryRun;
            using (ImRaii.Disabled(running))
                if (Widgets.Toggle("dry", "Simulação (não mexe nos retainers nem crafta)", ref dry, "Percorre as etapas só escrevendo no chat o que faria.")) runner.DryRun = dry;
            QuickSynthToggle("runQs");
        }, running ? (runner.Paused ? Theme.Warning : Theme.Success) : null);

        if (!ImGui.BeginChild("##log", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }
        Card("##logc", () =>
        {
            CardTitle("Registro", runner.Log.Count == 0 ? "Nada ainda." : null);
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
        Phase.Bell when runner.PullMode => "Puxando prontos dos retainers",
        Phase.Bell => runner.FinalSession ? "Guardando tudo nos retainers" : $"Etapa {runner.BatchIndex + 1}: retainers",
        Phase.LeaveCraft => "Saindo do craft",
        Phase.Craft => $"Etapa {runner.BatchIndex + 1}: craftando com o Artisan",
        _ => "Executando",
    };

    // ===================== Configurações =====================
    void DrawSettings()
    {
        PageHeader("Configurações", "Tudo é salvo automaticamente. Mudanças nos limites valem no próximo cálculo.");
        if (!ImGui.BeginChild("##set", ImGui.GetContentRegionAvail(), false)) { ImGui.EndChild(); return; }

        Card("##look", DrawAppearance, Theme.Accent);

        Card("##limits", () =>
        {
            CardTitle("Limites do inventário", "As etapas são divididas para nunca passar disso.");
            var cap = cfg.CrystalCap;
            if (IntField("Limite por cristal", ref cap, 100, 1000, 200 * S, "O jogo deixa carregar até 9.999 de cada cristal.")) cfg.CrystalCap = Math.Clamp(cap, 100, 9999);
            var m = cfg.CrystalMargin;
            if (IntField("Folga abaixo do limite", ref m, 100, 1000, 200 * S, "Deixa espaço para cristais que você já carrega por outros motivos.")) cfg.CrystalMargin = Math.Clamp(m, 0, 9000);
            var rs = cfg.ReserveSlots;
            if (IntField("Espaços do inventário reservados", ref rs, 1, 5, 200 * S, "Espaços que o plugin nunca usa (para loot, cartas, etc.).")) cfg.ReserveSlots = Math.Clamp(rs, 0, 130);
            var live = cfg.UseLiveFreeSlots;
            if (Widgets.Toggle("live", "Usar os espaços livres de agora", ref live, "Ligado: conta os espaços vazios do inventário no momento do cálculo. Desligado: considera os 140.")) cfg.UseLiveFreeSlots = live;
            Widgets.Muted($"Agora: {CrystalBudget():N0} por cristal e {SlotBudget()} espaços por etapa.");
        });

        Card("##behav", () =>
        {
            CardTitle("Comportamento");
            StockToggles("set");
            var dl = cfg.DepositLeftovers;
            if (Widgets.Toggle("left", "Guardar sobras entre etapas", ref dl, "Materiais e intermediários que a próxima etapa não usa voltam para os retainers (mantém o inventário limpo).")) cfg.DepositLeftovers = dl;
            var dc = cfg.DepositCrystalsAtEnd;
            if (Widgets.Toggle("crys", "Guardar os cristais no fim", ref dc, "Ao terminar tudo, devolve aos retainers os cristais que sobraram.")) cfg.DepositCrystalsAtEnd = dc;
            var lb = cfg.UseLifestreamBell;
            if (Widgets.Toggle("lb", "Ir ao sino com Lifestream (/li binn) se não houver sino perto", ref lb, "Precisa do Lifestream. Desligado: o plugin pausa pedindo para você ficar perto de um sino.")) cfg.UseLifestreamBell = lb;
            QuickSynthToggle("setQs");
            var rt = cfg.MaxCraftRetries;
            if (Labeled("Novas tentativas se faltar craft", 200 * S, id => ImGui.SliderInt(id, ref rt, 0, 3))) cfg.MaxCraftRetries = rt;
        });

        Card("##delays", () =>
        {
            CardTitle("Atrasos entre retainers", "Ao trocar de retainer (e entre etapas) o plugin espera um tempo sorteado entre o mínimo e o máximo. Dentro de cada retainer as retiradas são rápidas, como no Artisan.");
            var use = cfg.UseDelays;
            if (Widgets.Toggle("useDelays", "Usar atrasos aleatórios", ref use)) cfg.UseDelays = use;
            using (ImRaii.Disabled(!cfg.UseDelays))
            {
                int min = cfg.DelayMin, max = cfg.DelayMax;
                ImGui.SetNextItemWidth(120 * S);
                if (ImGui.InputInt("##dmin", ref min, 100, 500)) { cfg.DelayMin = Math.Max(0, min); if (cfg.DelayMax < cfg.DelayMin) cfg.DelayMax = cfg.DelayMin; }
                ImGui.SameLine(); Widgets.Muted("até"); ImGui.SameLine();
                ImGui.SetNextItemWidth(120 * S);
                if (ImGui.InputInt("##dmax", ref max, 100, 500)) cfg.DelayMax = Math.Max(cfg.DelayMin, max);
                ImGui.SameLine(); Widgets.Muted("ms");
            }
        });

        Card("##about", () =>
        {
            CardTitle("Comandos e dependências");
            foreach (var (cmd, what) in new[] { ("/aassist", "abre ou fecha esta janela"), ("/aassist pause", "pausa ou continua"),
                                                ("/aassist stop", "para a execução"), ("/aassist dry", "liga/desliga a simulação") })
            {
                ImGui.TextUnformatted(cmd);
                if (Avail >= 150 * S + ImGui.CalcTextSize(what).X) { ImGui.SameLine(150 * S); Widgets.Muted(what); }
                else { ImGui.Indent(12 * S); Widgets.Muted(what); ImGui.Unindent(12 * S); }
            }
            ImGui.Dummy(new Vector2(0, 4 * S));
            foreach (var (name, internalName, need) in new[] { ("Artisan", "Artisan", "obrigatório: faz os crafts"), ("Lifestream", "Lifestream", "opcional: ir ao sino") })
            {
                var ok = Game.PluginLoaded(internalName);
                Widgets.Pill(ok ? "carregado" : "ausente", ok ? Theme.Success : (need.StartsWith("obrig") ? Theme.Danger : Theme.TextMute), ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times);
                ImGui.SameLine(0, 8 * S); ImGui.TextUnformatted(name); ImGui.SameLine(); Widgets.Muted(need);
            }
            ImGui.Dummy(new Vector2(0, 2 * S));
            Wrap("No Artisan, deixe configurados o solver, comida/poção e reparo: o Artisan Assister só diz o que craftar e quanto.", Theme.TextMute);
        });
        ImGui.EndChild();
    }

    // ===================== Aparência (igual ao Teamcraft Buyer) =====================
    float? pendingScale;

    static readonly (string Label, float Value)[] SizePresets = { ("Pequeno", 0.85f), ("Normal", 1f), ("Grande", 1.15f), ("Enorme", 1.3f) };
    static readonly (string Mode, FontAwesomeIcon Icon, string Label)[] SidebarModes =
    {
        ("auto", FontAwesomeIcon.Magic, "Automática"), ("full", FontAwesomeIcon.Columns, "Completa"), ("compact", FontAwesomeIcon.Bars, "Só ícones"),
    };

    void DrawAppearance()
    {
        CardTitle("Aparência", "Muda na hora e fica salvo.");
        Widgets.Dim("Cor de destaque");
        Swatches("acc", Theme.AccentPresets, cfg.AccentColor, c => cfg.AccentColor = c);
        CustomColor("accCustom", cfg.AccentColor, c => cfg.AccentColor = c);
        ImGui.Dummy(new Vector2(0, 2 * S));

        Widgets.Dim("Fundo");
        Swatches("bg", Theme.BackgroundPresets, cfg.BackgroundColor, c => cfg.BackgroundColor = c);
        CustomColor("bgCustom", cfg.BackgroundColor, c => cfg.BackgroundColor = c);
        ImGui.Dummy(new Vector2(0, 2 * S));

        var op = cfg.WindowOpacity * 100f;
        if (Labeled("Opacidade da janela (%)", 240 * S, id => ImGui.SliderFloat(id, ref op, 50, 100, "%.0f"),
                "Deixa o fundo da janela transparente para ver o jogo atrás.")) cfg.WindowOpacity = op / 100f;

        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim("Tamanho do texto e da interface");
        for (int i = 0; i < SizePresets.Length; i++)
        {
            var (label, value) = SizePresets[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(null, label), 6 * S);
            var on = Math.Abs(cfg.UiScale - value) < 0.01f;
            if (Widgets.Button("sz" + label, null, label, on ? ButtonKind.Primary : ButtonKind.Secondary)) { cfg.UiScale = value; pendingScale = null; }
        }
        var pct = (pendingScale ?? cfg.UiScale) * 100f;
        Labeled("Ajuste fino (%)", 240 * S, id =>
        {
            var changed = ImGui.SliderFloat(id, ref pct, 70, 160, "%.0f%%");
            if (ImGui.IsItemActive()) pendingScale = pct / 100f;
            if (ImGui.IsItemDeactivated() && pendingScale.HasValue)
            {
                cfg.UiScale = MathF.Round(pendingScale.Value * 20f) / 20f;
                pendingScale = null;
            }
            return changed;
        }, "Arraste e solte: o tamanho muda quando você solta.");

        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim("Barra lateral");
        for (int i = 0; i < SidebarModes.Length; i++)
        {
            var (mode, icon, label) = SidebarModes[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(icon, label), 6 * S);
            var on = cfg.SidebarMode == mode;
            if (Widgets.Button("sb" + mode, icon, label, on ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                    mode == "auto" ? "Vira só ícones quando a janela fica estreita." : null)) cfg.SidebarMode = mode;
        }

        ImGui.Dummy(new Vector2(0, 4 * S));
        if (Widgets.Button("lookReset", FontAwesomeIcon.Undo, "Restaurar padrão", ButtonKind.Ghost))
        {
            var d = new Configuration();
            cfg.AccentColor = d.AccentColor; cfg.BackgroundColor = d.BackgroundColor;
            cfg.WindowOpacity = d.WindowOpacity; cfg.UiScale = d.UiScale; cfg.SidebarMode = d.SidebarMode;
            pendingScale = null;
        }
    }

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
            if (hovered) Widgets.Tooltip(presets[i].Name);
            var c = pos + new Vector2(d / 2);
            dl.AddCircleFilled(c, d / 2 - 3 * S, Theme.Hex(presets[i].Rgb).U32());
            dl.AddCircle(c, d / 2 - 3 * S, Vector4.One.Alpha(0.15f).U32(), 0, 1);
            if (presets[i].Rgb == current) dl.AddCircle(c, d / 2, Theme.Text.U32(), 0, 2 * S);
            else if (hovered) dl.AddCircle(c, d / 2, Theme.TextMute.U32(), 0, 1.5f * S);
        }
    }

    static void CustomColor(string id, uint current, Action<uint> set)
    {
        SameLineIf(24 * S + 70 * S, 12 * S);
        var v = Theme.Hex(current);
        var rgb = new Vector3(v.X, v.Y, v.Z);
        if (ImGui.ColorEdit3("##" + id, ref rgb, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha))
            set(Theme.ToRgb(new Vector4(rgb, 1)));
        Tip("Escolher outra cor");
        ImGui.SameLine(0, 6 * S); ImGui.AlignTextToFramePadding(); Widgets.Muted("outra");
    }
}
