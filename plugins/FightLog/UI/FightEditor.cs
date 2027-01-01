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

    public static bool Turns(Fight f)
    {
        var r = Engine.Compute(f);
        var changed = false;
        Turn? remove = null;
        var rows = f.Turns.Count;
        // uma linha livre no fim para digitar à mão
        if (!r.Ko && (rows == 0 || !f.Turns[^1].Blank)) rows++;
        var frame = ImGui.GetFrameHeight();
        var rowH = frame + 6 * S;
        var size = new Vector2(0, rowH * rows + ImGui.GetTextLineHeight() * 2 + 34 * S);
        // colunas apertadas; as anotações ficam com a largura que sobrar
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 3) * S);
        float[] widths = { 20, 50, 50, 50, 84, 42, 4, 50, 50, 50, 84, 42, 4, 36, 40, 0, 30 };
        var noteW = MathF.Max(110 * S, Kit.Avail - (widths.Sum() + widths.Length * 8 + 4) * S);
        widths[15] = noteW / S;
        var open = ImGui.BeginTable("##turns", 17, ImGuiTableFlags.ScrollX | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings, size);
        ImGui.PopStyleVar();
        if (!open) return false;

        string Order(Side s) => r.First == null ? "" : r.First == s ? T(" (1st)", " (1º)") : T(" (2nd)", " (2º)");
        var special = T("Special", "Especial");
        var me = T("Me", "Eu"); var opp = T("Opp.", "Opon."); var result = T("Result", "Resultado"); var dmg = T("Damage", "Dano");
        string[] top = { "", T("MY ATTACK", "MEU ATAQUE") + Order(Side.Me), "", "", "", "", "", T("MY DEFENSE", "MINHA DEFESA") + Order(Side.Opponent), "", "", "", "", "", "HP", "", "", "" };
        string[] heads = { "#", me, opp, special, result, dmg, "", me, opp, special, result, dmg, "", me, opp, T("Specials and notes", "Especiais e anotações"), "" };
        for (var i = 0; i < heads.Length; i++) ImGui.TableSetupColumn($"##c{i}", ImGuiTableColumnFlags.WidthFixed, widths[i] * S);
        ImGui.TableSetupScrollFreeze(1, 0);
        foreach (var line in new[] { top, heads })
        {
            ImGui.TableNextRow();
            for (var i = 0; i < line.Length; i++)
            {
                ImGui.TableSetColumnIndex(i);
                if (line[i] == "") continue;
                // o título de cada bloco passa por cima das colunas dele
                if (line == top)
                {
                    var p = ImGui.GetCursorScreenPos();
                    var dl = ImGui.GetWindowDrawList();
                    dl.PushClipRect(p, p + new Vector2(250 * S, ImGui.GetTextLineHeight() + 2 * S), false);
                    dl.AddText(p, Theme.TextDim.U32(), line[i]);
                    dl.PopClipRect();
                    ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight()));
                }
                else Widgets.Muted(line[i]);
            }
        }

        for (var n = 0; n < rows; n++)
        {
            var extra = n >= f.Turns.Count;
            var t = extra ? new Turn() : f.Turns[n];
            var x = n < r.Turns.Count ? r.Turns[n] : new TurnResult();
            var edited = false;
            bool Waiting(Side s, bool attack) => r.Next is { } next && next.Turn == n && t.Get(s, attack) == null && next.IsAttack(s) == attack;
            ImGui.PushID(n);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
            void At(int c) { ImGui.TableSetColumnIndex(c); ImGui.AlignTextToFramePadding(); }

            At(0); Widgets.Muted((n + 1).ToString());
            At(1); edited |= Cell("a", t.MyAttack, f.Rules.RollDie, Waiting(Side.Me, true), v => t.MyAttack = v);
            At(2); edited |= Cell("b", t.OppDefense, f.Rules.RollDie, Waiting(Side.Opponent, false), v => t.OppDefense = v);
            At(3); edited |= Special("s1", f, t.MySpecial, x.Mine, v => t.MySpecial = v);
            At(4); ResultText(x.Mine, true);
            At(5); Damage(x.Mine, Theme.Success, Theme.Danger);
            At(7); edited |= Cell("c", t.MyDefense, f.Rules.RollDie, Waiting(Side.Me, false), v => t.MyDefense = v);
            At(8); edited |= Cell("d", t.OppAttack, f.Rules.RollDie, Waiting(Side.Opponent, true), v => t.OppAttack = v);
            At(9); edited |= Special("s2", f, t.OppSpecial, x.Theirs, v => t.OppSpecial = v);
            At(10); ResultText(x.Theirs, false);
            At(11); Damage(x.Theirs, Theme.Danger, Theme.Success);
            if (x.Counted)
            {
                At(13); ImGui.TextUnformatted(x.MyHp.ToString());
                At(14); ImGui.TextUnformatted(x.OppHp.ToString());
            }
            At(15);
            var events = Events(f, t, x);
            var room = noteW;
            if (events != "")
            {
                var shown = Widgets.Ellipsize(events, noteW * 0.6f);
                Widgets.Dim(shown);
                Kit.Tip(events);
                ImGui.SameLine();
                room -= ImGui.CalcTextSize(shown).X + ImGui.GetStyle().ItemSpacing.X;
            }
            edited |= Kit.Text("n", t.Notes, room, 200, v => t.Notes = v);
            At(16);
            if (!extra && Kit.CtrlButton("del", FontAwesomeIcon.Times, null, T("Removes this turn and moves the next ones up.", "Remove este turno e sobe os seguintes."))) remove = t;
            ImGui.PopID();

            if (!edited) continue;
            if (extra) f.Turns.Add(t);
            changed = true;
        }
        ImGui.EndTable();
        if (remove != null) { f.Turns.Remove(remove); changed = true; }
        return changed;
    }

    /// <summary>Campo de um roll. Vazio = ainda não rolou.</summary>
    static bool Cell(string id, int? value, int die, bool waiting, Action<int?> set, float width = 50)
    {
        var text = value?.ToString() ?? "";
        var odd = value is { } v && (v < 1 || (die > 0 && v > die));
        if (odd) ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, ImGui.GetStyle().FramePadding.Y / S) * S);
        ImGui.SetNextItemWidth(width * S);
        var edited = ImGui.InputText("##" + id, ref text, 4, ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.AutoSelectAll);
        ImGui.PopStyleVar();
        if (odd) { ImGui.PopStyleColor(); Kit.Tip(T($"Outside the 1 to {die} die.", $"Fora do dado de 1 a {die}.")); }
        if (waiting) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Accent.U32(), 6 * S, ImDrawFlags.None, 1.5f * S);
        if (!edited) return false;
        if (text.Trim() == "") set(null);
        else if (int.TryParse(text, out var n) && n >= 0) set(n);
        else return false;
        return true;
    }

    static bool Special(string id, Fight f, bool on, Exchange x, Action<bool> set)
    {
        if (f.Rules.Use == SpecialUse.Auto)
        {
            if (x.Used) ImGui.TextColored(Theme.Accent, $"+{x.Bonus}");
            return false;
        }
        var v = on;
        var changed = ImGui.Checkbox("##" + id, ref v);
        Kit.Tip(T("Uses the stored special on this attack.", "Usa o especial guardado neste ataque."));
        if (changed) set(v);
        if (on && x.Valid && !x.Used)
        {
            ImGui.SameLine(0, 3 * S);
            ImGui.TextColored(Theme.Warning, "!");
            Kit.Tip(T("No special was stored here: no bonus.", "Não havia especial guardado aqui: sem bônus."));
        }
        return changed;
    }

    static void ResultText(Exchange x, bool mine)
    {
        if (!x.Valid) return;
        var (text, color) = (x.Result, mine) switch
        {
            (Hit.Hit, true) => (T("Hit", "Acertou"), Theme.Success),
            (Hit.Blocked, true) => (T("Blocked", "Bloqueado"), Theme.TextDim),
            (Hit.Countered, true) => (T("Countered", "Levou counter"), Theme.Danger),
            (Hit.Hit, false) => (T("Got hit", "Levou"), Theme.Danger),
            (Hit.Blocked, false) => (T("Defended", "Defendeu"), Theme.Success),
            _ => ("Counter!", Theme.Success),
        };
        ImGui.TextColored(color, Widgets.Ellipsize(text, 82 * S));
    }

    static void Damage(Exchange x, Vector4 normal, Vector4 counter)
    {
        if (!x.Valid) return;
        if (x.CounterDamage > 0) { ImGui.TextColored(counter, $"{x.CounterDamage} C"); Kit.Tip(T("Counter damage to the attacker.", "Dano de counter no atacante.")); }
        else ImGui.TextColored(x.Damage > 0 ? normal : Theme.TextMute, x.Damage.ToString());
    }

    static string Events(Fight f, Turn t, TurnResult x)
    {
        var parts = new List<string>();
        void Add(string who, bool used, int gained)
        {
            if (used) parts.Add(T($"{who}: used +{f.Rules.Bonus}", $"{who}: usou +{f.Rules.Bonus}"));
            if (gained > 0) parts.Add(T($"{who}: gained {gained}", $"{who}: ganhou {gained}"));
        }
        Add(T("Me", "Eu"), x.Mine.Used, x.MyGained);
        Add(T("Opp.", "Opon."), x.Theirs.Used, x.OppGained);
        if (x.KoOnFirst && t.MyAttack != null && t.MyDefense != null) parts.Add(T("KO on the 1st exchange", "KO na 1ª troca"));
        return string.Join(", ", parts);
    }

    public static void Numbers(Fight f)
    {
        var s = Stats.Of(f);
        Kit.Numbers(
            (T("Avg of my rolls", "Média dos meus rolls"), Kit.Num(s.AvgMine)),
            (T("Avg my attack", "Média do meu ataque"), Kit.Num(s.AvgMyAttack)),
            (T("Avg my defense", "Média da minha defesa"), Kit.Num(s.AvgMyDefense)),
            (T("Avg of opponent rolls", "Média do oponente"), Kit.Num(s.AvgOpp)),
            (T("Avg opponent attack", "Média do ataque dele"), Kit.Num(s.AvgOppAttack)),
            (T("Avg opponent defense", "Média da defesa dele"), Kit.Num(s.AvgOppDefense)),
            (T("My hit rate", "Meus acertos"), Kit.Pct(s.HitRate)),
            (T("My defense rate", "Minhas defesas"), Kit.Pct(s.DefenseRate)),
            (T("Damage per hit", "Dano por acerto"), Kit.Num(s.PerHit)),
            (T("Damage per hit taken", "Dano por golpe levado"), Kit.Num(s.PerFailedDefense)),
            (T("Total dealt / taken", "Total causado / levado"), $"{s.TotalDealt} / {s.TotalTaken}"),
            (T("Counters dealt / taken", "Counters dados / levados"), $"{s.CountersDealt} / {s.CountersTaken}"));
    }
}
