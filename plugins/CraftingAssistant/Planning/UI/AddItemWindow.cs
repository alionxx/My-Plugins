using System.Numerics;
using CraftingAssistant.Planning.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;

namespace CraftingAssistant.Planning.UI;

public sealed class AddItemWindow : Window, IDisposable
{
    private const int MaxResults = 150;

    private readonly PlannerModule plugin;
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

    public AddItemWindow(PlannerModule plugin)
        : base(MainWindow.Title("Adicionar itens") + "###CraftingAssistantAdd", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.plugin = plugin;
        Size = new Vector2(680, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 380), MaximumSize = new Vector2(float.MaxValue) };
    }

    public void Dispose() { }

    public override void OnOpen() => focusSearch = true;

    private IDisposable? titleFont;

    public override void PreDraw()
    {
        // o título segue o idioma; a parte depois de ### é o ID da janela e não pode mudar
        WindowName = $"{MainWindow.Title(Loc.T("Adicionar itens"))}###CraftingAssistantAdd";
        titleFont = Plugin.PushStyle();
    }

    public override void PostDraw()
    {
        titleFont?.Dispose();
        titleFont = null;
        Theme.Pop();
    }

    public override void Draw()
    {
        using var style = Plugin.PushContent();
        var pad = new Vector2(20, 14) * S;
        // o cursor inicial já fica abaixo da barra de título; a margem conta a partir dele
        ImGui.SetCursorPos(ImGui.GetCursorPos() + pad);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var visible = ImGui.BeginChild("##addInner", ImGui.GetContentRegionAvail() - pad, false, ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleVar();
        if (visible)
            DrawInner();
        ImGui.EndChild();
    }

    private void DrawInner()
    {
        var list = plugin.View.CurrentList;
        var avail = ImGui.GetContentRegionAvail().X;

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

        ImGui.SameLine(0, 14 * S);
        if (Kit.Avail < GameData.JobAbbr.Length * 34 * S)
            ImGui.NewLine();
        Kit.JobPicker("job", ref jobMask, GameData.JobAbbr, GameData.JobIcon, true);

        // quantidade e lista de destino
        Kit.Gap(2);
        ImGui.AlignTextToFramePadding();
        Widgets.Dim(Loc.T("Quantidade"));
        ImGui.SameLine();
        Widgets.Stepper("qty", ref quantity, 1, 9999, 112 * S);
        Kit.Tip(Loc.T("Shift + clique muda de 10 em 10"));
        var listName = Loc.ListName(list.Name);
        ImGui.SameLine(0, 14 * S);
        ImGui.AlignTextToFramePadding();
        Widgets.Muted(Widgets.Ellipsize(Loc.Pick("na lista ", "to the list ") + listName, Kit.Avail));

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
                Loc.T("Digite pelo menos 2 letras. Enter adiciona o primeiro resultado."));
        }
        else if (results.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.TimesCircle, Loc.T("Nada encontrado"),
                jobMask != 0 || kindFilter != 0 ? Loc.T("Tente remover os filtros de tipo ou job.") : Loc.T("Confira o nome; a busca usa o idioma do jogo."));
        }
        else
        {
            ImGui.TextColored(Theme.TextMute,
                results.Count >= MaxResults ? Loc.Pick($"Mostrando os {MaxResults} primeiros. Refine a busca.", $"Showing the first {MaxResults}. Refine your search.") : Loc.Pick($"{results.Count} resultado{(results.Count == 1 ? "" : "s")}", $"{results.Count} result{(results.Count == 1 ? "" : "s")}"));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
            for (var i = 0; i < results.Count; i++)
                DrawResult(list, results[i], i);
            ImGui.PopStyleVar();
        }

        ImGui.EndChild();
    }

    private void DrawResult(CraftList list, SearchEntry e, int index)
    {
        var data = plugin.GameData;
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 48 * S;
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);
        var flashing = flashItem == e.ItemId && DateTime.UtcNow < flashUntil;

        Widgets.DrawRow(dl, pos, max, hovered);
        var iconSize = 34 * S;
        Widgets.DrawGameIcon(dl, e.Icon, pos + new Vector2(0, (h - iconSize) / 2), iconSize, 4);

        // botão adicionar
        var btnLabel = flashing ? Loc.T("Adicionado") : Loc.T("Adicionar");
        var bw = Widgets.ButtonWidth(null, Loc.T("Adicionado"));
        ImGui.SetCursorScreenPos(new Vector2(max.X - 6 * S - bw, pos.Y + (h - ImGui.GetFrameHeight()) / 2));
        var add = Widgets.Button($"add{index}", null, btnLabel, hovered && !flashing ? ButtonKind.Primary : ButtonKind.Secondary, bw);

        var line = ImGui.GetTextLineHeight();
        var right = max.X - bw - 18 * S;
        var existing = list.Entries.FirstOrDefault(x => x.ItemId == e.ItemId && x.Kind == e.Kind);
        if (existing != null)
        {
            var t = Loc.Pick($"na lista: {existing.Quantity}", $"in list: {existing.Quantity}");
            right -= ImGui.CalcTextSize(t).X;
            dl.AddText(new Vector2(right, pos.Y + (h - line) / 2), Theme.Success.U32(), t);
        }

        var tx = pos.X + iconSize + 12 * S;
        var tw = right - tx - 12 * S;
        dl.AddText(new Vector2(tx, pos.Y + h / 2 - line - 1 * S), Theme.Rarity(e.Rarity).U32(), Widgets.Ellipsize(e.Name, tw));
        var info = (e.Kind == EntryKind.Workshop ? Loc.T("Workshop da FC") : $"{e.Job} {e.Level}{new string('★', e.Stars)}") + ", " + data.Category(e.ItemId).Name;
        dl.AddText(new Vector2(tx, pos.Y + h / 2 + 2 * S), Theme.TextMute.U32(), Widgets.Ellipsize(info, tw));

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

        plugin.View.MarkChanged();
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
