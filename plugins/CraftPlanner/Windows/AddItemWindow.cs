using System.Numerics;
using CraftPlanner.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace CraftPlanner.Windows;

public sealed class AddItemWindow : Window, IDisposable
{
    private const int MaxResults = 200;

    private readonly Plugin plugin;
    private string query = string.Empty;
    private string lastQuery = "\0";
    private int filter; // 0 = tudo, 1 = receitas, 2 = workshop
    private int lastFilter = -1;
    private int quantity = 1;
    private List<SearchEntry> results = new();

    public AddItemWindow(Plugin plugin) : base("Adicionar item###CraftPlannerAdd")
    {
        this.plugin = plugin;
        Size = new Vector2(480, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private bool focusSearch;

    public override void OnOpen() => focusSearch = true;

    public void Dispose() { }

    public override void Draw()
    {
        var list = plugin.MainWindow.CurrentList;
        ImGui.TextUnformatted($"Adicionando em: {list.Name}");

        if (focusSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusSearch = false;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "Buscar item (mín. 2 letras)...", ref query, 128);

        ImGui.RadioButton("Tudo", ref filter, 0);
        ImGui.SameLine();
        ImGui.RadioButton("Receitas", ref filter, 1);
        ImGui.SameLine();
        ImGui.RadioButton("Workshop da FC", ref filter, 2);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100 * ImGui.GetIO().FontGlobalScale);
        if (ImGui.InputInt("Qtd", ref quantity))
            quantity = Math.Clamp(quantity, 1, 9999);

        UpdateResults();

        ImGui.Separator();
        if (query.Trim().Length < 2)
        {
            ImGui.TextColored(UiHelpers.Grey, "Digite o nome do produto final.");
            return;
        }

        if (results.Count == 0)
        {
            ImGui.TextColored(UiHelpers.Grey, "Nada encontrado.");
            return;
        }

        if (results.Count >= MaxResults)
            ImGui.TextColored(UiHelpers.Grey, $"Mostrando os primeiros {MaxResults}; refine a busca.");

        if (!ImGui.BeginChild("##results", Vector2.Zero, false))
        {
            ImGui.EndChild();
            return;
        }

        var iconSize = ImGui.GetTextLineHeight() + 4;
        for (var i = 0; i < results.Count; i++)
        {
            var entry = results[i];
            ImGui.PushID(i);
            if (ImGui.Button("+"))
                Add(list, entry);
            ImGui.SameLine();
            UiHelpers.Icon(entry.Icon, iconSize);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(entry.Name);
            ImGui.SameLine();
            ImGui.TextColored(entry.Kind == EntryKind.Workshop ? UiHelpers.Yellow : UiHelpers.Grey, $"[{entry.Job}]");
            ImGui.PopID();
        }

        ImGui.EndChild();
    }

    private void UpdateResults()
    {
        if (query == lastQuery && filter == lastFilter)
            return;
        lastQuery = query;
        lastFilter = filter;

        var q = query.Trim();
        if (q.Length < 2)
        {
            results = new();
            return;
        }

        var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        results = plugin.GameData.Searchable
            .Where(e => filter == 0 || (filter == 1 && e.Kind == EntryKind.Recipe) || (filter == 2 && e.Kind == EntryKind.Workshop))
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
    }
}
