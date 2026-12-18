using System.Text.Json;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace CraftPlanner.Data;

public enum SourceKind
{
    Inventory,
    Crystals,
    Armory,
    Saddlebag,
    Retainer,
    FcChest,
}

public class SourceInventory
{
    public string Label { get; set; } = "";
    public SourceKind Kind { get; set; }
    public DateTime Updated { get; set; }
    public Dictionary<uint, int> Items { get; set; } = new();
}

public class CharacterInventory
{
    public string Name { get; set; } = "";
    public Dictionary<string, SourceInventory> Sources { get; set; } = new();
}

public readonly record struct ItemLocation(string Character, string Source, int Quantity);

/// <summary>
/// Lê os containers do jogo (inventário, cristais, armoury, saddlebag, baú da FC, retainers) e guarda
/// um cache em disco, por personagem. Retainers, saddlebag e baú da FC só são lidos pelo jogo quando abertos,
/// então o cache mantém a última leitura de cada um.
/// </summary>
public sealed unsafe class InventoryTracker : IDisposable
{
    private static readonly InventoryType[] BagTypes =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
    };

    private static readonly InventoryType[] CrystalTypes = { InventoryType.Crystals };

    private static readonly InventoryType[] ArmoryTypes =
    {
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryWaist, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets,
        InventoryType.ArmoryEar, InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        InventoryType.ArmorySoulCrystal,
    };

    private static readonly InventoryType[] SaddlebagTypes =
    {
        InventoryType.SaddleBag1, InventoryType.SaddleBag2,
        InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    };

    private static readonly InventoryType[] FcChestTypes =
    {
        InventoryType.FreeCompanyPage1, InventoryType.FreeCompanyPage2, InventoryType.FreeCompanyPage3,
        InventoryType.FreeCompanyPage4, InventoryType.FreeCompanyPage5, InventoryType.FreeCompanyCrystals,
    };

    private static readonly InventoryType[] RetainerTypes =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3,
        InventoryType.RetainerPage4, InventoryType.RetainerPage5, InventoryType.RetainerPage6,
        InventoryType.RetainerPage7, InventoryType.RetainerCrystals, InventoryType.RetainerMarket,
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly Configuration config;
    private readonly string cachePath;
    private DateTime nextScan = DateTime.MinValue;
    private DateTime nextSave = DateTime.MinValue;
    private bool dirty;

    // Evita gravar o retainer errado logo após trocar de retainer: só grava depois de vê-lo ativo em duas leituras.
    private ulong pendingRetainerId;

    public Dictionary<ulong, CharacterInventory> Characters { get; private set; } = new();

    /// <summary>Incrementa sempre que alguma contagem muda; usado pela UI para recalcular.</summary>
    public int Version { get; private set; }

    public InventoryTracker(Configuration config)
    {
        this.config = config;
        cachePath = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "inventory.json");
        Load();
        Plugin.Framework.Update += OnUpdate;
        Plugin.ClientState.Logout += OnLogout;
    }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnUpdate;
        Plugin.ClientState.Logout -= OnLogout;
        Save();
    }

    public ulong CurrentContentId => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.ContentId : 0;

    private void OnLogout(int type, int code) => Save();

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (now < nextScan)
            return;
        nextScan = now.AddSeconds(1);

        try
        {
            Scan(now);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "CraftPlanner: erro ao ler inventário");
        }

        if (dirty && now >= nextSave)
        {
            Save();
            nextSave = now.AddSeconds(30);
        }
    }

    private void Scan(DateTime now)
    {
        if (!Plugin.ClientState.IsLoggedIn || !Plugin.PlayerState.IsLoaded)
            return;

        var contentId = Plugin.PlayerState.ContentId;
        if (contentId == 0)
            return;

        if (!Characters.TryGetValue(contentId, out var character))
            Characters[contentId] = character = new CharacterInventory();
        character.Name = Plugin.PlayerState.CharacterName;

        Store(character, "inventory", "Inventário", SourceKind.Inventory, BagTypes, now);
        Store(character, "crystals", "Cristais", SourceKind.Crystals, CrystalTypes, now);
        Store(character, "armory", "Armoury Chest", SourceKind.Armory, ArmoryTypes, now);
        Store(character, "saddlebag", "Saddlebag", SourceKind.Saddlebag, SaddlebagTypes, now);
        Store(character, "fcchest", "Baú da FC", SourceKind.FcChest, FcChestTypes, now);

        var rm = RetainerManager.Instance();
        if (rm == null)
            return;

        var retainer = rm->GetActiveRetainer();
        if (retainer == null || retainer->RetainerId == 0)
        {
            pendingRetainerId = 0;
            return;
        }

        if (pendingRetainerId != retainer->RetainerId)
        {
            pendingRetainerId = retainer->RetainerId;
            return;
        }

        Store(character, $"retainer:{retainer->RetainerId}", $"Retainer {retainer->NameString}", SourceKind.Retainer, RetainerTypes, now);
    }

    private void Store(CharacterInventory character, string key, string label, SourceKind kind, InventoryType[] types, DateTime now)
    {
        var items = ReadContainers(types, out var anyLoaded);
        if (!anyLoaded)
            return; // container não carregado (ex.: saddlebag nunca aberto nesta sessão): mantém o cache antigo

        if (!character.Sources.TryGetValue(key, out var source))
            character.Sources[key] = source = new SourceInventory();

        source.Label = label;
        source.Kind = kind;
        source.Updated = now;

        if (!SameItems(source.Items, items))
        {
            source.Items = items;
            Version++;
            dirty = true;
        }
    }

    private static Dictionary<uint, int> ReadContainers(InventoryType[] types, out bool anyLoaded)
    {
        anyLoaded = false;
        var result = new Dictionary<uint, int>();
        var im = InventoryManager.Instance();
        if (im == null)
            return result;

        foreach (var type in types)
        {
            var container = im->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                continue;

            anyLoaded = true;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0 || slot->Quantity <= 0)
                    continue;

                var id = slot->GetBaseItemId(); // HQ e NQ contam como o mesmo item
                result[id] = result.GetValueOrDefault(id) + slot->Quantity;
            }
        }

        return result;
    }

    private static bool SameItems(Dictionary<uint, int> a, Dictionary<uint, int> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var (k, v) in a)
        {
            if (!b.TryGetValue(k, out var other) || other != v)
                return false;
        }
        return true;
    }

    private bool IsIncluded(SourceKind kind) => kind switch
    {
        SourceKind.Retainer => config.IncludeRetainers,
        SourceKind.Saddlebag => config.IncludeSaddlebag,
        SourceKind.Armory => config.IncludeArmory,
        SourceKind.FcChest => config.IncludeFcChest,
        _ => true,
    };

    private IEnumerable<(CharacterInventory Character, SourceInventory Source)> ActiveSources()
    {
        var current = CurrentContentId;
        foreach (var (cid, character) in Characters)
        {
            if (!config.AllCharacters && cid != current)
                continue;

            foreach (var source in character.Sources.Values)
            {
                if (IsIncluded(source.Kind))
                    yield return (character, source);
            }
        }
    }

    /// <summary>Monta a contagem total de cada item nas fontes ativas.</summary>
    public Dictionary<uint, long> BuildTotals()
    {
        var totals = new Dictionary<uint, long>();
        foreach (var (_, source) in ActiveSources())
        {
            foreach (var (id, qty) in source.Items)
                totals[id] = totals.GetValueOrDefault(id) + qty;
        }
        return totals;
    }

    public List<ItemLocation> Locate(uint itemId)
    {
        var list = new List<ItemLocation>();
        foreach (var (character, source) in ActiveSources())
        {
            if (source.Items.TryGetValue(itemId, out var qty) && qty > 0)
                list.Add(new ItemLocation(character.Name, source.Label, qty));
        }
        return list;
    }

    /// <summary>Tipo de cada fonte pelo rótulo (para escolher o ícone na UI).</summary>
    public Dictionary<string, SourceKind> SourceKinds()
    {
        var map = new Dictionary<string, SourceKind>();
        foreach (var c in Characters.Values)
            foreach (var s in c.Sources.Values)
                map[s.Label] = s.Kind;
        return map;
    }

    /// <summary>Quantidade de fontes ativas e de retainers em cache, para o rodapé.</summary>
    public (int Sources, int Retainers) ActiveCounts()
    {
        var sources = 0;
        var retainers = 0;
        foreach (var (_, s) in ActiveSources())
        {
            sources++;
            if (s.Kind == SourceKind.Retainer)
                retainers++;
        }
        return (sources, retainers);
    }

    public bool IsLive => Plugin.ClientState.IsLoggedIn && CurrentContentId != 0;

    public void RemoveSource(ulong contentId, string key)
    {
        if (Characters.TryGetValue(contentId, out var c) && c.Sources.Remove(key))
        {
            Version++;
            dirty = true;
        }
    }

    public void RemoveCharacter(ulong contentId)
    {
        if (Characters.Remove(contentId))
        {
            Version++;
            dirty = true;
        }
    }

    public void NotifyConfigChanged() => Version++;

    private void Load()
    {
        try
        {
            if (File.Exists(cachePath))
                Characters = JsonSerializer.Deserialize<Dictionary<ulong, CharacterInventory>>(File.ReadAllText(cachePath), JsonOptions) ?? new();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "CraftPlanner: cache de inventário inválido, começando do zero");
            Characters = new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var tmp = cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Characters, JsonOptions));
            File.Move(tmp, cachePath, true);
            dirty = false;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "CraftPlanner: falha ao salvar cache de inventário");
        }
    }
}
