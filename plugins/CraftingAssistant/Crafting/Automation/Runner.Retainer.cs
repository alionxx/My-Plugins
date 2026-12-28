using CraftingAssistant.Crafting.Data;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace CraftingAssistant.Crafting.Automation;

// Ida ao sino: abre cada retainer, guarda o que terminou (e as sobras) e retira os materiais da etapa.
// Retirada igual à do Artisan: menu de contexto do item -> "Retrieve Quantity" (ou "Retrieve All") -> número.
public sealed unsafe partial class Runner
{
    enum RSub { Start, WaitBell, Interact, WaitList, Pick, WaitMenu, WaitInv, Deposit, WaitDeposit, Withdraw, WaitContext, WaitNumeric, WaitWithdraw, CloseInv, Quit, Finish }

    RSub rs; int ri, rTries; DateTime rT0;
    ulong curRetainer;
    readonly HashSet<uint> depositIds = new();
    readonly Dictionary<uint, long> keep = new();       // quanto manter no inventário (materiais da etapa)
    readonly Dictionary<uint, long> need = new();       // quanto precisa ter no inventário
    readonly HashSet<uint> fullHere = new(), skipHere = new();
    uint movingId; int invBefore; long expected; int wStackQty; bool wByQuantity; int ctxTries; DateTime numSeen = DateTime.MinValue, numFired = DateTime.MinValue; int numTries;

    // ---------- o que fazer nesta ida ----------
    void BeginBell(bool final = false)
    {
        FinalSession = final;
        Phase = Phase.Bell;
        depositIds.Clear(); keep.Clear(); need.Clear(); bellReady = true;
        if (PullMode)
        {
            // só retirar: a meta é ter no inventário a quantidade pedida de cada item
            foreach (var (id, q) in pullTargets) need[id] = q;
            if (!AnyNeed()) { EndPull(); return; }
            Note(T($"Pulling {need.Count(kv => NeedLeft(kv.Key) > 0)} item(s) from the retainers to the inventory.", $"Puxando {need.Count(kv => NeedLeft(kv.Key) > 0)} item(ns) dos retainers para o inventário."));
            ri = 0; rTries = 0; rs = RSub.Start;
            CurrentLabel = T("Going to the summoning bell", "Indo ao sino de retainer");
            wait = Ms(0.5);
            return;
        }
        if (!final)
            foreach (var (id, q) in CurrentBatch.Materials) { keep[id] = q; need[id] = q; }

        // produtos de qualquer etapa vão para os retainers
        foreach (var b in Plan!.Batches) foreach (var id in b.Outputs.Keys) depositIds.Add(id);
        // sobras: materiais e intermediários do plano que a etapa atual não usa
        if (cfg.DepositLeftovers || guided || final)
            foreach (var b in Plan.Batches)
            {
                foreach (var id in b.Materials.Keys) if (!GameData.IsCrystal(id)) depositIds.Add(id);
                foreach (var c in b.Crafts) depositIds.Add(c.ItemId);
            }
        if (final && cfg.DepositCrystalsAtEnd)
            foreach (var b in Plan.Batches) foreach (var id in b.Materials.Keys) if (GameData.IsCrystal(id)) depositIds.Add(id);

        if (!AnythingToDo())
        {
            if (final) Finish(); else BeginCraft();
            return;
        }
        var dep = depositIds.Count(id => DepositLeft(id) > 0);
        var wd = need.Count(kv => NeedLeft(kv.Key) > 0);
        Note(final ? T($"Storing everything in the retainers ({dep} item(s)).", $"Guardando tudo nos retainers ({dep} item(ns)).")
                   : T($"Step {BatchIndex + 1}: store {dep} item(s), withdraw {wd} material(s).", $"Etapa {BatchIndex + 1}: guardar {dep} item(ns), retirar {wd} material(is)."));
        ri = 0; rTries = 0; rs = RSub.Start;
        CurrentLabel = T("Going to the summoning bell", "Indo ao sino de retainer");
        wait = Ms(0.5);
    }

    long DepositLeft(uint id) => StockTracker.InInventory(id) - keep.GetValueOrDefault(id);
    long NeedLeft(uint id) => need.GetValueOrDefault(id) - StockTracker.InInventory(id);
    bool AnyDeposit() => depositIds.Any(id => DepositLeft(id) > 0);
    bool AnyNeed() => need.Keys.Any(id => NeedLeft(id) > 0);
    bool AnythingToDo() => AnyDeposit() || AnyNeed();

    // vale abrir este retainer? (sem leitura salva dele, abre para conferir)
    bool WorthVisiting(ulong rid)
    {
        if (AnyDeposit()) return true;
        if (!AnyNeed()) return false;
        if (rid == 0 || !stock.Retainers.TryGetValue(rid, out var r)) return true;
        return need.Keys.Any(id => NeedLeft(id) > 0 && r.Items.GetValueOrDefault(id) > 0);
    }

    void BellFail(string why) => PauseNow("Retainers: " + why + ".", LogKind.Error);

    static AtkUnitBase* RetainerInventoryAddon() =>
        Game.ReadyAddon("InventoryRetainerLarge") is var a && a != null ? a : Game.ReadyAddon("InventoryRetainer");

    void BellTick(DateTime now)
    {
        if (Game.Me == null || Game.Busy) { wait = now.AddSeconds(1); return; }
        switch (rs)
        {
            case RSub.Start:
            {
                if (SafePoint()) return;
                if (DryRun) { DryBell(); return; }
                var bell = Game.NearestBell();
                // em outro mundo o sino não dá acesso aos seus retainers: volta para casa
                if (bell != null && Game.Dist(bell.Position) < 4.5f && Plugin.OnHomeWorld) { rs = RSub.Interact; break; }
                if (!cfg.UseLifestreamBell && !guided) { BellFail(T("stand near a summoning bell (or turn on \"Go to a bell with Lifestream\" in Settings)", "fique perto de um sino de retainer (ou ligue \"Ir ao sino com Lifestream\" nas Configurações)")); return; }
                Plugin.Cmd.ProcessCommand("/li binn");
                rT0 = now; rs = RSub.WaitBell; wait = now.AddSeconds(4); break;
            }

            case RSub.WaitBell:
            {
                var bell = Game.NearestBell();
                if (bell != null && Game.Dist(bell.Position) < 4.5f && Plugin.OnHomeWorld && !Game.LifestreamBusy) { rs = RSub.Interact; wait = now.AddSeconds(1); break; }
                if (!Game.LifestreamBusy && now - rT0 > TimeSpan.FromSeconds(30))
                {
                    if (++rTries >= 3) { BellFail(T("did not reach the bell (Lifestream's /li binn did not finish)", "não cheguei ao sino (o /li binn do Lifestream não terminou)")); return; }
                    Plugin.Cmd.ProcessCommand("/li binn"); rT0 = now;
                }
                if (now - rT0 > TimeSpan.FromSeconds(420)) { BellFail(T("timed out going to the bell", "tempo esgotado indo ao sino")); return; }
                wait = now.AddSeconds(1); break;
            }

            case RSub.Interact:
            {
                if (Game.ReadyAddon("RetainerList") != null) { rs = RSub.Pick; break; }
                var bell = Game.NearestBell();
                if (bell == null) { rs = RSub.Start; break; }
                Game.Interact(bell);
                rT0 = now; rs = RSub.WaitList; wait = now.AddSeconds(1); break;
            }

            case RSub.WaitList:
                if (Game.ReadyAddon("RetainerList") != null) { rs = RSub.Pick; wait = Ms(0.3); break; }
                if (now - rT0 > TimeSpan.FromSeconds(10))
                {
                    if (++rTries >= 4) { BellFail(T("the retainer list did not open", "a lista de retainers não abriu")); return; }
                    rs = RSub.Interact;
                }
                wait = now.AddSeconds(0.5); break;

            case RSub.Pick:
            {
                var list = Game.ReadyAddon("RetainerList");
                if (list == null) { rs = RSub.Interact; break; }
                BellListOpen();
                if (PauseRequested) { rs = RSub.Finish; break; }          // pausa: fecha a lista e para
                var rm = RetainerManager.Instance();
                int count = rm == null ? 0 : (int)rm->GetRetainerCount();
                if (!AnythingToDo() || ri >= count) { rs = RSub.Finish; break; }
                var r = rm->GetRetainerBySortedIndex((uint)ri);
                var rid = r == null ? 0UL : r->RetainerId;
                if (!WorthVisiting(rid)) { ri++; break; }
                CurrentLabel = $"Retainer {ri + 1}/{count}" + (r != null ? $": {r->NameString}" : "");
                fullHere.Clear(); skipHere.Clear();
                VisitStarted();
                Game.Fire(list, true, 2, ri);
                rT0 = now; rs = RSub.WaitMenu; wait = now.AddSeconds(0.4); break;
            }

            case RSub.WaitMenu:
            {
                var talk = Game.ReadyAddon("Talk");
                if (talk != null) { Game.ClickTalk(talk); wait = now.AddSeconds(0.2); break; }
                var menu = Game.ReadyAddon("SelectString");
                if (menu != null)
                {
                    var entries = Game.MenuEntries(menu, false);
                    int idx = Game.FindEntry(entries, 2378, "Entrust or withdraw items");
                    Game.Fire(menu, true, idx < 0 ? 0 : idx);
                    rT0 = now; rs = RSub.WaitInv; wait = now.AddSeconds(0.4); break;
                }
                if (now - rT0 > TimeSpan.FromSeconds(15)) { BellFail(T("the retainer menu did not open", "o menu do retainer não abriu")); return; }
                wait = now.AddSeconds(0.15); break;
            }

            case RSub.WaitInv:
                if (RetainerInventoryAddon() != null)
                {
                    var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.RetainerPage1);
                    if (c != null && c->IsLoaded)
                    {
                        curRetainer = stock.ScanRetainer(now, true);
                        rs = RSub.Deposit; wait = Fast(0.3); break;
                    }
                }
                if (now - rT0 > TimeSpan.FromSeconds(12)) { BellFail(T("the retainer inventory did not open", "o inventário do retainer não abriu")); return; }
                wait = now.AddSeconds(0.1); break;

            case RSub.Deposit: DepositStep(now); break;

            case RSub.WaitDeposit:
                if (StockTracker.InInventory(movingId) < invBefore)
                {
                    DepositsMade++; Moved(true);
                    Note(T("Stored: ", "Guardado: ") + $"{invBefore - StockTracker.InInventory(movingId):N0}x {data.Name(movingId)}.");
                    rs = RSub.Deposit; wait = Fast(0.15); break;
                }
                if (now - rT0 > TimeSpan.FromSeconds(5)) { fullHere.Add(movingId); rs = RSub.Deposit; break; }
                wait = now.AddSeconds(0.05); break;

            case RSub.Withdraw: WithdrawStep(now); break;
            case RSub.WaitContext: ContextStep(now); break;

            case RSub.WaitNumeric:
            {
                var num = Game.ReadyAddon("InputNumeric");
                if (num != null)
                {
                    // a janela acabou de abrir: espera ela aceitar o valor (disparar cedo demais é ignorado pelo jogo)
                    if (numSeen == DateTime.MinValue) { numSeen = now; wait = now.AddSeconds(0.25); break; }
                    // depois de mandar o valor, a janela deveria fechar: se continuar aberta, manda de novo
                    if (numFired != DateTime.MinValue && now - numFired < TimeSpan.FromSeconds(0.6)) { wait = now.AddSeconds(0.05); break; }
                    var value = expected;
                    // cristais: o jogo não deixa passar de 9.999 no inventário (o máximo da janela é menor que a pilha)
                    if (GameData.IsCrystal(movingId)) value = Math.Min(value, cfg.CrystalCap - StockTracker.InInventory(movingId));
                    if (value <= 0 || numTries >= 3)
                    {
                        num->Close(true);
                        if (value > 0) Note(T($"The quantity window for {data.Name(movingId)} did not accept the value.", $"A janela de quantidade de {data.Name(movingId)} não aceitou o valor."), LogKind.Warn);
                        skipHere.Add(movingId); numSeen = numFired = DateTime.MinValue; numTries = 0;
                        rs = RSub.Withdraw; wait = now.AddSeconds(0.3); break;
                    }
                    expected = value;
                    Game.Fire(num, true, (int)value);
                    numTries++; numFired = now; wait = now.AddSeconds(0.1); break;
                }
                if (numFired != DateTime.MinValue || StockTracker.InInventory(movingId) > invBefore)
                {
                    // a janela fechou: confere a chegada no inventário
                    numSeen = numFired = DateTime.MinValue; numTries = 0;
                    rT0 = now; rs = RSub.WaitWithdraw; break;
                }
                if (now - rT0 > TimeSpan.FromSeconds(4)) { numSeen = DateTime.MinValue; skipHere.Add(movingId); rs = RSub.Withdraw; break; }
                wait = now.AddSeconds(0.05); break;
            }

            case RSub.WaitWithdraw:
            {
                var have = StockTracker.InInventory(movingId);
                if (have >= invBefore + expected || (have > invBefore && now - rT0 > TimeSpan.FromSeconds(2)))
                {
                    Withdrawals++; ctxTries = 0; Moved(false);
                    Note(T("Withdrawn: ", "Retirado: ") + $"{have - invBefore:N0}x {data.Name(movingId)}.");
                    rs = RSub.Withdraw; wait = Fast(0.15); break;
                }
                if (now - rT0 > TimeSpan.FromSeconds(6))
                {
                    Note(T($"Could not withdraw {data.Name(movingId)} from this retainer (inventory full?).", $"Não consegui retirar {data.Name(movingId)} deste retainer (inventário cheio?)."), LogKind.Warn);
                    skipHere.Add(movingId); rs = RSub.Withdraw; break;
                }
                wait = now.AddSeconds(0.05); break;
            }

            case RSub.CloseInv:
            {
                stock.ScanRetainer(now, true);
                var inv = RetainerInventoryAddon();
                if (inv != null) { inv->Close(true); wait = now.AddSeconds(0.3); break; }
                rT0 = now; rs = RSub.Quit; break;
            }

            case RSub.Quit:
            {
                if (Game.ReadyAddon("RetainerList") != null) { VisitFinished(); ri++; rs = RSub.Pick; wait = Ms(0.3); break; }
                var talk = Game.ReadyAddon("Talk");
                if (talk != null) { Game.ClickTalk(talk); wait = now.AddSeconds(0.2); break; }
                var menu = Game.ReadyAddon("SelectString");
                if (menu != null)
                {
                    var entries = Game.MenuEntries(menu, false);
                    int idx = Game.FindEntry(entries, 2383, "Quit");
                    Game.Fire(menu, true, idx >= 0 ? idx : Math.Max(0, entries.Count - 1));
                    wait = now.AddSeconds(0.3); break;
                }
                if (now - rT0 > TimeSpan.FromSeconds(15)) { BellFail(T("could not leave the retainer menu", "não consegui sair do menu do retainer")); return; }
                wait = now.AddSeconds(0.1); break;
            }

            case RSub.Finish:
            {
                var list = Game.ReadyAddon("RetainerList");
                if (list != null) { list->Close(true); wait = now.AddSeconds(1); break; }
                if (PullMode)
                {
                    // puxar prontos: traz o que couber e termina (o que não coube só é avisado)
                    var left = need.Keys.Where(id => NeedLeft(id) > 0).ToList();
                    if (left.Count > 0)
                        Note(T("Did not fit or were not in the retainers: ", "Não couberam ou não estavam nos retainers: ") + $"{string.Join(", ", left.Take(6).Select(id => $"{NeedLeft(id):N0}x {data.Name(id)}"))}{(left.Count > 6 ? "..." : "")}.", LogKind.Warn);
                    EndPull();
                    break;
                }
                if (SafePoint()) return;
                var missing = need.Keys.Where(id => NeedLeft(id) > 0).ToList();
                if (missing.Count > 0)
                {
                    var txt = string.Join(", ", missing.Take(6).Select(id => $"{NeedLeft(id):N0}x {data.Name(id)}"));
                    PauseNow(T($"Missing materials for step {BatchIndex + 1}: ", $"Faltam materiais para a etapa {BatchIndex + 1}: ") + $"{txt}{(missing.Count > 6 ? "..." : "")}.", LogKind.Error);
                    return;
                }
                if (AnyDeposit())
                    Note(T("Some items did not fit in the retainers and stayed in the inventory.", "Algumas coisas não couberam nos retainers e ficaram no inventário."), LogKind.Warn);
                if (FinalSession) Finish(); else BeginCraft();
                wait = Ms(1); break;
            }
        }
    }

    // ---------- guardar ----------
    void DepositStep(DateTime now)
    {
        var im = InventoryManager.Instance();
        foreach (var id in depositIds)
        {
            if (fullHere.Contains(id)) continue;
            var left = DepositLeft(id);
            if (left <= 0) continue;
            bool crystal = GameData.IsCrystal(id);

            // origem: uma pilha que caiba inteira no que precisa sair (não dá para guardar meia pilha)
            var (srcType, src, qty, hq) = FindStack(crystal ? new[] { InventoryType.Crystals } : StockTracker.Bags, id, left);
            if (src < 0) { fullHere.Add(id); continue; }

            InventoryType dstType; int dst;
            if (crystal)
            {
                dstType = InventoryType.RetainerCrystals;
                var rc = im->GetInventoryContainer(dstType);
                int have = 0; dst = -1;
                for (int i = 0; rc != null && i < rc->Size; i++)
                {
                    var s = rc->GetInventorySlot(i);
                    if (s != null && s->ItemId == id) { have = s->Quantity; dst = i; break; }
                }
                if (have + qty > cfg.CrystalCap) { fullHere.Add(id); continue; }
                if (dst < 0) dst = src;    // cada cristal tem um espaço fixo
            }
            else
            {
                (dstType, dst) = FindRetainerSpace(id, hq, qty);
                if (dst < 0) { fullHere.Add(id); continue; }
            }

            movingId = id; invBefore = StockTracker.InInventory(id);
            im->MoveItemSlot(srcType, (ushort)src, dstType, (ushort)dst, true);
            moveT0 = rT0 = now; rs = RSub.WaitDeposit; wait = now.AddSeconds(0.1);
            return;
        }
        rs = RSub.Withdraw; wait = Fast(0.15);
    }

    // pilha do item no inventário com no máximo 'maxQty' unidades (a maior que couber)
    (InventoryType Type, int Slot, int Qty, bool Hq) FindStack(InventoryType[] types, uint id, long maxQty)
    {
        var im = InventoryManager.Instance();
        (InventoryType, int, int, bool) best = (InventoryType.Inventory1, -1, 0, false);
        foreach (var t in types)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->ItemId == 0 || s->GetBaseItemId() != id || s->Quantity > maxQty) continue;
                if (s->Quantity > best.Item3)
                    best = (t, i, s->Quantity, s->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));
            }
        }
        return best;
    }

    // espaço no retainer: junta numa pilha igual que caiba, senão o primeiro espaço vazio
    (InventoryType, int) FindRetainerSpace(uint id, bool hq, int qty)
    {
        var im = InventoryManager.Instance();
        var stackMax = data.StackSize(id);
        (InventoryType, int) empty = (InventoryType.RetainerPage1, -1);
        foreach (var t in StockTracker.RetainerPages)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->ItemId == 0) { if (empty.Item2 < 0) empty = (t, i); continue; }
                if (s->ItemId == id && s->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) == hq && s->Quantity + qty <= stackMax)
                    return (t, i);
            }
        }
        return empty;
    }

    // ---------- retirar ----------
    void WithdrawStep(DateTime now)
    {
        var im = InventoryManager.Instance();
        foreach (var id in need.Keys)
        {
            if (skipHere.Contains(id)) continue;
            var left = NeedLeft(id);
            if (left <= 0) continue;
            bool crystal = GameData.IsCrystal(id);
            if (!crystal && StockTracker.FreeBagSlots() == 0)
            {
                Note(T("Inventory full: cannot withdraw more.", "Inventário cheio: não dá para retirar mais."), LogKind.Warn);
                break;
            }

            // pilha no retainer: HQ primeiro (melhora a qualidade), depois NQ
            InventoryType type = InventoryType.RetainerPage1; int slot = -1; int qty = 0;
            var types = crystal ? new[] { InventoryType.RetainerCrystals } : StockTracker.RetainerPages;
            foreach (var wantHq in crystal ? new[] { false } : new[] { true, false })
            {
                foreach (var t in types)
                {
                    var c = im->GetInventoryContainer(t);
                    if (c == null || !c->IsLoaded) continue;
                    for (int i = 0; i < c->Size && slot < 0; i++)
                    {
                        var s = c->GetInventorySlot(i);
                        if (s == null || s->ItemId == 0 || s->GetBaseItemId() != id) continue;
                        if (wantHq && !s->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality)) continue;
                        type = t; slot = i; qty = s->Quantity;
                    }
                    if (slot >= 0) break;
                }
                if (slot >= 0) break;
            }
            if (slot < 0) { skipHere.Add(id); continue; }

            var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
            if (movingId != id) ctxTries = 0;
            AgentInventoryContext.Instance()->OpenForItemSlot(type, slot, 0, agent->GetAddonId());
            movingId = id; wStackQty = qty; invBefore = StockTracker.InInventory(id); expected = Math.Min(left, qty);
            moveT0 = rT0 = now; rs = RSub.WaitContext; wait = now.AddSeconds(0.1);
            return;
        }
        rs = RSub.CloseInv; wait = Fast(0.15);
    }

    // escolhe "Retrieve Quantity" (quantidade exata) ou "Retrieve All" (pilha inteira) no menu de contexto
    void ContextStep(DateTime now)
    {
        var menu = Game.ReadyAddon("ContextMenu");
        if (menu == null)
        {
            if (now - rT0 > TimeSpan.FromSeconds(2))
            {
                // o menu não abriu (clique rápido demais?): tenta de novo antes de desistir deste item aqui
                if (++ctxTries >= 3) skipHere.Add(movingId);
                rs = RSub.Withdraw; wait = now.AddSeconds(0.3);
            }
            else wait = now.AddSeconds(0.05);
            return;
        }
        var labels = new List<string>();
        var ctx = AgentInventoryContext.Instance();
        foreach (var v in ctx->EventParams)
            if (v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)
                labels.Add(v.String.HasValue ? Dalamud.Game.Text.SeStringHandling.SeString.Parse(v.String.Value).TextValue : "");
        int idxAll = labels.FindIndex(l => l == Game.AddonText(98));
        int idxQty = labels.FindIndex(l => l == Game.AddonText(773));
        long left = NeedLeft(movingId);
        bool crystal = GameData.IsCrystal(movingId);

        int idx;
        // cristais: o menu só tem "Retrieve" (o mesmo texto do Retrieve All), e ele abre a janela de quantidade (igual ao Artisan)
        if (crystal && idxAll >= 0) { idx = idxAll; expected = Math.Min(Math.Min(left, wStackQty), cfg.CrystalCap - invBefore); wByQuantity = true; }
        else if (wStackQty <= left && idxAll >= 0) { idx = idxAll; expected = wStackQty; wByQuantity = false; }
        else if (idxQty >= 0 && wStackQty > 1) { idx = idxQty; expected = Math.Min(left, wStackQty); wByQuantity = true; }
        else if (idxAll >= 0 && (!crystal || invBefore + wStackQty <= cfg.CrystalCap)) { idx = idxAll; expected = wStackQty; wByQuantity = false; }
        else
        {
            menu->Close(true);
            Note(T($"Cannot withdraw only part of {data.Name(movingId)} here.", $"Não dá para retirar só parte de {data.Name(movingId)} aqui."), LogKind.Warn);
            skipHere.Add(movingId); rs = RSub.Withdraw; wait = now.AddSeconds(0.2);
            return;
        }
        Game.Fire(menu, true, 0, idx, 0, 0, 0);
        numSeen = numFired = DateTime.MinValue; numTries = 0;
        rT0 = now; rs = wByQuantity ? RSub.WaitNumeric : RSub.WaitWithdraw; wait = now.AddSeconds(0.1);
    }

    // simulação: só conta o que faria
    void DryBell()
    {
        foreach (var id in depositIds) if (DepositLeft(id) > 0) Note(T("would store ", "guardaria ") + $"{DepositLeft(id):N0}x {data.Name(id)}.");
        foreach (var id in need.Keys) if (NeedLeft(id) > 0) Note(T("would withdraw ", "retiraria ") + $"{NeedLeft(id):N0}x {data.Name(id)}.");
        if (PullMode) EndPull();
        else if (FinalSession) Finish(); else BeginCraft();
    }
}
