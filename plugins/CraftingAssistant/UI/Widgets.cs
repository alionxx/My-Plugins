using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;

namespace CraftingAssistant.UI;

internal enum ButtonKind
{
    Primary,
    Secondary,
    Ghost,
    Danger,
}

/// <summary>Componentes visuais reutilizáveis, desenhados sobre o ImGui.</summary>
internal static class Widgets
{
    private static float S => Theme.Scale;

    // ---------- Texto e ícones ----------

    public static string Glyph(FontAwesomeIcon icon) => icon.ToIconString();

    public static Vector2 IconSize(FontAwesomeIcon icon)
    {
        using (Fonts.Icons.Push())
            return ImGui.CalcTextSize(Glyph(icon));
    }

    public static void Icon(FontAwesomeIcon icon, Vector4 color)
    {
        using (Fonts.Icons.Push())
            ImGui.TextColored(color, Glyph(icon));
    }

    public static void DrawIcon(ImDrawListPtr dl, Vector2 pos, FontAwesomeIcon icon, Vector4 color)
    {
        using (Fonts.Icons.Push())
            dl.AddText(pos, color.U32(), Glyph(icon));
    }

    /// <summary>Desenha o ícone centralizado num ponto.</summary>
    public static void DrawIconCentered(ImDrawListPtr dl, Vector2 center, FontAwesomeIcon icon, Vector4 color)
    {
        using (Fonts.Icons.Push())
        {
            var g = Glyph(icon);
            var size = ImGui.CalcTextSize(g);
            dl.AddText(center - size / 2, color.U32(), g);
        }
    }

    public static void Muted(string text) => ImGui.TextColored(Theme.TextMute, text);

    public static void Dim(string text) => ImGui.TextColored(Theme.TextDim, text);

    public static void FontText(Dalamud.Interface.ManagedFontAtlas.IFontHandle font, string text, Vector4 color)
    {
        using (font.Push())
            ImGui.TextColored(color, text);
    }

    public static Vector2 FontTextSize(Dalamud.Interface.ManagedFontAtlas.IFontHandle font, string text)
    {
        using (font.Push())
            return ImGui.CalcTextSize(text);
    }

    // ---------- Botões ----------

    /// <summary>Botão. Com rótulo ele é só texto; o ícone aparece quando não há rótulo.</summary>
    public static bool Button(string id, FontAwesomeIcon? icon, string? label, ButtonKind kind = ButtonKind.Secondary,
                              float width = 0, string? tooltip = null, bool disabled = false, FontAwesomeIcon? trailing = null, float height = 0)
    {
        var (bg, hover, active, fg) = kind switch
        {
            ButtonKind.Primary => (Theme.Accent, Theme.Accent.Mix(Vector4.One, 0.14f), Theme.AccentDeep, Theme.AccentText),
            ButtonKind.Danger => (Theme.Danger.Alpha(0.16f), Theme.Danger.Alpha(0.28f), Theme.Danger.Alpha(0.38f), Theme.Danger.Mix(Vector4.One, 0.25f)),
            ButtonKind.Ghost => (Vector4.Zero, Theme.Surface3, Theme.Surface3.Mix(Vector4.One, 0.06f), Theme.TextDim),
            _ => (Theme.Surface2, Theme.Surface3, Theme.Surface3.Mix(Vector4.One, 0.06f), Theme.Text),
        };
        if (disabled)
        {
            bg = kind == ButtonKind.Ghost ? bg : Theme.Surface2;
            hover = active = bg;
            fg = Theme.TextMute;
        }

        var hasLabel = !string.IsNullOrEmpty(label);
        var h = height > 0 ? height : ImGui.GetFrameHeight();
        var w = width > 0 ? width : ButtonWidth(icon, label, trailing);

        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
        var clicked = ImGui.Button($"##{id}", new Vector2(w, h));
        ImGui.PopStyleColor(3);
        var hovered = ImGui.IsItemHovered();
        if (hovered && kind == ButtonKind.Ghost && !disabled) fg = Theme.Text;

        var min = ImGui.GetItemRectMin();
        var dl = ImGui.GetWindowDrawList();
        if (hasLabel)
        {
            // botão alto: letra maior também, se couber
            using var big = height > 40 * S && FontTextSize(Plugin.Fonts.Section, label!).X < w - 16 * S ? Plugin.Fonts.Section.Push() : null;
            label = Ellipsize(label!, w - 8 * S);
            var size = ImGui.CalcTextSize(label);
            var trail = trailing is { } tr ? 7 * S + IconSize(tr).X : 0;
            var x = min.X + (w - size.X - trail) / 2;
            dl.AddText(new Vector2(x, min.Y + (h - size.Y) / 2), fg.U32(), label);
            if (trailing is { } t) DrawIconCentered(dl, new Vector2(x + size.X + 7 * S + IconSize(t).X / 2, min.Y + h / 2), t, fg);
        }
        else if (icon is { } i) DrawIconCentered(dl, min + new Vector2(w, h) / 2, i, fg);

        if (tooltip != null && hovered) Tooltip(tooltip);
        return clicked && !disabled;
    }

    public static float ButtonWidth(FontAwesomeIcon? icon, string? label, FontAwesomeIcon? trailing = null)
    {
        if (string.IsNullOrEmpty(label)) return ImGui.GetFrameHeight();
        var trail = trailing is { } t ? 7 * S + IconSize(t).X : 0;
        return ImGui.CalcTextSize(label).X + trail + 28 * S;
    }

    // ---------- Pills, barras, toggle ----------

    public static Vector2 PillSize(string text) => ImGui.CalcTextSize(text) + new Vector2(12, 2) * S;

    /// <summary>Etiqueta pequena, com fundo translúcido da própria cor.</summary>
    public static void Pill(string text, Vector4 color)
    {
        DrawPill(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos(), text, color);
        ImGui.Dummy(PillSize(text));
    }

    /// <summary>Encurta o texto de uma etiqueta para ela caber na largura.</summary>
    public static Vector2 DrawPill(ImDrawListPtr dl, Vector2 pos, string text, Vector4 color)
    {
        var size = PillSize(text);
        dl.AddRectFilled(pos, pos + size, color.Alpha(0.14f).U32(), 3 * S);
        dl.AddText(pos + new Vector2(6, 1) * S, color.U32(), text);
        return size;
    }

    public static void DrawProgress(ImDrawListPtr dl, Vector2 pos, Vector2 size, float fraction, Vector4 color)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        var r = size.Y / 2;
        dl.AddRectFilled(pos, pos + size, Theme.Surface3.U32(), r);
        if (fraction <= 0)
            return;
        var w = MathF.Max(size.Y, size.X * fraction);
        dl.AddRectFilled(pos, pos + new Vector2(w, size.Y), color.U32(), r);
    }

    public static void Progress(float fraction, Vector4 color, float width = -1, float height = 4)
    {
        var w = width < 0 ? ImGui.GetContentRegionAvail().X : width;
        var pos = ImGui.GetCursorScreenPos();
        DrawProgress(ImGui.GetWindowDrawList(), pos, new Vector2(w, height * S), fraction, color);
        ImGui.Dummy(new Vector2(w, height * S));
    }

    /// <summary>Interruptor estilo iOS. Retorna true quando o valor muda.</summary>
    public static bool Toggle(string id, string label, ref bool value, string? description = null)
    {
        var h = 20 * S;
        var w = 36 * S;
        // rótulo encurtado (com "...") se não couber; o texto inteiro aparece na dica
        var full = label;
        label = Ellipsize(label, ImGui.GetContentRegionAvail().X - w - 10 * S);
        if (description == null && label != full) description = full;
        else if (label != full) description = full + "\n\n" + description;
        var labelSize = ImGui.CalcTextSize(label);
        var rowH = MathF.Max(h, labelSize.Y) + 4 * S;
        var pos = ImGui.GetCursorScreenPos();
        var total = new Vector2(w + 10 * S + labelSize.X, rowH);

        var clicked = ImGui.InvisibleButton($"##{id}", total);
        if (clicked)
            value = !value;
        var hovered = ImGui.IsItemHovered();

        var dl = ImGui.GetWindowDrawList();
        var trackMin = pos + new Vector2(0, (rowH - h) / 2);
        var trackCol = value ? Theme.Accent : (hovered ? Theme.Surface3.Mix(Vector4.One, 0.06f) : Theme.Surface3);
        dl.AddRectFilled(trackMin, trackMin + new Vector2(w, h), trackCol.U32(), h / 2);
        var knobX = value ? trackMin.X + w - h / 2 : trackMin.X + h / 2;
        dl.AddCircleFilled(new Vector2(knobX, trackMin.Y + h / 2), h / 2 - 3 * S, (value ? Theme.AccentText : Theme.TextDim).U32());
        dl.AddText(pos + new Vector2(w + 10 * S, (rowH - labelSize.Y) / 2), (hovered || value ? Theme.Text : Theme.TextDim).U32(), label);

        if (description != null && hovered)
            Tooltip(description);

        return clicked;
    }

    // ---------- Imagens ----------

    public static void DrawGameIcon(ImDrawListPtr dl, uint iconId, Vector2 pos, float size, float rounding = 6, float alpha = 1)
    {
        if (alpha >= 1) dl.AddRectFilled(pos, pos + new Vector2(size), Theme.Surface3.U32(), rounding * S);
        if (iconId == 0)
            return;
        var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).GetWrapOrEmpty();
        dl.AddImageRounded(wrap.Handle, pos, pos + new Vector2(size), Vector2.Zero, Vector2.One, Vector4.One.Alpha(alpha).U32(), rounding * S);
    }

    public static void GameIcon(uint iconId, float size, float rounding = 6)
    {
        var pos = ImGui.GetCursorScreenPos();
        DrawGameIcon(ImGui.GetWindowDrawList(), iconId, pos, size, rounding);
        ImGui.Dummy(new Vector2(size));
    }

    // ---------- Containers ----------

    /// <summary>Fundo de uma linha clicável (só aparece com o mouse em cima) e o fio que a separa da próxima.</summary>
    public static void DrawRow(ImDrawListPtr dl, Vector2 min, Vector2 max, bool hovered)
    {
        if (hovered) dl.AddRectFilled(min, max, Vector4.One.Alpha(0.035f).U32(), 4 * S);
        dl.AddLine(new Vector2(min.X, max.Y), max, Theme.Line.U32());
    }

    public static void Tooltip(string text)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 8) * S);
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleVar();
    }

    /// <summary>
    /// Estado vazio centralizado: ícone grande, título, texto (quebra em linhas) e botão opcional, um embaixo do outro.
    /// Sem altura para tudo, o ícone some. Retorna true se o botão foi clicado.
    /// </summary>
    public static bool EmptyState(FontAwesomeIcon icon, string title, string text, string? button = null, float height = 0)
    {
        var avail = ImGui.GetContentRegionAvail();
        if (height > 0)
            avail.Y = height;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var maxW = MathF.Max(80 * S, avail.X - 16 * S);

        List<string> titleLines;
        float titleH;
        using (Plugin.Fonts.Title.Push())
        {
            titleLines = WrapLines(title, maxW);
            titleH = ImGui.GetTextLineHeight();
        }
        var lines = WrapLines(text, maxW);
        var lineH = ImGui.GetTextLineHeight() + 3 * S;

        var circle = 44 * S;
        var block = circle + titleLines.Count * titleH + 6 * S + lines.Count * lineH
                    + (button != null ? 12 * S + ImGui.GetFrameHeight() : 0);
        var showIcon = block <= avail.Y;
        if (!showIcon)
            block -= circle;

        var cx = start.X + avail.X / 2;
        var y = start.Y + MathF.Max(0, (avail.Y - block) / 2);
        if (showIcon)
        {
            using (Fonts.Icons.Push())
            {
                var glyph = Glyph(icon);
                var gs = ImGui.CalcTextSize(glyph) * 1.6f;
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 1.6f, new Vector2(cx - gs.X / 2, y), Theme.TextMute.U32(), glyph, 0);
            }
            y += circle;
        }

        using (Plugin.Fonts.Title.Push())
        {
            foreach (var l in titleLines)
            {
                dl.AddText(new Vector2(cx - ImGui.CalcTextSize(l).X / 2, y), Theme.Text.U32(), l);
                y += titleH;
            }
        }
        y += 6 * S;
        foreach (var l in lines)
        {
            dl.AddText(new Vector2(cx - ImGui.CalcTextSize(l).X / 2, y), Theme.TextDim.U32(), l);
            y += lineH;
        }

        var clicked = false;
        if (button != null)
        {
            var bw = ButtonWidth(FontAwesomeIcon.Plus, button);
            ImGui.SetCursorScreenPos(new Vector2(cx - bw / 2, y + 12 * S));
            clicked = Button("emptyAction", FontAwesomeIcon.Plus, button, ButtonKind.Primary, bw);
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail.X, MathF.Max(avail.Y, block)));
        return clicked;
    }

    /// <summary>Quebra o texto em linhas que cabem na largura, usando a fonte atual.</summary>
    public static List<string> WrapLines(string text, float maxWidth)
    {
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : $"{line} {word}";
            if (line.Length > 0 && ImGui.CalcTextSize(next).X > maxWidth)
            {
                lines.Add(line);
                next = word;
            }
            line = next;
        }
        if (line.Length > 0)
            lines.Add(line);
        return lines;
    }

    public static float SegmentedHeight => 38 * S;

    /// <summary>Escolha entre telas ou filtros: só texto, com fundo na opção atual. Sem espaço, vira ícones com dica.</summary>
    public static bool Segmented(string id, IReadOnlyList<(FontAwesomeIcon Icon, string Label, string? Badge, Vector4 BadgeColor)> items, ref int selected, float width = 0)
    {
        var changed = false;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var h = SegmentedHeight;
        var gap = 3 * S;
        var widths = items.Select(i => ImGui.CalcTextSize(i.Label).X + 34 * S + (i.Badge != null ? ImGui.CalcTextSize(i.Badge).X + 7 * S : 0)).ToArray();
        var iconOnly = widths.Sum() + gap * (items.Count - 1) > (width > 0 ? width : ImGui.GetContentRegionAvail().X);
        if (iconOnly) Array.Fill(widths, MathF.Min(56 * S, ((width > 0 ? width : ImGui.GetContentRegionAvail().X) - gap * (items.Count - 1)) / items.Count));
        if (width > 0) dl.AddRectFilled(start - new Vector2(3 * S), start + new Vector2(widths.Sum() + gap * (items.Count - 1), h) + new Vector2(3 * S), Theme.Bg.Alpha(0.62f).U32(), 8 * S);

        var x = start.X;
        for (var i = 0; i < items.Count; i++)
        {
            var (icon, label, badge, badgeColor) = items[i];
            var min = new Vector2(x, start.Y);
            var max = min + new Vector2(widths[i], h);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##{id}{i}", max - min) && selected != i) { selected = i; changed = true; }
            var hovered = ImGui.IsItemHovered();
            var active = selected == i;
            if (active || hovered) dl.AddRectFilled(min, max, (active ? Theme.Accent : Theme.Surface3).U32(), 6 * S);
            var fg = active ? Theme.AccentText : hovered ? Theme.Text : Theme.TextDim;
            if (iconOnly)
            {
                DrawIconCentered(dl, (min + max) / 2, icon, fg);
                if (badge != null) dl.AddCircleFilled(new Vector2(max.X - 7 * S, min.Y + 7 * S), 3 * S, badgeColor.U32());
                if (hovered) Tooltip(badge != null ? $"{label} ({badge})" : label);
            }
            else
            {
                var ty = min.Y + (h - ImGui.GetTextLineHeight()) / 2;
                dl.AddText(new Vector2(min.X + 17 * S, ty), fg.U32(), label);
                if (badge != null) dl.AddText(new Vector2(min.X + 24 * S + ImGui.CalcTextSize(label).X, ty), (active ? Theme.AccentText : badgeColor).U32(), badge);
            }
            x += widths[i] + gap;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(x - gap - start.X, h));
        return changed;
    }

    /// <summary>Campo de busca com lupa e botão de limpar.</summary>
    public static bool SearchBox(string id, ref string text, string hint, float width)
    {
        var s = S;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(32 * s, ImGui.GetStyle().FramePadding.Y));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Surface2);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Theme.Surface2);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Theme.Surface2);
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputTextWithHint($"##{id}", hint, ref text, 128);
        var active = ImGui.IsItemActive();
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRect(min, max, (active ? Theme.Accent.Alpha(0.7f) : Theme.Line).U32(), ImGui.GetStyle().FrameRounding);
        DrawIconCentered(dl, new Vector2(min.X + 16 * s, (min.Y + max.Y) / 2), FontAwesomeIcon.Search, active ? Theme.Accent : Theme.TextMute);

        if (text.Length > 0)
        {
            var c = new Vector2(max.X - 16 * s, (min.Y + max.Y) / 2);
            var r = 9 * s;
            var hovered = ImGui.IsMouseHoveringRect(c - new Vector2(r), c + new Vector2(r));
            DrawIconCentered(dl, c, FontAwesomeIcon.Times, hovered ? Theme.Text : Theme.TextMute);
            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                text = string.Empty;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Seletor de quantidade numa peça só: menos, número e mais. Shift muda de 10 em 10.</summary>
    public static bool Stepper(string id, ref int value, int min = 1, int max = 9999, float width = 0)
    {
        var h = ImGui.GetFrameHeight();
        var w = width > 0 ? width : 112 * S;
        var changed = false;
        var step = ImGui.GetIO().KeyShift ? 10 : 1;
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();

        ImGui.PushID(id);
        ImGui.BeginGroup();
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Theme.Surface2.U32(), 4 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        if (Button("dec", FontAwesomeIcon.Minus, null, ButtonKind.Ghost, h)) { value = Math.Max(min, value - step); changed = true; }
        ImGui.SameLine();
        var inner = w - h * 2;
        var pad = MathF.Max(2 * S, (inner - ImGui.CalcTextSize(value.ToString()).X) / 2);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(pad, ImGui.GetStyle().FramePadding.Y));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        ImGui.SetNextItemWidth(inner);
        var v = value;
        if (ImGui.InputInt("##v", ref v, 0, 0)) { value = Math.Clamp(v, min, max); changed = true; }
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
        ImGui.SameLine();
        if (Button("inc", FontAwesomeIcon.Plus, null, ButtonKind.Ghost, h)) { value = Math.Min(max, value + step); changed = true; }
        ImGui.PopStyleVar();
        ImGui.EndGroup();
        ImGui.PopID();
        return changed;
    }

    /// <summary>Texto truncado com reticências para caber na largura.</summary>
    public static string Ellipsize(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;
        const string dots = "…";
        if (ImGui.CalcTextSize(dots).X > maxWidth)
            return string.Empty;
        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + dots).X <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }
        return text[..lo] + dots;
    }
}
