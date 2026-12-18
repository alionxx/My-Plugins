using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ModeloPlugin.Windows;

namespace ModeloPlugin;

public sealed class Plugin : IDalamudPlugin
{
    // O Dalamud preenche estes serviços sozinho. Lista completa: https://dalamud.dev/api/
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/modeloplugin";

    private readonly WindowSystem windowSystem = new("ModeloPlugin");
    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;

    public Configuration Configuration { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        mainWindow = new MainWindow(this);
        configWindow = new ConfigWindow(this);
        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(configWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Abre a janela do Modelo Plugin.",
        });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMain;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfig;

        Log.Information("Plugin carregado.");
    }

    // Tudo o que foi registrado no construtor precisa ser desfeito aqui.
    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMain;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfig;

        windowSystem.RemoveAllWindows();
        CommandManager.RemoveHandler(CommandName);
    }

    public void ToggleMain() => mainWindow.Toggle();
    public void ToggleConfig() => configWindow.Toggle();

    private void OnCommand(string command, string args) => ToggleMain();
}
