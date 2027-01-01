using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>Preparar, gravar e encerrar uma luta.</summary>
internal sealed class RecordPage(Session session)
{
    static float S => Theme.Scale;
    static Configuration Cfg => Plugin.Cfg;

    FightStore Store => session.Store;
    string opponent = "";
    uint opponentWorld;
    Rules? draft;
    bool showRules;

    public void Draw()
    {
        if (Store.Recorder is { } rec) DrawLive(rec); else DrawSetup();
    }

    // ===================== preparar =====================
    static string MyName => Cfg.MyName.Trim() != "" ? Cfg.MyName.Trim() : Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.CharacterName : "";

    Rules Draft => draft ??= (Plugin.Venues.Find(v => v.Name == Cfg.LastVenue) ?? Plugin.Venues[0]).Clone();

    /// <summary>A venue mudou na aba Regras: descarta a cópia que estava sendo preparada.</summary>
    public void VenuesChanged() => draft = null;

    public string? StartOnTarget()
    {
        if (Plugin.Targets.Target is not IPlayerCharacter p || p.Address == Plugin.Objs.LocalPlayer?.Address) return null;
        opponent = p.Name.TextValue;
        opponentWorld = p.HomeWorld.RowId;
        var name = opponent;
        Start();
        return name;
    }

    void Start()
    {
        Cfg.LastVenue = Draft.Name;
        Cfg.Save();
        Store.Start(new Fight { Rules = Draft.Clone(), Me = MyName, Opponent = opponent.Trim(), OpponentWorld = opponentWorld });
        opponent = ""; opponentWorld = 0; draft = null; showRules = false;
    }

    void DrawSetup() => Kit.Page("##setup", T("New fight", "Nova luta"), T("Pick the opponent and the rules, then record. The rolls fill themselves in.", "Escolha o oponente e as regras e grave. Os rolls entram sozinhos."), () =>
    {
        Kit.Panel("##who", () =>
        {
            Kit.Row(T("Opponent", "Oponente"), null, () =>
            {
                Kit.Text("opponent", opponent, MathF.Min(280 * S, Kit.Avail), 64, v => { opponent = v; opponentWorld = 0; }, T("Character name", "Nome do personagem"));
                var target = T("Use my target", "Usar meu alvo"); var near = T("Who is nearby", "Quem está perto");
                Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Crosshairs, target));
                if (Widgets.Button("target", FontAwesomeIcon.Crosshairs, target) && Plugin.Targets.Target is IPlayerCharacter p && p.Address != Plugin.Objs.LocalPlayer?.Address)
                    (opponent, opponentWorld) = (p.Name.TextValue, p.HomeWorld.RowId);
                Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Users, near));
                if (Widgets.Button("near", FontAwesomeIcon.Users, near)) ImGui.OpenPopup("##people");
                People(session, "##people", false, (name, world) => (opponent, opponentWorld) = (name, world));
            });
            Kit.Row(T("My character", "Meu personagem"), T("Only the name shown in the log. Your rolls are always recognized.", "Só o nome mostrado no registro. Os seus rolls são sempre reconhecidos."),
                () => { if (Kit.Text("myname", Cfg.MyName, MathF.Min(280 * S, Kit.Avail), 64, v => Cfg.MyName = v, MyName)) Cfg.Changed(); });
        });
        Kit.Panel("##rules", () =>
        {
            Kit.Heading(T("Rules", "Regras"), RulesEditor.Summary(Draft));
            var venues = Plugin.Venues;
            var picked = Kit.Choice("venue", venues.Select(v => v.Name).ToList(), venues.FindIndex(v => v.Name == Draft.Name));
            if (picked >= 0) draft = venues[picked].Clone();
            Kit.Gap(2);
            Widgets.Toggle("showRules", T("Adjust for this fight", "Ajustar para esta luta"), ref showRules, T("Changes here apply only to this fight. To change the venue, use the Rules tab.", "O que mudar aqui vale só para esta luta. Para mudar a venue, use a aba Regras."));
            if (!showRules) return;
            Kit.Gap(2);
            RulesEditor.Draw("draft", Draft);
        });
        if (Widgets.Button("start", FontAwesomeIcon.Circle, T("Start recording", "Começar a gravar"), ButtonKind.Primary, MathF.Min(320 * S, Kit.Avail),
                opponent.Trim() == "" ? T("Choose the opponent first.", "Escolha o oponente primeiro.") : null, opponent.Trim() == "", height: 48 * S)) Start();
    });

    /// <summary>Menu com quem rolou há pouco e quem está por perto.</summary>
    internal static void People(Session session, string popup, bool withMe, Action<string, uint> pick)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        ImGui.SetNextWindowSizeConstraints(new Vector2(260 * S, 0), new Vector2(420 * S, 420 * S));
        if (ImGui.BeginPopup(popup))
        {
            void Person(string name, uint world, string detail)
            {
                if (ImGui.Selectable($"{name}{(detail == "" ? "" : $"  ({detail})")}##{name}{world}{detail}")) pick(name, world);
            }
            if (withMe && Plugin.PlayerState.IsLoaded) Person(Plugin.PlayerState.CharacterName, Plugin.PlayerState.HomeWorld.RowId, T("me", "eu"));
            if (session.Recent.Count > 0)
            {
                Widgets.Muted(T("Rolled recently", "Rolaram há pouco"));
                foreach (var r in session.Recent.ToList()) Person(r.Name, r.World, r.Value.ToString());
                Kit.Gap(4);
            }
            Widgets.Muted(T("Nearby", "Por perto"));
            var mine = Plugin.Objs.LocalPlayer;
            var near = mine == null ? new() : Plugin.Objs.OfType<IPlayerCharacter>().Where(p => p.Address != mine.Address && p.Name.TextValue != "")
                .OrderBy(p => Vector3.DistanceSquared(p.Position, mine.Position)).Take(30).ToList();
            foreach (var p in near) Person(p.Name.TextValue, p.HomeWorld.RowId, "");
            if (near.Count == 0) Widgets.Dim(T("Nobody here.", "Ninguém por aqui."));
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    // ===================== gravando =====================
    void DrawLive(Recorder rec)
    {
        var f = rec.Fight;
        var r = Engine.Compute(f);
        Kit.Page("##live", $"{f.Me} x {f.Opponent}", $"{f.Rules.Name}: {RulesEditor.Summary(f.Rules)}", () =>
        {
            Kit.Panel("##score", () => { DrawScore(f, r); DrawStatus(rec, r); DrawSpecials(f, r); DrawActions(rec, r); });
            Kit.Panel("##turns", () =>
            {
                Kit.Heading(T("Turns", "Turnos"), T("Newest turn first. Click any roll to fix it.", "Turno mais novo primeiro. Clique em qualquer roll para corrigir."));
                if (FightEditor.Turns(f, true)) Store.Changed();
            });
            Kit.Panel("##feed", () => DrawFeed(rec, Store.Changed));
            Kit.Panel("##numbers", () => { FightEditor.Numbers(f); });
            Kit.Panel("##head", () =>
            {
                Kit.Heading(T("Details", "Detalhes"));
                if (FightEditor.Header(f)) Store.Changed();
                Widgets.Toggle("liveRules", T("Edit the rules of this fight", "Editar as regras desta luta"), ref showRules);
                if (showRules && RulesEditor.Draw("live", f.Rules)) Store.Changed();
            });
        });
    }

    internal static void DrawScore(Fight f, FightResult r)
    {
        var gap = 24 * S;
        var w = (Kit.Avail - gap) / 2;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var big = Widgets.FontTextSize(Plugin.Fonts.Huge, "0").Y;
        void One(float x, string name, int hp, int stored, int defs, Vector4 color)
        {
            var p = start + new Vector2(x, 0);
            Charts.Dot(dl, p + new Vector2(4 * S, line / 2), color);
            dl.AddText(p + new Vector2(14 * S, 0), Theme.TextDim.U32(), Widgets.Ellipsize(name, w - 14 * S));
            var frac = f.Rules.Hp > 0 ? (float)hp / f.Rules.Hp : 0;
            using (Plugin.Fonts.Huge.Push()) dl.AddText(p + new Vector2(0, line), (frac > 0.2f ? Theme.Text : Theme.Danger).U32(), hp.ToString());
            Widgets.DrawProgress(dl, p + new Vector2(0, line + big + 4 * S), new Vector2(w, 8 * S), frac, color);
            var info = T($"Specials: {stored}", $"Especiais: {stored}");
            if (f.Rules.DefensesForSpecial > 0) info += T($"   Defenses: {defs}/{f.Rules.DefensesForSpecial}", $"   Defesas: {defs}/{f.Rules.DefensesForSpecial}");
            dl.AddText(p + new Vector2(0, line + big + 18 * S), (stored > 0 ? Theme.Accent : Theme.TextMute).U32(), Widgets.Ellipsize(info, w));
        }
        One(0, f.Me, r.MyHp, r.MyStored, r.MyDefenses, Charts.Mine);
        One(w + gap, f.Opponent, r.OppHp, r.OppStored, r.OppDefenses, Charts.Theirs);
        ImGui.Dummy(new Vector2(Kit.Avail, line * 2 + big + 22 * S));
    }

    static void DrawStatus(Recorder rec, FightResult r)
    {
        var f = rec.Fight;
        static string Die(int d) => d == 0 ? "" : $" (/random {d})";
        string Missing(Func<Side, bool> has) => string.Join(T(" and ", " e "), new[] { Side.Me, Side.Opponent }.Where(s => !has(s)).Select(s => s == Side.Me ? T("you", "você") : f.Opponent));
        string text; var color = Theme.Text;
        if (r.Ko) (text, color) = (T("KO! ", "KO! ") + Kit.Label(r).Text, Kit.Label(r).Color);
        else if (rec.Paused) (text, color) = (T("Paused: new rolls are not counted.", "Pausado: novos rolls não contam."), Theme.Warning);
        else if (r.InitTie) (text, color) = (T("Initiative tied. Both roll again", "Iniciativa empatou. Os dois rolam de novo") + Die(f.Rules.InitDie), Theme.Warning);
        else if (r.First == null) text = T("Initiative. Waiting for ", "Iniciativa. Falta ") + Missing(s => (s == Side.Me ? f.MyInit : f.OppInit) != null) + Die(f.Rules.InitDie);
        else if (r.Next is { } n)
        {
            var turn = n.Turn < f.Turns.Count ? f.Turns[n.Turn] : new Turn();
            text = T($"Turn {n.Turn + 1}, ", $"Turno {n.Turn + 1}, ") + (n.Attacker == Side.Me ? T("you attack", "você ataca") : T($"{f.Opponent} attacks", $"{f.Opponent} ataca"))
                 + T(". Waiting for ", ". Falta ") + Missing(s => turn.Get(s, n.IsAttack(s)) != null) + Die(f.Rules.RollDie);
        }
        else text = "";
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        using (Plugin.Fonts.Section.Push()) { ImGui.PushTextWrapPos(0); ImGui.TextUnformatted(text); ImGui.PopTextWrapPos(); }
        ImGui.PopStyleColor();
    }

    /// <summary>Marca o especial no próximo ataque de cada um, antes do roll.</summary>
    void DrawSpecials(Fight f, FightResult r)
    {
        if (f.Rules.Use != SpecialUse.Toggle || r.Next is not { } next || r.First is not { } first) return;
        void One(Side side, int stored, string label)
        {
            // se o lado que ataca primeiro já atacou neste turno, o próximo ataque dele é no turno seguinte
            var index = side == first && next.Attacker != first ? next.Turn + 1 : next.Turn;
            var turn = index < f.Turns.Count ? f.Turns[index] : null;
            var on = turn != null && (side == Side.Me ? turn.MySpecial : turn.OppSpecial);
            if (stored == 0 && !on) return;
            if (!Widgets.Toggle("sp" + side, label, ref on)) return;
            while (f.Turns.Count <= index) f.Turns.Add(new Turn());
            if (side == Side.Me) f.Turns[index].MySpecial = on; else f.Turns[index].OppSpecial = on;
            Store.Changed();
        }
        One(Side.Me, r.MyStored, T($"Use my special on my next attack (+{f.Rules.Bonus})", $"Usar meu especial no próximo ataque (+{f.Rules.Bonus})"));
        One(Side.Opponent, r.OppStored, T($"{f.Opponent} uses a special on the next attack (+{f.Rules.Bonus})", $"{f.Opponent} usa especial no próximo ataque (+{f.Rules.Bonus})"));
    }

    void DrawActions(Recorder rec, FightResult r)
    {
        Kit.Gap(2);
        var end = r.Ko ? T("Save fight", "Guardar luta") : T("End fight", "Encerrar luta");
        if (Widgets.Button("end", FontAwesomeIcon.Stop, end, ButtonKind.Primary))
        {
            if (r.Ko) { Store.Finish(BellChoice.None); return; }
            ImGui.OpenPopup("##end");
        }
        DrawEndPopup(r);
        var pause = rec.Paused ? T("Resume", "Continuar") : T("Pause", "Pausar");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Pause, pause));
        if (Widgets.Button("pause", rec.Paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, pause)) rec.Paused = !rec.Paused;
        var undo = T("Undo last roll", "Desfazer último roll");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Undo, undo));
        if (Widgets.Button("undo", FontAwesomeIcon.Undo, undo, disabled: !rec.CanUndo) && rec.UndoLast() != null) Store.Changed();
        var drop = T("Discard", "Descartar");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.TrashAlt, drop));
        if (Kit.CtrlButton("drop", FontAwesomeIcon.TrashAlt, drop, T("Throws this fight away.", "Joga esta luta fora."))) Store.Discard();
    }

    void DrawEndPopup(FightResult r)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * S);
        if (ImGui.BeginPopup("##end"))
        {
            Widgets.Muted(T("How did it end?", "Como terminou?"));
            void Option(string label, BellChoice bell)
            {
                if (!Widgets.Button("end" + bell, null, label, bell == BellChoice.ByHp ? ButtonKind.Primary : ButtonKind.Secondary, 300 * S)) return;
                Store.Finish(bell);
                ImGui.CloseCurrentPopup();
            }
            Option(T($"Bell, higher HP wins ({r.MyHp} x {r.OppHp})", $"Sino, maior HP vence ({r.MyHp} x {r.OppHp})"), BellChoice.ByHp);
            Option(T("I won", "Eu venci"), BellChoice.Won);
            Option(T("I lost", "Eu perdi"), BellChoice.Lost);
            Option(T("Draw", "Empate"), BellChoice.Draw);
            Option(T("Save unfinished, continue later", "Guardar sem terminar, continuar depois"), BellChoice.None);
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    internal static void DrawFeed(Recorder rec, Action changed)
    {
        Kit.Heading(T("Rolls read from chat", "Rolls lidos do chat"));
        if (rec.Feed.Count == 0) { Widgets.Dim(T("None yet.", "Nenhum ainda.")); return; }
        foreach (var (e, i) in rec.Feed.Take(8).Select((e, i) => (e, i)).ToList())
        {
            ImGui.AlignTextToFramePadding();
            Widgets.Muted(e.At.ToString("HH:mm:ss"));
            ImGui.SameLine();
            ImGui.TextUnformatted($"{(e.Side == Side.Me ? rec.Fight.Me : rec.Fight.Opponent)}: {e.Value}{(e.Die > 0 ? $" / {e.Die}" : "")}");
            ImGui.SameLine();
            var where = e.Turn == 0 ? T("initiative", "iniciativa") : T($"turn {e.Turn}, {(e.Attack ? "attack" : "defense")}", $"turno {e.Turn}, {(e.Attack ? "ataque" : "defesa")}");
            var (text, color) = e.Status switch
            {
                RollStatus.Used => (where, Theme.Success),
                RollStatus.Tie => (T("initiative, tie", "iniciativa, empate"), Theme.Warning),
                RollStatus.Extra => (T("ignored: already rolled for this exchange", "ignorado: já tinha rolado nesta troca"), Theme.Warning),
                RollStatus.WrongDie => (T("ignored: different die", "ignorado: outro dado"), Theme.Warning),
                RollStatus.Paused => (T("ignored: paused", "ignorado: pausado"), Theme.TextMute),
                RollStatus.Over => (T("ignored: fight is over", "ignorado: a luta acabou"), Theme.TextMute),
                _ => (T("undone", "desfeito"), Theme.TextMute),
            };
            ImGui.TextColored(color, text);
            if (e.CanUndo) continue;
            var use = T("Use it now", "Usar agora");
            Kit.SameLineIf(Widgets.ButtonWidth(null, use));
            if (Widgets.Button($"use{i}", null, use, ButtonKind.Ghost, tooltip: T("Puts this roll in the exchange that is open now, replacing what is there.", "Põe este roll na troca que está aberta agora, no lugar do que estiver lá.")))
            {
                rec.Force(e);
                changed();
            }
        }
    }
}
