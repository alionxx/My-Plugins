using System.Globalization;
using System.Text;
using CraftingAssistant.Crafting.Automation;
using Newtonsoft.Json;

namespace CraftingAssistant.Timing;

/// <summary>Cada ação que o plugin cronometra. O nome vai para o arquivo de tempos: não renomear.</summary>
public enum Act
{
    Quick, QuickOrder,      // um item em quick synth | abrir e fechar um pedido de até 99
    Craft, CraftOrder,      // um craft normal | abrir e fechar o pedido
    MbHere, MbWorld, MbDc, MbHop,   // chegar ao Market Board: mesmo mundo | outro mundo do DC | outro DC | de um DC de fora para outro
    Search, Buy,            // pesquisar um item até o 1º clique | de uma compra à seguinte
    ShopGo, ShopBuy,        // chegar ao vendedor NPC e abrir a loja | cada compra nele
    BellNear, BellHome, BellWorld, BellDc,   // chegar ao sino e abrir a lista: já ao lado | no mundo de casa | de outro mundo | de outro DC
    Retainer, Move, Take,   // abrir e fechar um retainer | guardar uma pilha | retirar uma pilha
    Deposit,                // depósito no meio da compra: menus dos retainers
}

/// <summary>
/// O caderno de tempos: grava quanto levou cada ação e diz quanto a próxima deve levar.
/// A previsão parte de um valor inicial ("prior") e anda em direção ao que foi medido conforme as medições se acumulam;
/// poucas medições mexem pouco, e uma medição estranha não estraga a média.
/// Arquivo: tempos.jsonl na pasta do plugin, uma ação por linha (nunca nomes de personagem ou retainer).
/// </summary>
public sealed class TimeBook : IDisposable
{
    /// <summary>Uma linha do arquivo. s = duração total; d = quanto disso eram atrasos configurados; p = valor inicial e e = previsão, ambos por unidade.</summary>
    sealed record Entry(DateTime t, string v, string act, uint id, int n, double s, double d, double p, double e, string? x);

    const int Recent = 40;               // só as últimas medições contam: se o jogo ou o Artisan mudar, a previsão acompanha
    const double TrustAll = 3, TrustOne = 2;   // peso do valor inicial, em medições
    const long MaxFile = 4_000_000;      // ao passar disso vira tempos.old.jsonl (~25 mil ações em cada)

    sealed class Series
    {
        readonly Queue<double> last = new();
        public int Count => last.Count;
        public double Mean { get; private set; }
        public void Add(double v)
        {
            last.Enqueue(v);
            if (last.Count > Recent) last.Dequeue();
            var s = last.Order().ToList();
            var cut = s.Count / 10;      // tira os 10% extremos de cada lado
            Mean = s.Skip(cut).Take(s.Count - 2 * cut).Average();
        }
    }

    readonly string path, old;
    readonly string version = typeof(TimeBook).Assembly.GetName().Version?.ToString(3) ?? "";
    readonly Dictionary<Act, Series> ratios = new();                 // medido / valor inicial
    readonly Dictionary<(Act, uint), Series> items = new();          // segundos por unidade de uma receita
    readonly StringBuilder pending = new(); int pendingLines; DateTime lastFlush = DateTime.UtcNow;

    /// <summary>Ações medidas até hoje (as que estão no arquivo).</summary>
    public int Count { get; private set; }

    public TimeBook(string folder)
    {
        path = Path.Combine(folder, "tempos.jsonl"); old = Path.Combine(folder, "tempos.old.jsonl");
        foreach (var f in new[] { old, path })
        {
            if (!File.Exists(f)) continue;
            try
            {
                foreach (var line in File.ReadLines(f))
                    try { if (JsonConvert.DeserializeObject<Entry>(line) is { } e && Enum.TryParse<Act>(e.act, out var act)) Learn(act, e); }
                    catch (JsonException) { }    // linha cortada (o jogo fechou no meio da gravação)
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Crafting Assistant: não consegui ler os tempos gravados"); }
        }
    }

    // ---------- previsão ----------
    /// <summary>Segundos previstos por unidade, sem os atrasos configurados.</summary>
    public double Get(Act act, uint id = 0, double prior = 0)
    {
        if (prior <= 0) prior = Prior(act);
        var all = ratios.GetValueOrDefault(act);
        var guess = prior * (all == null ? 1 : (TrustAll + all.Count * all.Mean) / (TrustAll + all.Count));
        var one = id == 0 ? null : items.GetValueOrDefault((act, id));
        return one == null ? guess : (TrustOne * guess + one.Count * one.Mean) / (TrustOne + one.Count);
    }

    static double Prior(Act act) => act switch
    {
        Act.Quick => ArtisanIpc.Seconds("QuickSynthItemSeconds", 1, 10) ?? 3.2,
        // o intervalo entre pedidos do Artisan + o que o plugin leva para perceber que acabou
        Act.QuickOrder => (ArtisanIpc.Seconds("QuickSynthGapSeconds", 0, 30) ?? 6.3) + (ArtisanIpc.Seconds("QuickSynthTailSeconds", 0, 10) ?? 1.2) + 4,
        Act.Craft => 45, Act.CraftOrder => 9,
        Act.MbHere => 25, Act.MbWorld => 55, Act.MbDc => 145, Act.MbHop => 250,
        Act.Search => 7, Act.Buy => 4,
        Act.ShopGo => 60, Act.ShopBuy => 1.3,
        Act.BellNear => 5.5, Act.BellHome => 42, Act.BellWorld => 80, Act.BellDc => 165,
        Act.Retainer => 5.5, Act.Move => 0.4, Act.Take => 1.1, Act.Deposit => 25,
        _ => 5,
    };

    // ---------- medição ----------
    /// <summary>Grava uma ação que terminou: 'n' unidades em 'seconds', dos quais 'delays' eram atrasos configurados.</summary>
    public void Add(Act act, double seconds, int n = 1, double delays = 0, uint id = 0, double prior = 0, string? note = null)
    {
        if (n <= 0 || !(seconds > 0) || seconds > 6 * 3600) return;
        if (prior <= 0) prior = Prior(act);
        var e = new Entry(DateTime.UtcNow, version, act.ToString(), id, n, Math.Round(seconds, 2), Math.Round(delays, 2), Math.Round(prior, 3), Math.Round(Get(act, id, prior), 3), note);
        Learn(act, e);
        pending.AppendLine(JsonConvert.SerializeObject(e, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore, Culture = CultureInfo.InvariantCulture }));
        if (++pendingLines >= 20 || DateTime.UtcNow - lastFlush > TimeSpan.FromSeconds(20)) Flush();
    }

    void Learn(Act act, Entry e)
    {
        if (e.n <= 0 || e.p <= 0 || e.e <= 0) return;
        Count++;
        // limita o quanto uma medição só pode puxar a previsão (queda de rede, janela aberta à mão...)
        var each = Math.Clamp((e.s - e.d) / e.n, e.e / 4, e.e * 4);
        if (!ratios.TryGetValue(act, out var all)) ratios[act] = all = new();
        all.Add(each / e.p);
        if (e.id == 0) return;
        if (!items.TryGetValue((act, e.id), out var one)) items[(act, e.id)] = one = new();
        one.Add(each);
    }

    public void Flush()
    {
        lastFlush = DateTime.UtcNow;
        if (pendingLines == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > MaxFile) File.Move(path, old, true);
            File.AppendAllText(path, pending.ToString());
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Crafting Assistant: não consegui gravar os tempos"); }
        pending.Clear(); pendingLines = 0;
    }

    public void Dispose() => Flush();
}
