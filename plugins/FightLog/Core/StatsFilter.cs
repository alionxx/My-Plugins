namespace FightLog.Core;

/// <summary>Quais lutas entram nas estatísticas. Null = todos. Nomes comparados sem diferenciar maiúsculas.</summary>
public sealed class StatsFilter
{
    public string? Me, Opponent;

    static bool Same(string a, string? b) => b == null || a.Trim().Equals(b, StringComparison.OrdinalIgnoreCase);

    public List<Fight> Apply(IEnumerable<Fight> fights) => fights.Where(f => Same(f.Me, Me) && Same(f.Opponent, Opponent)).ToList();

    /// <summary>Meus personagens, com o número de lutas contra o oponente escolhido.</summary>
    public List<(string Name, int Fights)> Characters(IEnumerable<Fight> fights) => Names(fights.Where(f => Same(f.Opponent, Opponent)), f => f.Me);

    /// <summary>Oponentes enfrentados pelo personagem escolhido.</summary>
    public List<(string Name, int Fights)> Opponents(IEnumerable<Fight> fights) => Names(fights.Where(f => Same(f.Me, Me)), f => f.Opponent);

    static List<(string, int)> Names(IEnumerable<Fight> fights, Func<Fight, string> name) =>
        fights.GroupBy(f => name(f).Trim(), StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count())).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
}
