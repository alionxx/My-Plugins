using CraftingAssistant.Buying;
using CraftingAssistant.Crafting;
using CraftingAssistant.Planning;
using Newtonsoft.Json.Linq;

namespace CraftingAssistant;

/// <summary>
/// Na primeira vez que o plugin abre, copia listas, opções e estoques lidos dos três plugins antigos.
/// Só lê os arquivos deles; nada é alterado ou apagado.
/// </summary>
public static class LegacyImport
{
    /// <param name="configsDir">Pasta pluginConfigs do XIVLauncher.</param>
    /// <param name="warn">Recebe o erro de um arquivo que não pôde ser lido (os outros continuam).</param>
    public static Configuration Load(string configsDir, Action<Exception, string> warn)
    {
        var cfg = new Configuration();
        var planner = Read(configsDir, "CraftPlanner", warn);
        var buyer = Read(configsDir, "TeamcraftBuyer", warn);
        var crafter = Read(configsDir, "ArtisanAssister", warn);

        cfg.Planner = Convert<PlannerConfig>(planner, "CraftPlanner", warn);
        cfg.Buyer = Convert<BuyerConfig>(buyer, "TeamcraftBuyer", warn);
        cfg.Crafter = Convert<CrafterConfig>(crafter, "ArtisanAssister", warn);

        // português se algum deles estava em português ("pt" no Artisan Assister, "pt-BR" nos outros)
        var old = new[] { planner, buyer, crafter };
        if (old.Any(o => o?.Value<string>("Language")?.StartsWith("pt") == true))
            cfg.Language = "pt-BR";

        // aparência: a do primeiro plugin em que você mudou a cor de destaque ou o fundo
        (JObject? Json, uint Accent)[] looks = { (planner, 0xE0AE4C), (buyer, 0xE0AE4C), (crafter, 0x9A7CF0) };
        foreach (var (json, defaultAccent) in looks)
        {
            if (json == null) continue;
            var accent = json.Value<uint?>("AccentColor") ?? defaultAccent;
            var background = json.Value<uint?>("BackgroundColor") ?? cfg.BackgroundColor;
            if (accent == defaultAccent && background == cfg.BackgroundColor) continue;
            cfg.AccentColor = accent;
            cfg.BackgroundColor = background;
            cfg.WindowOpacity = json.Value<float?>("WindowOpacity") ?? cfg.WindowOpacity;
            cfg.UiScale = json.Value<float?>("UiScale") ?? cfg.UiScale;
            cfg.SidebarMode = json.Value<string>("SidebarMode") ?? cfg.SidebarMode;
            break;
        }
        return cfg;
    }

    /// <summary>Copia o inventário já lido pelo Craft Planner (retainers, saddlebag, alts), se ainda não houver um aqui.</summary>
    public static void CopyInventory(string configsDir, string ownDir, Action<Exception, string> warn)
    {
        try
        {
            var from = Path.Combine(configsDir, "CraftPlanner", "inventory.json");
            var to = Path.Combine(ownDir, "inventory.json");
            if (!File.Exists(from) || File.Exists(to)) return;
            Directory.CreateDirectory(ownDir);
            File.Copy(from, to);
        }
        catch (Exception e) { warn(e, "CraftPlanner/inventory.json"); }
    }

    static JObject? Read(string dir, string name, Action<Exception, string> warn)
    {
        try
        {
            var path = Path.Combine(dir, name + ".json");
            return File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e) { warn(e, name); return null; }
    }

    static T Convert<T>(JObject? json, string name, Action<Exception, string> warn) where T : new()
    {
        try { return json == null ? new T() : json.ToObject<T>() ?? new T(); }
        catch (Exception e) { warn(e, name); return new T(); }
    }
}
