using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace CraftingAssistant.UI;

/// <summary>Blocos de tela usados pelas abas Comprar e Craftar e pelas Configurações: cartões, títulos, campos e KPIs.</summary>
internal static class Kit
{
    static float S => Theme.Scale;

    public static void Tip(string text) { if (ImGui.IsItemHovered()) Widgets.Tooltip(text); }

    public static string Dur(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";

    // Cartao com altura automatica: usa a altura do conteudo medida no frame anterior.
    static readonly Dictionary<uint, float> CardHeights = new();

    public static void Card(string id, Action body, Vector4? accent = null)
    {
        var pad = new Vector2(18, 14) * S;
        var key = ImGui.GetID(id);
        var h = CardHeights.TryGetValue(key, out var known) ? known : 60 * S;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.BorderSoft);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        if (ImGui.BeginChild(id, new Vector2(-1, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (accent is { } a)
            {
                var p = ImGui.GetWindowPos(); var sz = ImGui.GetWindowSize();
                ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(0, 12 * S), new Vector2(p.X + 3 * S, p.Y + sz.Y - 12 * S), a.U32(), 2 * S);
            }
            body();
            CardHeights[key] = MathF.Max(24 * S, ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    public static void CardTitle(string title, string? sub = null)
    {
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        if (sub != null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.TextMute, sub);
            ImGui.PopTextWrapPos();
        }
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    public static void PageHeader(string title, string sub)
    {
        Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.TextMute, sub);
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new Vector2(0, 6 * S));
    }

    public static void Kpi(ImDrawListPtr dl, Vector2 pos, float w, float h, FontAwesomeIcon icon, Vector4 color,
                    string label, string value, string caption, float? progress)
    {
        var max = pos + new Vector2(w, h);
        Widgets.DrawCard(dl, pos, max);
        var c = pos + new Vector2(30 * S, 28 * S);
        dl.AddCircleFilled(c, 14 * S, color.Alpha(0.15f).U32());
        Widgets.DrawIconCentered(dl, c, icon, color);
        dl.AddText(new Vector2(pos.X + 52 * S, c.Y - ImGui.GetTextLineHeight() / 2), Theme.TextDim.U32(), Widgets.Ellipsize(label, w - 64 * S));
        Vector2 vs;
        using (Plugin.Fonts.Display.Push())
        {
            vs = ImGui.CalcTextSize(value);
            dl.AddText(new Vector2(pos.X + 16 * S, pos.Y + 44 * S), Theme.Text.U32(), value);
        }
        if (caption.Length > 0)
            dl.AddText(new Vector2(pos.X + 16 * S + vs.X + 8 * S, pos.Y + 44 * S + vs.Y - ImGui.GetTextLineHeight() - 6 * S),
                Theme.TextMute.U32(), Widgets.Ellipsize(caption, w - vs.X - 40 * S));
        if (progress is { } p)
            Widgets.DrawProgress(dl, new Vector2(pos.X + 16 * S, max.Y - 12 * S), new Vector2(w - 32 * S, 4 * S), p, p >= 0.999f ? Theme.Success : color);
    }

    // KPIs em grade: 4 por linha quando cabe, senão 2 ou 1 (nunca espreme o texto)
    public static void KpiRow(params (FontAwesomeIcon Icon, Vector4 Color, string Label, string Value, string Caption, float? Progress)[] k)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var gap = 12 * S;
        var h = 96 * S;
        int cols = Math.Clamp((int)((avail + gap) / (175 * S + gap)), 1, k.Length);
        if (cols == 3 && k.Length == 4) cols = 2;
        int rows = (k.Length + cols - 1) / cols;
        var w = (avail - gap * (cols - 1)) / cols;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < k.Length; i++)
            Kpi(dl, start + new Vector2((w + gap) * (i % cols), (h + gap) * (i / cols)), w, h, k[i].Icon, k[i].Color, k[i].Label, k[i].Value, k[i].Caption, k[i].Progress);
        ImGui.Dummy(new Vector2(avail, h * rows + gap * (rows - 1)));
        ImGui.Dummy(new Vector2(0, 4 * S));
    }

    public static float Avail => ImGui.GetContentRegionAvail().X;

    // Campo com rótulo: ao lado quando cabe, em cima quando a janela está estreita.
    public static bool Labeled(string label, float width, Func<string, bool> item, string? tip = null)
    {
        var avail = Avail;
        var lw = ImGui.CalcTextSize(label).X;
        var id = "##" + label;
        if (avail < width + lw + 14 * S)
        {
            ImGui.PushTextWrapPos(0); ImGui.TextColored(Theme.TextDim, label); ImGui.PopTextWrapPos();
            if (tip != null) Tip(tip);
            ImGui.SetNextItemWidth(Math.Min(width, avail));
            var c = item(id);
            if (tip != null) Tip(tip);
            return c;
        }
        ImGui.SetNextItemWidth(width);
        var changed = item(id);
        if (tip != null) Tip(tip);
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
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

    // SameLine só se o próximo item couber na mesma linha; senão desce.
    public static void SameLineIf(float nextWidth, float spacing = -1)
    {
        var sp = spacing < 0 ? ImGui.GetStyle().ItemSpacing.X : spacing;
        ImGui.SameLine(0, sp);
        if (ImGui.GetContentRegionAvail().X < nextWidth) ImGui.NewLine();
    }

    // texto que quebra dentro da coluna (em vez de ser cortado)
    public static void Wrap(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }
}
