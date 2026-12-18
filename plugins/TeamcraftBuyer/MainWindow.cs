using System.Numerics;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
namespace TeamcraftBuyer;

public class MainWindow : Window
{
    // ---------- paleta (tema escuro quente) ----------
    static readonly Vector4 Bg       = new(0.075f, 0.055f, 0.057f, 0.98f);
    static readonly Vector4 Panel    = new(0.115f, 0.085f, 0.088f, 1f);
    static readonly Vector4 PanelHi  = new(0.150f, 0.110f, 0.112f, 1f);
    static readonly Vector4 Accent   = new(0.98f, 0.64f, 0.60f, 1f);
    static readonly Vector4 AccentBg = new(0.62f, 0.30f, 0.30f, 1f);
    static readonly Vector4 Amber    = new(1.00f, 0.80f, 0.20f, 1f);
    static readonly Vector4 AmberBg  = new(0.26f, 0.18f, 0.04f, 1f);
    static readonly Vector4 InfoBg   = new(0.22f, 0.11f, 0.11f, 1f);
    static readonly Vector4 RedBg    = new(0.30f, 0.08f, 0.08f, 1f);
    static readonly Vector4 Red      = new(0.95f, 0.38f, 0.38f, 1f);
    static readonly Vector4 Green    = new(0.38f, 0.80f, 0.50f, 1f);
    static readonly Vector4 GreenBg  = new(0.18f, 0.45f, 0.28f, 1f);
    static readonly Vector4 White    = new(0.94f, 0.92f, 0.92f, 1f);
    static readonly Vector4 Grey     = new(0.64f, 0.60f, 0.61f, 1f);

    const ImGuiWindowFlags NoScroll = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    readonly IDataManager data; readonly AutoBuyer buyer;
    readonly Configuration cfg; readonly Action saveCfg;
    readonly List<IDisposable> themePushes = new();

    // estado da UI
    string page = "Principal";
    string input = "", homeDc = "Dynamis", homeWorld = "", status = "";
    bool loading, crossDc, ackReal, metaLoading;
    DateTime metaRetryAt;
    int dcPenalty = 200_000, worldPenalty = 20_000, maxOverspend = 5_000;
    PlanResult? plan; List<Need> needs = new();
    List<RouteStop> Stops => plan?.Stops ?? new List<RouteStop>();
    string scrolledTo = "";

    // salvamento automatico
    string lastSig = ""; DateTime lastChange; bool dirty;

    static readonly (string Name, string Hint)[] Nav =
    {
        ("Principal", "Servidor e lista"),
        ("Rota", "Paradas e preços"),
        ("Execução", "Iniciar a compra"),
        ("Configurações", "Limites e atrasos"),
        ("Sobre", "Ajuda e avisos"),
    };

    public MainWindow(IDataManager d, AutoBuyer b, Configuration c, Action save)
        : base("Teamcraft Buyer###TCB", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        data = d; buyer = b; cfg = c; saveCfg = save;
        Size = new Vector2(980, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(780, 560),
            MaximumSize = new Vector2(1600, 1400)
        };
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
        buyer.UseDelays = cfg.UseDelays;
        buyer.WorldDelay.MinMs = cfg.WorldMin; buyer.WorldDelay.MaxMs = cfg.WorldMax;
        buyer.SearchDelay.MinMs = cfg.SearchMin; buyer.SearchDelay.MaxMs = cfg.SearchMax;
        buyer.BuyDelay.MinMs = cfg.BuyMin; buyer.BuyDelay.MaxMs = cfg.BuyMax;
        // o modo de compra NAO e salvo: sempre abre em simulacao, por seguranca
    }

    void StoreConfig()
    {
        cfg.HomeDc = homeDc; cfg.HomeWorld = homeWorld; cfg.CrossDc = crossDc;
        cfg.DcPenalty = dcPenalty; cfg.WorldPenalty = worldPenalty; cfg.MaxOverspend = maxOverspend;
        cfg.Input = input;
        cfg.Tolerance = buyer.Tolerance; cfg.MaxGilPerItem = buyer.MaxGilPerItem;
        cfg.UseDelays = buyer.UseDelays;
        cfg.WorldMin = buyer.WorldDelay.MinMs; cfg.WorldMax = buyer.WorldDelay.MaxMs;
        cfg.SearchMin = buyer.SearchDelay.MinMs; cfg.SearchMax = buyer.SearchDelay.MaxMs;
        cfg.BuyMin = buyer.BuyDelay.MinMs; cfg.BuyMax = buyer.BuyDelay.MaxMs;
    }

    string Signature() =>
        $"{homeDc}|{homeWorld}|{crossDc}|{dcPenalty}|{worldPenalty}|{maxOverspend}|{buyer.Tolerance}|{buyer.MaxGilPerItem}|{buyer.UseDelays}|" +
        $"{buyer.WorldDelay.MinMs}|{buyer.WorldDelay.MaxMs}|{buyer.SearchDelay.MinMs}|{buyer.SearchDelay.MaxMs}|{buyer.BuyDelay.MinMs}|{buyer.BuyDelay.MaxMs}|{input}";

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

    // ---------- tema ----------
    public override void PreDraw()
    {
        themePushes.Clear();
        void C(ImGuiCol c, Vector4 v) => themePushes.Add(ImRaii.PushColor(c, v));
        void S(ImGuiStyleVar s, float v) => themePushes.Add(ImRaii.PushStyle(s, v));
        C(ImGuiCol.WindowBg, Bg);
        C(ImGuiCol.ChildBg, Panel);
        C(ImGuiCol.TitleBg, Bg); C(ImGuiCol.TitleBgActive, Bg);
        C(ImGuiCol.FrameBg, PanelHi);
        C(ImGuiCol.FrameBgHovered, new Vector4(0.19f, 0.13f, 0.13f, 1));
        C(ImGuiCol.FrameBgActive, new Vector4(0.23f, 0.15f, 0.15f, 1));
        C(ImGuiCol.Header, PanelHi);
        C(ImGuiCol.HeaderHovered, new Vector4(0.21f, 0.14f, 0.14f, 1));
        C(ImGuiCol.HeaderActive, new Vector4(0.26f, 0.16f, 0.16f, 1));
        C(ImGuiCol.Separator, new Vector4(0.25f, 0.18f, 0.18f, 1));
        C(ImGuiCol.CheckMark, Accent);
        C(ImGuiCol.SliderGrab, Accent);
        C(ImGuiCol.PlotHistogram, AccentBg);
        C(ImGuiCol.TableHeaderBg, PanelHi);
        C(ImGuiCol.TableRowBgAlt, new Vector4(1, 1, 1, 0.025f));
        S(ImGuiStyleVar.WindowRounding, 10f);
        S(ImGuiStyleVar.ChildRounding, 8f);
        S(ImGuiStyleVar.FrameRounding, 6f);
        S(ImGuiStyleVar.PopupRounding, 6f);
        S(ImGuiStyleVar.GrabRounding, 6f);
    }

    public override void PostDraw()
    {
        for (int k = themePushes.Count - 1; k >= 0; k--) themePushes[k].Dispose();
        themePushes.Clear();
    }

    // ---------- componentes ----------
    static string Dur(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";

    static bool Pill(string label, Vector4 bg, Vector4 fg, Vector2 size, bool outline = false)
    {
        using var a = ImRaii.PushColor(ImGuiCol.Button, outline ? new Vector4(0, 0, 0, 0) : bg);
        using var h = ImRaii.PushColor(ImGuiCol.ButtonHovered, bg * new Vector4(1.15f, 1.15f, 1.15f, 1));
        using var p = ImRaii.PushColor(ImGuiCol.ButtonActive, bg * new Vector4(0.85f, 0.85f, 0.85f, 1));
        using var t = ImRaii.PushColor(ImGuiCol.Text, fg);
        using var b = ImRaii.PushColor(ImGuiCol.Border, bg);
        using var r = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, size.Y / 2f);
        using var bs = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, outline ? 1.2f : 0f);
        return ImGui.Button(label, size);
    }

    static void Tip(string text)
    {
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    static void TextRight(string s, Vector4? color = null)
    {
        var w = ImGui.CalcTextSize(s).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - w - 4));
        if (color.HasValue) ImGui.TextColored(color.Value, s); else ImGui.TextUnformatted(s);
    }

    static void Chip(string text, Vector4 fg, Vector4 bg)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text) + new Vector2(22, 8);
        dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(bg), size.Y / 2f, ImDrawFlags.None);
        dl.AddText(pos + new Vector2(11, 4), ImGui.GetColorU32(fg), text);
        ImGui.Dummy(size);
    }

    static bool Banner(string id, Vector4 bg, Vector4 bar, Vector4 fg, string text, string? action = null)
    {
        bool clicked = false;
        using var c1 = ImRaii.PushColor(ImGuiCol.ChildBg, bg);
        using var c2 = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 7f);
        using var ch = ImRaii.Child(id, new Vector2(-1, 40), false, NoScroll);
        if (ch)
        {
            var p = ImGui.GetWindowPos();
            ImGui.GetWindowDrawList().AddRectFilled(p, p + new Vector2(3, 40), ImGui.GetColorU32(bar), 0f, ImDrawFlags.None);
            ImGui.SetCursorPos(new Vector2(16, 11));
            ImGui.TextColored(fg, text);
            if (action != null)
            {
                var w = ImGui.CalcTextSize(action).X + 24;
                ImGui.SetCursorPos(new Vector2(ImGui.GetWindowWidth() - w - 10, 8));
                using var b1 = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0, 0, 0, 0.28f));
                using var r = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 12f);
                if (ImGui.Button(action + "##" + id, new Vector2(w, 24))) clicked = true;
            }
        }
        ImGui.Spacing();
        return clicked;
    }

    // Cartao: se o conteudo passar da altura, aparece rolagem (nada fica cortado).
    static void Card(string title, string id, float height, Action body)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Panel);
        using var bd = ImRaii.PushColor(ImGuiCol.Border, new Vector4(0.22f, 0.16f, 0.16f, 1));
        using var rd = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 8f);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
        using var c = ImRaii.Child(id, new Vector2(-1, height), true);
        if (c)
        {
            if (title != "") { ImGui.TextColored(Accent, title); ImGui.Spacing(); }
            body();
        }
        ImGui.Spacing();
    }

    static void PageHeader(string title, string sub)
    {
        ImGui.TextColored(White, title);
        ImGui.TextColored(Grey, sub);
        ImGui.Separator();
        ImGui.Spacing();
    }

    static string StepText(Step s) => s switch
    {
        Step.Travel => "Viajando para o mundo",
        Step.WaitWorld => "Aguardando a chegada ao mundo",
        Step.Search => "Indo até o Market Board",
        Step.Buying => "Pesquisando e comprando",
        Step.Confirm => "Confirmando a compra",
        Step.Next => "Passando para o próximo item",
        Step.Replan => "Reprogramando o que faltou",
        _ => "Parado"
    };

    // ---------- menus de contexto (combos) ----------
    bool DcCombo(float width)
    {
        bool changed = false;
        ImGui.SetNextItemWidth(width);
        using var c = ImRaii.Combo("Data Center##dc", string.IsNullOrEmpty(homeDc) ? "Selecione..." : homeDc);
        if (c)
        {
            foreach (var region in Universalis.DcRegion.GroupBy(kv => kv.Value).OrderBy(g => g.Key))
            {
                ImGui.TextColored(Grey, region.Key);
                foreach (var dc in region.Select(kv => kv.Key).OrderBy(x => x))
                    if (ImGui.Selectable("   " + dc + "##dc_" + dc, dc == homeDc))
                    {
                        if (dc != homeDc) homeWorld = "";
                        homeDc = dc; changed = true;
                    }
            }
        }
        return changed;
    }

    void WorldCombo(float width)
    {
        ImGui.SetNextItemWidth(width);
        using var c = ImRaii.Combo("Mundo##world", string.IsNullOrEmpty(homeWorld) ? "Selecione..." : homeWorld);
        if (c)
            foreach (var wd in Universalis.WorldDc.Where(kv => kv.Value == homeDc).Select(kv => kv.Key).OrderBy(x => x))
                if (ImGui.Selectable(wd + "##w_" + wd, wd == homeWorld)) homeWorld = wd;
    }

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

    // ---------- layout principal ----------
    public override void Draw()
    {
        EnsureMeta();
        var avail = ImGui.GetContentRegionAvail();

        using (var side = ImRaii.Child("##side", new Vector2(210, avail.Y), false, NoScroll))
            if (side) DrawSidebar();

        ImGui.SameLine();

        using (var main = ImRaii.Child("##main", new Vector2(-1, avail.Y), false))
            if (main)
            {
                switch (page)
                {
                    case "Rota": DrawRoute(); break;
                    case "Execução": DrawRun(); break;
                    case "Configurações": DrawSettings(); break;
                    case "Sobre": DrawAbout(); break;
                    default: DrawMain(); break;
                }
            }

        AutoSave();
    }

    void DrawSidebar()
    {
        var running = buyer.State != Step.Idle;

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Panel))
        using (var rd = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 10f))
        using (var hd = ImRaii.Child("##brand", new Vector2(-1, 124), false, NoScroll))
            if (hd)
            {
                ImGui.SetCursorPos(new Vector2(16, 14));
                ImGui.TextColored(Accent, "Teamcraft Buyer");
                ImGui.SetCursorPosX(16);
                ImGui.TextColored(Grey, "rota mais barata");
                ImGui.SetCursorPos(new Vector2(16, 58));
                ImGui.TextColored(running ? Green : Grey, running ? "EXECUTANDO" : "PARADO");
                ImGui.SetCursorPosX(16);
                ImGui.TextColored(buyer.DryRun ? Amber : Red, buyer.DryRun ? "SIMULAÇÃO" : "COMPRA REAL");
                if (running)
                {
                    ImGui.SetCursorPosX(16);
                    ImGui.TextColored(Accent, "restam ~" + Dur(buyer.Remaining()));
                }
            }
        ImGui.Spacing(); ImGui.Spacing();

        const float itemH = 50f;
        foreach (var (name, hint) in Nav)
        {
            if (name == "Sobre") { ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing(); }
            bool sel = page == name;

            var start = ImGui.GetCursorPos();
            var screen = ImGui.GetCursorScreenPos();

            using (var hc = ImRaii.PushColor(ImGuiCol.Header, new Vector4(0.62f, 0.30f, 0.30f, 0.45f)))
            using (var hh = ImRaii.PushColor(ImGuiCol.HeaderHovered, new Vector4(0.62f, 0.30f, 0.30f, 0.25f)))
            using (var ha = ImRaii.PushColor(ImGuiCol.HeaderActive, new Vector4(0.62f, 0.30f, 0.30f, 0.55f)))
                if (ImGui.Selectable("##nav_" + name, sel, ImGuiSelectableFlags.None, new Vector2(0, itemH))) page = name;

            var after = ImGui.GetCursorPos();
            if (sel)
                ImGui.GetWindowDrawList().AddRectFilled(screen, screen + new Vector2(3, itemH),
                    ImGui.GetColorU32(Accent), 0f, ImDrawFlags.None);

            ImGui.SetCursorPos(start + new Vector2(18, 8));
            ImGui.TextColored(sel ? Accent : White, name);
            ImGui.SetCursorPos(start + new Vector2(18, 27));
            ImGui.TextColored(Grey, hint);
            ImGui.SetCursorPos(after);
        }
    }

    // ---------- pagina: Principal ----------
    void DrawMain()
    {
        PageHeader("Principal", "Escolha seu servidor, defina os limites e cole a lista do Teamcraft.");

        if (Banner("##b_tos", AmberBg, Amber, new Vector4(1f, 0.92f, 0.75f, 1),
                   "Compra automática viola o Acordo de Usuário da Square Enix. Use por sua conta e risco.", "Detalhes"))
            page = "Sobre";

        if (buyer.DryRun)
        {
            if (Banner("##b_mode", InfoBg, Accent, White, "Modo simulação ativo: nada será comprado de verdade.", "Alterar"))
                page = "Execução";
        }
        else if (Banner("##b_mode", RedBg, Red, White, "COMPRA REAL ativada: o plugin vai gastar gil.", "Alterar"))
            page = "Execução";

        var worldsReady = Universalis.WorldDc.Count > 0;
        Card("Servidor e limites", "##srv", crossDc ? 262 : 228, () =>
        {
            if (!worldsReady) { ImGui.TextColored(Grey, metaLoading ? "Carregando servidores..." : "Servidores indisponíveis. Tentando novamente..."); return; }
            DcCombo(190);
            Tip("Seu Data Center de origem.");
            ImGui.SameLine(0, 24);
            using (ImRaii.Disabled(string.IsNullOrEmpty(homeDc)))
                WorldCombo(190);
            Tip("Seu mundo atual/de origem. A viagem para ele é gratuita no cálculo.");

            ImGui.SetNextItemWidth(190);
            if (ImGui.InputInt("Gasto extra máximo por item (gil)", ref maxOverspend, 1_000, 10_000))
                maxOverspend = Math.Max(0, maxOverspend);
            Tip("Quanto a mais você aceita pagar por comprar pilhas maiores que o necessário. Defina ANTES de calcular a rota.");

            ImGui.SetNextItemWidth(190);
            if (ImGui.InputInt("Economia mínima por servidor extra (gil)", ref worldPenalty, 5_000, 50_000))
                worldPenalty = Math.Max(0, worldPenalty);
            Tip("Só visita um servidor extra se ele economizar pelo menos isso. Quanto maior, menos viagens.");

            ImGui.Checkbox("Incluir outros Data Centers da região (cross-DC)", ref crossDc);
            Tip("Permite comprar em outros DCs quando compensar.");
            if (crossDc)
            {
                ImGui.SetNextItemWidth(190);
                if (ImGui.InputInt("Economia mínima por Data Center extra (gil)", ref dcPenalty, 50_000, 500_000))
                    dcPenalty = Math.Max(0, dcPenalty);
            }
        });

        var lines = input.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
        Card($"Lista do Teamcraft  ({lines} linhas)", "##lst", Math.Max(100, ImGui.GetContentRegionAvail().Y - 64), () =>
        {
            ImGui.InputTextMultiline("##input", ref input, 8000, new Vector2(-1, -1));
        });

        var ready = !loading && !string.IsNullOrWhiteSpace(input) && !string.IsNullOrEmpty(homeDc)
                    && !string.IsNullOrEmpty(homeWorld) && worldsReady;
        using (ImRaii.Disabled(!ready))
            if (Pill(loading ? "Calculando..." : "Calcular rota mais barata", AccentBg, White, new Vector2(230, 32)))
                Calculate();
        ImGui.SameLine();
        if (Pill("Limpar", AccentBg, Accent, new Vector2(90, 32), outline: true)) { input = ""; status = ""; }
        if (status != "") { ImGui.SameLine(); ImGui.TextColored(Grey, status); }
    }

    // ---------- pagina: Rota ----------
    // desenha as ofertas ("99x175 + 20x180"): verde = ja comprada, amarelo = sendo comprada agora, cinza = pendente
    void DrawOffers(RouteStop stop, uint item, List<Buy> buys, bool rowBuying)
    {
        int n = buys.Count;
        var state = new int[n];   // 0 pendente, 1 comprada, 2 comprando agora
        var done = buyer.BoughtOffers.TryGetValue((stop.World, item), out var d)
            ? new List<(int Qty, long Price)>(d) : new List<(int Qty, long Price)>();
        for (int k = 0; k < n; k++)
        {
            int di = done.FindIndex(x => x.Qty == buys[k].Offer.Qty && x.Price == buys[k].Offer.Price);
            if (di >= 0) { done.RemoveAt(di); state[k] = 1; }
        }
        for (int k = 0; k < n && done.Count > 0; k++)          // compras com preco/qtd diferentes do plano: marca as primeiras pendentes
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
            var col = state[k] == 1 ? Green : state[k] == 2 ? Amber : (rowBuying ? White : Grey);
            if (k > 0) { if (used + w <= cellW) ImGui.SameLine(0, 0); else used = 0; }
            ImGui.TextColored(col, text);
            used += w;
        }
    }

    void DrawRoute()
    {
        PageHeader("Rota", "Servidores a visitar e o que comprar em cada um.");

        if (plan == null)
        {
            Card("", "##empty", 90, () =>
            {
                ImGui.TextColored(Grey, "Nenhuma rota calculada ainda.");
                ImGui.TextColored(Grey, "Cole sua lista na página Principal e clique em Calcular rota mais barata.");
            });
            if (Pill("Ir para Principal", AccentBg, White, new Vector2(170, 30))) page = "Principal";
            return;
        }

        var running = buyer.State != Step.Idle;
        var stops = running ? buyer.CurrentRoute.ToList() : Stops;      // durante a execucao mostra a rota real (inclui reprogramacao)
        var curWorld = running ? buyer.CurrentWorldName : "";
        if (!running) scrolledTo = "";

        var items = stops.SelectMany(s => s.Buys).Select(b => b.Item.Id).Distinct().Count();
        var dcs = stops.Select(s => s.Dc).Distinct().Count();
        Chip($"{items} itens", White, PanelHi); ImGui.SameLine();
        Chip($"{stops.Count} servidores", White, PanelHi); ImGui.SameLine();
        Chip($"{dcs} Data Center(s)", dcs > 1 ? Amber : White, dcs > 1 ? AmberBg : PanelHi); ImGui.SameLine();
        Chip($"{plan.Cost:N0} gil estimados", Green, new Vector4(0.10f, 0.22f, 0.14f, 1));
        if (running)
        {
            ImGui.SameLine();
            Chip($"restam ~{Dur(buyer.Remaining())}", Accent, AccentBg * new Vector4(0.6f, 0.6f, 0.6f, 1));
        }
        ImGui.Spacing();

        if (plan.Skipped.Count > 0)
        {
            if (stops.Count == 0)
            {
                if (Banner("##b_none", AmberBg, Amber, new Vector4(1f, 0.92f, 0.75f, 1),
                           "Nada coube nos limites. Aumente o gasto extra máximo e recalcule.", "Ir para Principal"))
                    page = "Principal";
            }
            float lineH = ImGui.GetTextLineHeightWithSpacing();
            float h = Math.Min(190f, 56f + plan.Skipped.Count * lineH * 1.6f);
            Card("Fora do plano", "##skip", h, () =>
            {
                using var col = ImRaii.PushColor(ImGuiCol.Text, Amber);
                foreach (var (item, reason) in plan.Skipped)
                    ImGui.TextWrapped($"{item.Qty}x {item.Name}: {reason}");
            });
        }

        using var list = ImRaii.Child("##stops", new Vector2(-1, Math.Max(80, ImGui.GetContentRegionAvail().Y - 4)), false);
        if (!list) return;

        int order = 0;
        foreach (var stop in stops)
        {
            order++;
            bool isCur = running && stop.World == curWorld;
            var groups = stop.Buys.GroupBy(b => b.Item.Id).ToList();
            bool allDone = groups.Count > 0 && groups.All(g =>
                buyer.StopStatus.GetValueOrDefault((stop.World, g.Key)) is ItemStatus.Done or ItemStatus.Skipped);
            var tag = stop.Dc == homeDc ? "" : "   [OUTRO DC]";
            var mark = isCur ? "   >> AGORA <<" : allDone ? "   [OK]" : "";
            long stopCost = stop.Buys.Sum(b => b.Offer.Price * b.Offer.Qty);
            var label = $"{order}.  {stop.World}   ({stop.Dc}){tag}   -   {groups.Count} itens   -   {stopCost:N0} gil{mark}###{stop.World}";

            // passo atual em destaque (fundo rosado + texto claro); passo concluido em verde
            var hdr = isCur ? new Vector4(0.62f, 0.30f, 0.30f, 0.90f) : PanelHi;
            bool open;
            using (ImRaii.PushColor(ImGuiCol.Header, hdr))
            using (ImRaii.PushColor(ImGuiCol.HeaderHovered, hdr * new Vector4(1.1f, 1.1f, 1.1f, 1)))
            using (ImRaii.PushColor(ImGuiCol.HeaderActive, hdr))
            using (ImRaii.PushColor(ImGuiCol.Text, isCur ? White : allDone ? Green : White))
                open = ImGui.CollapsingHeader(label, ImGuiTreeNodeFlags.DefaultOpen);

            if (isCur && scrolledTo != stop.World) { ImGui.SetScrollHereY(0.1f); scrolledTo = stop.World; }
            if (!open) continue;

            using var tbl = ImRaii.Table($"##t{stop.World}", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
            if (!tbl) continue;
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableSetupColumn("Ofertas", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 100);
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 96);
            ImGui.TableHeadersRow();

            foreach (var grp in groups)
            {
                var buys = grp.OrderBy(b => b.Offer.Price).ToList();
                int units = buys.Sum(b => b.Offer.Qty);
                long cost = buys.Sum(b => b.Offer.Price * b.Offer.Qty);
                var st = buyer.StopStatus.GetValueOrDefault((stop.World, grp.Key));
                bool buying = st == ItemStatus.Buying;

                ImGui.TableNextRow();
                if (buying) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(new Vector4(0.45f, 0.32f, 0.02f, 0.45f)));

                // "444x Silver Ore": amarelo enquanto esta sendo comprado
                var nameCol = buying ? Amber : st == ItemStatus.Done ? Green : st == ItemStatus.Skipped ? Red : White;
                ImGui.TableNextColumn(); ImGui.TextColored(nameCol, $"{units}x {buys[0].Item.Name}");
                ImGui.TableNextColumn(); DrawOffers(stop, grp.Key, buys, buying);
                ImGui.TableNextColumn(); TextRight($"{cost:N0}");
                ImGui.TableNextColumn();
                var (txt, col) = st switch
                {
                    ItemStatus.Done => ("Comprado", Green),
                    ItemStatus.Buying => ("Comprando", Amber),
                    ItemStatus.Skipped => ("Pulado", Red),
                    _ => ("Pendente", Grey)
                };
                ImGui.TextColored(col, txt);
            }
            ImGui.Spacing();
        }
    }

    // ---------- pagina: Execucao ----------
    void DrawRun()
    {
        PageHeader("Execução", "Acompanhe e controle a compra.");

        var running = buyer.State != Step.Idle;
        int total = buyer.StopStatus.Count;
        int done = buyer.StopStatus.Count(kv => kv.Value is ItemStatus.Done or ItemStatus.Skipped);

        Card("Andamento", "##prog", 232, () =>
        {
            ImGui.TextColored(running ? Green : Grey, StepText(buyer.State));
            if (buyer.CurrentLabel != "") ImGui.TextUnformatted($"Agora:  {buyer.CurrentLabel}");
            else ImGui.TextColored(Grey, running ? "Preparando..." : "Nenhuma compra em andamento.");
            if (buyer.Summary != "") ImGui.TextColored(Accent, buyer.Summary);
            ImGui.Spacing();
            ImGui.ProgressBar(total == 0 ? 0f : (float)done / total, new Vector2(-1, 20), $"{done} / {total} itens");
            ImGui.TextColored(Grey, $"Itens completos: {buyer.Progress.Values.Count(p => p.Bought >= p.Need)} / {buyer.Progress.Count}");
            ImGui.TextColored(Grey, $"Compras (cliques): {buyer.ClicksDone} / {buyer.ClicksTotal}");
            if (running)
            {
                ImGui.Spacing();
                var rem = buyer.Remaining();
                ImGui.TextColored(Accent, $"Tempo restante estimado: ~{Dur(rem)}");
                ImGui.TextColored(Grey, $"Termina por volta de {DateTime.Now + rem:HH:mm}   |   decorrido {Dur(buyer.Elapsed)}");
            }
        });

        Card("Segurança desta execução", "##safe", buyer.DryRun ? 126 : 166, () =>
        {
            ImGui.TextUnformatted($"Gasto extra máximo por item:  {maxOverspend:N0} gil");
            ImGui.TextColored(Grey, "(altere na página Principal e recalcule a rota)");
            ImGui.Spacing();
            var dry = buyer.DryRun;
            if (ImGui.Checkbox("Modo simulação (não compra de verdade)", ref dry)) { buyer.DryRun = dry; ackReal = false; }
            if (!buyer.DryRun)
            {
                ImGui.TextColored(Red, "Compra real ativada. O plugin vai gastar gil.");
                ImGui.Checkbox("Entendo o risco (ToS da Square Enix) e quero comprar de verdade", ref ackReal);
            }
        });

        if (!running)
        {
            var canStart = plan != null && plan.Stops.Count > 0 && (buyer.DryRun || ackReal);
            using (ImRaii.Disabled(!canStart))
                if (Pill(buyer.DryRun ? "Iniciar simulação" : "Iniciar compra automática", GreenBg, White, new Vector2(260, 36)))
                    StartRun();
            if (plan == null || plan.Stops.Count == 0) { ImGui.SameLine(); ImGui.TextColored(Grey, "Calcule uma rota primeiro."); }
            else if (!buyer.DryRun && !ackReal) { ImGui.SameLine(); ImGui.TextColored(Grey, "Confirme o risco acima."); }
        }
        else if (Pill("PARAR AGORA", new Vector4(0.70f, 0.16f, 0.16f, 1), White, new Vector2(260, 36)))
            buyer.Stop();
    }

    void StartRun()
    {
        if (plan == null) return;
        buyer.HomeDc = homeDc; buyer.HomeWorld = homeWorld;
        buyer.Cross = crossDc; buyer.WorldPenalty = worldPenalty; buyer.DcPenalty = dcPenalty;
        buyer.Scope = crossDc && Universalis.DcRegion.TryGetValue(homeDc, out var rg) ? rg : homeDc;
        buyer.MaxOverspend = maxOverspend;
        buyer.Start(plan, needs);
    }

    // linha de atraso: nome | minimo ms | ate | maximo ms
    static void DelayRow(string label, string tip, DelayRange r, string id)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        Tip(tip);
        ImGui.SameLine(210);
        int min = r.MinMs;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("##min" + id, ref min, 100, 500))
        {
            r.MinMs = Math.Max(0, min);
            if (r.MaxMs < r.MinMs) r.MaxMs = r.MinMs;
        }
        ImGui.SameLine(); ImGui.TextColored(Grey, "até"); ImGui.SameLine();
        int max = r.MaxMs;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("##max" + id, ref max, 100, 500))
            r.MaxMs = Math.Max(r.MinMs, max);
        ImGui.SameLine(); ImGui.TextColored(Grey, "ms");
    }

    // ---------- pagina: Configuracoes ----------
    void DrawSettings()
    {
        PageHeader("Configurações", "Limites de preço, segurança e atrasos entre ações. Tudo é salvo automaticamente.");

        Card("Limites de preço", "##limits", 160, () =>
        {
            var tol = (buyer.Tolerance - 1f) * 100f;
            ImGui.SetNextItemWidth(240);
            if (ImGui.SliderFloat("Tolerância de preço por unidade (%)", ref tol, 0, 50)) buyer.Tolerance = 1f + tol / 100f;
            Tip("O plugin ignora ofertas acima do preço planejado mais esta tolerância.");

            var max = buyer.MaxGilPerItem;
            ImGui.SetNextItemWidth(240);
            if (ImGui.InputInt("Teto de gil por unidade", ref max, 10_000, 100_000)) buyer.MaxGilPerItem = Math.Max(0, max);
            Tip("Nunca compra uma unidade acima deste valor.");
        });

        Card("Atrasos entre ações", "##delays", 230, () =>
        {
            var use = buyer.UseDelays;
            if (ImGui.Checkbox("Usar atrasos aleatórios", ref use)) buyer.UseDelays = use;
            Tip("Cada ação espera um tempo sorteado entre o mínimo e o máximo que você definir.");
            ImGui.Spacing();

            using (ImRaii.Disabled(!buyer.UseDelays))
            {
                DelayRow("Entre mundos", "Espera ao terminar uma parada, antes de viajar para o próximo mundo.", buyer.WorldDelay, "world");
                DelayRow("Pesquisar item", "Espera antes de digitar a busca e antes de escolher o item na lista.", buyer.SearchDelay, "search");
                DelayRow("Comprar item", "Espera antes de clicar na oferta e antes de confirmar o \"Sim\".", buyer.BuyDelay, "buy");
            }
            ImGui.Spacing();
            ImGui.TextColored(Grey, "Os tempos mínimos que o jogo precisa para carregar continuam valendo: o atraso é somado a eles.");
        });
    }

    // ---------- pagina: Sobre ----------
    void DrawAbout()
    {
        PageHeader("Sobre", "Como funciona e o que saber antes de usar.");

        Banner("##a_tos", AmberBg, Amber, new Vector4(1f, 0.92f, 0.75f, 1),
               "Automação de compra viola o Acordo de Usuário da Square Enix.");

        Card("O que o plugin faz", "##a1", 210, () =>
        {
            ImGui.TextWrapped("Lê uma lista do Teamcraft, consulta todas as ofertas no Universalis e monta a rota de menor custo: pode dividir um item em várias ofertas e servidores, e agrupa as compras por servidor para reduzir viagens. Em cada servidor compra tudo o que está no plano, respeitando seus limites. O que faltar é reprogramado para outros servidores no final.");
        });

        Card("Comandos", "##a2", 156, () =>
        {
            ImGui.TextUnformatted("/tcbuy          abre ou fecha esta janela");
            ImGui.TextUnformatted("/tcbuy stop     para a execução");
            ImGui.TextUnformatted("/tcbuy dry       modo simulação (padrão)");
            ImGui.TextUnformatted("/tcbuy live      compra de verdade");
        });

        Card("Créditos", "##a3", 90, () =>
        {
            ImGui.TextColored(Grey, "Preços: Universalis (dados colaborativos).  Viagem: Lifestream.");
        });
    }

    // ---------- calculo ----------
    void Calculate() => _ = Task.Run(async () =>
    {
        loading = true;
        try
        {
            status = "Consultando Universalis...";
            var parsed = TeamcraftParser.Parse(input, data.GetExcelSheet<Lumina.Excel.Sheets.Item>());
            await Universalis.LoadMeta();
            if (!Universalis.DcRegion.TryGetValue(homeDc, out var region))
            { status = $"DC '{homeDc}' não encontrado."; return; }
            var scope = crossDc ? region : homeDc;
            var offers = await Universalis.Fetch(scope, parsed);
            var p = Planner.Build(parsed, offers, homeDc, homeWorld, crossDc, worldPenalty, dcPenalty, _ => maxOverspend);
            needs = parsed; plan = p;
            buyer.Progress.Clear(); buyer.StopStatus.Clear(); buyer.BoughtOffers.Clear();
            foreach (var s in p.Stops) foreach (var b in s.Buys) buyer.StopStatus[(s.World, b.Item.Id)] = ItemStatus.Pending;
            status = $"{parsed.Count} itens lidos, {p.Stops.Count} servidores, {p.Skipped.Count} fora do plano.";
            page = "Rota";
        }
        catch (Exception e) { status = "Erro: " + e.Message; }
        finally { loading = false; }
    });
}
