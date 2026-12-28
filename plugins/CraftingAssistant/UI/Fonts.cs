using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace CraftingAssistant.UI;

/// <summary>
/// Fontes das janelas. Todas seguem o "Tamanho" escolhido em Aparência:
/// texto normal (fonte padrão do Dalamud), ícones e as fontes do jogo para títulos e números.
/// </summary>
public sealed class Fonts : IDisposable
{
    /// <summary>Texto normal da janela.</summary>
    public IFontHandle Body { get; private set; } = null!;

    /// <summary>Ícones (FontAwesome).</summary>
    public IFontHandle IconFont { get; private set; } = null!;

    /// <summary>Axis 18: nome do item ou da lista em destaque.</summary>
    public IFontHandle Title { get; private set; } = null!;

    /// <summary>TrumpGothic: números do resumo.</summary>
    public IFontHandle Display { get; private set; } = null!;

    /// <summary>Axis 14: títulos de seção e barra do título.</summary>
    public IFontHandle Section { get; private set; } = null!;

    /// <summary>Axis 36: título da aba, sobre a pintura.</summary>
    public IFontHandle Hero { get; private set; } = null!;

    /// <summary>TrumpGothic grande: o número mais importante da tela.</summary>
    public IFontHandle Huge { get; private set; } = null!;

    public static IFontHandle Icons => Plugin.Fonts.IconFont;

    public float BuiltScale { get; private set; } = -1;

    public Fonts(float scale)
    {
        Build(scale);
    }

    /// <summary>Recria as fontes se o tamanho mudou (chamado no início de cada desenho).</summary>
    public void EnsureScale(float scale)
    {
        if (Math.Abs(scale - BuiltScale) < 0.001f)
            return;
        DisposeHandles();
        Build(scale);
    }

    private void Build(float scale)
    {
        BuiltScale = scale;
        var atlas = Plugin.PluginInterface.UiBuilder.FontAtlas;
        var basePx = UiBuilder.DefaultFontSizePx * scale;
        Body = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(basePx)));
        IconFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            tk.AddFontAwesomeIconFont(new SafeFontConfig { SizePx = basePx })));
        Title = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.Axis18, scale));
        Display = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.TrumpGothic34, scale, 29));
        Section = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.Axis18, scale, 19));
        Hero = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.Axis36, scale, 36));
        Huge = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.TrumpGothic68, scale, 52));
    }

    private static GameFontStyle Game(GameFontFamilyAndSize f, float scale, float? sizePx = null)
    {
        var st = new GameFontStyle(f);
        st.SizePx = (sizePx ?? st.SizePx) * scale;
        return st;
    }

    private void DisposeHandles()
    {
        Body?.Dispose();
        IconFont?.Dispose();
        Title?.Dispose();
        Display?.Dispose();
        Section?.Dispose();
        Hero?.Dispose();
        Huge?.Dispose();
    }

    public void Dispose()
    {
        DisposeHandles();
    }
}
