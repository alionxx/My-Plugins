using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>As métricas da planilha em um quadro por venue (regras diferentes não se misturam): resumo, comparação com o oponente e todos os números.</summary>
internal sealed class StatsPage(Session session, Action<Fight> openFight)
{
    static float S => Theme.Scale;
    readonly StatsFilter filter = new();
    readonly HashSet<string> expanded = new();

    // tudo o que depende das lutas e dos filtros, refeito só quando um deles muda
    (int Version, string? Me, string? Opponent, string? Venue) built = (-1, null, null, null);
    List<Fight> all = new(), shown = new();
    List<(string Name, int Fights)> characters = new(), opponents = new(), places = new();
    List<(string Name, List<Fight> Fights, Stats Stats)> venues = new();

    void Refresh()
    {
        var key = (session.Store.Version, filter.Me, filter.Opponent, filter.Venue);
        if (built == key) return;
        built = key;
        all = session.Store.Fights.Where(f => session.Store.Summary(f).Result.TurnsPlayed > 0).ToList();
        (characters, opponents, places) = (filter.Characters(all), filter.Opponents(all), filter.Venues(all));
        shown = filter.Apply(all);
        // a venue com mais lutas primeiro
        venues = shown.GroupBy(f => f.Rules.Name).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => (g.Key, g.OrderBy(f => f.Date).ToList(), Stats.Of(g))).ToList();
    }

    public void Draw() => Kit.Page("##stats", T("Stats", "Estatísticas"), "", () =>
    {
        Refresh();
        if (all.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.ChartBar, T("No numbers yet", "Sem números ainda"), T("Save a fight to see them.", "Guarde uma luta para ver."), height: 220 * S);
            return;
        }
        Kit.Panel("##filter", Blocks);
        Refresh();   // um filtro pode ter mudado agora
        if (shown.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.ChartBar, T("No fights with these filters", "Nenhuma luta com esses filtros"), T("Change one of the blocks or clear the filters.", "Mude um dos blocos ou limpe os filtros."), height: 220 * S);
            return;
        }
        foreach (var (name, fights, stats) in venues) Kit.Panel("##venue" + name, () => Venue(name, fights, stats));
    });

    void Venue(string name, List<Fight> fights, Stats s)
    {
        Widgets.FontText(Plugin.Fonts.Title, name == "" ? T("(no name)", "(sem nome)") : name, Theme.Text);
        Kit.Gap(2);
        var start = ImGui.GetCursorScreenPos();
        var width = Kit.Avail;
        var wide = width >= 620 * S;
        var record = 250 * S;
        Record(fights, s, wide ? record : width);
        var below = ImGui.GetCursorScreenPos();
        if (wide) ImGui.SetCursorScreenPos(start + new Vector2(record + 16 * S, 0));
        Charts.Tiles(Charts.KeyNumbers(s), wide ? width - record - 16 * S : width);
        if (wide) ImGui.SetCursorScreenPos(new Vector2(start.X, MathF.Max(below.Y, ImGui.GetCursorScreenPos().Y)));
        Kit.Gap(6);
        var me = Same(fights, f => f.Me) ?? T("My characters", "Meus personagens");
        var opponent = Same(fights, f => f.Opponent) ?? T("Opponents", "Oponentes");
        Charts.Compare(me, opponent, s, fights.Max(f => f.Rules.RollDie), fights.Max(f => f.Rules.InitDie));
        Kit.Gap(2);
        var open = expanded.Contains(name);
        if (Widgets.Button("all" + name, null, open ? T("Hide the other numbers", "Esconder os outros números") : T("See every number", "Ver todos os números"), ButtonKind.Ghost))
            if (open) expanded.Remove(name); else expanded.Add(name);
        if (open) Everything(s);
    }

    static string? Same(List<Fight> fights, Func<Fight, string> name) =>
        fights.Select(f => name(f).Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 && name(fights[0]).Trim() != "" ? name(fights[0]).Trim() : null;

    /// <summary>Anel com a taxa de vitória, o placar e as últimas lutas (clicáveis).</summary>
    void Record(List<Fight> fights, Stats s, float width)
    {
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var radius = 42 * S;
        var thick = 9 * S;
        var center = start + new Vector2(radius + thick / 2, radius + thick / 2);
        Charts.Ring(dl, center, radius, thick, (float)(s.WinRate ?? 0), Theme.Success);
        var pct = s.WinRate is { } rate ? $"{rate * 100:0}%" : "-";
        var size = Widgets.FontTextSize(Plugin.Fonts.Display, pct);
        using (Plugin.Fonts.Display.Push()) dl.AddText(center - size / 2, Theme.Text.U32(), pct);

        var x = start.X + radius * 2 + thick + 16 * S;
        var y = start.Y + 2 * S;
        void Line(string text, Vector4 color) { dl.AddText(new Vector2(x, y), color.U32(), text); y += line + 3 * S; }
        Line(s.Wins == 1 ? T("1 win", "1 vitória") : T($"{s.Wins} wins", $"{s.Wins} vitórias"), Theme.Success);
        Line(s.Losses == 1 ? T("1 loss", "1 derrota") : T($"{s.Losses} losses", $"{s.Losses} derrotas"), Theme.Danger);
        if (s.Draws > 0) Line(s.Draws == 1 ? T("1 draw", "1 empate") : T($"{s.Draws} draws", $"{s.Draws} empates"), Theme.Warning);
        Line(T($"{Kit.Num(s.AvgTurns)} turns per fight", $"{Kit.Num(s.AvgTurns)} turnos por luta"), Theme.TextMute);

        // últimas lutas, da mais antiga para a mais nova
        var chip = MathF.Max(20 * S, line + 4 * S);
        var top = MathF.Max(y + 4 * S, start.Y + radius * 2 + thick + 10 * S);
        var fit = Math.Max(1, (int)((width + 4 * S) / (chip + 4 * S)));
        var last = fights.TakeLast(Math.Min(10, fit)).ToList();
        for (var i = 0; i < last.Count; i++)
        {
            var f = last[i];
            var r = session.Store.Summary(f).Result;
            var p = new Vector2(start.X + i * (chip + 4 * S), top);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##chip{f.Id}", new Vector2(chip))) openFight(f);
            var hovered = ImGui.IsItemHovered();
            var (label, color) = Kit.Label(r);
            if (r.Outcome is Outcome.Ongoing) color = Theme.TextMute;
            dl.AddRectFilled(p, p + new Vector2(chip), color.Alpha(hovered ? 0.4f : 0.2f).U32(), 4 * S);
            var letter = label[..1];
            dl.AddText(p + (new Vector2(chip) - ImGui.CalcTextSize(letter)) / 2, color.Mix(Vector4.One, 0.25f).U32(), letter);
            if (hovered) Widgets.Tooltip($"{label}: {r.MyHp} x {r.OppHp}\n{f.Me} x {f.Opponent}\n{Kit.Date(f.Date)}\n{T("Click to open.", "Clique para abrir.")}");
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, top + chip - start.Y));
    }

    /// <summary>Todas as métricas da planilha, em grupos que se encaixam nas colunas que couberem.</summary>
    static void Everything(Stats s)
    {
        var groups = new List<(string Title, List<(string Label, string Value)> Rows)>();
        foreach (var (label, value) in Metrics())
            if (value == null) groups.Add((label, new())); else groups[^1].Rows.Add((label, value(s)));
        var gap = 24 * S;
        var cols = Math.Clamp((int)((Kit.Avail + gap) / (270 * S + gap)), 1, 4);
        var w = (Kit.Avail - gap * (cols - 1)) / cols;
        var heights = new float[cols];
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        foreach (var (title, rows) in groups)
        {
            var c = Array.IndexOf(heights, heights.Min());
            var p = start + new Vector2(c * (w + gap), heights[c]);
            dl.AddText(p, Theme.Accent.U32(), title);
            p.Y += line + 5 * S;
            foreach (var (label, value) in rows)
            {
                dl.AddLine(p, p + new Vector2(w, 0), Theme.Line.U32());
                var vw = ImGui.CalcTextSize(value).X;
                dl.AddText(p + new Vector2(0, 3 * S), Theme.TextDim.U32(), Widgets.Ellipsize(label, w - vw - 10 * S));
                dl.AddText(p + new Vector2(w - vw, 3 * S), Theme.Text.U32(), value);
                p.Y += line + 6 * S;
            }
            heights[c] = p.Y - start.Y + 14 * S;
        }
        ImGui.Dummy(new Vector2(Kit.Avail, heights.Max()));
    }

    /// <summary>Três blocos lado a lado (empilhados em janela estreita). Bloco vazio não filtra.</summary>
    void Blocks()
    {
        var gap = 12 * Theme.Scale;
        var wide = Kit.Avail >= 560 * Theme.Scale;
        var w = wide ? (Kit.Avail - 2 * gap) / 3 : Kit.Avail;
        var start = ImGui.GetCursorScreenPos(); // posição direta: SameLine desceria os títulos
        Pick("me", T("Who fought", "Quem lutou"), T("Anyone", "Qualquer um"), characters, ref filter.Me, w);
        if (wide) ImGui.SetCursorScreenPos(start + new Vector2(w + gap, 0));
        Pick("opp", T("Against whom", "Contra quem lutou"), T("Anyone", "Qualquer um"), opponents, ref filter.Opponent, w);
        if (wide) ImGui.SetCursorScreenPos(start + new Vector2(2 * (w + gap), 0));
        Pick("venue", T("Where", "Onde lutou"), T("Anywhere", "Qualquer lugar"), places, ref filter.Venue, w);

        var n = shown.Count;
        ImGui.AlignTextToFramePadding();
        Widgets.Dim(filter.Any ? T($"{n} of {all.Count} fights", $"{n} de {all.Count} lutas") : T($"All {all.Count} fights. Empty blocks are ignored.", $"Todas as {all.Count} lutas. Blocos vazios são ignorados."));
        if (!filter.Any) return;
        ImGui.SameLine(0, gap);
        if (Widgets.Button("clear", null, T("Clear filters", "Limpar filtros"))) filter.Clear();
    }

    static void Pick(string id, string title, string any, List<(string Name, int Fights)> names, ref string? value, float width)
    {
        static string Show(string n) => n == "" ? T("(no name)", "(sem nome)") : n;
        ImGui.BeginGroup();
        ImGui.TextColored(value == null ? Theme.TextMute : Theme.Accent, title);
        ImGui.SetNextItemWidth(width);
        var open = ImGui.BeginCombo("##" + id, value == null ? any : Show(value));
        if (open)
        {
            if (ImGui.Selectable(any, value == null)) value = null;
            foreach (var (name, fights) in names)
                if (ImGui.Selectable($"{Show(name)}  ({fights})##{name}", name.Equals(value, StringComparison.OrdinalIgnoreCase))) value = name;
            ImGui.EndCombo();
        }
        else if (value != null) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Accent.U32(), 6 * Theme.Scale);
        ImGui.EndGroup();
    }

    static IEnumerable<(string, Func<Stats, string>?)> Metrics()
    {
        static string N(double? v) => Kit.Num(v);
        static string P(double? v) => Kit.Pct(v);
        return new (string, Func<Stats, string>?)[]
        {
            (T("Fights", "Lutas"), null),
            (T("Fights logged", "Lutas registradas"), s => N(s.Fights)), (T("Wins", "Vitórias"), s => N(s.Wins)), (T("Losses", "Derrotas"), s => N(s.Losses)), (T("Draws", "Empates"), s => N(s.Draws)),
            (T("Win rate", "Taxa de vitória"), s => P(s.WinRate)), (T("Ended by KO", "Terminaram em KO"), s => N(s.Kos)), (T("Ended by bell", "Terminaram no sino"), s => N(s.Bells)), (T("Avg turns per fight", "Turnos por luta"), s => N(s.AvgTurns)),
            (T("Initiative", "Iniciativa"), null),
            (T("I attacked first", "Ataquei primeiro"), s => P(s.FirstRate)), (T("Avg my initiative", "Média da minha iniciativa"), s => N(s.AvgMyInit)), (T("Avg opponent initiative", "Média da iniciativa do oponente"), s => N(s.AvgOppInit)),
            (T("My attack", "Meu ataque"), null),
            (T("Attacks made", "Ataques feitos"), s => N(s.Attacks)), (T("Avg my attack roll", "Média do meu ataque"), s => N(s.AvgMyAttack)), (T("Avg opponent defense roll", "Média da defesa do oponente"), s => N(s.AvgOppDefense)),
            (T("Hit rate", "Taxa de acerto"), s => P(s.HitRate)), (T("Attack damage dealt", "Dano de ataque causado"), s => N(s.Dealt)), (T("Avg damage per attack", "Dano por ataque"), s => N(s.PerAttack)), (T("Avg damage per hit", "Dano por acerto"), s => N(s.PerHit)), (T("Highest damage dealt", "Maior dano causado"), s => N(s.MaxDealt)),
            (T("My defense", "Minha defesa"), null),
            (T("Defenses made", "Defesas feitas"), s => N(s.Defenses)), (T("Avg my defense roll", "Média da minha defesa"), s => N(s.AvgMyDefense)), (T("Avg opponent attack roll", "Média do ataque do oponente"), s => N(s.AvgOppAttack)),
            (T("Successful defense rate", "Taxa de defesa"), s => P(s.DefenseRate)), (T("Attack damage taken", "Dano de ataque levado"), s => N(s.Taken)), (T("Avg damage taken per defense", "Dano levado por defesa"), s => N(s.PerDefense)), (T("Avg damage per failed defense", "Dano por defesa falha"), s => N(s.PerFailedDefense)), (T("Highest damage taken", "Maior dano levado"), s => N(s.MaxTaken)),
            ("Counters", null),
            (T("Counters dealt", "Counters dados"), s => N(s.CountersDealt)), (T("Counters taken", "Counters levados"), s => N(s.CountersTaken)), (T("Counter damage dealt", "Dano de counter causado"), s => N(s.CounterDealt)), (T("Counter damage taken", "Dano de counter levado"), s => N(s.CounterTaken)),
            (T("Avg damage per counter dealt", "Dano por counter dado"), s => N(s.PerCounterDealt)), (T("Avg damage per counter taken", "Dano por counter levado"), s => N(s.PerCounterTaken)),
            (T("Counters dealt per fight", "Counters dados por luta"), s => N(s.PerFight(s.CountersDealt))), (T("Counters taken per fight", "Counters levados por luta"), s => N(s.PerFight(s.CountersTaken))), (T("Counters per fight, both", "Counters por luta, somados"), s => N(s.PerFight(s.CountersDealt + s.CountersTaken))),
            (T("Damage totals", "Dano total"), null),
            (T("Dealt, with counters", "Causado, com counters"), s => N(s.TotalDealt)), (T("Dealt, without counters", "Causado, sem counters"), s => N(s.Dealt)), (T("Dealt per fight, with counters", "Causado por luta, com counters"), s => N(s.PerFight(s.TotalDealt))), (T("Dealt per fight, without counters", "Causado por luta, sem counters"), s => N(s.PerFight(s.Dealt))),
            (T("Taken, with counters", "Levado, com counters"), s => N(s.TotalTaken)), (T("Taken, without counters", "Levado, sem counters"), s => N(s.Taken)), (T("Taken per fight, with counters", "Levado por luta, com counters"), s => N(s.PerFight(s.TotalTaken))), (T("Taken per fight, without counters", "Levado por luta, sem counters"), s => N(s.PerFight(s.Taken))),
            (T("Rolls overall", "Rolls em geral"), null),
            (T("Avg of all my rolls", "Média de todos os meus rolls"), s => N(s.AvgMine)), (T("Avg of all opponent rolls", "Média de todos os rolls do oponente"), s => N(s.AvgOpp)), (T("My max rolls", "Meus rolls máximos"), s => N(s.MyMax)), (T("My rolls of 1", "Meus rolls 1"), s => N(s.MyOnes)),
            (T("Specials", "Especiais"), null),
            (T("Gained by me", "Ganhos por mim"), s => N(s.MyGained)), (T("Used by me", "Usados por mim"), s => N(s.MyUsed)), (T("Gained by the opponent", "Ganhos pelo oponente"), s => N(s.OppGained)), (T("Used by the opponent", "Usados pelo oponente"), s => N(s.OppUsed)), (T("My hit rate with a special", "Meus acertos com especial"), s => P(s.SpecialHitRate)),
        };
    }
}
