using System.Numerics;
using CraftingAssistant.Planning.Data;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace CraftingAssistant.Planning.UI;

internal enum RowMode
{
    Material,
    Intermediate,
}

/// <summary>Linhas de item (materiais, cristais, intermediários) com tooltip de localização e menu de contexto.</summary>
internal static class ItemRows
{
    private static float S => Theme.Scale;

    /// <summary>Itens como cartões, em uma ou mais colunas.</summary>
    public static void Grid(PlannerModule plugin, IEnumerable<MaterialLine> lines, RowMode mode)
    {
        var gap = 8 * S;
        var avail = ImGui.GetContentRegionAvail().X;
        var cols = Math.Max(1, (int)((avail + gap) / (270 * S + gap)));
        var size = new Vector2((avail - gap * (cols - 1)) / cols, 66 * S);
        var start = ImGui.GetCursorScreenPos();
        var n = 0;
        foreach (var line in lines)
        {
            Draw(plugin, line, mode, start + new Vector2(n % cols * (size.X + gap), n / cols * (size.Y + gap)), size);
            n++;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, MathF.Max(0, (n + cols - 1) / cols * (size.Y + gap) - gap)));
    }

    public static FontAwesomeIcon SourceIcon(SourceKind kind) => kind switch
    {
        SourceKind.Inventory => FontAwesomeIcon.Briefcase,
        SourceKind.Crystals => FontAwesomeIcon.Gem,
        SourceKind.Armory => FontAwesomeIcon.ShieldAlt,
        SourceKind.Saddlebag => FontAwesomeIcon.ShoppingBag,
        SourceKind.Retainer => FontAwesomeIcon.UserTie,
        SourceKind.FcChest => FontAwesomeIcon.Warehouse,
        _ => FontAwesomeIcon.Box,
    };

    public static string ShortSource(string label) =>
        label.StartsWith("Retainer ", StringComparison.Ordinal) ? label["Retainer ".Length..] : Loc.Source(label);

    static void Draw(PlannerModule plugin, MaterialLine line, RowMode mode, Vector2 pos, Vector2 size)
    {
        var data = plugin.GameData;
        var dl = ImGui.GetWindowDrawList();
        var max = pos + size;
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);

        var crafting = mode == RowMode.Intermediate;
        var done = crafting ? line.ToCraft == 0 : line.Done;
        var status = done ? crafting ? Loc.T("Pronto") : Loc.T("Completo")
            : crafting ? Loc.Pick($"Craftar {line.ToCraft:N0}", $"Craft {line.ToCraft:N0}") : Loc.Pick($"Falta {line.Missing:N0}", $"Missing {line.Missing:N0}");
        var statusColor = done ? Theme.Success : crafting ? Theme.Text : Theme.Warning;
        var th = ImGui.GetTextLineHeight();

        dl.AddRectFilled(pos, max, (hovered ? Theme.Surface2 : Theme.Surface).Alpha(done ? 0.6f : 0.96f).U32(), 7 * S);
        var icon = 50 * S;
        Art.DrawTile(dl, pos + new Vector2(8 * S), icon, new Tile(data.ItemIcon(line.ItemId), "", Done: done), hovered);

        // nome em cima; embaixo a barra, a situação e "tenho / preciso"
        var x = pos.X + icon + 18 * S;
        var w = max.X - x - 12 * S;
        dl.AddText(new Vector2(x, pos.Y + 7 * S), (done ? Theme.TextDim : Theme.Rarity(data.ItemRarity(line.ItemId))).U32(), Widgets.Ellipsize(data.ItemName(line.ItemId), w));
        Widgets.DrawProgress(dl, new Vector2(x, pos.Y + 7 * S + th + 5 * S), new Vector2(w, 5 * S), line.Required == 0 ? 1f : (float)line.Have / line.Required, done ? Theme.Success : Theme.Accent);
        var y2 = max.Y - th - 7 * S;
        var counts = $"{line.Have:N0} / {line.Required:N0}";
        var cw = ImGui.CalcTextSize(counts).X;
        dl.AddText(new Vector2(x, y2), statusColor.U32(), Widgets.Ellipsize(status, w - cw - 8 * S));
        dl.AddText(new Vector2(max.X - 12 * S - cw, y2), Theme.TextMute.U32(), counts);

        // interação
        var ctxId = $"##ctx{line.ItemId}{(int)mode}";
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ctxId);
        if (hovered && !ImGui.IsPopupOpen(ctxId))
            LocationTooltip(plugin, line.ItemId, line);
        ContextMenu(plugin, ctxId, line.ItemId);
    }

    public static void LocationTooltip(PlannerModule plugin, uint itemId, MaterialLine? line = null)
    {
        var data = plugin.GameData;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 5) * S);
        ImGui.BeginTooltip();

        Widgets.GameIcon(data.ItemIcon(itemId), 28 * S, 5);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextColored(Theme.Rarity(data.ItemRarity(itemId)), data.ItemName(itemId));
        var cat = data.Category(itemId);
        Widgets.Muted(cat.Name);
        ImGui.EndGroup();

        ImGui.Separator();
        var locs = plugin.Inventory.Locate(itemId);
        if (locs.Count == 0)
        {
            Widgets.Muted(Loc.T("Não encontrado em nenhuma fonte rastreada."));
        }
        else
        {
            var showChar = plugin.Config.AllCharacters;
            var kinds = plugin.Inventory.SourceKinds();
            string LocLabel(string source, string character) => showChar ? $"{Loc.Source(source)}  ({character})" : Loc.Source(source);
            // largura pelo maior nome, senão a dica corta nomes compridos
            var nameW = 34 * S + locs.Max(l => ImGui.CalcTextSize(LocLabel(l.Source, l.Character)).X);
            if (ImGui.BeginTable("##loc", 2, ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("a", ImGuiTableColumnFlags.WidthFixed, nameW);
                ImGui.TableSetupColumn("b", ImGuiTableColumnFlags.WidthFixed, 60 * S);
                foreach (var loc in locs.OrderByDescending(l => l.Quantity))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    Widgets.Icon(SourceIcon(kinds.GetValueOrDefault(loc.Source, SourceKind.Inventory)), Theme.TextDim);
                    ImGui.SameLine();
                    ImGui.TextUnformatted(LocLabel(loc.Source, loc.Character));
                    ImGui.TableNextColumn();
                    var q = loc.Quantity.ToString("N0");
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 60 * S - ImGui.CalcTextSize(q).X);
                    ImGui.TextUnformatted(q);
                }
                ImGui.EndTable();
            }
        }

        if (line != null)
        {
            ImGui.Separator();
            Widgets.Muted($"{Loc.Pick("Precisa", "Needs")} {line.Required:N0}, {Loc.Pick("usando", "using")} {line.Have:N0}" + (line.ToCraft > 0 ? $", {Loc.Pick("craftar", "craft")} {line.ToCraft:N0}" : ""));
        }
        Widgets.Muted(Loc.T("Clique direito para mais opções"));

        ImGui.EndTooltip();
        ImGui.PopStyleVar(2);
    }

    public static unsafe void ContextMenu(PlannerModule plugin, string id, uint itemId)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 4) * S);
        if (ImGui.BeginPopup(id))
        {
            var data = plugin.GameData;
            ImGui.TextColored(Theme.TextDim, data.ItemName(itemId));
            ImGui.Separator();

            if (MenuItem(FontAwesomeIcon.Copy, Loc.T("Copiar nome")))
                ImGui.SetClipboardText(data.ItemName(itemId));

            var recipeId = data.RecipeId(itemId);
            if (recipeId != 0 && MenuItem(FontAwesomeIcon.BookOpen, Loc.T("Abrir no caderno de receitas")))
            {
                var agent = AgentRecipeNote.Instance();
                if (agent != null)
                    agent->OpenRecipeByRecipeId(recipeId);
            }

            if (MenuItem(FontAwesomeIcon.ExternalLinkAlt, Loc.T("Ver no Garland Tools")))
                Util.OpenLink($"https://www.garlandtools.org/db/#item/{itemId}");

            if (MenuItem(FontAwesomeIcon.ExternalLinkAlt, Loc.T("Ver no Universalis (mercado)")))
                Util.OpenLink($"https://universalis.app/market/{itemId}");

            ImGui.EndPopup();
        }
        ImGui.PopStyleVar(2);
    }

    public static bool MenuItem(FontAwesomeIcon icon, string label)
    {
        var start = ImGui.GetCursorScreenPos();
        var clicked = ImGui.Selectable($"      {label}##{label}");
        var h = ImGui.GetItemRectSize().Y;
        Widgets.DrawIconCentered(ImGui.GetWindowDrawList(), start + new Vector2(10 * S, h / 2), icon, Theme.TextDim);
        return clicked;
    }

    /// <summary>Cabeçalho de grupo (categoria) com contador.</summary>
    public static void GroupHeader(ItemCategory cat, int done, int total)
    {
        Widgets.FontText(Plugin.Fonts.Section, cat.Name, Theme.Text);
        Kit.RightText($"{done} {Loc.Pick("de", "of")} {total}", done == total ? Theme.Success : Theme.TextMute);
    }
}
