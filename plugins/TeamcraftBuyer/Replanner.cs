namespace TeamcraftBuyer;

// Fica fora da classe "unsafe" do AutoBuyer porque await nao e permitido em contexto unsafe.
public static class Replanner
{
    public static async Task<PlanResult> RunAsync(string scope, List<Need> needs, string homeDc, string curWorld,
        bool cross, long worldPenalty, long dcPenalty, Dictionary<uint, long> wasteLeft)
    {
        var offers = await Universalis.Fetch(scope, needs);
        return Planner.Build(needs, offers, homeDc, curWorld, cross, worldPenalty, dcPenalty,
            id => wasteLeft.GetValueOrDefault(id, 0));
    }
}
