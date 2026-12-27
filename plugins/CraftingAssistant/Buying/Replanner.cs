namespace CraftingAssistant.Buying;

// Fica fora da classe "unsafe" do AutoBuyer porque await nao e permitido em contexto unsafe.
public static class Replanner
{
    // No fim da compra, re-checa de uma vez TODOS os itens que faltaram (inclusive os pulados) no Universalis,
    // com dados novos (sem cache), e monta a rota pelo mais barato entre os mundos.
    public static async Task<PlanResult> RunAsync(string scope, List<Need> needs, string homeDc, string curWorld,
        bool cross, long worldPenalty, long dcPenalty, Dictionary<uint, long> wasteLeft, ISet<string>? avoid = null)
    {
        var offers = await Universalis.Fetch(scope, needs, fresh: true);
        if (avoid != null) offers = AutoBuyer.WithoutWorlds(offers, avoid);   // mundos proibidos ou bloqueados nesta execução
        return Planner.Build(needs, offers, homeDc, curWorld, cross, worldPenalty, dcPenalty,
            id => wasteLeft.GetValueOrDefault(id, 0));
    }
}
