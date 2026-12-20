using Dalamud.Configuration;
namespace ArtisanAssister;

public enum EntryKind { Recipe, Workshop }

// Um produto pedido: receita normal ou projeto do workshop da FC (ex.: peça de submarino).
[Serializable]
public class CraftEntry
{
    public uint ItemId { get; set; }
    public int Quantity { get; set; } = 1;
    public EntryKind Kind { get; set; }
}

// Itens guardados em um retainer (lidos quando ele é aberto no sino, por você ou pelo plugin).
[Serializable]
public class RetainerStock
{
    public string Name { get; set; } = "";
    public DateTime Updated { get; set; }
    public Dictionary<uint, int> Items { get; set; } = new();
    public int FreeSlots { get; set; } = -1;   // espaços livres nas páginas de itens (-1 = desconhecido)
}

// Salvo em %AppData%\XIVLauncher\pluginConfigs\ArtisanAssister.json
[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // lista de produtos
    public List<CraftEntry> Entries { get; set; } = new();

    // limites
    public int CrystalCap { get; set; } = 9999;      // limite do jogo por tipo de cristal
    public int CrystalMargin { get; set; } = 0;       // folga abaixo do limite
    public int ReserveSlots { get; set; } = 5;        // espaços do inventário que o plugin nunca usa
    public bool UseLiveFreeSlots { get; set; } = true; // conta os espaços livres de agora (senão usa 140)

    // comportamento
    public bool UseFinalsFromStock { get; set; } = true;        // produtos que você já tem não são craftados de novo
    public bool UseIntermediatesFromStock { get; set; } = true; // intermediários prontos são retirados em vez de craftados
    public bool DepositLeftovers { get; set; } = true;    // guarda sobras da etapa que a próxima não usa
    public bool DepositCrystalsAtEnd { get; set; } = false;
    public bool UseLifestreamBell { get; set; } = false;  // /li binn quando não há sino por perto
    public int MaxCraftRetries { get; set; } = 1;
    public bool QuickSynth { get; set; } = false;         // craftar tudo por quick synth (itens saem NQ)

    // atrasos
    public bool UseDelays { get; set; } = true;
    public int DelayMin { get; set; } = 300;
    public int DelayMax { get; set; } = 900;

    // personagem (content id) -> retainer id -> itens
    public Dictionary<ulong, Dictionary<ulong, RetainerStock>> Retainers { get; set; } = new();

    // aparência (igual aos outros plugins)
    public uint AccentColor { get; set; } = 0x9A7CF0;
    public uint BackgroundColor { get; set; } = 0x12141A;
    public float WindowOpacity { get; set; } = 1f;
    public float UiScale { get; set; } = 1f;
    public string Language { get; set; } = "en";        // en | pt
    public string SidebarMode { get; set; } = "auto";   // auto | full | compact

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
