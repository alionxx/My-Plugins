namespace FightLog.Core;

public enum DamageRule { Difference, AttackerRoll }
public enum SpecialUse { Auto, Toggle }
public enum BellChoice { None, ByHp, Won, Lost, Draw }
public enum Side { Me, Opponent }

/// <summary>Regras de uma venue. Cada luta guarda a própria cópia: mudar a venue depois não altera lutas antigas.</summary>
public sealed class Rules
{
    public string Name { get; set; } = "";
    /// <summary>Dado da iniciativa (/random N). 0 = aceita qualquer dado.</summary>
    public int InitDie { get; set; } = 100;
    /// <summary>Dado de ataque e defesa (/random N). 0 = aceita qualquer dado.</summary>
    public int RollDie { get; set; } = 100;
    public int Hp { get; set; } = 100;
    public int Bonus { get; set; } = 25;
    /// <summary>Defesas para ganhar um especial. 0 = desligado.</summary>
    public int DefensesForSpecial { get; set; } = 3;
    public bool DefendingSpecialGives { get; set; }
    /// <summary>Cair abaixo deste HP dá um especial. 0 = desligado.</summary>
    public int HpBelow { get; set; }
    public DamageRule Damage { get; set; }
    /// <summary>Atacante que rola 1 leva o roll inteiro do defensor.</summary>
    public bool Counter { get; set; }
    public SpecialUse Use { get; set; }
    /// <summary>Especiais guardados ao mesmo tempo. 0 = sem limite.</summary>
    public int MaxStored { get; set; }
    public string Notes { get; set; } = "";

    public Rules Clone() => (Rules)MemberwiseClone();

    public static List<Rules> Defaults() => new()
    {
        new() { Name = "Dirt and Grime" },
        new() { Name = "UWC", InitDie = 10, RollDie = 50, Bonus = 20, DefendingSpecialGives = true, HpBelow = 10, Counter = true, Use = SpecialUse.Toggle, MaxStored = 1 },
    };
}

/// <summary>Um turno: o meu ataque e a minha defesa. Só os rolls são guardados; o resto é calculado.</summary>
public sealed class Turn
{
    public int? MyAttack { get; set; }
    public int? OppDefense { get; set; }
    public bool MySpecial { get; set; }
    public int? MyDefense { get; set; }
    public int? OppAttack { get; set; }
    public bool OppSpecial { get; set; }
    public string Notes { get; set; } = "";

    public bool Blank => MyAttack == null && OppDefense == null && MyDefense == null && OppAttack == null && !MySpecial && !OppSpecial && Notes == "";

    /// <summary>Roll de um lado: 'attack' diz se é o roll de ataque ou o de defesa dele.</summary>
    public int? Get(Side side, bool attack) => (side, attack) switch
    {
        (Side.Me, true) => MyAttack,
        (Side.Me, false) => MyDefense,
        (Side.Opponent, true) => OppAttack,
        _ => OppDefense,
    };

    public void Set(Side side, bool attack, int? value)
    {
        switch (side, attack)
        {
            case (Side.Me, true): MyAttack = value; break;
            case (Side.Me, false): MyDefense = value; break;
            case (Side.Opponent, true): OppAttack = value; break;
            default: OppDefense = value; break;
        }
    }
}

public sealed class Fight
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; } = DateTime.Now;
    public Rules Rules { get; set; } = new();
    public string Me { get; set; } = "";
    public string Opponent { get; set; } = "";
    /// <summary>Mundo de origem do oponente, quando conhecido (0 = não conferir).</summary>
    public uint OpponentWorld { get; set; }
    /// <summary>Nomes curtos para anunciar. Vazio = primeiro nome.</summary>
    public string MyNick { get; set; } = "";
    public string OppNick { get; set; } = "";
    /// <summary>Mundo de quem está no meu lugar, só em lutas narradas (0 = não conferir).</summary>
    public uint MyWorld { get; set; }
    public int? MyInit { get; set; }
    public int? OppInit { get; set; }
    public BellChoice Bell { get; set; }
    public string Notes { get; set; } = "";
    public List<Turn> Turns { get; set; } = new();
}
