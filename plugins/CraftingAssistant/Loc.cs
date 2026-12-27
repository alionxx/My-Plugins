namespace CraftingAssistant;

/// <summary>
/// Idioma do plugin inteiro. T("English", "Português") devolve o texto do idioma escolhido.
/// As abas Planejar e Comprar têm dicionários próprios (Planning.Loc e Buying.Loc) que seguem este mesmo idioma.
/// </summary>
public static class Loc
{
    public static bool Pt { get; set; }
    public static string T(string en, string pt) => Pt ? pt : en;
}
