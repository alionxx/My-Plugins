using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>Narrador: acompanha dois lutadores quaisquer e monta os shouts para colar no chat. Não envia nada sozinho.</summary>
internal sealed class AnnouncePage(Session session, Action<Fight> saved)
{
    static float S => Theme.Scale;
    static Configuration Cfg => Plugin.Cfg;
    FightStore Store => session.Store;

    static readonly string[] Channels = { "/sh", "/y", "/s", "/p", "" };
    readonly (string Name, uint World)[] pick = { ("", 0), ("", 0) };
    Rules? rules;
    bool showRules, showText;
    string copied = "";

    public void Draw()
    {
        if (Store.Announcing is { } rec) DrawLive(rec); else DrawSetup();
    }

    // ===================== preparar =====================
    void DrawSetup() => Kit.Page("##announceSetup", T("Announcer", "Narrador"), T("Follows any two fighters and writes the shouts for you to paste.", "Acompanha dois lutadores quaisquer e escreve os shouts para você colar."), () =>
    {
        Kit.Panel("##who", () =>
        {
            for (var n = 0; n < 2; n++) Fighter(n);
        });
        rules ??= (Plugin.Venues.Find(v => v.Name == Cfg.LastVenue) ?? Plugin.Venues[0]).Clone();
        Kit.Panel("##rules", () =>
        {
            Kit.Heading(T("Rules", "Regras"), RulesEditor.Summary(rules));
            var p = Kit.Choice("venue", Plugin.Venues.Select(v => v.Name).ToList(), Plugin.Venues.FindIndex(v => v.Name == rules.Name));
            if (p >= 0) rules = Plugin.Venues[p].Clone();
            Widgets.Toggle("showRules", T("Adjust for this fight", "Ajustar para esta luta"), ref showRules);
            if (showRules) RulesEditor.Draw("announce", rules);
        });
        string a = pick[0].Name.Trim(), b = pick[1].Name.Trim();
        var problem = a == "" || b == "" ? T("Choose both fighters first.", "Escolha os dois lutadores primeiro.")
            : a.Equals(b, StringComparison.OrdinalIgnoreCase) && pick[0].World == pick[1].World ? T("Choose two different fighters.", "Escolha dois lutadores diferentes.") : null;
        if (!Widgets.Button("go", null, T("Start announcing", "Começar a narrar"), ButtonKind.Primary, MathF.Min(320 * S, Kit.Avail), problem, problem != null, height: 48 * S)) return;
        Store.Announce(new Fight { Rules = rules, Me = a, MyWorld = pick[0].World, Opponent = b, OpponentWorld = pick[1].World });
        pick[0] = pick[1] = ("", 0);
        (rules, showRules, copied) = (null, false, "");
    });

    void Fighter(int n) => Kit.Row(T($"Fighter {n + 1}", $"Lutador {n + 1}"), T("Full name, or just the first name.", "Nome completo, ou só o primeiro nome."), () =>
    {
        ImGui.PushID(n);
        Kit.Text("name", pick[n].Name, MathF.Min(280 * S, Kit.Avail), 64, v => pick[n] = (v, 0), T("Character name", "Nome do personagem"));
        var me = T("Me", "Eu"); var target = T("My target", "Meu alvo"); var near = T("Who is nearby", "Quem está perto");
        Kit.SameLineIf(Widgets.ButtonWidth(null, me));
        if (Widgets.Button("me", null, me, disabled: !Plugin.PlayerState.IsLoaded)) pick[n] = (Plugin.PlayerState.CharacterName, Plugin.PlayerState.HomeWorld.RowId);
        Kit.SameLineIf(Widgets.ButtonWidth(null, target));
        if (Widgets.Button("target", null, target) && Plugin.Targets.Target is IPlayerCharacter p) pick[n] = (p.Name.TextValue, p.HomeWorld.RowId);
        Kit.SameLineIf(Widgets.ButtonWidth(null, near));
        if (Widgets.Button("near", null, near)) ImGui.OpenPopup("##people");
        RecordPage.People(session, "##people", true, (name, world) => pick[n] = (name, world));
        ImGui.PopID();
    });

    // ===================== narrando =====================
    void DrawLive(Recorder rec)
    {
        var f = rec.Fight;
        var r = Engine.Compute(f);
        Kit.Page("##announce", $"{f.Me} x {f.Opponent}", $"{f.Rules.Name}: {RulesEditor.Summary(f.Rules)}", () =>
        {
            Kit.Panel("##score", () =>
            {
                RecordPage.DrawScore(f, r);
                Status(rec, r);
                Actions(rec, f, r);
            });
            Kit.Panel("##shout", () => Shouts(f, r));
            Kit.Panel("##turns", () =>
            {
                Kit.Heading(T("Turns", "Turnos"), T("Newest turn first. Click any roll to fix it.", "Turno mais novo primeiro. Clique em qualquer roll para corrigir."));
                if (FightEditor.Turns(f, true, true)) Store.Changed();
            });
            Kit.Panel("##feed", () => RecordPage.DrawFeed(rec, Store.Changed));
            Kit.Panel("##details", () => Details(f));
        });
    }

    static void Status(Recorder rec, FightResult r)
    {
        var f = rec.Fight;
        string Missing(Func<Side, bool> has) => string.Join(T(" and ", " e "), new[] { Side.Me, Side.Opponent }.Where(s => !has(s)).Select(s => Announcer.Name(f, s)));
        var (text, color) = ("", Theme.Text);
        if (r.Ko) (text, color) = (T($"KO! {(r.OppHp == 0 ? f.Me : f.Opponent)} wins", $"KO! Vitória de {(r.OppHp == 0 ? f.Me : f.Opponent)}"), Theme.Success);
        else if (rec.Paused) (text, color) = (T("Paused: new rolls are not counted.", "Pausado: novos rolls não contam."), Theme.Warning);
        else if (r.InitTie) (text, color) = (T("Initiative tied. Both roll again.", "Iniciativa empatou. Os dois rolam de novo."), Theme.Warning);
        else if (r.First == null) text = T("Initiative. Waiting for ", "Iniciativa. Falta ") + Missing(s => (s == Side.Me ? f.MyInit : f.OppInit) != null);
        else if (r.Next is { } n)
        {
            var turn = n.Turn < f.Turns.Count ? f.Turns[n.Turn] : new Turn();
            var attacker = Announcer.Name(f, n.Attacker);
            text = T($"Round {n.Turn + 1}, {attacker} attacks. Waiting for ", $"Round {n.Turn + 1}, {attacker} ataca. Falta ") + Missing(s => turn.Get(s, n.IsAttack(s)) != null);
        }
        using (Plugin.Fonts.Section.Push()) Kit.Wrap(text, color);
    }

    void Actions(Recorder rec, Fight f, FightResult r)
    {
        var pause = rec.Paused ? T("Resume", "Continuar") : T("Pause", "Pausar");
        if (Widgets.Button("pause", null, pause)) rec.Paused = !rec.Paused;
        var undo = T("Undo last roll", "Desfazer último roll");
        Kit.SameLineIf(Widgets.ButtonWidth(null, undo));
        if (Widgets.Button("undo", null, undo, disabled: !rec.CanUndo) && rec.UndoLast() != null) Store.Changed();

        // lutei eu: dá para guardar no meu histórico, do meu lado
        var mine = Mine(f);
        if (mine != null && r.TurnsPlayed > 0)
        {
            var save = T("Save to my history", "Guardar no meu histórico");
            Kit.SameLineIf(Widgets.ButtonWidth(null, save));
            if (Widgets.Button("save", null, save, tooltip: T("Ends the announcing and keeps the fight in History.", "Encerra a narração e guarda a luta no Histórico.")))
            {
                var fight = mine == Side.Me ? f : Announcer.Swapped(f);
                FightStore.Trim(fight);
                fight.MyWorld = 0;
                Store.Fights.Insert(0, fight);
                Store.Announce(null);
                saved(fight);
                return;
            }
        }
        var next = T("New fight", "Nova luta");
        Kit.SameLineIf(Widgets.ButtonWidth(null, next));
        var go = r.Ko || r.TurnsPlayed == 0
            ? Widgets.Button("next", null, next, r.Ko ? ButtonKind.Primary : ButtonKind.Secondary, tooltip: T("Clears this one. Announced fights are not saved.", "Limpa esta. Lutas narradas não são guardadas."))
            : Kit.CtrlButton("next", FontAwesomeIcon.Times, next, T("The fight is not over and will not be saved.", "A luta não acabou e não será guardada."));
        if (!go) return;
        // o vencedor costuma seguir na chave: já fica escolhido
        if (r.Ko) pick[0] = r.OppHp == 0 ? (f.Me, f.MyWorld) : (f.Opponent, f.OpponentWorld);
        rules = f.Rules.Clone();
        Store.Announce(null);
    }

    static Side? Mine(Fight f)
    {
        if (!Plugin.PlayerState.IsLoaded) return null;
        bool Is(string name) => name.Trim().Equals(Plugin.PlayerState.CharacterName, StringComparison.OrdinalIgnoreCase);
        return Is(f.Me) ? Side.Me : Is(f.Opponent) ? Side.Opponent : null;
    }

    void Shouts(Fight f, FightResult r)
    {
        Kit.Heading(T("Shouts", "Shouts"), T("Click to copy, then paste in the chat with Ctrl+V.", "Clique para copiar e cole no chat com Ctrl+V."));
        var hp = Announcer.Fill(Cfg.ShoutHp, f, r);
        var blocks = Announcer.Fill(Cfg.ShoutBlocks, f, r);

        // o placar inteiro em um shout só
        var all = $"{hp} | {blocks}";
        var fresh = copied != all;
        if (Widgets.Button("all", null, fresh ? T("Copy the score", "Copiar o placar") : T("Copied", "Copiado"), fresh ? ButtonKind.Primary : ButtonKind.Secondary, MathF.Min(320 * S, Kit.Avail), height: 44 * S)) Copy(all);
        Kit.Wrap(Shout(all), Theme.TextDim);
        Kit.Gap(4);
        Widgets.Muted(T("In two shouts", "Em dois shouts"));
        Line("hp", hp);
        Line("blocks", blocks);
        Kit.Gap(4);
        Widgets.Muted(T("For this moment", "Para este momento"));
        var i = 0;
        foreach (var line in Announcer.Lines(f, r)) Line("line" + i++, line);

        Kit.Gap(4);
        Kit.Row(T("Channel", "Canal"), null, () =>
        {
            var p = Kit.Choice("channel", new[] { "Shout", "Yell", "Say", "Party", T("None", "Nenhum") }, Array.IndexOf(Channels, Cfg.ShoutChannel));
            if (p >= 0) { Cfg.ShoutChannel = Channels[p]; Cfg.Save(); }
        });
        Widgets.Toggle("showText", T("Edit the score text", "Editar o texto do placar"), ref showText);
        if (!showText) return;
        Kit.Wrap(T("{1} and {2} are the names. Also: {hp1} {hp2} {blocks1} {blocks2} {round}", "{1} e {2} são os nomes. E também: {hp1} {hp2} {blocks1} {blocks2} {round}"), Theme.TextMute);
        if (Kit.Text("thp", Cfg.ShoutHp, Kit.Avail, 200, v => Cfg.ShoutHp = v)) Cfg.Changed();
        if (Kit.Text("tblocks", Cfg.ShoutBlocks, Kit.Avail, 200, v => Cfg.ShoutBlocks = v)) Cfg.Changed();
        if (Widgets.Button("reset", null, T("Restore the original text", "Voltar ao texto original"), ButtonKind.Ghost)) { (Cfg.ShoutHp, Cfg.ShoutBlocks) = (Announcer.DefaultHp, Announcer.DefaultBlocks); Cfg.Save(); }
    }

    static string Shout(string text) => Cfg.ShoutChannel == "" ? text : $"{Cfg.ShoutChannel} {text}";

    void Copy(string text)
    {
        ImGui.SetClipboardText(Shout(text));
        copied = text;
    }

    /// <summary>Uma frase: a linha inteira copia.</summary>
    void Line(string id, string text)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Kit.Avail, ImGui.GetFrameHeight());
        if (ImGui.InvisibleButton("##" + id, size)) Copy(text);
        var hovered = ImGui.IsItemHovered();
        var done = copied == text;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, (hovered ? Theme.Surface3 : Theme.Surface2).U32(), 6 * S);
        var tag = done ? T("Copied", "Copiado") : T("Copy", "Copiar");
        var tw = ImGui.CalcTextSize(tag).X;
        var y = p.Y + (size.Y - ImGui.GetTextLineHeight()) / 2;
        dl.AddText(new Vector2(p.X + 12 * S, y), Theme.Text.U32(), Widgets.Ellipsize(text, size.X - tw - 36 * S));
        dl.AddText(new Vector2(p.X + size.X - tw - 12 * S, y), (done ? Theme.Success : hovered ? Theme.Accent : Theme.TextMute).U32(), tag);
        if (hovered && ImGui.CalcTextSize(text).X > size.X - tw - 36 * S) Widgets.Tooltip(text);
    }

    void Details(Fight f)
    {
        Kit.Heading(T("Fighters", "Lutadores"));
        void One(string label, string id, string name, string nick, Action<string> setName, Action<string> setNick) => Kit.Row(label, T("Full name, as in the rolls, and the short name for the shouts.", "Nome completo, como nos rolls, e o nome curto para os shouts."), () =>
        {
            if (Kit.Text(id, name, MathF.Min(240 * S, Kit.Avail), 64, setName)) Store.Changed();
            Kit.SameLineIf(140 * S);
            if (Kit.Text(id + "nick", nick, 140 * S, 32, setNick, T("Short name", "Nome curto"))) Store.Changed();
        });
        One(T("Fighter 1", "Lutador 1"), "a", f.Me, f.MyNick, v => { f.Me = v; f.MyWorld = 0; }, v => f.MyNick = v);
        One(T("Fighter 2", "Lutador 2"), "b", f.Opponent, f.OppNick, v => { f.Opponent = v; f.OpponentWorld = 0; }, v => f.OppNick = v);
        Kit.Row(T("Initiative", "Iniciativa"), T("Type it if they rolled before you started.", "Digite se eles rolaram antes de você começar."), () =>
        {
            if (FightEditor.Cell("ia", f.MyInit, f.Rules.InitDie, false, v => f.MyInit = v, 60)) Store.Changed();
            ImGui.SameLine();
            if (FightEditor.Cell("ib", f.OppInit, f.Rules.InitDie, false, v => f.OppInit = v, 60)) Store.Changed();
        });
        Widgets.Toggle("liveRules", T("Edit the rules of this fight", "Editar as regras desta luta"), ref showRules);
        if (showRules && RulesEditor.Draw("told", f.Rules)) Store.Changed();
    }
}
