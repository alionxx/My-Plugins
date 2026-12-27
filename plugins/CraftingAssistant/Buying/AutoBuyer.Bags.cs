using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
namespace CraftingAssistant.Buying;

// Espaço nas bolsas durante a compra em NPC, depósito do que já foi comprado nos retainers e tempo dessa etapa.
public unsafe partial class AutoBuyer
{
    static readonly InventoryType[] Bags =
        { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };
    static readonly InventoryType[] RetainerBags =
        { InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
          InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7 };

    static int StackOf(uint id) =>
        Plugin.Data.GetExcelSheet<Item>().TryGetRow(id, out var it) ? Math.Max(1, (int)it.StackSize) : 1;

    // unidades por compra: a loja aceita até 99, e itens que não empilham vão de um em um
    static int BatchOf(uint id) => Math.Min(ShopBatch, StackOf(id));

    readonly record struct Slot(InventoryType Bag, int Index, uint Id, int Qty);

    // Slots carregados de um conjunto de bolsas. Id 0 = vazio; uint.MaxValue = ocupado por algo que não mexemos (HQ, colecionável).
    static List<Slot> Slots(InventoryType[] bags)
    {
        var list = new List<Slot>();
        var im = InventoryManager.Instance();
        if (im == null) return list;
        foreach (var bag in bags)
        {
            var c = im->GetInventoryContainer(bag);
            if (c == null || !c->IsLoaded) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null) continue;
                bool special = s->ItemId != 0 && (s->IsHighQuality() || s->IsCollectable());
                list.Add(new Slot(bag, i, special ? uint.MaxValue : s->ItemId, s->Quantity));
            }
        }
        return list;
    }

    static int BagCount(uint id) => Slots(Bags).Where(s => s.Id == id).Sum(s => s.Qty);

    // Quantas unidades do item ainda cabem nas bolsas.
    static int BagRoom(uint id)
    {
        int stack = StackOf(id);
        return Slots(Bags).Sum(s => s.Id == 0 ? stack : s.Id == id ? Math.Max(0, stack - s.Qty) : 0);
    }

    // ---------- depósito dos itens comprados no NPC ----------
    bool dVendor;                 // o depósito atual é de itens de NPC (e não de cristais)
    int dMoved;                   // pilhas movidas neste depósito
    DateTime dStart;

    void StartVendorDeposit()
    {
        dVendor = true; dRoute = false; dMoved = 0; dStart = DateTime.UtcNow;
        dTrigger = vendors[vi].Item.Id;
        dIds = vendors.Take(vi + 1).Select(v => v.Item.Id).ToHashSet();
        ri = 0; dQueue = null; dTries = 0; ds = DSub.Start; State = Step.Deposit;
        wait = Ms(1);
    }

    // ---------- bolsas cheias no meio da rota do Market Board ----------
    bool dRoute;                  // depósito de bolsas (dVendor) pedido pela rota: no fim volta ao mundo da parada

    static int EmptySlots() => Slots(Bags).Count(s => s.Id == 0);

    // Guarda nos retainers o que já foi comprado nesta execução e volta para a mesma etapa.
    void StartRouteDeposit()
    {
        dVendor = dRoute = true; dMoved = 0; dStart = DateTime.UtcNow;
        dTrigger = Cur.Item.Id;
        dIds = Progress.Values.Where(p => p.Bought > 0 && !CrystalTracker.IsCrystal(p.Id)).Select(p => p.Id).ToHashSet();
        CloseMb();
        ri = 0; dQueue = null; dTries = 0; ds = DSub.Start; State = Step.Deposit;
        resuming = true;
        wait = Ms(1);
    }

    void RouteDepositDone(DateTime now)
    {
        if (EmptySlots() == 0)
        { DepositFail(Loc.T("bolsas e retainers sem espaço; libere espaço para eu continuar comprando")); return; }
        Deposits++;
        Plugin.Chat.Print(Loc.T("[TCBuy] Depósito concluído. Voltando à rota."));
        dVendor = dRoute = false; CurrentLabel = ""; closeTries = 0; knownWorld = ""; moveT0 = now;
        State = Step.Travel; wait = Ms(1, WorldDelay);
    }

    string DepositName(uint id) => dVendor && Progress.TryGetValue(id, out var p) ? p.Name : CrystalTracker.NameOf(id);

    // Move uma pilha das bolsas para o retainer aberto. false = nada mais cabe (ou nada a mover) neste retainer.
    bool MoveBagStack(DateTime now)
    {
        var mine = Slots(Bags);
        var theirs = Slots(RetainerBags);
        foreach (var src in mine)
        {
            if (!dIds.Contains(src.Id) || dFull.Contains(src.Id)) continue;
            int stack = StackOf(src.Id);
            // completa uma pilha existente se couber inteira; senão, usa um espaço vazio
            var dst = theirs.Where(t => t.Id == src.Id && t.Qty + src.Qty <= stack).Concat(theirs.Where(t => t.Id == 0)).Take(1).ToList();
            if (dst.Count == 0) { dFull.Add(src.Id); continue; }
            dMoving = src.Id; dBefore = BagCount(src.Id); dAmount = src.Qty;
            InventoryManager.Instance()->MoveItemSlot(src.Bag, (ushort)src.Index, dst[0].Bag, (ushort)dst[0].Index, true);
            dT0 = now;
            return true;
        }
        return false;
    }

    void VendorDepositDone(DateTime now)
    {
        var pr = Progress[dTrigger];
        int room = BagRoom(dTrigger), want = Math.Min(BatchOf(dTrigger), pr.Need - pr.Bought);
        if (room < want)
        { DepositFail(Loc.T("bolsas e retainers sem espaço; libere espaço para eu continuar comprando no NPC")); return; }
        double moves = dMoved * MoveTime;
        if (dMoved > 0) Upd(ref avgDepTrip, ref nDepTrip, Math.Max(10, (now - dStart).TotalSeconds - moves));
        Deposits++;
        Plugin.Chat.Print(Loc.F("[TCBuy] Depósito concluído ({0} pilhas). Voltando ao vendedor {1}.", dMoved, vendors[vi].Vendor.NpcName));
        dVendor = false; CurrentLabel = ""; vTries = 0; vs = VSub.Start; State = Step.Vendor;
        wait = Ms(1);
    }

    // ---------- tempo da etapa de NPC ----------
    double avgVBuy, avgVMove, avgDepTrip; int nVBuy, nVMove, nDepTrip;    // médias medidas na execução
    DateTime vStartT, vLastBuy;

    double MoveTime => 1.0 + AvgDelay(BuyDelay);                          // mover uma pilha para o retainer
    double VendorBuyTime => nVBuy > 0 ? avgVBuy : 1.3 + AvgDelay(BuyDelay);
    double VendorMoveTime => nVMove > 0 ? avgVMove : 70;                  // teleporte + caminhada + abrir a loja
    double DepositTripTime => nDepTrip > 0 ? avgDepTrip : 90;             // ida ao sino + menus dos retainers

    // Idas ao retainer necessárias para comprar estes itens, com o espaço que existe agora nas bolsas.
    (int Trips, int Stacks) VendorTrips(List<(uint Id, int Units)> items, HashSet<uint> deposited, bool emptied)
    {
        var slots = Slots(Bags);
        int free = slots.Count(s => s.Id == 0), held = slots.Count(s => deposited.Contains(s.Id));
        if (emptied) { free += held; held = 0; }
        return Planner.VendorTrips(free, held, items.Select(x =>
        {
            int stack = StackOf(x.Id);
            int partial = emptied && deposited.Contains(x.Id) ? 0 : slots.Where(s => s.Id == x.Id).Sum(s => Math.Max(0, stack - s.Qty));
            return (x.Units, stack, partial);
        }));
    }

    // Previsão antes de começar (tela da rota).
    public int VendorTrips(List<VendorBuy> plan) => plan.Count == 0 ? 0 :
        VendorTrips(plan.Select(v => (v.Item.Id, v.Item.Qty)).ToList(), plan.Select(v => v.Item.Id).ToHashSet(), false).Trips;

    double VendorSeconds()
    {
        if (vi >= vendors.Count) return 0;
        if (DryRun) return vendors.Count - vi;
        bool depositing = State == Step.Deposit && dVendor;
        bool atShop = State == Step.Vendor && vs is VSub.Shop or VSub.WaitBuy;
        double t = 0;
        var left = new List<(uint, int)>();
        for (int k = vi; k < vendors.Count; k++)
        {
            var v = vendors[k]; var p = Progress[v.Item.Id];
            int units = Math.Max(0, p.Need - p.Bought);
            left.Add((v.Item.Id, units));
            int batch = BatchOf(v.Item.Id);
            t += (units + batch - 1) / batch * VendorBuyTime;
            bool sameNpc = k > vi && vendors[k - 1].Vendor.NpcId == v.Vendor.NpcId;
            if (k == vi ? !atShop : !sameNpc) t += VendorMoveTime;
        }
        var ids = vendors.Select(v => v.Item.Id).ToHashSet();
        var (trips, stacks) = VendorTrips(left, ids, depositing);
        t += trips * (DepositTripTime + VendorMoveTime) + stacks * MoveTime;
        if (depositing)
        {
            int toMove = Slots(Bags).Count(s => dIds.Contains(s.Id));
            double trip = DepositTripTime + dMoved * MoveTime - (DateTime.UtcNow - dStart).TotalSeconds;
            t += Math.Max(5, trip) + toMove * MoveTime;
        }
        return t;
    }
}
