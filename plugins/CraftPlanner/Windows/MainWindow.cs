using System.Numerics;
using System.Text;
using CraftPlanner.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace CraftPlanner.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private CalcResult? result;
    private int resultInventoryVersion = -1;
    private int resultListVersion = -1;
    private int listVersion;

    public MainWindow(Plugin plugin) : base("Craft Planner###CraftPlannerMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 360),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(760, 560);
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

    /// <summary>Chamado sempre que a lista ou opções mudam; salva e força recálculo.</summary>
    public void MarkChanged()
    {
        listVersion++;
        Config.Save();
    }

    private CalcResult GetResult()
    {
        if (result == null || resultInventoryVersion != plugin.Inventory.Version || resultListVersion != listVersion)
        {
            result = CraftCalculator.Calculate(CurrentList, plugin.GameData, plugin.Inventory.BuildTotals(), Config.UseIntermediatesFromInventory);
            resultInventoryVersion = plugin.Inventory.Version;
            resultListVersion = listVersion;
        }
        return result;
    }

    public override void Draw()
    {
        DrawListSelector();
        ImGui.Separator();

        var res = GetResult();
        DrawSummary(res);

        if (!ImGui.BeginTabBar("##tabs"))
            return;

        if (ImGui.BeginTabItem("Lista"))
        {
            DrawEntries(res);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem($"Materiais ({res.Raw.Count(l => !l.Done)} faltando)"))
        {
            DrawCopyButtons(res);
            UiHelpers.MaterialTable(plugin, "##raw", res.Raw, false);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("Cristais"))
        {
            UiHelpers.MaterialTable(plugin, "##crystals", res.Crystals, false);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem($"Intermediários ({res.Intermediates.Count(l => l.ToCraft > 0)} a craftar)"))
        {
            UiHelpers.MaterialTable(plugin, "##inter", res.Intermediates, true);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("Inventário / Opções"))
        {
            DrawOptions();
            ImGui.Separator();
            DrawSources();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawListSelector()
    {
        var list = CurrentList;
        ImGui.SetNextItemWidth(220 * ImGui.GetIO().FontGlobalScale);
        if (ImGui.BeginCombo("##list", list.Name))
        {
            for (var i = 0; i < Config.Lists.Count; i++)
            {
                if (ImGui.Selectable($"{Config.Lists[i].Name}##{i}", i == Config.SelectedList))
                {
                    Config.SelectedList = i;
                    MarkChanged();
                }
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button("Nova"))
        {
            Config.Lists.Add(new CraftList { Name = $"Lista {Config.Lists.Count + 1}" });
            Config.SelectedList = Config.Lists.Count - 1;
            MarkChanged();
        }

        ImGui.SameLine();
        var name = list.Name;
        ImGui.SetNextItemWidth(180 * ImGui.GetIO().FontGlobalScale);
        if (ImGui.InputText("##rename", ref name, 64))
            list.Name = name;
        if (ImGui.IsItemDeactivatedAfterEdit())
            MarkChanged();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Nome da lista");

        ImGui.SameLine();
        var ctrl = ImGui.GetIO().KeyCtrl;
        if (!ctrl)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apagar lista"))
        {
            Config.Lists.RemoveAt(Config.SelectedList);
            Config.SelectedList = Math.Max(0, Config.SelectedList - 1);
            MarkChanged();
        }
        if (!ctrl)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Segure Ctrl para apagar.");

        ImGui.SameLine();
        if (ImGui.Button("+ Adicionar item"))
            plugin.AddItemWindow.IsOpen = true;
    }

    private void DrawSummary(CalcResult res)
    {
        var rawMissing = res.Raw.Sum(l => l.Missing);
        var crystalMissing = res.Crystals.Sum(l => l.Missing);
        var crafts = res.Intermediates.Count(l => l.ToCraft > 0);
        var finalsDone = res.Finals.Count(f => f.Remaining == 0);

        ImGui.TextUnformatted($"Produtos: {finalsDone}/{res.Finals.Count} prontos");
        ImGui.SameLine();
        ImGui.TextColored(UiHelpers.Grey, "|");
        ImGui.SameLine();
        if (rawMissing > 0)
            ImGui.TextColored(UiHelpers.Red, $"Faltam {rawMissing:N0} materiais ({res.Raw.Count(l => !l.Done)} tipos)");
        else
            ImGui.TextColored(UiHelpers.Green, "Todos os materiais base em mãos");
        ImGui.SameLine();
        ImGui.TextColored(UiHelpers.Grey, "|");
        ImGui.SameLine();
        ImGui.TextUnformatted($"Cristais faltando: {crystalMissing:N0}");
        ImGui.SameLine();
        ImGui.TextColored(UiHelpers.Grey, "|");
        ImGui.SameLine();
        ImGui.TextUnformatted($"Crafts intermediários: {crafts}");
    }

    private void DrawEntries(CalcResult res)
    {
        var list = CurrentList;
        if (list.Entries.Count == 0)
        {
            ImGui.TextColored(UiHelpers.Grey, "Lista vazia. Clique em \"+ Adicionar item\" para buscar receitas ou projetos do workshop da FC.");
            return;
        }

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("##entries", 6, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;

        var scale = ImGui.GetIO().FontGlobalScale;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Tipo", ImGuiTableColumnFlags.WidthFixed, 80 * scale);
        ImGui.TableSetupColumn("Qtd", ImGuiTableColumnFlags.WidthFixed, 100 * scale);
        ImGui.TableSetupColumn("Tenho", ImGuiTableColumnFlags.WidthFixed, 60 * scale);
        ImGui.TableSetupColumn("Falta", ImGuiTableColumnFlags.WidthFixed, 60 * scale);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 30 * scale);
        ImGui.TableHeadersRow();

        var iconSize = ImGui.GetTextLineHeight() + 4;
        CraftListEntry? toRemove = null;
        for (var i = 0; i < res.Finals.Count; i++)
        {
            var final = res.Finals[i];
            var entry = final.Entry;
            ImGui.PushID(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            UiHelpers.Icon(plugin.GameData.ItemIcon(entry.ItemId), iconSize);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(plugin.GameData.ItemName(entry.ItemId));
            UiHelpers.LocationTooltip(plugin, entry.ItemId);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Kind == EntryKind.Workshop ? "Workshop" : plugin.GameData.JobsFor(entry.ItemId));

            ImGui.TableNextColumn();
            var qty = entry.Quantity;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputInt("##qty", ref qty))
            {
                entry.Quantity = Math.Clamp(qty, 1, 9999);
                MarkChanged();
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(final.Have.ToString("N0"));

            ImGui.TableNextColumn();
            UiHelpers.MissingCell(final.Remaining);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("X"))
                toRemove = entry;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Remover da lista");

            ImGui.PopID();
        }

        ImGui.EndTable();

        if (toRemove != null)
        {
            list.Entries.Remove(toRemove);
            MarkChanged();
        }
    }

    private void DrawCopyButtons(CalcResult res)
    {
        if (ImGui.Button("Copiar faltantes"))
        {
            var sb = new StringBuilder();
            foreach (var line in res.Raw.Concat(res.Crystals).Where(l => l.Missing > 0))
                sb.AppendLine($"{line.Missing}x {plugin.GameData.ItemName(line.ItemId)}");
            ImGui.SetClipboardText(sb.ToString());
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copia \"quantidade x nome\" de tudo que falta (materiais + cristais).");

        ImGui.SameLine();
        var hide = Config.HideCompleted;
        if (ImGui.Checkbox("Esconder completos", ref hide))
        {
            Config.HideCompleted = hide;
            Config.Save();
        }

        ImGui.SameLine();
        ImGui.TextColored(UiHelpers.Grey, "(passe o mouse no item para ver onde ele está)");
    }

    private void DrawOptions()
    {
        var changed = false;

        var useInter = Config.UseIntermediatesFromInventory;
        if (ImGui.Checkbox("Usar intermediários que já tenho", ref useInter))
        {
            Config.UseIntermediatesFromInventory = useInter;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Ex.: se você já tem os lingotes, não pede o minério deles.");

        var retainers = Config.IncludeRetainers;
        if (ImGui.Checkbox("Contar retainers", ref retainers))
        {
            Config.IncludeRetainers = retainers;
            changed = true;
        }

        ImGui.SameLine();
        var saddle = Config.IncludeSaddlebag;
        if (ImGui.Checkbox("Contar saddlebag", ref saddle))
        {
            Config.IncludeSaddlebag = saddle;
            changed = true;
        }

        ImGui.SameLine();
        var armory = Config.IncludeArmory;
        if (ImGui.Checkbox("Contar armoury", ref armory))
        {
            Config.IncludeArmory = armory;
            changed = true;
        }

        ImGui.SameLine();
        var fc = Config.IncludeFcChest;
        if (ImGui.Checkbox("Contar baú da FC", ref fc))
        {
            Config.IncludeFcChest = fc;
            changed = true;
        }

        var all = Config.AllCharacters;
        if (ImGui.Checkbox("Somar todos os personagens (alts)", ref all))
        {
            Config.AllCharacters = all;
            changed = true;
        }

        if (changed)
        {
            plugin.Inventory.NotifyConfigChanged();
            MarkChanged();
        }

        ImGui.Spacing();
        ImGui.TextWrapped("Retainers, saddlebag e baú da FC só são lidos quando você os abre no jogo. " +
                          "Abra cada retainer uma vez (na bell) para o plugin memorizar o conteúdo; " +
                          "o cache fica salvo entre sessões.");
    }

    private void DrawSources()
    {
        var inv = plugin.Inventory;
        var current = inv.CurrentContentId;
        if (inv.Characters.Count == 0)
        {
            ImGui.TextColored(UiHelpers.Grey, "Nenhum inventário lido ainda.");
            return;
        }

        if (!ImGui.BeginChild("##sources", Vector2.Zero, false))
        {
            ImGui.EndChild();
            return;
        }

        (ulong Cid, string Key)? removeSource = null;
        ulong? removeChar = null;

        foreach (var (cid, character) in inv.Characters.ToList())
        {
            var label = string.IsNullOrEmpty(character.Name) ? cid.ToString("X") : character.Name;
            if (cid == current)
                label += " (atual)";

            if (!ImGui.TreeNodeEx($"{label}###char{cid}", cid == current ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
                continue;

            foreach (var (key, source) in character.Sources.OrderBy(s => s.Value.Kind).ThenBy(s => s.Value.Label))
            {
                var age = DateTime.UtcNow - source.Updated;
                var ageText = age.TotalMinutes < 2 ? "agora" :
                              age.TotalHours < 1 ? $"há {(int)age.TotalMinutes} min" :
                              age.TotalDays < 1 ? $"há {(int)age.TotalHours} h" : $"há {(int)age.TotalDays} dias";

                ImGui.BulletText($"{source.Label}: {source.Items.Count} itens, {source.Items.Values.Sum():N0} unidades — {ageText}");
                ImGui.SameLine();
                if (ImGui.SmallButton($"Esquecer###rm{cid}{key}"))
                    removeSource = (cid, key);
            }

            if (cid != current && ImGui.SmallButton($"Esquecer personagem###rmc{cid}"))
                removeChar = cid;

            ImGui.TreePop();
        }

        ImGui.EndChild();

        if (removeSource is { } rs)
            inv.RemoveSource(rs.Cid, rs.Key);
        if (removeChar is { } rc)
            inv.RemoveCharacter(rc);
    }
}
