using System.Numerics;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Crafting.UI;
using CraftingAssistant.Flow;
using CraftingAssistant.Gil;
using CraftingAssistant.Planning;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace CraftingAssistant.UI;

public enum Tab { Flow, Plan, Buy, Craft, Gil, Settings }

/// <summary>Janela única do plugin: o menu à esquerda, a tela da aba escolhida e, enquanto algo roda, a barra de andamento no rodapé.</summary>
public sealed class MainWindow : Window
{
    readonly FlowEngine flow;
    readonly FlowView flowView;
    readonly GilView gilView;
    readonly PlannerModule planner;
    readonly AutoBuyer buyer;
    readonly BuyerView buyerView;
    readonly Runner runner;
    readonly CrafterView crafterView;
    readonly SettingsPage settings;
    readonly RunBar runBar;

    Tab tab = Tab.Flow;
    IDisposable? titleFont;

    static float S => Theme.Scale;

    /// <summary>Os espaços completam o recuo do título: a margem da barra é só a dos botões (veja Theme.PushTitleBar).</summary>
    internal static string Title(string text) => "  " + text;

    public MainWindow(FlowEngine flow, FlowView flowView, GilView gilView, PlannerModule planner, AutoBuyer buyer, BuyerView buyerView, Runner runner, CrafterView crafterView)
        : base(Title("Crafting Assistant") + "###CraftingAssistant", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.flow = flow; this.flowView = flowView;
        flowView.OpenTab = t => tab = t;
        this.gilView = gilView;
        gilView.OpenTab = t => tab = t;
        this.planner = planner; this.buyer = buyer; this.buyerView = buyerView; this.runner = runner; this.crafterView = crafterView;
        buyerView.PlannerMissing = planner.View.MissingNow;
        crafterView.DrawNeeds = (items, sig) => planner.View.DrawNeeds(items.Select(e => new Planning.CraftListEntry { ItemId = e.ItemId, Quantity = e.Quantity, Kind = (Planning.EntryKind)(int)e.Kind }), sig);
        runBar = new RunBar(flow, buyer, runner);
        settings = new SettingsPage(planner.View, buyerView, crafterView);
        Size = new Vector2(1280, 820);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 440), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    /// <summary>Abre na aba pedida; se ela já está na tela, fecha a janela.</summary>
    public void ToggleTab(Tab t)
    {
        IsOpen = !(IsOpen && tab == t);
        tab = t;
    }

    public void OpenSettings()
    {
        tab = Tab.Settings;
        IsOpen = true;
    }

    public override void PreDraw() => titleFont = Plugin.PushStyle();

    public override void PostDraw()
    {
        titleFont?.Dispose();
        titleFont = null;
        Theme.Pop();
    }

    public override void Draw()
    {
        using var style = Plugin.PushContent();
        var origin = ImGui.GetCursorScreenPos();
        var whole = ImGui.GetContentRegionAvail();
        var narrow = whole.X < 860 * S;
        var dock = MathF.Round((narrow ? 92 : 212) * S);
        DrawDock(origin, new Vector2(dock, whole.Y), narrow);

        // cada aba fica no seu próprio quadro: rolagem e IDs não se misturam
        var start = origin + new Vector2(dock, 0);
        var area = new Vector2(whole.X - dock, whole.Y);
        Art.Backdrop(tab, start, area.X, MathF.Min(Art.PaintingHeight, whole.Y));
        if (runBar.Visible) area.Y -= RunBar.Height;
        ImGui.SetCursorScreenPos(start);
        if (ImGui.BeginChild($"##tab{tab}", area, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            switch (tab)
            {
                case Tab.Flow: flowView.Draw(); break;
                case Tab.Plan: planner.View.Draw(); break;
                case Tab.Buy: buyerView.Draw(); break;
                case Tab.Craft: crafterView.Draw(); break;
                case Tab.Gil: gilView.Draw(); break;
                case Tab.Settings: settings.Draw(); break;
            }
        }
        ImGui.EndChild();
        if (runBar.Visible)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(0, area.Y));
            if (runBar.Draw() is { } open) tab = open;
        }

        buyerView.AutoSave();
        crafterView.AutoSave();
    }

    // navegação: ícone e nome lado a lado; em janela estreita, o nome vai para baixo do ícone
    void DrawDock(Vector2 start, Vector2 size, bool narrow)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(start, start + size, Theme.Raised.U32(), 8 * S, ImDrawFlags.RoundCornersBottomLeft);
        var items = new (Tab Tab, string Label, bool Running)[]
        {
            (Tab.Flow, T("Do it all", "Fazer tudo"), flow.Running),
            (Tab.Plan, T("Plan", "Planejar"), false),
            (Tab.Buy, T("Buy", "Comprar"), buyer.State != Step.Idle),
            (Tab.Craft, T("Craft", "Craftar"), runner.Running),
            (Tab.Gil, "Gil Making", false),
            (Tab.Settings, T("Settings", "Ajustes"), false),
        };
        var pad = (narrow ? 6 : 12) * S;
        var icon = (narrow ? 30 : 34) * S;
        var line = ImGui.GetTextLineHeight();
        // janela baixa: aperta as linhas
        var step = MathF.Min((narrow ? icon + line + 24 * S : 64 * S), (size.Y - pad * 2) / items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            var (t, label, running) = items[i];
            var p = start + new Vector2(pad, i == items.Length - 1 ? size.Y - step - pad : pad + step * i);
            var q = p + new Vector2(size.X - pad * 2, step - 6 * S);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##main{t}", new Vector2(q.X - p.X, step))) tab = t;
            var hovered = ImGui.IsItemHovered();
            var active = tab == t;
            var bg = active ? Theme.Raised.Mix(Theme.Accent, 0.16f) : hovered ? Theme.Surface2 : Theme.Raised;
            if (active || hovered) dl.AddRectFilled(p, q, bg.U32(), 8 * S);
            var mid = (p + q) / 2;
            var at = narrow ? new Vector2(mid.X - icon / 2, mid.Y - (icon + line + 3 * S) / 2) : new Vector2(p.X + 16 * S, mid.Y - icon / 2);
            MenuIcons.Draw(dl, t, at, icon, active ? Theme.Accent : hovered ? Theme.Text : Theme.TextDim);
            // ao lado do ícone o nome usa a letra maior
            using (narrow ? null : Plugin.Fonts.Section.Push())
            {
                var name = narrow ? new Vector2(mid.X - ImGui.CalcTextSize(label).X / 2, at.Y + icon + 3 * S) : new Vector2(at.X + icon + 14 * S, mid.Y - ImGui.GetTextLineHeight() / 2);
                dl.AddText(name, (active || hovered ? Theme.Text : Theme.TextDim).U32(), label);
            }
            if (!running) continue;
            var c = narrow ? at + new Vector2(icon + 2 * S, 0) : new Vector2(q.X - 12 * S, mid.Y);
            dl.AddCircleFilled(c, 6 * S, bg.U32());
            dl.AddCircleFilled(c, 4 * S, Theme.Success.U32());
        }
    }
}
