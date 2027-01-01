namespace FightLog.Core;

/// <summary>Textos para anunciar uma luta no chat, a partir do estado atual. Sempre em inglês por padrão: é o que se usa nas venues.</summary>
public static class Announcer
{
    public const string DefaultHp = "{1} {hp1}hp | {2} {hp2}hp";
    public const string DefaultBlocks = "{1} {blocks1} | {2} {blocks2} | Round {round}";

    public static string Name(Fight f, Side s)
    {
        var (nick, full) = s == Side.Me ? (f.MyNick, f.Me) : (f.OppNick, f.Opponent);
        return nick.Trim() != "" ? nick.Trim() : full.Trim().Split(' ')[0];
    }

    /// <summary>Defesas acumuladas. Com o especial guardado e uso automático, mostra as defesas que o carregaram até ele ser gasto.</summary>
    public static int Blocks(Fight f, FightResult r, Side s)
    {
        var (defs, stored) = s == Side.Me ? (r.MyDefenses, r.MyStored) : (r.OppDefenses, r.OppStored);
        return f.Rules.Use == SpecialUse.Auto ? defs + stored * f.Rules.DefensesForSpecial : defs;
    }

    static string BlockText(Fight f, FightResult r, Side s)
    {
        var n = Blocks(f, r, s);
        var stored = s == Side.Me ? r.MyStored : r.OppStored;
        return (n == 1 ? "1 block" : $"{n} blocks") + (f.Rules.Use == SpecialUse.Toggle && stored > 0 ? " + LB" : "");
    }

    public static string Fill(string template, Fight f, FightResult r)
    {
        // numa passada só: um nome com chaves não vira código
        return System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)\}", m => m.Groups[1].Value switch
        {
            "1" => Name(f, Side.Me),
            "2" => Name(f, Side.Opponent),
            "hp1" => r.MyHp.ToString(),
            "hp2" => r.OppHp.ToString(),
            "blocks1" => BlockText(f, r, Side.Me),
            "blocks2" => BlockText(f, r, Side.Opponent),
            "round" => r.TurnsPlayed.ToString(),
            _ => m.Value,
        });
    }

    /// <summary>Frases prontas que combinam com o momento da luta.</summary>
    public static List<string> Lines(Fight f, FightResult r)
    {
        var lines = new List<string>();
        string N(Side s) => Name(f, s);
        if (r.First is not { } first)
        {
            lines.Add($"{f.Me.Trim()} versus {f.Opponent.Trim()}!");
            var die = f.Rules.InitDie > 0 ? $"/random {f.Rules.InitDie}" : "/random";
            lines.Add(r.InitTie ? $"It's a tie! Fighters, {die} again for initiative!" : $"Fighters, please roll {die} for your initiative!");
            return lines;
        }
        if (r.TurnsPlayed == 0)
        {
            lines.Add($"{N(first)} goes first!");
            lines.Add("Ready? FIGHT!");
            return lines;
        }
        var turn = r.Turns.FindLast(t => t.Counted)!;
        var second = Engine.Other(first);
        var attacker = (second == Side.Me ? turn.Mine : turn.Theirs).Valid ? second : first;
        var x = attacker == Side.Me ? turn.Mine : turn.Theirs;
        string a = N(attacker), d = N(Engine.Other(attacker));
        lines.Add(x.Result switch
        {
            Hit.Hit => x.Used ? $"{a} lands a LIMIT BREAK on {d} for {x.Damage} damage!" : $"{a} hits {d} for {x.Damage} damage!",
            Hit.Countered => $"{d} COUNTERS {a} for {x.CounterDamage} damage!",
            _ => x.Used ? $"{d} blocks {a}'s LIMIT BREAK!" : $"{d} blocks {a}'s attack!",
        });
        if (r.Ko) { lines.Add($"{(r.OppHp == 0 ? f.Me : f.Opponent).Trim()} WINS!"); return lines; }
        foreach (var (s, stored) in new[] { (Side.Me, r.MyStored), (Side.Opponent, r.OppStored) })
            if (stored > 0) lines.Add($"{N(s)} HAS LIMIT BREAK! +{f.Rules.Bonus} to the next attack!");
        return lines;
    }

    /// <summary>A mesma luta vista pelo outro lado.</summary>
    public static Fight Swapped(Fight f) => new()
    {
        Date = f.Date, Rules = f.Rules.Clone(), Me = f.Opponent, Opponent = f.Me, MyInit = f.OppInit, OppInit = f.MyInit, MyNick = f.OppNick, OppNick = f.MyNick, Notes = f.Notes,
        Bell = f.Bell switch { BellChoice.Won => BellChoice.Lost, BellChoice.Lost => BellChoice.Won, var b => b },
        Turns = f.Turns.Select(t => new Turn { MyAttack = t.OppAttack, OppDefense = t.MyDefense, MySpecial = t.OppSpecial, MyDefense = t.OppDefense, OppAttack = t.MyAttack, OppSpecial = t.MySpecial, Notes = t.Notes }).ToList(),
    };
}
