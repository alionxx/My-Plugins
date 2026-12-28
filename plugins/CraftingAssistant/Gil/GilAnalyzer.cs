using CraftingAssistant.Buying;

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
/// <summary>Uma parte da nota: de 0 a 1 em cada critério.</summary>
public sealed record SafetyPart(string Name, double Value, string Tip);

public sealed record Reason(bool Good, string Text);

/// <summary>Tudo o que a análise precisa, já buscado.</summary>
public sealed class GilInput
{
    public int Qty { get; init; }
    public bool Hq { get; init; }
    /// <summary>Custo dos materiais que viram produto, com a taxa do comprador.</summary>
    public long Cost { get; init; }
    /// <summary>Gil que sai do bolso na compra: Cost + sobras das pilhas compradas inteiras (null = sem sobra).</summary>
    public long? Invested { get; init; }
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
    public long Invested => Math.Max(In.Cost, In.Invested ?? 0);
    /// <summary>Gil em material que sobra e serve para a próxima compra.</summary>
    public long Leftover => Invested - In.Cost;
    public double Roi { get; set; }                // lucro provável / custo
    public long BreakEven { get; set; }            // preço por unidade em que você empata
    public double Cushion { get; set; }            // quanto o preço pode cair antes do prejuízo

    // renda contínua: fazer, vender e repor sempre
    /// <summary>A sua parte das vendas: a procura do mundo dividida por igual entre você e quem vende perto do seu preço.</summary>
    public double YourPerDay { get; set; }
    public double UnitCost => (double)In.Cost / Math.Max(1, In.Qty);
    public double UnitProfit { get; set; }         // pelo preço provável
    public double UnitProfitNow { get; set; }      // pelo menor preço de agora
    public double GilPerDay { get; set; }          // UnitProfit * YourPerDay
    public double? DaysToRecover { get; set; }     // até as vendas cobrirem o que foi investido (null = não cobrem)

    // nota
    public int Safety { get; set; }
    public SafetyLevel Level => Safety >= 75 ? SafetyLevel.High : Safety >= 55 ? SafetyLevel.Medium : Safety >= 35 ? SafetyLevel.Low : SafetyLevel.VeryLow;
    public Verdict Verdict { get; set; }
    public List<Reason> Reasons { get; } = new();
    /// <summary>De onde vem a nota de segurança.</summary>
    public List<SafetyPart> Parts { get; } = new();
    /// <summary>As vendas dos últimos 30 dias usadas na conta (sem as absurdas).</summary>
    public List<Sale> Sales { get; set; } = new();

    public SalesWindow Window(int days) => Windows.First(w => w.Days == days);
}

/// <summary>
/// Decide se vale a pena craftar um item para vender. Não acessa o jogo nem a internet: só faz as contas.
/// A regra geral é ser conservador: na dúvida, usa o preço menor, a demanda menor e o prazo maior.
/// </summary>
public static class GilAnalyzer
{
    const double Tax = MarketTax.Percent / 100.0;
    public static readonly int[] Days = { 1, 3, 5, 7, 30 };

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
        r.Sales = sales;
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
        r.ProfitNow = MarketTax.AfterSale(r.ListPrice * qty) - x.Cost;
        r.ProfitExpected = MarketTax.AfterSale(r.ExpectedPrice * qty) - x.Cost;
        r.Roi = x.Cost > 0 ? (double)r.ProfitExpected / x.Cost : r.ProfitExpected > 0 ? 10 : 0;
        r.BreakEven = (long)Math.Ceiling(x.Cost / (qty * (1 - Tax)));
        r.Cushion = r.ExpectedPrice > 0 ? 1 - (double)r.BreakEven / r.ExpectedPrice : 0;

        // ---------- renda contínua ----------
        r.YourPerDay = r.UnitsPerDay / (1 + r.CompetingSellers);
        r.UnitProfitNow = (double)r.ProfitNow / qty;
        r.UnitProfit = (double)r.ProfitExpected / qty;
        r.GilPerDay = r.UnitProfit * r.YourPerDay;
        var net = r.ExpectedPrice * (1 - Tax);
        if (r.YourPerDay > 0 && r.ProfitExpected >= 0 && net > 0) r.DaysToRecover = (r.MyUnits + r.Invested / net) / r.YourPerDay;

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
        double margin = Ramp(r.Cushion, 0, 0.40), speed = v > 0 ? Ramp(Math.Log(Math.Clamp(1 / r.YourPerDay, 1, 14)), Math.Log(14), 0) : 0,
               rivals = Ramp(supplyDays, 10, 1), steady = Ramp(cv, 0.60, 0.10), rising = Ramp(trend, 0.75, 1);
        double score = 35 * margin + 25 * speed + 15 * rivals + 15 * steady + 10 * rising;
        r.Parts.Add(new(T("Margin", "Margem"), margin, T($"The price can drop {Math.Max(0, r.Cushion):P0} before you lose gil. Weight: 35.", $"O preço pode cair {Math.Max(0, r.Cushion):P0} antes de dar prejuízo. Peso: 35.")));
        r.Parts.Add(new(T("Demand", "Procura"), speed, T($"The world buys about {v:0.#} per day and you sell about {r.YourPerDay:0.#}. Weight: 25.", $"O mundo compra cerca de {v:0.#} por dia e você vende cerca de {r.YourPerDay:0.#}. Peso: 25.")));
        r.Parts.Add(new(T("Free space", "Espaço"), rivals, T($"{r.CompetingUnits:N0} units from {r.CompetingSellers} seller(s) near your price. Weight: 15.", $"{r.CompetingUnits:N0} unidades de {r.CompetingSellers} vendedor(es) perto do seu preço. Peso: 15.")));
        r.Parts.Add(new(T("Stability", "Estabilidade"), steady, T("How little the price changes from one sale to the next. Weight: 15.", "Quanto o preço se mantém de uma venda para a outra. Peso: 15.")));
        r.Parts.Add(new(T("Trend", "Tendência"), rising, T("The last 3 days compared with the week. Weight: 10.", "Os últimos 3 dias comparados com a semana. Peso: 10.")));
        // poucos dados ou prejuízo limitam a nota, por melhor que o resto pareça
        if (thinWeek) score = Math.Min(score, 45);
        if (w30.Sales < 3) score = Math.Min(score, 15);
        if (r.YourPerDay < 1 / 14.0) score = Math.Min(score, 30); else if (r.YourPerDay < 1 / 7.0) score = Math.Min(score, 50);
        if (supplyDays > 30) score = Math.Min(score, 30); else if (supplyDays > 14) score = Math.Min(score, 50);   // mercado lotado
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

        if (w30.Sales == 0) Con(T("No sales in the last 30 days.", "Nenhuma venda nos últimos 30 dias."));
        else if (thinWeek) Con(T($"Few sales: {w7.Sales} in the last 7 days, {w30.Sales} in 30.", $"Poucas vendas: {w7.Sales} nos últimos 7 dias, {w30.Sales} em 30."));
        else if (v >= 1) Pro(T($"Constant demand: the world buys about {v:0.#} per day.", $"Procura constante: o mundo compra cerca de {v:0.#} por dia."));
        else if (v < 1 / 3.0) Con(T($"Slow seller: the world buys about {v:0.#} per day.", $"Vende devagar: o mundo compra cerca de {v:0.#} por dia."));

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
        if (age > TimeSpan.FromHours(24)) Con(T($"Old data: updated {(int)age.TotalHours} h ago. Open the item on the Market Board to refresh it.", $"Dados antigos: atualizados há {(int)age.TotalHours} h. Abra o item no Market Board para atualizar."));

        // ---------- veredito ----------
        r.Verdict = !x.CostComplete || w30.Sales < 3 ? Verdict.Unknown
            : r.ProfitExpected <= 0 ? Verdict.Bad
            : r.Safety >= 65 && r.Roi >= 0.15 && r.YourPerDay >= 0.3 ? Verdict.Good
            : r.Safety >= 40 && r.Roi >= 0.05 ? Verdict.Caution
            : Verdict.Risky;
    }
}
