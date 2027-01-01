using System.Globalization;
using System.Text;

namespace FightLog;

/// <summary>Gera dois CSV que o Excel abre direto: um resumo por luta e um com todos os turnos.</summary>
public static class Export
{
    public static string Write(IEnumerable<Fight> fights)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Fight Log");
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        var all = fights.OrderBy(f => f.Date).ToList();

        var sum = new List<object?[]>
        {
            new object?[] { "Fight", "Date", "Venue", "My character", "Opponent", "Who attacked first", "Turns", "Result", "Ended by", "My final HP", "Opponent final HP",
                "Attack damage dealt", "Counter damage dealt", "Total damage dealt", "Attack damage taken", "Counter damage taken", "Total damage taken", "Counters dealt", "Counters taken",
                "Avg my attack rolls", "Avg my defense rolls", "Avg opponent attack rolls", "Avg opponent defense rolls", "Hit rate", "Defense rate", "Avg damage per hit", "Specials gained", "Specials used", "Notes" },
        };
        var turns = new List<object?[]>
        {
            new object?[] { "Fight", "Turn", "My attack roll", "Opponent defense roll", "My bonus", "Result", "Damage dealt", "Counter taken",
                "My defense roll", "Opponent attack roll", "Opponent bonus", "Result", "Damage taken", "Counter dealt", "My HP", "Opponent HP", "Notes" },
        };
        for (var n = 0; n < all.Count; n++)
        {
            var f = all[n]; var r = Engine.Compute(f); var s = Stats.Of(f);
            sum.Add(new object?[] { n + 1, f.Date, f.Rules.Name, f.Me, f.Opponent, r.First?.ToString(), r.TurnsPlayed, r.Outcome, r.Ko ? "KO" : r.ByBell ? "Bell" : "", r.MyHp, r.OppHp,
                s.Dealt, s.CounterDealt, s.TotalDealt, s.Taken, s.CounterTaken, s.TotalTaken, s.CountersDealt, s.CountersTaken,
                s.AvgMyAttack, s.AvgMyDefense, s.AvgOppAttack, s.AvgOppDefense, s.HitRate, s.DefenseRate, s.PerHit, s.MyGained, s.MyUsed, f.Notes });
            for (var i = 0; i < f.Turns.Count; i++)
            {
                var t = f.Turns[i]; var x = r.Turns[i];
                turns.Add(new object?[] { n + 1, i + 1, t.MyAttack, t.OppDefense, x.Mine.Bonus, x.Mine.Valid ? x.Mine.Result : "", x.Mine.Damage, x.Mine.CounterDamage,
                    t.MyDefense, t.OppAttack, x.Theirs.Bonus, x.Theirs.Valid ? x.Theirs.Result : "", x.Theirs.Damage, x.Theirs.CounterDamage, x.MyHp, x.OppHp, t.Notes });
            }
        }
        Save(Path.Combine(dir, $"{stamp} fights.csv"), sum);
        Save(Path.Combine(dir, $"{stamp} turns.csv"), turns);
        return dir;
    }

    static void Save(string path, List<object?[]> rows)
    {
        // separador e vírgula decimal do Windows, que é o que o Excel espera
        var culture = CultureInfo.InstalledUICulture;
        try { culture = new CultureInfo(CultureInfo.CurrentCulture.Name, true); } catch (CultureNotFoundException) { }
        var sep = culture.TextInfo.ListSeparator;
        string Cell(object? v)
        {
            if (v is string t && t.Length > 0 && "=+-@".Contains(t[0])) v = "'" + t;   // texto nunca vira fórmula
            var s = v switch { null => "", double d => d.ToString("0.####", culture), DateTime d => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };
            return s.Contains(sep) || s.IndexOfAny(['"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
        }
        File.WriteAllLines(path, rows.Select(r => string.Join(sep, r.Select(Cell))), new UTF8Encoding(true));
    }
}
