using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>A luta inteira em campos editáveis, com o resto calculado na hora. A mesma tela serve para a gravação e para o histórico.</summary>
internal static class FightEditor
{
    static float S => Theme.Scale;

    /// <summary>Data, nomes, iniciativa e anotações.</summary>
    public static bool Header(Fight f)
    {
        var changed = false;
        var r = Engine.Compute(f);
        Kit.Row(T("My character", "Meu personagem"), null, () => changed |= Kit.Text("me", f.Me, MathF.Min(280 * S, Kit.Avail), 64, v => f.Me = v));
        Kit.Row(T("Opponent", "Oponente"), T("Rolls are matched by this name. The first name alone also works.", "Os rolls são reconhecidos por este nome. Só o primeiro nome também serve."),
            () => changed |= Kit.Text("opp", f.Opponent, MathF.Min(280 * S, Kit.Avail), 64, v => { f.Opponent = v; f.OpponentWorld = 0; }));
        Kit.Row(T("Initiative: me / opponent", "Iniciativa: eu / oponente"), null, () =>
        {
            changed |= Cell("i1", f.MyInit, f.Rules.InitDie, false, v => f.MyInit = v, 60);
            ImGui.SameLine();
            changed |= Cell("i2", f.OppInit, f.Rules.InitDie, false, v => f.OppInit = v, 60);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(r.InitTie ? Theme.Warning : Theme.TextMute, r.InitTie ? T("Tie: roll again", "Empate: rolem de novo")
                : r.First switch { Side.Me => T("I attack first", "Eu ataco primeiro"), Side.Opponent => T("Opponent attacks first", "Oponente ataca primeiro"), _ => "" });
        });
        Kit.Row(T("Notes", "Anotações"), null, () => changed |= Kit.Text("notes", f.Notes, Kit.Avail, 500, v => f.Notes = v));
        return changed;
    }

    static Turn? noteFor;   // turno com o campo de anotação aberto

    /// <summary>
    /// Um quadro por turno, com as duas trocas na ordem em que acontecem. Em cada troca: quem ataca, os dois rolls e o que deu.
    /// newestFirst põe o turno atual no alto, para a gravação.
    /// </summary>
    public static bool Turns(Fight f, bool newestFirst = false, bool told = false)
    {
        neutral = told;
        var r = Engine.Compute(f);
        var changed = false;
        Turn? remove = null;
        // luta aberta mostra o próximo turno; encerrada, só se pedirem
        var rows = f.Turns.Count;
        if (!r.Ko && f.Bell == BellChoice.None && (rows == 0 || r.Next?.Turn == rows)) rows++;
        for (var i = 0; i < rows; i++)
        {
            var n = newestFirst ? rows - 1 - i : i;
            var extra = n >= f.Turns.Count;
            var t = extra ? new Turn() : f.Turns[n];
            ImGui.PushID(n);
            var edited = TurnRow(f, r, t, n, extra, ref remove);
            ImGui.PopID();
            if (!edited) continue;
            if (extra) f.Turns.Add(t);
            changed = true;
        }
        if (remove != null) { f.Turns.Remove(remove); changed = true; }
        if (!r.Ko && f.Bell != BellChoice.None && Widgets.Button("addTurn", null, T("Add a turn", "Adicionar turno"), ButtonKind.Ghost)) { f.Turns.Add(new Turn()); changed = true; }
        return changed;
    }

    static bool neutral;   // luta narrada: os dois pelo nome, sem "você"

    static string Who(Fight f, Side s) => neutral ? Announcer.Name(f, s) : s == Side.Me ? T("You", "Você") : f.Opponent.Trim() == "" ? T("Opp.", "Opon.") : f.Opponent.Trim().Split(' ')[0];

    static bool TurnRow(Fight f, FightResult r, Turn t, int n, bool extra, ref Turn? remove)
    {
        var x = n < r.Turns.Count ? r.Turns[n] : new TurnResult();
        var edited = false;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = Kit.Avail;
        var line = ImGui.GetTextLineHeight();
        var gap = 8 * S;
        var boxH = line * 2 + 34 * S;
        var tools = 26 * S;
        var hpW = 170 * S;
        var numW = 34 * S;
        var wide = width >= 860 * S;
        var first = r.First ?? Side.Me;

        // nome do turno, HP depois dele e os botões: nas pontas da linha ou, sem espaço, em cima das trocas
        var mid = start.Y + boxH / 2;
        var head = wide ? 0 : line * 2 + 12 * S;
        if (wide)
        {
            var num = (n + 1).ToString();
            var ns = Widgets.FontTextSize(Plugin.Fonts.Section, num);
            using (Plugin.Fonts.Section.Push()) dl.AddText(new Vector2(start.X + (numW - gap - ns.X) / 2, mid - ns.Y / 2), Theme.TextMute.U32(), num);
        }
        else dl.AddText(start + new Vector2(0, line / 2), Theme.TextDim.U32(), T($"Turn {n + 1}", $"Turno {n + 1}"));
        if (x.Counted)
        {
            var hp = wide ? new Vector2(start.X + width - tools - hpW, mid - line - 2 * S) : start + new Vector2(MathF.Max(80 * S, width - tools * 2 - hpW - gap), 0);
            Charts.HpBar(dl, hp, hpW - gap, 62 * S, neutral ? Who(f, Side.Me) : T("Me", "Eu"), x.MyHp, f.Rules.Hp, Charts.Mine);
            Charts.HpBar(dl, hp + new Vector2(0, line + 4 * S), hpW - gap, 62 * S, Who(f, Side.Opponent), x.OppHp, f.Rules.Hp, Charts.Theirs);
        }
        if (!extra)
        {
            bool Tool(string id, FontAwesomeIcon icon, Vector2 at, Vector4 color, string tip)
            {
                ImGui.SetCursorScreenPos(at);
                var hit = ImGui.InvisibleButton("##" + id, new Vector2(tools - 2 * S));
                var hovered = ImGui.IsItemHovered();
                if (hovered) { dl.AddRectFilled(at, at + new Vector2(tools - 2 * S), Theme.Surface3.U32(), 5 * S); Widgets.Tooltip(tip); }
                Widgets.DrawIconCentered(dl, at + new Vector2(tools / 2 - S), icon, hovered ? Theme.Text : color);
                return hit;
            }
            var a = wide ? new Vector2(start.X + width - tools, mid - tools) : start + new Vector2(width - tools * 2, 0);
            var b = wide ? a + new Vector2(0, tools) : a + new Vector2(tools, 0);
            if (Tool("note", FontAwesomeIcon.Pen, a, t.Notes == "" ? Theme.TextMute : Theme.Accent, T("Note on this turn", "Anotação deste turno"))) noteFor = noteFor == t ? null : t;
            if (Tool("del", FontAwesomeIcon.Times, b, Theme.TextMute, T("Removes this turn and moves the next ones up. Hold Ctrl and click.", "Remove este turno e sobe os seguintes. Segure Ctrl e clique.")) && ImGui.GetIO().KeyCtrl) remove = t;
        }

        var boxes = wide ? start + new Vector2(numW, 0) : start + new Vector2(0, head);
        var boxW = wide ? (width - numW - hpW - tools - gap * 3) / 2 : width;
        var second = wide ? boxes + new Vector2(boxW + gap, 0) : boxes + new Vector2(0, boxH + gap);
        edited |= ExchangeBox(f, r, t, x, n, first, boxes, new Vector2(boxW, boxH));
        edited |= ExchangeBox(f, r, t, x, n, Engine.Other(first), second, new Vector2(boxW, boxH));
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, head + (wide ? boxH : boxH * 2 + gap)));

        // o que não cabe nas trocas: especiais ganhos e a anotação
        var indent = wide ? numW : 0;
        var gained = string.Join("   ", new[] { Gained(Who(f, Side.Me), x.MyGained), Gained(Who(f, Side.Opponent), x.OppGained) }.Where(g => g != ""));
        if (gained != "")
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
            ImGui.TextColored(Theme.Accent, gained);
        }
        if (t.Notes != "" || (noteFor == t && !extra))
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
            edited |= Kit.Text("n", t.Notes, Kit.Avail, 200, v => t.Notes = v, T("Note on this turn", "Anotação deste turno"));
        }
        Kit.Gap(2);
        return edited;
    }

    static string Gained(string who, int n) => n <= 0 ? "" : n == 1 ? T($"{who} earned a special", $"{who} ganhou um especial") : T($"{who} earned {n} specials", $"{who} ganhou {n} especiais");

    static bool ExchangeBox(Fight f, FightResult r, Turn t, TurnResult result, int n, Side attacker, Vector2 p, Vector2 size)
    {
        var mine = attacker == Side.Me;
        var x = mine ? result.Mine : result.Theirs;
        var open = r.Next is { } next && next.Turn == n && next.Attacker == attacker;
        var skipped = r.Ko && !x.Valid;   // a luta acabou antes desta troca
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var changed = false;
        dl.AddRectFilled(p, p + size, Theme.Bg.Mix(Theme.Surface, skipped ? 0.7f : 0.3f).Alpha(1).U32(), 7 * S);
        if (open) dl.AddRect(p, p + size, Theme.Accent.U32(), 7 * S, ImDrawFlags.None, 1.5f * S);

        ImGui.PushID((int)attacker);
        var pad = 12 * S;
        float left = p.X + pad, right = p.X + size.X - pad, y = p.Y + 7 * S;
        var me = Who(f, Side.Me);
        var opponent = Who(f, Side.Opponent);

        // linha 1: quem ataca, o especial e o que aconteceu
        var (text, color) = Outcome(x, mine || neutral);
        if (skipped) (text, color) = (T("Not fought", "Não aconteceu"), Theme.TextMute);
        else if (open && !x.Valid) (text, color) = (T("Now", "Agora"), Theme.Accent);
        var tw = ImGui.CalcTextSize(text).X;
        dl.AddText(new Vector2(right - tw, y), color.U32(), text);
        Charts.Dot(dl, new Vector2(left + 4 * S, y + line / 2), mine ? Charts.Mine : Charts.Theirs);
        var title = Widgets.Ellipsize(mine && !neutral ? T("You attack", "Você ataca") : T($"{Who(f, attacker)} attacks", $"{Who(f, attacker)} ataca"), MathF.Max(20 * S, right - left - tw - 30 * S));
        dl.AddText(new Vector2(left + 14 * S, y), (skipped ? Theme.TextMute : Theme.Text).U32(), title);
        var after = left + 14 * S + ImGui.CalcTextSize(title).X + 8 * S;
        changed |= SpecialPill(f, r, t, result, x, n, attacker, new Vector2(after, y - S), right - tw - after - 8 * S);

        // linha 2: os dois rolls, primeiro o de quem ataca
        y += line + 7 * S;
        var cellH = line + 10 * S;
        var cellW = 46 * S;
        var versus = T("vs", "x");
        var vsW = ImGui.CalcTextSize(versus).X + 20 * S;
        var nameW = MathF.Max(0, MathF.Min(MathF.Max(ImGui.CalcTextSize(me).X, ImGui.CalcTextSize(opponent).X) + 8 * S, (right - left - cellW * 2 - vsW) / 2));
        void Roll(float at, Side who, bool attack)
        {
            var value = t.Get(who, attack);
            var won = x.Valid && (attack == (x.Result == Hit.Hit));
            dl.AddText(new Vector2(at, y + 5 * S), Theme.TextMute.U32(), Widgets.Ellipsize(who == Side.Me ? me : opponent, nameW - 6 * S));
            ImGui.SetCursorScreenPos(new Vector2(at + nameW, y));
            changed |= Cell(attack ? "a" : "d", value, f.Rules.RollDie, open && value == null, v => t.Set(who, attack, v), 46, 5, x.Valid && !won);
        }
        Roll(left, attacker, true);
        dl.AddText(new Vector2(left + nameW + cellW + 10 * S, y + 5 * S), Theme.TextMute.U32(), versus);
        Roll(left + nameW + cellW + vsW, Engine.Other(attacker), false);
        ImGui.PopID();
        return changed;
    }

    /// <summary>Etiqueta "+20": só aparece quando há especial usado ou guardado. Nas regras em que se escolhe, clicar liga e desliga.</summary>
    static bool SpecialPill(Fight f, FightResult r, Turn t, TurnResult result, Exchange x, int n, Side attacker, Vector2 p, float room)
    {
        var mine = attacker == Side.Me;
        var toggle = f.Rules.Use == SpecialUse.Toggle;
        var on = toggle ? mine ? t.MySpecial : t.OppSpecial : x.Used;
        var before = n > 0 && n - 1 < r.Turns.Count ? r.Turns[n - 1] : null;
        // já resolvido: o que havia antes dele, ou ganho na primeira troca do turno; por vir: o que há agora
        var stored = x.Valid ? (mine ? before?.MyStored : before?.OppStored) > 0 || (attacker != r.First && (mine ? result.MyGained : result.OppGained) > 0)
            : !r.Ko && f.Bell == BellChoice.None && (mine ? r.MyStored : r.OppStored) > 0;
        if (!on && !(toggle && stored)) return false;
        var text = T($"Special +{f.Rules.Bonus}", $"Especial +{f.Rules.Bonus}");
        if (Widgets.PillSize(text).X > room) text = $"+{f.Rules.Bonus}";
        var size = Widgets.PillSize(text);
        var wasted = on && x.Valid && !x.Used;
        var color = wasted ? Theme.Warning : on ? Theme.Accent : Theme.TextMute;
        var dl = ImGui.GetWindowDrawList();
        ImGui.SetCursorScreenPos(p);
        var clicked = ImGui.InvisibleButton("##special", size);
        var hovered = ImGui.IsItemHovered();
        if (on) Widgets.DrawPill(dl, p, text, color);
        else dl.AddText(p + new Vector2(6, 1) * S, (hovered ? Theme.Text : color).U32(), text);
        if (!on || (hovered && toggle)) dl.AddRect(p, p + size, color.Alpha(hovered ? 0.9f : 0.4f).U32(), 3 * S);
        if (hovered) Widgets.Tooltip(wasted ? T("No special was stored here: no bonus. Click to remove.", "Não havia especial guardado aqui: sem bônus. Clique para tirar.")
            : !toggle ? T("The stored special was used on this attack.", "O especial guardado foi usado neste ataque.")
            : on ? T("Special used on this attack. Click to remove.", "Especial usado neste ataque. Clique para tirar.") : T("Click to use the stored special on this attack.", "Clique para usar o especial guardado neste ataque."));
        if (!clicked || !toggle) return false;
        if (mine) t.MySpecial = !on; else t.OppSpecial = !on;
        return true;
    }

    /// <summary>Campo de um roll. Vazio = ainda não rolou.</summary>
    internal static bool Cell(string id, int? value, int die, bool waiting, Action<int?> set, float width = 50, float padY = 8, bool lost = false)
    {
        var text = value?.ToString() ?? "";
        var odd = value is { } v && (v < 1 || (die > 0 && v > die));
        ImGui.PushStyleColor(ImGuiCol.Text, odd ? Theme.Warning : lost ? Theme.TextMute : Theme.Text);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, padY) * S);
        ImGui.SetNextItemWidth(width * S);
        var edited = ImGui.InputText("##" + id, ref text, 4, ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.AutoSelectAll);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (odd) Kit.Tip(T($"Outside the 1 to {die} die.", $"Fora do dado de 1 a {die}."));
        if (waiting) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Accent.U32(), 6 * S, ImDrawFlags.None, 1.5f * S);
        if (!edited) return false;
        if (text.Trim() == "") set(null);
        else if (int.TryParse(text, out var n) && n >= 0) set(n);
        else return false;
        return true;
    }

    static (string Text, Vector4 Color) Outcome(Exchange x, bool mine) => !x.Valid ? ("", Theme.TextMute) : (x.Result, mine) switch
    {
        (Hit.Hit, true) => (T($"Hit for {x.Damage}", $"Acertou {x.Damage}"), Theme.Success),
        (Hit.Blocked, true) => (T("Blocked", "Bloqueado"), Theme.TextDim),
        (Hit.Countered, true) => (T($"Countered, took {x.CounterDamage}", $"Counter, levou {x.CounterDamage}"), Theme.Danger),
        (Hit.Hit, false) => (T($"Took {x.Damage}", $"Levou {x.Damage}"), Theme.Danger),
        (Hit.Blocked, false) => (T("Defended", "Defendeu"), Theme.Success),
        _ => (T($"Counter for {x.CounterDamage}", $"Counter de {x.CounterDamage}"), Theme.Success),
    };

    /// <summary>Os números de uma luta: os principais e a comparação com o oponente.</summary>
    public static void Numbers(Fight f)
    {
        var s = Stats.Of(f);
        Kit.Heading(T("This fight in numbers", "Esta luta em números"));
        Charts.Tiles(Charts.KeyNumbers(s), Kit.Avail);
        Kit.Gap(4);
        Charts.Compare(f.Me.Trim() == "" ? T("Me", "Eu") : f.Me, f.Opponent.Trim() == "" ? T("Opponent", "Oponente") : f.Opponent, s, f.Rules.RollDie, f.Rules.InitDie);
    }
}
