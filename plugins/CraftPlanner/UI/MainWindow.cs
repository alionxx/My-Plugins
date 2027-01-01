using System.Numerics;
using System.Text;
using CraftPlanner.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;

namespace CraftPlanner.UI;

public sealed class MainWindow : Window, IDisposable
{
    private enum Tab
    {
        Products,
        Materials,
        Crystals,
        Intermediates,
        Inventory,
    }

    private readonly Plugin plugin;
    private readonly Dictionary<CraftList, (int Inv, int List, CalcResult Result)> cache = new(ReferenceEqualityComparer.Instance);
    private int listVersion;

    private int tab;
    private string filter = string.Empty;
    private bool editingName;
    private bool settingsOpen;
    private bool focusRename;
    private string nameBuffer = string.Empty;
    private CraftList? pendingDelete;

    private static float S => Theme.Scale;

    public MainWindow(Plugin plugin)
        : base("Craft Planner###CraftPlannerMain", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(440, 380),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(1060, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Dispose() { }

    private Configuration Config => plugin.Configuration;

    public CraftList CurrentList
    {
        get
        {
            if (Config.Lists.Count == 0)
                Config.Lists.Add(new CraftList { Name = "Minha lista" });
            Config.SelectedList = Math.Clamp(Config.SelectedList, 0, Config.Lists.Count - 1);
            return Config.Lists[Config.SelectedList];
        }
    }

    public void MarkChanged()
    {
        listVersion++;
        Config.Save();
    }

    private CalcResult GetResult(CraftList list)
    {
        if (!cache.TryGetValue(list, out var c) || c.Inv != plugin.Inventory.Version || c.List != listVersion)
        {
            var res = CraftCalculator.Calculate(list, plugin.GameData, plugin.Inventory.BuildTotals(), Config.UseIntermediatesFromInventory);
            c = (plugin.Inventory.Version, listVersion, res);
            cache[list] = c;
        }
        return c.Result;
    }

    private static float Completion(CalcResult r)
    {
        long need = 0, have = 0;
        foreach (var l in r.Raw.Concat(r.Crystals))
        {
            need += l.Required;
            have += Math.Min(l.Have, l.Required);
        }
        if (need == 0)
            return r.Finals.Count > 0 && r.Finals.All(f => f.Remaining == 0) ? 1f : (r.Finals.Count == 0 ? 0f : 1f);
        return (float)have / need;
    }

    private IDisposable? bodyFont;
    private bool compactSidebar;

    public override void PreDraw() => bodyFont = plugin.PushStyle();

    public override void PostDraw()
    {
        bodyFont?.Dispose();
        bodyFont = null;
        Theme.Pop();
    }

    private static float Avail => ImGui.GetContentRegionAvail().X;

    /// <summary>Abre a janela direto nas Configurações (engrenagem da lista de plugins).</summary>
    public void OpenSettings()
    {
        settingsOpen = true;
        IsOpen = true;
    }

    // SameLine só se o próximo item couber na mesma linha; senão desce.
    private static void SameLineIf(float nextWidth, float spacing = -1)
    {
        var sp = spacing < 0 ? ImGui.GetStyle().ItemSpacing.X : spacing;
        ImGui.SameLine(0, sp);
        if (ImGui.GetContentRegionAvail().X < nextWidth)
            ImGui.NewLine();
    }

    public override void Draw()
    {
        using var content = Theme.Content();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);

        var avail = ImGui.GetContentRegionAvail();
        compactSidebar = Config.SidebarMode == "compact" || (Config.SidebarMode != "full" && avail.X < 820 * S);
        var sidebarW = (compactSidebar ? 64 : 248) * S;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Sidebar);
        if (ImGui.BeginChild("##sidebar", new Vector2(sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
        {
            if (compactSidebar)
                DrawSidebarCompact();
            else
                DrawSidebar();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        // linha divisória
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
            if (ImGui.BeginChild("##contentInner", ImGui.GetContentRegionAvail() - pad, false, ImGuiWindowFlags.NoScrollbar))
                DrawContent();
            ImGui.EndChild();
        }
        ImGui.EndChild();

        ImGui.PopStyleVar();
    }

    // ===================== Sidebar =====================

    private void DrawSidebar()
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
        Widgets.DrawIconCentered(dl, p + new Vector2(logo / 2), FontAwesomeIcon.Hammer, Theme.AccentText);
        var tx = p.X + logo + 12 * S;
        var textW = innerW - logo - 12 * S;
        float th;
        using (plugin.Fonts.Heading.Push())
        {
            dl.AddText(new Vector2(tx, p.Y - 2 * S), Theme.Text.U32(), Widgets.Ellipsize("CRAFT PLANNER", textW));
            th = ImGui.GetTextLineHeight();
        }
        dl.AddText(new Vector2(tx, p.Y + th - 4 * S), Theme.TextMute.U32(), Widgets.Ellipsize(Loc.T("Planejador de crafts"), textW));
        ImGui.Dummy(new Vector2(innerW, logo));

        ImGui.SetCursorPosX(pad);
        ImGui.Dummy(new Vector2(0, 14 * S));

        // cabeçalho Loc.T("Listas")
        ImGui.SetCursorPosX(pad);
        Widgets.Overline($"{Loc.Pick("Listas", "Lists")}  ·  {Config.Lists.Count}");
        ImGui.SameLine(pad + innerW - ImGui.GetFrameHeight());
        if (Widgets.Button("newlist", FontAwesomeIcon.Plus, null, ButtonKind.Ghost, 0, Loc.T("Nova lista")))
            NewList();

        // itens
        var footerH = 86 * S;
        var navH = 58 * S;
        var listAreaH = ImGui.GetContentRegionAvail().Y - footerH - navH - 10 * S;
        ImGui.SetCursorPosX(pad - 6 * S);
        if (ImGui.BeginChild("##lists", new Vector2(innerW + 12 * S, listAreaH), false))
        {
            for (var i = 0; i < Config.Lists.Count; i++)
                DrawListNav(i);
        }
        ImGui.EndChild();

        // item de navegação "Configurações", logo acima do status do inventário
        ImGui.SetCursorPos(new Vector2(pad, full.Y - footerH - navH));
        DrawSettingsNav(innerW, pad);

        // rodapé: status do inventário
        ImGui.SetCursorPos(new Vector2(pad, full.Y - footerH));
        DrawInventoryStatus(innerW, footerH - 14 * S);
    }

    private void DrawSettingsNav(float innerW, float pad)
    {
        var dl = ImGui.GetWindowDrawList();
        ImGui.SetCursorPosX(pad - 6 * S);
        var pos = ImGui.GetCursorScreenPos();
        var w = innerW + 12 * S;
        var h = 50 * S;
        var max = pos + new Vector2(w, h);

        if (ImGui.InvisibleButton("##navSettings", new Vector2(w, h)))
        {
            settingsOpen = true;
            editingName = false;
        }
        var hovered = ImGui.IsItemHovered();
        var selected = settingsOpen;

        if (selected)
        {
            dl.AddRectFilled(pos, max, Theme.Surface2.U32(), 8 * S);
            dl.AddRectFilled(pos + new Vector2(0, 12 * S), new Vector2(pos.X + 3 * S, max.Y - 12 * S), Theme.Accent.U32(), 2 * S);
        }
        else if (hovered)
        {
            dl.AddRectFilled(pos, max, Theme.Surface.U32(), 8 * S);
        }

        var c = pos + new Vector2(26 * S, h / 2);
        dl.AddCircleFilled(c, 13 * S, (selected ? Theme.Accent : Theme.TextMute).Alpha(0.14f).U32());
        Widgets.DrawIconCentered(dl, c, FontAwesomeIcon.Cog, selected ? Theme.Accent : Theme.TextDim);

        var textW = w - 62 * S;
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 8 * S), (selected ? Theme.Text : Theme.TextDim).U32(),
            Widgets.Ellipsize(Loc.T("Configurações"), textW));
        dl.AddText(new Vector2(pos.X + 50 * S, pos.Y + 27 * S), Theme.TextMute.U32(),
            Widgets.Ellipsize(Loc.T("Fontes, idioma e aparência"), textW));
    }

    private void DrawListNav(int index)
    {
        var list = Config.Lists[index];
        var res = GetResult(list);
        var pct = Completion(res);
        var selected = index == Config.SelectedList && !settingsOpen;

        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos() + new Vector2(6 * S, 0);
        var w = ImGui.GetContentRegionAvail().X - 12 * S;
        var h = 58 * S;
        var max = pos + new Vector2(w, h);

        ImGui.SetCursorScreenPos(pos);
        if (ImGui.InvisibleButton($"##nav{index}", new Vector2(w, h)))
        {
            Config.SelectedList = index;
            editingName = false;
            settingsOpen = false;
            Config.Save();
        }
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup($"##navctx{index}");

        if (selected)
        {
            dl.AddRectFilled(pos, max, Theme.Surface2.U32(), 8 * S);
            dl.AddRectFilled(pos + new Vector2(0, 12 * S), new Vector2(pos.X + 3 * S, max.Y - 12 * S), Theme.Accent.U32(), 2 * S);
        }
        else if (hovered)
        {
            dl.AddRectFilled(pos, max, Theme.Surface.U32(), 8 * S);
        }

        var x = pos.X + 14 * S;
        var name = Widgets.Ellipsize(Loc.ListName(list.Name), w - 70 * S);
        dl.AddText(new Vector2(x, pos.Y + 10 * S), (selected ? Theme.Text : Theme.TextDim).U32(), name);

        var pctText = list.Entries.Count == 0 ? "—" : $"{pct * 100:0}%";
        var ps = ImGui.CalcTextSize(pctText);
        var pctColor = pct >= 0.999f && list.Entries.Count > 0 ? Theme.Success : (selected ? Theme.Accent : Theme.TextMute);
        dl.AddText(new Vector2(max.X - 12 * S - ps.X, pos.Y + 10 * S), pctColor.U32(), pctText);

        var sub = list.Entries.Count == 1 ? Loc.T("1 produto") : $"{list.Entries.Count} {Loc.Pick("produtos", "products")}";
        var missing = res.Raw.Count(l => !l.Done) + res.Crystals.Count(l => !l.Done);
        if (list.Entries.Count > 0)
            sub += missing == 0 ? Loc.T("  ·  tudo em mãos") : $"  ·  {missing} {Loc.T("faltando")}";
        dl.AddText(new Vector2(x, pos.Y + 28 * S), Theme.TextMute.U32(), Widgets.Ellipsize(sub, w - 28 * S));

        Widgets.DrawProgress(dl, new Vector2(x, max.Y - 10 * S), new Vector2(w - 26 * S, 3 * S), pct,
            pct >= 0.999f ? Theme.Success : Theme.Accent);

        ImGui.SetCursorScreenPos(new Vector2(pos.X - 6 * S, max.Y + 4 * S));
        ImGui.Dummy(Vector2.Zero);

        DrawListContextMenu(index, list);
    }

    private void DrawListContextMenu(int index, CraftList list)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * S);
        if (ImGui.BeginPopup($"##navctx{index}"))
        {
            if (ItemRows.MenuItem(FontAwesomeIcon.PencilAlt, Loc.T("Renomear")))
            {
                Config.SelectedList = index;
                StartRename();
            }
            if (ItemRows.MenuItem(FontAwesomeIcon.Clone, Loc.T("Duplicar")))
                DuplicateList(list);
            if (ItemRows.MenuItem(FontAwesomeIcon.TrashAlt, Loc.T("Apagar lista")))
                pendingDelete = list;
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    // barra lateral só com ícones (janela estreita ou escolhida em Aparência)
    private void DrawSidebarCompact()
    {
        var full = ImGui.GetContentRegionAvail();
        var dl = ImGui.GetWindowDrawList();
        var size = 40 * S;
        var x = (full.X - size) / 2;

        // marca
        ImGui.SetCursorPos(new Vector2(x, 18 * S));
        var p = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(p, p + new Vector2(size), Theme.Accent.U32(), 10 * S);
        dl.AddRectFilled(p, p + new Vector2(size, size / 2), Vector4.One.Alpha(0.12f).U32(), 10 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(size / 2), FontAwesomeIcon.Hammer, Theme.AccentText);
        ImGui.Dummy(new Vector2(size));
        ImGui.Dummy(new Vector2(0, 10 * S));

        // listas: iniciais do nome + anel de progresso
        var footerH = size * 2 + 22 * S;
        var listH = full.Y - ImGui.GetCursorPosY() - footerH - 8 * S;
        ImGui.SetCursorPosX(0);
        if (ImGui.BeginChild("##clists", new Vector2(full.X, MathF.Max(size, listH)), false, ImGuiWindowFlags.NoScrollbar))
        {
            for (var i = 0; i < Config.Lists.Count; i++)
            {
                var list = Config.Lists[i];
                var res = GetResult(list);
                var pct = Completion(res);
                var selected = i == Config.SelectedList && !settingsOpen;

                ImGui.SetCursorPosX(x);
                var pos = ImGui.GetCursorScreenPos();
                if (ImGui.InvisibleButton($"##cnav{i}", new Vector2(size)))
                {
                    Config.SelectedList = i;
                    editingName = false;
                    settingsOpen = false;
                    Config.Save();
                }
                var hovered = ImGui.IsItemHovered();
                if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    ImGui.OpenPopup($"##navctx{i}");
                if (hovered)
                {
                    var missing = res.Raw.Count(l => !l.Done) + res.Crystals.Count(l => !l.Done);
                    Widgets.Tooltip(list.Entries.Count == 0
                        ? $"{Loc.ListName(list.Name)}\n{Loc.T("Lista vazia")}"
                        : $"{Loc.ListName(list.Name)}\n{pct * 100:0}%  ·  {(missing == 0 ? Loc.T("tudo em mãos") : $"{missing} {Loc.T("faltando")}")}");
                }

                if (selected || hovered)
                    dl.AddRectFilled(pos, pos + new Vector2(size), (selected ? Theme.Surface2 : Theme.Surface).U32(), 8 * S);
                if (selected)
                    dl.AddRectFilled(new Vector2(pos.X - x + 2 * S, pos.Y + 10 * S), new Vector2(pos.X - x + 5 * S, pos.Y + size - 10 * S), Theme.Accent.U32(), 2 * S);

                // anel de progresso
                var c = pos + new Vector2(size / 2);
                var r = 14 * S;
                dl.AddCircle(c, r, Theme.Surface3.U32(), 0, 2.5f * S);
                if (list.Entries.Count > 0 && pct > 0)
                {
                    const float start = -MathF.PI / 2;
                    dl.PathArcTo(c, r, start, start + MathF.Tau * Math.Clamp(pct, 0f, 1f), 32);
                    dl.PathStroke((pct >= 0.999f ? Theme.Success : Theme.Accent).U32(), ImDrawFlags.None, 2.5f * S);
                }
                var initials = Initials(Loc.ListName(list.Name));
                var ts = ImGui.CalcTextSize(initials);
                dl.AddText(c - ts / 2, (selected ? Theme.Text : Theme.TextDim).U32(), initials);

                ImGui.Dummy(new Vector2(0, 2 * S));
                DrawListContextMenu(i, list);
            }

            ImGui.SetCursorPosX(x);
            if (Widgets.Button("cnew", FontAwesomeIcon.Plus, null, ButtonKind.Ghost, size, Loc.T("Nova lista")))
                NewList();
        }
        ImGui.EndChild();

        // rodapé: configurações e inventário
        ImGui.SetCursorPos(new Vector2(x, full.Y - footerH));
        var gp = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##ccfg", new Vector2(size)))
        {
            settingsOpen = true;
            editingName = false;
        }
        var cfgHov = ImGui.IsItemHovered();
        if (cfgHov)
            Widgets.Tooltip(Loc.T("Configurações"));
        if (settingsOpen || cfgHov)
            dl.AddRectFilled(gp, gp + new Vector2(size), (settingsOpen ? Theme.Surface2 : Theme.Surface).U32(), 8 * S);
        Widgets.DrawIconCentered(dl, gp + new Vector2(size / 2), FontAwesomeIcon.Cog, settingsOpen ? Theme.Accent : Theme.TextDim);

        ImGui.SetCursorPos(new Vector2(x, full.Y - size - 16 * S));
        var sp = ImGui.GetCursorScreenPos();
        var live = plugin.Inventory.IsLive;
        if (ImGui.InvisibleButton("##cinv", new Vector2(size)))
        {
            tab = (int)Tab.Inventory;
            settingsOpen = false;
        }
        var hov = ImGui.IsItemHovered();
        if (hov)
        {
            var (sources, retainers) = plugin.Inventory.ActiveCounts();
            Widgets.Tooltip($"{Loc.Pick("Inventário", "Inventory")} {(live ? Loc.T("ao vivo") : Loc.T("offline"))}\n{sources} {Loc.Pick("fontes", "sources")}  ·  {retainers} retainer{(retainers == 1 ? "" : "s")}\n{Loc.T("Clique para ver o inventário")}");
        }
        var ic = sp + new Vector2(size / 2);
        dl.AddCircleFilled(ic, 15 * S, Theme.Info.Alpha(hov ? 0.25f : 0.15f).U32());
        Widgets.DrawIconCentered(dl, ic, FontAwesomeIcon.Database, Theme.Info);
        dl.AddCircleFilled(sp + new Vector2(size - 7 * S, 7 * S), 4 * S, (live ? Theme.Success : Theme.TextMute).U32());
    }

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return "?";
        if (parts.Length == 1)
            return parts[0].Length >= 2 ? char.ToUpperInvariant(parts[0][0]) + parts[0][1..2].ToLowerInvariant() : parts[0].ToUpperInvariant();
        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
    }

    private void DrawInventoryStatus(float w, float h)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);
        Widgets.DrawCard(dl, pos, max, null, hovered);

        var (sources, retainers) = plugin.Inventory.ActiveCounts();
        var live = plugin.Inventory.IsLive;

        var c = pos + new Vector2(24 * S, h / 2);
        dl.AddCircleFilled(c, 14 * S, Theme.Info.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, FontAwesomeIcon.Database, Theme.Info);

        var x = pos.X + 48 * S;
        dl.AddText(new Vector2(x, pos.Y + 12 * S), Theme.Text.U32(), Loc.T("Inventário"));
        var dotC = new Vector2(x + ImGui.CalcTextSize(Loc.T("Inventário")).X + 10 * S, pos.Y + 12 * S + ImGui.GetTextLineHeight() / 2);
        dl.AddCircleFilled(dotC, 3.5f * S, (live ? Theme.Success : Theme.TextMute).U32());
        dl.AddText(dotC + new Vector2(8 * S, -ImGui.GetTextLineHeight() / 2), (live ? Theme.Success : Theme.TextMute).U32(), live ? Loc.T("ao vivo") : Loc.T("offline"));
        dl.AddText(new Vector2(x, pos.Y + 32 * S), Theme.TextMute.U32(),
            Widgets.Ellipsize($"{sources} {Loc.Pick("fontes", "sources")}  ·  {retainers} retainer{(retainers == 1 ? "" : "s")}", w - 56 * S));

        ImGui.Dummy(new Vector2(w, h));
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            tab = (int)Tab.Inventory;
            settingsOpen = false;
        }
        if (hovered)
            Widgets.Tooltip(Loc.T("Clique para ver o inventário"));
    }

    // ===================== Conteúdo =====================

    private void DrawContent()
    {
        if (settingsOpen)
        {
            DrawSettings();
            DrawDeleteConfirm();
            return;
        }

        var list = CurrentList;
        var res = GetResult(list);

        DrawHeader(list, res);
        ImGui.Dummy(new Vector2(0, 6 * S));
        // janela baixa: os cartões de resumo saem para sobrar espaço para a lista
        if (ImGui.GetContentRegionAvail().Y >= 470 * S)
        {
            DrawKpis(list, res);
            ImGui.Dummy(new Vector2(0, 8 * S));
        }

        var rawMissing = res.Raw.Count(l => !l.Done);
        var crysMissing = res.Crystals.Count(l => !l.Done);
        var crafts = res.Intermediates.Count(l => l.ToCraft > 0);
        var tabs = new List<(FontAwesomeIcon, string, string?, Vector4)>
        {
            (FontAwesomeIcon.Star, Loc.T("Produtos"), list.Entries.Count.ToString(), Theme.TextDim),
            (FontAwesomeIcon.Boxes, Loc.T("Materiais"), rawMissing > 0 ? rawMissing.ToString() : null, Theme.Danger),
            (FontAwesomeIcon.Gem, Loc.T("Cristais"), crysMissing > 0 ? crysMissing.ToString() : null, Theme.Danger),
            (FontAwesomeIcon.Hammer, Loc.T("Intermediários"), crafts > 0 ? crafts.ToString() : null, Theme.Warning),
            (FontAwesomeIcon.Database, Loc.T("Inventário"), null, Theme.TextDim),
        };
        if (Widgets.Segmented("tabs", tabs, ref tab))
        {
            filter = string.Empty;
            settingsOpen = false;
        }

        ImGui.Dummy(new Vector2(0, 4 * S));

        switch ((Tab)tab)
        {
            case Tab.Products:
                DrawProducts(list, res);
                break;
            case Tab.Materials:
                DrawMaterialTab(res.Raw, RowMode.Material, true,
                    FontAwesomeIcon.Boxes, Loc.T("Nenhum material"), Loc.T("Adicione produtos à lista para ver os materiais necessários."));
                break;
            case Tab.Crystals:
                DrawMaterialTab(res.Crystals, RowMode.Material, false,
                    FontAwesomeIcon.Gem, Loc.T("Nenhum cristal"), Loc.T("Os shards, crystals e clusters da lista aparecem aqui."),
                    () => DrawCrystalCopyBar(res));
                break;
            case Tab.Intermediates:
                DrawMaterialTab(res.Intermediates, RowMode.Intermediate, false,
                    FontAwesomeIcon.Hammer, Loc.T("Nada para craftar no caminho"), Loc.T("Itens intermediários (lingotes, tábuas, rebites...) aparecem aqui."),
                    () => DrawArtisanBar(res));
                break;
            case Tab.Inventory:
                DrawInventory();
                break;
        }

        DrawDeleteConfirm();
    }

    private void DrawHeader(CraftList list, CalcResult res)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var startY = ImGui.GetCursorPosY();

        // botões à direita (janela estreita: só ícones, o texto vai para a dica)
        var iconButtons = avail < 600 * S;
        var addLabel = iconButtons ? null : Loc.T("Adicionar itens");
        var copyLabel = iconButtons ? null : Loc.T("Copiar");
        var addW = Widgets.ButtonWidth(FontAwesomeIcon.Plus, addLabel);
        var copyW = Widgets.ButtonWidth(FontAwesomeIcon.Clipboard, copyLabel, iconButtons ? null : FontAwesomeIcon.CaretDown);
        var gap = 8 * S;

        if (editingName)
        {
            using (plugin.Fonts.Title.Push())
            {
                ImGui.SetNextItemWidth(MathF.Max(80 * S, MathF.Min(420 * S, avail - addW - copyW - 40 * S)));
                if (focusRename)
                {
                    ImGui.SetKeyboardFocusHere();
                    focusRename = false;
                }
                if (ImGui.InputText("##rename", ref nameBuffer, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
                    FinishRename(list);
                if (ImGui.IsItemDeactivated() && editingName)
                    FinishRename(list);
            }
        }
        else
        {
            var renameW = ImGui.GetFrameHeight();
            var titleMax = avail - addW - copyW - gap - renameW - 24 * S;
            var listName = Loc.ListName(list.Name);
            string shown;
            using (plugin.Fonts.Title.Push())
                shown = Widgets.Ellipsize(listName, MathF.Max(40 * S, titleMax));
            Widgets.FontText(plugin.Fonts.Title, shown, Theme.Text);
            if (shown != listName && ImGui.IsItemHovered())
                Widgets.Tooltip(listName);
            ImGui.SameLine();
            ImGui.SetCursorPosY(startY + 1 * S);
            if (Widgets.Button("rename", FontAwesomeIcon.PencilAlt, null, ButtonKind.Ghost, 0, Loc.T("Renomear lista")))
                StartRename();
        }

        ImGui.SetCursorPosY(startY);
        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), avail - addW - copyW - gap));
        DrawCopyButton(res, copyLabel, copyW);
        ImGui.SameLine(0, gap);
        if (Widgets.Button("add", FontAwesomeIcon.Plus, addLabel, ButtonKind.Primary, 0, iconButtons ? Loc.T("Adicionar itens") : null))
            plugin.AddItemWindow.IsOpen = true;

        var finals = list.Entries.Count;
        var workshop = list.Entries.Count(e => e.Kind == EntryKind.Workshop);
        var sub = finals == 0 ? Loc.T("Lista vazia") : $"{finals} {Loc.Pick(finals == 1 ? "produto" : "produtos", finals == 1 ? "product" : "products")}";
        if (workshop > 0)
            sub += $"  ·  {workshop} {Loc.Pick("do workshop da FC", "from the Free Company workshop")}";
        if (finals > 0)
            sub += $"  ·  {res.Raw.Count + res.Crystals.Count} {Loc.Pick("materiais diferentes", "different materials")}";
        var subShown = Widgets.Ellipsize(sub, avail);
        Widgets.Muted(subShown);
        if (subShown != sub && ImGui.IsItemHovered())
            Widgets.Tooltip(sub);
    }

    private void DrawKpis(CraftList list, CalcResult res)
    {
        // 4 por linha quando cabe, senão 2 ou 1 (nunca espreme o texto)
        var avail = ImGui.GetContentRegionAvail().X;
        var gap = 12 * S;
        var h = 96 * S;
        var cols = Math.Clamp((int)((avail + gap) / (175 * S + gap)), 1, 4);
        if (cols == 3)
            cols = 2;
        var rows = (4 + cols - 1) / cols;
        var w = (avail - gap * (cols - 1)) / cols;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        Vector2 At(int i) => start + new Vector2((w + gap) * (i % cols), (h + gap) * (i / cols));

        var pct = Completion(res);
        var missingUnits = res.Raw.Sum(l => l.Missing);
        var missingKinds = res.Raw.Count(l => !l.Done);
        var crafts = res.Intermediates.Where(l => l.ToCraft > 0).ToList();
        var syntheses = crafts.Sum(l => l.ToCraft / Math.Max(1, plugin.GameData.ProduceYield(l.ItemId)));
        var crysMissing = res.Crystals.Sum(l => l.Missing);
        var finalsDone = res.Finals.Count(f => f.Remaining == 0);

        var empty = list.Entries.Count == 0;
        Kpi(dl, At(0), w, h, FontAwesomeIcon.ChartPie, Theme.Accent, Loc.T("Progresso dos materiais"),
            empty ? "—" : $"{pct * 100:0}%", empty ? "" : (pct >= 0.999f ? Loc.T("tudo em mãos") : Loc.T("do total")), pct);
        Kpi(dl, At(1), w, h, FontAwesomeIcon.Boxes, missingUnits > 0 ? Theme.Danger : Theme.Success,
            Loc.T("Materiais faltando"), missingUnits.ToString("N0"), missingKinds == 0 ? Loc.T("nada faltando") : Loc.Pick($"em {missingKinds} tipo{(missingKinds == 1 ? "" : "s")}", $"in {missingKinds} type{(missingKinds == 1 ? "" : "s")}"), null);
        Kpi(dl, At(2), w, h, FontAwesomeIcon.Hammer, Theme.Warning,
            Loc.T("Sínteses intermediárias"), syntheses.ToString("N0"), crafts.Count == 0 ? Loc.T("nada para craftar") : Loc.Pick($"{crafts.Count} receita{(crafts.Count == 1 ? "" : "s")}", $"{crafts.Count} recipe{(crafts.Count == 1 ? "" : "s")}"), null);
        Kpi(dl, At(3), w, h, FontAwesomeIcon.Gem, crysMissing > 0 ? Theme.Teal : Theme.Success,
            Loc.T("Cristais faltando"), crysMissing.ToString("N0"),
            res.Finals.Count == 0 ? "" : Loc.Pick($"{finalsDone}/{res.Finals.Count} produtos prontos", $"{finalsDone}/{res.Finals.Count} products ready"), null);

        ImGui.Dummy(new Vector2(avail, h * rows + gap * (rows - 1)));
    }

    private void Kpi(ImDrawListPtr dl, Vector2 pos, float w, float h, FontAwesomeIcon icon, Vector4 color,
                     string label, string value, string caption, float? progress)
    {
        var max = pos + new Vector2(w, h);
        Widgets.DrawCard(dl, pos, max);

        var c = pos + new Vector2(30 * S, 28 * S);
        dl.AddCircleFilled(c, 14 * S, color.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, color);
        dl.AddText(new Vector2(pos.X + 52 * S, c.Y - ImGui.GetTextLineHeight() / 2), Theme.TextDim.U32(),
            Widgets.Ellipsize(label, w - 64 * S));

        Vector2 vs;
        using (plugin.Fonts.Display.Push())
        {
            vs = ImGui.CalcTextSize(value);
            dl.AddText(new Vector2(pos.X + 16 * S, pos.Y + 44 * S), Theme.Text.U32(), value);
        }
        if (caption.Length > 0)
        {
            dl.AddText(new Vector2(pos.X + 16 * S + vs.X + 8 * S, pos.Y + 44 * S + vs.Y - ImGui.GetTextLineHeight() - 6 * S),
                Theme.TextMute.U32(), Widgets.Ellipsize(caption, w - vs.X - 40 * S));
        }

        if (progress is { } p)
            Widgets.DrawProgress(dl, new Vector2(pos.X + 16 * S, max.Y - 12 * S), new Vector2(w - 32 * S, 4 * S), p,
                p >= 0.999f ? Theme.Success : color);
    }

    // ===================== Abas =====================

    private void DrawProducts(CraftList list, CalcResult res)
    {
        if (list.Entries.Count == 0)
        {
            if (Widgets.EmptyState(FontAwesomeIcon.Star, Loc.T("Comece adicionando um produto"),
                    Loc.T("Busque receitas ou projetos do workshop da FC (submarinos, airships, casas...)."), plugin, Loc.T("Adicionar itens")))
                plugin.AddItemWindow.IsOpen = true;
            return;
        }

        if (!ImGui.BeginChild("##products", ImGui.GetContentRegionAvail(), false))
        {
            ImGui.EndChild();
            return;
        }

        CraftListEntry? remove = null;
        for (var i = 0; i < res.Finals.Count; i++)
        {
            if (DrawProductRow(res.Finals[i], i))
                remove = res.Finals[i].Entry;
            ImGui.Dummy(new Vector2(0, 2 * S));
        }

        ImGui.EndChild();

        if (remove != null)
        {
            list.Entries.Remove(remove);
            MarkChanged();
        }
    }

    /// <summary>Desenha a linha de um produto final. Retorna true se o usuário pediu para remover.</summary>
    private bool DrawProductRow(FinalLine final, int index)
    {
        var data = plugin.GameData;
        var entry = final.Entry;
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 70 * S;
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(pos, max);
        var done = final.Remaining == 0;
        var accent = entry.Kind == EntryKind.Workshop ? Theme.Accent : Theme.Info;

        Widgets.DrawCard(dl, pos, max, done ? Theme.Success : accent, hovered);

        var iconSize = 46 * S;
        Widgets.DrawGameIcon(dl, data.ItemIcon(entry.ItemId), pos + new Vector2(18 * S, (h - iconSize) / 2), iconSize, 8);

        // controles à direita
        var rowCenterY = pos.Y + h / 2;
        var trashW = ImGui.GetFrameHeight();
        var narrow = w < 560 * S;   // estreito: sem o selo de status (a cor da faixa já mostra) e stepper menor
        var stepW = (narrow ? 100 : 124) * S;
        var statusText = done ? Loc.T("Pronto") : final.Have > 0 ? Loc.Pick($"Tenho {final.Have:N0}", $"Have {final.Have:N0}") : Loc.Pick("A fazer", "To do");
        var statusColor = done ? Theme.Success : final.Have > 0 ? Theme.Warning : Theme.TextDim;
        var statusIcon = done ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.Hammer;
        var pillW = narrow ? -16 * S : Widgets.PillSize(statusText, statusIcon).X;

        var x = max.X - 14 * S - trashW;
        ImGui.SetCursorScreenPos(new Vector2(x, rowCenterY - ImGui.GetFrameHeight() / 2));
        var removed = Widgets.Button($"rm{index}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, Loc.T("Remover da lista"));

        x -= 12 * S + stepW;
        ImGui.SetCursorScreenPos(new Vector2(x, rowCenterY - ImGui.GetFrameHeight() / 2));
        var qty = entry.Quantity;
        if (Widgets.Stepper($"q{index}", ref qty, 1, 9999, stepW))
        {
            entry.Quantity = qty;
            MarkChanged();
        }

        x -= 16 * S + pillW;
        if (!narrow)
        {
            var ps = Widgets.PillSize(statusText, statusIcon);
            Widgets.DrawPill(dl, new Vector2(x, rowCenterY - ps.Y / 2), statusText, statusColor, statusIcon);
        }

        // texto
        var textX = pos.X + 18 * S + iconSize + 16 * S;
        var textW = x - textX - 16 * S;
        using (plugin.Fonts.Title.Push())
        {
            var name = Widgets.Ellipsize(data.ItemName(entry.ItemId), textW);
            dl.AddText(new Vector2(textX, pos.Y + 13 * S), Theme.Rarity(data.ItemRarity(entry.ItemId)).U32(), name);
        }

        var subY = pos.Y + 42 * S;
        if (entry.Kind == EntryKind.Workshop)
        {
            var sz = Widgets.DrawPill(dl, new Vector2(textX, subY - 1 * S), Widgets.PillFit(Loc.T("Workshop da FC"), textW, FontAwesomeIcon.Ship), Theme.Accent, FontAwesomeIcon.Ship);
            var parts = data.WorkshopIngredients(entry.ItemId).Count;
            dl.AddText(new Vector2(textX + sz.X + 10 * S, subY), Theme.TextMute.U32(),
                Widgets.Ellipsize($"{parts} {Loc.T("materiais por unidade")}", textW - sz.X - 10 * S));
        }
        else
        {
            var jx = textX;
            foreach (var job in data.JobIds(entry.ItemId).Take(4))
            {
                Widgets.DrawGameIcon(dl, GameData.JobIcon(job), new Vector2(jx, subY), 18 * S, 4);
                jx += 22 * S;
            }
            var info = new List<string>();
            var lvl = data.RecipeLevel(entry.ItemId);
            if (lvl > 0)
                info.Add($"{Loc.Pick("Nv", "Lv")} {lvl}{new string('★', data.RecipeStars(entry.ItemId))}");
            info.Add(data.JobsFor(entry.ItemId));
            var y = data.RecipeYield(entry.ItemId);
            if (y > 1)
                info.Add($"{Loc.Pick("rende", "yields")} {y}");
            dl.AddText(new Vector2(jx + 4 * S, subY + 1 * S), Theme.TextMute.U32(), Widgets.Ellipsize(string.Join("  ·  ", info), textW - (jx - textX)));
        }

        // interação na área do texto/ícone
        var infoMax = new Vector2(x - 8 * S, max.Y);
        var overInfo = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, infoMax);
        var ctxId = $"##pctx{index}";
        if (overInfo && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ctxId);
        if (overInfo && !ImGui.IsPopupOpen(ctxId))
            ItemRows.LocationTooltip(plugin, entry.ItemId);
        ItemRows.ContextMenu(plugin, ctxId, entry.ItemId);

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
        return removed;
    }

    private void DrawMaterialTab(List<MaterialLine> lines, RowMode mode, bool allowGrouping,
                                 FontAwesomeIcon emptyIcon, string emptyTitle, string emptyText, Action? extra = null)
    {
        if (lines.Count == 0)
        {
            Widgets.EmptyState(emptyIcon, emptyTitle, emptyText, plugin);
            return;
        }

        // barra de ferramentas (cada item desce para a linha de baixo se não couber)
        Widgets.SearchBox("filter", ref filter, Loc.T("Filtrar por nome..."), MathF.Min(280 * S, Avail));
        var toggleOffset = (ImGui.GetFrameHeight() + 4 * S - MathF.Max(18 * S, ImGui.GetTextLineHeight())) / 2;

        var hideLabel = mode == RowMode.Intermediate ? Loc.T("Esconder prontos") : Loc.T("Esconder completos");
        SameLineIf(ToggleWidth(hideLabel), 18 * S);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + toggleOffset);
        var hide = Config.HideCompleted;
        if (Widgets.Toggle("hide", hideLabel, ref hide))
        {
            Config.HideCompleted = hide;
            Config.Save();
        }
        if (allowGrouping)
        {
            var groupLabel = Loc.T("Agrupar por categoria");
            SameLineIf(ToggleWidth(groupLabel), 18 * S);
            var group = Config.GroupByCategory;
            if (Widgets.Toggle("group", groupLabel, ref group))
            {
                Config.GroupByCategory = group;
                Config.Save();
            }
        }

        var done = lines.Count(l => mode == RowMode.Intermediate ? l.ToCraft == 0 : l.Done);
        var summary = $"{done} {Loc.Pick("de", "of")} {lines.Count} {Loc.Pick("completos", "complete")}";
        var summaryW = ImGui.CalcTextSize(summary).X;
        ImGui.SameLine(0, 18 * S);
        if (Avail < summaryW)
            ImGui.NewLine();
        else
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Avail - summaryW);
        ImGui.TextColored(done == lines.Count ? Theme.Success : Theme.TextMute, summary);

        extra?.Invoke();

        ImGui.Dummy(new Vector2(0, 2 * S));

        var visible = lines.Where(l =>
            (!Config.HideCompleted || (mode == RowMode.Intermediate ? l.ToCraft > 0 : !l.Done)) &&
            (filter.Length == 0 || plugin.GameData.ItemName(l.ItemId).Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();

        if (!ImGui.BeginChild("##rows", ImGui.GetContentRegionAvail(), false))
        {
            ImGui.EndChild();
            return;
        }

        if (visible.Count == 0)
        {
            Widgets.EmptyState(filter.Length > 0 ? FontAwesomeIcon.Search : FontAwesomeIcon.CheckCircle,
                filter.Length > 0 ? Loc.T("Nada encontrado") : Loc.T("Tudo certo por aqui"),
                filter.Length > 0 ? Loc.T("Nenhum item corresponde ao filtro.") : Loc.T("Todos os itens desta aba estão completos."), plugin);
        }
        else if (allowGrouping && Config.GroupByCategory && filter.Length == 0)
        {
            var groups = visible.GroupBy(l => plugin.GameData.Category(l.ItemId))
                .OrderBy(g => g.Key.Order).ThenBy(g => g.Key.Name);
            foreach (var g in groups)
            {
                var all = lines.Where(l => plugin.GameData.Category(l.ItemId) == g.Key).ToList();
                ItemRows.GroupHeader(g.Key, all.Count(l => l.Done), all.Count);
                foreach (var line in g.OrderBy(l => l.Done).ThenBy(l => plugin.GameData.ItemName(l.ItemId)))
                {
                    ItemRows.Draw(plugin, line, mode);
                    ImGui.Dummy(new Vector2(0, 1 * S));
                }
            }
        }
        else
        {
            IEnumerable<MaterialLine> ordered = mode == RowMode.Intermediate
                ? visible.OrderBy(l => l.ToCraft == 0).ThenBy(l => l.Level).ThenBy(l => plugin.GameData.ItemName(l.ItemId))
                : visible.OrderBy(l => l.Done).ThenBy(l => plugin.GameData.ItemName(l.ItemId));
            foreach (var line in ordered)
            {
                ItemRows.Draw(plugin, line, mode);
                ImGui.Dummy(new Vector2(0, 1 * S));
            }
        }

        ImGui.Dummy(new Vector2(0, 8 * S));
        ImGui.EndChild();
    }

    private void DrawInventory()
    {
        PageHeader(Loc.T("Inventário"), Loc.T("Personagens e fontes lidas do jogo. Abra retainers, saddlebag e baú no jogo para atualizar."));
        if (ImGui.BeginChild("##invSources", ImGui.GetContentRegionAvail(), false))
            DrawSourcesList();
        ImGui.EndChild();
    }

    private void DrawSettings()
    {
        PageHeader(Loc.T("Configurações"), Loc.T("Tudo é salvo automaticamente."));
        if (ImGui.BeginChild("##settings", ImGui.GetContentRegionAvail(), false))
        {
            Card("##optCard", DrawOptionsCard);
            Card("##lookCard", DrawAppearance, Theme.Accent);
        }
        ImGui.EndChild();
    }

    private void PageHeader(string title, string sub)
    {
        Widgets.FontText(plugin.Fonts.Title, title, Theme.Text);
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.TextMute, sub);
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new Vector2(0, 6 * S));
    }

    // Cartão com altura automática: usa a altura do conteúdo medida no frame anterior.
    private static readonly Dictionary<string, float> CardHeights = new();

    private static void Card(string id, Action body, Vector4? accent = null)
    {
        var pad = new Vector2(18, 16) * S;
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
                var p = ImGui.GetWindowPos();
                var sz = ImGui.GetWindowSize();
                ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(0, 12 * S), new Vector2(p.X + 3 * S, p.Y + sz.Y - 12 * S), a.U32(), 2 * S);
            }
            body();
            CardHeights[id] = MathF.Max(24 * S, ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    private void CardTitle(string title, string? sub = null)
    {
        Widgets.FontText(plugin.Fonts.Title, title, Theme.Text);
        if (sub != null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.TextMute, sub);
            ImGui.PopTextWrapPos();
        }
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    private void DrawOptionsCard()
    {
        CardTitle(Loc.T("Fontes contadas"), Loc.T("Onde o plugin procura seus itens."));

        var changed = false;
        var v = Config.IncludeRetainers;
        if (Widgets.Toggle("optRet", Loc.T("Retainers"), ref v, Loc.T("Bolsas, cristais e itens à venda de cada retainer.")))
        {
            Config.IncludeRetainers = v;
            changed = true;
        }
        v = Config.IncludeSaddlebag;
        if (Widgets.Toggle("optSad", Loc.T("Saddlebag do chocobo"), ref v, Loc.T("Normal e premium.")))
        {
            Config.IncludeSaddlebag = v;
            changed = true;
        }
        v = Config.IncludeArmory;
        if (Widgets.Toggle("optArm", Loc.T("Armoury Chest"), ref v))
        {
            Config.IncludeArmory = v;
            changed = true;
        }
        v = Config.IncludeFcChest;
        if (Widgets.Toggle("optFc", Loc.T("Baú da Free Company"), ref v, Loc.T("Útil para o workshop: materiais guardados no baú da FC.")))
        {
            Config.IncludeFcChest = v;
            changed = true;
        }
        v = Config.AllCharacters;
        if (Widgets.Toggle("optAll", Loc.T("Somar todos os personagens"), ref v, Loc.T("Conta itens dos seus alts (o que ficou em cache).")))
        {
            Config.AllCharacters = v;
            changed = true;
        }

        ImGui.Dummy(new Vector2(0, 6 * S));
        ImGui.TextColored(Theme.TextDim, Loc.T("Cálculo"));
        v = Config.UseIntermediatesFromInventory;
        if (Widgets.Toggle("optInter", Loc.T("Usar intermediários que já tenho"), ref v,
                Loc.T("Se você já tem os lingotes, o plugin não pede o minério deles.")))
        {
            Config.UseIntermediatesFromInventory = v;
            changed = true;
        }

        ImGui.Dummy(new Vector2(0, 6 * S));
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.TextMute,
            Loc.T("Retainers, saddlebag e baú da FC só são lidos quando você os abre no jogo. Abra cada retainer uma vez na bell; o conteúdo fica salvo entre sessões."));
        ImGui.PopTextWrapPos();

        if (changed)
        {
            plugin.Inventory.NotifyConfigChanged();
            MarkChanged();
        }
    }

    // ===================== Aparência =====================

    private float? pendingScale;   // o tamanho só é aplicado ao soltar o controle (senão a janela muda embaixo do mouse)
    private bool lookDirty;

    private static (string Label, float Value)[] SizePresets => new (string Label, float Value)[] { (Loc.T("Pequeno"), 0.85f), (Loc.T("Normal"), 1f), (Loc.T("Grande"), 1.15f), (Loc.T("Enorme"), 1.3f) };

    private static (string Mode, FontAwesomeIcon Icon, string Label)[] SidebarModes => new (string Mode, FontAwesomeIcon Icon, string Label)[]
    {
        ("auto", FontAwesomeIcon.Magic, Loc.T("Automática")), ("full", FontAwesomeIcon.Columns, Loc.T("Completa")), ("compact", FontAwesomeIcon.Bars, Loc.T("Só ícones")),
    };

    private void DrawAppearance()
    {
        CardTitle(Loc.T("Aparência"), Loc.T("Muda na hora e fica salvo."));
        Widgets.Dim(Loc.T("Idioma"));
        if (Widgets.Button("langEn", null, "English", Config.Language == "en" ? ButtonKind.Primary : ButtonKind.Secondary))
        {
            Config.Language = "en";
            Loc.SetLanguage("en");
            lookDirty = true;
        }
        ImGui.SameLine(0, 6 * S);
        if (Widgets.Button("langPt", null, "Português (BR)", Config.Language == "pt-BR" ? ButtonKind.Primary : ButtonKind.Secondary))
        {
            Config.Language = "pt-BR";
            Loc.SetLanguage("pt-BR");
            lookDirty = true;
        }
        ImGui.Dummy(new Vector2(0, 2 * S));

        // cor de destaque
        Widgets.Dim(Loc.T("Cor de destaque"));
        Swatches("acc", Theme.AccentPresets, Config.AccentColor, c => { Config.AccentColor = c; lookDirty = true; });
        CustomColor("accCustom", Config.AccentColor, c => { Config.AccentColor = c; lookDirty = true; });
        ImGui.Dummy(new Vector2(0, 2 * S));

        // fundo
        Widgets.Dim(Loc.T("Fundo"));
        Swatches("bg", Theme.BackgroundPresets, Config.BackgroundColor, c => { Config.BackgroundColor = c; lookDirty = true; });
        CustomColor("bgCustom", Config.BackgroundColor, c => { Config.BackgroundColor = c; lookDirty = true; });
        ImGui.Dummy(new Vector2(0, 2 * S));

        Widgets.Dim(Loc.T("Opacidade da janela"));
        var op = Config.WindowOpacity * 100f;
        ImGui.SetNextItemWidth(MathF.Min(240 * S, Avail));
        if (ImGui.SliderFloat("##opacity", ref op, 50, 100, "%.0f%%"))
        {
            Config.WindowOpacity = op / 100f;
            lookDirty = true;
        }
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(Loc.T("Deixa o fundo da janela transparente para ver o jogo atrás."));

        // tamanho do texto e da interface
        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(Loc.T("Tamanho do texto e da interface"));
        for (var i = 0; i < SizePresets.Length; i++)
        {
            var (label, value) = SizePresets[i];
            if (i > 0)
                SameLineIf(Widgets.ButtonWidth(null, label), 6 * S);
            var on = Math.Abs(Config.UiScale - value) < 0.01f;
            if (Widgets.Button("sz" + label, null, label, on ? ButtonKind.Primary : ButtonKind.Secondary))
            {
                Config.UiScale = value;
                pendingScale = null;
                lookDirty = true;
            }
        }
        var pct = (pendingScale ?? Config.UiScale) * 100f;
        ImGui.SetNextItemWidth(MathF.Min(240 * S, Avail));
        ImGui.SliderFloat("##scale", ref pct, 70, 160, "%.0f%%");
        if (ImGui.IsItemActive())
            pendingScale = pct / 100f;
        if (ImGui.IsItemDeactivated() && pendingScale.HasValue)
        {
            Config.UiScale = MathF.Round(pendingScale.Value * 20f) / 20f;   // passos de 5%
            pendingScale = null;
            lookDirty = true;
        }
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(Loc.T("Ajuste fino. Arraste e solte: o tamanho muda quando você solta."));

        // barra lateral
        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(Loc.T("Barra lateral"));
        for (var i = 0; i < SidebarModes.Length; i++)
        {
            var (mode, icon, label) = SidebarModes[i];
            if (i > 0)
                SameLineIf(Widgets.ButtonWidth(icon, label), 6 * S);
            var on = Config.SidebarMode == mode;
            if (Widgets.Button("sb" + mode, icon, label, on ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                    mode == "auto" ? Loc.T("Vira só ícones quando a janela fica estreita.") : null))
            {
                Config.SidebarMode = mode;
                lookDirty = true;
            }
        }

        ImGui.Dummy(new Vector2(0, 4 * S));
        if (Widgets.Button("lookReset", FontAwesomeIcon.Undo, Loc.T("Restaurar padrão"), ButtonKind.Ghost))
        {
            var d = new Configuration();
            Config.AccentColor = d.AccentColor;
            Config.BackgroundColor = d.BackgroundColor;
            Config.WindowOpacity = d.WindowOpacity;
            Config.UiScale = d.UiScale;
            Config.SidebarMode = d.SidebarMode;
            pendingScale = null;
            lookDirty = true;
        }

        // salva quando nenhum controle está sendo arrastado
        if (lookDirty && !ImGui.IsAnyItemActive())
        {
            lookDirty = false;
            Config.Save();
        }
    }

    // bolinhas de cor; a escolhida ganha um anel
    private static void Swatches(string id, (string Name, uint Rgb)[] presets, uint current, Action<uint> set)
    {
        var d = 24 * S;
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < presets.Length; i++)
        {
            if (i > 0)
                SameLineIf(d, 8 * S);
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(d)))
                set(presets[i].Rgb);
            var hovered = ImGui.IsItemHovered();
            if (hovered)
                Widgets.Tooltip(Loc.T(presets[i].Name));
            var c = pos + new Vector2(d / 2);
            dl.AddCircleFilled(c, d / 2 - 3 * S, Theme.Hex(presets[i].Rgb).U32());
            dl.AddCircle(c, d / 2 - 3 * S, Vector4.One.Alpha(0.15f).U32(), 0, 1);
            if (presets[i].Rgb == current)
                dl.AddCircle(c, d / 2, Theme.Text.U32(), 0, 2 * S);
            else if (hovered)
                dl.AddCircle(c, d / 2, Theme.TextMute.U32(), 0, 1.5f * S);
        }
    }

    // seletor livre de cor (abre o seletor do ImGui)
    private static void CustomColor(string id, uint current, Action<uint> set)
    {
        SameLineIf(24 * S + 70 * S, 12 * S);
        var v = Theme.Hex(current);
        var rgb = new Vector3(v.X, v.Y, v.Z);
        if (ImGui.ColorEdit3("##" + id, ref rgb, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha))
            set(Theme.ToRgb(new Vector4(rgb, 1)));
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(Loc.T("Escolher outra cor"));
        ImGui.SameLine(0, 6 * S);
        ImGui.AlignTextToFramePadding();
        Widgets.Muted(Loc.T("outra"));
    }

    private void DrawSourcesList()
    {
        var inv = plugin.Inventory;
        if (inv.Characters.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.Database, Loc.T("Nenhum inventário lido ainda"),
                Loc.T("Entre no jogo com um personagem; o inventário é lido automaticamente."), plugin);
            return;
        }

        var current = inv.CurrentContentId;
        (ulong Cid, string Key)? removeSource = null;
        ulong? removeChar = null;

        foreach (var (cid, character) in inv.Characters.OrderByDescending(c => c.Key == current).ToList())
        {
            var isCurrent = cid == current;
            var name = string.IsNullOrEmpty(character.Name) ? cid.ToString("X") : character.Name;

            using (plugin.Fonts.Title.Push())
                ImGui.TextColored(Theme.Text, name);
            ImGui.SameLine();
            if (isCurrent)
                Widgets.Pill(Loc.T("conectado"), Theme.Success);
            else
            {
                Widgets.Pill(Loc.T("em cache"), Theme.TextMute);
                ImGui.SameLine();
                if (Widgets.Button($"rmc{cid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, Loc.T("Esquecer este personagem")))
                    removeChar = cid;
            }

            foreach (var (key, source) in character.Sources.OrderBy(s => s.Value.Kind).ThenBy(s => s.Value.Label))
            {
                if (DrawSourceRow(source))
                    removeSource = (cid, key);
                ImGui.Dummy(new Vector2(0, 1 * S));
            }

            ImGui.Dummy(new Vector2(0, 12 * S));
        }

        if (removeSource is { } rs)
            inv.RemoveSource(rs.Cid, rs.Key);
        if (removeChar is { } rc)
            inv.RemoveCharacter(rc);
    }

    private bool DrawSourceRow(SourceInventory source)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 48 * S;
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);
        Widgets.DrawCard(dl, pos, max, null, hovered);

        ItemRows.SourceIcon(source.Kind, out var icon, out var color);
        var c = pos + new Vector2(26 * S, h / 2);
        dl.AddCircleFilled(c, 14 * S, color.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, color);


        var age = DateTime.UtcNow - source.Updated;
        var (ageText, ageColor) = age.TotalMinutes < 2 ? (Loc.T("agora"), Theme.Success)
            : age.TotalHours < 1 ? (Loc.Pick($"há {(int)age.TotalMinutes} min", $"{(int)age.TotalMinutes} min ago"), Theme.Success)
            : age.TotalDays < 1 ? (Loc.Pick($"há {(int)age.TotalHours} h", $"{(int)age.TotalHours} h ago"), Theme.Warning)
            : (Loc.Pick($"há {(int)age.TotalDays} dia{((int)age.TotalDays == 1 ? "" : "s")}", $"{(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")} ago"), Theme.TextMute);

        var trashW = ImGui.GetFrameHeight();
        var ps = Widgets.PillSize(ageText, FontAwesomeIcon.Clock);

        var x = pos.X + 52 * S;
        var labelW = w - 52 * S - trashW - ps.X - 34 * S;
        dl.AddText(new Vector2(x, pos.Y + 8 * S), Theme.Text.U32(), Widgets.Ellipsize(Loc.Source(source.Label), labelW));
        dl.AddText(new Vector2(x, pos.Y + 26 * S), Theme.TextMute.U32(),
            Widgets.Ellipsize($"{source.Items.Count:N0} {Loc.Pick("itens", "items")}  ·  {source.Items.Values.Sum():N0} {Loc.Pick("unidades", "units")}", labelW));

        Widgets.DrawPill(dl, new Vector2(max.X - 14 * S - trashW - 10 * S - ps.X, pos.Y + (h - ps.Y) / 2), ageText, ageColor, FontAwesomeIcon.Clock);

        ImGui.SetCursorScreenPos(new Vector2(max.X - 10 * S - trashW, pos.Y + (h - ImGui.GetFrameHeight()) / 2));
        var removed = Widgets.Button($"rms{source.Label}{source.Kind}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0,
            Loc.T("Esquecer esta fonte (ela volta quando você abrir de novo no jogo)"));

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
        return removed;
    }

    // ===================== Ações =====================

    private void NewList()
    {
        Config.Lists.Add(new CraftList { Name = $"Lista {Config.Lists.Count + 1}" });
        Config.SelectedList = Config.Lists.Count - 1;
        tab = (int)Tab.Products;
        settingsOpen = false;
        MarkChanged();
        StartRename();
    }

    private void DuplicateList(CraftList list)
    {
        var copy = new CraftList
        {
            Name = Loc.ListName(list.Name) + Loc.T(" (cópia)"),
            Entries = list.Entries.Select(e => new CraftListEntry { ItemId = e.ItemId, Kind = e.Kind, Quantity = e.Quantity }).ToList(),
        };
        Config.Lists.Insert(Config.Lists.IndexOf(list) + 1, copy);
        Config.SelectedList = Config.Lists.IndexOf(copy);
        MarkChanged();
    }

    private void StartRename()
    {
        settingsOpen = false;
        nameBuffer = Loc.ListName(CurrentList.Name);
        editingName = true;
        focusRename = true;
    }

    private void FinishRename(CraftList list)
    {
        editingName = false;
        var n = nameBuffer.Trim();
        if (n.Length > 0 && n != Loc.ListName(list.Name))
        {
            list.Name = n;
            MarkChanged();
        }
    }

    private void DrawDeleteConfirm()
    {
        const string id = "Apagar lista?##confirmDelete";
        if (pendingDelete != null && !ImGui.IsPopupOpen(id))
            ImGui.OpenPopup(id);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(20, 18) * S);
        ImGui.SetNextWindowSize(new Vector2(360 * S, 0));
        if (ImGui.BeginPopupModal(id, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoTitleBar))
        {
            Widgets.FontText(plugin.Fonts.Title, Loc.T("Apagar lista?"), Theme.Text);
            ImGui.PushTextWrapPos(0);
            var delName = Loc.ListName(pendingDelete?.Name ?? string.Empty);
            ImGui.TextColored(Theme.TextDim, Loc.Pick($"\"{delName}\" e seus {pendingDelete?.Entries.Count ?? 0} produtos serão removidos. Isso não pode ser desfeito.", $"\"{delName}\" and its {pendingDelete?.Entries.Count ?? 0} products will be removed. This cannot be undone."));
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(0, 8 * S));

            var bw = 110 * S;
            ImGui.SetCursorPosX(ImGui.GetContentRegionAvail().X - bw * 2 - 8 * S + ImGui.GetCursorPosX());
            if (Widgets.Button("cancelDel", null, Loc.T("Cancelar"), ButtonKind.Secondary, bw))
            {
                pendingDelete = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("doDel", FontAwesomeIcon.TrashAlt, Loc.T("Apagar"), ButtonKind.Danger, bw))
            {
                if (pendingDelete != null)
                {
                    var idx = Config.Lists.IndexOf(pendingDelete);
                    Config.Lists.Remove(pendingDelete);
                    cache.Remove(pendingDelete);
                    if (Config.Lists.Count == 0)
                        Config.Lists.Add(new CraftList { Name = "Minha lista" });
                    Config.SelectedList = Math.Clamp(idx - 1, 0, Config.Lists.Count - 1);
                    MarkChanged();
                }
                pendingDelete = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    // ===================== Copiar =====================

    /// <summary>Botão Loc.T("Copiar") com menu: faltantes (tudo, materiais, cristais) e total de cristais para o Teamcraft Buyer.</summary>
    private void DrawCopyButton(CalcResult res, string? label, float width)
    {
        const string popup = "##copyMenu";
        var anyLines = res.Raw.Count > 0 || res.Crystals.Count > 0;
        if (Widgets.Button("copy", FontAwesomeIcon.Clipboard, label, ButtonKind.Secondary, width,
                label == null ? Loc.T("Copiar faltantes / total de cristais") : null, !anyLines,
                label == null ? null : FontAwesomeIcon.CaretDown))
            ImGui.OpenPopup(popup);

        ImGui.SetNextWindowPos(new Vector2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + 4 * S), ImGuiCond.Appearing, new Vector2(1, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * S);
        if (ImGui.BeginPopup(popup))
        {
            var rawMissing = res.Raw.Where(l => l.Missing > 0).ToList();
            var crysMissing = res.Crystals.Where(l => l.Missing > 0).ToList();

            Widgets.Overline(Loc.T("Faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.ClipboardList, Loc.T("Tudo que falta"), Loc.Pick($"{rawMissing.Count + crysMissing.Count} itens", $"{rawMissing.Count + crysMissing.Count} items"), rawMissing.Count + crysMissing.Count > 0))
                CopyLines(rawMissing.Concat(crysMissing).Select(l => (l.ItemId, l.Missing)), Loc.T("itens faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.Boxes, Loc.T("Só materiais"), Loc.Pick($"{rawMissing.Count} itens", $"{rawMissing.Count} items"), rawMissing.Count > 0))
                CopyLines(rawMissing.Select(l => (l.ItemId, l.Missing)), Loc.T("materiais faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.Gem, Loc.T("Só cristais"), Loc.Pick($"{crysMissing.Count} tipos", $"{crysMissing.Count} types"), crysMissing.Count > 0))
                CopyLines(crysMissing.Select(l => (l.ItemId, l.Missing)), Loc.T("cristais faltantes"));

            ImGui.Dummy(new Vector2(0, 2 * S));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0, 2 * S));
            Widgets.Overline(Loc.T("Para o Teamcraft Buyer"));
            if (CopyMenuItem(FontAwesomeIcon.ShoppingCart, Loc.T("Copiar quantidade total de cristais"),
                    Loc.Pick($"{res.Crystals.Sum(l => l.Required):N0} no total", $"{res.Crystals.Sum(l => l.Required):N0} in total"), res.Crystals.Count > 0))
                CopyLines(res.Crystals.Select(l => (l.ItemId, l.Required)), Loc.T("cristais (quantidade total)"));
            if (ImGui.IsItemHovered())
                Widgets.Tooltip(Loc.Pick(
                    "Copia o total de cada cristal que a lista usa, sem descontar o que você já tem.\nNo Teamcraft Buyer: cole na página Lista e use \"Importar da lista\" na aba Cristais.\nEle confere inventário e retainers e compra só o que falta.",
                    "Copies the total of each crystal the list uses, not subtracting what you already have.\nIn Teamcraft Buyer: paste into the List page and use \"Import from list\" in the Crystals tab.\nIt checks inventory and retainers and buys only what is missing."));
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    private static float ToggleWidth(string label) => 32 * S + 10 * S + ImGui.CalcTextSize(label).X;

    // aba Cristais: atalhos de cópia logo acima da lista
    private void DrawCrystalCopyBar(CalcResult res)
    {
        ImGui.Dummy(new Vector2(0, 2 * S));
        var totalLabel = Loc.T("Copiar quantidade total de cristais");
        var missLabel = Loc.T("Copiar só o que falta");
        var total = res.Crystals.Sum(l => l.Required);
        if (Widgets.Button("crysTotal", FontAwesomeIcon.ShoppingCart, totalLabel, ButtonKind.Primary, 0,
                Loc.Pick($"{total:N0} cristais no total, sem descontar o que você já tem.\nNo Teamcraft Buyer: cole na página Lista e use \"Importar da lista\" na aba Cristais.\nEle confere inventário e retainers e compra só o que falta.", $"{total:N0} crystals in total, not subtracting what you already have.\nIn Teamcraft Buyer: paste into the List page and use \"Import from list\" in the Crystals tab.\nIt checks inventory and retainers and buys only what is missing.")))
            CopyLines(res.Crystals.Select(l => (l.ItemId, l.Required)), Loc.T("cristais (quantidade total)"));
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Clipboard, missLabel), 8 * S);
        var anyMissing = res.Crystals.Any(l => l.Missing > 0);
        if (Widgets.Button("crysMissing", FontAwesomeIcon.Clipboard, missLabel, ButtonKind.Secondary, 0,
                anyMissing ? Loc.T("Desconta o que o Craft Planner já encontrou no inventário e nos retainers.") : Loc.T("Nenhum cristal faltando."), !anyMissing))
            CopyLines(res.Crystals.Select(l => (l.ItemId, l.Missing)), Loc.T("cristais faltantes"));
    }

    // aba Intermediários: exportar para o Artisan (mesmo texto que o Teamcraft copia: "quantidade x nome" por linha)
    private void DrawArtisanBar(CalcResult res)
    {
        ImGui.Dummy(new Vector2(0, 2 * S));
        var data = plugin.GameData;

        // só o que tem receita (partes do workshop não são craftáveis no Artisan); os mais profundos primeiro
        var pre = res.Intermediates
            .Where(l => l.ToCraft > 0 && data.HasRecipe(l.ItemId))
            .OrderByDescending(l => l.Level).ThenBy(l => data.ItemName(l.ItemId))
            .ToList();
        var finals = res.Finals
            .Where(f => f.Remaining > 0 && f.Entry.Kind == EntryKind.Recipe && data.HasRecipe(f.Entry.ItemId))
            .ToList();

        var preLabel = Loc.T("Exportar para o Artisan");
        if (Widgets.Button("artisanPre", FontAwesomeIcon.FileExport, preLabel, ButtonKind.Primary, 0,
                pre.Count == 0
                    ? Loc.T("Nenhum intermediário para craftar.")
                    : Loc.Pick($"Copia os {pre.Count} intermediários que faltam craftar.\nNo Artisan: Listas de craft > Importar do Teamcraft > cole no campo de pré-crafts (Precrafts).", $"Copies the {pre.Count} intermediates you still need to craft.\nIn Artisan: Crafting lists > Import from Teamcraft > paste into the pre-craft field."),
                pre.Count == 0))
            CopyLines(pre.Select(l => (l.ItemId, l.ToCraft)), Loc.T("intermediários para o Artisan"));

        var finLabel = Loc.T("Produtos finais");
        SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Star, finLabel), 8 * S);
        if (Widgets.Button("artisanFinal", FontAwesomeIcon.Star, finLabel, ButtonKind.Secondary, 0,
                finals.Count == 0
                    ? Loc.T("Nenhum produto final de receita faltando (projetos do workshop não entram).")
                    : Loc.T("Opcional: copia os produtos finais que faltam, para o campo de itens finais (Final Items) da mesma importação."),
                finals.Count == 0))
            CopyLines(finals.Select(f => (f.Entry.ItemId, f.Remaining)), Loc.T("produtos finais para o Artisan"));
    }

    private bool CopyMenuItem(FontAwesomeIcon icon, string label, string hint, bool enabled)
    {
        var w = MathF.Max(300 * S, ImGui.CalcTextSize(label).X + ImGui.CalcTextSize(hint).X + 70 * S);
        var h = ImGui.GetFrameHeight() + 4 * S;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##cm{label}", new Vector2(w, h)) && enabled;
        var hovered = ImGui.IsItemHovered() && enabled;
        var dl = ImGui.GetWindowDrawList();
        if (hovered)
            dl.AddRectFilled(pos, pos + new Vector2(w, h), Theme.Surface2.U32(), 6 * S);
        var fg = enabled ? Theme.Text : Theme.TextMute;
        var isz = Widgets.IconSize(icon);
        Widgets.DrawIcon(dl, new Vector2(pos.X + 10 * S, pos.Y + (h - isz.Y) / 2), icon, enabled ? Theme.Accent : Theme.TextMute);
        var ty = pos.Y + (h - ImGui.GetTextLineHeight()) / 2;
        dl.AddText(new Vector2(pos.X + 34 * S, ty), fg.U32(), label);
        var hs = ImGui.CalcTextSize(hint);
        dl.AddText(new Vector2(pos.X + w - 10 * S - hs.X, ty), Theme.TextMute.U32(), hint);
        if (clicked)
            ImGui.CloseCurrentPopup();
        return clicked;
    }

    /// <summary>Copia "quantidade x nome" por linha (formato que o Teamcraft e o Teamcraft Buyer leem).</summary>
    private void CopyLines(IEnumerable<(uint ItemId, long Quantity)> lines, string what)
    {
        var sb = new StringBuilder();
        var count = 0;
        foreach (var (itemId, qty) in lines)
        {
            if (qty <= 0)
                continue;
            sb.AppendLine($"{qty}x {plugin.GameData.ItemName(itemId)}");
            count++;
        }
        ImGui.SetClipboardText(sb.ToString());
        Plugin.Notifications.AddNotification(new Notification
        {
            Title = "Craft Planner",
            Content = $"{count} {what} {Loc.Pick("copiados para a área de transferência.", "copied to the clipboard.")}",
            Type = NotificationType.Success,
        });
    }
}
