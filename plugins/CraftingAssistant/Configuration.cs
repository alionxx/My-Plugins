using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Planning;
using Dalamud.Configuration;

namespace CraftingAssistant;

/// <summary>Salvo em %AppData%\XIVLauncher\pluginConfigs\CraftingAssistant.json. Aparência e idioma valem para todas as abas.</summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public PlannerConfig Planner { get; set; } = new();
    public BuyerConfig Buyer { get; set; } = new();
    public Gil.GilConfig Gil { get; set; } = new();
    public CrafterConfig Crafter { get; set; } = new();

    // aparência
    public uint AccentColor { get; set; } = 0xE0AE4C;     // RGB da cor de destaque
    public uint BackgroundColor { get; set; } = 0x12141A; // RGB do fundo
    public float WindowOpacity { get; set; } = 1f;
    public float UiScale { get; set; } = 1f;              // tamanho do texto e da interface
    public string SidebarMode { get; set; } = "auto";     // auto | full | compact
    public string Language { get; set; } = "en";          // en | pt-BR

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
