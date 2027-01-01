namespace FightLog;

/// <summary>Idioma do plugin. T("English", "Português") devolve o texto do idioma escolhido.</summary>
public static class Loc
{
    public static bool Pt { get; set; }
    public static string T(string en, string pt) => Pt ? pt : en;
}
