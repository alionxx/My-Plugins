namespace FightLog.Core;

/// <summary>Quais lutas entram nas estatísticas. Cada campo preenchido filtra; null é ignorado. Nomes comparados sem diferenciar maiúsculas.</summary>
public sealed class StatsFilter
{
    public string? Me, Opponent, Venue;

    public bool Any => Me != null || Opponent != null || Venue != null;
    public void Clear() => Me = Opponent = Venue = null;

    static bool Same(string a, string? b) => b == null || a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
    static IEnumerable<Fight> Where(IEnumerable<Fight> fights, string? me, string? opponent, string? venue) =>
        fights.Where(f => Same(f.Me, me) && Same(f.Opponent, opponent) && Same(f.Rules.Name, venue));

    public List<Fight> Apply(IEnumerable<Fight> fights) => Where(fights, Me, Opponent, Venue).ToList();

    // Opções de cada bloco: só o que existe com os outros dois blocos como estão, com o número de lutas.
    public List<(string Name, int Fights)> Characters(IEnumerable<Fight> fights) => Names(Where(fights, null, Opponent, Venue), f => f.Me);
    public List<(string Name, int Fights)> Opponents(IEnumerable<Fight> fights) => Names(Where(fights, Me, null, Venue), f => f.Opponent);
    public List<(string Name, int Fights)> Venues(IEnumerable<Fight> fights) => Names(Where(fights, Me, Opponent, null), f => f.Rules.Name);

    static List<(string, int)> Names(IEnumerable<Fight> fights, Func<Fight, string> name) =>
        fights.GroupBy(f => name(f).Trim(), StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count())).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
}
