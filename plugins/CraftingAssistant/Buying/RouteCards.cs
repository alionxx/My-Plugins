using System.Numerics;
using CraftingAssistant.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static CraftingAssistant.UI.Kit;

namespace CraftingAssistant.Buying;

/// <summary>A rota como cartões: um por parada, na ordem da viagem, com os itens como ícones.</summary>
internal static class RouteCards
{
    static float S => Theme.Scale;

    /// <summary>Um cartão da rota. Body desenha algo a mais embaixo dos itens (as ofertas da compra atual).</summary>
    public sealed record Card(string Id, string Title, string Sub, string Right, List<Entry> Items, bool Names, bool Current = false, bool Done = false, bool Far = false, Action? Body = null);

    /// <summary>Um item da parada: o que comprar, quanto custa e em que pé está.</summary>
    public sealed record Entry(uint Icon, string Name, long Qty, long Cost, ItemStatus Status, string Tip);

    static (string Text, Vector4 Color, FontAwesomeIcon Icon) Look(ItemStatus st) => st switch
    {
        ItemStatus.Done => (Loc.T("Comprado"), Theme.Success, FontAwesomeIcon.Check),
        ItemStatus.Buying => (Loc.T("Comprando"), Theme.Accent, FontAwesomeIcon.ShoppingCart),
        ItemStatus.Skipped => (Loc.T("Pulado"), Theme.Danger, FontAwesomeIcon.Forward),
        _ => (T("Pending", "Pendente"), Theme.TextMute, FontAwesomeIcon.None),
    };

    public static Tile TileOf(Entry e)
    {
        var (text, color, icon) = Look(e.Status);
        return new Tile(e.Icon, e.Name, BuyerView.FmtGil(e.Qty), (e.Status == ItemStatus.Pending ? "" : text + "\n") + e.Tip,
            e.Status is ItemStatus.Buying or ItemStatus.Skipped ? color : null, null, e.Status == ItemStatus.Done, e.Status == ItemStatus.Skipped, icon);
    }

    /// <summary>"8 comprados, 1 pulado, 3 faltam": cada parte com o seu sinal e a sua cor.</summary>
    public static void Summary(IReadOnlyCollection<Entry> items)
    {
        int done = items.Count(e => e.Status == ItemStatus.Done), skipped = items.Count(e => e.Status == ItemStatus.Skipped), left = items.Count - done - skipped;
        var parts = new List<(string Text, Vector4 Color, FontAwesomeIcon Icon)>();
        if (done > 0) parts.Add((T($"{done} bought", done == 1 ? "1 comprado" : $"{done} comprados"), Theme.Success, FontAwesomeIcon.Check));
        if (skipped > 0) parts.Add((T($"{skipped} skipped", skipped == 1 ? "1 pulado" : $"{skipped} pulados"), Theme.Danger, FontAwesomeIcon.Forward));
        if (left > 0) parts.Add((T($"{left} left", left == 1 ? "falta 1" : $"faltam {left}"), Theme.TextDim, FontAwesomeIcon.None));
        for (var i = 0; i < parts.Count; i++)
        {
            var (text, color, icon) = parts[i];
            var iw = icon == FontAwesomeIcon.None ? 0 : 21 * S;
            var size = ImGui.CalcTextSize(text) + new Vector2(iw, 0);
            if (i > 0) SameLineIf(size.X, 12 * S);
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            if (iw > 0) Widgets.DrawIconCentered(dl, p + new Vector2(7 * S, size.Y / 2), icon, color);
            dl.AddText(p + new Vector2(iw, 0), color.U32(), text);
            ImGui.Dummy(size);
        }
    }

    // com nomes: ícone, nome, quantidade e preço, e a situação escrita à direita
    static void Rows(string id, IReadOnlyList<Entry> items)
    {
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var h = MathF.Max(34 * S, line * 2 + 2 * S);
        var gap = 24 * S; var avail = Avail;
        var cols = Math.Max(1, (int)((avail + gap) / (270 * S)));
        var w = (avail - gap * (cols - 1)) / cols;
        var step = h + 6 * S;
        var start = ImGui.GetCursorScreenPos();
        for (var i = 0; i < items.Count; i++)
        {
            var e = items[i];
            var (text, color, icon) = Look(e.Status);
            var p = start + new Vector2(i % cols * (w + gap), i / cols * step);
            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##{id}{e.Icon}{e.Name}", new Vector2(w, h));
            var hovered = ImGui.IsItemHovered();
            var size = 32 * S;
            Art.DrawTile(dl, p + new Vector2(0, (h - size) / 2), size, TileOf(e) with { Qty = "", Done = false, Badge = FontAwesomeIcon.None, Dim = e.Status is ItemStatus.Done or ItemStatus.Skipped }, hovered);
            var x = size + 10 * S;
            dl.AddText(p + new Vector2(x, h / 2 - line), (e.Status is ItemStatus.Done or ItemStatus.Skipped ? Theme.TextDim : Theme.Text).U32(), Widgets.Ellipsize(e.Name, w - x));
            var right = 0f;
            if (e.Status != ItemStatus.Pending)
            {
                right = ImGui.CalcTextSize(text).X + 22 * S;
                dl.AddText(p + new Vector2(w - right + 22 * S, h / 2), color.U32(), text);
                Widgets.DrawIconCentered(dl, p + new Vector2(w - right + 7 * S, h / 2 + line / 2), icon, color);
            }
            dl.AddText(p + new Vector2(x, h / 2), Theme.TextMute.U32(), Widgets.Ellipsize($"{e.Qty:N0}x, {BuyerView.FmtGil(e.Cost)} gil", w - x - right - 6 * S));
            if (hovered) Art.ItemTip(e.Icon, e.Name, (e.Status == ItemStatus.Pending ? "" : text + "\n") + e.Tip);
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, MathF.Max(0, (items.Count + cols - 1) / cols * step - 6 * S)));
    }

    static Vector2 viewMin, viewMax;   // área visível da página: a moldura não pode passar dela

    /// <summary>A parada atual vem primeiro, na largura toda; as outras em grade, com o número da ordem na viagem.</summary>
    public static void Draw(string id, IReadOnlyList<Card> cards, Func<Card, bool> scrollTo)
    {
        viewMin = ImGui.GetWindowPos();
        viewMax = viewMin + ImGui.GetWindowSize();
        var numbered = cards.Select((c, i) => (Card: c, Order: i + 1)).ToList();
        foreach (var (card, order) in numbered.Where(n => n.Card.Current))
        {
            if (scrollTo(card)) ImGui.SetScrollHereY(0.1f);
            Panel($"{id}now", () => DrawCard(card, order));
        }
        var rest = numbered.Where(n => !n.Card.Current).ToList();
        var cols = Math.Max(1, (int)((Avail + 12 * S) / (290 * S)));
        for (int i = 0; i < rest.Count; i += cols)
        {
            var row = rest.Skip(i).Take(cols).Select(n => (1f, (Action)(() => DrawCard(n.Card, n.Order)))).ToList();
            // a última linha mantém a largura das outras
            while (row.Count < cols && rest.Count > cols) row.Add((1f, () => { }));
            Panels($"{id}{i}", 0, row.ToArray());
        }
    }

    static void DrawCard(Card c, int order)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = Avail; var line = ImGui.GetTextLineHeight();
        var r = 15 * S;
        var mark = c.Current ? Theme.Accent : c.Done ? Theme.Success : Theme.Surface3;
        var center = pos + new Vector2(r, r + 2 * S);
        dl.AddCircleFilled(center, r, mark.U32());
        if (c.Done) Widgets.DrawIconCentered(dl, center, FontAwesomeIcon.Check, Theme.Hex(0x0B1A12));
        else
            using (Plugin.Fonts.Section.Push())
            {
                var n = order.ToString();
                dl.AddText(center - ImGui.CalcTextSize(n) / 2, (c.Current ? Theme.AccentText : Theme.Text).U32(), n);
            }
        var x = r * 2 + 12 * S;
        var rw = ImGui.CalcTextSize(c.Right).X;
        float h;
        using (Plugin.Fonts.Section.Push())
        {
            h = ImGui.GetTextLineHeight();
            dl.AddText(pos + new Vector2(x, 0), (c.Current ? Theme.Accent : Theme.Text).U32(), Widgets.Ellipsize(c.Title, w - x - rw - 10 * S));
        }
        dl.AddText(pos + new Vector2(w - rw, (h - line) / 2), Theme.Text.U32(), c.Right);
        dl.AddText(pos + new Vector2(x, h), (c.Far ? Theme.Warning : Theme.TextMute).U32(), Widgets.Ellipsize(c.Sub, w - x));
        ImGui.Dummy(new Vector2(w, MathF.Max(h + line, r * 2 + 4 * S)));
        if (c.Far) Tip(T("Another data center.", "Outro Data Center."));
        Gap(2);
        if (c.Items.Any(e => e.Status != ItemStatus.Pending)) { Summary(c.Items); Gap(4); }
        if (c.Names) Rows("it" + c.Id, c.Items);
        else Art.Mosaic("it" + c.Id, c.Items.Select(TileOf).ToList(), 44);
        c.Body?.Invoke();
        // moldura da parada atual, desenhada por cima do quadro
        if (!c.Current) return;
        var p0 = ImGui.GetWindowPos(); var size = ImGui.GetWindowSize();
        dl.PushClipRect(Vector2.Max(p0, viewMin), Vector2.Min(p0 + size, viewMax), false);
        dl.AddRect(p0 + new Vector2(1), p0 + size - new Vector2(1), Theme.Accent.U32(), 8 * S, ImDrawFlags.None, 2 * S);
        dl.PopClipRect();
    }
}
