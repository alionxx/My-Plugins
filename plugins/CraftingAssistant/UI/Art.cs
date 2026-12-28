using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace CraftingAssistant.UI;

/// <summary>Um item desenhado como espaço de inventário. Mark = cor da borda e do número; Bar = barrinha embaixo; Dim = apagado.</summary>
internal readonly record struct Tile(uint Icon, string Name, string Qty = "", string Tip = "", Vector4? Mark = null, float? Bar = null, bool Done = false, bool Dim = false, FontAwesomeIcon Badge = FontAwesomeIcon.None);

/// <summary>As imagens do jogo usadas na interface: pinturas de fundo, ícones de menu e itens como espaços de inventário.</summary>
internal static class Art
{
    static float S => Theme.Scale;

    // ===================== pinturas =====================
    // telas de carregamento do jogo: (arquivo, altura do foco na imagem de 0 a 1)
    static (string File, float Focus) PaintingOf(Tab tab) => tab switch
    {
        Tab.Flow => ("30", 0.42f),       // céu com o balão
        Tab.Plan => ("36", 0.42f),       // mapa do mundo
        Tab.Buy => ("10", 0.40f),        // cidade portuária
        Tab.Craft => ("19", 0.42f),      // torre de engrenagens
        Tab.Gil => ("02", 0.45f),        // Ul'dah, a cidade do comércio
        _ => ("25", 0.45f),              // a lua
    };

    public static float PaintingHeight => 250 * S;

    /// <summary>Pintura da aba, sumindo no fundo da janela embaixo e à esquerda (onde fica o texto).</summary>
    public static void Backdrop(Tab tab, Vector2 pos, float width, float height)
    {
        height = MathF.Floor(height / 2) * 2;
        pos = new Vector2(pos.X, MathF.Round(pos.Y));
        var (file, focus) = PaintingOf(tab);
        var dl = ImGui.GetWindowDrawList();
        var wrap = Plugin.TextureProvider.GetFromGame($"ui/loadingimage/-nowloading_base{file}.tex").GetWrapOrEmpty();
        // recorta mantendo a proporção (16:9), sem a borda desfocada da imagem
        const float edge = 0.05f, inner = 1 - edge * 2;
        float h = height / width * 16 / 9 * inner, w = inner;
        if (h > inner) { w = inner * inner / h; h = inner; }
        var v = Math.Clamp(focus - h / 2, edge, 1 - edge - h);
        var u = (1 - w) / 2;
        // em faixas, cada vez mais transparentes: some no fundo mesmo com a janela translúcida
        // cada faixa tem 2 px inteiros e a imagem segue o mesmo corte: não aparecem linhas entre elas
        for (float y = 0, step = 2; y < height; y += step)
        {
            float a = y / height, b = MathF.Min(1, (y + step) / height);
            var fade = a < 0.3f ? 0.92f : 0.92f * MathF.Pow(1 - (a - 0.3f) / 0.7f, 1.4f);
            dl.AddImage(wrap.Handle, pos + new Vector2(0, y), pos + new Vector2(width, height * b), new Vector2(u, v + h * a), new Vector2(u + w, v + h * b), Vector4.One.Alpha(fade).U32());
        }
        uint side = Theme.Bg.Alpha(0.80f).U32(), clear = Theme.Bg.Alpha(0).U32();
        dl.AddRectFilledMultiColor(pos, pos + new Vector2(width * 0.75f, height), side, clear, clear, clear);
    }

    // ===================== texto sobre imagem =====================
    public static void ShadowText(ImDrawListPtr dl, Vector2 pos, Vector4 color, string text)
    {
        var o = MathF.Max(1, S);
        var shade = new Vector4(0, 0, 0, 0.75f * color.W).U32();
        dl.AddText(pos + new Vector2(-o, 0), shade, text);
        dl.AddText(pos + new Vector2(o, 0), shade, text);
        dl.AddText(pos + new Vector2(0, -o), shade, text);
        dl.AddText(pos + new Vector2(0, o), shade, text);
        dl.AddText(pos, color.U32(), text);
    }

    // ===================== espaços de inventário =====================
    /// <summary>Ícone com moldura, quantidade no canto e situação (feito, falta...).</summary>
    public static void DrawTile(ImDrawListPtr dl, Vector2 pos, float size, in Tile t, bool hovered = false)
    {
        var r = MathF.Max(3, size / S * 0.09f);
        var max = pos + new Vector2(size);
        dl.AddRectFilled(pos, max, Theme.Surface2.U32(), r * S);
        Widgets.DrawGameIcon(dl, t.Icon, pos, size, r, t.Done || t.Dim ? 0.45f : 0.999f);
        dl.AddRect(pos, max, (hovered ? Theme.Text : t.Mark ?? Vector4.One.Alpha(0.16f)).U32(), r * S, ImDrawFlags.None, (t.Mark != null || hovered ? 2 : 1) * S);
        if (t.Bar is { } bar) Widgets.DrawProgress(dl, new Vector2(pos.X + 4 * S, max.Y - 7 * S), new Vector2(size - 8 * S, 3 * S), bar, t.Done ? Theme.Success : Theme.Accent);
        var badge = t.Done ? FontAwesomeIcon.Check : t.Badge;
        if (badge != FontAwesomeIcon.None)
        {
            var c = new Vector2(max.X - 9 * S, pos.Y + 9 * S);
            dl.AddCircleFilled(c, 8 * S, (t.Done ? Theme.Success : t.Mark ?? Theme.TextDim).U32());
            using (Fonts.Icons.Push())
            {
                // menor que o normal: cabe dentro da bolinha
                var glyph = Widgets.Glyph(badge);
                var fs = ImGui.GetFontSize() * 0.62f;
                dl.AddText(ImGui.GetFont(), fs, c - ImGui.CalcTextSize(glyph) * 0.31f, Theme.Hex(0x140C0A).U32(), glyph);
            }
        }
        if (t.Qty == "") return;
        var qs = ImGui.CalcTextSize(t.Qty);
        ShadowText(dl, new Vector2(max.X - qs.X - 4 * S, max.Y - qs.Y - (t.Bar != null ? 8 : 2) * S), t.Mark is { } m && !t.Done ? m.Mix(Vector4.One, 0.45f) : Vector4.One, t.Qty);
    }

    /// <summary>Itens lado a lado, quebrando em linhas. Os que não cabem em 'max' viram "+N". Retorna o índice clicado (-1 = nenhum).</summary>
    public static int Mosaic(string id, IReadOnlyList<Tile> tiles, float size = 48, int max = int.MaxValue)
    {
        size *= S;
        var gap = 6 * S;
        var avail = MathF.Max(size, ImGui.GetContentRegionAvail().X);
        var cols = Math.Max(1, (int)((avail + gap) / (size + gap)));
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var shown = tiles.Count > max ? max - 1 : tiles.Count;
        var cells = tiles.Count > max ? max : tiles.Count;
        var clicked = -1;
        for (var i = 0; i < cells; i++)
        {
            var p = start + new Vector2(i % cols, i / cols) * (size + gap);
            ImGui.SetCursorScreenPos(p);
            var hit = ImGui.InvisibleButton($"##{id}{i}", new Vector2(size));
            var hovered = ImGui.IsItemHovered();
            if (i >= shown)
            {
                dl.AddRectFilled(p, p + new Vector2(size), Theme.Surface2.U32(), 4 * S);
                var more = $"+{tiles.Count - shown}";
                dl.AddText(p + (new Vector2(size) - ImGui.CalcTextSize(more)) / 2, Theme.TextDim.U32(), more);
                if (hovered) Widgets.Tooltip(string.Join("\n", tiles.Skip(shown).Take(30).Select(t => (t.Qty == "" ? "" : t.Qty + "  ") + t.Name)));
                continue;
            }
            DrawTile(dl, p, size, tiles[i], hovered);
            if (hit) clicked = i;
            if (hovered) ItemTip(tiles[i].Icon, tiles[i].Name, tiles[i].Tip);
        }
        var rows = (cells + cols - 1) / cols;
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(avail, MathF.Max(0, rows * (size + gap) - gap)));
        return clicked;
    }

    /// <summary>Dica com o ícone grande, o nome e os detalhes.</summary>
    public static void ItemTip(uint icon, string name, string detail)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        ImGui.BeginTooltip();
        var size = 40 * S;
        var pos = ImGui.GetCursorScreenPos();
        Widgets.DrawGameIcon(ImGui.GetWindowDrawList(), icon, pos, size, 4);
        ImGui.Dummy(new Vector2(size));
        ImGui.SameLine(0, 10 * S);
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetFontSize() * 20);
        ImGui.TextUnformatted(name);
        if (detail != "") ImGui.TextColored(Theme.TextDim, detail);
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        ImGui.EndTooltip();
        ImGui.PopStyleVar();
    }
}
