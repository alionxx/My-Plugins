using System.Numerics;
namespace CraftingAssistant.Buying;

public record Need(uint Id, string Name, int Qty);
// Oferta no Market Board (clicar compra a pilha inteira)
public record Listing(string World, string Dc, long Price, int Qty);
public record Buy(Need Item, Listing Offer);
public record RouteStop(string World, string Dc, List<Buy> Buys);

// Vendedor NPC que vende o item por gil (preço fixo, igual em todos os mundos).
public record VendorOffer(uint ItemId, long Price, uint NpcId, string NpcName, uint ShopId, string ShopName,
                          uint Territory, string Place, Vector3 Pos, uint AetheryteId, uint AethernetId);
public record VendorBuy(Need Item, VendorOffer Vendor, long MbCost);

// Ponto da rota em que o inventário de cristais enche: antes de comprar 'ItemId' na parada 'Stop', deposita nos retainers.
public record DepositPoint(int Stop, uint ItemId);

public record PlanResult(List<RouteStop> Stops, Dictionary<uint, long> Ref,
                         List<(Need Item, string Reason)> Skipped, long Cost)
{
    public List<VendorBuy> Vendor { get; init; } = new();
    public List<DepositPoint> Deposits { get; init; } = new();
    public long VendorCost => Vendor.Sum(v => v.Vendor.Price * v.Item.Qty);
}

public enum ItemStatus { Pending, Buying, Done, Skipped }
public enum Step { Idle, Travel, WaitWorld, Search, Buying, Confirm, Next, Replan, Vendor, Deposit }
public enum RunKind { Items, Crystals }
