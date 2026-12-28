using CraftingAssistant.Buying;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Crafting.Data;
using CraftingAssistant.Crafting.UI;
using CraftingAssistant.Flow;
using CraftingAssistant.Gil;
using CraftingAssistant.Planning;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CraftingAssistant;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Cmd { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objs { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle Life { get; private set; } = null!;
    [PluginService] internal static IMarketBoard Mb { get; private set; } = null!;
    [PluginService] internal static IFramework Fw { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Hooks { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IUnlockState Unlocks { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;

    internal static Configuration Cfg { get; private set; } = null!;
    internal static Fonts Fonts { get; private set; } = null!;
    /// <summary>Quanto leva cada ação: base de todas as previsões.</summary>
    internal static Timing.TimeBook Times { get; private set; } = null!;

    static AutoBuyer? buyer;
    static Runner? runner;

    readonly WindowSystem ws = new("CraftingAssistant");
    readonly PlannerModule planner;
    readonly CrystalTracker crystals;
    readonly StockTracker stock;
    readonly BuyerView buyerView;
    readonly FlowEngine flow;
    readonly GilHistory history;
    readonly MainWindow win;
    readonly List<string> commands = new();

    public Plugin()
    {
        Cfg = LoadConfig();
        Loc.Pt = Cfg.Language == "pt-BR";
        Theme.Configure(Cfg.AccentColor, Cfg.BackgroundColor, Cfg.WindowOpacity, Cfg.UiScale);
        Fonts = new Fonts(Cfg.UiScale);

        Times = new Timing.TimeBook(PluginInterface.GetPluginConfigDirectory());

        planner = new PlannerModule(Cfg.Planner);

        crystals = new CrystalTracker(Cfg.Buyer, Cfg.Save);
        buyer = new AutoBuyer(c => Cmd.ProcessCommand(c), crystals);
        buyerView = new BuyerView(buyer, Cfg.Buyer, crystals, Cfg.Save);

        var data = new GameData();
        stock = new StockTracker(Cfg.Crafter);
        runner = new Runner(Cfg.Crafter, data, stock);
        var crafterView = new CrafterView(Cfg.Crafter, data, stock, runner);

        flow = new FlowEngine(buyer, buyerView, runner, crafterView, data, stock, Cfg.Crafter);
        var flowView = new FlowView(flow, planner, buyer, buyerView, runner, data, stock, Cfg.Crafter);

        history = new GilHistory(Cfg.Gil, Cfg.Save);
        flow.Crafted += history.Crafted;
        var gilView = new GilView(new GilService(buyerView, data, stock, Cfg.Crafter), history, planner, buyerView, data, Cfg.Crafter, Cfg.Gil, Cfg.Save);

        win = new MainWindow(flow, flowView, gilView, planner, buyer, buyerView, runner, crafterView);
        ws.AddWindow(win);
        ws.AddWindow(planner.AddItemWindow);
        PluginInterface.UiBuilder.Draw += ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi += OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi += win.OpenSettings;

        AddCommand("/cassist", OnCommand, T("opens the window | all, plan, buy, craft, gil or settings = opens that tab | buy or craft + pause, stop or dry = controls it",
                                            "abre a janela | tudo, plan, buy, craft, gil ou settings = abre a aba | buy ou craft + pause, stop ou dry = controla a execução"));
        // comandos dos plugins antigos continuam valendo e abrem a aba certa
        AddCommand("/cplan", (_, _) => win.ToggleTab(Tab.Plan), T("opens the Plan tab", "abre a aba Planejar"));
        AddCommand("/craftplanner", (_, _) => win.ToggleTab(Tab.Plan));
        AddCommand("/tcbuy", (_, a) => BuyerCommand(a), T("opens the Buy tab | pause | stop | dry", "abre a aba Comprar | pause | stop | dry"));
        AddCommand("/aassist", (_, a) => CrafterCommand(a), T("opens the Craft tab | pause | stop | dry", "abre a aba Craftar | pause | stop | dry"));
        AddCommand("/artisanassister", (_, a) => CrafterCommand(a));
    }

    static Configuration LoadConfig()
    {
        if (PluginInterface.GetPluginConfig() is Configuration saved) return saved;

        static void Warn(Exception e, string what) => Log.Warning(e, $"Crafting Assistant: não consegui importar {what}");
        var configs = PluginInterface.ConfigFile.DirectoryName!;
        var cfg = LegacyImport.Load(configs, Warn);
        LegacyImport.CopyInventory(configs, PluginInterface.GetPluginConfigDirectory(), Warn);
        cfg.Save();
        return cfg;
    }

    /// <summary>Aplica a aparência escolhida e a barra do título. Depois: descartar a fonte e Theme.Pop(). O conteúdo usa PushContent.</summary>
    internal static IDisposable PushStyle()
    {
        Theme.Configure(Cfg.AccentColor, Cfg.BackgroundColor, Cfg.WindowOpacity, Cfg.UiScale);
        Fonts.EnsureScale(Cfg.UiScale);
        Theme.Push();
        var font = Fonts.Section.Push();
        Theme.PushTitleBar();
        return font;
    }

    /// <summary>Fonte e medidas do conteúdo da janela, até descartar.</summary>
    internal static IDisposable PushContent()
    {
        var font = Fonts.Body.Push();
        Theme.PushContent();
        return new ContentStyle(font);
    }

    sealed class ContentStyle(IDisposable font) : IDisposable
    {
        public void Dispose() { Dalamud.Bindings.ImGui.ImGui.PopStyleVar(3); font.Dispose(); }
    }

    /// <summary>No mundo de origem (só nele o sino abre os seus retainers).</summary>
    internal static bool OnHomeWorld => Objs.LocalPlayer is { } me && me.CurrentWorld.RowId == me.HomeWorld.RowId;

    // ---------- compra e craft usam os mesmos menus do jogo: só um trabalha por vez ----------
    internal static bool BuyerBusy() => Busy(buyer?.Active == true, T("Buying is in progress. Pause or stop it in the Buy tab before crafting.", "Há uma compra em andamento. Pause ou pare na aba Comprar antes de craftar."));
    internal static bool CrafterBusy() => Busy(runner?.Active == true, T("Crafting is in progress. Pause or stop it in the Craft tab before buying.", "Há um craft em andamento. Pause ou pare na aba Craftar antes de comprar."));

    static bool Busy(bool busy, string message)
    {
        if (busy) Chat.PrintError("[Crafting Assistant] " + message);
        return busy;
    }

    // ---------- comandos ----------
    void AddCommand(string name, IReadOnlyCommandInfo.HandlerDelegate handler, string? help = null)
    {
        // se o plugin antigo ainda estiver ligado, o comando continua sendo dele
        if (Cmd.Commands.ContainsKey(name)) return;
        if (Cmd.AddHandler(name, new CommandInfo(handler) { HelpMessage = help ?? "", ShowInHelp = help != null })) commands.Add(name);
    }

    void OnCommand(string command, string args)
    {
        var parts = args.Trim().ToLowerInvariant().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var rest = parts.Length > 1 ? parts[1] : "";
        switch (parts.FirstOrDefault())
        {
            case "all": case "tudo": win.ToggleTab(Tab.Flow); break;
            case "gil": win.ToggleTab(Tab.Gil); break;
            case "plan": win.ToggleTab(Tab.Plan); break;
            case "buy": BuyerCommand(rest); break;
            case "craft": CrafterCommand(rest); break;
            case "settings": win.OpenSettings(); break;
            default: win.Toggle(); break;
        }
    }

    void BuyerCommand(string args)
    {
        var b = buyer!;
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop": b.Stop(); Chat.Print(Buying.Loc.T("[TCBuy] Parado.")); break;
            case "pause":
            case "resume":
                if (b.State == Step.Idle) Chat.Print(Buying.Loc.T("[TCBuy] Nada em andamento."));
                else if (b.Paused || b.PauseRequested) b.Resume();
                else b.Pause();
                break;
            case "dry":
                b.DryRun = !b.DryRun;
                Chat.Print(b.DryRun ? Buying.Loc.T("[TCBuy] Simulação ligada: não compra nada.") : Buying.Loc.T("[TCBuy] Simulação desligada: compra de verdade."));
                break;
            default: win.ToggleTab(Tab.Buy); break;
        }
    }

    void CrafterCommand(string args)
    {
        var r = runner!;
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop": r.Stop(); break;
            case "pause":
            case "resume":
                if (!r.Running) Chat.Print("[Crafting Assistant] " + T("Nothing running.", "Nada em andamento."));
                else if (r.Paused || r.PauseRequested) r.Resume();
                else r.Pause();
                break;
            case "dry":
                r.DryRun = !r.DryRun;
                Chat.Print("[Crafting Assistant] " + (r.DryRun ? T("Simulation on: no retainer actions, no crafting.", "Simulação ligada: não mexe nos retainers nem crafta.")
                                                               : T("Simulation off.", "Simulação desligada.")));
                break;
            default: win.ToggleTab(Tab.Craft); break;
        }
    }

    void OpenMain() => win.IsOpen = true;

    public void Dispose()
    {
        foreach (var c in commands) Cmd.RemoveHandler(c);
        PluginInterface.UiBuilder.Draw -= ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi -= win.OpenSettings;
        ws.RemoveAllWindows();
        history.Dispose();
        buyerView.FlushSave();   // passa os valores da tela para a configuração antes de salvar
        flow.Dispose();
        runner?.Dispose(); runner = null;
        buyer?.Dispose(); buyer = null;
        Times.Dispose();
        stock.Dispose();
        crystals.Dispose();
        planner.Dispose();
        Cfg.Save();
        Fonts.Dispose();
    }
}
