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
            MinimumSize = new Vector2(860, 560),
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

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);

        var avail = ImGui.GetContentRegionAvail();
        var sidebarW = 248 * S;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Sidebar);
        if (ImGui.BeginChild("##sidebar", new Vector2(sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
            DrawSidebar();
        ImGui.EndChild();
        ImGui.PopStyleColor();

        // linha divisória
        var dl = ImGui.GetWindowDrawList();
        var sbMax = ImGui.GetItemRectMax();
        dl.AddLine(new Vector2(sbMax.X, ImGui.GetItemRectMin().Y), sbMax, Theme.Border.U32());

        ImGui.SameLine(0, 0);
        if (ImGui.BeginChild("##content", new Vector2(avail.X - sidebarW, avail.Y), false, ImGuiWindowFlags.NoScrollbar))
        {
            var pad = new Vector2(26, 22) * S;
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
        float th;
        using (plugin.Fonts.Heading.Push())
        {
            dl.AddText(new Vector2(tx, p.Y - 2 * S), Theme.Text.U32(), "CRAFT PLANNER");
            th = ImGui.GetTextLineHeight();
        }
        dl.AddText(new Vector2(tx, p.Y + th - 4 * S), Theme.TextMute.U32(), "Planejador de crafts");
        ImGui.Dummy(new Vector2(innerW, logo));

        ImGui.SetCursorPosX(pad);
        ImGui.Dummy(new Vector2(0, 14 * S));

        // cabeçalho "Listas"
        ImGui.SetCursorPosX(pad);
        Widgets.Overline($"Listas  ·  {Config.Lists.Count}");
        ImGui.SameLine(pad + innerW - ImGui.GetFrameHeight());
        if (Widgets.Button("newlist", FontAwesomeIcon.Plus, null, ButtonKind.Ghost, 0, "Nova lista"))
            NewList();

        // itens
        var footerH = 86 * S;
        var listAreaH = ImGui.GetContentRegionAvail().Y - footerH - 10 * S;
        ImGui.SetCursorPosX(pad - 6 * S);
        if (ImGui.BeginChild("##lists", new Vector2(innerW + 12 * S, listAreaH), false))
        {
            for (var i = 0; i < Config.Lists.Count; i++)
                DrawListNav(i);
        }
        ImGui.EndChild();

        // rodapé: status do inventário
        ImGui.SetCursorPos(new Vector2(pad, full.Y - footerH));
        DrawInventoryStatus(innerW, footerH - 14 * S);
    }

    private void DrawListNav(int index)
    {
        var list = Config.Lists[index];
        var res = GetResult(list);
        var pct = Completion(res);
        var selected = index == Config.SelectedList;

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
        var name = Widgets.Ellipsize(list.Name, w - 70 * S);
        dl.AddText(new Vector2(x, pos.Y + 10 * S), (selected ? Theme.Text : Theme.TextDim).U32(), name);

        var pctText = list.Entries.Count == 0 ? "—" : $"{pct * 100:0}%";
        var ps = ImGui.CalcTextSize(pctText);
        var pctColor = pct >= 0.999f && list.Entries.Count > 0 ? Theme.Success : (selected ? Theme.Accent : Theme.TextMute);
        dl.AddText(new Vector2(max.X - 12 * S - ps.X, pos.Y + 10 * S), pctColor.U32(), pctText);

        var sub = list.Entries.Count == 1 ? "1 produto" : $"{list.Entries.Count} produtos";
        var missing = res.Raw.Count(l => !l.Done) + res.Crystals.Count(l => !l.Done);
        if (list.Entries.Count > 0)
            sub += missing == 0 ? "  ·  tudo em mãos" : $"  ·  {missing} faltando";
        dl.AddText(new Vector2(x, pos.Y + 28 * S), Theme.TextMute.U32(), Widgets.Ellipsize(sub, w - 28 * S));

        Widgets.DrawProgress(dl, new Vector2(x, max.Y - 10 * S), new Vector2(w - 26 * S, 3 * S), pct,
            pct >= 0.999f ? Theme.Success : Theme.Accent);

        ImGui.SetCursorScreenPos(new Vector2(pos.X - 6 * S, max.Y + 4 * S));
        ImGui.Dummy(Vector2.Zero);

        // menu de contexto
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * S);
        if (ImGui.BeginPopup($"##navctx{index}"))
        {
            if (ItemRows.MenuItem(FontAwesomeIcon.PencilAlt, "Renomear"))
            {
                Config.SelectedList = index;
                StartRename();
            }
            if (ItemRows.MenuItem(FontAwesomeIcon.Clone, "Duplicar"))
                DuplicateList(list);
            if (ItemRows.MenuItem(FontAwesomeIcon.TrashAlt, "Apagar lista"))
                pendingDelete = list;
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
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
        dl.AddText(new Vector2(x, pos.Y + 12 * S), Theme.Text.U32(), "Inventário");
        var dotC = new Vector2(x + ImGui.CalcTextSize("Inventário").X + 10 * S, pos.Y + 12 * S + ImGui.GetTextLineHeight() / 2);
        dl.AddCircleFilled(dotC, 3.5f * S, (live ? Theme.Success : Theme.TextMute).U32());
        dl.AddText(dotC + new Vector2(8 * S, -ImGui.GetTextLineHeight() / 2), (live ? Theme.Success : Theme.TextMute).U32(), live ? "ao vivo" : "offline");
        dl.AddText(new Vector2(x, pos.Y + 32 * S), Theme.TextMute.U32(),
            $"{sources} fontes  ·  {retainers} retainer{(retainers == 1 ? "" : "s")}");

        ImGui.Dummy(new Vector2(w, h));
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            tab = (int)Tab.Inventory;
        if (hovered)
            Widgets.Tooltip("Abrir fontes de inventário e opções");
    }

    // ===================== Conteúdo =====================

    private void DrawContent()
    {
        var list = CurrentList;
        var res = GetResult(list);

        DrawHeader(list, res);
        ImGui.Dummy(new Vector2(0, 6 * S));
        DrawKpis(list, res);
        ImGui.Dummy(new Vector2(0, 8 * S));

        var rawMissing = res.Raw.Count(l => !l.Done);
        var crysMissing = res.Crystals.Count(l => !l.Done);
        var crafts = res.Intermediates.Count(l => l.ToCraft > 0);
        var tabs = new List<(FontAwesomeIcon, string, string?, Vector4)>
        {
            (FontAwesomeIcon.Star, "Produtos", list.Entries.Count.ToString(), Theme.TextDim),
            (FontAwesomeIcon.Boxes, "Materiais", rawMissing > 0 ? rawMissing.ToString() : null, Theme.Danger),
            (FontAwesomeIcon.Gem, "Cristais", crysMissing > 0 ? crysMissing.ToString() : null, Theme.Danger),
            (FontAwesomeIcon.Hammer, "Intermediários", crafts > 0 ? crafts.ToString() : null, Theme.Warning),
            (FontAwesomeIcon.Database, "Inventário", null, Theme.TextDim),
        };
        if (Widgets.Segmented("tabs", tabs, ref tab))
            filter = string.Empty;

        ImGui.Dummy(new Vector2(0, 4 * S));

        switch ((Tab)tab)
        {
            case Tab.Products:
                DrawProducts(list, res);
                break;
            case Tab.Materials:
                DrawMaterialTab(res.Raw, RowMode.Material, true,
                    FontAwesomeIcon.Boxes, "Nenhum material", "Adicione produtos à lista para ver os materiais necessários.");
                break;
            case Tab.Crystals:
                DrawMaterialTab(res.Crystals, RowMode.Material, false,
                    FontAwesomeIcon.Gem, "Nenhum cristal", "Os shards, crystals e clusters da lista aparecem aqui.");
                break;
            case Tab.Intermediates:
                DrawMaterialTab(res.Intermediates, RowMode.Intermediate, false,
                    FontAwesomeIcon.Hammer, "Nada para craftar no caminho", "Itens intermediários (lingotes, tábuas, rebites...) aparecem aqui.");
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

        // botões à direita
        var addW = Widgets.ButtonWidth(FontAwesomeIcon.Plus, "Adicionar itens");
        var copyW = Widgets.ButtonWidth(FontAwesomeIcon.Clipboard, "Copiar faltantes");
        var gap = 8 * S;

        if (editingName)
        {
            using (plugin.Fonts.Title.Push())
            {
                ImGui.SetNextItemWidth(MathF.Min(420 * S, avail - addW - copyW - 40 * S));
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
            Widgets.FontText(plugin.Fonts.Title, list.Name, Theme.Text);
            ImGui.SameLine();
            ImGui.SetCursorPosY(startY + 1 * S);
            if (Widgets.Button("rename", FontAwesomeIcon.PencilAlt, null, ButtonKind.Ghost, 0, "Renomear lista"))
                StartRename();
        }

        ImGui.SetCursorPosY(startY);
        ImGui.SameLine(avail - addW - copyW - gap);
        var anyMissing = res.Raw.Any(l => !l.Done) || res.Crystals.Any(l => !l.Done);
        if (Widgets.Button("copy", FontAwesomeIcon.Clipboard, "Copiar faltantes", ButtonKind.Secondary, 0,
                "Copia \"quantidade x nome\" de todos os materiais e cristais que faltam.", !anyMissing))
            CopyMissing(res);
        ImGui.SameLine(0, gap);
        if (Widgets.Button("add", FontAwesomeIcon.Plus, "Adicionar itens", ButtonKind.Primary))
            plugin.AddItemWindow.IsOpen = true;

        var finals = list.Entries.Count;
        var workshop = list.Entries.Count(e => e.Kind == EntryKind.Workshop);
        var sub = finals == 0 ? "Lista vazia" : $"{finals} produto{(finals == 1 ? "" : "s")}";
        if (workshop > 0)
            sub += $"  ·  {workshop} do workshop da FC";
        if (finals > 0)
            sub += $"  ·  {res.Raw.Count + res.Crystals.Count} materiais diferentes";
        Widgets.Muted(sub);
    }

    private void DrawKpis(CraftList list, CalcResult res)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var gap = 12 * S;
        var h = 96 * S;
        var w = (avail - gap * 3) / 4;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();

        var pct = Completion(res);
        var missingUnits = res.Raw.Sum(l => l.Missing);
        var missingKinds = res.Raw.Count(l => !l.Done);
        var crafts = res.Intermediates.Where(l => l.ToCraft > 0).ToList();
        var syntheses = crafts.Sum(l => l.ToCraft / Math.Max(1, plugin.GameData.ProduceYield(l.ItemId)));
        var crysMissing = res.Crystals.Sum(l => l.Missing);
        var finalsDone = res.Finals.Count(f => f.Remaining == 0);

        var empty = list.Entries.Count == 0;
        Kpi(dl, start, w, h, FontAwesomeIcon.ChartPie, Theme.Accent, "Progresso dos materiais",
            empty ? "—" : $"{pct * 100:0}%", empty ? "" : (pct >= 0.999f ? "tudo em mãos" : "do total"), pct);
        Kpi(dl, start + new Vector2((w + gap) * 1, 0), w, h, FontAwesomeIcon.Boxes, missingUnits > 0 ? Theme.Danger : Theme.Success,
            "Materiais faltando", missingUnits.ToString("N0"), missingKinds == 0 ? "nenhum tipo" : $"em {missingKinds} tipo{(missingKinds == 1 ? "" : "s")}", null);
        Kpi(dl, start + new Vector2((w + gap) * 2, 0), w, h, FontAwesomeIcon.Hammer, Theme.Warning,
            "Sínteses intermediárias", syntheses.ToString("N0"), crafts.Count == 0 ? "nada no caminho" : $"{crafts.Count} receita{(crafts.Count == 1 ? "" : "s")}", null);
        Kpi(dl, start + new Vector2((w + gap) * 3, 0), w, h, FontAwesomeIcon.Gem, crysMissing > 0 ? Theme.Teal : Theme.Success,
            "Cristais faltando", crysMissing.ToString("N0"),
            res.Finals.Count == 0 ? "" : $"{finalsDone}/{res.Finals.Count} produtos prontos", null);

        ImGui.Dummy(new Vector2(avail, h));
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
            var h = ImGui.GetContentRegionAvail().Y;
            Widgets.EmptyState(FontAwesomeIcon.Star, "Comece adicionando um produto",
                "Busque receitas ou projetos do workshop da FC (submarinos, airships, casas...).", plugin, h - 60 * S);
            var bw = Widgets.ButtonWidth(FontAwesomeIcon.Plus, "Adicionar itens");
            ImGui.SetCursorPosX((ImGui.GetContentRegionAvail().X - bw) / 2);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - h / 2 + 30 * S);
            if (Widgets.Button("addEmpty", FontAwesomeIcon.Plus, "Adicionar itens", ButtonKind.Primary))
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
        var stepW = 124 * S;
        var statusText = done ? "Pronto" : final.Have > 0 ? $"Tenho {final.Have:N0}" : "A fazer";
        var statusColor = done ? Theme.Success : final.Have > 0 ? Theme.Warning : Theme.TextDim;
        var statusIcon = done ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.Hammer;
        var pillW = Widgets.PillSize(statusText, statusIcon).X;

        var x = max.X - 14 * S - trashW;
        ImGui.SetCursorScreenPos(new Vector2(x, rowCenterY - ImGui.GetFrameHeight() / 2));
        var removed = Widgets.Button($"rm{index}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, "Remover da lista");

        x -= 12 * S + stepW;
        ImGui.SetCursorScreenPos(new Vector2(x, rowCenterY - ImGui.GetFrameHeight() / 2));
        var qty = entry.Quantity;
        if (Widgets.Stepper($"q{index}", ref qty, 1, 9999, stepW))
        {
            entry.Quantity = qty;
            MarkChanged();
        }

        x -= 16 * S + pillW;
        var ps = Widgets.PillSize(statusText, statusIcon);
        Widgets.DrawPill(dl, new Vector2(x, rowCenterY - ps.Y / 2), statusText, statusColor, statusIcon);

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
            var sz = Widgets.DrawPill(dl, new Vector2(textX, subY - 1 * S), "Workshop da FC", Theme.Accent, FontAwesomeIcon.Ship);
            var parts = data.WorkshopIngredients(entry.ItemId).Count;
            dl.AddText(new Vector2(textX + sz.X + 10 * S, subY), Theme.TextMute.U32(), $"{parts} materiais por unidade");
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
                info.Add($"Nv {lvl}{new string('★', data.RecipeStars(entry.ItemId))}");
            info.Add(data.JobsFor(entry.ItemId));
            var y = data.RecipeYield(entry.ItemId);
            if (y > 1)
                info.Add($"rende {y}");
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
                                 FontAwesomeIcon emptyIcon, string emptyTitle, string emptyText)
    {
        if (lines.Count == 0)
        {
            Widgets.EmptyState(emptyIcon, emptyTitle, emptyText, plugin);
            return;
        }

        // barra de ferramentas
        Widgets.SearchBox("filter", ref filter, "Filtrar por nome...", 280 * S);
        ImGui.SameLine(0, 18 * S);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * S);
        var hide = Config.HideCompleted;
        if (Widgets.Toggle("hide", mode == RowMode.Intermediate ? "Esconder prontos" : "Esconder completos", ref hide))
        {
            Config.HideCompleted = hide;
            Config.Save();
        }
        if (allowGrouping)
        {
            ImGui.SameLine(0, 18 * S);
            var group = Config.GroupByCategory;
            if (Widgets.Toggle("group", "Agrupar por categoria", ref group))
            {
                Config.GroupByCategory = group;
                Config.Save();
            }
        }

        var done = lines.Count(l => mode == RowMode.Intermediate ? l.ToCraft == 0 : l.Done);
        var summary = $"{done} de {lines.Count} completos";
        ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.CalcTextSize(summary).X - 0);
        ImGui.TextColored(done == lines.Count ? Theme.Success : Theme.TextMute, summary);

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
                filter.Length > 0 ? "Nada encontrado" : "Tudo certo por aqui",
                filter.Length > 0 ? "Nenhum item corresponde ao filtro." : "Todos os itens desta aba estão completos.", plugin);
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
        var avail = ImGui.GetContentRegionAvail();
        var leftW = 330 * S;
        var gap = 16 * S;

        if (ImGui.BeginChild("##invOptions", new Vector2(leftW, avail.Y), false))
            DrawOptionsCard(leftW);
        ImGui.EndChild();

        ImGui.SameLine(0, gap);
        if (ImGui.BeginChild("##invSources", new Vector2(avail.X - leftW - gap, avail.Y), false))
            DrawSourcesList();
        ImGui.EndChild();
    }

    private void DrawOptionsCard(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var pad = 18 * S;
        var h = 372 * S;
        Widgets.DrawCard(dl, pos, pos + new Vector2(width - 2 * S, h));

        ImGui.SetCursorScreenPos(pos + new Vector2(pad, pad));
        ImGui.BeginGroup();
        Widgets.FontText(plugin.Fonts.Title, "Fontes contadas", Theme.Text);
        Widgets.Muted("Onde o plugin procura seus itens.");
        ImGui.Dummy(new Vector2(0, 6 * S));

        var changed = false;
        var v = Config.IncludeRetainers;
        if (Widgets.Toggle("optRet", "Retainers", ref v, "Bolsas, cristais e itens à venda de cada retainer."))
        {
            Config.IncludeRetainers = v;
            changed = true;
        }
        v = Config.IncludeSaddlebag;
        if (Widgets.Toggle("optSad", "Saddlebag do chocobo", ref v, "Normal e premium."))
        {
            Config.IncludeSaddlebag = v;
            changed = true;
        }
        v = Config.IncludeArmory;
        if (Widgets.Toggle("optArm", "Armoury Chest", ref v))
        {
            Config.IncludeArmory = v;
            changed = true;
        }
        v = Config.IncludeFcChest;
        if (Widgets.Toggle("optFc", "Baú da Free Company", ref v, "Útil para o workshop: materiais guardados no baú da FC."))
        {
            Config.IncludeFcChest = v;
            changed = true;
        }
        v = Config.AllCharacters;
        if (Widgets.Toggle("optAll", "Somar todos os personagens", ref v, "Conta itens dos seus alts (o que ficou em cache)."))
        {
            Config.AllCharacters = v;
            changed = true;
        }

        ImGui.Dummy(new Vector2(0, 6 * S));
        ImGui.TextColored(Theme.TextDim, "Cálculo");
        v = Config.UseIntermediatesFromInventory;
        if (Widgets.Toggle("optInter", "Usar intermediários que já tenho", ref v,
                "Se você já tem os lingotes, o plugin não pede o minério deles."))
        {
            Config.UseIntermediatesFromInventory = v;
            changed = true;
        }

        ImGui.Dummy(new Vector2(0, 10 * S));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - pad * 2 - 4 * S);
        ImGui.TextColored(Theme.TextMute,
            "Retainers, saddlebag e baú da FC só são lidos quando você os abre no jogo. Abra cada retainer uma vez na bell; o conteúdo fica salvo entre sessões.");
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(width - 2 * S, h));

        if (changed)
        {
            plugin.Inventory.NotifyConfigChanged();
            MarkChanged();
        }
    }

    private void DrawSourcesList()
    {
        var inv = plugin.Inventory;
        if (inv.Characters.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.Database, "Nenhum inventário lido ainda",
                "Entre no jogo com um personagem; o inventário é lido automaticamente.", plugin);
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
                Widgets.Pill("conectado", Theme.Success);
            else
            {
                Widgets.Pill("em cache", Theme.TextMute);
                ImGui.SameLine();
                if (Widgets.Button($"rmc{cid}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0, "Esquecer este personagem"))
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

        var x = pos.X + 52 * S;
        dl.AddText(new Vector2(x, pos.Y + 8 * S), Theme.Text.U32(), source.Label);
        dl.AddText(new Vector2(x, pos.Y + 26 * S), Theme.TextMute.U32(),
            $"{source.Items.Count:N0} itens  ·  {source.Items.Values.Sum():N0} unidades");

        var age = DateTime.UtcNow - source.Updated;
        var (ageText, ageColor) = age.TotalMinutes < 2 ? ("agora", Theme.Success)
            : age.TotalHours < 1 ? ($"há {(int)age.TotalMinutes} min", Theme.Success)
            : age.TotalDays < 1 ? ($"há {(int)age.TotalHours} h", Theme.Warning)
            : ($"há {(int)age.TotalDays} dia{((int)age.TotalDays == 1 ? "" : "s")}", Theme.TextMute);

        var trashW = ImGui.GetFrameHeight();
        var ps = Widgets.PillSize(ageText, FontAwesomeIcon.Clock);
        Widgets.DrawPill(dl, new Vector2(max.X - 14 * S - trashW - 10 * S - ps.X, pos.Y + (h - ps.Y) / 2), ageText, ageColor, FontAwesomeIcon.Clock);

        ImGui.SetCursorScreenPos(new Vector2(max.X - 10 * S - trashW, pos.Y + (h - ImGui.GetFrameHeight()) / 2));
        var removed = Widgets.Button($"rms{source.Label}{source.Kind}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, 0,
            "Esquecer esta fonte (ela volta quando você abrir de novo no jogo)");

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
        MarkChanged();
        StartRename();
    }

    private void DuplicateList(CraftList list)
    {
        var copy = new CraftList
        {
            Name = list.Name + " (cópia)",
            Entries = list.Entries.Select(e => new CraftListEntry { ItemId = e.ItemId, Kind = e.Kind, Quantity = e.Quantity }).ToList(),
        };
        Config.Lists.Insert(Config.Lists.IndexOf(list) + 1, copy);
        Config.SelectedList = Config.Lists.IndexOf(copy);
        MarkChanged();
    }

    private void StartRename()
    {
        nameBuffer = CurrentList.Name;
        editingName = true;
        focusRename = true;
    }

    private void FinishRename(CraftList list)
    {
        editingName = false;
        var n = nameBuffer.Trim();
        if (n.Length > 0 && n != list.Name)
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
            Widgets.FontText(plugin.Fonts.Title, "Apagar lista?", Theme.Text);
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.TextDim, $"\"{pendingDelete?.Name}\" e seus {pendingDelete?.Entries.Count ?? 0} produtos serão removidos. Isso não pode ser desfeito.");
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(0, 8 * S));

            var bw = 110 * S;
            ImGui.SetCursorPosX(ImGui.GetContentRegionAvail().X - bw * 2 - 8 * S + ImGui.GetCursorPosX());
            if (Widgets.Button("cancelDel", null, "Cancelar", ButtonKind.Secondary, bw))
            {
                pendingDelete = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine(0, 8 * S);
            if (Widgets.Button("doDel", FontAwesomeIcon.TrashAlt, "Apagar", ButtonKind.Danger, bw))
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

    private void CopyMissing(CalcResult res)
    {
        var sb = new StringBuilder();
        var count = 0;
        foreach (var line in res.Raw.Concat(res.Crystals).Where(l => l.Missing > 0))
        {
            sb.AppendLine($"{line.Missing}x {plugin.GameData.ItemName(line.ItemId)}");
            count++;
        }
        ImGui.SetClipboardText(sb.ToString());
        Plugin.Notifications.AddNotification(new Notification
        {
            Title = "Craft Planner",
            Content = $"{count} itens faltantes copiados para a área de transferência.",
            Type = NotificationType.Success,
        });
    }
}
