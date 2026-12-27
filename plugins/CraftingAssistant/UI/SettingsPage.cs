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
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        var pad = (Avail < 620 * S ? new Vector2(14, 12) : new Vector2(26, 22)) * S;
        ImGui.SetCursorPos(pad);
        if (ImGui.BeginChild("##settingsInner", ImGui.GetContentRegionAvail() - new Vector2(pad.X, 6 * S), false))
        {
            PageHeader(T("Settings", "Configurações"), T("Everything is saved automatically.", "Tudo é salvo automaticamente."));
            var items = new List<(FontAwesomeIcon, string, string?, Vector4)>
            {
                (FontAwesomeIcon.Cog, T("General", "Geral"), null, Theme.TextDim),
                (FontAwesomeIcon.ClipboardList, T("Plan", "Planejar"), null, Theme.TextDim),
                (FontAwesomeIcon.ShoppingCart, T("Buy", "Comprar"), null, Theme.TextDim),
                (FontAwesomeIcon.Hammer, T("Craft", "Craftar"), null, Theme.TextDim),
            };
            Widgets.Segmented("setTabs", items, ref section);
            ImGui.Dummy(new Vector2(0, 6 * S));

            ImGui.PushID(section);
            switch (section)
            {
                case 1: planner.DrawSettings(); break;
                case 2: buyer.DrawSettings(); break;
                case 3: crafter.DrawSettings(); break;
                default: DrawGeneral(); break;
            }
            ImGui.PopID();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();

        // salva quando nenhum controle está sendo arrastado
        if (dirty && !ImGui.IsAnyItemActive()) { dirty = false; cfg.Save(); }
    }

    void DrawGeneral()
    {
        if (ImGui.BeginChild("##general", ImGui.GetContentRegionAvail(), false))
        {
            var loaded = Replaced.Where(r => Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == r.InternalName && p.IsLoaded)).Select(r => r.Name).ToList();
            if (loaded.Count > 0)
                Card("##old", () =>
                {
                    CardTitle(T("Old plugins still enabled", "Plugins antigos ainda ligados"));
                    Wrap(string.Join(", ", loaded), Theme.Warning);
                    Wrap(T("This plugin already does what they do. Disable them so the old commands open here and two copies never act at the same time.",
                           "Este plugin já faz o que eles fazem. Desligue-os para os comandos antigos abrirem aqui e para duas cópias nunca agirem ao mesmo tempo."), Theme.TextMute);
                }, Theme.Warning);
            Card("##look", DrawAppearance, Theme.Accent);
        }
        ImGui.EndChild();
    }

    float? pendingScale;

    static (string Label, float Value)[] SizePresets => new[] { (T("Small", "Pequeno"), 0.85f), ("Normal", 1f), (T("Large", "Grande"), 1.15f), (T("Huge", "Enorme"), 1.3f) };
    static (string Mode, FontAwesomeIcon Icon, string Label)[] SidebarModes => new[]
    {
        ("auto", FontAwesomeIcon.Magic, T("Automatic", "Automática")), ("full", FontAwesomeIcon.Columns, T("Full", "Completa")), ("compact", FontAwesomeIcon.Bars, T("Icons only", "Só ícones")),
    };

    void DrawAppearance()
    {
        CardTitle(T("Appearance", "Aparência"), T("Changes right away and is saved.", "Muda na hora e fica salvo."));
        Widgets.Dim("Language / Idioma");
        foreach (var (code, label) in new[] { ("en", "English"), ("pt-BR", "Português (BR)") })
        {
            if (code == "pt-BR") SameLineIf(Widgets.ButtonWidth(null, label), 6 * S);
            var on = cfg.Language == code;
            if (Widgets.Button("lang" + code, null, label, on ? ButtonKind.Primary : ButtonKind.Secondary)) { cfg.Language = code; dirty = true; Loc.Pt = code == "pt-BR"; }
        }
        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(T("Accent color", "Cor de destaque"));
        Swatches("acc", Theme.AccentPresets, cfg.AccentColor, c => { cfg.AccentColor = c; dirty = true; });
        CustomColor("accCustom", cfg.AccentColor, c => { cfg.AccentColor = c; dirty = true; });
        ImGui.Dummy(new Vector2(0, 2 * S));

        Widgets.Dim(T("Background", "Fundo"));
        Swatches("bg", Theme.BackgroundPresets, cfg.BackgroundColor, c => { cfg.BackgroundColor = c; dirty = true; });
        CustomColor("bgCustom", cfg.BackgroundColor, c => { cfg.BackgroundColor = c; dirty = true; });
        ImGui.Dummy(new Vector2(0, 2 * S));

        var op = cfg.WindowOpacity * 100f;
        if (Labeled(T("Window opacity (%)", "Opacidade da janela (%)"), 240 * S, id => ImGui.SliderFloat(id, ref op, 50, 100, "%.0f"),
                T("Makes the window background transparent to see the game behind.", "Deixa o fundo da janela transparente para ver o jogo atrás."))) { cfg.WindowOpacity = op / 100f; dirty = true; }

        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(T("Text and interface size", "Tamanho do texto e da interface"));
        for (int i = 0; i < SizePresets.Length; i++)
        {
            var (label, value) = SizePresets[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(null, label), 6 * S);
            var on = Math.Abs(cfg.UiScale - value) < 0.01f;
            if (Widgets.Button("sz" + label, null, label, on ? ButtonKind.Primary : ButtonKind.Secondary)) { cfg.UiScale = value; pendingScale = null; dirty = true; }
        }
        var pct = (pendingScale ?? cfg.UiScale) * 100f;
        Labeled(T("Fine tune (%)", "Ajuste fino (%)"), 240 * S, id =>
        {
            var changed = ImGui.SliderFloat(id, ref pct, 70, 160, "%.0f%%");
            if (ImGui.IsItemActive()) pendingScale = pct / 100f;
            if (ImGui.IsItemDeactivated() && pendingScale.HasValue)
            {
                cfg.UiScale = MathF.Round(pendingScale.Value * 20f) / 20f;
                dirty = true;
                pendingScale = null;
            }
            return changed;
        }, T("Drag and release: the size changes when you release.", "Arraste e solte: o tamanho muda quando você solta."));

        ImGui.Dummy(new Vector2(0, 2 * S));
        Widgets.Dim(T("Sidebar", "Barra lateral"));
        for (int i = 0; i < SidebarModes.Length; i++)
        {
            var (mode, icon, label) = SidebarModes[i];
            if (i > 0) SameLineIf(Widgets.ButtonWidth(icon, label), 6 * S);
            var on = cfg.SidebarMode == mode;
            if (Widgets.Button("sb" + mode, icon, label, on ? ButtonKind.Primary : ButtonKind.Secondary, 0,
                    mode == "auto" ? T("Turns into icons only when the window gets narrow.", "Vira só ícones quando a janela fica estreita.") : null)) { cfg.SidebarMode = mode; dirty = true; }
        }

        ImGui.Dummy(new Vector2(0, 4 * S));
        if (Widgets.Button("lookReset", FontAwesomeIcon.Undo, T("Restore defaults", "Restaurar padrão"), ButtonKind.Ghost))
        {
            var d = new Configuration();
            cfg.AccentColor = d.AccentColor; cfg.BackgroundColor = d.BackgroundColor;
            cfg.WindowOpacity = d.WindowOpacity; cfg.UiScale = d.UiScale; cfg.SidebarMode = d.SidebarMode;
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
