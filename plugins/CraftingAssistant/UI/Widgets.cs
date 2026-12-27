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

    /// <summary>Rótulo pequeno em caixa alta, para separar seções.</summary>
    public static void Overline(string text)
    {
        ImGui.TextColored(Theme.TextMute, text.ToUpperInvariant());
    }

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

    public static bool Button(string id, FontAwesomeIcon? icon, string? label, ButtonKind kind = ButtonKind.Secondary,
                              float width = 0, string? tooltip = null, bool disabled = false, FontAwesomeIcon? trailing = null)
    {
        var (bg, hover, active, fg) = kind switch
        {
            ButtonKind.Primary => (Theme.Accent, Theme.Accent.Mix(Vector4.One, 0.12f), Theme.AccentDeep, Theme.AccentText),
            ButtonKind.Danger => (Theme.Danger.Alpha(0.14f), Theme.Danger.Alpha(0.26f), Theme.Danger.Alpha(0.36f), Theme.Danger),
            ButtonKind.Ghost => (Vector4.Zero, Theme.Surface2, Theme.Surface3, Theme.TextDim),
            _ => (Theme.Surface2, Theme.Surface3, Theme.Surface3.Mix(Vector4.One, 0.05f), Theme.Text),
        };
        if (disabled)
        {
            bg = bg.Alpha(bg.W * 0.4f);
            hover = bg;
            active = bg;
            fg = fg.Alpha(0.35f);
        }

        var iconSize = icon is { } ic ? IconSize(ic) : Vector2.Zero;
        var labelSize = string.IsNullOrEmpty(label) ? Vector2.Zero : ImGui.CalcTextSize(label);
        var gap = icon != null && !string.IsNullOrEmpty(label) ? 7 * S : 0;
        var pad = ImGui.GetStyle().FramePadding;
        var h = ImGui.GetFrameHeight();
        var trailSize = trailing is { } tr ? IconSize(tr) : Vector2.Zero;
        var content = iconSize.X + gap + labelSize.X + (trailing != null ? 7 * S + trailSize.X : 0);
        var w = width > 0 ? width : MathF.Max(h, content + pad.X * 2.2f);

        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
        var clicked = ImGui.Button($"##{id}", new Vector2(w, h));
        ImGui.PopStyleColor(3);

        var min = ImGui.GetItemRectMin();
        var dl = ImGui.GetWindowDrawList();
        var x = min.X + (w - content) / 2;
        if (icon is { } i)
        {
            DrawIcon(dl, new Vector2(x, min.Y + (h - iconSize.Y) / 2), i, fg);
            x += iconSize.X + gap;
        }
        if (!string.IsNullOrEmpty(label))
            dl.AddText(new Vector2(x, min.Y + (h - labelSize.Y) / 2), fg.U32(), label);
        if (trailing is { } t)
            DrawIcon(dl, new Vector2(x + labelSize.X + 7 * S, min.Y + (h - trailSize.Y) / 2), t, fg);

        if (tooltip != null && ImGui.IsItemHovered())
            Tooltip(tooltip);

        return clicked && !disabled;
    }

    public static float ButtonWidth(FontAwesomeIcon? icon, string? label, FontAwesomeIcon? trailing = null)
    {
        var iconSize = icon is { } ic ? IconSize(ic) : Vector2.Zero;
        var labelSize = string.IsNullOrEmpty(label) ? Vector2.Zero : ImGui.CalcTextSize(label);
        var gap = icon != null && !string.IsNullOrEmpty(label) ? 7 * S : 0;
        var trail = trailing is { } t ? 7 * S + IconSize(t).X : 0;
        return MathF.Max(ImGui.GetFrameHeight(), iconSize.X + gap + labelSize.X + trail + ImGui.GetStyle().FramePadding.X * 2.2f);
    }

    // ---------- Pills, barras, toggle ----------

    public static Vector2 PillSize(string text, FontAwesomeIcon? icon = null)
    {
        var t = ImGui.CalcTextSize(text);
        var iw = icon is { } i ? IconSize(i).X * 0.9f + 5 * S : 0;
        return new Vector2(t.X + iw + 16 * S, t.Y + 4 * S);
    }

    /// <summary>Etiqueta arredondada, com fundo translúcido da própria cor.</summary>
    public static void Pill(string text, Vector4 color, FontAwesomeIcon? icon = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        DrawPill(ImGui.GetWindowDrawList(), pos, text, color, icon);
        ImGui.Dummy(PillSize(text, icon));
    }

    /// <summary>Encurta o texto de uma etiqueta para ela caber na largura.</summary>
    public static string PillFit(string text, float maxWidth, FontAwesomeIcon? icon = null) =>
        Ellipsize(text, maxWidth - PillSize(string.Empty, icon).X);

    public static Vector2 DrawPill(ImDrawListPtr dl, Vector2 pos, string text, Vector4 color, FontAwesomeIcon? icon = null)
    {
        var size = PillSize(text, icon);
        dl.AddRectFilled(pos, pos + size, color.Alpha(0.15f).U32(), size.Y / 2);
        var x = pos.X + 8 * S;
        if (icon is { } i)
        {
            var isz = IconSize(i);
            using (Fonts.Icons.Push())
            {
                var font = ImGui.GetFont();
                dl.AddText(font, ImGui.GetFontSize() * 0.85f, new Vector2(x, pos.Y + (size.Y - isz.Y * 0.85f) / 2), color.U32(), Glyph(i), 0);
            }
            x += isz.X * 0.9f + 5 * S;
        }
        dl.AddText(new Vector2(x, pos.Y + 2 * S), color.U32(), text);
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
        // brilho sutil na metade de cima
        dl.AddRectFilled(pos, pos + new Vector2(w, size.Y * 0.5f), Vector4.One.Alpha(0.10f).U32(), r);
    }

    public static void Progress(float fraction, Vector4 color, float width = -1, float height = 6)
    {
        var w = width < 0 ? ImGui.GetContentRegionAvail().X : width;
        var pos = ImGui.GetCursorScreenPos();
        DrawProgress(ImGui.GetWindowDrawList(), pos, new Vector2(w, height * S), fraction, color);
        ImGui.Dummy(new Vector2(w, height * S));
    }

    /// <summary>Interruptor estilo iOS. Retorna true quando o valor muda.</summary>
    public static bool Toggle(string id, string label, ref bool value, string? description = null)
    {
        var h = 18 * S;
        var w = 32 * S;
        // rótulo encurtado (com "...") se não couber; o texto inteiro aparece na dica
        var full = label;
        label = Ellipsize(label, ImGui.GetContentRegionAvail().X - w - 10 * S);
        if (description == null && label != full) description = full;
        else if (label != full) description = full + "\n\n" + description;
        var labelSize = ImGui.CalcTextSize(label);
        var rowH = MathF.Max(h, labelSize.Y);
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
        dl.AddText(pos + new Vector2(w + 10 * S, (rowH - labelSize.Y) / 2), (value ? Theme.Text : Theme.TextDim).U32(), label);

        if (description != null && hovered)
            Tooltip(description);

        return clicked;
    }

    // ---------- Imagens ----------

    public static void DrawGameIcon(ImDrawListPtr dl, uint iconId, Vector2 pos, float size, float rounding = 6)
    {
        dl.AddRectFilled(pos, pos + new Vector2(size), Theme.Surface3.U32(), rounding * S);
        if (iconId == 0)
            return;
        var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).GetWrapOrEmpty();
        dl.AddImageRounded(wrap.Handle, pos, pos + new Vector2(size), Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding * S);
    }

    public static void GameIcon(uint iconId, float size, float rounding = 6)
    {
        var pos = ImGui.GetCursorScreenPos();
        DrawGameIcon(ImGui.GetWindowDrawList(), iconId, pos, size, rounding);
        ImGui.Dummy(new Vector2(size));
    }

    // ---------- Containers ----------

    /// <summary>Fundo de cartão desenhado atrás de uma área; retorna o retângulo.</summary>
    public static void DrawCard(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4? accent = null, bool hovered = false)
    {
        var r = 10 * S;
        dl.AddRectFilled(min, max, (hovered ? Theme.Surface2 : Theme.Surface).U32(), r);
        dl.AddRect(min, max, Theme.BorderSoft.U32(), r);
        if (accent is { } a)
            dl.AddRectFilled(min + new Vector2(0, r), new Vector2(min.X + 3 * S, max.Y - r), a.U32(), 2 * S);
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

        var circle = 68 * S + 12 * S;
        var block = circle + titleLines.Count * titleH + 6 * S + lines.Count * lineH
                    + (button != null ? 12 * S + ImGui.GetFrameHeight() : 0);
        var showIcon = block <= avail.Y;
        if (!showIcon)
            block -= circle;

        var cx = start.X + avail.X / 2;
        var y = start.Y + MathF.Max(0, (avail.Y - block) / 2);
        if (showIcon)
        {
            var center = new Vector2(cx, y + 34 * S);
            dl.AddCircleFilled(center, 34 * S, Theme.Accent.Alpha(0.10f).U32());
            dl.AddCircleFilled(center, 24 * S, Theme.Accent.Alpha(0.16f).U32());
            DrawIconCentered(dl, center, icon, Theme.Accent);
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
    private static List<string> WrapLines(string text, float maxWidth)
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

    /// <summary>Barra de abas segmentada. Retorna true se a seleção mudou.</summary>
    public static bool Segmented(string id, IReadOnlyList<(FontAwesomeIcon Icon, string Label, string? Badge, Vector4 BadgeColor)> items, ref int selected)
    {
        var changed = false;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var h = 34 * S;
        var x = start.X;
        var widths = new float[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            var (icon, label, badge, _) = items[i];
            var w = IconSize(icon).X + 8 * S + ImGui.CalcTextSize(label).X + 28 * S;
            if (badge != null)
                w += PillSize(badge).X + 6 * S;
            widths[i] = w;
        }

        // janela estreita: só ícones (o nome aparece na dica e o contador vira um ponto)
        var iconOnly = widths.Sum() + 8 * S > ImGui.GetContentRegionAvail().X;
        if (iconOnly)
            for (var i = 0; i < items.Count; i++)
                widths[i] = IconSize(items[i].Icon).X + 30 * S;

        var totalW = widths.Sum() + 8 * S;
        dl.AddRectFilled(start, start + new Vector2(totalW, h), Theme.Surface.U32(), 9 * S);
        dl.AddRect(start, start + new Vector2(totalW, h), Theme.BorderSoft.U32(), 9 * S);

        x += 4 * S;
        for (var i = 0; i < items.Count; i++)
        {
            var (icon, label, badge, badgeColor) = items[i];
            var w = widths[i];
            var min = new Vector2(x, start.Y + 4 * S);
            var max = new Vector2(x + w, start.Y + h - 4 * S);

            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##{id}{i}", max - min) && selected != i)
            {
                selected = i;
                changed = true;
            }
            var hovered = ImGui.IsItemHovered();
            var active = selected == i;

            if (active)
            {
                dl.AddRectFilled(min, max, Theme.Surface3.U32(), 7 * S);
                dl.AddRectFilled(new Vector2(min.X + 12 * S, max.Y - 2 * S), new Vector2(max.X - 12 * S, max.Y), Theme.Accent.U32(), 1 * S);
            }
            else if (hovered)
            {
                dl.AddRectFilled(min, max, Theme.Surface2.U32(), 7 * S);
            }

            var fg = active ? Theme.Text : (hovered ? Theme.Text : Theme.TextDim);
            var iconCol = active ? Theme.Accent : fg;
            var ty = min.Y + (max.Y - min.Y - ImGui.GetTextLineHeight()) / 2;
            var cx = min.X + 14 * S;
            var isz = IconSize(icon);
            if (iconOnly)
            {
                DrawIcon(dl, new Vector2(min.X + (w - isz.X) / 2, min.Y + (max.Y - min.Y - isz.Y) / 2), icon, iconCol);
                if (badge != null)
                    dl.AddCircleFilled(new Vector2(max.X - 6 * S, min.Y + 6 * S), 3.5f * S, badgeColor.U32());
                if (hovered)
                    Tooltip(badge != null ? $"{label} ({badge})" : label);
                x += w;
                continue;
            }
            DrawIcon(dl, new Vector2(cx, min.Y + (max.Y - min.Y - isz.Y) / 2), icon, iconCol);
            cx += isz.X + 8 * S;
            dl.AddText(new Vector2(cx, ty), fg.U32(), label);
            cx += ImGui.CalcTextSize(label).X + 6 * S;
            if (badge != null)
            {
                var ps = PillSize(badge);
                DrawPill(dl, new Vector2(cx, min.Y + (max.Y - min.Y - ps.Y) / 2), badge, badgeColor);
            }

            x += w;
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(totalW, h));
        return changed;
    }

    /// <summary>Campo de busca com lupa e botão de limpar.</summary>
    public static bool SearchBox(string id, ref string text, string hint, float width)
    {
        var s = S;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(32 * s, 7 * s));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Surface);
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
        dl.AddRect(min, max, (active ? Theme.Accent.Alpha(0.7f) : Theme.BorderSoft).U32(), ImGui.GetStyle().FrameRounding);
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

    /// <summary>Seletor numérico com botões - e + arredondados.</summary>
    public static bool Stepper(string id, ref int value, int min = 1, int max = 9999, float width = 0)
    {
        var s = S;
        var h = ImGui.GetFrameHeight();
        var w = width > 0 ? width : 112 * s;
        var changed = false;

        ImGui.PushID(id);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2 * s, 0));
        if (Button("dec", FontAwesomeIcon.Minus, null, ButtonKind.Secondary, h))
        {
            value = Math.Max(min, value - (ImGui.GetIO().KeyShift ? 10 : 1));
            changed = true;
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(w - h * 2 - 4 * s);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Surface);
        var v = value;
        if (ImGui.InputInt("##v", ref v, 0, 0))
        {
            value = Math.Clamp(v, min, max);
            changed = true;
        }
        ImGui.PopStyleColor();
        ImGui.SameLine();
        if (Button("inc", FontAwesomeIcon.Plus, null, ButtonKind.Secondary, h))
        {
            value = Math.Min(max, value + (ImGui.GetIO().KeyShift ? 10 : 1));
            changed = true;
        }
        ImGui.PopStyleVar();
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
