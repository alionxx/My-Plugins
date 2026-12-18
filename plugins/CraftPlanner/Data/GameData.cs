using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CraftPlanner.Data;

/// <summary>Um item que pode ser adicionado a uma lista (tem receita ou projeto de workshop).</summary>
public readonly record struct SearchEntry(uint ItemId, string Name, EntryKind Kind, string Job, ushort Icon);

/// <summary>
/// Índices em cima das planilhas do jogo: receitas por item, projetos de workshop da FC por item e nomes/ícones.
/// </summary>
public sealed class GameData
{
    private static readonly string[] JobAbbr = { "CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL" };

    private readonly ExcelSheet<Item> items;
    private readonly Dictionary<uint, Recipe> recipeByItem = new();
    private readonly Dictionary<uint, List<string>> jobsByItem = new();
    private readonly Dictionary<uint, CompanyCraftSequence> workshopByItem = new();
    private readonly Dictionary<uint, List<(uint ItemId, int Amount)>> workshopIngredientCache = new();

    public IReadOnlyList<SearchEntry> Searchable { get; }

    public GameData()
    {
        items = Plugin.DataManager.GetExcelSheet<Item>();

        foreach (var recipe in Plugin.DataManager.GetExcelSheet<Recipe>())
        {
            var result = recipe.ItemResult.RowId;
            if (result == 0 || recipe.AmountResult == 0)
                continue;

            recipeByItem.TryAdd(result, recipe);

            var job = recipe.CraftType.RowId < JobAbbr.Length ? JobAbbr[recipe.CraftType.RowId] : "?";
            if (!jobsByItem.TryGetValue(result, out var jobs))
                jobsByItem[result] = jobs = new List<string>();
            if (!jobs.Contains(job))
                jobs.Add(job);
        }

        foreach (var seq in Plugin.DataManager.GetExcelSheet<CompanyCraftSequence>())
        {
            var result = seq.ResultItem.RowId;
            if (result != 0)
                workshopByItem.TryAdd(result, seq);
        }

        var search = new List<SearchEntry>();
        foreach (var id in recipeByItem.Keys)
            search.Add(new SearchEntry(id, ItemName(id), EntryKind.Recipe, JobsFor(id), ItemIcon(id)));
        foreach (var id in workshopByItem.Keys)
            search.Add(new SearchEntry(id, ItemName(id), EntryKind.Workshop, "Workshop", ItemIcon(id)));
        search.RemoveAll(e => string.IsNullOrWhiteSpace(e.Name));
        search.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Searchable = search;

        Plugin.Log.Info($"CraftPlanner: {recipeByItem.Count} receitas, {workshopByItem.Count} projetos de workshop.");
    }

    public Item? GetItem(uint id) => items.GetRowOrDefault(id);

    public string ItemName(uint id) => GetItem(id)?.Name.ExtractText() ?? $"Item #{id}";

    public ushort ItemIcon(uint id) => GetItem(id)?.Icon ?? 0;

    public bool IsCrystal(uint id) => id is >= 2 and <= 19;

    public bool HasRecipe(uint id) => recipeByItem.ContainsKey(id);

    public bool HasWorkshop(uint id) => workshopByItem.ContainsKey(id);

    public string JobsFor(uint id) =>
        jobsByItem.TryGetValue(id, out var j) ? string.Join("/", j) : HasWorkshop(id) ? "Workshop" : "";

    /// <summary>Pode ser produzido (receita normal ou projeto do workshop)?</summary>
    public bool IsProducible(uint id) => !IsCrystal(id) && (HasRecipe(id) || HasWorkshop(id));

    /// <summary>Rendimento por produção: receita normal ou 1 para workshop.</summary>
    public int ProduceYield(uint id) => HasRecipe(id) ? RecipeYield(id) : 1;

    /// <summary>Materiais de uma produção: usa a receita normal se existir, senão o projeto do workshop.</summary>
    public IEnumerable<(uint ItemId, int Amount)> ProduceIngredients(uint id) =>
        HasRecipe(id) ? RecipeIngredients(id) : WorkshopIngredients(id);

    public int RecipeYield(uint id) => recipeByItem.TryGetValue(id, out var r) ? Math.Max(1, (int)r.AmountResult) : 1;

    public IEnumerable<(uint ItemId, int Amount)> RecipeIngredients(uint id)
    {
        if (!recipeByItem.TryGetValue(id, out var recipe))
            yield break;

        var count = Math.Min(recipe.Ingredient.Count, recipe.AmountIngredient.Count);
        for (var i = 0; i < count; i++)
        {
            var itemId = recipe.Ingredient[i].RowId;
            var amount = recipe.AmountIngredient[i];
            if (itemId != 0 && amount != 0)
                yield return (itemId, amount);
        }
    }

    /// <summary>
    /// Materiais totais de um projeto do workshop: soma de todas as fases de todas as partes
    /// (quantidade por entrega × número de entregas).
    /// </summary>
    public IReadOnlyList<(uint ItemId, int Amount)> WorkshopIngredients(uint id)
    {
        if (workshopIngredientCache.TryGetValue(id, out var cached))
            return cached;

        var totals = new Dictionary<uint, int>();
        if (workshopByItem.TryGetValue(id, out var seq))
        {
            foreach (var partRef in seq.CompanyCraftPart)
            {
                if (partRef.RowId == 0 || partRef.ValueNullable is not { } part)
                    continue;

                foreach (var procRef in part.CompanyCraftProcess)
                {
                    if (procRef.RowId == 0 || procRef.ValueNullable is not { } proc)
                        continue;

                    var n = Math.Min(proc.SupplyItem.Count, Math.Min(proc.SetQuantity.Count, proc.SetsRequired.Count));
                    for (var i = 0; i < n; i++)
                    {
                        var supply = proc.SupplyItem[i];
                        if (supply.RowId == 0 || supply.ValueNullable is not { } supplyRow)
                            continue;

                        var itemId = supplyRow.Item.RowId;
                        var amount = proc.SetQuantity[i] * proc.SetsRequired[i];
                        if (itemId == 0 || amount == 0)
                            continue;

                        totals[itemId] = totals.GetValueOrDefault(itemId) + amount;
                    }
                }
            }
        }

        var list = totals.Select(kv => (kv.Key, kv.Value)).ToList();
        workshopIngredientCache[id] = list;
        return list;
    }
}
