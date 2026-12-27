namespace CraftingAssistant.Buying;

public static class Planner
{
    // Menor custo total para obter >= need unidades escolhendo ofertas INTEIRAS (cada clique compra a pilha).
    public static (long cost, List<int> idx)? Cheapest(List<Listing> L, int need)
    {
        if (need <= 0) return (0, new List<int>());
        int n = L.Count;
        var dp = new long[need + 1];
        Array.Fill(dp, long.MaxValue); dp[0] = 0;
        var par = new int[n][];
        for (int li = 0; li < n; li++)
        {
            par[li] = new int[need + 1];
            Array.Fill(par[li], -1);
            int q = L[li].Qty; if (q <= 0) continue;
            long c = L[li].Price * q;
            for (int u = need; u >= 0; u--)
            {
                if (dp[u] == long.MaxValue) continue;
                int nu = Math.Min(need, u + q);
                if (nu == u) continue;
                long v = dp[u] + c;
                if (v < dp[nu]) { dp[nu] = v; par[li][nu] = u; }
            }
        }
        if (dp[need] == long.MaxValue) return null;
        var picks = new List<int>(); int cur = need;
        for (int li = n - 1; li >= 0; li--)
            if (par[li][cur] != -1) { picks.Add(li); cur = par[li][cur]; }
        picks.Reverse();
        return (dp[need], picks);
    }

    // Custo IDEAL de obter exatamente 'need' unidades: pilhas podem ser divididas (da mais barata para a mais cara).
    // Serve de referencia: "gasto extra" = quanto a combinacao real custa a mais que esse ideal,
    // ou seja, so o excesso causado por comprar pilhas inteiras (e NAO a diferenca de preco entre ofertas).
    public static long FracCost(IEnumerable<Listing> listings, int need)
    {
        long cost = 0; int left = need;
        foreach (var l in listings.OrderBy(x => x.Price))
        {
            if (left <= 0) break;
            int take = Math.Min(left, l.Qty);
            cost += take * l.Price; left -= take;
        }
        return cost;
    }

    sealed class Sol { public long Cost; public long Extra; public List<Listing> Picks = new(); public bool Ok; }

    // Antes de comecar a rota de cristais: simula o inventário parada a parada e marca onde ele enche
    // (nesses pontos o plugin volta ao sino do mundo de origem e deposita nos retainers).
    public static List<DepositPoint> PlanDeposits(List<RouteStop> stops, Func<uint, int> inventoryNow, int cap)
    {
        var inv = new Dictionary<uint, int>();
        var result = new List<DepositPoint>();
        for (int s = 0; s < stops.Count; s++)
            foreach (var g in stops[s].Buys.GroupBy(b => b.Item.Id))
                foreach (var b in g.OrderBy(b => b.Offer.Price))
                {
                    if (!inv.ContainsKey(b.Item.Id)) inv[b.Item.Id] = inventoryNow(b.Item.Id);
                    if (inv[b.Item.Id] + b.Offer.Qty > cap)
                    {
                        if (!result.Contains(new DepositPoint(s, b.Item.Id))) result.Add(new DepositPoint(s, b.Item.Id));
                        foreach (var k in inv.Keys.ToList()) inv[k] = 0;     // o depósito leva todos os cristais da rota
                    }
                    inv[b.Item.Id] += b.Offer.Qty;
                }
        return result;
    }

    // Compra em NPC: quantas idas ao retainer são necessárias e quantas pilhas são movidas ao todo.
    // free = espaços vazios; held = espaços já ocupados por itens que serão depositados;
    // Partial = unidades que ainda cabem em pilhas incompletas do item.
    public static (int Trips, int Stacks) VendorTrips(int free, int held, IEnumerable<(int Units, int Stack, int Partial)> items)
    {
        int cap = free + held, trips = 0, stacks = 0;
        if (cap <= 0) return (0, 0);
        foreach (var (units, stack, partial) in items)
        {
            int slots = (Math.Max(0, units - partial) + stack - 1) / stack;
            while (slots > free)
            {
                slots -= free; stacks += held + free; trips++;
                free = cap; held = 0;
            }
            free -= slots; held += slots;
        }
        return (trips, stacks);
    }

    // Depósito de cristais: quais retainers abrir, e em que ordem, para guardar tudo abrindo o MENOR número deles.
    // retainers[i] = cristais que o retainer na posição i da lista do sino tem (null = nunca aberto, sem dados);
    // move = cristais a depositar. Um tipo pode ser dividido: cada retainer aberto é enchido até o limite (cap)
    // e o resto vai para o próximo; por isso basta que a soma do espaço livre dos escolhidos cubra cada tipo.
    // Os retainers sem dados e os que sobrarem vêm depois, como reserva caso os dados estejam desatualizados.
    public static List<int> RetainerOrder(IReadOnlyList<IReadOnlyDictionary<uint, int>?> retainers, IReadOnlyDictionary<uint, int> move, int cap)
    {
        var types = move.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
        var known = Enumerable.Range(0, retainers.Count).Where(i => retainers[i] != null).ToList();
        int Room(int i, uint id) => Math.Max(0, cap - retainers[i]!.GetValueOrDefault(id));
        // quanto de cada tipo dá para guardar nos conhecidos (pode ser menos que o total, se não houver espaço)
        var goal = types.ToDictionary(id => id, id => Math.Min(move[id], known.Sum(i => Room(i, id))));

        // menor conjunto de retainers conhecidos cujo espaço somado guarda tudo isso (até 10 retainers: 1024 combinações);
        // no empate, o de mais espaço livre
        List<int> best = new();
        if (goal.Values.Any(v => v > 0) && known.Count <= 16)
        {
            int bestMask = 0, bestSize = int.MaxValue; long bestRoom = -1;
            for (int mask = 1; mask < 1 << known.Count; mask++)
            {
                int size = System.Numerics.BitOperations.PopCount((uint)mask);
                if (size > bestSize) continue;
                var set = known.Where((_, b) => (mask >> b & 1) != 0).ToList();
                if (!types.All(id => set.Sum(i => Room(i, id)) >= goal[id])) continue;
                long room = types.Sum(id => (long)set.Sum(i => Room(i, id)));
                if (size < bestSize || room > bestRoom) { bestMask = mask; bestSize = size; bestRoom = room; }
            }
            // abre primeiro os de mais espaço: enche cada um até o limite antes de passar ao próximo
            best = known.Where((_, b) => (bestMask >> b & 1) != 0)
                .OrderByDescending(i => types.Sum(id => Math.Min(Room(i, id), move[id]))).ToList();
        }
        // primeiro os escolhidos; depois os sem dados (podem ter espaço para o resto); por fim os demais
        var unknown = Enumerable.Range(0, retainers.Count).Where(i => retainers[i] == null);
        return best.Concat(unknown).Concat(known.Except(best)).ToList();
    }

    // Monta a rota. ORDEM: 0) separa o que sai mais barato no vendedor NPC; 1) escolhe ofertas e servidores so pelo CUSTO;
    // 2) so DEPOIS aplica o limite de gasto extra.
    public static PlanResult Build(List<Need> needsIn, Dictionary<uint, List<Listing>> offers,
        string homeDc, string homeWorld, bool cross, long worldPenalty, long dcPenalty,
        Func<uint, long> overspendFor, Func<uint, VendorOffer?>? vendorFor = null)
    {
        const long BIG = 1_000_000_000_000L;
        var needs = needsIn.GroupBy(n => n.Id)
            .Select(g => new Need(g.Key, g.First().Name, g.Sum(x => x.Qty))).ToList();

        var scoped = new Dictionary<uint, List<Listing>>();
        foreach (var n in needs)
            scoped[n.Id] = offers.TryGetValue(n.Id, out var l)
                ? (cross ? l : l.Where(x => x.Dc == homeDc).ToList()) : new List<Listing>();

        // 0) vendedor NPC: se o preço fixo dele cobre a quantidade por menos (ou igual) que o Market Board, compra nele
        var vendorBuys = new List<VendorBuy>();
        if (vendorFor != null)
            foreach (var n in needs.ToList())
            {
                var v = vendorFor(n.Id);
                if (v == null) continue;
                var mb = Cheapest(scoped[n.Id].OrderBy(x => x.Price).ToList(), n.Qty);
                long mbCost = mb is { } m ? MarketTax.WithBuyerTax(m.cost) : long.MaxValue;
                if (v.Price * n.Qty <= mbCost) { vendorBuys.Add(new VendorBuy(n, v, mbCost)); needs.Remove(n); }
            }

        var refPrice = new Dictionary<uint, long>();
        foreach (var kv in scoped) if (kv.Value.Count > 0) refPrice[kv.Key] = kv.Value.Min(x => x.Price);

        var worldDc = scoped.Values.SelectMany(v => v).GroupBy(x => x.World)
            .ToDictionary(g => g.Key, g => g.First().Dc);
        var allWorlds = new HashSet<string>(worldDc.Keys);
        var active = new HashSet<string>(allWorlds);

        // melhor combinacao do item usando so os mundos 'act' (SEM olhar o limite de gasto extra)
        Sol Solve(Need n, HashSet<string> act)
        {
            var bad = new Sol { Cost = BIG, Ok = false };
            var cand = scoped[n.Id].Where(x => act.Contains(x.World)).OrderBy(x => x.Price).ToList();
            if (cand.Count == 0) return bad;
            var r = Cheapest(cand, n.Qty);
            if (r == null) return bad;
            long extra = Math.Max(0, r.Value.cost - FracCost(cand, n.Qty));
            return new Sol { Cost = r.Value.cost, Extra = extra, Ok = true, Picks = r.Value.idx.Select(i => cand[i]).ToList() };
        }

        var state = needs.ToDictionary(n => n.Id, n => Solve(n, active));

        // 1) rota: remove servidores (ou DCs inteiros) cuja economia nao paga a viagem
        while (true)
        {
            var used = state.Values.SelectMany(s => s.Picks).Select(p => p.World).ToHashSet();
            var cands = new List<(HashSet<string> rm, long pen)>();
            foreach (var wld in active.Where(x => x != homeWorld))
            {
                bool foreign = worldDc[wld] != homeDc;
                bool onlyOne = foreign && used.Contains(wld) && used.Count(u => worldDc[u] == worldDc[wld]) == 1;
                cands.Add((new HashSet<string> { wld }, worldPenalty + (onlyOne ? dcPenalty : 0)));
            }
            foreach (var dc in active.Where(x => x != homeWorld && worldDc[x] != homeDc).Select(x => worldDc[x]).Distinct().ToList())
            {
                var ws = active.Where(x => worldDc[x] == dc && x != homeWorld).ToHashSet();
                if (ws.Count > 1) cands.Add((ws, dcPenalty + worldPenalty * ws.Count(used.Contains)));
            }

            HashSet<string>? bestRm = null; Dictionary<uint, Sol>? bestUpd = null; long bestScore = long.MaxValue;
            foreach (var (rm, pen) in cands)
            {
                var trial = new HashSet<string>(active); trial.ExceptWith(rm);
                long inc = 0; var upd = new Dictionary<uint, Sol>();
                foreach (var n in needs)
                {
                    var st = state[n.Id];
                    if (!st.Picks.Any(p => rm.Contains(p.World))) continue;
                    var ns = Solve(n, trial);
                    upd[n.Id] = ns; inc += ns.Cost - st.Cost;
                }
                long score = inc - pen;
                if (inc < pen && score < bestScore) { bestScore = score; bestRm = rm; bestUpd = upd; }
            }
            if (bestRm == null) break;
            active.ExceptWith(bestRm);
            foreach (var kv in bestUpd!) state[kv.Key] = kv.Value;
        }

        // 2) limite de gasto extra: aplicado SO DEPOIS da rota escolhida.
        //    Se a combinacao da rota passa do limite, tenta outra forma usando todos os servidores; se nada couber, pula o item.
        string Reason(Need n, Sol? best)
        {
            if (scoped[n.Id].Count == 0) return Loc.T("sem ofertas no escopo");
            if (best == null || !best.Ok)
                return Loc.F("estoque insuficiente ({0} disponíveis)", scoped[n.Id].Sum(x => x.Qty));
            return Loc.F("gasto extra {0} (excesso de pilhas) acima do limite {1}", best.Extra.ToString("N0"), overspendFor(n.Id).ToString("N0"));
        }

        var buys = new List<Buy>(); var skipped = new List<(Need, string)>(); long total = 0;
        foreach (var n in needs)
        {
            var st = state[n.Id];
            long limit = overspendFor(n.Id);
            if (st.Ok && st.Extra > limit)
            {
                var alt = Solve(n, allWorlds);
                if (alt.Ok && alt.Extra <= limit) st = alt;
                else { skipped.Add((n, Reason(n, st.Extra <= alt.Extra || !alt.Ok ? st : alt))); continue; }
            }
            else if (!st.Ok) { skipped.Add((n, Reason(n, st))); continue; }
            foreach (var p in st.Picks) { buys.Add(new Buy(n, p)); total += p.Total; }
        }

        var stops = buys.GroupBy(b => b.Offer.World)
            .Select(g => new RouteStop(g.Key, worldDc[g.Key],
                g.OrderBy(b => b.Item.Name).ThenBy(b => b.Offer.Price).ToList()))
            .OrderBy(s => s.World == homeWorld ? 0 : s.Dc == homeDc ? 1 : 2)
            .ThenBy(s => s.Dc).ThenBy(s => s.World).ToList();

        return new PlanResult(stops, refPrice, skipped, total) { Vendor = vendorBuys };
    }
}
