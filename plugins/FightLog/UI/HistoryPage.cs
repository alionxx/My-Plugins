using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;

namespace FightLog.UI;

/// <summary>Lutas guardadas: lista, detalhe editável e exportação.</summary>
internal sealed class HistoryPage(Session session, Action openRecord)
{
    static float S => Theme.Scale;
    FightStore Store => session.Store;
    Fight? open;
    string search = "", error = "";
    (int Version, string Search) listed = (-1, "");
    List<Fight> shown = new();
    bool rules;

    public void Draw()
    {
        if (open != null && !Store.Fights.Contains(open)) open = null;
        if (open != null) DrawFight(open); else DrawList();
    }

    void DrawList() => Kit.Page("##list", T("History", "Histórico"), T("Click a fight to see or fix it.", "Clique em uma luta para ver ou corrigir."), () =>
    {
        Widgets.SearchBox("search", ref search, T("Opponent or venue", "Oponente ou venue"), MathF.Min(280 * S, Kit.Avail));
        var add = T("Add by hand", "Lançar à mão");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Plus, add));
        if (Widgets.Button("add", FontAwesomeIcon.Plus, add))
        {
            var me = Plugin.Cfg.MyName.Trim() != "" ? Plugin.Cfg.MyName.Trim() : Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.CharacterName : "";
            open = new Fight { Rules = (Plugin.Venues.Find(v => v.Name == Plugin.Cfg.LastVenue) ?? Plugin.Venues[0]).Clone(), Me = me };
            Store.Fights.Insert(0, open);
            Store.Changed();
            return;
        }
        var csv = T("Export for Excel", "Exportar para o Excel");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.FileExport, csv));
        if (Widgets.Button("csv", FontAwesomeIcon.FileExport, csv, tooltip: T("Two CSV files, in Documents\\Fight Log.", "Dois arquivos CSV, em Documentos\\Fight Log."), disabled: Store.Fights.Count == 0))
        {
            try { Util.OpenLink(Export.Write(Store.Fights)); error = ""; }
            catch (Exception e) { Plugin.Log.Error(e, "Falha ao exportar"); error = T("Could not export: ", "Não consegui exportar: ") + e.Message; }
        }
        if (error != "") Kit.Wrap(error, Theme.Danger);

        var q = search.Trim();
        if (listed != (Store.Version, q)) (listed, shown) = ((Store.Version, q), Store.Fights.Where(f => q == "" || f.Opponent.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Rules.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Date).ToList());
        if (shown.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.BookOpen, q == "" ? T("No fights yet", "Nenhuma luta ainda") : T("Nothing found", "Nada encontrado"), q == "" ? T("Fights you record show up here.", "As lutas gravadas aparecem aqui.") : "", height: 220 * S);
            return;
        }
        Kit.Gap(2);
        var gap = 12 * S;
        var cols = Math.Max(1, (int)((Kit.Avail + gap) / (310 * S + gap)));
        // poucos cartões não esticam demais
        var size = new Vector2(MathF.Min((Kit.Avail - gap * (cols - 1)) / cols, 460 * S), CardHeight);
        var start = ImGui.GetCursorScreenPos();
        for (var i = 0; i < shown.Count; i++) Card(shown[i], start + new Vector2(i % cols * (size.X + gap), i / cols * (size.Y + gap)), size);
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(1, (shown.Count + cols - 1) / cols * (size.Y + gap)));
    });

    static float CardHeight => ImGui.GetTextLineHeight() * 5 + Widgets.FontTextSize(Plugin.Fonts.Section, "0").Y + 62 * S;

    /// <summary>Resumo de uma luta: resultado, oponente, HP dos dois e como o HP caiu. Clicar abre.</summary>
    void Card(Fight f, Vector2 p, Vector2 size)
    {
        ImGui.SetCursorScreenPos(p);
        if (ImGui.InvisibleButton($"##card{f.Id}", size)) open = f;
        if (!ImGui.IsItemVisible()) return;
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var (r, s) = Store.Summary(f);
        var (label, color) = Kit.Label(r);
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var q = p + size;

        // fundo com um leve tom do resultado e a faixa colorida à esquerda
        dl.AddRectFilled(p, q, (hovered ? Theme.Surface2 : Theme.Surface).Mix(color, 0.05f).Alpha(1).U32(), 8 * S);
        dl.AddRectFilled(p, new Vector2(p.X + 5 * S, q.Y), color.U32(), 8 * S, ImDrawFlags.RoundCornersLeft);
        if (hovered) dl.AddRect(p, q, color.Alpha(0.6f).U32(), 8 * S);

        float x = p.X + 18 * S, w = size.X - 32 * S, y = p.Y + 12 * S;
        Widgets.DrawPill(dl, new Vector2(x, y), label, color);
        var date = Kit.Date(f.Date);
        dl.AddText(new Vector2(x + w - ImGui.CalcTextSize(date).X, y + S), Theme.TextMute.U32(), date);
        y += line + 10 * S;
        using (Plugin.Fonts.Section.Push())
        {
            dl.AddText(new Vector2(x, y), Theme.Text.U32(), Widgets.Ellipsize(f.Opponent == "" ? T("No opponent", "Sem oponente") : f.Opponent, w));
            y += ImGui.GetTextLineHeight() + 2 * S;
        }
        dl.AddText(new Vector2(x, y), Theme.TextMute.U32(), Widgets.Ellipsize(f.Me == "" ? f.Rules.Name : T($"{f.Rules.Name}, as {f.Me}", $"{f.Rules.Name}, com {f.Me}"), w));
        y += line + 10 * S;

        var bars = w * 0.56f;
        var names = MathF.Min(bars * 0.4f, 70 * S);
        Charts.HpBar(dl, new Vector2(x, y), bars, names, T("Me", "Eu"), r.MyHp, f.Rules.Hp, Charts.Mine);
        Charts.HpBar(dl, new Vector2(x, y + line + 6 * S), bars, names, First(f.Opponent), r.OppHp, f.Rules.Hp, Charts.Theirs);
        Charts.Hp(dl, new Vector2(x + bars + 18 * S, y + 2 * S), new Vector2(w - bars - 22 * S, line * 2 + 2 * S), f, r, false);
        y += line * 2 + 16 * S;
        var turns = r.TurnsPlayed == 1 ? T("1 turn", "1 turno") : T($"{r.TurnsPlayed} turns", $"{r.TurnsPlayed} turnos");
        dl.AddText(new Vector2(x, y), Theme.TextDim.U32(), Widgets.Ellipsize(T($"{turns}   {s.TotalDealt} dealt   {s.TotalTaken} taken   {Kit.Pct(s.HitRate)} hits", $"{turns}   {s.TotalDealt} causado   {s.TotalTaken} levado   {Kit.Pct(s.HitRate)} acertos"), w));
    }

    static string First(string name) => name.Trim() == "" ? T("Opp.", "Opon.") : name.Trim().Split(' ')[0];
    public void Open(Fight f) => open = f;

    void DrawFight(Fight f)
    {
        var r = Engine.Compute(f);
        var (label, color) = Kit.Label(r);
        Kit.Page("##fight", $"{f.Me} x {f.Opponent}", $"{f.Rules.Name}, {Kit.Date(f.Date)}", () =>
        {
            if (Widgets.Button("back", FontAwesomeIcon.ArrowLeft, T("Back", "Voltar"))) { FightStore.Trim(f); Store.Changed(); open = null; return; }
            var go = T("Continue recording", "Continuar gravando");
            Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Circle, go));
            var busy = Store.Recorder != null;
            if (Widgets.Button("resume", FontAwesomeIcon.Circle, go, tooltip: busy ? T("Another fight is being recorded.", "Outra luta está sendo gravada.") : null, disabled: busy || r.Ko)) { Store.Resume(f); openRecord(); return; }
            var del = T("Delete", "Apagar");
            Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.TrashAlt, del));
            if (Kit.CtrlButton("delete", FontAwesomeIcon.TrashAlt, del, T("Deletes this fight for good.", "Apaga esta luta de vez."))) { Store.Fights.Remove(f); Store.Save(); open = null; return; }

            Kit.Panel("##result", () =>
            {
                Widgets.FontText(Plugin.Fonts.Title, label, color);
                RecordPage.DrawScore(f, r);
                if (r.TurnsPlayed > 0)
                {
                    Widgets.Muted(T("HP after each turn", "HP depois de cada turno"));
                    var p = ImGui.GetCursorScreenPos() + new Vector2(6, 4) * S;
                    Charts.Hp(ImGui.GetWindowDrawList(), p, new Vector2(Kit.Avail - 12 * S, 80 * S), f, r, true);
                    ImGui.Dummy(new Vector2(Kit.Avail, 92 * S));
                }
                if (!r.Ko) Kit.Row(T("Ended without a KO", "Terminou sem KO"), null, () =>
                {
                    var p = Kit.Choice("bell", new[] { T("Not finished", "Não terminou"), T("Higher HP", "Maior HP"), T("I won", "Eu venci"), T("I lost", "Eu perdi"), T("Draw", "Empate") }, (int)f.Bell);
                    if (p >= 0) { f.Bell = (BellChoice)p; Store.Changed(); }
                });
            });
            Kit.Panel("##turns", () =>
            {
                Kit.Heading(T("Turns", "Turnos"), T("Click any roll to fix it. Everything is recalculated.", "Clique em qualquer roll para corrigir. Tudo é recalculado."));
                if (FightEditor.Turns(f)) Store.Changed();
            });
            Kit.Panel("##numbers", () => FightEditor.Numbers(f));
            Kit.Panel("##head", () =>
            {
                Kit.Heading(T("Details", "Detalhes"));
                Kit.Row("Venue", T("Loads that venue's current rules into this fight.", "Carrega as regras atuais da venue nesta luta."), () =>
                {
                    var p = Kit.Choice("fv", Plugin.Venues.Select(v => v.Name).ToList(), Plugin.Venues.FindIndex(v => v.Name == f.Rules.Name));
                    if (p >= 0) { f.Rules = Plugin.Venues[p].Clone(); Store.Changed(); }
                });
                Kit.Row(T("Date (year-month-day hour:minute)", "Data (ano-mês-dia hora:minuto)"), null, () => DrawDate(f));
                if (FightEditor.Header(f)) Store.Changed();
                Widgets.Toggle("fightRules", T("Edit the rules of this fight", "Editar as regras desta luta"), ref rules);
                if (rules && RulesEditor.Draw("fight", f.Rules)) Store.Changed();
            });
        });
    }

    string dateText = "";
    bool dateActive;

    void DrawDate(Fight f)
    {
        if (!dateActive) dateText = f.Date.ToString("yyyy-MM-dd HH:mm");
        Kit.Text("date", dateText, 180 * S, 16, v => dateText = v);
        dateActive = ImGui.IsItemActive();
        if (ImGui.IsItemDeactivatedAfterEdit() && DateTime.TryParseExact(dateText.Trim(), new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd" }, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
        {
            f.Date = d;
            Store.Changed();
        }
    }
}
