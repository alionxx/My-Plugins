namespace CraftingAssistant.Planning;

[Serializable]
/// <summary>Listas e opções da aba Planejar. A aparência e o idioma ficam na Configuration do plugin.</summary>
public class PlannerConfig
{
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

    public void Save() => Plugin.Cfg.Save();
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
