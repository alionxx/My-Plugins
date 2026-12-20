using Dalamud.Configuration;

namespace CraftPlanner;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public List<CraftList> Lists { get; set; } = new();
    public int SelectedList { get; set; }

    /// <summary>Se ligado, intermediários que você já tem são descontados antes de calcular os materiais deles.</summary>
    public bool UseIntermediatesFromInventory { get; set; } = true;

    public bool IncludeRetainers { get; set; } = true;
    public bool IncludeSaddlebag { get; set; } = true;
    public bool IncludeArmory { get; set; } = true;
    public bool IncludeFcChest { get; set; } = false;

    /// <summary>Soma itens de todos os personagens (alts) em vez de só o personagem logado.</summary>
    public bool AllCharacters { get; set; } = false;

    public bool HideCompleted { get; set; } = false;

    public bool GroupByCategory { get; set; } = true;

    // idioma da interface: "en" (padrão) ou "pt-BR"
    public string Language { get; set; } = "en";

    // aparência
    public uint AccentColor { get; set; } = 0xE0AE4C;     // RGB da cor de destaque
    public uint BackgroundColor { get; set; } = 0x12141A; // RGB do fundo
    public float WindowOpacity { get; set; } = 1f;
    public float UiScale { get; set; } = 1f;              // tamanho do texto e da interface
    public string SidebarMode { get; set; } = "auto";     // auto | full | compact

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

[Serializable]
public class CraftList
{
    public string Name { get; set; } = "Nova lista";
    public List<CraftListEntry> Entries { get; set; } = new();
}

public enum EntryKind
{
    Recipe,
    Workshop,
}

[Serializable]
public class CraftListEntry
{
    public uint ItemId { get; set; }
    public int Quantity { get; set; } = 1;
    public EntryKind Kind { get; set; }
}
