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
        var shown = Store.Fights.Where(f => q == "" || f.Opponent.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Rules.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Date).ToList();
        if (shown.Count == 0)
        {
            Widgets.EmptyState(FontAwesomeIcon.BookOpen, q == "" ? T("No fights yet", "Nenhuma luta ainda") : T("Nothing found", "Nada encontrado"), q == "" ? T("Fights you record show up here.", "As lutas gravadas aparecem aqui.") : "", height: 220 * S);
            return;
        }
        Kit.Panel("##fights", () =>
        {
            if (!ImGui.BeginTable("##f", 8, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings)) return;
            foreach (var h in new[] { T("Date", "Data"), "Venue", T("Opponent", "Oponente"), T("Result", "Resultado"), "HP", T("Turns", "Turnos"), T("Dealt / taken", "Causado / levado"), T("Hits", "Acertos") })
                ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            foreach (var f in shown)
            {
                var r = Engine.Compute(f); var s = Stats.Of(f);
                ImGui.PushID(f.Id.ToString());
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(f.Date.ToString("yyyy-MM-dd HH:mm"), false, ImGuiSelectableFlags.SpanAllColumns)) open = f;
                ImGui.TableNextColumn(); Widgets.Dim(f.Rules.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(f.Opponent);
                var (label, color) = Kit.Label(r);
                ImGui.TableNextColumn(); ImGui.TextColored(color, label);
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{r.MyHp} x {r.OppHp}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.TurnsPlayed.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{s.TotalDealt} / {s.TotalTaken}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(Kit.Pct(s.HitRate));
                ImGui.PopID();
            }
            ImGui.EndTable();
        });
    });

    void DrawFight(Fight f)
    {
        var r = Engine.Compute(f);
        var (label, color) = Kit.Label(r);
        Kit.Page("##fight", $"{f.Me} x {f.Opponent}", $"{f.Rules.Name}, {f.Date:yyyy-MM-dd HH:mm}", () =>
        {
            if (Widgets.Button("back", FontAwesomeIcon.ArrowLeft, T("Back", "Voltar"))) { FightStore.Trim(f); open = null; return; }
            var go = T("Continue recording", "Continuar gravando");
            Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Circle, go));
            var busy = Store.Recorder != null;
            if (Widgets.Button("resume", FontAwesomeIcon.Circle, go, tooltip: busy ? T("Another fight is being recorded.", "Outra luta está sendo gravada.") : null, disabled: busy || r.Ko)) { Store.Resume(f); openRecord(); return; }
            var del = T("Delete", "Apagar");
            Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.TrashAlt, del));
            if (Kit.CtrlButton("delete", FontAwesomeIcon.TrashAlt, del, T("Deletes this fight for good.", "Apaga esta luta de vez."))) { Store.Fights.Remove(f); Store.Save(); open = null; return; }

            Kit.Panel("##result", () =>
            {
                Widgets.FontText(Plugin.Fonts.Title, $"{label}   {r.MyHp} x {r.OppHp}", color);
                Kit.Row(T("Ended without a KO", "Terminou sem KO"), T("A KO always counts first.", "Um KO sempre vale primeiro."), () =>
                {
                    var p = Kit.Choice("bell", new[] { T("Not finished", "Não terminou"), T("Higher HP", "Maior HP"), T("I won", "Eu venci"), T("I lost", "Eu perdi"), T("Draw", "Empate") }, (int)f.Bell);
                    if (p >= 0) { f.Bell = (BellChoice)p; Store.Changed(); }
                });
                FightEditor.Numbers(f);
            });
            Kit.Panel("##turns", () =>
            {
                Kit.Heading(T("Turns", "Turnos"), T("Click any roll to fix it. Everything is recalculated.", "Clique em qualquer roll para corrigir. Tudo é recalculado."));
                if (FightEditor.Turns(f)) Store.Changed();
            });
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
