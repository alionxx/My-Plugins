using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace FightLog.UI;

/// <summary>
/// Desenhos de dados. Eu uso sempre a cor de destaque e o oponente um cinza neutro: funciona com qualquer destaque escolhido.
/// Verde, vermelho e amarelo ficam só para resultado, sempre com texto junto.
/// </summary>
internal static class Charts
{
    static float S => Theme.Scale;
    public static Vector4 Mine => Theme.Accent;
    public static readonly Vector4 Theirs = Theme.Hex(0xA4ABB8);

    /// <summary>Anel com a fração preenchida, começando no alto.</summary>
    public static void Ring(ImDrawListPtr dl, Vector2 center, float radius, float thick, float fraction, Vector4 color)
    {
        dl.AddCircle(center, radius, Theme.Surface3.U32(), 64, thick);
        fraction = Math.Clamp(fraction, 0, 1);
        if (fraction <= 0) return;
        if (fraction >= 1) { dl.AddCircle(center, radius, color.U32(), 64, thick); return; }
        var from = -MathF.PI / 2;
        var steps = Math.Max(3, (int)(64 * fraction));
        for (var i = 0; i <= steps; i++) dl.PathLineTo(center + radius * new Vector2(MathF.Cos(from + MathF.Tau * fraction * i / steps), MathF.Sin(from + MathF.Tau * fraction * i / steps)));
        dl.PathStroke(color.U32(), ImDrawFlags.None, thick);
    }

    public static void Dot(ImDrawListPtr dl, Vector2 center, Vector4 color) => dl.AddCircleFilled(center, 4 * S, color.U32());

    /// <summary>HP dos dois ao fim de cada turno. Com o mouse em cima, mostra os valores do turno.</summary>
    public static void Hp(ImDrawListPtr dl, Vector2 pos, Vector2 size, Fight f, FightResult r, bool hover)
    {
        var turns = r.Turns.Where(t => t.Counted).ToList();
        var max = Math.Max(1, f.Rules.Hp);
        Vector2 At(int i, int hp) => pos + new Vector2(turns.Count == 0 ? 0 : size.X * i / turns.Count, size.Y * (1 - Math.Clamp((float)hp / max, 0, 1)));
        dl.AddLine(pos + new Vector2(0, size.Y), pos + size, Theme.Line.U32());
        if (turns.Count == 0) return;
        foreach (var me in new[] { false, true })
        {
            var color = me ? Mine : Theirs;
            var last = At(0, f.Rules.Hp);
            dl.PathLineTo(last);
            for (var i = 0; i < turns.Count; i++) dl.PathLineTo(last = At(i + 1, me ? turns[i].MyHp : turns[i].OppHp));
            dl.PathStroke(color.U32(), ImDrawFlags.None, 2 * S);
            dl.AddCircleFilled(last, 5 * S, Theme.Surface.U32());
            dl.AddCircleFilled(last, 3.5f * S, color.U32());
        }
        if (!hover || !ImGui.IsMouseHoveringRect(pos - new Vector2(6 * S), pos + size + new Vector2(6 * S)) || !ImGui.IsWindowHovered()) return;
        var n = Math.Clamp((int)MathF.Round((ImGui.GetMousePos().X - pos.X) / size.X * turns.Count), 0, turns.Count);
        var (a, b) = n == 0 ? (f.Rules.Hp, f.Rules.Hp) : (turns[n - 1].MyHp, turns[n - 1].OppHp);
        dl.AddLine(new Vector2(At(n, 0).X, pos.Y), new Vector2(At(n, 0).X, pos.Y + size.Y), Theme.TextMute.Alpha(0.5f).U32());
        dl.AddCircleFilled(At(n, b), 4 * S, Theirs.U32());
        dl.AddCircleFilled(At(n, a), 4 * S, Mine.U32());
        Widgets.Tooltip((n == 0 ? T("Start", "Início") : T($"Turn {n}", $"Turno {n}")) + $"\n{f.Me}: {a}\n{f.Opponent}: {b}");
    }

    /// <summary>Nome, HP e barra, em uma linha.</summary>
    public static void HpBar(ImDrawListPtr dl, Vector2 pos, float width, float nameWidth, string name, int hp, int max, Vector4 color)
    {
        var line = ImGui.GetTextLineHeight();
        dl.AddText(pos, Theme.TextDim.U32(), Widgets.Ellipsize(name, nameWidth - 6 * S));
        var num = hp.ToString();
        var numW = ImGui.CalcTextSize("000").X;
        dl.AddText(pos + new Vector2(nameWidth + numW - ImGui.CalcTextSize(num).X, 0), (hp == 0 ? Theme.Danger : Theme.Text).U32(), num);
        var x = nameWidth + numW + 8 * S;
        if (width - x > 12 * S) Widgets.DrawProgress(dl, pos + new Vector2(x, (line - 6 * S) / 2), new Vector2(width - x, 6 * S), max > 0 ? (float)hp / max : 0, color);
    }

    public readonly record struct Tile(string Label, string Value, string Sub);

    /// <summary>Números principais, cada um no seu quadro.</summary>
    public static void Tiles(IReadOnlyList<Tile> tiles, float width)
    {
        var gap = 8 * S;
        var cols = Math.Clamp((int)((width + gap) / (150 * S + gap)), 1, tiles.Count);
        if (tiles.Count == 4 && cols == 3) cols = 2;
        var w = (width - gap * (cols - 1)) / cols;
        var line = ImGui.GetTextLineHeight();
        var big = Widgets.FontTextSize(Plugin.Fonts.Display, "0").Y;
        var h = big + line * 2 + 22 * S;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < tiles.Count; i++)
        {
            var p = start + new Vector2(i % cols * (w + gap), i / cols * (h + gap));
            dl.AddRectFilled(p, p + new Vector2(w, h), Theme.Surface2.U32(), 8 * S);
            var q = p + new Vector2(12, 8) * S;
            dl.AddText(q, Theme.TextDim.U32(), Widgets.Ellipsize(tiles[i].Label, w - 24 * S));
            using (Plugin.Fonts.Display.Push()) dl.AddText(q + new Vector2(0, line + 2 * S), Theme.Text.U32(), tiles[i].Value);
            dl.AddText(q + new Vector2(0, line + big + 4 * S), Theme.TextMute.U32(), Widgets.Ellipsize(tiles[i].Sub, w - 24 * S));
        }
        var rows = (tiles.Count + cols - 1) / cols;
        ImGui.Dummy(new Vector2(width, rows * h + (rows - 1) * gap));
    }

    public readonly record struct Versus(string Label, double? Mine, double? Theirs, double Max);

    /// <summary>Eu de um lado, oponente do outro: as barras saem do nome da medida, no meio.</summary>
    public static void Duel(string me, string opponent, IReadOnlyList<Versus> rows)
    {
        var width = Kit.Avail;
        var line = ImGui.GetTextLineHeight();
        var step = line + 10 * S;
        var label = MathF.Min(rows.Max(r => ImGui.CalcTextSize(r.Label).X) + 20 * S, width * 0.4f);
        var num = ImGui.CalcTextSize("000,0").X + 8 * S;
        var side = MathF.Max(0, (width - label) / 2 - num);
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var mid = start.X + width / 2;
        float left = mid - label / 2 - num, right = mid + label / 2 + num;

        // legenda: a bolinha identifica a cor das barras
        var half = width / 2 - 24 * S;
        me = Widgets.Ellipsize(me, half); opponent = Widgets.Ellipsize(opponent, half);
        Dot(dl, start + new Vector2(4 * S, line / 2), Mine);
        dl.AddText(start + new Vector2(14 * S, 0), Theme.Text.U32(), me);
        var ow = ImGui.CalcTextSize(opponent).X;
        Dot(dl, start + new Vector2(width - 4 * S, line / 2), Theirs);
        dl.AddText(start + new Vector2(width - 14 * S - ow, 0), Theme.Text.U32(), opponent);

        for (var i = 0; i < rows.Count; i++)
        {
            var (name, a, b, max) = rows[i];
            var y = start.Y + line + 12 * S + step * i;
            var shown = Widgets.Ellipsize(name, label - 8 * S);
            dl.AddText(new Vector2(mid - ImGui.CalcTextSize(shown).X / 2, y), Theme.TextDim.U32(), shown);
            string ta = Kit.Num(a), tb = Kit.Num(b);
            // o lado maior fica mais claro
            dl.AddText(new Vector2(mid - label / 2 - ImGui.CalcTextSize(ta).X, y), ((a ?? 0) >= (b ?? 0) ? Theme.Text : Theme.TextDim).U32(), ta);
            dl.AddText(new Vector2(mid + label / 2, y), ((b ?? 0) >= (a ?? 0) ? Theme.Text : Theme.TextDim).U32(), tb);
            var bar = 8 * S;
            var by = y + (line - bar) / 2;
            float Len(double? v) => max > 0 && v is > 0 ? MathF.Max(3 * S, side * (float)Math.Min(1, v.Value / max)) : 0;
            dl.AddRectFilled(new Vector2(left - side, by), new Vector2(left, by + bar), Theme.Surface2.U32(), 4 * S);
            dl.AddRectFilled(new Vector2(right, by), new Vector2(right + side, by + bar), Theme.Surface2.U32(), 4 * S);
            if (Len(a) > 0) dl.AddRectFilled(new Vector2(left - Len(a), by), new Vector2(left, by + bar), Mine.U32(), 4 * S, ImDrawFlags.RoundCornersLeft);
            if (Len(b) > 0) dl.AddRectFilled(new Vector2(right, by), new Vector2(right + Len(b), by + bar), Theirs.U32(), 4 * S, ImDrawFlags.RoundCornersRight);
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new Vector2(start.X, y - 4 * S), new Vector2(start.X + width, y + line + 4 * S)))
                Widgets.Tooltip($"{name}\n{me}: {ta}\n{opponent}: {tb}" + (a is { } va && b is { } vb ? "\n" + T("Difference: ", "Diferença: ") + (va - vb).ToString("+0.#;-0.#;0") : ""));
        }
        ImGui.Dummy(new Vector2(width, line + 8 * S + step * rows.Count));
    }

    /// <summary>Os números de uma ou mais lutas com as mesmas regras, lado a lado com o oponente.</summary>
    public static void Compare(string me, string opponent, Stats s, int die, int initDie)
    {
        var top = die > 0 ? die : Math.Max(s.AvgMine ?? 0, s.AvgOpp ?? 0);
        var rows = new List<Versus>
        {
            new(T("All rolls", "Todos os rolls"), s.AvgMine, s.AvgOpp, top),
            new(T("Attack roll", "Roll de ataque"), s.AvgMyAttack, s.AvgOppAttack, top),
            new(T("Defense roll", "Roll de defesa"), s.AvgMyDefense, s.AvgOppDefense, top),
            new(T("Initiative", "Iniciativa"), s.AvgMyInit, s.AvgOppInit, initDie > 0 ? initDie : Math.Max(s.AvgMyInit ?? 0, s.AvgOppInit ?? 0)),
        };
        void Total(string one, string many, double a, double b)
        {
            if (a == 0 && b == 0) return;
            double x = s.PerFight(a) ?? 0, y = s.PerFight(b) ?? 0;
            rows.Add(new(s.Fights > 1 ? many : one, x, y, Math.Max(x, y)));
        }
        Total(T("Damage dealt", "Dano causado"), T("Damage per fight", "Dano por luta"), s.TotalDealt, s.TotalTaken);
        Total(T("Specials used", "Especiais usados"), T("Specials per fight", "Especiais por luta"), s.MyUsed, s.OppUsed);
        Total("Counters", T("Counters per fight", "Counters por luta"), s.CountersDealt, s.CountersTaken);
        Duel(me, opponent, rows);
    }

    public static List<Tile> KeyNumbers(Stats s) => new()
    {
        new(T("My hit rate", "Meus acertos"), Kit.Pct(s.HitRate), T($"{s.Hits} of {s.Attacks} attacks", $"{s.Hits} de {s.Attacks} ataques")),
        new(T("My defense rate", "Minhas defesas"), Kit.Pct(s.DefenseRate), T($"{s.Defended} of {s.Defenses} defenses", $"{s.Defended} de {s.Defenses} defesas")),
        new(T("Damage per hit", "Dano por acerto"), Kit.Num(s.PerHit), T($"highest {s.MaxDealt}", $"maior {s.MaxDealt}")),
        new(T("Damage per hit taken", "Dano por golpe levado"), Kit.Num(s.PerFailedDefense), T($"highest {s.MaxTaken}", $"maior {s.MaxTaken}")),
    };
}
