using ArtisanAssister.Automation;
using ArtisanAssister.Data;
using ArtisanAssister.UI;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
namespace ArtisanAssister;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Cmd { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objs { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IFramework Fw { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;

    internal static Fonts Fonts { get; private set; } = null!;

    static readonly string[] Commands = { "/aassist", "/artisanassister" };

    readonly WindowSystem ws = new("ArtisanAssister");
    readonly MainWindow win;
    readonly Configuration cfg;
    readonly StockTracker stock;
    readonly Runner runner;
    readonly Action openUi;

    public Plugin()
    {
        cfg = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Loc.Pt = cfg.Language == "pt";
        Theme.Configure(cfg.AccentColor, cfg.BackgroundColor, cfg.WindowOpacity, cfg.UiScale);
        Fonts = new Fonts(cfg.UiScale);
        var data = new GameData();
        stock = new StockTracker(cfg);
        runner = new Runner(cfg, data, stock);
        win = new MainWindow(cfg, data, stock, runner);
        ws.AddWindow(win);
        openUi = () => win.IsOpen = true;
        PluginInterface.UiBuilder.Draw += ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi += openUi;
        PluginInterface.UiBuilder.OpenConfigUi += openUi;
        foreach (var c in Commands)
            Cmd.AddHandler(c, new CommandInfo(OnCommand)
            {
                HelpMessage = T("opens the window | pause = pause or resume | stop = stop | dry = toggle simulation", "abre a janela | pause = pausa ou continua | stop = para | dry = liga/desliga simulação"),
                ShowInHelp = c == Commands[0],
            });
    }

    void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop": runner.Stop(); break;
            case "pause":
            case "resume":
                if (!runner.Running) Chat.Print("[Artisan Assister] " + T("Nothing running.", "Nada em andamento."));
                else if (runner.Paused || runner.PauseRequested) runner.Resume();
                else runner.Pause();
                break;
            case "dry":
                runner.DryRun = !runner.DryRun;
                Chat.Print("[Artisan Assister] " + (runner.DryRun ? T("Simulation on: no retainer actions, no crafting.", "Simulação ligada: não mexe nos retainers nem crafta.")
                                         : T("Simulation off.", "Simulação desligada.")));
                break;
            default: win.IsOpen = !win.IsOpen; break;
        }
    }

    public void Dispose()
    {
        foreach (var c in Commands) Cmd.RemoveHandler(c);
        runner.Dispose();
        stock.Dispose();
        cfg.Save();
        PluginInterface.UiBuilder.Draw -= ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= openUi;
        PluginInterface.UiBuilder.OpenConfigUi -= openUi;
        ws.RemoveAllWindows();
        Fonts.Dispose();
    }
}
