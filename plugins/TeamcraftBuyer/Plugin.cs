using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
namespace TeamcraftBuyer;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] static IDalamudPluginInterface Pi { get; set; } = null!;
    [PluginService] static ICommandManager Cmd { get; set; } = null!;
    [PluginService] static IDataManager Data { get; set; } = null!;
    [PluginService] static IChatGui Chat { get; set; } = null!;
    [PluginService] static IClientState Client { get; set; } = null!;
    [PluginService] static IObjectTable Objs { get; set; } = null!;
    [PluginService] static ITargetManager Targets { get; set; } = null!;
    [PluginService] static IAddonLifecycle Life { get; set; } = null!;
    [PluginService] static IMarketBoard Mb { get; set; } = null!;
    [PluginService] static IFramework Fw { get; set; } = null!;
    [PluginService] static IGameInteropProvider Hooks { get; set; } = null!;

    readonly WindowSystem ws = new("TeamcraftBuyer");
    readonly MainWindow win;
    readonly AutoBuyer buyer;
    readonly Configuration cfg;
    readonly Action openUi;

    public Plugin()
    {
        cfg = Pi.GetPluginConfig() as Configuration ?? new Configuration();
        buyer = new AutoBuyer(Life, Mb, Fw, Client, Chat, Objs, Targets, Hooks, c => Cmd.ProcessCommand(c));
        win = new MainWindow(Data, buyer, cfg, () => Pi.SavePluginConfig(cfg));
        ws.AddWindow(win);
        openUi = () => win.IsOpen = true;
        Pi.UiBuilder.Draw += ws.Draw;
        Pi.UiBuilder.OpenMainUi += openUi;
        Pi.UiBuilder.OpenConfigUi += openUi;
        Cmd.AddHandler("/tcbuy", new CommandInfo(OnCommand)
        {
            HelpMessage = "/tcbuy = abre | stop = para | dry = simulacao (padrao) | live = compra de verdade"
        });
    }

    void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "stop": buyer.Stop(); Chat.Print("[TCBuy] Parado."); break;
            case "live": buyer.DryRun = false; Chat.Print("[TCBuy] MODO REAL: vai comprar de verdade."); break;
            case "dry": buyer.DryRun = true; Chat.Print("[TCBuy] Modo simulacao: nao compra."); break;
            default: win.IsOpen = !win.IsOpen; break;
        }
    }

    public void Dispose()
    {
        win.FlushSave();                       // salva antes de descarregar (recompilacao/hot-reload)
        Cmd.RemoveHandler("/tcbuy");
        buyer.Dispose();
        Pi.UiBuilder.Draw -= ws.Draw;
        Pi.UiBuilder.OpenMainUi -= openUi;
        Pi.UiBuilder.OpenConfigUi -= openUi;
        ws.RemoveAllWindows();
    }
}
