using CraftPlanner.Data;
using CraftPlanner.UI;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CraftPlanner;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;

    private static readonly string[] Commands = { "/craftplanner", "/cplan" };

    public Configuration Configuration { get; }
    public GameData GameData { get; }
    public InventoryTracker Inventory { get; }
    public Fonts Fonts { get; }

    public readonly WindowSystem WindowSystem = new("CraftPlanner");
    public MainWindow MainWindow { get; }
    public AddItemWindow AddItemWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Loc.SetLanguage(Configuration.Language);
        if (Configuration.Lists.Count == 0)
            Configuration.Lists.Add(new CraftList { Name = "Minha lista" });

        GameData = new GameData();
        Inventory = new InventoryTracker(Configuration);
        Theme.Configure(Configuration.AccentColor, Configuration.BackgroundColor, Configuration.WindowOpacity, Configuration.UiScale);
        Fonts = new Fonts(Configuration.UiScale);

        MainWindow = new MainWindow(this);
        AddItemWindow = new AddItemWindow(this);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(AddItemWindow);

        foreach (var cmd in Commands)
        {
            CommandManager.AddHandler(cmd, new CommandInfo(OnCommand)
            {
                HelpMessage = Loc.T("Abre o Craft Planner."),
            });
        }

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMain;
        PluginInterface.UiBuilder.OpenConfigUi += MainWindow.OpenSettings;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMain;
        PluginInterface.UiBuilder.OpenConfigUi -= MainWindow.OpenSettings;

        foreach (var cmd in Commands)
            CommandManager.RemoveHandler(cmd);

        WindowSystem.RemoveAllWindows();
        MainWindow.Dispose();
        AddItemWindow.Dispose();
        Inventory.Dispose();
        Fonts.Dispose();
    }

    /// <summary>Aplica a aparência escolhida (cores, opacidade, tamanho) e empurra o tema e a fonte do texto.</summary>
    public IDisposable PushStyle()
    {
        var c = Configuration;
        Theme.Configure(c.AccentColor, c.BackgroundColor, c.WindowOpacity, c.UiScale);
        Fonts.EnsureScale(c.UiScale);
        Theme.Push();
        var font = Fonts.Body.Push();
        Theme.PushTitleBar();
        return font;
    }

    private void OnCommand(string command, string args) => ToggleMain();

    private void ToggleMain() => MainWindow.Toggle();
}
