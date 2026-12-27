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

/// <summary>Janela única do plugin: barra do topo com as abas Fazer tudo, Planejar, Comprar, Craftar e Gil Making, e a tela da aba escolhida embaixo.</summary>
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

    Tab tab = Tab.Flow;
    IDisposable? bodyFont;

    static float S => Theme.Scale;

    public MainWindow(FlowEngine flow, FlowView flowView, GilView gilView, PlannerModule planner, AutoBuyer buyer, BuyerView buyerView, Runner runner, CrafterView crafterView)
        : base("Crafting Assistant###CraftingAssistant", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.flow = flow; this.flowView = flowView;
        flowView.OpenTab = t => tab = t;
        this.gilView = gilView;
        gilView.OpenTab = t => tab = t;
        this.planner = planner; this.buyer = buyer; this.buyerView = buyerView; this.runner = runner; this.crafterView = crafterView;
        settings = new SettingsPage(planner.View, buyerView, crafterView);
        Size = new Vector2(1100, 780);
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

    public override void PreDraw() => bodyFont = Plugin.PushStyle();

    public override void PostDraw()
    {
        bodyFont?.Dispose();
        bodyFont = null;
        Theme.Pop();
    }

    public override void Draw()
    {
        DrawTopBar();

        // cada aba fica no seu próprio quadro: rolagem e IDs não se misturam
        if (ImGui.BeginChild($"##tab{tab}", ImGui.GetContentRegionAvail(), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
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

        buyerView.AutoSave();
        crafterView.AutoSave();
    }

    void DrawTopBar()
    {
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var start = ImGui.GetCursorPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = 58 * S;
        var pad = 14 * S;
        var narrow = w < 620 * S;

        dl.AddRectFilled(origin, origin + new Vector2(w, h), Theme.Sidebar.U32());
        dl.AddLine(origin + new Vector2(0, h), origin + new Vector2(w, h), Theme.Border.U32());

        // marca (janela estreita: só o ícone)
        var logo = 34 * S;
        var p = origin + new Vector2(pad, (h - logo) / 2);
        dl.AddRectFilled(p, p + new Vector2(logo), Theme.Accent.U32(), 9 * S);
        dl.AddRectFilled(p, p + new Vector2(logo, logo / 2), Vector4.One.Alpha(0.12f).U32(), 9 * S);
        Widgets.DrawIconCentered(dl, p + new Vector2(logo / 2), FontAwesomeIcon.Hammer, Theme.AccentText);
        var x = pad + logo + 14 * S;
        if (!narrow)
        {
            using (Plugin.Fonts.Heading.Push())
            {
                const string name = "CRAFTING ASSISTANT";
                var ts = ImGui.CalcTextSize(name);
                dl.AddText(origin + new Vector2(x, (h - ts.Y) / 2), Theme.Text.U32(), name);
                x += ts.X + 24 * S;
            }
        }

        // abas
        var barH = 34 * S;
        var gear = 34 * S;
        var tabsW = MathF.Max(120 * S, w - x - gear - pad * 2);
        ImGui.SetCursorPos(start + new Vector2(x, (h - barH) / 2));
        if (ImGui.BeginChild("##tabs", new Vector2(tabsW, barH), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var (buyText, buyColor) = RunBadge(buyer.State != Step.Idle, buyer.Paused || buyer.PauseRequested);
            var (craftText, craftColor) = RunBadge(runner.Running, runner.Paused || runner.PauseRequested);
            var (flowText, flowColor) = RunBadge(flow.Running, flow.Paused);
            var items = new List<(FontAwesomeIcon, string, string?, Vector4)>
            {
                (FontAwesomeIcon.Magic, T("Do it all", "Fazer tudo"), flowText, flowColor),
                (FontAwesomeIcon.ClipboardList, T("Plan", "Planejar"), null, Theme.TextDim),
                (FontAwesomeIcon.ShoppingCart, T("Buy", "Comprar"), buyText, buyColor),
                (FontAwesomeIcon.Hammer, T("Craft", "Craftar"), craftText, craftColor),
                (FontAwesomeIcon.Coins, "Gil Making", null, Theme.TextDim),
            };
            var selected = tab == Tab.Settings ? -1 : (int)tab;
            if (Widgets.Segmented("mainTabs", items, ref selected)) tab = (Tab)selected;
        }
        ImGui.EndChild();

        ImGui.SetCursorPos(start + new Vector2(w - pad - gear, (h - ImGui.GetFrameHeight()) / 2));
        if (Widgets.Button("gear", FontAwesomeIcon.Cog, null, tab == Tab.Settings ? ButtonKind.Primary : ButtonKind.Ghost, gear, T("Settings", "Configurações")))
            tab = Tab.Settings;

        ImGui.SetCursorPos(start + new Vector2(0, h + 1));
    }

    static (string? Text, Vector4 Color) RunBadge(bool running, bool paused) =>
        !running ? (null, Theme.TextDim)
        : paused ? (T("paused", "pausado"), Theme.Warning)
        : (T("running", "rodando"), Theme.Success);
}
