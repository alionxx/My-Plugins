using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
namespace CraftingAssistant.Buying;

// Índice "item -> vendedores NPC que vendem por gil", montado a partir das tabelas do jogo:
// GilShopItem (o que cada loja vende) -> ENpcBase (que NPC abre a loja) -> Level e arquivos de mapa (onde o NPC fica)
// -> Aetheryte (como chegar: aetheryte principal da zona, ou aethernet da cidade).
public static class Vendors
{
    const uint GilShopMin = 0x40000, GilShopMax = 0x4FFFF;
    const uint TopicMin = 0x320000, TopicMax = 0x32FFFF;
    const uint PreHandlerMin = 0x360000, PreHandlerMax = 0x36FFFF;

    sealed record Npc(uint Id, string Name, uint Territory, Vector3 Pos);
    sealed record Route(uint Aetheryte, uint Aethernet, string Place);

    static Dictionary<uint, List<uint>>? itemShops;          // item -> lojas
    static Dictionary<uint, List<Npc>>? shopNpcs;            // loja -> NPCs
    static Dictionary<uint, string>? shopNames;
    static Dictionary<uint, Route>? territoryRoute;          // zona -> como chegar
    static readonly object Gate = new();

    public static bool Ready => itemShops != null;

    public static void EnsureBuilt()
    {
        if (itemShops != null) return;
        lock (Gate)
        {
            if (itemShops != null) return;
            try { Build(); }
            catch (Exception e) { Plugin.Log.Error(e, "Crafting Assistant: failed to build the vendor index"); itemShops = new(); }
        }
    }

    static void Build()
    {
        var data = Plugin.Data;
        var items = new Dictionary<uint, List<uint>>();
        var names = new Dictionary<uint, string>();
        var gilShops = data.GetExcelSheet<GilShop>();
        var gilItems = data.GetSubrowExcelSheet<GilShopItem>();
        foreach (var shop in gilShops)
        {
            names[shop.RowId] = shop.Name.ExtractText();
            if (!gilItems.TryGetRow(shop.RowId, out var rows)) continue;
            foreach (var r in rows)
            {
                if (r.Item.RowId == 0) continue;
                if (r.QuestRequired.Any(q => q.RowId != 0)) continue;   // exige missão: o jogo pode esconder o item
                if (!items.TryGetValue(r.Item.RowId, out var l)) items[r.Item.RowId] = l = new();
                if (!l.Contains(shop.RowId)) l.Add(shop.RowId);
            }
        }

        // NPC -> lojas (direto, por menu de tópicos ou por pré-handler)
        var topics = data.GetExcelSheet<TopicSelect>();
        var pre = data.GetExcelSheet<PreHandler>();
        var npcShops = new Dictionary<uint, List<uint>>();
        void AddShop(uint npc, uint id, int depth)
        {
            if (id >= GilShopMin && id <= GilShopMax)
            {
                if (!npcShops.TryGetValue(npc, out var l)) npcShops[npc] = l = new();
                if (!l.Contains(id)) l.Add(id);
            }
            else if (depth < 3 && id >= TopicMin && id <= TopicMax && topics.TryGetRow(id, out var t))
                foreach (var s in t.Shop) AddShop(npc, s.RowId, depth + 1);
            else if (depth < 3 && id >= PreHandlerMin && id <= PreHandlerMax && pre.TryGetRow(id, out var p))
                AddShop(npc, p.Target.RowId, depth + 1);
        }
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
            foreach (var d in npc.ENpcData)
                if (d.RowId != 0) AddShop(npc.RowId, d.RowId, 0);

        // onde cada NPC fica (Level tipo 8 = ENpc)
        var pos = new Dictionary<uint, (uint Terr, Vector3 P)>();
        foreach (var lv in data.GetExcelSheet<Level>())
        {
            if (lv.Type != 8 || !npcShops.ContainsKey(lv.Object.RowId) || pos.ContainsKey(lv.Object.RowId)) continue;
            if (lv.Territory.RowId == 0) continue;
            pos[lv.Object.RowId] = (lv.Territory.RowId, new Vector3(lv.X, lv.Y, lv.Z));
        }

        // a tabela Level não tem todos (ex.: Soemrwyb, que vende Iron Ore): completa com os arquivos de mapa
        // das zonas com aetheryte ou aethernet, que são as únicas aonde o plugin sabe chegar
        var reachable = data.GetExcelSheet<Aetheryte>().Select(a => a.Territory.RowId).Where(t => t != 0).ToHashSet();
        foreach (var t in data.GetExcelSheet<TerritoryType>())
        {
            if (!reachable.Contains(t.RowId)) continue;
            var bg = t.Bg.ExtractText();
            int cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut < 0) continue;
            foreach (var file in new[] { "planevent", "planner" })
            {
                var path = $"bg/{bg[..cut]}/level/{file}.lgb";
                try
                {
                    if (data.GetFile(path) is not { } f) continue;
                    foreach (var (id, p) in MapNpcs.Read(f.Data))
                        if (npcShops.ContainsKey(id)) pos.TryAdd(id, (t.RowId, p));
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Crafting Assistant: could not read {path}"); }
            }
        }

        var residents = data.GetExcelSheet<ENpcResident>();
        var byShop = new Dictionary<uint, List<Npc>>();
        foreach (var (npc, shops) in npcShops)
        {
            if (!pos.TryGetValue(npc, out var p)) continue;
            var name = residents.TryGetRow(npc, out var res) ? res.Singular.ExtractText() : "";
            if (name == "") continue;
            var n = new Npc(npc, name, p.Terr, p.P);
            foreach (var s in shops)
            {
                if (!byShop.TryGetValue(s, out var l)) byShop[s] = l = new();
                l.Add(n);
            }
        }

        // como chegar a cada zona: aetheryte principal da zona; senão, aethernet a partir do aetheryte da cidade
        var routes = new Dictionary<uint, Route>();
        var aes = data.GetExcelSheet<Aetheryte>().ToList();
        var terrs = data.GetExcelSheet<TerritoryType>();
        foreach (var t in byShop.Values.SelectMany(v => v).Select(n => n.Territory).Distinct())
        {
            var place = terrs.TryGetRow(t, out var tt) ? tt.PlaceName.Value.Name.ExtractText() : "";
            var main = aes.FirstOrDefault(a => a.IsAetheryte && a.Territory.RowId == t);
            if (main.RowId != 0) { routes[t] = new Route(main.RowId, 0, place); continue; }
            var shard = aes.FirstOrDefault(a => !a.IsAetheryte && a.Territory.RowId == t && a.AethernetGroup != 0);
            if (shard.RowId == 0) continue;
            var hub = aes.FirstOrDefault(a => a.IsAetheryte && a.AethernetGroup == shard.AethernetGroup);
            if (hub.RowId != 0) routes[t] = new Route(hub.RowId, shard.RowId, place);
        }

        shopNames = names; shopNpcs = byShop; territoryRoute = routes; itemShops = items;
    }

    // Melhor vendedor para o item: aetheryte desbloqueado, de preferência sem aethernet e na zona atual.
    public static unsafe VendorOffer? Find(uint itemId, uint currentTerritory)
    {
        EnsureBuilt();
        if (itemShops == null || !itemShops.TryGetValue(itemId, out var shops)) return null;
        if (!Plugin.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) || item.PriceMid == 0) return null;
        var ui = UIState.Instance();

        VendorOffer? best = null; int bestScore = int.MaxValue;
        foreach (var s in shops)
        {
            if (!shopNpcs!.TryGetValue(s, out var npcs)) continue;
            foreach (var n in npcs)
            {
                if (!territoryRoute!.TryGetValue(n.Territory, out var r)) continue;
                if (ui != null && !ui->IsAetheryteUnlocked(r.Aetheryte)) continue;
                int score = (n.Territory == currentTerritory ? 0 : 10) + (r.Aethernet != 0 ? 5 : 0);
                if (score >= bestScore) continue;
                bestScore = score;
                best = new VendorOffer(itemId, item.PriceMid, n.Id, n.Name, s, shopNames!.GetValueOrDefault(s, ""),
                    n.Territory, r.Place, n.Pos, r.Aetheryte, r.Aethernet);
            }
        }
        return best;
    }
}
