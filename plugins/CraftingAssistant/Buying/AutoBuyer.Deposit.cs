using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace CraftingAssistant.Buying;

// Depósito de cristais: "/li binn" (pousada do mundo de origem + sino), abre só os retainers necessários,
// "Entrust or withdraw items" e enche cada um até o limite (responde a janela de quantidade); o resto vai para o próximo.
public unsafe partial class AutoBuyer
{
    enum DSub { Start, WaitBell, Interact, WaitList, Pick, WaitMenu, WaitInv, Move, WaitMove, Context, WaitContext, CloseInv, Quit, Finish }

    DSub ds; int ri, dTries, dBefore; uint dTrigger, dMoving; int dTriggerHave;   // ri = posição na fila de retainers (dQueue)
    List<int>? dQueue;                          // ordem dos retainers a abrir (posições na lista do sino)
    int dAmount;                                // quanto mover agora (o que cabe no retainer); vai na janela de quantidade
    DateTime dEntrustAt;                        // quando o plugin clicou em "Entrust to Retainer"
    string dPrompt = "";                        // texto lido da última janela de quantidade recusada
    int dSrc, dOwner;                           // slot do cristal no inventário; qual janela tenta abrir o menu (0, 1)
    DateTime dT0; readonly HashSet<uint> dFull = new();   // cristais que não couberam no retainer atual
    HashSet<uint> dIds = new();

    void StartDeposit(uint trigger, int have)
    {
        dVendor = dRoute = false; dTrigger = trigger; dMoved = 0; dStart = DateTime.UtcNow; dTriggerHave = have;
        dIds = Progress.Keys.Where(CrystalTracker.IsCrystal).ToHashSet();
        CloseMb();
        ri = 0; dQueue = null; dTries = 0; ds = DSub.Start; State = Step.Deposit;
        resuming = true;              // depois do depósito, retoma a etapa em que estava
        wait = Ms(1);
    }

    void DepositFail(string why)
    {
        Plugin.Chat.PrintError(Loc.F("[TCBuy] Depósito nos retainers: {0}. Parando (use Continuar depois de resolver).", why));
        // fica pausado em vez de parar: o usuário resolve e continua de onde estava
        Paused = true; pausedAt = DateTime.UtcNow; CurrentLabel = Loc.T("Pausado: depósito falhou");
    }

    static AtkUnitBase* RetainerInventoryAddon() =>
        Game.ReadyAddon("InventoryRetainerLarge") is var a && a != null ? a : Game.ReadyAddon("InventoryRetainer");

    static AtkUnitBase* PlayerInventoryAddon()
    {
        foreach (var name in new[] { "InventoryExpansion", "InventoryLarge", "Inventory" })
        {
            var a = Game.ReadyAddon(name);
            if (a != null) return a;
        }
        return null;
    }

    // Menu do clique direito: o código de cada opção (não o texto). 18 = "Entrust to Retainer"; 1 = "Sell".
    const byte EntrustToRetainer = 18;
    const uint DepositPromptText = 2897;          // texto da janela de quantidade do depósito ("Select amount to deposit")

    static List<byte> ContextActions(AgentInventoryContext* agent)
    {
        var list = new List<byte>();
        for (int i = 0; i < agent->ContextItemCount && agent->ContexItemStartIndex + i < agent->EventIds.Length; i++)
            list.Add((byte)agent->EventIds[agent->ContexItemStartIndex + i]);
        return list;
    }

    static void CloseContextMenu(AgentInventoryContext* agent, AtkUnitBase* menu)
    {
        agent->AgentInterface.Hide();
        if (menu != null) menu->Hide(false, true, 0);
    }

    // Janela de quantidade: só responde se for a do depósito. Devolve false se for outra janela.
    // Aceita a janela que abriu logo depois do nosso clique em "Entrust to Retainer", ou que tenha o texto do depósito.
    bool AnswerDepositAmount(AtkUnitBase* numeric, DateTime now)
    {
        if (numeric->AtkValuesCount < 7) return false;
        var v = (AddonInputNumeric.InputNumericAtkValues*)numeric->AtkValues;
        var prompt = Game.Strings(numeric)[6].Trim();      // PromptText (o primeiro texto é o do botão OK)
        dPrompt = prompt;
        var expected = Dalamud.Game.Text.SeStringHandling.SeString.Parse(RaptureTextModule.Instance()->GetAddonText(DepositPromptText)).TextValue.Trim();
        bool ours = now - dEntrustAt < TimeSpan.FromSeconds(4) || (expected != "" && prompt == expected);
        if (!ours) return false;
        if (!NumberOf(v->MinValue, out long min) || !NumberOf(v->MaxValue, out long max)) { min = 1; max = CrystalCap; }
        int amount = (int)Math.Clamp(dAmount, min, Math.Max(min, max));
        numeric->FireCallbackInt(amount);
        dEntrustAt = default;
        return true;
    }

    static bool NumberOf(AtkValue v, out long n)
    {
        n = v.Type switch { AtkValueType.UInt => v.UInt, AtkValueType.Int => v.Int, _ => -1 };
        return n >= 0;
    }

    static (int Slot, int Qty) SlotOf(InventoryType type, uint id)
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(type);
        if (c == null || !c->IsLoaded) return (-1, 0);
        for (int i = 0; i < c->Size; i++)
        {
            var s = c->GetInventorySlot(i);
            if (s != null && s->ItemId == id) return (i, s->Quantity);
        }
        return (-1, 0);
    }

    static string RetainerName(RetainerManager* rm, int slot)
    {
        var r = rm->GetRetainerBySortedIndex((uint)slot);
        return r == null ? "?" : r->NameString;
    }

    // Cristais: abre só os retainers necessários, escolhidos pelo que o plugin já sabe de cada um.
    // Itens de NPC: não há esses dados; abre na ordem da lista e enche um retainer antes de passar ao próximo.
    List<int> DepositQueue(RetainerManager* rm, int count)
    {
        if (dVendor) return Enumerable.Range(0, count).ToList();
        var known = crystals.Retainers;
        var rets = new List<IReadOnlyDictionary<uint, int>?>();
        for (int i = 0; i < count; i++)
        {
            var r = rm->GetRetainerBySortedIndex((uint)i);
            rets.Add(r != null && known.TryGetValue(r->RetainerId, out var c) ? c.Counts : null);
        }
        var move = dIds.ToDictionary(id => id, id => crystals.LiveInventory(id));
        var order = Planner.RetainerOrder(rets, move, CrystalCap);
        int planned = order.TakeWhile(i => rets[i] != null).Count();
        if (planned > 0)
            Plugin.Chat.Print(Loc.F("[TCBuy] Depósito: {0} retainer(s) bastam: {1}.", planned, string.Join(", ", order.Take(planned).Select(i => RetainerName(rm, i)))));
        return order;
    }

    bool NothingLeftToDeposit => dIds.All(id => (dVendor ? BagCount(id) : crystals.LiveInventory(id)) == 0);

    void DepositTick(DateTime now)
    {
        if (Game.Me == null || Game.Busy) { wait = now.AddSeconds(1); return; }
        switch (ds)
        {
            case DSub.Start:
            {
                CurrentLabel = Loc.T("Indo ao sino de retainer (pousada do mundo de origem)");
                DepositStarted();
                var bell = Game.Nearest(o => o.Name.TextValue == "Summoning Bell");
                if (bell != null && Game.Dist(bell.Position) < 4.5f && Plugin.OnHomeWorld) { ds = DSub.Interact; break; }
                cmd("/li binn");
                dT0 = now; ds = DSub.WaitBell; wait = now.AddSeconds(4); break;
            }

            case DSub.WaitBell:
            {
                var bell = Game.Nearest(o => o.Name.TextValue == "Summoning Bell");
                if (bell != null && Game.Dist(bell.Position) < 4.5f && Plugin.OnHomeWorld && !Game.LifestreamBusy) { knownWorld = ""; ds = DSub.Interact; wait = now.AddSeconds(1); break; }
                if (!Game.LifestreamBusy && now - dT0 > TimeSpan.FromSeconds(30))
                {
                    if (++dTries >= 3) { DepositFail(Loc.T("não cheguei ao sino (o Lifestream /li binn não terminou)")); return; }
                    cmd("/li binn"); dT0 = now;
                }
                if (now - dT0 > TimeSpan.FromSeconds(420)) { DepositFail(Loc.T("tempo esgotado indo ao sino")); return; }
                wait = now.AddSeconds(1); break;
            }

            case DSub.Interact:
            {
                var bell = Game.Nearest(o => o.Name.TextValue == "Summoning Bell");
                if (bell == null) { ds = DSub.Start; break; }
                Game.Interact(bell);
                dT0 = now; ds = DSub.WaitList; wait = now.AddSeconds(1); break;
            }

            case DSub.WaitList:
                if (Game.ReadyAddon("RetainerList") != null) { ds = DSub.Pick; wait = Ms(0.5, SearchDelay); break; }
                if (now - dT0 > TimeSpan.FromSeconds(10))
                {
                    if (++dTries >= 4) { DepositFail(Loc.T("a lista de retainers não abriu")); return; }
                    ds = DSub.Interact;
                }
                wait = now.AddSeconds(0.5); break;

            case DSub.Pick:
            {
                var list = Game.ReadyAddon("RetainerList");
                if (list == null) { ds = DSub.Interact; break; }
                var rm = RetainerManager.Instance();
                int count = rm == null ? 0 : (int)rm->GetRetainerCount();
                DepositListOpen();
                dQueue ??= DepositQueue(rm, count);
                if (NothingLeftToDeposit || ri >= dQueue.Count) { ds = DSub.Finish; break; }
                int slot = dQueue[ri];
                CurrentLabel = Loc.F("Depositando: retainer {0} ({1}/{2} da lista)", RetainerName(rm, slot), slot + 1, count);
                dFull.Clear();
                Game.Fire(list, true, 2, slot);
                dT0 = now; ds = DSub.WaitMenu; wait = now.AddSeconds(1); break;
            }

            case DSub.WaitMenu:
            {
                var talk = Game.ReadyAddon("Talk");
                if (talk != null) { Game.ClickTalk(talk); wait = now.AddSeconds(0.5); break; }
                var menu = Game.ReadyAddon("SelectString");
                if (menu != null)
                {
                    var entries = Game.MenuEntries(menu, false);
                    int idx = entries.FindIndex(e => e.Contains("Entrust or withdraw items", StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) idx = 0;
                    Game.Fire(menu, true, idx);
                    dT0 = now; ds = DSub.WaitInv; wait = now.AddSeconds(1.2); break;
                }
                if (now - dT0 > TimeSpan.FromSeconds(15)) { DepositFail(Loc.T("o menu do retainer não abriu")); return; }
                wait = now.AddSeconds(0.4); break;
            }

            case DSub.WaitInv:
                if (RetainerInventoryAddon() != null)
                {
                    var c = InventoryManager.Instance()->GetInventoryContainer(dVendor ? InventoryType.RetainerPage1 : InventoryType.RetainerCrystals);
                    if (c != null && c->IsLoaded) { ds = DSub.Move; wait = Ms(0.6, BuyDelay); break; }
                }
                if (now - dT0 > TimeSpan.FromSeconds(12)) { DepositFail(Loc.T("o inventário do retainer não abriu")); return; }
                wait = now.AddSeconds(0.4); break;

            case DSub.Move:
            {
                if (dVendor)
                {
                    if (MoveBagStack(now)) { ds = DSub.WaitMove; wait = now.AddSeconds(0.5); }
                    else { ds = DSub.CloseInv; wait = Ms(0.5, SearchDelay); }
                    break;
                }
                foreach (var id in dIds)
                {
                    if (dFull.Contains(id)) continue;
                    var (src, qty) = SlotOf(InventoryType.Crystals, id);
                    if (src < 0 || qty <= 0) continue;
                    var (dst, ret) = SlotOf(InventoryType.RetainerCrystals, id);
                    // retainer já no limite: tenta o próximo. Se só cabe parte, move só isso (o jogo pergunta a quantidade)
                    // e o resto fica no inventário para o próximo retainer
                    if (ret >= CrystalCap) { dFull.Add(id); continue; }
                    if (dst < 0) dst = src;                                       // slot fixo por tipo de cristal
                    if (DryRun)
                    {
                        Plugin.Chat.Print(Loc.F("[TCBuy][SIMULAÇÃO] depositaria {0}x {1}.", Math.Min(qty, CrystalCap - ret).ToString("N0"), CrystalTracker.NameOf(id)));
                        dFull.Add(id); continue;
                    }
                    dMoving = id; dBefore = qty; dAmount = Math.Min(qty, CrystalCap - ret); dSrc = src;
                    if (dAmount < qty)
                    {   // só cabe parte: mover direto tenta a pilha inteira e o jogo recusa ("Insufficient inventory space").
                        // Vai pelo menu do clique direito, que pergunta a quantidade.
                        dOwner = 0; ds = DSub.Context; return;
                    }
                    InventoryManager.Instance()->MoveItemSlot(InventoryType.Crystals, (ushort)src, InventoryType.RetainerCrystals, (ushort)dst, true);
                    dT0 = now; ds = DSub.WaitMove; wait = now.AddSeconds(0.5); return;
                }
                ds = DSub.CloseInv; wait = Ms(0.5, SearchDelay); break;
            }

            case DSub.WaitMove:
            {
                // "Select amount to deposit": preenche com o que cabe no retainer e confirma
                var amount = Game.ReadyAddon("InputNumeric");
                if (amount != null)
                {
                    if (!AnswerDepositAmount(amount, now))
                    { DepositFail(Loc.F("apareceu uma janela de quantidade que não é a do depósito (\"{0}\"); deixei para você", dPrompt)); return; }
                    wait = now.AddSeconds(0.6); break;
                }
                int qty = dVendor ? BagCount(dMoving) : SlotOf(InventoryType.Crystals, dMoving).Qty;
                if (qty < dBefore)
                {
                    dMoved++;
                    if (!dVendor) Plugin.Chat.Print(Loc.F("[TCBuy] Depositados {0}x {1}.", (dBefore - qty).ToString("N0"), CrystalTracker.NameOf(dMoving)));
                    ds = DSub.Move; wait = Ms(0.4, BuyDelay); break;
                }
                if (now - dT0 > TimeSpan.FromSeconds(5)) { dFull.Add(dMoving); ds = DSub.Move; break; }
                wait = now.AddSeconds(0.3); break;
            }

            case DSub.Context:
            {
                // menu do clique direito no cristal; o dono do menu pode ser a janela do inventário ou a do retainer
                var owner = dOwner == 0 ? PlayerInventoryAddon() : RetainerInventoryAddon();
                if (owner == null && dOwner == 0) { dOwner = 1; break; }
                if (owner == null) { dFull.Add(dMoving); ds = DSub.Move; break; }
                AgentInventoryContext.Instance()->OpenForItemSlot(InventoryType.Crystals, dSrc, 0, owner->Id);
                dT0 = now; ds = DSub.WaitContext; wait = now.AddSeconds(0.4); break;
            }

            case DSub.WaitContext:
            {
                var menu = Game.ReadyAddon("ContextMenu");
                if (menu == null)
                {
                    if (now - dT0 < TimeSpan.FromSeconds(2)) { wait = now.AddSeconds(0.2); break; }
                    if (dOwner++ == 0) { ds = DSub.Context; break; }
                    Plugin.Chat.PrintError(Loc.F("[TCBuy] O menu do {0} não abriu; tentando o próximo retainer.", CrystalTracker.NameOf(dMoving)));
                    dFull.Add(dMoving); ds = DSub.Move; break;
                }
                // escolhe pela AÇÃO da opção (como o QuickTransfer), nunca pela posição do texto;
                // sem "Entrust to Retainer" no menu, fecha sem clicar em nada
                var agent = AgentInventoryContext.Instance();
                var actions = ContextActions(agent);
                int idx = actions.IndexOf(EntrustToRetainer);
                if (idx < 0)
                {
                    CloseContextMenu(agent, menu);
                    if (dOwner++ == 0) { ds = DSub.Context; wait = now.AddSeconds(0.4); break; }
                    Plugin.Chat.PrintError(Loc.F("[TCBuy] Menu do {0} sem opção de entregar ao retainer: {1}.", CrystalTracker.NameOf(dMoving), string.Join(" | ", actions)));
                    dFull.Add(dMoving); ds = DSub.Move; break;
                }
                Game.Fire(menu, false, 0, idx, 0u, 0, 0);
                CloseContextMenu(agent, menu);
                dEntrustAt = now;
                // a janela "Select amount to deposit" é respondida em WaitMove com dAmount
                dT0 = now; ds = DSub.WaitMove; wait = now.AddSeconds(0.5); break;
            }

            case DSub.CloseInv:
            {
                var inv = RetainerInventoryAddon();
                if (inv != null) { inv->Close(true); wait = now.AddSeconds(0.8); break; }
                dT0 = now; ds = DSub.Quit; break;
            }

            case DSub.Quit:
            {
                if (Game.ReadyAddon("RetainerList") != null) { ri++; ds = DSub.Pick; wait = Ms(0.5, SearchDelay); break; }
                var talk = Game.ReadyAddon("Talk");
                if (talk != null) { Game.ClickTalk(talk); wait = now.AddSeconds(0.5); break; }
                var menu = Game.ReadyAddon("SelectString");
                if (menu != null)
                {
                    var entries = Game.MenuEntries(menu, false);
                    int idx = entries.FindIndex(e => e.StartsWith("Quit", StringComparison.OrdinalIgnoreCase));
                    Game.Fire(menu, true, idx >= 0 ? idx : Math.Max(0, entries.Count - 1));
                    wait = now.AddSeconds(0.8); break;
                }
                if (now - dT0 > TimeSpan.FromSeconds(15)) { DepositFail(Loc.T("não consegui sair do menu do retainer")); return; }
                wait = now.AddSeconds(0.4); break;
            }

            case DSub.Finish:
            {
                var list = Game.ReadyAddon("RetainerList");
                if (list != null) { list->Close(true); wait = now.AddSeconds(1); break; }
                DepositFinished(now);
                if (dRoute) { RouteDepositDone(now); break; }
                if (dVendor) { VendorDepositDone(now); break; }
                int have = crystals.LiveInventory(dTrigger);
                if (have >= dTriggerHave && dTriggerHave > 0 && !DryRun)
                { DepositFail(Loc.F("os retainers não têm espaço para {0}", CrystalTracker.NameOf(dTrigger))); return; }
                Deposits++; crystalDeposits++;
                Plugin.Chat.Print(Loc.T("[TCBuy] Depósito concluído. Voltando à rota."));
                CurrentLabel = ""; closeTries = 0; knownWorld = ""; MoveStarted(true);
                State = route.Count > 0 && w < route.Count ? Step.Travel : Step.Idle;
                if (State == Step.Idle) AfterRoute();
                wait = Ms(1, WorldDelay); break;
            }
        }
    }
}
