using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace TeamcraftBuyer.UI;

/// <summary>Fontes do próprio jogo para títulos e números grandes.</summary>
public sealed class Fonts : IDisposable
{
    /// <summary>Axis 18: títulos de seção e nome da lista.</summary>
    public IFontHandle Title { get; }

    /// <summary>TrumpGothic 34: números grandes dos cartões.</summary>
    public IFontHandle Display { get; }

    /// <summary>TrumpGothic 23: marca e cabeçalhos condensados.</summary>
    public IFontHandle Heading { get; }

    public static IFontHandle Icons => Plugin.PluginInterface.UiBuilder.IconFontHandle;

    public Fonts()
    {
        var atlas = Plugin.PluginInterface.UiBuilder.FontAtlas;
        Title = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis18));
        Display = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.TrumpGothic34));
        Heading = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.TrumpGothic23));
    }

    public void Dispose()
    {
        Title.Dispose();
        Display.Dispose();
        Heading.Dispose();
    }
}
