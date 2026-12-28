using System.Numerics;
using System.Text;
using CraftingAssistant.Planning.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using static CraftingAssistant.UI.Kit;

namespace CraftingAssistant.Planning.UI;

/// <summary>Aba Planejar: listas, materiais e inventário (o antigo Craft Planner).</summary>
public sealed class PlannerView
{
    private enum Tab
    {
        Products,
        Materials,
        Crystals,
        Intermediates,
        Inventory,
    }

    private readonly PlannerModule plugin;
    private readonly Dictionary<CraftList, (int Inv, int List, CalcResult Result)> cache = new(ReferenceEqualityComparer.Instance);
    private int listVersion;

    private int tab;
    private string filter = string.Empty;
    private bool editingName;
    private bool focusRename;
    private string nameBuffer = string.Empty;
    private CraftList? pendingDelete;

    private static float S => Theme.Scale;

    public PlannerView(PlannerModule plugin) => this.plugin = plugin;

    private PlannerConfig Config => plugin.Config;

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

    public void Draw()
    {
        var list = CurrentList;
        var res = GetResult(list);
        var rawMissing = res.Raw.Count(l => !l.Done);
        var crysMissing = res.Crystals.Count(l => !l.Done);
        var crafts = res.Intermediates.Count(l => l.ToCraft > 0);
        var tabs = new List<(FontAwesomeIcon, string, string?, Vector4)>
        {
            (FontAwesomeIcon.Star, Loc.T("Produtos"), list.Entries.Count > 0 ? list.Entries.Count.ToString() : null, Theme.TextMute),
            (FontAwesomeIcon.Boxes, Loc.T("Materiais"), rawMissing > 0 ? rawMissing.ToString() : null, Theme.Warning),
            (FontAwesomeIcon.Gem, Loc.T("Cristais"), crysMissing > 0 ? crysMissing.ToString() : null, Theme.Warning),
            (FontAwesomeIcon.Hammer, Loc.T("Intermediários"), crafts > 0 ? crafts.ToString() : null, Theme.TextMute),
            (FontAwesomeIcon.Database, Loc.T("Inventário"), null, Theme.TextMute),
        };
        var pct = Completion(res);
        var sub = list.Entries.Count == 0 ? Loc.T("Lista vazia") : pct >= 0.999f ? Loc.Pick("Tudo em mãos.", "Everything in hand.") : Loc.Pick($"{pct * 100:0}% dos materiais em mãos", $"{pct * 100:0}% of the materials in hand");
        if (Cover("tabs", Loc.ListName(list.Name), sub, tabs, ref tab))
            filter = string.Empty;

        var wide = DeskWide;
        Desk($"##plan{tab}", () =>
        {
            if (editingName) DrawRename(list);
            switch ((Tab)tab)
            {
                case Tab.Products:
                    DrawProducts(list, res, wide);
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
                    DrawSourcesList();
                    break;
            }
        }, new[] { new Act("add", Loc.T("Adicionar itens"), ButtonKind.Primary, () => plugin.AddItemWindow.IsOpen = true) }, () => DrawInfo(res), () => DrawOptions(list, res, wide));

        DrawDeleteConfirm();
    }

    // ===================== Listas =====================

    // as listas como cartões, com os ícones do que há dentro
    private void DrawListCards()
    {
        var gap = 10 * S;
        var avail = Avail;
        var n = Config.Lists.Count + 1;
        var cols = Math.Max(1, (int)((avail + gap) / (190 * S + gap)));
        var w = cols == 1 ? avail : MathF.Min(260 * S, (avail - gap * (cols - 1)) / cols);
        cols = Math.Max(1, (int)((avail + gap + 1) / (w + gap)));
        var line = ImGui.GetTextLineHeight();
        var icon = 34 * S;
        var h = 12 * S + icon + 8 * S + line + 10 * S + 4 * S + 10 * S;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < n; i++)
        {
            var p = start + new Vector2(i % cols * (w + gap), i / cols * (h + gap));
            var q = p + new Vector2(w, h);
            ImGui.SetCursorScreenPos(p);
            var hit = ImGui.InvisibleButton($"##list{i}", q - p);
            var hovered = ImGui.IsItemHovered();
            if (i == Config.Lists.Count)
            {
                dl.AddRectFilled(p, q, Theme.Surface.Alpha(hovered ? 0.95f : 0.55f).U32(), 8 * S);
                dl.AddRect(p, q, (hovered ? Theme.Accent : Theme.Surface3).U32(), 8 * S);
                var text = Widgets.Ellipsize("+  " + Loc.T("Nova lista"), w - 10 * S);
                dl.AddText((p + q - ImGui.CalcTextSize(text)) / 2, (hovered ? Theme.Text : Theme.TextDim).U32(), text);
                if (hit) NewList();
                break;
            }
            var list = Config.Lists[i];
            var selected = i == Config.SelectedList;
            if (hit)
            {
                Config.SelectedList = i;
                editingName = false;
                Config.Save();
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) ImGui.OpenPopup($"##navctx{i}");
            dl.AddRectFilled(p, q, (hovered ? Theme.Surface3 : Theme.Surface2).Alpha(0.96f).U32(), 8 * S);
            if (selected) dl.AddRect(p, q, Theme.Accent.U32(), 8 * S, ImDrawFlags.None, 2 * S);
            var fit = Math.Max(1, (int)((w - 24 * S + 5 * S) / (icon + 5 * S)));
            var shown = list.Entries.Count > fit ? fit - 1 : list.Entries.Count;
            for (var k = 0; k < shown; k++)
                Art.DrawTile(dl, p + new Vector2(12 * S + k * (icon + 5 * S), 12 * S), icon, new Tile(plugin.GameData.ItemIcon(list.Entries[k].ItemId), ""));
            if (list.Entries.Count > shown) dl.AddText(p + new Vector2(16 * S + shown * (icon + 5 * S), 12 * S + (icon - line) / 2), Theme.TextDim.U32(), $"+{list.Entries.Count - shown}");
            if (list.Entries.Count == 0) dl.AddText(p + new Vector2(12 * S, 12 * S + (icon - line) / 2), Theme.TextMute.U32(), Loc.T("Lista vazia"));
            var done = Completion(GetResult(list));
            var pctText = list.Entries.Count == 0 ? "" : $"{done * 100:0}%";
            var pw = ImGui.CalcTextSize(pctText).X;
            var ty = p.Y + 12 * S + icon + 8 * S;
            dl.AddText(new Vector2(p.X + 12 * S, ty), Theme.Text.U32(), Widgets.Ellipsize(Loc.ListName(list.Name), w - pw - 32 * S));
            dl.AddText(new Vector2(q.X - 12 * S - pw, ty), (done >= 0.999f ? Theme.Success : Theme.TextDim).U32(), pctText);
            Widgets.DrawProgress(dl, new Vector2(p.X + 12 * S, ty + line + 7 * S), new Vector2(w - 24 * S, 4 * S), done, done >= 0.999f ? Theme.Success : Theme.Accent);
            DrawListContextMenu($"##navctx{i}", list);
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, ((n + cols - 1) / cols) * (h + gap) - gap));
    }

    private void DrawListContextMenu(string id, CraftList list)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * S);
        if (ImGui.BeginPopup(id))
        {
            if (ItemRows.MenuItem(FontAwesomeIcon.PencilAlt, Loc.T("Renomear")))
            {
                Config.SelectedList = Config.Lists.IndexOf(list);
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

    private void DrawStats(CalcResult res)
    {
        var kinds = res.Raw.Count(l => !l.Done);
        var crafts = res.Intermediates.Where(l => l.ToCraft > 0).ToList();
        var syntheses = crafts.Sum(l => l.ToCraft / Math.Max(1, plugin.GameData.ProduceYield(l.ItemId)));
        var crystals = res.Crystals.Count(l => !l.Done);
        Facts((32, res.Raw.Sum(l => l.Missing).ToString("N0"), kinds == 0 ? Loc.T("nada faltando") : Loc.Pick("materiais faltando", "materials missing")),
                (112, res.Crystals.Sum(l => l.Missing).ToString("N0"), crystals == 0 ? Loc.T("nada faltando") : Loc.Pick("cristais faltando", "crystals missing")),
                (95, syntheses.ToString("N0"), Loc.Pick("crafts intermediários", "intermediate crafts")));
    }

    // ===================== Painel de ações =====================

    private void DrawInfo(CalcResult res)
    {
        var pct = Completion(res);
        Widgets.FontText(Plugin.Fonts.Huge, $"{pct * 100:0}%", pct >= 0.999f ? Theme.Success : Theme.Text);
        Widgets.Dim(Loc.Pick("dos materiais em mãos", "of the materials in hand"));
        Widgets.Progress(pct, pct >= 0.999f ? Theme.Success : Theme.Accent, -1, 8);
        Gap(4);
        DrawStats(res);
    }

    private void DrawOptions(CraftList list, CalcResult res, bool wide)
    {
        DrawCopyButton(res, Loc.T("Copiar"), Avail);
        var third = (Avail - 12 * S) / 3;
        if (Widgets.Button("optRen", null, Loc.T("Renomear"), ButtonKind.Secondary, third)) StartRename();
        ImGui.SameLine(0, 6 * S);
        if (Widgets.Button("optDup", null, Loc.T("Duplicar"), ButtonKind.Secondary, third)) DuplicateList(list);
        ImGui.SameLine(0, 6 * S);
        if (Widgets.Button("optDel", null, Loc.Pick("Apagar", "Delete"), ButtonKind.Secondary, third)) pendingDelete = list;
        if (!wide) return;
        Gap(8);
        Title(Loc.T("Listas"));
        DrawListCards();
    }

    private void DrawRename(CraftList list)
    {
        Label(Loc.Pick("Nome da lista", "List name"));
        ImGui.SetNextItemWidth(MathF.Min(360 * S, Avail));
        if (focusRename)
        {
            ImGui.SetKeyboardFocusHere();
            focusRename = false;
        }
        if (ImGui.InputText("##rename", ref nameBuffer, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
            FinishRename(list);
        if (ImGui.IsItemDeactivated() && editingName)
            FinishRename(list);
        Gap(8);
    }

    // ===================== Abas =====================

    private void DrawProducts(CraftList list, CalcResult res, bool wide)
    {
        var data = plugin.GameData;
        CraftListEntry? remove = null;
        Shelf("fin", res.Finals.Select(f =>
        {
            var e = f.Entry;
            var lvl = data.RecipeLevel(e.ItemId);
            var sub = f.Remaining == 0 ? Loc.T("Pronto") : f.Have > 0 ? Loc.Pick($"Tenho {f.Have:N0}", $"Have {f.Have:N0}")
                : e.Kind == EntryKind.Workshop ? Loc.T("Workshop da FC") : data.JobsFor(e.ItemId) + (lvl > 0 ? $" {lvl}{new string('★', data.RecipeStars(e.ItemId))}" : "");
            return new Product(data.ItemIcon(e.ItemId), data.ItemName(e.ItemId), sub, e.Quantity, Theme.Rarity(data.ItemRarity(e.ItemId)), f.Remaining == 0,
                f.Have > 0 && f.Remaining > 0 ? (float)f.Have / e.Quantity : null);
        }).ToList(), 9999,
            (i, q) => { res.Finals[i].Entry.Quantity = q; MarkChanged(); },
            i => remove = res.Finals[i].Entry,
            () => plugin.AddItemWindow.IsOpen = true, Loc.T("Adicionar itens"),
            i =>
            {
                var id = res.Finals[i].Entry.ItemId;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) { menuItem = id; ImGui.OpenPopup("##pctx"); }
                if (!ImGui.IsPopupOpen("##pctx")) ItemRows.LocationTooltip(plugin, id);
            }, menuItem == 0 ? null : () => ItemRows.ContextMenu(plugin, "##pctx", menuItem));
        if (remove != null)
        {
            list.Entries.Remove(remove);
            MarkChanged();
        }
        if (wide) { Gap(8); DrawNeeds(list); return; }   // o resumo e as listas ficam no painel ao lado
        if (list.Entries.Count > 0) { Gap(8); Panel("##sum", () => DrawStats(res)); }
        Gap(8);
        Title(Loc.T("Listas"));
        DrawListCards();
    }

    /// <summary>Materiais e cristais que faltam na lista aberta (para a aba Comprar).</summary>
    public (string Name, List<(uint Id, string Name, uint Icon, long Missing)> Items) MissingNow()
    {
        var res = GetResult(CurrentList);
        return (Loc.ListName(CurrentList.Name), res.Raw.Concat(res.Crystals).Where(l => l.Missing > 0)
            .Select(l => (l.ItemId, plugin.GameData.ItemName(l.ItemId), (uint)plugin.GameData.ItemIcon(l.ItemId), l.Missing)).ToList());
    }

    /// <summary>Intermediários de uma lista, com a quantidade usada.</summary>
    public IEnumerable<(uint Id, long Required)> IntermediatesOf(CraftList list) => GetResult(list).Intermediates.Select(l => (l.ItemId, l.Required));

    /// <summary>O que uma lista usa, por tipo: materiais, cristais e intermediários. Também aparece em Fazer tudo e Craftar antes do cálculo.</summary>
    public void DrawNeeds(CraftList list)
    {
        if (list.Entries.Count == 0) return;
        var res = GetResult(list);
        void Block(string id, string title, List<MaterialLine> lines, bool craft)
        {
            if (lines.Count == 0) return;
            var done = lines.Count(l => craft ? l.ToCraft == 0 : l.Done);
            Panel("##need" + id, () =>
            {
                Title($"{title}  {done}/{lines.Count}", Loc.Pick("Quantos você já tem completos, contando o que o plugin já leu do inventário e dos retainers.", "How many you already have complete, counting what the plugin has read from your inventory and retainers."));
                ItemGrid(id, lines.OrderBy(l => craft ? l.ToCraft == 0 : l.Done).ThenByDescending(l => craft ? l.ToCraft : l.Missing).Select(l =>
                {
                    var ok = craft ? l.ToCraft == 0 : l.Done;
                    var name = plugin.GameData.ItemName(l.ItemId);
                    var text = ok ? Loc.T("Pronto") : craft ? Loc.Pick($"craftar {l.ToCraft:N0}", $"craft {l.ToCraft:N0}") : Loc.Pick($"faltam {l.Missing:N0}", $"{l.Missing:N0} missing");
                    return new Tile(plugin.GameData.ItemIcon(l.ItemId), name, text, Loc.Pick($"Tenho {l.Have:N0} de {l.Required:N0}", $"Have {l.Have:N0} of {l.Required:N0}"), Done: ok);
                }).ToList());
            });
        }
        Block("raw", Loc.T("Materiais"), res.Raw, false);
        Block("crys", Loc.T("Cristais"), res.Crystals, false);
        Block("int", Loc.T("Intermediários"), res.Intermediates, true);
    }

    private readonly CraftList other = new();
    private string otherSig = "";

    /// <summary>O mesmo, para produtos que não estão numa lista daqui (os da aba Craftar).</summary>
    public void DrawNeeds(IEnumerable<CraftListEntry> entries, string signature)
    {
        if (otherSig != signature)
        {
            otherSig = signature;
            other.Entries.Clear();
            other.Entries.AddRange(entries);
            cache.Remove(other);
        }
        DrawNeeds(other);
    }

    private uint menuItem;

    private void DrawMaterialTab(List<MaterialLine> lines, RowMode mode, bool allowGrouping,
                                 FontAwesomeIcon emptyIcon, string emptyTitle, string emptyText, Action? extra = null)
    {
        if (lines.Count == 0)
        {
            Widgets.EmptyState(emptyIcon, emptyTitle, emptyText);
            return;
        }

        Panel("##tools", () => DrawTools(lines, mode, allowGrouping, extra));

        var visible = lines.Where(l =>
            (!Config.HideCompleted || (mode == RowMode.Intermediate ? l.ToCraft > 0 : !l.Done)) &&
            (filter.Length == 0 || plugin.GameData.ItemName(l.ItemId).Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();

        if (visible.Count == 0)
        {
            Widgets.EmptyState(filter.Length > 0 ? FontAwesomeIcon.Search : FontAwesomeIcon.CheckCircle,
                filter.Length > 0 ? Loc.T("Nada encontrado") : Loc.T("Tudo certo por aqui"),
                filter.Length > 0 ? Loc.T("Nenhum item corresponde ao filtro.") : Loc.T("Todos os itens desta aba estão completos."));
        }
        else if (allowGrouping && Config.GroupByCategory && filter.Length == 0)
        {
            var groups = visible.GroupBy(l => plugin.GameData.Category(l.ItemId))
                .OrderBy(g => g.Key.Order).ThenBy(g => g.Key.Name);
            foreach (var g in groups)
            {
                var all = lines.Where(l => plugin.GameData.Category(l.ItemId) == g.Key).ToList();
                ItemRows.GroupHeader(g.Key, all.Count(l => l.Done), all.Count);
                ItemRows.Grid(plugin, g.OrderBy(l => l.Done).ThenBy(l => plugin.GameData.ItemName(l.ItemId)), mode);
                Gap(10);
            }
        }
        else
        {
            IEnumerable<MaterialLine> ordered = mode == RowMode.Intermediate
                ? visible.OrderBy(l => l.ToCraft == 0).ThenBy(l => l.Level).ThenBy(l => plugin.GameData.ItemName(l.ItemId))
                : visible.OrderBy(l => l.Done).ThenBy(l => plugin.GameData.ItemName(l.ItemId));
            ItemRows.Grid(plugin, ordered, mode);
        }
    }

    private void DrawTools(List<MaterialLine> lines, RowMode mode, bool allowGrouping, Action? extra)
    {
        Widgets.SearchBox("filter", ref filter, Loc.T("Filtrar por nome..."), MathF.Min(280 * S, Avail));
        var toggleOffset = (ImGui.GetTextLineHeight() + 16 * S - MathF.Max(20 * S, ImGui.GetTextLineHeight()) - 4 * S) / 2;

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
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + toggleOffset);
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

        if (extra != null) Gap(4);
        extra?.Invoke();
    }

    /// <summary>Opções desta aba, mostradas na página de Configurações do plugin.</summary>
    public void DrawSettings()
    {
        Section("##optCard", DrawOptionsCard);
        Section("##calcCard", DrawCalcCard);
    }

    private void DrawOptionsCard()
    {
        Heading(Loc.T("Fontes contadas"), Loc.T("Onde o plugin procura seus itens."));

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

    private void DrawCalcCard()
    {
        Heading(Loc.T("Cálculo"));
        var v = Config.UseIntermediatesFromInventory;
        if (Widgets.Toggle("optInter", Loc.T("Usar intermediários que já tenho"), ref v,
                Loc.T("Se você já tem os lingotes, o plugin não pede o minério deles.")))
        {
            Config.UseIntermediatesFromInventory = v;
            plugin.Inventory.NotifyConfigChanged();
            MarkChanged();
        }
    }

    // um quadro por personagem, com cada fonte num cartão ilustrado
    private void DrawSourcesList()
    {
        var inv = plugin.Inventory;
        if (inv.Characters.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.Database, Loc.T("Nenhum inventário lido ainda"),
                Loc.T("Entre no jogo com um personagem; o inventário é lido automaticamente."));
            return;
        }

        var current = inv.CurrentContentId;
        (ulong Cid, string Key)? removeSource = null;
        ulong? removeChar = null;

        foreach (var (cid, character) in inv.Characters.OrderByDescending(c => c.Key == current).ToList())
        {
            var isCurrent = cid == current;
            Panel($"##char{cid}", () =>
            {
                Title(string.IsNullOrEmpty(character.Name) ? cid.ToString("X") : character.Name);
                ImGui.TextColored(isCurrent ? Theme.Success : Theme.TextMute, isCurrent ? Loc.T("conectado") : Loc.T("em cache"));
                Gap(4);

                var gap = 8 * S;
                var avail = Avail;
                var cols = Math.Max(1, (int)((avail + gap) / (270 * S + gap)));
                var size = new Vector2((avail - gap * (cols - 1)) / cols, 60 * S);
                var start = ImGui.GetCursorScreenPos();
                var n = 0;
                foreach (var (key, source) in character.Sources.OrderBy(s => s.Value.Kind).ThenBy(s => s.Value.Label))
                {
                    if (DrawSource(source, $"{cid}{key}", start + new Vector2(n % cols * (size.X + gap), n / cols * (size.Y + gap)), size))
                        removeSource = (cid, key);
                    n++;
                }
                ImGui.SetCursorScreenPos(start);
                ImGui.Dummy(new Vector2(avail, MathF.Max(0, (n + cols - 1) / cols * (size.Y + gap) - gap)));

                if (isCurrent) return;
                Gap(4);
                if (Widgets.Button($"rmc{cid}", null, Loc.T("Esquecer este personagem"), ButtonKind.Ghost)) removeChar = cid;
            });
        }

        if (removeSource is { } rs)
            inv.RemoveSource(rs.Cid, rs.Key);
        if (removeChar is { } rc)
            inv.RemoveCharacter(rc);
    }

    private static uint SourceArt(SourceKind kind) => kind switch
    {
        SourceKind.Crystals => 112,
        SourceKind.Retainer => 43,
        SourceKind.FcChest => 32,
        _ => 2,
    };

    private static bool DrawSource(SourceInventory source, string id, Vector2 pos, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        var max = pos + size;
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);
        dl.AddRectFilled(pos, max, (hovered ? Theme.Surface3 : Theme.Surface2).U32(), 7 * S);
        var icon = 40 * S;
        Widgets.DrawGameIcon(dl, SourceArt(source.Kind), pos + new Vector2(10 * S), icon, 7, 0.999f);

        var age = DateTime.UtcNow - source.Updated;
        var ageText = age.TotalMinutes < 2 ? Loc.T("agora")
            : age.TotalHours < 1 ? Loc.Pick($"há {(int)age.TotalMinutes} min", $"{(int)age.TotalMinutes} min ago")
            : age.TotalDays < 1 ? Loc.Pick($"há {(int)age.TotalHours} h", $"{(int)age.TotalHours} h ago")
            : Loc.Pick($"há {(int)age.TotalDays} d", $"{(int)age.TotalDays} d ago");
        var line = ImGui.GetTextLineHeight();
        var frame = ImGui.GetFrameHeight();
        var x = pos.X + icon + 22 * S;
        var w = max.X - frame - 8 * S - x;
        dl.AddText(new Vector2(x, pos.Y + size.Y / 2 - line - 1 * S), Theme.Text.U32(), Widgets.Ellipsize(ItemRows.ShortSource(source.Label), w));
        dl.AddText(new Vector2(x, pos.Y + size.Y / 2 + 1 * S), Theme.TextMute.U32(),
            Widgets.Ellipsize($"{source.Items.Count:N0} {Loc.Pick("itens", "items")}, {ageText}", w));

        ImGui.SetCursorScreenPos(new Vector2(max.X - frame - 6 * S, pos.Y + (size.Y - frame) / 2));
        return Widgets.Button($"rms{id}", FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, frame,
            Loc.T("Esquecer esta fonte (ela volta quando você abrir de novo no jogo)"));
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
            Name = Loc.ListName(list.Name) + Loc.T(" (cópia)"),
            Entries = list.Entries.Select(e => new CraftListEntry { ItemId = e.ItemId, Kind = e.Kind, Quantity = e.Quantity }).ToList(),
        };
        Config.Lists.Insert(Config.Lists.IndexOf(list) + 1, copy);
        Config.SelectedList = Config.Lists.IndexOf(copy);
        MarkChanged();
    }

    private void StartRename()
    {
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
            Widgets.FontText(Plugin.Fonts.Title, Loc.T("Apagar lista?"), Theme.Text);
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
            if (Widgets.Button("doDel", null, Loc.T("Apagar"), ButtonKind.Danger, bw))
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

            Widgets.Muted(Loc.T("Faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.ClipboardList, Loc.T("Tudo que falta"), Loc.Pick($"{rawMissing.Count + crysMissing.Count} itens", $"{rawMissing.Count + crysMissing.Count} items"), rawMissing.Count + crysMissing.Count > 0))
                CopyLines(rawMissing.Concat(crysMissing).Select(l => (l.ItemId, l.Missing)), Loc.T("itens faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.Boxes, Loc.T("Só materiais"), Loc.Pick($"{rawMissing.Count} itens", $"{rawMissing.Count} items"), rawMissing.Count > 0))
                CopyLines(rawMissing.Select(l => (l.ItemId, l.Missing)), Loc.T("materiais faltantes"));
            if (CopyMenuItem(FontAwesomeIcon.Gem, Loc.T("Só cristais"), Loc.Pick($"{crysMissing.Count} tipos", $"{crysMissing.Count} types"), crysMissing.Count > 0))
                CopyLines(crysMissing.Select(l => (l.ItemId, l.Missing)), Loc.T("cristais faltantes"));

            ImGui.Dummy(new Vector2(0, 2 * S));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0, 2 * S));
            Widgets.Muted(Loc.T("Para a aba Comprar"));
            if (CopyMenuItem(FontAwesomeIcon.ShoppingCart, Loc.T("Copiar quantidade total de cristais"),
                    Loc.Pick($"{res.Crystals.Sum(l => l.Required):N0} no total", $"{res.Crystals.Sum(l => l.Required):N0} in total"), res.Crystals.Count > 0))
                CopyLines(res.Crystals.Select(l => (l.ItemId, l.Required)), Loc.T("cristais (quantidade total)"));
            if (ImGui.IsItemHovered())
                Widgets.Tooltip(Loc.Pick(
                    "Copia o total de cada cristal que a lista usa, sem descontar o que você já tem.\nNa aba Comprar: cole na página Lista e use \"Importar da lista\" em Cristais.\nEle confere inventário e retainers e compra só o que falta.",
                    "Copies the total of each crystal the list uses, not subtracting what you already have.\nIn the Buy tab: paste into the List page and use \"Import from list\" under Crystals.\nIt checks inventory and retainers and buys only what is missing."));
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    private static float ToggleWidth(string label) => 28 * S + 10 * S + ImGui.CalcTextSize(label).X;

    // aba Cristais: atalhos de cópia logo acima da lista
    private void DrawCrystalCopyBar(CalcResult res)
    {
        ImGui.Dummy(new Vector2(0, 2 * S));
        var totalLabel = Loc.T("Copiar quantidade total de cristais");
        var missLabel = Loc.T("Copiar só o que falta");
        var total = res.Crystals.Sum(l => l.Required);
        if (Widgets.Button("crysTotal", null, totalLabel, ButtonKind.Secondary, 0,
                Loc.Pick($"{total:N0} cristais no total, sem descontar o que você já tem.\nNa aba Comprar: cole na página Lista e use \"Importar da lista\" em Cristais.\nEle confere inventário e retainers e compra só o que falta.", $"{total:N0} crystals in total, not subtracting what you already have.\nIn the Buy tab: paste into the List page and use \"Import from list\" under Crystals.\nIt checks inventory and retainers and buys only what is missing.")))
            CopyLines(res.Crystals.Select(l => (l.ItemId, l.Required)), Loc.T("cristais (quantidade total)"));
        SameLineIf(Widgets.ButtonWidth(null, missLabel), 8 * S);
        var anyMissing = res.Crystals.Any(l => l.Missing > 0);
        if (Widgets.Button("crysMissing", null, missLabel, ButtonKind.Secondary, 0,
                anyMissing ? Loc.T("Desconta o que o Planejar já encontrou no inventário e nos retainers.") : Loc.T("Nenhum cristal faltando."), !anyMissing))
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
        if (Widgets.Button("artisanPre", null, preLabel, ButtonKind.Secondary, 0,
                pre.Count == 0
                    ? Loc.T("Nenhum intermediário para craftar.")
                    : Loc.Pick($"Copia os {pre.Count} intermediários que faltam craftar.\nNo Artisan: Listas de craft > Importar do Teamcraft > cole no campo de pré-crafts (Precrafts).", $"Copies the {pre.Count} intermediates you still need to craft.\nIn Artisan: Crafting lists > Import from Teamcraft > paste into the pre-craft field."),
                pre.Count == 0))
            CopyLines(pre.Select(l => (l.ItemId, l.ToCraft)), Loc.T("intermediários para o Artisan"));

        var finLabel = Loc.T("Produtos finais");
        SameLineIf(Widgets.ButtonWidth(null, finLabel), 8 * S);
        if (Widgets.Button("artisanFinal", null, finLabel, ButtonKind.Secondary, 0,
                finals.Count == 0
                    ? Loc.T("Nenhum produto final de receita faltando (projetos do workshop não entram).")
                    : Loc.T("Opcional: copia os produtos finais que faltam, para o campo de itens finais (Final Items) da mesma importação."),
                finals.Count == 0))
            CopyLines(finals.Select(f => (f.Entry.ItemId, f.Remaining)), Loc.T("produtos finais para o Artisan"));
    }

    private bool CopyMenuItem(FontAwesomeIcon icon, string label, string hint, bool enabled)
    {
        var w = MathF.Max(300 * S, ImGui.CalcTextSize(label).X + ImGui.CalcTextSize(hint).X + 70 * S);
        var h = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##cm{label}", new Vector2(w, h)) && enabled;
        var hovered = ImGui.IsItemHovered() && enabled;
        var dl = ImGui.GetWindowDrawList();
        if (hovered)
            dl.AddRectFilled(pos, pos + new Vector2(w, h), Theme.Surface2.U32(), 6 * S);
        var fg = enabled ? Theme.Text : Theme.TextMute;
        var isz = Widgets.IconSize(icon);
        Widgets.DrawIcon(dl, new Vector2(pos.X + 10 * S, pos.Y + (h - isz.Y) / 2), icon, enabled ? Theme.TextDim : Theme.TextMute);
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
            Title = "Crafting Assistant",
            Content = $"{count} {what} {Loc.Pick("copiados para a área de transferência.", "copied to the clipboard.")}",
            Type = NotificationType.Success,
        });
    }
}
