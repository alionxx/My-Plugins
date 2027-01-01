using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>Blocos de tela usados por todas as abas: página, quadros, campos e números.</summary>
internal static class Kit
{
    static float S => Theme.Scale;

    public static float Avail => ImGui.GetContentRegionAvail().X;
    public static void Gap(float h = 6) => ImGui.Dummy(new Vector2(0, h * S));
    public static void Tip(string text) { if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) Widgets.Tooltip(text); }

    public static void Page(string id, string title, string sub, Action body)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Avail < 620 * S ? 12 : 24, 18) * S);
        var visible = ImGui.BeginChild(id, ImGui.GetContentRegionAvail(), false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar();
        if (visible)
        {
            Widgets.FontText(Plugin.Fonts.Title, title, Theme.Text);
            if (sub != "") Wrap(sub, Theme.TextMute);
            Gap(4);
            body();
        }
        ImGui.EndChild();
    }

    static readonly Dictionary<uint, float> Heights = new();

    /// <summary>Quadro com fundo próprio e altura automática (medida no desenho anterior).</summary>
    public static void Panel(string id, Action body)
    {
        var key = ImGui.GetID(id);
        var pad = new Vector2(18, 14) * S;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * S);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        var visible = ImGui.BeginChild(id, new Vector2(Avail, Heights.GetValueOrDefault(key, 120 * S)), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        if (visible)
        {
            body();
            Heights[key] = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y);
        }
        ImGui.EndChild();
        Gap(2);
    }

    public static void Heading(string title, string? sub = null)
    {
        Widgets.FontText(Plugin.Fonts.Section, title, Theme.Text);
        if (sub != null) Wrap(sub, Theme.TextMute);
        Gap(2);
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

    /// <summary>Nome à esquerda e controle à direita (embaixo, se não couber).</summary>
    public static void Row(string label, string? tip, Action body)
    {
        var column = 250 * S;
        if (Avail < column + 200 * S)
        {
            Widgets.Dim(label);
            if (tip != null) Tip(tip);
            body();
            return;
        }
        var x = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (tip != null) Tip(tip);
        ImGui.SameLine();
        ImGui.SetCursorPosX(x + column);
        ImGui.BeginGroup();
        body();
        ImGui.EndGroup();
    }

    /// <summary>SameLine só se o próximo item couber na mesma linha; senão desce.</summary>
    public static void SameLineIf(float nextWidth, float spacing = 6)
    {
        ImGui.SameLine(0, spacing * S);
        if (Avail < nextWidth) ImGui.NewLine();
    }

    /// <summary>Botões em que um fica marcado. Retorna o escolhido agora, ou -1.</summary>
    public static int Choice(string id, IReadOnlyList<string> labels, int selected)
    {
        var picked = -1;
        for (var i = 0; i < labels.Count; i++)
        {
            if (i > 0) SameLineIf(Widgets.ButtonWidth(null, labels[i]), 4);
            if (Widgets.Button($"{id}{i}", null, labels[i], i == selected ? ButtonKind.Secondary : ButtonKind.Ghost) && i != selected) picked = i;
            if (i == selected) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Accent.U32(), 6 * S);
        }
        return picked;
    }

    public static bool Int(string id, int value, int min, int max, Action<int> set)
    {
        var v = value;
        ImGui.SetNextItemWidth(130 * S);
        if (!ImGui.InputInt("##" + id, ref v, 1, 10)) return false;
        v = Math.Clamp(v, min, max);
        if (v == value) return false;
        set(v);
        return true;
    }

    public static bool Text(string id, string value, float width, int max, Action<string> set, string hint = "")
    {
        var v = value;
        ImGui.SetNextItemWidth(width);
        if (!ImGui.InputTextWithHint("##" + id, hint, ref v, max)) return false;
        set(v);
        return true;
    }

    /// <summary>Botão que só age com Ctrl apertado, para o que não tem volta.</summary>
    public static bool CtrlButton(string id, FontAwesomeIcon icon, string? label, string what)
    {
        var ctrl = ImGui.GetIO().KeyCtrl;
        return Widgets.Button(id, icon, label, label == null ? ButtonKind.Ghost : ButtonKind.Danger, 0, $"{what} {T("Hold Ctrl and click.", "Segure Ctrl e clique.")}") && ctrl;
    }

    /// <summary>Números em colunas que se ajustam à largura.</summary>
    public static void Numbers(params (string Label, string Value)[] items)
    {
        var cols = Math.Clamp((int)(Avail / (175 * S)), 1, items.Length);
        var w = Avail / cols;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var vh = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        var h = vh + ImGui.GetTextLineHeight() + 10 * S;
        for (var i = 0; i < items.Length; i++)
        {
            var p = start + new Vector2(i % cols * w, i / cols * h);
            using (Plugin.Fonts.Display.Push()) dl.AddText(p, Theme.Text.U32(), Widgets.Ellipsize(items[i].Value, w - 8 * S));
            dl.AddText(p + new Vector2(0, vh), Theme.TextMute.U32(), Widgets.Ellipsize(items[i].Label, w - 8 * S));
        }
        ImGui.Dummy(new Vector2(Avail, (items.Length + cols - 1) / cols * h));
    }

    public static string Num(double? v) => v is { } x ? x.ToString("0.#") : "-";
    public static string Pct(double? v) => v is { } x ? (x * 100).ToString("0.#") + "%" : "-";

    public static (string Text, Vector4 Color) Label(FightResult r)
    {
        var bell = r.ByBell ? T(" by bell", " no sino") : "";
        return r.Outcome switch
        {
            Outcome.Win => (T("Win", "Vitória") + bell, Theme.Success),
            Outcome.Loss => (T("Loss", "Derrota") + bell, Theme.Danger),
            Outcome.Draw => (T("Draw", "Empate") + bell, Theme.Warning),
            Outcome.Ongoing => (T("Ongoing", "Em andamento"), Theme.Info),
            _ => (T("Not started", "Não começou"), Theme.TextMute),
        };
    }
}
