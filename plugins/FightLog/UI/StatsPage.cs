using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>As métricas da aba Stats da planilha, uma coluna por venue: regras diferentes não se misturam.</summary>
internal sealed class StatsPage(Session session)
{
    readonly StatsFilter filter = new();

    public void Draw() => Kit.Page("##stats", T("Stats", "Estatísticas"), T("One column per venue, so different rules never mix. Averages use the raw rolls, without bonuses.", "Uma coluna por venue, para regras diferentes não se misturarem. As médias usam o roll puro, sem bônus."), () =>
    {
        var all = session.Store.Fights.Where(f => Engine.Compute(f).TurnsPlayed > 0).ToList();
        if (all.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.ChartBar, T("No numbers yet", "Sem números ainda"), T("Save a fight to see them.", "Guarde uma luta para ver."), height: 220 * Theme.Scale);
            return;
        }
        Kit.Panel("##filter", () => Blocks(all));
        var groups = filter.Apply(all).GroupBy(f => f.Rules.Name).OrderBy(g => g.Key).Select(g => (g.Key, Stats: Stats.Of(g))).ToList();
        if (groups.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.ChartBar, T("No fights with these filters", "Nenhuma luta com esses filtros"), T("Change one of the blocks or clear the filters.", "Mude um dos blocos ou limpe os filtros."), height: 220 * Theme.Scale);
            return;
        }
        Kit.Panel("##table", () =>
        {
            if (!ImGui.BeginTable("##s", groups.Count + 1, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings)) return;
            ImGui.TableSetupColumn("##metric", ImGuiTableColumnFlags.WidthStretch, 2);
            foreach (var g in groups) ImGui.TableSetupColumn(g.Key, ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableHeadersRow();
            foreach (var (label, value) in Metrics())
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (value == null) { ImGui.TextColored(Theme.Accent, label); continue; }
                Widgets.Dim(label);
                foreach (var g in groups) { ImGui.TableNextColumn(); ImGui.TextUnformatted(value(g.Stats)); }
            }
            ImGui.EndTable();
        });
    });

    /// <summary>Três blocos lado a lado (empilhados em janela estreita). Bloco vazio não filtra.</summary>
    void Blocks(List<Fight> all)
    {
        var gap = 12 * Theme.Scale;
        var wide = Kit.Avail >= 560 * Theme.Scale;
        var w = wide ? (Kit.Avail - 2 * gap) / 3 : Kit.Avail;
        var start = ImGui.GetCursorScreenPos(); // posição direta: SameLine desceria os títulos
        Pick("me", T("Who fought", "Quem lutou"), T("Anyone", "Qualquer um"), filter.Characters(all), ref filter.Me, w);
        if (wide) ImGui.SetCursorScreenPos(start + new Vector2(w + gap, 0));
        Pick("opp", T("Against whom", "Contra quem lutou"), T("Anyone", "Qualquer um"), filter.Opponents(all), ref filter.Opponent, w);
        if (wide) ImGui.SetCursorScreenPos(start + new Vector2(2 * (w + gap), 0));
        Pick("venue", T("Where", "Onde lutou"), T("Anywhere", "Qualquer lugar"), filter.Venues(all), ref filter.Venue, w);

        var n = filter.Apply(all).Count;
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
