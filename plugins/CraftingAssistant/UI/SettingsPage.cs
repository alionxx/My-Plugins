using System.Numerics;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting.UI;
using CraftingAssistant.Planning.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static CraftingAssistant.UI.Kit;

namespace CraftingAssistant.UI;

/// <summary>Configurações do plugin inteiro: gerais (idioma e aparência) e as opções de cada aba.</summary>
internal sealed class SettingsPage
{
    // plugins que este substitui: nome interno -> nome mostrado
    static readonly (string InternalName, string Name)[] Replaced =
        { ("CraftPlanner", "Craft Planner"), ("TeamcraftBuyer", "Teamcraft Buyer"), ("ArtisanAssister", "Artisan Assister") };

    readonly PlannerView planner; readonly BuyerView buyer; readonly CrafterView crafter;
    int section;
    bool dirty;

    static float S => Theme.Scale;
    static Configuration cfg => Plugin.Cfg;

    public SettingsPage(PlannerView p, BuyerView b, CrafterView c) { planner = p; buyer = b; crafter = c; }

    public void Draw()
    {
        var tabs = new (FontAwesomeIcon, string, string?, Vector4)[]
        {
            (FontAwesomeIcon.Cog, T("General", "Geral"), null, default),
            (FontAwesomeIcon.ClipboardList, T("Plan", "Planejar"), null, default),
            (FontAwesomeIcon.ShoppingCart, T("Buy", "Comprar"), null, default),
            (FontAwesomeIcon.Hammer, T("Craft", "Craftar"), null, default),
        };
        // janela larga: tudo numa página só, em duas colunas, sem precisar trocar de aba
        var all = Avail >= 990 * S;
        Cover("setTabs", T("Settings", "Ajustes"), T("Changes right away and is saved.", "Muda na hora e fica salvo."), all ? Array.Empty<(FontAwesomeIcon, string, string?, Vector4)>() : tabs, ref section);
        if (all)
            Page("##setAll", () =>
            {
                for (var i = 0; i < tabs.Length; i++)
                {
                    if (i > 0) Gap(10);
                    Widgets.FontText(Plugin.Fonts.Title, tabs[i].Item2, Theme.Text);
                    Gap(2);
                    DrawSection(i);
                }
            });
        else Page($"##set{section}", () => DrawSection(section));

        // salva quando nenhum controle está sendo arrastado
        if (dirty && !ImGui.IsAnyItemActive()) { dirty = false; cfg.Save(); }
    }

    void DrawSection(int i) => Columns($"s{i}", () =>
    {
        switch (i)
        {
            case 1: planner.DrawSettings(); break;
            case 2: buyer.DrawSettings(); break;
            case 3: crafter.DrawSettings(); break;
            default: DrawGeneral(); break;
        }
    });

    static void DrawPlugins()
    {
        Heading(T("Plugins it works with", "Plugins que ele usa"));
        foreach (var (name, need, required) in new[]
                 {
                     ("Artisan", T("does the crafts", "faz os crafts"), true),
                     ("Lifestream", T("travels between worlds and to the bell", "viaja entre mundos e até o sino"), true),
                     ("vnavmesh", T("walks to NPC vendors", "anda até os vendedores NPC"), false),
                 })
        {
            var ok = Crafting.Automation.Game.PluginLoaded(name);
            Widgets.Pill(ok ? T("loaded", "carregado") : T("missing", "ausente"), ok ? Theme.Success : required ? Theme.Danger : Theme.TextMute);
            ImGui.SameLine(0, 8 * S); ImGui.TextUnformatted(name); ImGui.SameLine(); Widgets.Muted(Widgets.Ellipsize(need, Avail));
        }
    }

    static void DrawCommands()
    {
        Heading(T("Commands", "Comandos"));
        foreach (var (cmd, what) in new[]
                 {
                     ("/cassist", T("opens or closes the window", "abre ou fecha a janela")),
                     ("/cassist all", T("opens Do it all", "abre Fazer tudo")),
                     ("/cassist gil", T("opens Gil Making", "abre Gil Making")),
                     ("/cassist buy pause", T("pauses or resumes the purchase", "pausa ou continua a compra")),
                     ("/cassist craft stop", T("stops crafting", "para o craft")),
                 })
        {
            ImGui.TextUnformatted(cmd);
            if (Avail >= 170 * S + ImGui.CalcTextSize(what).X) { ImGui.SameLine(170 * S); Widgets.Muted(what); }
            else { ImGui.Indent(12 * S); Widgets.Muted(what); ImGui.Unindent(12 * S); }
        }
    }

    void DrawGeneral()
    {
        var loaded = Replaced.Where(r => Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == r.InternalName && p.IsLoaded)).Select(r => r.Name).ToList();
        if (loaded.Count > 0)
            Section("##old", () =>
            {
                Heading(T("Old plugins still enabled", "Plugins antigos ainda ligados"));
                Wrap(string.Join(", ", loaded), Theme.Warning);
                Wrap(T("This plugin already does what they do. Disable them so the old commands open here and two copies never act at the same time.",
                       "Este plugin já faz o que eles fazem. Desligue-os para os comandos antigos abrirem aqui e para duas cópias nunca agirem ao mesmo tempo."), Theme.TextMute);
            });
        Section("##look", DrawAppearance);
        Section("##colors", DrawColors);
        Section("##plugins", DrawPlugins);
        Section("##cmds", DrawCommands);
    }

    /// <summary>Uma opção: nome à esquerda e escolhas à direita (embaixo, se não couber).</summary>
    static void Row(string label, Action body)
    {
        var column = 200 * S;
        if (Avail < column + 260 * S) { Label(label); body(); Gap(6); return; }
        var x = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ImGui.SetCursorPosX(x + column);
        ImGui.BeginGroup();
        body();
        ImGui.EndGroup();
        Gap(6);
    }

    /// <summary>Botões em que um fica marcado.</summary>
    static void Choice(string id, IEnumerable<(string Label, bool On, Action Pick)> options)
    {
        var first = true;
        foreach (var (label, on, pick) in options)
        {
            if (!first) SameLineIf(Widgets.ButtonWidth(null, label), 4 * S);
            first = false;
            if (Widgets.Button(id + label, null, label, on ? ButtonKind.Secondary : ButtonKind.Ghost)) pick();
            if (on) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Accent.U32(), 4 * S);
        }
    }

    float? pendingScale;

    static (string Label, float Value)[] SizePresets => new[] { (T("Small", "Pequeno"), 0.85f), ("Normal", 1f), (T("Large", "Grande"), 1.15f), (T("Huge", "Enorme"), 1.3f) };

    void DrawAppearance()
    {
        Heading(T("Language and size", "Idioma e tamanho"));
        Gap(4);
        Row("Language / Idioma", () => Choice("lang", new[] { ("en", "English"), ("pt-BR", "Português (BR)") }
            .Select(o => (o.Item2, cfg.Language == o.Item1, (Action)(() => { cfg.Language = o.Item1; dirty = true; Loc.Pt = o.Item1 == "pt-BR"; })))));
        Row(T("Window opacity", "Opacidade da janela"), () =>
        {
            var op = cfg.WindowOpacity * 100f;
            ImGui.SetNextItemWidth(MathF.Min(240 * S, Avail));
            if (ImGui.SliderFloat("##opacity", ref op, 50, 100, "%.0f%%")) { cfg.WindowOpacity = op / 100f; dirty = true; }
            Tip(T("Makes the window background transparent to see the game behind.", "Deixa o fundo da janela transparente para ver o jogo atrás."));
        });
        Row(T("Size", "Tamanho"), () =>
        {
            Choice("sz", SizePresets.Select(p => (p.Label, Math.Abs(cfg.UiScale - p.Value) < 0.01f, (Action)(() => { cfg.UiScale = p.Value; pendingScale = null; dirty = true; }))));
            var pct = (pendingScale ?? cfg.UiScale) * 100f;
            ImGui.SetNextItemWidth(MathF.Min(240 * S, Avail));
            ImGui.SliderFloat("##scale", ref pct, 70, 160, "%.0f%%");
            if (ImGui.IsItemActive()) pendingScale = pct / 100f;
            if (ImGui.IsItemDeactivated() && pendingScale.HasValue)
            {
                cfg.UiScale = MathF.Round(pendingScale.Value * 20f) / 20f;
                dirty = true;
                pendingScale = null;
            }
            Tip(T("Drag and release: the size changes when you release.", "Arraste e solte: o tamanho muda quando você solta."));
        });
    }

    void DrawColors()
    {
        Heading(T("Colors", "Cores"));
        Gap(4);
        Row(T("Accent color", "Cor de destaque"), () =>
        {
            Swatches("acc", Theme.AccentPresets, cfg.AccentColor, c => { cfg.AccentColor = c; dirty = true; });
            CustomColor("accCustom", cfg.AccentColor, c => { cfg.AccentColor = c; dirty = true; });
        });
        Row(T("Background", "Fundo"), () =>
        {
            Swatches("bg", Theme.BackgroundPresets, cfg.BackgroundColor, c => { cfg.BackgroundColor = c; dirty = true; });
            CustomColor("bgCustom", cfg.BackgroundColor, c => { cfg.BackgroundColor = c; dirty = true; });
        });
        Gap(4);
        if (Widgets.Button("lookReset", null, T("Restore defaults", "Restaurar padrão")))
        {
            var d = new Configuration();
            cfg.AccentColor = d.AccentColor; cfg.BackgroundColor = d.BackgroundColor;
            cfg.WindowOpacity = d.WindowOpacity; cfg.UiScale = d.UiScale;
            pendingScale = null; dirty = true;
        }
    }

    static void Swatches(string id, (string Name, uint Rgb)[] presets, uint current, Action<uint> set)
    {
        var d = 24 * S;
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < presets.Length; i++)
        {
            if (i > 0) SameLineIf(d, 8 * S);
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(d))) set(presets[i].Rgb);
            var hovered = ImGui.IsItemHovered();
            if (hovered) { var nm = presets[i].Name.Split('|'); Widgets.Tooltip(T(nm[0], nm[^1])); }
            var c = pos + new Vector2(d / 2);
            dl.AddCircleFilled(c, d / 2 - 3 * S, Theme.Hex(presets[i].Rgb).U32());
            dl.AddCircle(c, d / 2 - 3 * S, Vector4.One.Alpha(0.15f).U32(), 0, 1);
            if (presets[i].Rgb == current) dl.AddCircle(c, d / 2, Theme.Text.U32(), 0, 2 * S);
            else if (hovered) dl.AddCircle(c, d / 2, Theme.TextMute.U32(), 0, 1.5f * S);
        }
    }

    static void CustomColor(string id, uint current, Action<uint> set)
    {
        SameLineIf(24 * S + 70 * S, 12 * S);
        var v = Theme.Hex(current);
        var rgb = new Vector3(v.X, v.Y, v.Z);
        if (ImGui.ColorEdit3("##" + id, ref rgb, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha))
            set(Theme.ToRgb(new Vector4(rgb, 1)));
        Tip(T("Pick another color", "Escolher outra cor"));
        ImGui.SameLine(0, 6 * S); ImGui.AlignTextToFramePadding(); Widgets.Muted(T("other", "outra"));
    }
}
