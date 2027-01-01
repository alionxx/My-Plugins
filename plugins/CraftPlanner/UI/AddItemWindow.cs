using System.Numerics;
using CraftPlanner.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;

namespace CraftPlanner.UI;

public sealed class AddItemWindow : Window, IDisposable
{
    private const int MaxResults = 150;

    private readonly Plugin plugin;
    private string query = string.Empty;
    private string lastQuery = "\0";
    private int kindFilter; // 0 tudo, 1 receitas, 2 workshop
    private int lastKindFilter = -1;
    private int jobMask; // 0 = todos os jobs
    private int lastJobMask = -1;
    private int quantity = 1;
    private bool focusSearch;
    private List<SearchEntry> results = new();
    private uint flashItem;
    private DateTime flashUntil;

    private static float S => Theme.Scale;

    public AddItemWindow(Plugin plugin)
        : base("Adicionar itens###CraftPlannerAdd", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.plugin = plugin;
        Size = new Vector2(680, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 380), MaximumSize = new Vector2(float.MaxValue) };
    }

    public void Dispose() { }

    public override void OnOpen() => focusSearch = true;

    private IDisposable? bodyFont;

    public override void PreDraw()
    {
        // o título segue o idioma; a parte depois de ### é o ID da janela e não pode mudar
        WindowName = $"{Loc.T("Adicionar itens")}###CraftPlannerAdd";
        bodyFont = plugin.PushStyle();
    }

    public override void PostDraw()
    {
        bodyFont?.Dispose();
        bodyFont = null;
        Theme.Pop();
    }

    public override void Draw()
    {
        using var content = Theme.Content();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var pad = new Vector2(22, 18) * S;
        // o cursor inicial já fica abaixo da barra de título; a margem conta a partir dele
        ImGui.SetCursorPos(ImGui.GetCursorPos() + pad);
        if (ImGui.BeginChild("##addInner", ImGui.GetContentRegionAvail() - pad, false, ImGuiWindowFlags.NoScrollbar))
            DrawInner();
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawInner()
    {
        var list = plugin.MainWindow.CurrentList;
        var avail = ImGui.GetContentRegionAvail().X;

        // cabeçalho
        Widgets.FontText(plugin.Fonts.Title, Loc.T("Adicionar itens"), Theme.Text);
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
        var listName = Loc.ListName(list.Name);
        Widgets.Pill(Widgets.PillFit(listName, ImGui.GetContentRegionAvail().X, FontAwesomeIcon.ListUl), Theme.Accent, FontAwesomeIcon.ListUl);
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(listName);
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.TextMute, Loc.T("Busque o produto final: receitas de qualquer job ou projetos do workshop da FC."));
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new Vector2(0, 4 * S));

        // busca
        if (focusSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusSearch = false;
        }
        Widgets.SearchBox("search", ref query, Loc.T("Nome do item, ex.: Shark-class, Ingot, Grade 4..."), avail);
        var enterPressed = ImGui.IsItemFocused() && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

        ImGui.Dummy(new Vector2(0, 2 * S));

        // filtros: tipo
        var kinds = new List<(FontAwesomeIcon, string, string?, Vector4)>
        {
            (FontAwesomeIcon.Boxes, Loc.T("Tudo"), null, Theme.TextDim),
            (FontAwesomeIcon.Hammer, Loc.T("Receitas"), null, Theme.TextDim),
            (FontAwesomeIcon.Ship, Loc.T("Workshop da FC"), null, Theme.TextDim),
        };
        Widgets.Segmented("kind", kinds, ref kindFilter);

        // filtros: jobs (descem para a linha de baixo se não couberem ao lado)
        var iconSz = 26 * S;
        ImGui.SameLine(0, 14 * S);
        if (ImGui.GetContentRegionAvail().X < GameData.JobAbbr.Length * (iconSz + 4 * S))
        {
            ImGui.NewLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - (34 * S - iconSz) / 2);
        }
        var rowY = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(rowY + (34 * S - iconSz) / 2);
        var dl = ImGui.GetWindowDrawList();
        for (var j = 0; j < GameData.JobAbbr.Length; j++)
        {
            var on = (jobMask & (1 << j)) != 0;
            var p = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##job{j}", new Vector2(iconSz)))
                jobMask ^= 1 << j;
            var hov = ImGui.IsItemHovered();
            Widgets.DrawGameIcon(dl, GameData.JobIcon(j), p, iconSz, 6);
            if (!on && jobMask != 0)
                dl.AddRectFilled(p, p + new Vector2(iconSz), Theme.Bg.Alpha(hov ? 0.35f : 0.6f).U32(), 6 * S);
            if (on)
                dl.AddRect(p - new Vector2(2 * S), p + new Vector2(iconSz + 2 * S), Theme.Accent.U32(), 7 * S, ImDrawFlags.None, 2 * S);
            if (hov)
                Widgets.Tooltip(on ? Loc.Pick($"{GameData.JobAbbr[j]} (clique para remover o filtro)", $"{GameData.JobAbbr[j]} (click to remove the filter)") : Loc.Pick($"Filtrar por {GameData.JobAbbr[j]}", $"Filter by {GameData.JobAbbr[j]}"));
            ImGui.SameLine(0, 4 * S);
        }
        ImGui.NewLine();
        ImGui.SetCursorPosY(rowY + 34 * S + 8 * S);

        // quantidade
        ImGui.AlignTextToFramePadding();
        Widgets.Dim(Loc.T("Quantidade"));
        ImGui.SameLine();
        Widgets.Stepper("qty", ref quantity, 1, 9999, 130 * S);
        var shiftHint = Loc.T("Shift + clique muda de 10 em 10");
        ImGui.SameLine(0, 14 * S);
        if (ImGui.GetContentRegionAvail().X >= ImGui.CalcTextSize(shiftHint).X)
        {
            ImGui.AlignTextToFramePadding();
            Widgets.Muted(shiftHint);
        }
        else
        {
            ImGui.NewLine();
        }

        UpdateResults();

        if (enterPressed && results.Count > 0)
            Add(list, results[0]);

        ImGui.Dummy(new Vector2(0, 2 * S));

        // resultados
        var area = ImGui.GetContentRegionAvail();
        if (!ImGui.BeginChild("##results", new Vector2(area.X, MathF.Max(90 * S, area.Y)), false))
        {
            ImGui.EndChild();
            return;
        }

        if (query.Trim().Length < 2)
        {
            Widgets.EmptyState(FontAwesomeIcon.Search, Loc.T("Busque um produto"),
                Loc.T("Digite pelo menos 2 letras. Enter adiciona o primeiro resultado."), plugin);
        }
        else if (results.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.TimesCircle, Loc.T("Nada encontrado"),
                jobMask != 0 || kindFilter != 0 ? Loc.T("Tente remover os filtros de tipo ou job.") : Loc.T("Confira o nome; a busca usa o idioma do jogo."), plugin);
        }
        else
        {
            ImGui.TextColored(Theme.TextMute,
                results.Count >= MaxResults ? Loc.Pick($"Mostrando os {MaxResults} primeiros. Refine a busca.", $"Showing the first {MaxResults}. Refine your search.") : Loc.Pick($"{results.Count} resultado{(results.Count == 1 ? "" : "s")}", $"{results.Count} result{(results.Count == 1 ? "" : "s")}"));
            for (var i = 0; i < results.Count; i++)
            {
                DrawResult(list, results[i], i);
                ImGui.Dummy(new Vector2(0, 1 * S));
            }
        }

        ImGui.EndChild();
    }

    private void DrawResult(CraftList list, SearchEntry e, int index)
    {
        var data = plugin.GameData;
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 54 * S;
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);
        var flashing = flashItem == e.ItemId && DateTime.UtcNow < flashUntil;

        Widgets.DrawCard(dl, pos, max, flashing ? Theme.Success : (e.Kind == EntryKind.Workshop ? Theme.Accent : null), hovered);
        if (flashing)
            dl.AddRectFilled(pos, max, Theme.Success.Alpha(0.08f).U32(), 10 * S);

        var iconSize = 36 * S;
        Widgets.DrawGameIcon(dl, e.Icon, pos + new Vector2(14 * S, (h - iconSize) / 2), iconSize);

        // botão adicionar
        var btnLabel = flashing ? Loc.T("Adicionado") : Loc.T("Adicionar");
        var btnIcon = flashing ? FontAwesomeIcon.Check : FontAwesomeIcon.Plus;
        var bw = Widgets.ButtonWidth(FontAwesomeIcon.Check, Loc.T("Adicionado"));
        ImGui.SetCursorScreenPos(new Vector2(max.X - 12 * S - bw, pos.Y + (h - ImGui.GetFrameHeight()) / 2));
        var add = Widgets.Button($"add{index}", btnIcon, btnLabel, hovered || flashing ? ButtonKind.Primary : ButtonKind.Secondary, bw);

        var right = max.X - 12 * S - bw - 12 * S;
        var existing = list.Entries.FirstOrDefault(x => x.ItemId == e.ItemId && x.Kind == e.Kind);
        if (existing != null)
        {
            var t = Loc.Pick($"na lista: {existing.Quantity}", $"in list: {existing.Quantity}");
            var ps = Widgets.PillSize(t, FontAwesomeIcon.Check);
            right -= ps.X;
            Widgets.DrawPill(dl, new Vector2(right, pos.Y + (h - ps.Y) / 2), t, Theme.Success, FontAwesomeIcon.Check);
            right -= 10 * S;
        }

        var tx = pos.X + 14 * S + iconSize + 14 * S;
        var tw = right - tx - 8 * S;
        dl.AddText(new Vector2(tx, pos.Y + 9 * S), Theme.Rarity(e.Rarity).U32(), Widgets.Ellipsize(e.Name, tw));

        var sy = pos.Y + 29 * S;
        if (e.Kind == EntryKind.Workshop)
        {
            var sz = Widgets.DrawPill(dl, new Vector2(tx, sy - 1 * S), Widgets.PillFit(Loc.T("Workshop da FC"), tw, FontAwesomeIcon.Ship), Theme.Accent, FontAwesomeIcon.Ship);
            var cat = data.Category(e.ItemId).Name;
            dl.AddText(new Vector2(tx + sz.X + 8 * S, sy), Theme.TextMute.U32(), Widgets.Ellipsize(cat, tw - sz.X - 8 * S));
        }
        else
        {
            var x = tx;
            foreach (var j in data.JobIds(e.ItemId).Take(4))
            {
                Widgets.DrawGameIcon(dl, GameData.JobIcon(j), new Vector2(x, sy), 17 * S, 3);
                x += 20 * S;
            }
            var info = $"{Loc.Pick("Nv", "Lv")} {e.Level}{new string('★', e.Stars)}  ·  {e.Job}  ·  {data.Category(e.ItemId).Name}";
            dl.AddText(new Vector2(x + 4 * S, sy), Theme.TextMute.U32(), Widgets.Ellipsize(info, tw - (x - tx) - 4 * S));
        }

        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            add = true;
        var ctxId = $"##actx{index}";
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ctxId);
        ItemRows.ContextMenu(plugin, ctxId, e.ItemId);

        if (add)
            Add(list, e);

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
    }

    private void UpdateResults()
    {
        if (query == lastQuery && kindFilter == lastKindFilter && jobMask == lastJobMask)
            return;
        lastQuery = query;
        lastKindFilter = kindFilter;
        lastJobMask = jobMask;

        var q = query.Trim();
        if (q.Length < 2)
        {
            results = new();
            return;
        }

        var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        results = plugin.GameData.Searchable
            .Where(e => kindFilter == 0 || (kindFilter == 1 && e.Kind == EntryKind.Recipe) || (kindFilter == 2 && e.Kind == EntryKind.Workshop))
            .Where(e => jobMask == 0 || (e.JobMask & jobMask) != 0)
            .Where(e => terms.All(t => e.Name.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.Name.Length)
            .Take(MaxResults)
            .ToList();
    }

    private void Add(CraftList list, SearchEntry entry)
    {
        var existing = list.Entries.FirstOrDefault(e => e.ItemId == entry.ItemId && e.Kind == entry.Kind);
        if (existing != null)
            existing.Quantity = Math.Min(9999, existing.Quantity + quantity);
        else
            list.Entries.Add(new CraftListEntry { ItemId = entry.ItemId, Kind = entry.Kind, Quantity = quantity });

        plugin.MainWindow.MarkChanged();
        flashItem = entry.ItemId;
        flashUntil = DateTime.UtcNow.AddSeconds(1.2);

        Plugin.Notifications.AddNotification(new Notification
        {
            Title = Loc.T("Adicionado à lista"),
            Content = $"{quantity}x {entry.Name}  →  {Loc.ListName(list.Name)}",
            Type = NotificationType.Success,
        });
    }
}
