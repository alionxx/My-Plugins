using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
namespace CraftingAssistant.Buying;

public static class Universalis
{
    static readonly HttpClient Http = CreateClient();
    public static Dictionary<string, string> WorldDc = new();
    public static Dictionary<string, string> DcRegion = new();

    // cache curto: recalcular a rota logo depois nao repete as mesmas consultas
    // (o Gil Making consulta em paralelo; Depth = quantas ofertas foram pedidas)
    static readonly ConcurrentDictionary<(string Scope, uint Id), (DateTime At, int Depth, List<Listing> L)> Cache = new();
    static readonly ConcurrentDictionary<(string World, bool Region, uint Id), (DateTime At, Gil.PriceSummary P)> SummaryCache = new();
    static readonly TimeSpan SummaryTtl = TimeSpan.FromMinutes(30);
    static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(90);

    static HttpClient CreateClient()
    {
        var c = new HttpClient { BaseAddress = new Uri("https://universalis.app/"), Timeout = TimeSpan.FromSeconds(45) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CraftingAssistant/0.1 (Dalamud plugin)");
        return c;
    }

    // GET com tentativas: 5xx (504 Gateway Timeout), 429 e timeouts sao repetidos com espera crescente (1s, 2s, 4s).
    static async Task<string> GetWithRetry(string url)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var resp = await Http.GetAsync(url);
                if (resp.IsSuccessStatusCode) return await resp.Content.ReadAsStringAsync();
                last = new HttpRequestException($"HTTP {(int)resp.StatusCode} ({resp.StatusCode})");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { last = e; }
            if (attempt < 3)
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500)));
        }
        throw new HttpRequestException(Loc.T("Universalis não respondeu após 4 tentativas: ") + last?.Message);
    }

    public static async Task LoadMeta()
    {
        if (WorldDc.Count > 0) return;
        using var ws = JsonDocument.Parse(await GetWithRetry("api/v2/worlds"));
        var idName = ws.RootElement.EnumerateArray()
            .ToDictionary(e => e.GetProperty("id").GetInt32(), e => e.GetProperty("name").GetString()!);
        using var dcs = JsonDocument.Parse(await GetWithRetry("api/v2/data-centers"));
        var wdc = new Dictionary<string, string>(); var dcr = new Dictionary<string, string>();
        foreach (var dc in dcs.RootElement.EnumerateArray())
        {
            var name = dc.GetProperty("name").GetString()!;
            dcr[name] = dc.GetProperty("region").GetString()!;
            foreach (var id in dc.GetProperty("worlds").EnumerateArray())
                if (idName.TryGetValue(id.GetInt32(), out var wn)) wdc[wn] = name;
        }
        DcRegion = dcr; WorldDc = wdc;
    }

    // Todas as ofertas (preco, quantidade, mundo) por item, ordenadas por preco.
    public static async Task<Dictionary<uint, List<Listing>>> Fetch(string scope, List<Need> needs, bool fresh = false)
    {
        await LoadMeta();
        var result = new Dictionary<uint, List<Listing>>();
        var todo = new List<Need>();
        foreach (var n in needs)
        {
            if (!fresh && Cache.TryGetValue((scope, n.Id), out var c) && DateTime.UtcNow - c.At < CacheTtl && c.Depth >= Depth(n)) result[n.Id] = c.L;
            else todo.Add(n);
        }
        // lotes pequenos: respostas menores => bem menos chance de estourar o tempo do servidor
        foreach (var chunk in todo.Chunk(10))
            await FetchChunk(scope, chunk.ToList(), result);
        return result;
    }

    /// <summary>Ofertas e vendas (até 30 dias) de um item no mundo, para a aba Gil Making. Sem cache: a análise pede dados de agora.</summary>
    public static async Task<Gil.MarketData> Market(string world, uint id)
    {
        var now = GetWithRetry($"api/v2/{Uri.EscapeDataString(world)}/{id}?listings=100&entries=0");
        var past = GetWithRetry($"api/v2/history/{Uri.EscapeDataString(world)}/{id}?entriesWithin={30 * 86400}&entriesToReturn=5000");
        using var cur = JsonDocument.Parse(await now);
        using var his = JsonDocument.Parse(await past);
        static bool Mannequin(JsonElement e) => e.TryGetProperty("onMannequin", out var m) && m.ValueKind == JsonValueKind.True;
        var offers = cur.RootElement.GetProperty("listings").EnumerateArray().Where(l => !Mannequin(l))
            .Select(l => new Gil.MarketOffer(l.GetProperty("pricePerUnit").GetInt64(), l.GetProperty("quantity").GetInt32(), l.GetProperty("hq").GetBoolean(),
                l.GetProperty("retainerName").GetString() ?? "")).ToList();
        var sales = his.RootElement.GetProperty("entries").EnumerateArray().Where(s => !Mannequin(s))
            .Select(s => new Gil.Sale(s.GetProperty("pricePerUnit").GetInt64(), s.GetProperty("quantity").GetInt32(), s.GetProperty("hq").GetBoolean(),
                DateTimeOffset.FromUnixTimeSeconds(s.GetProperty("timestamp").GetInt64()).UtcDateTime)).ToList();
        var updated = DateTimeOffset.FromUnixTimeMilliseconds(cur.RootElement.GetProperty("lastUploadTime").GetInt64()).UtcDateTime;
        return new Gil.MarketData(offers, sales, updated);
    }

    /// <summary>Preços e procura resumidos de muitos itens de uma vez, para o caçador. Guardados por 30 minutos.</summary>
    public static async Task<Dictionary<uint, Gil.PriceSummary>> Summaries(string world, List<uint> ids, bool region, Action<float> progress, CancellationToken stop)
    {
        var now = DateTime.UtcNow;
        var result = new ConcurrentDictionary<uint, Gil.PriceSummary>();
        var todo = new List<uint>();
        foreach (var id in ids)
            if (SummaryCache.TryGetValue((world, region, id), out var c) && now - c.At < SummaryTtl) result[id] = c.P; else todo.Add(id);
        var chunks = todo.Chunk(100).ToList();   // máximo por consulta
        int done = 0;
        await Parallel.ForEachAsync(chunks, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stop }, async (chunk, _) =>
        {
            using var doc = JsonDocument.Parse(await GetWithRetry($"api/v2/aggregated/{Uri.EscapeDataString(world)}/{string.Join(",", chunk)}"));
            foreach (var e in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                var p = new Gil.PriceSummary(Side(e.GetProperty("nq"), region), Side(e.GetProperty("hq"), region));
                var id = e.GetProperty("itemId").GetUInt32();
                result[id] = p; SummaryCache[(world, region, id)] = (DateTime.UtcNow, p);
            }
            progress((float)Interlocked.Increment(ref done) / chunks.Count);
        });
        return new(result);
    }

    static Gil.PriceSide Side(JsonElement e, bool region)
    {
        double? Get(string group, string scope, string field) =>
            e.TryGetProperty(group, out var g) && g.TryGetProperty(scope, out var s) && s.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        var near = region ? "region" : "dc";
        return new Gil.PriceSide(Get("minListing", "world", "price"), Get("averageSalePrice", "world", "price"), Get("dailySaleVelocity", "world", "quantity") ?? 0,
            Get("minListing", near, "price"), Get("averageSalePrice", near, "price"));
    }

    /// <summary>Ofertas de um item no escopo; 'hq' filtra só HQ.</summary>
    public static async Task<List<Listing>> Offers(string scope, uint id, bool hq)
    {
        using var doc = JsonDocument.Parse(await GetWithRetry($"api/v2/{scope}/{id}?listings=100&entries=0{(hq ? "&hq=1" : "")}"));
        return doc.RootElement.GetProperty("listings").EnumerateArray().Select(l =>
        {
            var w = l.GetProperty("worldName").GetString()!;
            return new Listing(w, WorldDc.GetValueOrDefault(w, "?"), l.GetProperty("pricePerUnit").GetInt64(), l.GetProperty("quantity").GetInt32());
        }).OrderBy(l => l.Price).ToList();
    }

    static int Depth(Need n) => n.Qty >= 200 ? 300 : 100;   // pedidos grandes precisam de mais ofertas

    static async Task FetchChunk(string scope, List<Need> chunk, Dictionary<uint, List<Listing>> result)
    {
        int listings = chunk.Max(Depth);
        var ids = string.Join(",", chunk.Select(n => n.Id));
        string json;
        try { json = await GetWithRetry($"api/v2/{scope}/{ids}?listings={listings}&entries=0"); }
        catch (HttpRequestException) when (chunk.Count > 1)
        {
            // lote falhou: divide ao meio e tenta de novo (pode ser so um item pesado)
            int half = chunk.Count / 2;
            await FetchChunk(scope, chunk.Take(half).ToList(), result);
            await FetchChunk(scope, chunk.Skip(half).ToList(), result);
            return;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var map = new Dictionary<uint, JsonElement>();
        if (root.TryGetProperty("items", out var items))
            foreach (var p in items.EnumerateObject()) map[uint.Parse(p.Name)] = p.Value.Clone();
        else map[chunk[0].Id] = root.Clone();

        foreach (var n in chunk)
        {
            if (!map.TryGetValue(n.Id, out var el) || !el.TryGetProperty("listings", out var ls)) continue;
            var list = ls.EnumerateArray()
                .Select(l =>
                {
                    var w = l.GetProperty("worldName").GetString()!;
                    return new Listing(w, WorldDc.GetValueOrDefault(w, "?"),
                        l.GetProperty("pricePerUnit").GetInt64(), l.GetProperty("quantity").GetInt32());
                })
                .OrderBy(x => x.Price).ToList();
            result[n.Id] = list;
            Cache[(scope, n.Id)] = (DateTime.UtcNow, listings, list);
        }
    }
}
