using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace CraftingAssistant.Buying;

// Conta cristais no inventário (ao vivo) e nos retainers (cache: o jogo só carrega o inventário do retainer
// quando ele é aberto no sino; a última leitura fica salva na configuração).
public sealed unsafe class CrystalTracker : IDisposable
{
    public const uint FirstId = 2, LastId = 19;        // 2-7 shards, 8-13 crystals, 14-19 clusters
    public static readonly string[] Elements = { "Fire", "Ice", "Wind", "Earth", "Lightning", "Water" };
    public static readonly string[] Tiers = { "Shard", "Crystal", "Cluster" };
    public static bool IsCrystal(uint id) => id >= FirstId && id <= LastId;
    public static uint IdOf(int tier, int element) => FirstId + (uint)(tier * 6 + element);
    public static string NameOf(uint id) => IsCrystal(id) ? $"{Elements[(id - FirstId) % 6]} {Tiers[(id - FirstId) / 6]}" : id.ToString();

    readonly BuyerConfig cfg; readonly Action save;
    readonly int[] inv = new int[18];
    DateTime nextScan; ulong pendingRetainer; bool dirty; DateTime nextSave;

    public int Version { get; private set; }

    public CrystalTracker(BuyerConfig c, Action saveCfg)
    {
        cfg = c; save = saveCfg;
        Plugin.Fw.Update += OnUpdate;
    }

    public void Dispose()
    {
        Plugin.Fw.Update -= OnUpdate;
        if (dirty) save();
    }

    public ulong ContentId => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.ContentId : 0;

    Dictionary<ulong, RetainerCrystals> Mine()
    {
        var cid = ContentId;
        if (cid == 0) return new();
        if (!cfg.Retainers.TryGetValue(cid, out var d)) cfg.Retainers[cid] = d = new();
        return d;
    }

    public IReadOnlyDictionary<ulong, RetainerCrystals> Retainers => Mine();

    public int InInventory(uint id) => IsCrystal(id) ? inv[id - FirstId] : 0;
    public int InRetainers(uint id) => Mine().Values.Sum(r => r.Counts.GetValueOrDefault(id));
    public int Total(uint id) => InInventory(id) + InRetainers(id);
    public int Room(uint id) => Math.Max(0, cfg.CrystalCap - cfg.CrystalMargin - InInventory(id));

    // leitura ao vivo do inventário de cristais (para checar o limite antes de cada compra)
    public int LiveInventory(uint id)
    {
        Scan(DateTime.UtcNow, onlyInventory: true);
        return InInventory(id);
    }

    void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now < nextScan) return;
        nextScan = now.AddSeconds(0.5);
        try { Scan(now, false); } catch (Exception e) { Plugin.Log.Error(e, "Crafting Assistant: error reading crystals"); }
        if (dirty && now >= nextSave) { save(); dirty = false; nextSave = now.AddSeconds(20); }
    }

    void Scan(DateTime now, bool onlyInventory)
    {
        if (!Plugin.Client.IsLoggedIn || ContentId == 0) return;
        var im = InventoryManager.Instance();
        if (im == null) return;

        var c = im->GetInventoryContainer(InventoryType.Crystals);
        if (c != null && c->IsLoaded)
        {
            bool changed = false;
            var fresh = new int[18];
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->ItemId == 0) continue;
                var id = s->GetBaseItemId();
                if (IsCrystal(id)) fresh[id - FirstId] += s->Quantity;
            }
            for (int i = 0; i < 18; i++) if (fresh[i] != inv[i]) { inv[i] = fresh[i]; changed = true; }
            if (changed) Version++;
        }
        if (onlyInventory) return;

        // retainer aberto no sino: guarda os cristais dele (só depois de vê-lo ativo em duas leituras seguidas)
        var rm = RetainerManager.Instance();
        if (rm == null) return;
        var r = rm->GetActiveRetainer();
        if (r == null || r->RetainerId == 0) { pendingRetainer = 0; return; }
        if (pendingRetainer != r->RetainerId) { pendingRetainer = r->RetainerId; return; }
        var rc = im->GetInventoryContainer(InventoryType.RetainerCrystals);
        if (rc == null || !rc->IsLoaded) return;

        var counts = new Dictionary<uint, int>();
        for (int i = 0; i < rc->Size; i++)
        {
            var s = rc->GetInventorySlot(i);
            if (s == null || s->ItemId == 0) continue;
            var id = s->GetBaseItemId();
            if (IsCrystal(id)) counts[id] = counts.GetValueOrDefault(id) + s->Quantity;
        }
        var mine = Mine();
        if (!mine.TryGetValue(r->RetainerId, out var entry)) mine[r->RetainerId] = entry = new RetainerCrystals();
        entry.Name = r->NameString; entry.Updated = now;
        if (entry.Counts.Count != counts.Count || entry.Counts.Any(kv => counts.GetValueOrDefault(kv.Key) != kv.Value))
        {
            entry.Counts = counts; Version++; dirty = true;
        }
    }

    public void Forget(ulong retainerId)
    {
        if (Mine().Remove(retainerId)) { Version++; dirty = true; }
    }
}
