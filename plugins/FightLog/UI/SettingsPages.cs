using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace FightLog.UI;

/// <summary>Venues e as regras de cada uma.</summary>
internal sealed class RulesPage(Action changed)
{
    int selected;

    public void Draw() => Kit.Page("##venues", T("Rules by venue", "Regras por venue"), T("Used in new fights. Fights already saved keep the rules they had.", "Valem para lutas novas. As já guardadas mantêm as regras que tinham."), () =>
    {
        var venues = Plugin.Venues;
        selected = Math.Clamp(selected, 0, venues.Count - 1);
        var p = Kit.Choice("v", venues.Select(v => v.Name == "" ? "?" : v.Name).ToList(), selected);
        if (p >= 0) selected = p;
        var add = T("New venue", "Nova venue");
        Kit.SameLineIf(Widgets.ButtonWidth(FontAwesomeIcon.Plus, add));
        if (Widgets.Button("add", FontAwesomeIcon.Plus, add, tooltip: T("Starts as a copy of the selected one.", "Começa como cópia da selecionada.")))
        {
            var copy = venues[selected].Clone();
            var n = 2;
            while (venues.Any(v => v.Name == $"{add} {n}")) n++;
            copy.Name = venues.Any(v => v.Name == add) ? $"{add} {n}" : add;
            copy.Notes = "";
            venues.Add(copy);
            selected = venues.Count - 1;
            Save();
        }
        var r = venues[selected];
        Kit.Panel("##venue", () =>
        {
            Kit.Row(T("Name", "Nome"), null, () => { if (Kit.Text("name", r.Name, MathF.Min(280 * Theme.Scale, Kit.Avail), 64, v => r.Name = v)) Save(); });
            if (venues.Count(v => v.Name == r.Name) > 1) Kit.Wrap(T("Another venue has this name: their stats would be mixed.", "Outra venue tem este nome: as estatísticas se misturariam."), Theme.Warning);
            if (RulesEditor.Draw($"venue{selected}", r)) Save();
            Kit.Row(T("Notes", "Anotações"), null, () => { if (Kit.Text("vn", r.Notes, Kit.Avail, 500, v => r.Notes = v)) Save(); });
            if (venues.Count > 1 && Kit.CtrlButton("del", FontAwesomeIcon.TrashAlt, T("Delete venue", "Apagar venue"), T("Saved fights are not affected.", "As lutas guardadas não mudam."))) { venues.Remove(r); Save(); }
        });
    });

    void Save() { Plugin.Cfg.Changed(); changed(); }
}

internal sealed class SettingsPage
{
    static float S => Theme.Scale;
    static Configuration Cfg => Plugin.Cfg;
    bool dirty;
    float? pendingScale;
    string hexFor = "", hexText = "";

    public void Draw()
    {
        Kit.Page("##settings", T("Settings", "Ajustes"), T("Changes right away and is saved.", "Muda na hora e fica salvo."), () =>
        {
            Kit.Panel("##rec", () =>
            {
                Kit.Heading(T("Recording", "Gravação"));
                Kit.Row(T("If someone rolls twice", "Se alguém rolar duas vezes"), T("When a fighter rolls again before the other completes the exchange.", "Quando um lutador rola de novo antes de o outro completar a troca."), () =>
                {
                    var p = Kit.Choice("extra", new[] { T("Keep the first", "Vale o primeiro"), T("Keep the last", "Vale o último"), T("Count for the next exchange", "Conta para a próxima troca") }, (int)Cfg.Extra);
                    if (p >= 0) { Cfg.Extra = (ExtraRoll)p; dirty = true; }
                });
                void Flag(string id, string label, bool value, Action<bool> set, string? tip = null) { if (Widgets.Toggle(id, label, ref value, tip)) { set(value); dirty = true; } }
                Flag("rnd", T("Read /random", "Ler /random"), Cfg.ReadRandom, v => Cfg.ReadRandom = v);
                Flag("dice", T("Read /dice in party, linkshell and other channels", "Ler /dice em party, linkshell e outros canais"), Cfg.ReadDice, v => Cfg.ReadDice = v);
                Flag("say", T("Tell me in chat when there is a KO", "Avisar no chat quando houver KO"), Cfg.Announce, v => Cfg.Announce = v, T("Only you see it.", "Só você vê."));
            });
            Kit.Panel("##look", () =>
            {
                Kit.Heading(T("Appearance", "Aparência"));
                Kit.Row("Language / Idioma", null, () =>
                {
                    var p = Kit.Choice("lang", new[] { "English", "Português (BR)" }, Loc.Pt ? 1 : 0);
                    if (p >= 0) { Cfg.Language = p == 1 ? "pt-BR" : "en"; Loc.Pt = p == 1; dirty = true; }
                });
                var sizes = new[] { 0.85f, 1f, 1.15f, 1.3f };
                Kit.Row(T("Size", "Tamanho"), null, () =>
                {
                    var p = Kit.Choice("size", sizes.Select(x => $"{x * 100:0}%").ToList(), Array.FindIndex(sizes, x => Math.Abs(x - Cfg.UiScale) < 0.01f));
                    if (p >= 0) { Cfg.UiScale = sizes[p]; dirty = true; }
                });
                Kit.Row(T("Exact size", "Tamanho exato"), T("Drag and release, or Ctrl+click to type. Changes the text and everything else.", "Arraste e solte, ou Ctrl+clique para digitar. Muda o texto e todo o resto."), () =>
                {
                    var pct = (pendingScale ?? Cfg.UiScale) * 100f;
                    ImGui.SetNextItemWidth(MathF.Min(240 * S, Kit.Avail));
                    if (ImGui.SliderFloat("##scale", ref pct, 70, 160, "%.0f%%", ImGuiSliderFlags.AlwaysClamp)) pendingScale = pct / 100f;
                    // só ao soltar: mudar durante o arraste moveria a barra debaixo do mouse
                    if (ImGui.IsItemActive() || pendingScale is not { } v) return;
                    Cfg.UiScale = MathF.Round(v * 100) / 100;
                    pendingScale = null;
                    dirty = true;
                });
                var modes = new[] { "auto", "full", "compact" };
                Kit.Row(T("Sidebar", "Barra lateral"), T("Automatic turns into icons when the window gets narrow.", "A automática vira só ícones quando a janela fica estreita."), () =>
                {
                    var p = Kit.Choice("side", new[] { T("Automatic", "Automática"), T("Full", "Completa"), T("Icons only", "Só ícones") }, Array.IndexOf(modes, Cfg.SidebarMode));
                    if (p >= 0) { Cfg.SidebarMode = modes[p]; dirty = true; }
                });
                Kit.Row(T("Window opacity", "Opacidade da janela"), null, () =>
                {
                    var op = Cfg.WindowOpacity * 100f;
                    ImGui.SetNextItemWidth(MathF.Min(240 * S, Kit.Avail));
                    if (ImGui.SliderFloat("##opacity", ref op, 50, 100, "%.0f%%")) { Cfg.WindowOpacity = op / 100f; dirty = true; }
                });
                Kit.Row(T("Accent color", "Cor de destaque"), null, () => Swatches("acc", Theme.AccentPresets, Cfg.AccentColor, c => Cfg.AccentColor = c));
                Kit.Row(T("Background", "Fundo"), null, () => Swatches("bg", Theme.BackgroundPresets, Cfg.BackgroundColor, c => Cfg.BackgroundColor = c));
                if (!Widgets.Button("lookReset", null, T("Restore default look", "Restaurar aparência padrão"), ButtonKind.Ghost)) return;
                var d = new Configuration();
                (Cfg.AccentColor, Cfg.BackgroundColor, Cfg.WindowOpacity, Cfg.UiScale, Cfg.SidebarMode) = (d.AccentColor, d.BackgroundColor, d.WindowOpacity, d.UiScale, d.SidebarMode);
                dirty = true;
            });
            Kit.Panel("##cmds", () =>
            {
                Kit.Heading(T("Commands", "Comandos"));
                foreach (var (cmd, what) in new[]
                         {
                             ("/fightlog", T("opens or closes the window", "abre ou fecha a janela")),
                             ("/fightlog start", T("records against your target with the last rules", "grava contra o seu alvo com as últimas regras")),
                             ("/fightlog pause", T("pauses or resumes", "pausa ou continua")),
                             ("/fightlog undo", T("removes the last roll", "desfaz o último roll")),
                         }) Kit.Row(cmd, null, () => { ImGui.AlignTextToFramePadding(); Widgets.Muted(what); });
            });
        });
        if (dirty && !ImGui.IsAnyItemActive()) { dirty = false; Cfg.Save(); }
    }

    void Swatches(string id, (string Name, uint Rgb)[] presets, uint current, Action<uint> set)
    {
        var d = 24 * S;
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < presets.Length; i++)
        {
            if (i > 0) Kit.SameLineIf(d, 8);
            var c = ImGui.GetCursorScreenPos() + new Vector2(d / 2);
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(d))) { set(presets[i].Rgb); dirty = true; }
            var names = presets[i].Name.Split('|');
            Kit.Tip(T(names[0], names[^1]));
            dl.AddCircleFilled(c, d / 2 - 3 * S, Theme.Hex(presets[i].Rgb).U32());
            dl.AddCircle(c, d / 2 - 3 * S, Vector4.One.Alpha(0.15f).U32());
            if (presets[i].Rgb == current) dl.AddCircle(c, d / 2, Theme.Text.U32(), 0, 2 * S);
        }
        // cor exata: o quadradinho abre o seletor e o campo aceita o código hexadecimal
        var w = 90 * S;
        Kit.SameLineIf(w + ImGui.GetFrameHeight() + 6 * S, 14);
        var v = Theme.Hex(current);
        var rgb = new Vector3(v.X, v.Y, v.Z);
        if (ImGui.ColorEdit3($"##{id}exact", ref rgb, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha)) { set(Theme.ToRgb(new Vector4(rgb, 1))); dirty = true; }
        Kit.Tip(T("Pick any color", "Escolher qualquer cor"));
        ImGui.SameLine(0, 6 * S);
        var text = hexFor == id ? hexText : $"#{current:X6}";
        ImGui.SetNextItemWidth(w);
        if (ImGui.InputText($"##{id}hex", ref text, 8, ImGuiInputTextFlags.AutoSelectAll))
        {
            var code = text.Trim().TrimStart('#');
            if (code.Length == 6 && uint.TryParse(code, System.Globalization.NumberStyles.HexNumber, null, out var typed)) { set(typed); dirty = true; }
        }
        // enquanto digita, guarda o texto incompleto; ao sair, volta a mostrar a cor em uso
        if (ImGui.IsItemActive()) (hexFor, hexText) = (id, text);
        else if (hexFor == id) hexFor = "";
        Kit.Tip(T("Color code, like #EE8A3C", "Código da cor, como #EE8A3C"));
    }
}
