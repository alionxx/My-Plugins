using CraftingAssistant.Timing;
using System.Globalization;
using Lumina.Excel.Sheets;
namespace CraftingAssistant.Buying;

// Etapa de vendedores NPC: teleporta (aetheryte e, se preciso, aethernet pelo Lifestream), anda até o NPC
// com o vnavmesh, abre a loja e compra em lotes de até 99.
public unsafe partial class AutoBuyer
{
    enum VSub { Start, Teleport, WaitTp, Aethernet, WaitAe, Move, WaitMove, Interact, WaitOpen, Shop, WaitBuy, CloseForDeposit }

    List<VendorBuy> vendors = new();
    int vi; VSub vs; DateTime vT0, vLastMove; int vTries, vBefore, vClickQty; System.Numerics.Vector3 vLastPos;

    const int ShopBatch = 99;

    static uint TerritoryOfAetheryte(uint id) =>
        Plugin.Data.GetExcelSheet<Aetheryte>().TryGetRow(id, out var a) ? a.Territory.RowId : 0;

    static string AethernetName(uint id) =>
        Plugin.Data.GetExcelSheet<Aetheryte>().TryGetRow(id, out var a) ? a.AethernetName.Value.Name.ExtractText() : "";

    void VendorFail(string why)
    {
        var vb = vendors[vi];
        Plugin.Chat.PrintError(Loc.F("[TCBuy] Vendedor {0} ({1}): {2}. Pulando (não troco pelo Market Board, que sai mais caro).", vb.Vendor.NpcName, vb.Item.Name, why));
        VendorStatus[vb.Item.Id] = ItemStatus.Skipped;
        // continua marcado como item de NPC: o que faltar aparece no resumo final, sem ir para o Market Board
        NextVendor(closeShop: true);
    }

    // Problema que só o jogador resolve: pausa e, ao continuar, volta ao mesmo vendedor.
    void VendorPause(string why)
    {
        Plugin.Chat.PrintError(Loc.F("[TCBuy] {0}: {1}. Pausado; use Continuar depois de resolver.", vendors[vi].Item.Name, why));
        Paused = true; PauseRequested = false; pausedAt = DateTime.UtcNow; CurrentLabel = Loc.T("Pausado: ") + why;
    }

    void NextVendor(bool closeShop)
    {
        var prev = vendors[vi];
        vi++; vTries = 0;
        bool sameShop = vi < vendors.Count && vendors[vi].Vendor.NpcId == prev.Vendor.NpcId && vendors[vi].Vendor.ShopId == prev.Vendor.ShopId;
        if (closeShop || !sameShop)
        {
            var shop = Game.ReadyAddon("Shop");
            if (shop != null) Game.Fire(shop, true, -1);
        }
        vs = !closeShop && sameShop ? VSub.Shop : VSub.Start;
        wait = Ms(1, SearchDelay);
    }

    void VendorsDone()
    {
        var shop = Game.ReadyAddon("Shop");
        if (shop != null) Game.Fire(shop, true, -1);
        CurrentLabel = "";
        if (route.Count > 0) { State = Step.Travel; knownWorld = ""; closeTries = 0; MoveStarted(false); wait = Ms(1.5); }
        else AfterRoute();
    }

    void VendorTick(DateTime now)
    {
        if (vi >= vendors.Count) { VendorsDone(); return; }
        var vb = vendors[vi]; var v = vb.Vendor; var pr = Progress[vb.Item.Id];
        if (pr.Bought >= pr.Need && vs != VSub.WaitBuy)
        {
            VendorStatus[vb.Item.Id] = ItemStatus.Done;
            NextVendor(closeShop: false); return;
        }
        if (Game.Me == null || Game.Busy) { wait = now.AddSeconds(1); return; }

        switch (vs)
        {
            case VSub.Start:
                vStartT = now; vLastBuy = default;
                VendorStatus[vb.Item.Id] = ItemStatus.Buying;
                CurrentLabel = Loc.F("{0}: indo ao vendedor {1} ({2})", vb.Item.Name, v.NpcName, v.Place);
                if (DryRun)
                {
                    Plugin.Chat.Print(Loc.F("[TCBuy][SIMULAÇÃO] compraria {0}x {1} de {2} em {3} por {4} gil cada.", pr.Need - pr.Bought, vb.Item.Name, v.NpcName, v.Place, v.Price.ToString("N0")));
                    VendorStatus[vb.Item.Id] = ItemStatus.Done; NextVendor(closeShop: false); return;
                }
                if (Game.ReadyAddon("Shop") != null) { vs = VSub.Shop; break; }
                if (Game.Territory == v.Territory) { vs = VSub.Move; break; }
                vs = v.AethernetId != 0 && Game.Territory == TerritoryOfAetheryte(v.AetheryteId) ? VSub.Aethernet : VSub.Teleport;
                break;

            case VSub.Teleport:
                if (!Game.Teleport(v.AetheryteId))
                {
                    if (++vTries < 5) { wait = now.AddSeconds(3); break; }
                    VendorFail(Loc.T("o teleporte não começou (aetheryte não desbloqueado ou gil insuficiente?)")); return;
                }
                vT0 = now; vs = VSub.WaitTp; wait = now.AddSeconds(4); break;

            case VSub.WaitTp:
            {
                var expected = v.AethernetId != 0 ? TerritoryOfAetheryte(v.AetheryteId) : v.Territory;
                if (Game.Territory == expected) { vTries = 0; vs = v.AethernetId != 0 ? VSub.Aethernet : VSub.Move; wait = now.AddSeconds(2); break; }
                if (now - vT0 > TimeSpan.FromSeconds(40))
                {
                    if (++vTries >= 5) { VendorFail(Loc.T("o teleporte não chegou")); return; }
                    vs = VSub.Teleport;
                }
                wait = now.AddSeconds(1); break;
            }

            case VSub.Aethernet:
                CurrentLabel = Loc.F("{0}: aethernet para {1}", vb.Item.Name, v.Place);
                if (!Game.Aethernet(v.AethernetId))
                {
                    var name = AethernetName(v.AethernetId);
                    if (name == "") { VendorFail(Loc.T("não sei o nome do aethernet")); return; }
                    cmd($"/li {name}");
                }
                vT0 = now; vs = VSub.WaitAe; wait = now.AddSeconds(3); break;

            case VSub.WaitAe:
                if (Game.Territory == v.Territory && !Game.LifestreamBusy) { vs = VSub.Move; wait = now.AddSeconds(2); break; }
                if (now - vT0 > TimeSpan.FromSeconds(90)) { VendorFail(Loc.T("o aethernet não chegou ao destino")); return; }
                wait = now.AddSeconds(1); break;

            case VSub.Move:
            {
                if (!Game.NavReady && now - vT0 < TimeSpan.FromSeconds(30)) { wait = now.AddSeconds(1); break; }
                var npc = Game.Nearest(o => o.BaseId == v.NpcId);
                var dest = npc?.Position ?? v.Pos;
                CurrentLabel = Loc.F("{0}: andando até {1}", vb.Item.Name, v.NpcName);
                if (Game.Dist(dest) < 4f) { vs = VSub.Interact; break; }
                cmd(string.Format(CultureInfo.InvariantCulture, "/vnav moveto {0:0.00} {1:0.00} {2:0.00}", dest.X, dest.Y, dest.Z));
                vT0 = vLastMove = now; vLastPos = Game.Me!.Position; vs = VSub.WaitMove; wait = now.AddSeconds(2); break;
            }

            case VSub.WaitMove:
            {
                var npc = Game.Nearest(o => o.BaseId == v.NpcId);
                var dest = npc?.Position ?? v.Pos;
                if (Game.Dist(dest) < 3.5f) { cmd("/vnav stop"); vs = VSub.Interact; wait = now.AddSeconds(0.6); break; }
                var me = Game.Me!.Position;
                if (System.Numerics.Vector3.Distance(me, vLastPos) > 0.4f) { vLastPos = me; vLastMove = now; }
                if (now - vLastMove > TimeSpan.FromSeconds(8) && !Game.NavRunning)
                {
                    if (++vTries >= 4) { VendorFail(Loc.T("não consegui chegar até o NPC (caminho travado)")); return; }
                    vs = VSub.Move; break;
                }
                if (now - vT0 > TimeSpan.FromSeconds(180)) { cmd("/vnav stop"); VendorFail(Loc.T("tempo esgotado andando até o NPC")); return; }
                wait = now.AddSeconds(0.5); break;
            }

            case VSub.Interact:
            {
                var npc = Game.Nearest(o => o.BaseId == v.NpcId);
                if (npc == null) { VendorFail(Loc.T("NPC não encontrado perto do ponto esperado")); return; }
                Game.Interact(npc);
                vT0 = now; vs = VSub.WaitOpen; wait = now.AddSeconds(1); break;
            }

            case VSub.WaitOpen:
            {
                if (Game.ReadyAddon("Shop") != null) { vs = VSub.Shop; wait = Ms(0.5, SearchDelay); break; }
                var talk = Game.ReadyAddon("Talk");
                if (talk != null) { Game.ClickTalk(talk); wait = now.AddSeconds(0.6); break; }
                foreach (var (name, icon) in new[] { ("SelectIconString", true), ("SelectString", false) })
                {
                    var menu = Game.ReadyAddon(name);
                    if (menu == null) continue;
                    var entries = Game.MenuEntries(menu, icon);
                    int idx = entries.FindIndex(e => v.ShopName != "" && e.Contains(v.ShopName, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) idx = entries.FindIndex(e => e.Contains("Purchase", StringComparison.OrdinalIgnoreCase) || e.Contains("Buy", StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) idx = 0;
                    Plugin.Chat.Print(Loc.F("[TCBuy] Menu do vendedor: escolhendo '{0}'.", idx < entries.Count ? entries[idx] : "?"));
                    Game.Fire(menu, true, idx);
                    vT0 = now; wait = now.AddSeconds(1); return;
                }
                if (now - vT0 > TimeSpan.FromSeconds(12))
                {
                    if (++vTries >= 3) { VendorFail(Loc.T("a loja não abriu")); return; }
                    vs = VSub.Interact;
                }
                wait = now.AddSeconds(0.5); break;
            }

            case VSub.Shop:
            {
                var shop = Game.ReadyAddon("Shop");
                if (shop == null) { vs = VSub.Start; break; }
                if (vStartT != default)
                {   // mede teleporte + caminhada + abertura da loja
                    var took = (now - vStartT).TotalSeconds; vStartT = default;
                    if (took > 3) Times.Add(Act.ShopGo, took, 1, 0, 0, 0, v.Place);
                }
                CurrentLabel = Loc.F("{0}: comprando de {1} ({2}/{3})", vb.Item.Name, v.NpcName, pr.Bought, pr.Need);
                int row = ShopRow(shop, v.ShopId, vb.Item.Id);
                if (row < 0) { VendorFail(Loc.T("o item não aparece nesta loja")); return; }
                int want = Math.Min(BatchOf(vb.Item.Id), pr.Need - pr.Bought);
                int room = BagRoom(vb.Item.Id);
                if (room <= 0)
                {
                    Plugin.Chat.Print(Loc.F("[TCBuy] Inventário cheio ({0}: {1}/{2}). Depositando nos retainers e voltando ao vendedor.", vb.Item.Name, pr.Bought, pr.Need));
                    vT0 = now; vs = VSub.CloseForDeposit; break;
                }
                long gil = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance()->GetGil();
                if (gil < v.Price) { VendorPause(Loc.T("gil insuficiente")); return; }
                vClickQty = (int)Math.Min(Math.Min(want, room), gil / v.Price);
                if (vClickQty < want) ClicksTotal++;      // compra parcial: vai precisar de mais uma
                vBefore = Game.ItemCount(vb.Item.Id);
                Game.Fire(shop, false, 0, row, vClickQty, 0);
                vT0 = now; vs = VSub.WaitBuy; wait = now.AddSeconds(0.4); break;
            }

            case VSub.WaitBuy:
            {
                var yes = Game.ReadyAddon("SelectYesno");
                if (yes != null) { Game.Fire(yes, true, 0); wait = now.AddSeconds(0.5); break; }
                int got = Game.ItemCount(vb.Item.Id) - vBefore;
                if (got >= vClickQty || (got > 0 && now - vT0 > TimeSpan.FromSeconds(3)))
                {
                    pr.Bought += got; pr.Spent += got * v.Price; ClicksDone++; vTries = 0;
                    if (vLastBuy != default) Times.Add(Act.ShopBuy, (now - vLastBuy).TotalSeconds, 1, AvgDelay(BuyDelay));
                    vLastBuy = now;
                    if (pr.Bought >= pr.Need)
                    {
                        Plugin.Chat.Print(Loc.F("[TCBuy] {0}: {1}/{2} do vendedor, {3} gil.", vb.Item.Name, pr.Bought, pr.Need, pr.Spent.ToString("N0")));
                        VendorStatus[vb.Item.Id] = ItemStatus.Done;
                        NextVendor(closeShop: false);
                    }
                    else { vs = VSub.Shop; wait = Ms(0.3, BuyDelay); }
                    break;
                }
                if (now - vT0 > TimeSpan.FromSeconds(10))
                {
                    if (++vTries >= 3) { VendorPause(Loc.T("a loja não confirmou a compra")); return; }
                    vs = VSub.Shop;
                }
                wait = now.AddSeconds(0.3); break;
            }

            case VSub.CloseForDeposit:
            {
                // fecha a loja (e o menu do NPC, se ele voltar) para o Lifestream conseguir viajar
                foreach (var name in new[] { "Shop", "SelectIconString", "SelectString" })
                {
                    var open = Game.ReadyAddon(name);
                    if (open == null) continue;
                    Game.Fire(open, true, -1); wait = now.AddSeconds(0.8); return;
                }
                var bye = Game.ReadyAddon("Talk");
                if (bye != null) { Game.ClickTalk(bye); wait = now.AddSeconds(0.6); break; }
                if (Game.InEvent && now - vT0 < TimeSpan.FromSeconds(15)) { wait = now.AddSeconds(0.5); break; }
                StartVendorDeposit(); break;
            }
        }
    }

    // Linha do item na janela da loja: os nomes dos itens à venda aparecem nos textos da janela, na ordem da lista.
    static int ShopRow(FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase* shop, uint shopId, uint itemId)
    {
        var items = Plugin.Data.GetExcelSheet<Item>();
        if (!Plugin.Data.GetSubrowExcelSheet<GilShopItem>().TryGetRow(shopId, out var rows)) return -1;
        var names = new HashSet<string>();
        foreach (var r in rows)
            if (items.TryGetRow(r.Item.RowId, out var it)) names.Add(it.Name.ExtractText());
        if (!items.TryGetRow(itemId, out var target)) return -1;
        var visible = new List<string>();
        foreach (var s in Game.Strings(shop))
            if (s != "" && names.Contains(s) && !visible.Contains(s)) visible.Add(s);
        return visible.IndexOf(target.Name.ExtractText());
    }
}
