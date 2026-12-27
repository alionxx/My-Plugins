using CraftingAssistant.Planning.Data;
using CraftingAssistant.Planning.UI;

namespace CraftingAssistant.Planning;

/// <summary>Tudo o que a aba Planejar usa: dados do jogo, inventário lido e as telas.</summary>
public sealed class PlannerModule : IDisposable
{
    public PlannerConfig Config { get; }
    public GameData GameData { get; }
    public InventoryTracker Inventory { get; }
    public PlannerView View { get; }
    public AddItemWindow AddItemWindow { get; }

    public PlannerModule(PlannerConfig config)
    {
        Config = config;
        GameData = new GameData();
        Inventory = new InventoryTracker(config);
        View = new PlannerView(this);
        AddItemWindow = new AddItemWindow(this);
    }

    public void Dispose()
    {
        AddItemWindow.Dispose();
        Inventory.Dispose();
    }
}
