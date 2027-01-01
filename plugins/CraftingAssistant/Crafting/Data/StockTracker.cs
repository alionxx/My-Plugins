using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace CraftingAssistant.Crafting.Data;

/// <summary>
/// Conta itens no inventário (ao vivo) e nos retainers (cache: o jogo só carrega o inventário de um retainer
/// quando ele é aberto no sino; a última leitura fica salva na configuração).
/// </summary>
public sealed unsafe class StockTracker : IDisposable
{
    public static readonly InventoryType[] Bags =
        { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };

    public static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
    };

    readonly CrafterConfig cfg;
    DateTime nextScan, nextSave; ulong pendingRetainer; bool dirty;

    public int Version { get; private set; }

    public StockTracker(CrafterConfig c)
    {
        cfg = c;
        Plugin.Fw.Update += OnUpdate;
    }

    public void Dispose()
    {
        Plugin.Fw.Update -= OnUpdate;
        if (dirty) cfg.Save();
    }

    public static ulong ContentId => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.ContentId : 0;

    Dictionary<ulong, RetainerStock> Mine()
    {
        var cid = ContentId;
        if (cid == 0) return new();
        if (!cfg.Retainers.TryGetValue(cid, out var d)) cfg.Retainers[cid] = d = new();
        return d;
    }

    public IReadOnlyDictionary<ulong, RetainerStock> Retainers => Mine();

    // ---------- inventário ao vivo ----------
    public static int InInventory(uint id)
    {
        var im = InventoryManager.Instance();
        if (im == null) return 0;
        int n = 0;
        foreach (var t in GameData.IsCrystal(id) ? new[] { InventoryType.Crystals } : Bags)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s != null && s->ItemId != 0 && s->GetBaseItemId() == id) n += s->Quantity;
            }
        }
        return n;
    }

    public static Dictionary<uint, int> InventorySnapshot()
    {
        var d = new Dictionary<uint, int>();
        var im = InventoryManager.Instance();
        if (im == null) return d;
        foreach (var t in Bags.Append(InventoryType.Crystals))
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->ItemId == 0 || s->Quantity <= 0) continue;
                var id = s->GetBaseItemId();
                d[id] = d.GetValueOrDefault(id) + s->Quantity;
            }
        }
        return d;
    }

    static Dictionary<uint, int> bag = new(); static DateTime bagAt;

    /// <summary>Quantidade no inventário para mostrar na tela: uma leitura só, refeita a cada meio segundo. A automação usa InInventory, sempre ao vivo.</summary>
    public static int Shown(uint id)
    {
        var now = DateTime.UtcNow;
        if (now >= bagAt) { bag = InventorySnapshot(); bagAt = now.AddSeconds(0.5); }
        return bag.GetValueOrDefault(id);
    }

    /// <summary>Gil do personagem.</summary>
    public static long Gil()
    {
        var im = InventoryManager.Instance();
        return im == null ? 0 : im->GetGil();
    }

    public static int FreeBagSlots()
    {
        var im = InventoryManager.Instance();
        return im == null ? 0 : (int)im->GetEmptySlotsInBag();
    }

    public int InRetainers(uint id) => Mine().Values.Sum(r => r.Items.GetValueOrDefault(id));

    /// <summary>Inventário + retainers lidos.</summary>
    public Dictionary<uint, long> Totals()
    {
        var d = new Dictionary<uint, long>();
        foreach (var (id, q) in InventorySnapshot()) d[id] = d.GetValueOrDefault(id) + q;
        foreach (var r in Mine().Values)
            foreach (var (id, q) in r.Items) d[id] = d.GetValueOrDefault(id) + q;
        return d;
    }

    // ---------- leitura dos retainers ----------
    void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now < nextScan) return;
        nextScan = now.AddSeconds(0.5);
        try { ScanRetainer(now); } catch (Exception e) { Plugin.Log.Error(e, "Crafting Assistant: erro ao ler retainer"); }
        if (dirty && now >= nextSave) { cfg.Save(); dirty = false; nextSave = now.AddSeconds(20); }
    }

    /// <summary>Grava o conteúdo do retainer aberto agora. Retorna o id dele (0 se nenhum).</summary>
    public ulong ScanRetainer(DateTime now, bool force = false)
    {
        if (!Plugin.Client.IsLoggedIn || ContentId == 0) return 0;
        var rm = RetainerManager.Instance();
        var im = InventoryManager.Instance();
        if (rm == null || im == null) return 0;
        var r = rm->GetActiveRetainer();
        if (r == null || r->RetainerId == 0) { pendingRetainer = 0; return 0; }
        // só grava depois de ver o mesmo retainer ativo em duas leituras (evita gravar o anterior ao trocar)
        if (!force && pendingRetainer != r->RetainerId) { pendingRetainer = r->RetainerId; return 0; }
        pendingRetainer = r->RetainerId;

        var items = new Dictionary<uint, int>();
        int free = 0; bool any = false;
        foreach (var t in RetainerPages.Append(InventoryType.RetainerCrystals))
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            any = true;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->ItemId == 0 || s->Quantity <= 0) { if (t != InventoryType.RetainerCrystals) free++; continue; }
                var id = s->GetBaseItemId();
                items[id] = items.GetValueOrDefault(id) + s->Quantity;
            }
        }
        if (!any) return r->RetainerId;

        var mine = Mine();
        if (!mine.TryGetValue(r->RetainerId, out var e)) mine[r->RetainerId] = e = new RetainerStock();
        e.Name = r->NameString; e.Updated = now;
        if (e.FreeSlots != free || e.Items.Count != items.Count || e.Items.Any(kv => items.GetValueOrDefault(kv.Key) != kv.Value))
        {
            e.Items = items; e.FreeSlots = free; Version++; dirty = true;
        }
        return r->RetainerId;
    }

    public void Forget(ulong retainerId)
    {
        if (Mine().Remove(retainerId)) { Version++; dirty = true; }
    }
}
