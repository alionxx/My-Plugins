namespace ArtisanAssister;

/// <summary>Idioma da interface. T("English", "Português") devolve o texto do idioma escolhido nas configurações.</summary>
public static class Loc
{
    public static bool Pt;
    public static string T(string en, string pt) => Pt ? pt : en;
}
