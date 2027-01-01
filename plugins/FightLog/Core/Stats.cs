namespace FightLog.Core;

/// <summary>Números de uma ou mais lutas, com as mesmas contas das abas Summary e Stats da planilha. Médias usam o roll puro, sem bônus.</summary>
public sealed class Stats
{
    public int Fights, Wins, Losses, Draws, Kos, Bells, First, Turns;
    public int Attacks, Hits, Dealt, MaxDealt, Defenses, Defended, Taken, MaxTaken;
    public int CountersDealt, CountersTaken, CounterDealt, CounterTaken;
    public int MyGained, MyUsed, OppGained, OppUsed, HitsWithSpecial, MyMax, MyOnes;
    long myAtk, myDef, oppAtk, oppDef, myInit, oppInit;
    int myInits, oppInits;

    public static Stats Of(params Fight[] fights) => Of((IEnumerable<Fight>)fights);

    public static Stats Of(IEnumerable<Fight> fights)
    {
        var s = new Stats();
        foreach (var f in fights) s.Add(f, Engine.Compute(f));
        return s;
    }

    void Add(Fight f, FightResult r)
    {
        if (f.MyInit is { } mi) { myInit += mi; myInits++; }
        if (f.OppInit is { } oi) { oppInit += oi; oppInits++; }
        if (r.TurnsPlayed == 0) return;
        Fights++;
        Turns += r.TurnsPlayed;
        if (r.First == Side.Me) First++;
        if (r.Ko) Kos++; else if (r.ByBell) Bells++;
        if (r.Outcome == Outcome.Win) Wins++; else if (r.Outcome == Outcome.Loss) Losses++; else if (r.Outcome == Outcome.Draw) Draws++;
        for (var i = 0; i < r.Turns.Count; i++)
        {
            var t = f.Turns[i]; var x = r.Turns[i];
            if (x.Mine.Valid)
            {
                Attacks++; myAtk += t.MyAttack!.Value; oppDef += t.OppDefense!.Value;
                Dealt += x.Mine.Damage; MaxDealt = Math.Max(MaxDealt, x.Mine.Damage);
                if (x.Mine.Result == Hit.Hit) { Hits++; if (x.Mine.Used) HitsWithSpecial++; }
                if (x.Mine.Result == Hit.Countered) CountersTaken++;
                CounterTaken += x.Mine.CounterDamage;
                if (x.Mine.Used) MyUsed++;
                Extremes(f, t.MyAttack.Value);
            }
            if (x.Theirs.Valid)
            {
                Defenses++; myDef += t.MyDefense!.Value; oppAtk += t.OppAttack!.Value;
                Taken += x.Theirs.Damage; MaxTaken = Math.Max(MaxTaken, x.Theirs.Damage);
                if (x.Theirs.Result != Hit.Hit) Defended++;
                if (x.Theirs.Result == Hit.Countered) CountersDealt++;
                CounterDealt += x.Theirs.CounterDamage;
                if (x.Theirs.Used) OppUsed++;
                Extremes(f, t.MyDefense.Value);
            }
            MyGained += x.MyGained; OppGained += x.OppGained;
        }
    }

    void Extremes(Fight f, int roll)
    {
        if (roll == f.Rules.RollDie) MyMax++;
        if (roll == 1) MyOnes++;
    }

    static double? Div(double a, double b) => b == 0 ? null : a / b;

    public double? WinRate => Div(Wins, Wins + Losses);
    public double? AvgTurns => Div(Turns, Fights);
    public double? FirstRate => Div(First, Fights);
    public double? AvgMyInit => Div(myInit, myInits);
    public double? AvgOppInit => Div(oppInit, oppInits);
    public double? AvgMyAttack => Div(myAtk, Attacks);
    public double? AvgOppDefense => Div(oppDef, Attacks);
    public double? AvgMyDefense => Div(myDef, Defenses);
    public double? AvgOppAttack => Div(oppAtk, Defenses);
    public double? AvgMine => Div(myAtk + myDef, Attacks + Defenses);
    public double? AvgOpp => Div(oppAtk + oppDef, Attacks + Defenses);
    public double? HitRate => Div(Hits, Attacks);
    public double? DefenseRate => Div(Defended, Defenses);
    public double? PerAttack => Div(Dealt, Attacks);
    public double? PerHit => Div(Dealt, Hits);
    public double? PerDefense => Div(Taken, Defenses);
    public double? PerFailedDefense => Div(Taken, Defenses - Defended);
    public double? PerCounterDealt => Div(CounterDealt, CountersDealt);
    public double? PerCounterTaken => Div(CounterTaken, CountersTaken);
    public double? SpecialHitRate => Div(HitsWithSpecial, MyUsed);
    public double? PerFight(double total) => Div(total, Fights);
    public int TotalDealt => Dealt + CounterDealt;
    public int TotalTaken => Taken + CounterTaken;
}
