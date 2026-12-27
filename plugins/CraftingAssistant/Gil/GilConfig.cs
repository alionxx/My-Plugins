using CraftingAssistant.Crafting;

namespace CraftingAssistant.Gil;

/// <summary>Um item feito para vender: o que a análise previu e o que foi vendido de verdade.</summary>
[Serializable]
public class SaleRecord
{
    public ulong Character { get; set; }
    public uint ItemId { get; set; }
    public EntryKind Kind { get; set; }
    public bool Hq { get; set; }
    public int Qty { get; set; }
    public DateTime At { get; set; }              // UTC, quando foi escolhido
    public DateTime? MadeAt { get; set; }         // UTC, quando o craft terminou (null = ainda não feito)

    // previsto (valores de venda já sem a taxa)
    public long PredictedRevenue { get; set; }
    public double PredictedDays { get; set; }
    public long Cost { get; set; }                // gasto real, ou o previsto se não deu para medir
    public bool CostIsReal { get; set; }

    // vendido
    public int Sold { get; set; }
    public long Revenue { get; set; }             // já sem a taxa
    public DateTime? LastSale { get; set; }

    public bool Finished => Sold >= Qty;
    public long PredictedProfit => PredictedRevenue - Cost;
    /// <summary>Lucro do que já vendeu: a receita menos a parte do custo dessas unidades.</summary>
    public long ProfitSoFar => Revenue - (Qty <= 0 ? 0 : (long)((double)Cost * Sold / Qty));
    /// <summary>Lucro que era previsto para as unidades já vendidas.</summary>
    public long PredictedSoFar => Qty <= 0 ? 0 : (long)((double)PredictedProfit * Sold / Qty);
}

[Serializable]
public class GilConfig
{
    public int JobMask { get; set; } = 0xFF;      // jobs do caçador (bit = posição em GameData.JobAbbr)
    public bool Workshop { get; set; } = true;    // caçador olha também os projetos do workshop (submarino, dirigível...)
    public int Budget { get; set; }               // gil máximo por compra de materiais (0 = sem limite)
    public int MinLevel { get; set; } = 1;
    public List<SaleRecord> History { get; set; } = new();
}
