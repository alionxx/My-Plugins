using Dalamud.Configuration;
namespace TeamcraftBuyer;

// Cristais guardados em um retainer (lidos quando o retainer é aberto no sino).
[Serializable]
public class RetainerCrystals
{
    public string Name { get; set; } = "";
    public DateTime Updated { get; set; }
    public Dictionary<uint, int> Counts { get; set; } = new();
}

// Salvo automaticamente em %AppData%\XIVLauncher\pluginConfigs\TeamcraftBuyer.json (sobrevive a recompilacoes).
[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    // servidor e limites
    public string HomeDc { get; set; } = "Dynamis";
    public string HomeWorld { get; set; } = "";
    public bool CrossDc { get; set; }
    public int DcPenalty { get; set; } = 200_000;
    public int WorldPenalty { get; set; } = 20_000;
    public int MaxOverspend { get; set; } = 5_000;

    // lista colada
    public string Input { get; set; } = "";

    // configuracoes
    public float Tolerance { get; set; } = 1.15f;
    public int MaxGilPerItem { get; set; } = 500_000;
    public bool UseVendors { get; set; } = true;
    public int MaxReplans { get; set; } = 3;
    public string AvoidWorlds { get; set; } = "";       // mundos que o plugin nunca visita, separados por vírgula

    // atrasos
    public bool UseDelays { get; set; } = true;
    public int WorldMin { get; set; } = 1500;
    public int WorldMax { get; set; } = 3500;
    public int SearchMin { get; set; } = 400;
    public int SearchMax { get; set; } = 1200;
    public int BuyMin { get; set; } = 500;
    public int BuyMax { get; set; } = 1500;

    // cristais
    public Dictionary<uint, int> CrystalTargets { get; set; } = new();
    public int CrystalCap { get; set; } = 9999;          // limite do jogo por tipo de cristal
    public int CrystalMargin { get; set; } = 0;          // folga: deposita antes de chegar ao limite
    // personagem (content id) -> retainer id -> cristais
    public Dictionary<ulong, Dictionary<ulong, RetainerCrystals>> Retainers { get; set; } = new();

    // aparência
    public uint AccentColor { get; set; } = 0xE0AE4C;    // RGB da cor de destaque
    public uint BackgroundColor { get; set; } = 0x12141A; // RGB do fundo
    public float WindowOpacity { get; set; } = 1f;
    public float UiScale { get; set; } = 1f;             // tamanho do texto e da interface
    public string SidebarMode { get; set; } = "auto";    // auto | full | compact
    public string Language { get; set; } = "en";        // en | pt-BR
}
