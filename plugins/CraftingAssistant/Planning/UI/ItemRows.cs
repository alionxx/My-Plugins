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

    public static float RowHeight => 56 * S;

    public static void SourceIcon(SourceKind kind, out FontAwesomeIcon icon, out Vector4 color)
    {
        (icon, color) = kind switch
        {
            SourceKind.Inventory => (FontAwesomeIcon.Briefcase, Theme.Info),
            SourceKind.Crystals => (FontAwesomeIcon.Gem, Theme.Teal),
            SourceKind.Armory => (FontAwesomeIcon.ShieldAlt, Theme.Violet),
            SourceKind.Saddlebag => (FontAwesomeIcon.ShoppingBag, Theme.Warning),
            SourceKind.Retainer => (FontAwesomeIcon.UserTie, Theme.Accent),
            SourceKind.FcChest => (FontAwesomeIcon.Warehouse, Theme.Success),
            _ => (FontAwesomeIcon.Box, Theme.TextDim),
        };
    }

    public static string ShortSource(string label) =>
        label.StartsWith("Retainer ", StringComparison.Ordinal) ? label["Retainer ".Length..] : Loc.Source(label);

    public static void Draw(PlannerModule plugin, MaterialLine line, RowMode mode)
    {
        var data = plugin.GameData;
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = RowHeight;
        var max = pos + new Vector2(w, h);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, max);

        // status
        string statusText;
        Vector4 statusColor;
        FontAwesomeIcon statusIcon;
        if (mode == RowMode.Intermediate)
        {
            if (line.ToCraft > 0)
                (statusText, statusColor, statusIcon) = (Loc.Pick($"Craftar {line.ToCraft:N0}", $"Craft {line.ToCraft:N0}"), Theme.Warning, FontAwesomeIcon.Hammer);
            else
                (statusText, statusColor, statusIcon) = (Loc.T("Pronto"), Theme.Success, FontAwesomeIcon.Check);
        }
        else if (line.Done)
        {
            (statusText, statusColor, statusIcon) = (Loc.T("Completo"), Theme.Success, FontAwesomeIcon.Check);
        }
        else
        {
            (statusText, statusColor, statusIcon) = (Loc.Pick($"Falta {line.Missing:N0}", $"Missing {line.Missing:N0}"), line.Have > 0 ? Theme.Warning : Theme.Danger, FontAwesomeIcon.ExclamationCircle);
        }

        Widgets.DrawCard(dl, pos, max, statusColor.Alpha(line.Done && mode == RowMode.Material ? 0.5f : 0.9f), hovered);

        // ícone
        var iconSize = 36 * S;
        Widgets.DrawGameIcon(dl, data.ItemIcon(line.ItemId), pos + new Vector2(16 * S, (h - iconSize) / 2), iconSize);
        if (line.Done && mode == RowMode.Material)
        {
            var c = pos + new Vector2(16 * S + iconSize - 2 * S, (h - iconSize) / 2 + iconSize - 2 * S);
            dl.AddCircleFilled(c, 8 * S, Theme.Success.U32());
            using (Fonts.Icons.Push())
            {
                var g = Widgets.Glyph(FontAwesomeIcon.Check);
                var font = ImGui.GetFont();
                var fs = ImGui.GetFontSize() * 0.6f;
                var gs = ImGui.CalcTextSize(g) * 0.6f;
                dl.AddText(font, fs, c - gs / 2, Theme.AccentText.U32(), g, 0);
            }
        }

        // lado direito: pill + barra (estreito: o status vira só um ícone e a barra encolhe)
        var narrow = w < 560 * S;
        Vector2 pillPos;
        if (narrow)
        {
            var r = 12 * S;
            var c = new Vector2(max.X - 14 * S - r, pos.Y + h / 2);
            dl.AddCircleFilled(c, r, statusColor.Alpha(0.15f).U32());
            Widgets.DrawIconCentered(dl, c, statusIcon, statusColor);
            pillPos = new Vector2(c.X - r, c.Y);
        }
        else
        {
            var pillSize = Widgets.PillSize(statusText, statusIcon);
            pillPos = new Vector2(max.X - 16 * S - pillSize.X, pos.Y + (h - pillSize.Y) / 2);
            Widgets.DrawPill(dl, pillPos, statusText, statusColor, statusIcon);
        }

        var barW = (narrow ? 84 : 120) * S;
        var barX = pillPos.X - 18 * S - barW;
        var counts = $"{line.Have:N0} / {line.Required:N0}";
        var cs = ImGui.CalcTextSize(counts);
        dl.AddText(new Vector2(barX + barW - cs.X, pos.Y + 12 * S), Theme.TextDim.U32(), counts);
        var frac = line.Required == 0 ? 1f : (float)line.Have / line.Required;
        Widgets.DrawProgress(dl, new Vector2(barX, pos.Y + h - 20 * S), new Vector2(barW, 5 * S), frac,
            mode == RowMode.Intermediate ? (line.ToCraft > 0 ? Theme.Warning : Theme.Success) : (line.Done ? Theme.Success : statusColor));

        // nome + subtítulo
        var textX = pos.X + 16 * S + iconSize + 14 * S;
        var textMaxW = MathF.Min(barX, barX + barW - cs.X) - textX - 16 * S;
        var name = Widgets.Ellipsize(data.ItemName(line.ItemId), textMaxW);
        var nameColor = line.Done && mode == RowMode.Material ? Theme.TextDim : Theme.Rarity(data.ItemRarity(line.ItemId));
        dl.AddText(new Vector2(textX, pos.Y + 10 * S), nameColor.U32(), name);

        var subY = pos.Y + 30 * S;
        if (mode == RowMode.Intermediate)
        {
            var x = textX;
            foreach (var job in data.JobIds(line.ItemId).Take(3))
            {
                Widgets.DrawGameIcon(dl, GameData.JobIcon(job), new Vector2(x, subY), 16 * S, 3);
                x += 19 * S;
            }
            var parts = new List<string>();
            var lvl = data.RecipeLevel(line.ItemId);
            if (lvl > 0)
                parts.Add($"{Loc.Pick("Nv", "Lv")} {lvl}{new string('★', data.RecipeStars(line.ItemId))}");
            var jobs = data.JobsFor(line.ItemId);
            if (jobs.Length > 0)
                parts.Add(jobs);
            var yield = data.ProduceYield(line.ItemId);
            if (yield > 1)
                parts.Add($"{Loc.Pick("rende", "yields")} {yield} {Loc.Pick("por craft", "per craft")}");
            dl.AddText(new Vector2(x + 2 * S, subY), Theme.TextMute.U32(), Widgets.Ellipsize(string.Join("  ·  ", parts), textMaxW - (x - textX)));
        }
        else
        {
            var locs = plugin.Inventory.Locate(line.ItemId);
            var sub = locs.Count == 0
                ? Loc.T("Não encontrado no inventário nem nos retainers")
                : string.Join("  ·  ", locs.OrderByDescending(l => l.Quantity).Select(l => $"{ShortSource(l.Source)} {l.Quantity:N0}"));
            dl.AddText(new Vector2(textX, subY), Theme.TextMute.U32(), Widgets.Ellipsize(sub, textMaxW));
        }

        // interação
        var ctxId = $"##ctx{line.ItemId}{(int)mode}";
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ctxId);
        if (hovered && !ImGui.IsPopupOpen(ctxId))
            LocationTooltip(plugin, line.ItemId, line);
        ContextMenu(plugin, ctxId, line.ItemId);

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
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
                    SourceIcon(kinds.GetValueOrDefault(loc.Source, SourceKind.Inventory), out var icon, out var color);
                    Widgets.Icon(icon, color);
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
            Widgets.Muted($"{Loc.Pick("Precisa", "Needs")} {line.Required:N0}  ·  {Loc.Pick("usando", "using")} {line.Have:N0}" + (line.ToCraft > 0 ? $"  ·  {Loc.Pick("craftar", "craft")} {line.ToCraft:N0}" : ""));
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

    /// <summary>Cabeçalho de grupo (categoria) com ícone e contador.</summary>
    public static void GroupHeader(ItemCategory cat, int done, int total)
    {
        ImGui.Dummy(new Vector2(0, 4 * S));
        if (cat.Icon > 0)
        {
            Widgets.GameIcon((uint)cat.Icon, 18 * S, 3);
            ImGui.SameLine();
        }
        ImGui.TextColored(Theme.TextDim, cat.Name.ToUpperInvariant());
        ImGui.SameLine();
        ImGui.TextColored(done == total ? Theme.Success : Theme.TextMute, $"{done}/{total}");
    }
}
