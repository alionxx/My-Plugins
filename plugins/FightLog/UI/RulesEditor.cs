namespace FightLog.UI;

/// <summary>Campos das regras, usados na venue, antes de gravar e dentro de cada luta.</summary>
internal static class RulesEditor
{
    public static bool Draw(string id, Rules r)
    {
        var changed = false;
        var off = T("0 = off.", "0 = desligado.");
        var anyDie = T("The number after /random. 0 accepts any die.", "O número depois do /random. 0 aceita qualquer dado.");
        void Num(string label, string? tip, string key, int value, int min, int max, Action<int> set) => Kit.Row(label, tip, () => changed |= Kit.Int(id + key, value, min, max, set));
        void Pick(string label, string? tip, string key, string[] options, int value, Action<int> set) => Kit.Row(label, tip, () =>
        {
            var p = Kit.Choice(id + key, options, value);
            if (p >= 0) { set(p); changed = true; }
        });
        var noYes = new[] { T("No", "Não"), T("Yes", "Sim") };

        Num(T("Initiative die", "Dado da iniciativa"), anyDie, "init", r.InitDie, 0, 999, v => r.InitDie = v);
        Num(T("Attack and defense die", "Dado de ataque e defesa"), anyDie, "roll", r.RollDie, 0, 999, v => r.RollDie = v);
        Num(T("Starting HP", "HP inicial"), null, "hp", r.Hp, 1, 99999, v => r.Hp = v);
        Pick(T("Damage", "Dano"), T("Difference: attacker total minus defender roll. A tie holds the defense.", "Diferença: total do atacante menos o roll do defensor. Empate: a defesa segura."), "dmg",
            new[] { T("Difference", "Diferença"), T("Attacker's roll", "Roll do atacante") }, (int)r.Damage, v => r.Damage = (DamageRule)v);
        Pick(T("Counter when attacker rolls 1", "Counter se o atacante rolar 1"), T("The attack fails and the attacker takes the defender's whole roll.", "O ataque falha e o atacante leva o roll inteiro do defensor."), "ctr", noYes, r.Counter ? 1 : 0, v => r.Counter = v == 1);
        Num(T("Special bonus", "Bônus do especial"), null, "bonus", r.Bonus, 0, 999, v => r.Bonus = v);
        Num(T("Defenses for a special", "Defesas para um especial"), off, "defs", r.DefensesForSpecial, 0, 99, v => r.DefensesForSpecial = v);
        Pick(T("Defending a special gives one", "Defender um especial dá outro"), null, "dsp", noYes, r.DefendingSpecialGives ? 1 : 0, v => r.DefendingSpecialGives = v == 1);
        Num(T("Special when HP drops below", "Especial ao cair abaixo de (HP)"), off, "low", r.HpBelow, 0, 99999, v => r.HpBelow = v);
        Pick(T("Using a special", "Uso do especial"), T("Automatic: spent on the next attack. By choice: stays stored until you mark it.", "Automático: gasto no próximo ataque. Por escolha: fica guardado até você marcar."), "use",
            new[] { T("Automatic", "Automático"), T("By choice", "Por escolha") }, (int)r.Use, v => r.Use = (SpecialUse)v);
        Num(T("Specials stored at once", "Especiais guardados"), T("0 = no limit.", "0 = sem limite."), "max", r.MaxStored, 0, 99, v => r.MaxStored = v);
        return changed;
    }

    public static string Summary(Rules r)
    {
        static string Die(int d) => d == 0 ? "/random" : $"/random {d}";
        return T($"Initiative {Die(r.InitDie)}, rolls {Die(r.RollDie)}, {r.Hp} HP, special +{r.Bonus}{(r.Counter ? ", counter on 1" : "")}",
                 $"Iniciativa {Die(r.InitDie)}, rolls {Die(r.RollDie)}, {r.Hp} HP, especial +{r.Bonus}{(r.Counter ? ", counter no 1" : "")}");
    }
}
