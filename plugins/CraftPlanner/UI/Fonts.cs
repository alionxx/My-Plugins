using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace CraftPlanner.UI;

/// <summary>
/// Fontes das janelas. Todas seguem o "Tamanho" escolhido em Aparência:
/// texto normal (fonte padrão do Dalamud), ícones e as fontes do jogo para títulos e números.
/// </summary>
public sealed class Fonts : IDisposable
{
    private static Fonts? current;

    /// <summary>Texto normal da janela.</summary>
    public IFontHandle Body { get; private set; } = null!;

    /// <summary>Ícones (FontAwesome).</summary>
    public IFontHandle IconFont { get; private set; } = null!;

    /// <summary>Axis 18: títulos de seção e nome da lista.</summary>
    public IFontHandle Title { get; private set; } = null!;

    /// <summary>TrumpGothic 34: números grandes dos cartões.</summary>
    public IFontHandle Display { get; private set; } = null!;

    /// <summary>TrumpGothic 23: marca e cabeçalhos condensados.</summary>
    public IFontHandle Heading { get; private set; } = null!;

    public static IFontHandle Icons => current?.IconFont ?? Plugin.PluginInterface.UiBuilder.IconFontHandle;

    public float BuiltScale { get; private set; } = -1;

    public Fonts(float scale)
    {
        current = this;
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
        Display = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.TrumpGothic34, scale));
        Heading = atlas.NewGameFontHandle(Game(GameFontFamilyAndSize.TrumpGothic23, scale));
    }

    private static GameFontStyle Game(GameFontFamilyAndSize f, float scale)
    {
        var st = new GameFontStyle(f);
        st.SizePx *= scale;
        return st;
    }

    private void DisposeHandles()
    {
        Body?.Dispose();
        IconFont?.Dispose();
        Title?.Dispose();
        Display?.Dispose();
        Heading?.Dispose();
    }

    public void Dispose()
    {
        DisposeHandles();
        if (current == this)
            current = null;
    }
}
