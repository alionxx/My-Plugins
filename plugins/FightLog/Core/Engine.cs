namespace FightLog.Core;

public enum Outcome { None, Ongoing, Win, Loss, Draw }
public enum Hit { None, Hit, Blocked, Countered }

/// <summary>Um ataque já resolvido, do ponto de vista do atacante.</summary>
public readonly record struct Exchange(bool Valid, Hit Result, int Damage, int CounterDamage, int Bonus, bool Used);

public sealed class TurnResult
{
    /// <summary>O meu ataque e o ataque do oponente (a minha defesa).</summary>
    public Exchange Mine, Theirs;
    public int MyHp, OppHp, MyStored, OppStored;
    public int MyGained, OppGained;
    /// <summary>Alguma troca deste turno contou.</summary>
    public bool Counted;
    public bool KoOnFirst;
}

/// <summary>Roll que falta para a luta andar.</summary>
public readonly record struct Slot(int Turn, Side Attacker)
{
    public bool IsAttack(Side s) => s == Attacker;
}

public sealed class FightResult
{
    public Side? First;
    public bool InitTie;
    public readonly List<TurnResult> Turns = new();
    public int MyHp, OppHp, MyStored, OppStored, MyDefenses, OppDefenses;
    public Outcome Outcome;
    public bool Ko, ByBell;
    /// <summary>Próxima troca a completar; null antes da iniciativa ou depois do KO.</summary>
    public Slot? Next;
    public int TurnsPlayed => Turns.Count(t => t.Counted);
}

/// <summary>As regras da planilha Fight Log v6. Recalcula a luta inteira a partir dos rolls.</summary>
public static class Engine
{
    public static FightResult Compute(Fight f)
    {
        var r = f.Rules;
        var res = new FightResult();
        int[] hp = { r.Hp, r.Hp }, stored = { 0, 0 }, defs = { 0, 0 };
        if (f.MyInit is { } a && f.OppInit is { } b)
        {
            if (a == b) res.InitTie = true;
            else res.First = a > b ? Side.Me : Side.Opponent;
        }

        var open = res.First != null && r.Hp > 0;
        for (var i = 0; i < f.Turns.Count; i++)
        {
            var t = f.Turns[i];
            var tr = new TurnResult();
            res.Turns.Add(tr);
            int[] before = { stored[0], stored[1] }, used = { 0, 0 };
            for (var half = 0; half < 2 && open; half++)
            {
                var att = half == 0 ? res.First!.Value : Other(res.First!.Value);
                if (t.Get(att, true) is not { } atk || t.Get(Other(att), false) is not { } def)
                {
                    res.Next = new Slot(i, att);
                    open = false;
                    break;
                }
                var x = Resolve(r, hp, stored, defs, (int)att, atk, def, att == Side.Me ? t.MySpecial : t.OppSpecial);
                if (x.Used) used[(int)att]++;
                if (att == Side.Me) tr.Mine = x; else tr.Theirs = x;
                tr.Counted = true;
                if (hp[0] == 0 || hp[1] == 0) { res.Ko = true; open = false; tr.KoOnFirst = half == 0; }
            }
            tr.MyHp = hp[0]; tr.OppHp = hp[1]; tr.MyStored = stored[0]; tr.OppStored = stored[1];
            tr.MyGained = stored[0] - before[0] + used[0];
            tr.OppGained = stored[1] - before[1] + used[1];
        }
        if (open) res.Next = new Slot(f.Turns.Count, res.First!.Value);

        (res.MyHp, res.OppHp, res.MyStored, res.OppStored, res.MyDefenses, res.OppDefenses) = (hp[0], hp[1], stored[0], stored[1], defs[0], defs[1]);
        if (res.TurnsPlayed > 0)
        {
            res.ByBell = !res.Ko && f.Bell != BellChoice.None;
            res.Outcome = hp[1] == 0 ? Outcome.Win : hp[0] == 0 ? Outcome.Loss : f.Bell switch
            {
                BellChoice.None => Outcome.Ongoing,
                BellChoice.Won => Outcome.Win,
                BellChoice.Lost => Outcome.Loss,
                BellChoice.Draw => Outcome.Draw,
                _ => hp[0] > hp[1] ? Outcome.Win : hp[0] < hp[1] ? Outcome.Loss : Outcome.Draw,
            };
        }
        return res;
    }

    public static Side Other(Side s) => s == Side.Me ? Side.Opponent : Side.Me;

    static Exchange Resolve(Rules r, int[] hp, int[] stored, int[] defs, int att, int atkRoll, int def, bool wants)
    {
        var d = 1 - att;
        var use = stored[att] > 0 && (r.Use == SpecialUse.Auto || wants);
        var atk = atkRoll + (use ? r.Bonus : 0);
        var counter = r.Counter && atkRoll == 1;
        var hit = !counter && atk > def;   // empate: a defesa segura
        var damage = hit ? r.Damage == DamageRule.AttackerRoll ? atk : atk - def : 0;
        var back = counter ? def : 0;
        int oldA = hp[att], oldD = hp[d];
        hp[att] = Math.Max(0, oldA - back);
        hp[d] = Math.Max(0, oldD - damage);

        int gainA = Dropped(r, oldA, hp[att]), gainD = Dropped(r, oldD, hp[d]);
        if (!hit)
        {
            if (use && r.DefendingSpecialGives) gainD++;
            if (r.DefensesForSpecial > 0 && ++defs[d] >= r.DefensesForSpecial) { gainD++; defs[d] = 0; }
        }
        var max = r.MaxStored > 0 ? r.MaxStored : 999;
        stored[att] = Math.Min(max, stored[att] - (use ? 1 : 0) + gainA);
        stored[d] = Math.Min(max, stored[d] + gainD);
        return new Exchange(true, counter ? Hit.Countered : hit ? Hit.Hit : Hit.Blocked, damage, back, use ? r.Bonus : 0, use);
    }

    static int Dropped(Rules r, int before, int now) => r.HpBelow > 0 && now > 0 && now < r.HpBelow && before >= r.HpBelow ? 1 : 0;
}
