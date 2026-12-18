namespace TeamcraftBuyer;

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

    // Ofertas vistas AO VIVO no Market Board (mundo, item) substituem as do Universalis para aquele mundo:
    // o que o jogo mostrou é mais confiável que o dado colaborativo (que pode estar velho).
    public static Dictionary<uint, List<Listing>> ApplyLive(Dictionary<uint, List<Listing>> offers,
        IReadOnlyDictionary<(string World, uint Item), List<Listing>>? live)
    {
        if (live == null || live.Count == 0) return offers;
        var result = new Dictionary<uint, List<Listing>>();
        foreach (var (id, list) in offers)
        {
            var seen = live.Where(kv => kv.Key.Item == id).ToList();
            if (seen.Count == 0) { result[id] = list; continue; }
            var worlds = seen.Select(kv => kv.Key.World).ToHashSet();
            result[id] = list.Where(l => !worlds.Contains(l.World))
                .Concat(seen.SelectMany(kv => kv.Value)).OrderBy(l => l.Price).ToList();
        }
        return result;
    }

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
                long mbCost = mb?.cost ?? long.MaxValue;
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
            if (scoped[n.Id].Count == 0) return "sem ofertas no escopo";
            if (best == null || !best.Ok)
                return $"estoque insuficiente ({scoped[n.Id].Sum(x => x.Qty)} disponíveis)";
            return $"gasto extra {best.Extra:N0} (excesso de pilhas) acima do limite {overspendFor(n.Id):N0}";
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
            foreach (var p in st.Picks) { buys.Add(new Buy(n, p)); total += p.Price * p.Qty; }
        }

        var stops = buys.GroupBy(b => b.Offer.World)
            .Select(g => new RouteStop(g.Key, worldDc[g.Key],
                g.OrderBy(b => b.Item.Name).ThenBy(b => b.Offer.Price).ToList()))
            .OrderBy(s => s.World == homeWorld ? 0 : s.Dc == homeDc ? 1 : 2)
            .ThenBy(s => s.Dc).ThenBy(s => s.World).ToList();

        return new PlanResult(stops, refPrice, skipped, total) { Vendor = vendorBuys };
    }
}
