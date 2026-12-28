using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace CraftingAssistant.UI;

/// <summary>Uma venda (ou outro ponto) no gráfico de preço.</summary>
internal readonly record struct Dot(DateTime Time, double Value, int Units);

/// <summary>Uma barra com ícone. Tip aparece com o mouse em cima.</summary>
internal readonly record struct Bar(uint Icon, string Name, double Value, string Text, string Tip = "", Vector4? Color = null, string Note = "");

/// <summary>Gráficos desenhados direto no ImGui.</summary>
internal static class Charts
{
    static float S => Theme.Scale;

    static string Short(double v) => Math.Abs(v) >= 1_000_000 ? $"{v / 1_000_000:0.##}M" : Math.Abs(v) >= 1000 ? $"{v / 1000:0.#}k" : $"{v:0}";

    /// <summary>Medidor em arco (270 graus) com o número no meio.</summary>
    public static void Gauge(Vector2 center, float radius, float fraction, Vector4 color, string value, string caption)
    {
        var dl = ImGui.GetWindowDrawList();
        const float from = MathF.PI * 0.75f, sweep = MathF.PI * 1.5f;
        var thick = radius * 0.17f;
        dl.PathArcTo(center, radius - thick / 2, from, from + sweep, 48);
        dl.PathStroke(Theme.Surface3.U32(), ImDrawFlags.None, thick);
        fraction = Math.Clamp(fraction, 0, 1);
        if (fraction > 0.005f)
        {
            dl.PathArcTo(center, radius - thick / 2, from, from + sweep * fraction, 48);
            dl.PathStroke(color.U32(), ImDrawFlags.None, thick);
        }
        Vector2 vs;
        using (Plugin.Fonts.Huge.Push())
        {
            vs = ImGui.CalcTextSize(value);
            dl.AddText(center - new Vector2(vs.X / 2, vs.Y * 0.56f), Theme.Text.U32(), value);
        }
        var cs = ImGui.CalcTextSize(caption);
        dl.AddText(center + new Vector2(-cs.X / 2, MathF.Max(vs.Y * 0.36f, radius * 0.62f)), color.U32(), caption);
    }

    /// <summary>
    /// Vendas ao longo do tempo: cada ponto é uma venda (maior = mais unidades) e a linha é a mediana do dia.
    /// Linhas horizontais: o seu preço e o preço em que você empata. Embaixo, unidades vendidas por dia.
    /// </summary>
    public static void Prices(string id, IReadOnlyList<Dot> dots, DateTime now, int days, double yours, string yoursLabel, double floor, string floorLabel, float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var full = new Vector2(ImGui.GetContentRegionAvail().X, height * S);
        var line = ImGui.GetTextLineHeight();
        ImGui.InvisibleButton("##" + id, full);
        var over = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();

        var axis = MathF.Max(ImGui.CalcTextSize("88.8k").X, 34 * S) + 8 * S;
        var barsH = 40 * S;
        var min = start + new Vector2(axis, 6 * S);
        var max = new Vector2(start.X + full.X, start.Y + full.Y - line - 10 * S - barsH - 8 * S);
        if (dots.Count == 0)
        {
            var none = T("No sales in this period", "Nenhuma venda neste período");
            dl.AddText((min + max - ImGui.CalcTextSize(none)) / 2, Theme.TextMute.U32(), none);
        }

        var values = dots.Select(d => d.Value).Append(yours).Where(v => v > 0).ToList();
        if (values.Count == 0) return;
        double lo = values.Min(), hi = values.Max();
        if (floor > 0 && floor > lo * 0.4) lo = Math.Min(lo, floor);   // o empate entra na escala se não achatar o resto
        if (floor > hi && floor < hi * 2) hi = floor;
        var room = Math.Max((hi - lo) * 0.12, hi * 0.04);
        lo = Math.Max(0, lo - room); hi += room;
        float Y(double v) => max.Y - (float)((v - lo) / (hi - lo)) * (max.Y - min.Y);
        float X(DateTime t) => max.X - (float)Math.Clamp((now - t).TotalDays / days, 0, 1) * (max.X - min.X - 10 * S) - 5 * S;

        for (var i = 0; i <= 2; i++)
        {
            var v = lo + (hi - lo) * i / 2;
            var y = MathF.Round(Y(v));
            dl.AddLine(new Vector2(min.X, y), new Vector2(max.X, y), Theme.Line.U32());
            var text = Short(v);
            dl.AddText(new Vector2(min.X - 8 * S - ImGui.CalcTextSize(text).X, y - line / 2), Theme.TextMute.U32(), text);
        }

        dl.PushClipRect(min - new Vector2(0, 6 * S), max + new Vector2(0, 6 * S), true);
        if (floor > lo) dl.AddRectFilled(new Vector2(min.X, MathF.Max(min.Y, Y(floor))), max, Theme.Danger.Alpha(0.10f).U32());

        // mediana por dia (ou por hora, no período de 1 dia)
        var step = days == 1 ? 1 / 6.0 : 1;
        var trend = dots.GroupBy(d => (int)((now - d.Time).TotalDays / step)).OrderByDescending(g => g.Key)
            .Select(g => (At: now - TimeSpan.FromDays((g.Key + 0.5) * step), Value: g.OrderBy(d => d.Value).ElementAt(g.Count() / 2).Value)).ToList();
        for (var i = 1; i < trend.Count; i++)
            dl.AddLine(new Vector2(X(trend[i - 1].At), Y(trend[i - 1].Value)), new Vector2(X(trend[i].At), Y(trend[i].Value)), Theme.Text.Alpha(0.55f).U32(), 2 * S);

        var units = Math.Max(1, dots.Count == 0 ? 1 : dots.Max(d => d.Units));
        float R(Dot d) => (3 + 4 * MathF.Sqrt((float)d.Units / units)) * S;
        Dot? near = null; var best = 14 * S;
        foreach (var d in dots)
        {
            var p = new Vector2(X(d.Time), Y(d.Value));
            dl.AddCircleFilled(p, R(d), Theme.Accent.Alpha(0.62f).U32());
            dl.AddCircle(p, R(d), Theme.Bg.Alpha(0.8f).U32(), 0, S);
            if (over && Vector2.Distance(p, mouse) is var dist && dist < best) { best = dist; near = d; }
        }
        dl.PopClipRect();

        void Mark(double v, string label, Vector4 color, bool above)
        {
            if (v < lo || v > hi) return;
            var y = Y(v);
            for (var x = min.X; x < max.X; x += 9 * S) dl.AddLine(new Vector2(x, y), new Vector2(MathF.Min(x + 5 * S, max.X), y), color.U32(), 1.5f * S);
            var text = $"{label} {v:N0}";
            var ts = ImGui.CalcTextSize(text);
            var ty = above ? y - ts.Y - 3 * S : y + 3 * S;
            if (ty < min.Y - 4 * S) ty = y + 3 * S;
            if (ty + ts.Y > max.Y) ty = y - ts.Y - 3 * S;
            Art.ShadowText(dl, new Vector2(min.X + 6 * S, ty), color.Mix(Vector4.One, 0.35f), text);
        }
        var yoursUp = yours >= floor;
        if (floor > 0) Mark(floor, floorLabel, Theme.Danger, !yoursUp);
        Mark(yours, yoursLabel, Theme.Success, yoursUp);

        // unidades por dia
        var by = max.Y + 8 * S + barsH;
        var n = days == 1 ? 12 : days <= 7 ? days * 2 : days;
        var perBar = new long[n];
        foreach (var d in dots) perBar[Math.Clamp((int)((now - d.Time).TotalDays / days * n), 0, n - 1)] += d.Units;
        var top = Math.Max(1, perBar.Max());
        var slot = (max.X - min.X) / n;
        dl.AddLine(new Vector2(min.X, by), new Vector2(max.X, by), Theme.Line.U32());
        for (var i = 0; i < n; i++)
        {
            if (perBar[i] == 0) continue;
            var h = MathF.Max(2 * S, barsH * perBar[i] / top);
            var x1 = max.X - slot * i - 1 * S;
            var a = new Vector2(x1 - MathF.Max(2, slot - 2 * S), by - h);
            var hot = over && mouse.Y > max.Y + 4 * S && mouse.X >= x1 - slot && mouse.X < x1;
            dl.AddRectFilled(a, new Vector2(x1, by), (hot ? Theme.Text : Theme.TextMute).U32(), 2 * S, ImDrawFlags.RoundCornersTop);
            if (hot) Widgets.Tooltip(T($"{perBar[i]:N0} units sold", $"{perBar[i]:N0} unidades vendidas"));
        }
        var unitsText = Short(top);
        dl.AddText(new Vector2(min.X - 8 * S - ImGui.CalcTextSize(unitsText).X, by - barsH), Theme.TextMute.U32(), unitsText);
        var left = days == 1 ? T("24 h ago", "24 h atrás") : T($"{days} days ago", $"{days} dias atrás");
        var today = T("now", "agora");
        dl.AddText(new Vector2(min.X, by + 4 * S), Theme.TextMute.U32(), left);
        dl.AddText(new Vector2(max.X - ImGui.CalcTextSize(today).X, by + 4 * S), Theme.TextMute.U32(), today);

        if (near is { } hit)
        {
            dl.AddCircle(new Vector2(X(hit.Time), Y(hit.Value)), R(hit) + 2 * S, Theme.Text.U32(), 0, 1.5f * S);
            Widgets.Tooltip($"{hit.Value:N0} gil\n" + T($"{hit.Units:N0} units, ", $"{hit.Units:N0} unidades, ") + hit.Time.ToLocalTime().ToString("dd/MM HH:mm"));
        }
    }

    /// <summary>De que é feito um valor: partes lado a lado, com nome e número embaixo de cada cor.</summary>
    public static void Parts(IReadOnlyList<(string Name, double Value, Vector4 Color, string Tip)> parts)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 34 * S;
        var total = parts.Sum(p => Math.Max(0, p.Value));
        var x = start.X;
        for (var i = 0; i < parts.Count; i++)
        {
            var pw = total <= 0 ? 0 : (float)(Math.Max(0, parts[i].Value) / total) * w;
            if (pw < 1) continue;
            var flags = (x <= start.X + 1 ? ImDrawFlags.RoundCornersLeft : 0) | (x + pw >= start.X + w - 1 ? ImDrawFlags.RoundCornersRight : 0);
            var a = new Vector2(x, start.Y); var b = new Vector2(MathF.Max(x + 1, x + pw - (x + pw >= start.X + w - 1 ? 0 : 2 * S)), start.Y + h);
            dl.AddRectFilled(a, b, parts[i].Color.U32(), 5 * S, flags == 0 ? ImDrawFlags.RoundCornersNone : flags);
            var pct = $"{parts[i].Value / total:P0}";
            var ps = ImGui.CalcTextSize(pct);
            if (pw > ps.X + 12 * S) dl.AddText(a + new Vector2((pw - ps.X) / 2, (h - ps.Y) / 2), Theme.Hex(0x14100E).U32(), pct);
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(a, b)) Widgets.Tooltip($"{parts[i].Name}: {parts[i].Value:N0}\n{parts[i].Tip}");
            x += pw;
        }
        ImGui.Dummy(new Vector2(w, h + 4 * S));

        // legenda: um quadradinho da cor, o nome e o valor
        var line = ImGui.GetTextLineHeight();
        var valueH = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        var cols = w < 330 * S ? 1 : parts.Count;
        var cw = w / cols;
        start = ImGui.GetCursorScreenPos();
        var rowH = line + valueH + 6 * S;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = start + new Vector2(cw * (i % cols), rowH * (i / cols));
            dl.AddRectFilled(p + new Vector2(0, line / 2 - 4 * S), p + new Vector2(8 * S, line / 2 + 4 * S), parts[i].Color.U32(), 2 * S);
            dl.AddText(p + new Vector2(14 * S, 0), Theme.TextDim.U32(), Widgets.Ellipsize(parts[i].Name, cw - 20 * S));
            using (Plugin.Fonts.Display.Push()) dl.AddText(p + new Vector2(14 * S, line), Theme.Text.U32(), Widgets.Ellipsize(parts[i].Value.ToString("N0"), cw - 18 * S));
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(p, p + new Vector2(cw - 4 * S, rowH))) Widgets.Tooltip(parts[i].Tip);
        }
        ImGui.Dummy(new Vector2(w, rowH * ((parts.Count + cols - 1) / cols)));
    }

    /// <summary>Barras horizontais com o ícone de cada item. Retorna o índice clicado (-1 = nenhum).</summary>
    public static int Bars(string id, IReadOnlyList<Bar> bars, float iconSize = 34, bool numbered = false, double scale = 0)
    {
        var dl = ImGui.GetWindowDrawList();
        var w = ImGui.GetContentRegionAvail().X;
        var line = ImGui.GetTextLineHeight();
        var icon = iconSize * S;
        var h = MathF.Max(icon, line * 2) + 10 * S;
        var top = scale > 0 ? scale : bars.Count == 0 ? 1 : Math.Max(1, bars.Max(b => Math.Abs(b.Value)));
        var textW = bars.Count == 0 ? 0 : bars.Max(b => ImGui.CalcTextSize(b.Text).X);
        var clicked = -1;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        for (var i = 0; i < bars.Count; i++)
        {
            var b = bars[i];
            var p = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(w, h))) clicked = i;
            var hovered = ImGui.IsItemHovered();
            if (hovered) dl.AddRectFilled(p - new Vector2(6 * S, 0), p + new Vector2(w + 6 * S, h), Vector4.One.Alpha(0.05f).U32(), 5 * S);
            var x = p.X;
            if (numbered)
            {
                var num = (i + 1).ToString();
                dl.AddText(new Vector2(x + (22 * S - ImGui.CalcTextSize(num).X) / 2, p.Y + (h - line) / 2), Theme.TextMute.U32(), num);
                x += 28 * S;
            }
            Art.DrawTile(dl, new Vector2(x, p.Y + (h - icon) / 2), icon, new Tile(b.Icon, b.Name));
            x += icon + 12 * S;
            var end = p.X + w;
            dl.AddText(new Vector2(end - ImGui.CalcTextSize(b.Text).X, p.Y + (h - line) / 2), Theme.Text.U32(), b.Text);
            var inner = end - textW - 14 * S - x;
            var y = p.Y + (h - line - 9 * S) / 2;
            var noteW = b.Note == "" ? 0 : ImGui.CalcTextSize(b.Note).X + 10 * S;
            if (noteW > inner * 0.5f) noteW = 0;
            dl.AddText(new Vector2(x, y), Theme.Text.U32(), Widgets.Ellipsize(b.Name, inner - noteW));
            if (noteW > 0) dl.AddText(new Vector2(x + inner - noteW + 10 * S, y), Theme.TextMute.U32(), b.Note);
            var bw = (float)(Math.Abs(b.Value) / top) * inner;
            dl.AddRectFilled(new Vector2(x, y + line + 3 * S), new Vector2(x + inner, y + line + 9 * S), Theme.Surface2.U32(), 3 * S);
            if (bw > 0) dl.AddRectFilled(new Vector2(x, y + line + 3 * S), new Vector2(x + MathF.Max(6 * S, bw), y + line + 9 * S), (b.Color ?? Theme.Accent).U32(), 3 * S);
            if (hovered) Art.ItemTip(b.Icon, b.Name, b.Tip);
        }
        ImGui.PopStyleVar();
        ImGui.Dummy(Vector2.Zero);
        return clicked;
    }

    /// <summary>Colunas com o valor em cima e o rótulo embaixo.</summary>
    public static void Columns(string id, IReadOnlyList<(string Label, double Value, string Text, string Tip)> cols, float height, int highlight)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var line = ImGui.GetTextLineHeight();
        var h = height * S;
        ImGui.InvisibleButton("##" + id, new Vector2(w, h));
        var over = ImGui.IsItemHovered();
        var top = Math.Max(1, cols.Max(c => Math.Max(0, c.Value)));
        var slot = w / cols.Count;
        var baseY = start.Y + h - line - 5 * S;
        var maxH = h - line * 2 - 14 * S;
        for (var i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            var cx = start.X + slot * (i + 0.5f);
            var bw = MathF.Min(slot - 8 * S, 46 * S);
            var bh = MathF.Max(3 * S, (float)(Math.Max(0, c.Value) / top) * maxH);
            var hot = over && MathF.Abs(ImGui.GetMousePos().X - cx) < slot / 2;
            var color = c.Value <= 0 ? Theme.Danger : i == highlight ? Theme.Accent : Theme.Surface3.Mix(Vector4.One, 0.14f);
            dl.AddRectFilled(new Vector2(cx - bw / 2, baseY - bh), new Vector2(cx + bw / 2, baseY), (hot ? color.Mix(Vector4.One, 0.2f) : color).U32(), 4 * S, ImDrawFlags.RoundCornersTop);
            var ts = ImGui.CalcTextSize(c.Text).X;
            if (ts < slot) dl.AddText(new Vector2(cx - ts / 2, baseY - bh - line - 3 * S), (i == highlight ? Theme.Text : Theme.TextDim).U32(), c.Text);
            dl.AddText(new Vector2(cx - ImGui.CalcTextSize(c.Label).X / 2, baseY + 5 * S), Theme.TextMute.U32(), c.Label);
            if (hot) Widgets.Tooltip(c.Tip);
        }
        dl.AddLine(new Vector2(start.X, baseY), new Vector2(start.X + w, baseY), Theme.Line.U32());
    }
}
