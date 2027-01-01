namespace FightLog.Core;

/// <summary>O que fazer quando alguém rola de novo antes de o outro completar a troca.</summary>
public enum ExtraRoll { Ignore, Replace, Queue }

public enum RollStatus { Used, Extra, WrongDie, Tie, Paused, Over, Undone }

/// <summary>Um roll que apareceu no chat durante a gravação, e onde ele foi parar.</summary>
public sealed class RollEvent
{
    public DateTime At = DateTime.Now;
    public Side Side;
    public int Value;
    /// <summary>Dado usado; 0 quando foi /random sem número.</summary>
    public int Die;
    public RollStatus Status;
    /// <summary>Turno (a partir de 1) em que entrou; 0 = iniciativa.</summary>
    public int Turn;
    public bool Attack;
    internal Action? Undo;
    internal int Order;
    public bool CanUndo => Undo != null;
}

/// <summary>Coloca cada roll no lugar certo da luta. Não conhece o jogo: recebe quem rolou, o valor e o dado.</summary>
public sealed class Recorder(Fight fight)
{
    const int FeedLimit = 200;

    public Fight Fight { get; } = fight;
    public bool Paused { get; set; }
    /// <summary>Do mais novo para o mais antigo.</summary>
    public List<RollEvent> Feed { get; } = new();

    public RollEvent Add(Side side, int value, int die, ExtraRoll extra)
    {
        var e = new RollEvent { Side = side, Value = value, Die = die };
        if (Paused) e.Status = RollStatus.Paused;
        else Place(e, extra, false);
        Feed.Insert(0, e);
        if (Feed.Count > FeedLimit) Feed.RemoveAt(Feed.Count - 1);
        return e;
    }

    /// <summary>Usa um roll ignorado no lugar que está em aberto agora, por cima do que houver.</summary>
    public void Force(RollEvent e)
    {
        if (e.Undo == null) Place(e, ExtraRoll.Replace, true);
    }

    public bool CanUndo => Feed.Any(e => e.CanUndo);

    /// <summary>Desfaz o último roll anotado.</summary>
    public RollEvent? UndoLast()
    {
        var e = Feed.Where(x => x.CanUndo).MaxBy(x => x.Order);
        if (e == null) return null;
        e.Undo!();
        e.Undo = null;
        e.Status = RollStatus.Undone;
        return e;
    }

    int order;

    void Place(RollEvent e, ExtraRoll extra, bool force)
    {
        var now = Engine.Compute(Fight);
        if (now.Ko) { e.Status = RollStatus.Over; return; }
        if (now.First == null) { PlaceInit(e, extra, force, now.InitTie); return; }
        if (!force && !DieOk(Fight.Rules.RollDie, e.Die)) { e.Status = RollStatus.WrongDie; return; }
        if (now.Next is not { } slot) { e.Status = RollStatus.Over; return; }

        // cada lado rola uma vez por troca; se o dele já está preenchido, é um roll a mais
        if (Filled(slot, e.Side))
        {
            if (extra == ExtraRoll.Ignore) { e.Status = RollStatus.Extra; return; }
            if (extra == ExtraRoll.Queue)
            {
                do slot = After(slot, now.First.Value); while (Filled(slot, e.Side));
            }
        }
        while (Fight.Turns.Count <= slot.Turn) Fight.Turns.Add(new Turn());
        var turn = Fight.Turns[slot.Turn];
        var attack = slot.IsAttack(e.Side);
        var old = turn.Get(e.Side, attack);
        turn.Set(e.Side, attack, e.Value);
        Done(e, slot.Turn + 1, attack, () => turn.Set(e.Side, attack, old));
    }

    void PlaceInit(RollEvent e, ExtraRoll extra, bool force, bool tie)
    {
        if (!force && !DieOk(Fight.Rules.InitDie, e.Die)) { e.Status = RollStatus.WrongDie; return; }
        var (mine, theirs) = (Fight.MyInit, Fight.OppInit);
        if (tie) { Fight.MyInit = null; Fight.OppInit = null; }   // empatou: os dois rolam de novo
        var old = e.Side == Side.Me ? Fight.MyInit : Fight.OppInit;
        if (old != null && extra != ExtraRoll.Replace) { e.Status = RollStatus.Extra; return; }
        if (e.Side == Side.Me) Fight.MyInit = e.Value; else Fight.OppInit = e.Value;
        Done(e, 0, false, () => { Fight.MyInit = mine; Fight.OppInit = theirs; });
        if (Fight.MyInit != null && Fight.MyInit == Fight.OppInit) e.Status = RollStatus.Tie;
    }

    void Done(RollEvent e, int turn, bool attack, Action undo)
    {
        e.Status = RollStatus.Used; e.Turn = turn; e.Attack = attack; e.Undo = undo; e.Order = ++order;
    }

    bool Filled(Slot s, Side side) => s.Turn < Fight.Turns.Count && Fight.Turns[s.Turn].Get(side, s.IsAttack(side)) != null;

    static Slot After(Slot s, Side first) => s.Attacker == first ? new Slot(s.Turn, Engine.Other(first)) : new Slot(s.Turn + 1, first);

    static bool DieOk(int expected, int die) => expected == 0 || expected == die;
}
