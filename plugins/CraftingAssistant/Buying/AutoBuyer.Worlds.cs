using Dalamud.Game.Chat;
namespace CraftingAssistant.Buying;

// Mundos que não dá para visitar nesta execução (congestionados, ou a viagem não começa):
// ficam de fora até o fim, e o que ia ser comprado neles é re-planejado em outros mundos.
public unsafe partial class AutoBuyer
{
    public readonly HashSet<string> BlockedWorlds = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> NeverWorlds = new(StringComparer.OrdinalIgnoreCase);   // lista fixa das configurações

    // "Balmung, Gilgamesh" -> {Balmung, Gilgamesh}
    public static HashSet<string> ParseWorlds(string text) =>
        text.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ofertas sem os mundos proibidos
    public static Dictionary<uint, List<Listing>> WithoutWorlds(Dictionary<uint, List<Listing>> offers, ISet<string> avoid) =>
        avoid.Count == 0 ? offers : offers.ToDictionary(kv => kv.Key, kv => kv.Value.Where(l => !avoid.Contains(l.World)).ToList());
    bool blockReplan;            // re-planejamento causado por mundo bloqueado (não gasta as re-checagens)
    DateTime idleSince;          // desde quando o Lifestream está parado sem a viagem ter começado

    bool WaitingToLeave => State == Step.Search && sentTravel && !departed && w < route.Count;

    static bool SaysCongested(string text) =>
        text.Contains("congest", StringComparison.OrdinalIgnoreCase) || text.Contains("congestion", StringComparison.OrdinalIgnoreCase);

    void OnChat(IHandleableChatMessage m)
    {
        if (!WaitingToLeave) return;
        var text = m.Message.ToString();
        if (SaysCongested(text)) BlockWorld(route[w].World, Loc.T("mundo congestionado"));
    }

    // Janela de aviso do jogo durante a viagem (ex.: mundo congestionado): fecha e bloqueia o mundo.
    bool CheckTravelDialog()
    {
        var ok = Game.ReadyAddon("SelectOk");
        if (ok == null) return false;
        var text = string.Join(" ", Game.Strings(ok));
        if (!SaysCongested(text)) return false;
        Game.Fire(ok, true, 0);
        BlockWorld(route[w].World, Loc.T("mundo congestionado"));
        return true;
    }

    void BlockWorld(string world, string why)
    {
        if (!BlockedWorlds.Add(world)) return;
        Plugin.Chat.PrintError(Loc.F("[TCBuy] {0}: {1}. Fica de fora até o fim desta execução; o que ia ser comprado lá vai para outros mundos.", world, why));
        foreach (var b in route[w].Buys) StopStatus[(route[w].World, b.Item.Id)] = ItemStatus.Skipped;
        sentTravel = false; departed = false; CurrentLabel = "";
        CloseMb();
        blockReplan = true; State = Step.Replan; replanTask = null; wait = Ms(5);   // dá tempo do Lifestream largar a viagem que falhou
    }
}
