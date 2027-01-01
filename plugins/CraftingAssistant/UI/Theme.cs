using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace CraftingAssistant.UI;

/// <summary>Paleta e estilo visual. Cor de destaque, fundo, opacidade e escala vêm das Configurações.</summary>
internal static class Theme
{
    // ---------- predefinições ----------
    public static readonly (string Name, uint Rgb)[] AccentPresets =
    {
        ("Gold|Ouro", 0xE0AE4C), ("Pink|Rosa", 0xF29B92), ("Blue|Azul", 0x5B9BF0), ("Green|Verde", 0x4CC38A),
        ("Purple|Roxo", 0x9A7CF0), ("Cyan|Ciano", 0x3FB8AF), ("Orange|Laranja", 0xEE8A3C), ("Red|Vermelho", 0xE5594F),
    };

    public static readonly (string Name, uint Rgb)[] BackgroundPresets =
    {
        ("Graphite|Grafite", 0x12141A), ("Charcoal|Carvão", 0x131313), ("Wine|Vinho", 0x150E10),
        ("Forest|Floresta", 0x0E1512), ("Midnight|Meia-noite", 0x0C1020), ("Slate|Ardósia", 0x1A1D24),
    };

    // ---------- cores (recalculadas por Configure) ----------
    public static Vector4 Bg { get; private set; } = Hex(0x12141A);
    /// <summary>Trilho lateral: um degrau acima do fundo.</summary>
    public static Vector4 Raised { get; private set; } = Hex(0x171A21);
    public static Vector4 Surface { get; private set; } = Hex(0x1C2029);
    public static Vector4 Surface2 { get; private set; } = Hex(0x242936);
    public static Vector4 Surface3 { get; private set; } = Hex(0x2E3443);
    public static Vector4 Border { get; private set; } = Hex(0x2C3240);
    /// <summary>Fio entre linhas e áreas.</summary>
    public static readonly Vector4 Line = Hex(0xFFFFFF, 0.075f);

    public static readonly Vector4 Text = Hex(0xEFEDEA);
    public static readonly Vector4 TextDim = Hex(0xBBB7B3);
    public static readonly Vector4 TextMute = Hex(0x8F8A86);

    public static Vector4 Accent { get; private set; } = Hex(0xE0AE4C);
    public static Vector4 AccentDeep { get; private set; } = Hex(0xB8862E);
    public static Vector4 AccentText { get; private set; } = Hex(0x1A1408);

    public static readonly Vector4 Success = Hex(0x4CC38A);
    public static readonly Vector4 Warning = Hex(0xE8A33D);
    public static readonly Vector4 Danger = Hex(0xE5594F);
    public static readonly Vector4 Info = Hex(0x5B9BF0);

    /// <summary>Tamanho escolhido pelo usuário (1 = 100%).</summary>
    public static float UiScale { get; private set; } = 1f;
    static float opacity = 1f;

    private static int pushedColors;
    private static int pushedVars;

    public static float Scale => ImGuiHelpers.GlobalScale * UiScale;

    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    public static uint ToRgb(Vector4 c) =>
        ((uint)Math.Clamp(c.X * 255f, 0, 255) << 16) | ((uint)Math.Clamp(c.Y * 255f, 0, 255) << 8) | (uint)Math.Clamp(c.Z * 255f, 0, 255);

    public static Vector4 Alpha(this Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    public static Vector4 Mix(this Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t);

    public static uint U32(this Vector4 c) => ImGui.GetColorU32(c);

    static float Luma(Vector4 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    /// <summary>Cor do nome do item pela raridade, como no jogo.</summary>
    public static Vector4 Rarity(byte rarity) => rarity switch
    {
        2 => Hex(0x8FD19E),
        3 => Hex(0x6FA8F5),
        4 => Hex(0xB794F0),
        7 => Hex(0xF29BC4),
        _ => Text,
    };

    /// <summary>Aplica a aparência escolhida: destaque, fundo, opacidade da janela e escala.</summary>
    public static void Configure(uint accentRgb, uint backgroundRgb, float windowOpacity, float uiScale)
    {
        var a = Hex(accentRgb);
        Accent = a;
        AccentDeep = a.Mix(Hex(0x000000), 0.18f).Alpha(1f);
        AccentText = Luma(a) > 0.45f ? Hex(0x15110A) : Hex(0xF4F5F8);

        // superfícies: o fundo escolhido, cada vez um pouco mais claro
        var bg = Hex(backgroundRgb);
        var white = Vector4.One;
        Bg = bg;
        Raised = bg.Mix(white, 0.03f).Alpha(1f);
        Surface = bg.Mix(white, 0.05f).Alpha(1f);
        Surface2 = bg.Mix(white, 0.085f).Alpha(1f);
        Surface3 = bg.Mix(white, 0.13f).Alpha(1f);
        Border = bg.Mix(white, 0.11f).Alpha(1f);

        opacity = Math.Clamp(windowOpacity, 0.5f, 1f);
        UiScale = Math.Clamp(uiScale, 0.7f, 1.6f);
    }

    // espaçamento do próprio Dalamud, lido antes de trocar o estilo: os botões do título ficam alinhados com os das outras janelas
    private static float ownPadding, ownSpacing;

    /// <summary>
    /// Espaço lateral dos botões do título. O ImGui também aumenta com ele a área de clique de cada botão:
    /// passando de meia letra, o centro do X cai no botão vizinho. Por isso o limite.
    /// </summary>
    private static float TitleSide(float own) => Math.Clamp(own * UiScale, 3 * Scale, ImGui.GetFontSize() * 0.4f);

    public static void Push()
    {
        (ownPadding, ownSpacing) = (ImGui.GetStyle().FramePadding.X, ImGui.GetStyle().ItemInnerSpacing.X);
        var s = Scale;

        Col(ImGuiCol.WindowBg, Bg.Alpha(opacity));
        Col(ImGuiCol.ChildBg, Vector4.Zero);
        Col(ImGuiCol.PopupBg, Surface.Alpha(0.98f));
        Col(ImGuiCol.Border, Border);
        Col(ImGuiCol.BorderShadow, Vector4.Zero);
        Col(ImGuiCol.FrameBg, Surface2);
        Col(ImGuiCol.FrameBgHovered, Surface3);
        Col(ImGuiCol.FrameBgActive, Surface3);
        // a barra do título tem a mesma cor da janela, com ou sem foco: as duas parecem uma peça só
        Col(ImGuiCol.TitleBg, Bg.Alpha(opacity));
        Col(ImGuiCol.TitleBgActive, Bg.Alpha(opacity));
        Col(ImGuiCol.TitleBgCollapsed, Bg.Alpha(opacity));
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
        Col(ImGuiCol.ScrollbarGrabHovered, Surface3.Mix(Vector4.One, 0.08f));
        Col(ImGuiCol.ScrollbarGrabActive, Accent.Alpha(0.6f));
        Col(ImGuiCol.Separator, Line);
        Col(ImGuiCol.ResizeGrip, Vector4.Zero);
        Col(ImGuiCol.ResizeGripHovered, Accent.Alpha(0.4f));
        Col(ImGuiCol.ResizeGripActive, Accent.Alpha(0.7f));
        Col(ImGuiCol.NavHighlight, Accent.Alpha(0.5f));
        Col(ImGuiCol.TableHeaderBg, Vector4.Zero);
        Col(ImGuiCol.TableRowBgAlt, Vector4.Zero);
        Col(ImGuiCol.TableBorderLight, Line);
        Col(ImGuiCol.TableBorderStrong, Line);

        Var(ImGuiStyleVar.WindowRounding, 8 * s);
        Var(ImGuiStyleVar.ChildRounding, 5 * s);
        Var(ImGuiStyleVar.FrameRounding, 6 * s);
        Var(ImGuiStyleVar.PopupRounding, 5 * s);
        Var(ImGuiStyleVar.GrabRounding, 4 * s);
        Var(ImGuiStyleVar.ScrollbarRounding, 8 * s);
        Var(ImGuiStyleVar.ScrollbarSize, 9 * s);
        Var(ImGuiStyleVar.WindowBorderSize, 1);
        Var(ImGuiStyleVar.ChildBorderSize, 0);
        Var(ImGuiStyleVar.FrameBorderSize, 0);
        Var(ImGuiStyleVar.PopupBorderSize, 1);
        Var(ImGuiStyleVar.WindowPadding, new Vector2(0, 0));
        Var(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8) * s);
        Var(ImGuiStyleVar.CellPadding, new Vector2(9, 3) * s);
    }

    /// <summary>
    /// Medidas da barra do título, com a fonte dela já aplicada. Os botões usam o espaçamento do Dalamud (TitleSide).
    /// A altura é inteira para não sobrar uma fresta entre a barra e o conteúdo.
    /// </summary>
    public static void PushTitleBar()
    {
        var font = ImGui.GetFontSize();
        var height = MathF.Round(34 * Scale);
        Var(ImGuiStyleVar.FramePadding, new Vector2(TitleSide(ownPadding), MathF.Max(0, (height - font) / 2)));
        Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(TitleSide(ownSpacing), 0));
    }

    /// <summary>Medidas do conteúdo da janela (3 variáveis; desfazer com PopStyleVar(3)).</summary>
    public static void PushContent()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(14, 8) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new Vector2(5, 5) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 8) * Scale);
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
