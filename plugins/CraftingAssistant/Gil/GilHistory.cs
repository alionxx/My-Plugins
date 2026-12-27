using CraftingAssistant.Crafting;
using Dalamud.Game.Chat;

namespace CraftingAssistant.Gil;

/// <summary>Acompanha os itens feitos para vender. As vendas dos retainers chegam pelas mensagens do jogo, enquanto você está online.</summary>
public sealed class GilHistory : IDisposable
{
    // mensagens de venda da planilha LogMessage; parâmetros: cidade, item, quantidade, -, gil (já sem a taxa)
    const uint SoldMany = 745, SoldOne = 748;
    const int HqOffset = 1_000_000;

    readonly GilConfig cfg; readonly Action save;

    public GilHistory(GilConfig cfg, Action save) { this.cfg = cfg; this.save = save; Plugin.Chat.LogMessage += OnLogMessage; }
    public void Dispose() => Plugin.Chat.LogMessage -= OnLogMessage;

    static ulong Me => Plugin.PlayerState.ContentId;
    public List<SaleRecord> Mine => cfg.History.Where(r => r.Character == Me).OrderByDescending(r => r.At).ToList();

    void OnLogMessage(ILogMessage m)
    {
        if (m.LogMessageId is not (SoldMany or SoldOne)) return;
        if (!m.TryGetIntParameter(1, out var item) || !m.TryGetIntParameter(4, out var gil)) return;
        int qty = 1;
        if (m.LogMessageId == SoldMany && !m.TryGetIntParameter(2, out qty)) return;
        AddSale((uint)(item % HqOffset), item >= HqOffset, qty, gil);
    }

    /// <summary>Começa a acompanhar um item analisado. made = já foi craftado.</summary>
    public void Track(GilReport rep, int qty, bool made)
    {
        var r = rep.Result; var now = DateTime.UtcNow;
        // escolher de novo o mesmo item antes de craftar só atualiza a previsão
        cfg.History.RemoveAll(o => o.Character == Me && o.ItemId == rep.ItemId && o.Hq == r.In.Hq && o.MadeAt == null && o.Sold == 0);
        cfg.History.Add(new SaleRecord
        {
            Character = Me, ItemId = rep.ItemId, Kind = rep.Kind, Hq = r.In.Hq, Qty = qty, At = now, MadeAt = made ? now : null,
            PredictedRevenue = Buying.MarketTax.AfterSale(r.ExpectedPrice * qty), PredictedDays = r.YourPerDay > 0 ? qty / r.YourPerDay : 0, Cost = (long)Math.Ceiling(r.UnitCost * qty),
        });
        save();
    }

    /// <summary>Um craft da aba Fazer tudo terminou. spent = gasto real, ou 0 se parte dos materiais já era sua.</summary>
    public void Crafted(IReadOnlyList<CraftEntry> entries, long spent)
    {
        bool changed = false;
        foreach (var e in entries)
        {
            var r = cfg.History.LastOrDefault(o => o.Character == Me && o.ItemId == e.ItemId && o.Kind == e.Kind && o.Qty == e.Quantity && o.MadeAt == null);
            if (r == null) continue;
            r.MadeAt = DateTime.UtcNow; changed = true;
            if (entries.Count == 1 && spent > 0) { r.Cost = spent; r.CostIsReal = true; }
        }
        if (changed) save();
    }

    /// <summary>Registra uma venda (gil já sem a taxa) nos itens acompanhados, do mais antigo para o mais novo.</summary>
    public void AddSale(uint id, bool hq, int qty, long gil)
    {
        if (qty <= 0) return;
        int left = qty; long gilLeft = gil;
        foreach (var r in cfg.History.Where(o => o.Character == Me && o.ItemId == id && o.Hq == hq && !o.Finished).OrderBy(o => o.MadeAt == null).ThenBy(o => o.MadeAt ?? o.At).ToList())
        {
            if (left <= 0) break;
            int n = Math.Min(left, r.Qty - r.Sold);
            long part = n == left ? gilLeft : (long)((double)gil * n / qty);
            r.Sold += n; r.Revenue += part; r.LastSale = DateTime.UtcNow; r.MadeAt ??= r.At;
            left -= n; gilLeft -= part;
        }
        if (left < qty) save();
    }

    /// <summary>Venda informada à mão para um item acompanhado.</summary>
    public void AddSale(SaleRecord r, int qty, long gil)
    {
        r.Sold = Math.Min(r.Qty, r.Sold + qty); r.Revenue += gil; r.LastSale = DateTime.UtcNow; r.MadeAt ??= r.At;
        save();
    }

    public void Remove(SaleRecord r) { if (cfg.History.Remove(r)) save(); }
}
