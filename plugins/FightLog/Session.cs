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
        if (Store.Recorder is not { } rec) return;
        Side side;
        if (roll.Self) side = Side.Me;
        else if (IsOpponent(rec.Fight, roll)) side = Side.Opponent;
        else return;

        var before = Engine.Compute(rec.Fight).Ko;
        rec.Add(side, roll.Value, roll.Die, Plugin.Cfg.Extra);
        Store.Save();
        var now = Engine.Compute(rec.Fight);
        if (!before && now.Ko && Plugin.Cfg.Announce)
            Plugin.Chat.Print(T($"KO! {(now.OppHp == 0 ? rec.Fight.Me : rec.Fight.Opponent)} wins. Open /fightlog to save the fight.",
                                $"KO! Vitória de {(now.OppHp == 0 ? rec.Fight.Me : rec.Fight.Opponent)}. Abra /fightlog para guardar a luta."), "Fight Log");
    }

    /// <summary>Confere nome e mundo. Um nome digitado sem sobrenome vale pelo primeiro nome.</summary>
    static bool IsOpponent(Fight f, SeenRoll r)
    {
        if (f.OpponentWorld != 0 && r.World != 0 && f.OpponentWorld != r.World) return false;
        var name = f.Opponent.Trim();
        if (name == "") return false;
        return string.Equals(name, r.Name, StringComparison.OrdinalIgnoreCase)
            || (!name.Contains(' ') && string.Equals(name, r.Name.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
    }
}
