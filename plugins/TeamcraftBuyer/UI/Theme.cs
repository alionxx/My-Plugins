using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace TeamcraftBuyer.UI;

/// <summary>Paleta e estilo visual do Craft Planner (escuro, com destaque dourado).</summary>
internal static class Theme
{
    public static readonly Vector4 Bg = Hex(0x12141A);
    public static readonly Vector4 Sidebar = Hex(0x171A21);
    public static readonly Vector4 Surface = Hex(0x1C2029);
    public static readonly Vector4 Surface2 = Hex(0x242936);
    public static readonly Vector4 Surface3 = Hex(0x2E3443);
    public static readonly Vector4 Border = Hex(0x2C3240);
    public static readonly Vector4 BorderSoft = Hex(0xFFFFFF, 0.05f);

    public static readonly Vector4 Text = Hex(0xE8EAF0);
    public static readonly Vector4 TextDim = Hex(0xA3A9B8);
    public static readonly Vector4 TextMute = Hex(0x6E7588);

    public static readonly Vector4 Accent = Hex(0xE0AE4C);
    public static readonly Vector4 AccentDeep = Hex(0xB8862E);
    public static readonly Vector4 AccentText = Hex(0x1A1408);

    public static readonly Vector4 Success = Hex(0x4CC38A);
    public static readonly Vector4 Warning = Hex(0xE8A33D);
    public static readonly Vector4 Danger = Hex(0xE5594F);
    public static readonly Vector4 Info = Hex(0x5B9BF0);
    public static readonly Vector4 Violet = Hex(0x9A7CF0);
    public static readonly Vector4 Teal = Hex(0x3FB8AF);

    private static int pushedColors;
    private static int pushedVars;

    public static float Scale => ImGuiHelpers.GlobalScale;

    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    public static Vector4 Alpha(this Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    public static Vector4 Mix(this Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t);

    public static uint U32(this Vector4 c) => ImGui.GetColorU32(c);

    /// <summary>Cor do nome do item pela raridade, como no jogo.</summary>
    public static Vector4 Rarity(byte rarity) => rarity switch
    {
        2 => Hex(0x8FD19E),
        3 => Hex(0x6FA8F5),
        4 => Hex(0xB794F0),
        7 => Hex(0xF29BC4),
        _ => Text,
    };

    public static void Push()
    {
        var s = Scale;

        Col(ImGuiCol.WindowBg, Bg);
        Col(ImGuiCol.ChildBg, Vector4.Zero);
        Col(ImGuiCol.PopupBg, Surface.Alpha(0.98f));
        Col(ImGuiCol.Border, Border);
        Col(ImGuiCol.BorderShadow, Vector4.Zero);
        Col(ImGuiCol.FrameBg, Surface2);
        Col(ImGuiCol.FrameBgHovered, Surface3);
        Col(ImGuiCol.FrameBgActive, Surface3);
        Col(ImGuiCol.TitleBg, Bg);
        Col(ImGuiCol.TitleBgActive, Sidebar);
        Col(ImGuiCol.TitleBgCollapsed, Bg);
        Col(ImGuiCol.Button, Surface2);
        Col(ImGuiCol.ButtonHovered, Surface3);
        Col(ImGuiCol.ButtonActive, Accent.Alpha(0.25f));
        Col(ImGuiCol.Header, Surface2);
        Col(ImGuiCol.HeaderHovered, Surface3);
        Col(ImGuiCol.HeaderActive, Accent.Alpha(0.2f));
        Col(ImGuiCol.Text, Text);
        Col(ImGuiCol.TextDisabled, TextMute);
        Col(ImGuiCol.TextSelectedBg, Accent.Alpha(0.3f));
        Col(ImGuiCol.CheckMark, Accent);
        Col(ImGuiCol.SliderGrab, Accent);
        Col(ImGuiCol.SliderGrabActive, AccentDeep);
        Col(ImGuiCol.ScrollbarBg, Vector4.Zero);
        Col(ImGuiCol.ScrollbarGrab, Surface3);
        Col(ImGuiCol.ScrollbarGrabHovered, Hex(0x3A4153));
        Col(ImGuiCol.ScrollbarGrabActive, Accent.Alpha(0.6f));
        Col(ImGuiCol.Separator, Border);
        Col(ImGuiCol.ResizeGrip, Vector4.Zero);
        Col(ImGuiCol.ResizeGripHovered, Accent.Alpha(0.4f));
        Col(ImGuiCol.ResizeGripActive, Accent.Alpha(0.7f));
        Col(ImGuiCol.NavHighlight, Accent.Alpha(0.5f));

        Var(ImGuiStyleVar.WindowRounding, 10 * s);
        Var(ImGuiStyleVar.ChildRounding, 8 * s);
        Var(ImGuiStyleVar.FrameRounding, 6 * s);
        Var(ImGuiStyleVar.PopupRounding, 8 * s);
        Var(ImGuiStyleVar.GrabRounding, 6 * s);
        Var(ImGuiStyleVar.ScrollbarRounding, 8 * s);
        Var(ImGuiStyleVar.ScrollbarSize, 10 * s);
        Var(ImGuiStyleVar.WindowBorderSize, 1);
        Var(ImGuiStyleVar.ChildBorderSize, 0);
        Var(ImGuiStyleVar.FrameBorderSize, 0);
        Var(ImGuiStyleVar.PopupBorderSize, 1);
        Var(ImGuiStyleVar.WindowPadding, new Vector2(0, 0));
        Var(ImGuiStyleVar.FramePadding, new Vector2(10, 6) * s);
        Var(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8) * s);
        Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(6, 6) * s);
    }

    public static void Pop()
    {
        ImGui.PopStyleVar(pushedVars);
        ImGui.PopStyleColor(pushedColors);
        pushedVars = 0;
        pushedColors = 0;
    }

    private static void Col(ImGuiCol col, Vector4 value)
    {
        ImGui.PushStyleColor(col, value);
        pushedColors++;
    }

    private static void Var(ImGuiStyleVar v, float value)
    {
        ImGui.PushStyleVar(v, value);
        pushedVars++;
    }

    private static void Var(ImGuiStyleVar v, Vector2 value)
    {
        ImGui.PushStyleVar(v, value);
        pushedVars++;
    }
}
