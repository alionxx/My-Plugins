namespace TeamcraftBuyer;

public record Need(uint Id, string Name, int Qty);
// Oferta no Market Board (clicar compra a pilha inteira)
public record Listing(string World, string Dc, long Price, int Qty);
public record Buy(Need Item, Listing Offer);
public record RouteStop(string World, string Dc, List<Buy> Buys);
public record PlanResult(List<RouteStop> Stops, Dictionary<uint, long> Ref,
                         List<(Need Item, string Reason)> Skipped, long Cost);
public enum ItemStatus { Pending, Buying, Done, Skipped }
public enum Step { Idle, Travel, WaitWorld, Search, Buying, Confirm, Next, Replan }
