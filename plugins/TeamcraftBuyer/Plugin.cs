using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using TeamcraftBuyer.UI;
namespace TeamcraftBuyer;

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
    [PluginService] internal static ICondition Condition { get; private set; } = null!;

    internal static Fonts Fonts { get; private set; } = null!;

    readonly WindowSystem ws = new("TeamcraftBuyer");
    readonly MainWindow win;
    readonly AutoBuyer buyer;
    readonly Configuration cfg;
    readonly CrystalTracker crystals;
    readonly Action openUi;

    public Plugin()
    {
        cfg = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Loc.Lang = cfg.Language;
        UI.Theme.Configure(cfg.AccentColor, cfg.BackgroundColor, cfg.WindowOpacity, cfg.UiScale);
        Fonts = new Fonts(cfg.UiScale);
        crystals = new CrystalTracker(cfg, () => PluginInterface.SavePluginConfig(cfg));
        buyer = new AutoBuyer(c => Cmd.ProcessCommand(c), crystals);
        win = new MainWindow(buyer, cfg, crystals, () => PluginInterface.SavePluginConfig(cfg));
        ws.AddWindow(win);
        openUi = () => win.IsOpen = true;
        PluginInterface.UiBuilder.Draw += ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi += openUi;
        PluginInterface.UiBuilder.OpenConfigUi += openUi;
        Cmd.AddHandler("/tcbuy", new CommandInfo(OnCommand)
        {
            HelpMessage = "/tcbuy = open | pause = pause or resume | stop = stop | dry = toggle simulation"
        });
    }

    void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop": buyer.Stop(); Chat.Print(Loc.T("[TCBuy] Parado.")); break;
            case "pause":
            case "resume":
                if (buyer.State == Step.Idle) Chat.Print(Loc.T("[TCBuy] Nada em andamento."));
                else if (buyer.Paused || buyer.PauseRequested) buyer.Resume();
                else buyer.Pause();
                break;
            case "dry":
                buyer.DryRun = !buyer.DryRun;
                Chat.Print(buyer.DryRun ? Loc.T("[TCBuy] Simulação ligada: não compra nada.") : Loc.T("[TCBuy] Simulação desligada: compra de verdade."));
                break;
            default: win.IsOpen = !win.IsOpen; break;
        }
    }

    public void Dispose()
    {
        win.FlushSave();                       // salva antes de descarregar (recompilacao/hot-reload)
        Cmd.RemoveHandler("/tcbuy");
        buyer.Dispose();
        crystals.Dispose();
        PluginInterface.UiBuilder.Draw -= ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= openUi;
        PluginInterface.UiBuilder.OpenConfigUi -= openUi;
        ws.RemoveAllWindows();
        Fonts.Dispose();
    }
}
