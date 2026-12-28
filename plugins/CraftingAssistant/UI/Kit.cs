using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace CraftingAssistant.UI;

/// <summary>Blocos de tela usados por todas as abas: capa, quadros, prateleira e campos.</summary>
internal static class Kit
{
    static float S => Theme.Scale;

    public static float Avail => ImGui.GetContentRegionAvail().X;
    public static void Gap(float h = 6) => ImGui.Dummy(new Vector2(0, h * S));
    public static void Tip(string text) { if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) Widgets.Tooltip(text); }

    public static string Dur(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";

    // ===================== página =====================
    const float MaxWidth = 1240;   // em telas muito largas o conteúdo fica centralizado

    /// <summary>Área rolável com margens. É o fundo de todas as telas.</summary>
    public static void Page(string id, Action body, Vector2? size = null)
    {
        var avail = size ?? ImGui.GetContentRegionAvail();
        var pad = avail.X < 560 * S ? 14 * S : MathF.Max(24 * S, (avail.X - MaxWidth * S) / 2);
        Padded(id, avail, new Vector2(pad, 18 * S), Vector4.Zero, body);
    }

    static void Padded(string id, Vector2 size, Vector2 pad, Vector4 bg, Action body, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, bg);
        var visible = ImGui.BeginChild(id, size, false, flags | ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        if (visible) body();
        ImGui.EndChild();
    }

    // ===================== capa =====================
    /// <summary>
    /// Topo de cada aba, sobre a pintura: título, uma linha de situação, as telas da aba e, à direita, as ações.
    /// Em pouca largura as ações descem para a linha de baixo.
    /// </summary>
    public static bool Cover(string id, string title, string sub, IReadOnlyList<(FontAwesomeIcon Icon, string Label, string? Badge, Vector4 BadgeColor)> tabs, ref int selected,
                             float actionsWidth = 0, Action? actions = null)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = Avail;
        var small = w < 560 * S;
        var pad = small ? 14 * S : 28 * S;
        var inner = w - pad * 2;
        var y = (small ? 10 : 18) * S;
        var font = small ? Plugin.Fonts.Title : Plugin.Fonts.Hero;
        var beside = actions != null && actionsWidth < inner * 0.6f;
        var room = inner - (beside ? actionsWidth + 20 * S : 0);
        float titleH;
        using (font.Push())
        {
            titleH = ImGui.GetTextLineHeight();
            Art.ShadowText(dl, start + new Vector2(pad, y), Theme.Text, Widgets.Ellipsize(title, room));
        }
        if (beside)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(w - pad - actionsWidth, y + MathF.Max(0, (titleH - ImGui.GetFrameHeight()) / 2)));
            ImGui.BeginGroup(); actions!(); ImGui.EndGroup();
        }
        y += titleH + 3 * S;
        if (sub != "")
        {
            Art.ShadowText(dl, start + new Vector2(pad + (small ? 0 : 2 * S), y), Theme.Text.Alpha(0.82f), Widgets.Ellipsize(sub, room));
            y += ImGui.GetTextLineHeight();
        }
        y += (small ? 8 : 14) * S;
        if (actions != null && !beside)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(pad, y));
            ImGui.BeginGroup(); actions(); ImGui.EndGroup();
            y += ImGui.GetItemRectSize().Y + 8 * S;
        }
        var changed = false;
        if (tabs.Count > 0)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(pad, y));
            changed = Widgets.Segmented(id, tabs, ref selected, inner);
            y += 32 * S;
        }
        ImGui.SetCursorScreenPos(start + new Vector2(0, MathF.Round(y + 4 * S)));
        return changed;
    }

    // ===================== painéis =====================
    static readonly Dictionary<uint, float> PanelHeights = new();

    /// <summary>Quadro com fundo próprio e altura automática.</summary>
    public static void Panel(string id, Action body) => Panels(id, 0, (1, body));

    /// <summary>Quadros lado a lado, todos com a altura do maior; abaixo de 'stackBelow' ficam um sobre o outro.</summary>
    public static void Panels(string id, float stackBelow, params (float Weight, Action Body)[] items)
    {
        var gap = 12 * S;
        var avail = Avail;
        var stack = avail < stackBelow * S;
        var total = items.Sum(i => i.Weight);
        var start = ImGui.GetCursorScreenPos();
        var pad = new Vector2(18, 16) * S;
        var keys = items.Select((_, i) => ImGui.GetID($"{id}{i}{stack}")).ToArray();
        var row = keys.Max(k => PanelHeights.GetValueOrDefault(k, 160 * S));
        float x = 0, y = 0;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        ImGui.BeginGroup();
        ImGui.PopStyleVar();
        for (var i = 0; i < items.Length; i++)
        {
            var w = stack ? avail : (avail - gap * (items.Length - 1)) * items[i].Weight / total;
            var h = stack ? PanelHeights.GetValueOrDefault(keys[i], 160 * S) : row;
            var key = keys[i]; var body = items[i].Body;
            ImGui.SetCursorScreenPos(start + new Vector2(x, y));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * S);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface.Alpha(0.94f));
            // sempre desenhado, mesmo fora da tela: a altura vem do conteúdo
            var visible = ImGui.BeginChild($"{id}{i}", new Vector2(w, h), false, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
            if (visible)
            {
                body();
                PanelHeights[key] = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y);
            }
            ImGui.EndChild();
            if (stack) y += h + gap; else x += w + gap;
        }
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, stack ? y - gap : row));
        Gap(4);
    }

    /// <summary>Aviso curto com ícone; o texto completo fica na dica quando não cabe em duas linhas.</summary>
    public static void Notice(string text, Vector4 color, FontAwesomeIcon icon = FontAwesomeIcon.ExclamationTriangle)
    {
        var p = ImGui.GetCursorScreenPos();
        Widgets.DrawIconCentered(ImGui.GetWindowDrawList(), p + new Vector2(8 * S, ImGui.GetTextLineHeight() / 2), icon, color);
        ImGui.Indent(24 * S);
        Wrap(text, Theme.Text.Mix(color, 0.35f));
        ImGui.Unindent(24 * S);
    }

    /// <summary>Título de painel com um "?" que guarda a explicação.</summary>
    public static void Title(string text, string? help = null)
    {
        Widgets.FontText(Plugin.Fonts.Section, text, Theme.Text);
        if (help == null) { Gap(2); return; }
        var size = Widgets.FontTextSize(Plugin.Fonts.Section, text);
        ImGui.SameLine(0, 6 * S);
        var p = ImGui.GetCursorScreenPos();
        var r = 8 * S;
        var c = p + new Vector2(r, size.Y / 2);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(c - new Vector2(r + 3 * S), c + new Vector2(r + 3 * S));
        var dl = ImGui.GetWindowDrawList();
        dl.AddCircle(c, r, (hovered ? Theme.Text : Theme.TextMute).U32());
        var q = ImGui.CalcTextSize("?");
        dl.AddText(c - q / 2, (hovered ? Theme.Text : Theme.TextMute).U32(), "?");
        ImGui.Dummy(new Vector2(r * 2, size.Y));
        if (hovered) Widgets.Tooltip(help);
        Gap(2);
    }

    /// <summary>Botão que abre uma janelinha com as opções da tela.</summary>
    public static void OptionsButton(string id, Action body, float width = 320, ButtonKind kind = ButtonKind.Secondary)
    {
        if (Widgets.Button(id, null, T("Options", "Opções"), kind)) ImGui.OpenPopup("##" + id + "pop");
        ImGui.SetNextWindowPos(new Vector2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + 4 * S), ImGuiCond.Appearing, new Vector2(1, 0));
        ImGui.SetNextWindowSize(new Vector2(width * S, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14) * S);
        if (ImGui.BeginPopup("##" + id + "pop")) { body(); ImGui.EndPopup(); }
        ImGui.PopStyleVar();
    }

    public static float OptionsWidth => Widgets.ButtonWidth(null, T("Options", "Opções"));

    /// <summary>Medidor grande de andamento, no meio do quadro.</summary>
    public static void BigGauge(float fraction, Vector4 color, string value, string caption)
    {
        var p = ImGui.GetCursorScreenPos();
        var w = Avail;
        var r = MathF.Min(84 * S, w / 2);
        Charts.Gauge(p + new Vector2(w / 2, r), r, fraction, color, value, caption);
        ImGui.Dummy(new Vector2(w, r * 1.9f));
    }

    /// <summary>Números com o ícone do jogo ao lado, em linha (ou em coluna, se não couber).</summary>
    public static void Facts(params (uint Icon, string Value, string Label)[] items)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = Avail;
        var cols = Math.Clamp((int)(w / (138 * S)), 1, items.Length);
        var cw = w / cols;
        var icon = 34 * S;
        var vh = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        var h = vh + ImGui.GetTextLineHeight();
        for (var i = 0; i < items.Length; i++)
        {
            var p = start + new Vector2(cw * (i % cols), (h + 8 * S) * (i / cols));
            Widgets.DrawGameIcon(dl, items[i].Icon, p + new Vector2(0, (h - icon) / 2), icon, 7, 0.999f);
            var room = cw - icon - 16 * S;
            using (Plugin.Fonts.Display.Push()) dl.AddText(p + new Vector2(icon + 10 * S, 0), Theme.Text.U32(), Widgets.Ellipsize(items[i].Value, room));
            dl.AddText(p + new Vector2(icon + 10 * S, vh - 1 * S), Theme.TextDim.U32(), Widgets.Ellipsize(items[i].Label, room));
        }
        ImGui.Dummy(new Vector2(w, (h + 8 * S) * ((items.Length + cols - 1) / cols)));
    }

    /// <summary>Linha de um retainer com barra; verdadeiro quando pediu para esquecer.</summary>
    public static bool RetainerRow(string id, string name, string detail, float fraction, string forgetTip)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var w = Avail;
        var frame = ImGui.GetFrameHeight(); var line = ImGui.GetTextLineHeight();
        var icon = 34 * S;
        Widgets.DrawGameIcon(dl, 43, p, icon, 7, 0.999f);
        var x = icon + 12 * S;
        var room = w - x - frame - 10 * S;
        dl.AddText(p + new Vector2(x, 0), Theme.Text.U32(), Widgets.Ellipsize(name, room * 0.5f));
        detail = Widgets.Ellipsize(detail, room * 0.5f);
        dl.AddText(p + new Vector2(x + room - ImGui.CalcTextSize(detail).X, 0), Theme.TextMute.U32(), detail);
        Widgets.DrawProgress(dl, p + new Vector2(x, line + 7 * S), new Vector2(room, 6 * S), fraction, Theme.Accent);
        ImGui.SetCursorScreenPos(p + new Vector2(w - frame, (icon - frame) / 2));
        var forget = Widgets.Button("fr" + id, FontAwesomeIcon.TrashAlt, null, ButtonKind.Ghost, frame, forgetTip);
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(w, icon + 2 * S));
        return forget;
    }

    // ===================== prateleira =====================
    /// <summary>Um produto da prateleira.</summary>
    public readonly record struct Product(uint Icon, string Name, string Sub, int Qty, Vector4? Color = null, bool Done = false, float? Progress = null);

    /// <summary>Produtos como cartões com ícone grande e quantidade; o último cartão adiciona mais um.</summary>
    public static void Shelf(string id, IReadOnlyList<Product> items, int max, Action<int, int> setQty, Action<int> remove, Action add, string addLabel, Action<int>? hover = null, Action? popups = null)
    {
        var gap = 10 * S;
        var avail = Avail;
        var cols = Math.Max(1, (int)((avail + gap) / (148 * S + gap)));
        var cw = MathF.Min(176 * S, (avail - gap * (cols - 1)) / cols);
        cols = Math.Max(1, (int)((avail + gap + 1) / (cw + gap)));
        var line = ImGui.GetTextLineHeight();
        var frame = ImGui.GetFrameHeight();
        var icon = 64 * S;
        var h = 14 * S + icon + 8 * S + line * 3 + 8 * S + frame + 12 * S;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i <= items.Count; i++)
        {
            var p = start + new Vector2(i % cols * (cw + gap), i / cols * (h + gap));
            var q = p + new Vector2(cw, h);
            ImGui.PushID($"{id}{i}");
            var over = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(p, q);
            if (i == items.Count)
            {
                ImGui.SetCursorScreenPos(p);
                if (ImGui.InvisibleButton("##add", q - p)) add();
                var hot = ImGui.IsItemHovered();
                dl.AddRectFilled(p, q, Theme.Surface.Alpha(hot ? 0.95f : 0.55f).U32(), 8 * S);
                dl.AddRect(p, q, (hot ? Theme.Accent : Theme.Surface3.Mix(Vector4.One, 0.08f)).U32(), 8 * S, ImDrawFlags.None, 1.5f * S);
                var c = new Vector2((p.X + q.X) / 2, p.Y + 14 * S + icon / 2 + 10 * S);
                var fg = (hot ? Theme.Accent : Theme.TextDim).U32();
                dl.AddRectFilled(c - new Vector2(16, 1.5f) * S, c + new Vector2(16, 1.5f) * S, fg);
                dl.AddRectFilled(c - new Vector2(1.5f, 16) * S, c + new Vector2(1.5f, 16) * S, fg);
                var label = Widgets.Ellipsize(addLabel, cw - 12 * S);
                dl.AddText(new Vector2(c.X - ImGui.CalcTextSize(label).X / 2, c.Y + icon / 2 + 6 * S), (hot ? Theme.Text : Theme.TextDim).U32(), label);
                ImGui.PopID();
                continue;
            }
            var it = items[i];
            dl.AddRectFilled(p, q, (over ? Theme.Surface2 : Theme.Surface).Alpha(0.96f).U32(), 8 * S);
            Art.DrawTile(dl, p + new Vector2((cw - icon) / 2, 14 * S), icon, new Tile(it.Icon, it.Name, Done: it.Done, Bar: it.Progress));
            var names = Widgets.WrapLines(it.Name, cw - 16 * S);
            var y = p.Y + 14 * S + icon + 8 * S;
            for (var k = 0; k < Math.Min(2, names.Count); k++)
            {
                var text = Widgets.Ellipsize(k == 1 && names.Count > 2 ? names[k] + " " + names[2] : names[k], cw - 16 * S);
                dl.AddText(new Vector2(p.X + (cw - ImGui.CalcTextSize(text).X) / 2, y + line * k), (it.Color ?? Theme.Text).U32(), text);
            }
            var sub = Widgets.Ellipsize(it.Sub, cw - 12 * S);
            dl.AddText(new Vector2(p.X + (cw - ImGui.CalcTextSize(sub).X) / 2, y + line * Math.Min(2, names.Count) + 2 * S), (it.Done ? Theme.Success : Theme.TextMute).U32(), sub);

            var step = MathF.Min(cw - 24 * S, 120 * S);
            ImGui.SetCursorScreenPos(new Vector2(p.X + (cw - step) / 2, q.Y - 12 * S - frame));
            var qty = it.Qty;
            if (Widgets.Stepper("q", ref qty, 1, max, step)) setQty(i, qty);
            ImGui.SetCursorScreenPos(new Vector2(q.X - frame - 3 * S, p.Y + 3 * S));
            if (over && Widgets.Button("rm", FontAwesomeIcon.Times, null, ButtonKind.Ghost, frame, T("Remove from the list", "Remover da lista"))) remove(i);
            ImGui.PopID();
            if (over && ImGui.GetMousePos().Y < y + line * 2 && ImGui.GetMousePos().X < q.X - frame - 3 * S) hover?.Invoke(i);   // fora do PushID: o menu de contexto é um só
        }
        popups?.Invoke();
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, (items.Count / cols + 1) * (h + gap) - gap));
    }

    // ===================== seções =====================
    /// <summary>Bloco de opções das Configurações.</summary>
    public static void Section(string id, Action body) => Panel(id, body);

    public static void Heading(string title, string? sub = null)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemSpacing + new Vector2(0, (sub == null ? 4 : 0) * S));
        Widgets.FontText(Plugin.Fonts.Section, title, Theme.Text);
        ImGui.PopStyleVar();
        if (sub != null) Wrap(sub, Theme.TextMute);
    }

    /// <summary>Rótulo de um grupo de opções.</summary>
    public static void Label(string text) => Wrap(text, Theme.TextDim);

    /// <summary>Texto encostado à direita, na linha do item anterior; desce de linha se não couber.</summary>
    public static void RightText(string text, Vector4 color)
    {
        var w = ImGui.CalcTextSize(text).X;
        ImGui.SameLine(0, 12 * S);
        if (Avail >= w) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Avail - w);
        else ImGui.NewLine();
        ImGui.TextColored(color, text);
    }

    static readonly Dictionary<uint, bool> Folds = new();

    /// <summary>Linha que abre e fecha um detalhe.</summary>
    public static bool Fold(string label, string id, bool open = false)
    {
        var key = ImGui.GetID(id);
        if (!Folds.TryGetValue(key, out var on)) Folds[key] = on = open;
        var pos = ImGui.GetCursorScreenPos();
        var h = ImGui.GetTextLineHeight() + 6 * S;
        if (ImGui.InvisibleButton("##fold" + id, new Vector2(MathF.Min(Avail, ImGui.CalcTextSize(label).X + 22 * S), h))) Folds[key] = on = !on;
        var col = ImGui.IsItemHovered() ? Theme.Text : Theme.TextDim;
        var dl = ImGui.GetWindowDrawList();
        Widgets.DrawIconCentered(dl, pos + new Vector2(6 * S, h / 2), on ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight, col);
        dl.AddText(pos + new Vector2(20 * S, 3 * S), col.U32(), label);
        return on;
    }

    // ===================== campos =====================
    /// <summary>Campo com o rótulo à esquerda, alinhado com os outros; em pouco espaço o rótulo vai para cima.</summary>
    public static bool Labeled(string label, float width, Func<string, bool> item, string? tip = null)
    {
        var avail = Avail;
        var column = 330 * S;
        var id = "##" + label;
        if (avail < column + width)
        {
            Wrap(label, Theme.TextDim);
            if (tip != null) Tip(tip);
            ImGui.SetNextItemWidth(Math.Min(MathF.Max(width, 220 * S), avail));
        }
        else
        {
            var x = ImGui.GetCursorPosX();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Widgets.Ellipsize(label, column - 12 * S));
            Tip(tip ?? label);
            ImGui.SameLine();
            ImGui.SetCursorPosX(x + column);
            ImGui.SetNextItemWidth(width);
        }
        var changed = item(id);
        if (tip != null) Tip(tip);
        return changed;
    }

    public static bool IntField(string label, ref int v, int step, int stepFast, float width, string? tip = null)
    {
        int tmp = v;
        var changed = Labeled(label, width, id => ImGui.InputInt(id, ref tmp, step, stepFast), tip);
        if (changed) v = Math.Max(0, tmp);
        return changed;
    }

    /// <summary>SameLine só se o próximo item couber na mesma linha; senão desce.</summary>
    public static void SameLineIf(float nextWidth, float spacing = -1)
    {
        var sp = spacing < 0 ? ImGui.GetStyle().ItemSpacing.X : spacing;
        ImGui.SameLine(0, sp);
        if (ImGui.GetContentRegionAvail().X < nextWidth) ImGui.NewLine();
    }

    /// <summary>Texto que quebra na largura disponível.</summary>
    public static void Wrap(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>Ícones dos jobs para ligar e desligar. Com 'emptyIsAll', nenhum marcado vale como todos.</summary>
    public static bool JobPicker(string id, ref int mask, string[] names, Func<int, uint> icon, bool emptyIsAll, float side = 30)
    {
        var size = side * S;
        var changed = false;
        var dl = ImGui.GetWindowDrawList();
        for (var j = 0; j < names.Length; j++)
        {
            if (j > 0) SameLineIf(size, 4 * S);
            var on = (mask >> j & 1) != 0;
            var p = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{j}", new Vector2(size))) { mask ^= 1 << j; changed = true; }
            var hovered = ImGui.IsItemHovered();
            if (on || hovered) dl.AddRectFilled(p, p + new Vector2(size), (on ? Theme.Accent.Alpha(0.22f) : Theme.Surface2).U32(), 4 * S);
            if (on) dl.AddRect(p, p + new Vector2(size), Theme.Accent.U32(), 4 * S);
            var inner = size * 0.8f;
            Widgets.DrawGameIcon(dl, icon(j), p + new Vector2((size - inner) / 2), inner, 3, on || (emptyIsAll && mask == 0) || hovered ? 1f : 0.4f);
            if (hovered) Widgets.Tooltip(names[j]);
        }
        return changed;
    }
}
