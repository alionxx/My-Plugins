namespace CraftingAssistant.Gil;

/// <summary>Oferta à venda no mundo do jogador.</summary>
public sealed record MarketOffer(long Price, int Qty, bool Hq, string Seller);
/// <summary>Venda que já aconteceu no mundo do jogador.</summary>
public sealed record Sale(long Price, int Qty, bool Hq, DateTime Time);
public sealed record MarketData(List<MarketOffer> Offers, List<Sale> Sales, DateTime Updated);

/// <summary>Vendas dos últimos 'Days' dias. Avg = média por unidade; Median ignora os extremos.</summary>
public sealed record SalesWindow(int Days, int Sales, long Units, double Avg, double Median);

public enum Verdict { Unknown, Bad, Risky, Caution, Good }
public enum SafetyLevel { VeryLow, Low, Medium, High }
public sealed record Reason(bool Good, string Text);

/// <summary>Tudo o que a análise precisa, já buscado.</summary>
public sealed class GilInput
{
    public int Qty { get; init; }
    public bool Hq { get; init; }
    /// <summary>Gil para comprar tudo agora, com a taxa do comprador.</summary>
    public long Cost { get; init; }
    /// <summary>Parte do gasto que vira produto; o resto é sobra das pilhas compradas inteiras (null = não há sobra).</summary>
    public long? UsedCost { get; init; }
    /// <summary>Falso se algum material não está à venda (o custo seria menor que o real).</summary>
    public bool CostComplete { get; init; } = true;
    public required MarketData Market { get; init; }
    /// <summary>Retainers do jogador: as ofertas deles não são concorrência.</summary>
    public IReadOnlySet<string> MyRetainers { get; init; } = new HashSet<string>();
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

public sealed class GilResult
{
    public required GilInput In { get; init; }
    public List<SalesWindow> Windows { get; } = new();
    public int OutliersIgnored { get; set; }

    // mercado
    public long? Lowest { get; set; }              // menor preço dos concorrentes
    public int CompetingUnits { get; set; }        // unidades que disputam a venda com você
    public int CompetingSellers { get; set; }
    public int MyUnits { get; set; }               // o que você já tem à venda
    public double UnitsPerDay { get; set; }

    // venda
    public long ListPrice { get; set; }            // 1 gil abaixo do menor concorrente
    public long ExpectedPrice { get; set; }        // o que o mercado costuma pagar (nunca acima do ListPrice)
    public long ProfitNow { get; set; }
    public long ProfitExpected { get; set; }
    /// <summary>Gil preso em material que sobra.</summary>
    public long Leftover => Math.Max(0, In.Cost - (In.UsedCost ?? In.Cost));
    /// <summary>Lucro provável contando só o material usado (as sobras servem para a próxima vez).</summary>
    public long ProfitUsedOnly => ProfitExpected + Leftover;
    public double Roi { get; set; }                // lucro provável / custo
    public long BreakEven { get; set; }            // preço por unidade em que você empata
    public double Cushion { get; set; }            // quanto o preço pode cair antes do prejuízo

    // tempo (dias)
    public double DaysFast { get; set; }
    public double DaysLikely { get; set; }
    public double DaysSlow { get; set; }
    public double? DaysToRecover { get; set; }     // até a venda cobrir o gasto (null = não cobre)
    public double GilPerDay { get; set; }
    public int SuggestedQty { get; set; }

    // nota
    public int Safety { get; set; }
    public SafetyLevel Level => Safety >= 75 ? SafetyLevel.High : Safety >= 55 ? SafetyLevel.Medium : Safety >= 35 ? SafetyLevel.Low : SafetyLevel.VeryLow;
    public Verdict Verdict { get; set; }
    public List<Reason> Reasons { get; } = new();

    public SalesWindow Window(int days) => Windows.First(w => w.Days == days);
}

/// <summary>
/// Decide se vale a pena craftar um item para vender. Não acessa o jogo nem a internet: só faz as contas.
/// A regra geral é ser conservador: na dúvida, usa o preço menor, a demanda menor e o prazo maior.
/// </summary>
public static class GilAnalyzer
{
    /// <summary>Taxa do Market Board: quem compra paga 5% a mais e quem vende recebe 5% a menos.</summary>
    public const double Tax = 0.05;
    public static readonly int[] Days = { 1, 3, 5, 7, 30 };

    public static long WithBuyerTax(long gil) => (long)Math.Ceiling(gil * (1 + Tax));
    public static long AfterSaleTax(long price, long qty) => (long)Math.Floor(price * qty * (1 - Tax));

    public static GilResult Analyze(GilInput x)
    {
        var r = new GilResult { In = x };
        int qty = Math.Max(1, x.Qty);

        // ---------- vendas ----------
        var sales = x.Market.Sales.Where(s => s.Hq == x.Hq && s.Qty > 0 && s.Price > 0 && x.Now - s.Time <= TimeSpan.FromDays(30)).ToList();
        // vendas muito fora do normal (transferência de gil, erro de digitação) distorceriam a média
        if (sales.Count >= 4)
        {
            // por venda, não por unidade: quem compra uma pilha grande paga menos, e isso é normal
            var sorted = sales.Select(s => s.Price).Order().ToList();
            double high = sorted[sorted.Count * 3 / 4] * 5.0, low4 = sorted[sorted.Count / 4] / 10.0;
            var normal = sales.Where(s => s.Price <= high && s.Price >= low4).ToList();
            r.OutliersIgnored = sales.Count - normal.Count;
            sales = normal;
        }
        foreach (var d in Days)
        {
            var w = sales.Where(s => x.Now - s.Time <= TimeSpan.FromDays(d)).ToList();
            var units = w.Sum(s => (long)s.Qty);
            r.Windows.Add(new SalesWindow(d, w.Count, units, units == 0 ? 0 : w.Sum(s => (double)s.Price * s.Qty) / units, Median(w)));
        }
        SalesWindow w3 = r.Window(3), w7 = r.Window(7), w30 = r.Window(30);
        bool thinWeek = w7.Sales < 5;                       // poucas vendas na semana: olha o mês
        var basis = thinWeek ? w30 : w7;
        r.UnitsPerDay = Velocity(sales, x.Now, thinWeek);

        // ---------- concorrência ----------
        // quem quer NQ também leva HQ se estiver mais barato; quem quer HQ só olha HQ
        var offers = x.Market.Offers.Where(o => o.Qty > 0 && (!x.Hq || o.Hq)).ToList();
        r.MyUnits = offers.Where(o => x.MyRetainers.Contains(o.Seller)).Sum(o => o.Qty);
        offers.RemoveAll(o => x.MyRetainers.Contains(o.Seller));
        r.Lowest = offers.Count == 0 ? null : offers.Min(o => o.Price);

        var reference = basis.Median;
        r.ListPrice = r.Lowest is { } low ? Math.Max(1, low - 1) : (long)reference;
        var expected = (double)r.ListPrice;
        if (reference > 0) expected = Math.Min(expected, reference);
        if (w3.Sales >= 3) expected = Math.Min(expected, w3.Median);
        r.ExpectedPrice = (long)Math.Floor(expected);

        var rivals = offers.Where(o => o.Price <= Math.Max(r.ListPrice, r.ExpectedPrice) * 1.10).ToList();
        r.CompetingUnits = rivals.Sum(o => o.Qty);
        r.CompetingSellers = rivals.Select(o => o.Seller).Distinct().Count();

        // ---------- lucro ----------
        r.ProfitNow = AfterSaleTax(r.ListPrice, qty) - x.Cost;
        r.ProfitExpected = AfterSaleTax(r.ExpectedPrice, qty) - x.Cost;
        r.Roi = x.Cost > 0 ? (double)r.ProfitExpected / x.Cost : r.ProfitExpected > 0 ? 10 : 0;
        r.BreakEven = (long)Math.Ceiling(x.Cost / (qty * (1 - Tax)));
        r.Cushion = r.ExpectedPrice > 0 ? 1 - (double)r.BreakEven / r.ExpectedPrice : 0;

        // ---------- tempo ----------
        // você entra com o menor preço, mas os outros também baixam: no provável, metade da concorrência vende antes
        double queue = r.CompetingUnits + r.MyUnits, v = r.UnitsPerDay;
        if (v > 0)
        {
            r.DaysFast = qty / v;
            r.DaysLikely = (qty + r.MyUnits + r.CompetingUnits / 2.0) / v;
            r.DaysSlow = (qty + queue) / v;
            var net = r.ExpectedPrice * (1 - Tax);
            if (r.ProfitExpected >= 0 && net > 0)
                r.DaysToRecover = x.Cost <= 0 ? 0 : (Math.Min(qty, Math.Ceiling(x.Cost / net)) + r.MyUnits + r.CompetingUnits / 2.0) / v;
            r.GilPerDay = r.ProfitExpected / Math.Max(1, r.DaysLikely);
        }
        // cerca de um terço do que o mundo compra em 3 dias
        r.SuggestedQty = v > 0 ? (int)Math.Clamp(Math.Floor(v), 1, 9999) : 0;

        Score(r, basis, w3, w7, w30, thinWeek, sales);
        return r;
    }

    // unidades por dia; tira a maior venda (um comprador só não é demanda) e segue a queda recente, se houver
    static double Velocity(List<Sale> sales, DateTime now, bool month)
    {
        double Rate(int days)
        {
            var w = sales.Where(s => now - s.Time <= TimeSpan.FromDays(days)).ToList();
            double units = w.Sum(s => (long)s.Qty);
            if (w.Count >= 3) units -= w.Max(s => s.Qty) - units / w.Count;   // troca a maior por uma venda média
            return units / days;
        }
        if (month) return Rate(30);
        double v7 = Rate(7), v3 = Rate(3);
        return Math.Min(v7, (v7 + v3) / 2);
    }

    // mediana por unidade vendida
    static double Median(List<Sale> sales)
    {
        if (sales.Count == 0) return 0;
        long half = (sales.Sum(s => (long)s.Qty) + 1) / 2, seen = 0;
        foreach (var s in sales.OrderBy(s => s.Price)) { seen += s.Qty; if (seen >= half) return s.Price; }
        return 0;
    }

    // 0 no pior valor, 1 no melhor, linear no meio
    static double Ramp(double value, double worst, double best) => Math.Clamp((value - worst) / (best - worst), 0, 1);

    static void Score(GilResult r, SalesWindow basis, SalesWindow w3, SalesWindow w7, SalesWindow w30, bool thinWeek, List<Sale> sales)
    {
        var x = r.In;
        void Pro(string t) => r.Reasons.Add(new(true, t));
        void Con(string t) => r.Reasons.Add(new(false, t));

        double v = r.UnitsPerDay;
        double supplyDays = v > 0 ? r.CompetingUnits / v : 99;
        var recent = sales.Where(s => x.Now - s.Time <= TimeSpan.FromDays(basis.Days)).ToList();
        double units = recent.Sum(s => (long)s.Qty);
        double cv = units > 0 && basis.Avg > 0 ? Math.Sqrt(recent.Sum(s => s.Qty * Math.Pow(s.Price - basis.Avg, 2)) / units) / basis.Avg : 1;
        double trend = w3.Sales >= 3 && w7.Median > 0 && !thinWeek ? w3.Median / w7.Median : 1;

        // ---------- segurança: 0 a 100 ----------
        double score = 35 * Ramp(r.Cushion, 0, 0.40)                                   // folga até o prejuízo
                     + 25 * (v > 0 ? Ramp(Math.Log(Math.Max(1, r.DaysLikely)), Math.Log(14), 0) : 0)   // velocidade
                     + 15 * Ramp(supplyDays, 10, 1)                                    // concorrência
                     + 15 * Ramp(cv, 0.60, 0.10)                                       // preço estável
                     + 10 * Ramp(trend, 0.75, 1);                                      // tendência
        // poucos dados ou prejuízo limitam a nota, por melhor que o resto pareça
        if (thinWeek) score = Math.Min(score, 45);
        if (w30.Sales < 3) score = Math.Min(score, 15);
        if (r.DaysLikely > 30) score = Math.Min(score, 30); else if (r.DaysLikely > 14) score = Math.Min(score, 50);
        var age = x.Now - x.Market.Updated;
        if (age > TimeSpan.FromHours(24)) score = Math.Min(score, 60);
        if (r.ProfitExpected <= 0) score = Math.Min(score, 20);
        if (!x.CostComplete) score = Math.Min(score, 10);
        r.Safety = (int)Math.Round(score);

        // ---------- motivos ----------
        if (!x.CostComplete) Con(T("Some material is not for sale, so the real cost is higher than shown.", "Algum material não está à venda, então o custo real é maior que o mostrado."));
        if (r.ProfitExpected <= 0) Con(T("At the price it usually sells for, you lose gil.", "Pelo preço que costuma vender, você perde gil."));
        else if (r.Cushion >= 0.25) Pro(T($"The price can drop {r.Cushion:P0} before you lose gil.", $"O preço pode cair {r.Cushion:P0} antes de dar prejuízo."));
        else Con(T($"Thin margin: a {r.Cushion:P0} price drop already takes away the profit.", $"Margem apertada: uma queda de {r.Cushion:P0} no preço já acaba com o lucro."));

        if (r.Leftover > 0 && r.ProfitExpected <= 0 && r.ProfitUsedOnly > 0)
            Pro(T($"Counting only what is used, the profit would be {r.ProfitUsedOnly:N0}: the stacks leave {r.Leftover:N0} gil of materials over. A larger quantity may pay off.",
                  $"Contando só o material usado, o lucro seria {r.ProfitUsedOnly:N0}: as pilhas deixam {r.Leftover:N0} gil de sobra. Uma quantidade maior pode compensar."));

        if (w30.Sales == 0) Con(T("No sales in the last 30 days.", "Nenhuma venda nos últimos 30 dias."));
        else if (thinWeek) Con(T($"Few sales: {w7.Sales} in the last 7 days, {w30.Sales} in 30.", $"Poucas vendas: {w7.Sales} nos últimos 7 dias, {w30.Sales} em 30."));
        else if (r.DaysLikely <= 3) Pro(T($"Sells fast: about {v:0.#} per day.", $"Vende rápido: cerca de {v:0.#} por dia."));
        else if (r.DaysLikely > 7) Con(T($"Slow for this quantity: the world buys about {v:0.#} per day.", $"Lento para essa quantidade: o mundo compra cerca de {v:0.#} por dia."));

        if (v > 0 && supplyDays > 5) Con(T($"Crowded: {r.CompetingUnits:N0} units already for sale near your price ({supplyDays:0} days of demand).", $"Muita concorrência: {r.CompetingUnits:N0} unidades já à venda perto do seu preço ({supplyDays:0} dias de procura)."));
        else if (v > 0 && supplyDays <= 1.5) Pro(T("Little competition near your price.", "Pouca concorrência perto do seu preço."));

        if (basis.Sales >= 3)
        {
            if (cv > 0.40) Con(T("The price swings a lot.", "O preço varia muito."));
            else if (cv < 0.15) Pro(T("Stable price.", "Preço estável."));
        }
        if (trend < 0.90) Con(T($"The price is falling: {1 - trend:P0} below the week in the last 3 days.", $"O preço está caindo: {1 - trend:P0} abaixo da semana nos últimos 3 dias."));
        else if (trend > 1.10) Pro(T($"The price is rising: {trend - 1:P0} above the week in the last 3 days.", $"O preço está subindo: {trend - 1:P0} acima da semana nos últimos 3 dias."));

        if (basis.Median > 0 && r.ListPrice > basis.Median * 1.3)
            Con(T("The cheapest offer today is well above what people usually pay. Do not count on that price.", "A oferta mais barata de hoje está bem acima do que costumam pagar. Não conte com esse preço."));
        else if (basis.Median > 0 && r.Lowest is { } l && l < basis.Median * 0.8)
            Con(T("Someone is selling well below the usual price. It may be worth waiting for that offer to go.", "Tem gente vendendo bem abaixo do normal. Pode valer esperar essa oferta sair."));
        if (r.SuggestedQty > 0 && x.Qty > r.SuggestedQty * 3)
            Con(T($"Quantity is high for this world. Try up to {r.SuggestedQty:N0}.", $"Quantidade alta para esse mundo. Tente até {r.SuggestedQty:N0}."));
        if (age > TimeSpan.FromHours(24)) Con(T($"Old data: updated {(int)age.TotalHours} h ago. Open the item on the Market Board to refresh it.", $"Dados antigos: atualizados há {(int)age.TotalHours} h. Abra o item no Market Board para atualizar."));

        // ---------- veredito ----------
        r.Verdict = !x.CostComplete || w30.Sales < 3 ? Verdict.Unknown
            : r.ProfitExpected <= 0 ? Verdict.Bad
            : r.Safety >= 65 && r.Roi >= 0.15 && r.DaysLikely <= 7 ? Verdict.Good
            : r.Safety >= 40 && r.Roi >= 0.05 ? Verdict.Caution
            : Verdict.Risky;
    }
}
