using System.Numerics;
using CraftPlanner.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace CraftPlanner.Windows;

internal static class UiHelpers
{
    public static readonly Vector4 Red = new(1f, 0.4f, 0.4f, 1f);
    public static readonly Vector4 Green = new(0.4f, 1f, 0.4f, 1f);
    public static readonly Vector4 Grey = new(0.6f, 0.6f, 0.6f, 1f);
    public static readonly Vector4 Yellow = new(1f, 0.85f, 0.3f, 1f);

    public static void Icon(ushort iconId, float size)
    {
        if (iconId == 0)
        {
            ImGui.Dummy(new Vector2(size));
            return;
        }

        var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).GetWrapOrEmpty();
        ImGui.Image(wrap.Handle, new Vector2(size));
    }

    public static void LocationTooltip(Plugin plugin, uint itemId)
    {
        if (!ImGui.IsItemHovered())
            return;

        var locations = plugin.Inventory.Locate(itemId);
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(plugin.GameData.ItemName(itemId));
        ImGui.Separator();
        if (locations.Count == 0)
        {
            ImGui.TextColored(Grey, "Não encontrado em nenhum lugar rastreado.");
        }
        else
        {
            var showChar = plugin.Configuration.AllCharacters;
            foreach (var loc in locations)
                ImGui.TextUnformatted(showChar ? $"{loc.Character} · {loc.Source}: {loc.Quantity}" : $"{loc.Source}: {loc.Quantity}");
        }
        ImGui.EndTooltip();
    }

    public static void MissingCell(long missing)
    {
        if (missing > 0)
            ImGui.TextColored(Red, missing.ToString("N0"));
        else
            ImGui.TextColored(Green, "OK");
    }

    public static void MaterialTable(Plugin plugin, string id, IEnumerable<MaterialLine> lines, bool showCraft)
    {
        var hide = plugin.Configuration.HideCompleted;
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY;
        var columns = showCraft ? 6 : 4;
        if (!ImGui.BeginTable(id, columns, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;

        var scale = ImGui.GetIO().FontGlobalScale;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        if (showCraft)
            ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 70 * scale);
        ImGui.TableSetupColumn("Precisa", ImGuiTableColumnFlags.WidthFixed, 70 * scale);
        ImGui.TableSetupColumn("Tenho", ImGuiTableColumnFlags.WidthFixed, 70 * scale);
        if (showCraft)
            ImGui.TableSetupColumn("Craftar", ImGuiTableColumnFlags.WidthFixed, 70 * scale);
        ImGui.TableSetupColumn("Falta", ImGuiTableColumnFlags.WidthFixed, 70 * scale);
        ImGui.TableHeadersRow();

        var iconSize = ImGui.GetTextLineHeight() + 4;
        foreach (var line in lines)
        {
            if (hide && line.Done)
                continue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Icon(plugin.GameData.ItemIcon(line.ItemId), iconSize);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (line.Done)
                ImGui.TextColored(Grey, plugin.GameData.ItemName(line.ItemId));
            else
                ImGui.TextUnformatted(plugin.GameData.ItemName(line.ItemId));
            LocationTooltip(plugin, line.ItemId);

            if (showCraft)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(plugin.GameData.JobsFor(line.ItemId));
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(line.Required.ToString("N0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(line.Have.ToString("N0"));
            if (showCraft)
            {
                ImGui.TableNextColumn();
                if (line.ToCraft > 0)
                    ImGui.TextColored(Yellow, line.ToCraft.ToString("N0"));
                else
                    ImGui.TextColored(Grey, "-");
            }

            ImGui.TableNextColumn();
            if (showCraft)
            {
                // Para intermediários, "falta" é o que não está no inventário (será craftado).
                if (line.Missing > 0)
                    ImGui.TextColored(Yellow, line.Missing.ToString("N0"));
                else
                    ImGui.TextColored(Green, "OK");
            }
            else
            {
                MissingCell(line.Missing);
            }
        }

        ImGui.EndTable();
    }
}
