namespace TeamcraftBuyer;

// Fica fora da classe "unsafe" do AutoBuyer porque await nao e permitido em contexto unsafe.
public static class Replanner
{
    // Recalcula o que faltou com dados NOVOS do Universalis (sem cache) e com o que foi visto ao vivo
    // no Market Board: assim nao volta a um mundo cuja oferta ja tinha sumido ou estava fora do limite.
    public static async Task<PlanResult> RunAsync(string scope, List<Need> needs, string homeDc, string curWorld,
        bool cross, long worldPenalty, long dcPenalty, Dictionary<uint, long> wasteLeft,
        Dictionary<(string World, uint Item), List<Listing>> live)
    {
        var offers = await Universalis.Fetch(scope, needs, fresh: true);
        offers = Planner.ApplyLive(offers, live);
        return Planner.Build(needs, offers, homeDc, curWorld, cross, worldPenalty, dcPenalty,
            id => wasteLeft.GetValueOrDefault(id, 0));
    }
}
