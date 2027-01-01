namespace FightLog;

/// <summary>Liga os rolls do chat à luta que está sendo gravada.</summary>
public sealed class Session(FightStore store)
{
    public FightStore Store { get; } = store;
    /// <summary>Quem rolou por último por perto, para escolher o oponente com um clique.</summary>
    public List<SeenRoll> Recent { get; } = new();

    public void OnRoll(SeenRoll roll)
    {
        if (!roll.Self)
        {
            Recent.RemoveAll(r => r.Name == roll.Name && r.World == roll.World);
            Recent.Insert(0, roll);
            if (Recent.Count > 12) Recent.RemoveAt(Recent.Count - 1);
        }
        if (Place(roll)) Store.RollAdded();
    }

    /// <summary>Leva o roll para a luta narrada e para a minha. Responde se alguma delas recebeu.</summary>
    bool Place(SeenRoll roll)
    {
        var used = false;
        if (Store.Announcing is { } told)
        {
            var g = told.Fight;
            Side? who = Matches(g.Me, g.MyWorld, roll) ? Side.Me : Matches(g.Opponent, g.OpponentWorld, roll) ? Side.Opponent : null;
            if (who is { } s) { told.Add(s, roll.Value, roll.Die, Plugin.Cfg.Extra); used = true; }
        }
        if (Store.Recorder is not { } rec) return used;
        Side side;
        if (roll.Self) side = Side.Me;
        else if (Matches(rec.Fight.Opponent, rec.Fight.OpponentWorld, roll)) side = Side.Opponent;
        else return used;

        var before = Engine.Compute(rec.Fight).Ko;
        rec.Add(side, roll.Value, roll.Die, Plugin.Cfg.Extra);
        var now = Engine.Compute(rec.Fight);
        if (!before && now.Ko && Plugin.Cfg.Announce)
            Plugin.Chat.Print(T($"KO! {(now.OppHp == 0 ? rec.Fight.Me : rec.Fight.Opponent)} wins. Open /fightlog to save the fight.",
                                $"KO! Vitória de {(now.OppHp == 0 ? rec.Fight.Me : rec.Fight.Opponent)}. Abra /fightlog para guardar a luta."), "Fight Log");
        return true;
    }

    /// <summary>Confere nome e mundo. Um nome digitado sem sobrenome vale pelo primeiro nome.</summary>
    static bool Matches(string fighter, uint world, SeenRoll r)
    {
        if (world != 0 && r.World != 0 && world != r.World) return false;
        var name = fighter.Trim();
        if (name == "") return false;
        return string.Equals(name, r.Name, StringComparison.OrdinalIgnoreCase)
            || (!name.Contains(' ') && string.Equals(name, r.Name.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
    }
}
