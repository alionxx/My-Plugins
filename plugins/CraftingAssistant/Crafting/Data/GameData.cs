using Lumina.Excel;
using Lumina.Excel.Sheets;
namespace CraftingAssistant.Crafting.Data;

public readonly record struct SearchEntry(uint ItemId, string Name, EntryKind Kind, string Job, ushort Icon, int Level);

/// <summary>Índices em cima das planilhas do jogo: receitas e projetos do workshop por item, nomes, ícones e pilhas.</summary>
public sealed class GameData
{
    public static readonly string[] JobAbbr = { "CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL" };

    readonly ExcelSheet<Item> items;
    readonly Dictionary<uint, Recipe> recipeByItem = new();
    readonly Dictionary<uint, CompanyCraftSequence> workshopByItem = new();
    readonly Dictionary<uint, List<(uint ItemId, int Amount)>> workshopCache = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> nameCache = new();   // lido também pelas análises, fora da thread do jogo

    public IReadOnlyList<SearchEntry> Searchable { get; }

    public GameData()
    {
        items = Plugin.Data.GetExcelSheet<Item>();
        foreach (var r in Plugin.Data.GetExcelSheet<Recipe>())
        {
            var result = r.ItemResult.RowId;
            if (result == 0 || r.AmountResult == 0 || r.CraftType.RowId >= JobAbbr.Length) continue;
            recipeByItem.TryAdd(result, r);
        }
        foreach (var seq in Plugin.Data.GetExcelSheet<CompanyCraftSequence>())
            if (seq.ResultItem.RowId != 0) workshopByItem.TryAdd(seq.ResultItem.RowId, seq);

        var search = new List<SearchEntry>();
        foreach (var id in recipeByItem.Keys)
            search.Add(new SearchEntry(id, Name(id), EntryKind.Recipe, JobOf(id), Icon(id), RecipeLevel(id)));
        foreach (var id in workshopByItem.Keys)
            search.Add(new SearchEntry(id, Name(id), EntryKind.Workshop, "Workshop", Icon(id), 0));
        search.RemoveAll(e => string.IsNullOrWhiteSpace(e.Name));
        search.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Searchable = search;
    }

    public static bool IsCrystal(uint id) => id is >= 2 and <= 19;

    public Item? GetItem(uint id) => items.GetRowOrDefault(id);

    public string Name(uint id)
    {
        if (nameCache.TryGetValue(id, out var n)) return n;
        n = GetItem(id)?.Name.ExtractText() ?? $"Item #{id}";
        return nameCache[id] = n;
    }

    public ushort Icon(uint id) => GetItem(id)?.Icon ?? 0;

    /// <summary>Tamanho máximo da pilha (cristais: 9.999; materiais: 999; equipamentos: 1).</summary>
    public int StackSize(uint id) => Math.Max(1, (int)(GetItem(id)?.StackSize ?? 999));

    public bool HasRecipe(uint id) => recipeByItem.ContainsKey(id);
    public bool HasWorkshop(uint id) => workshopByItem.ContainsKey(id);
    public bool Craftable(uint id) => !IsCrystal(id) && HasRecipe(id);

    /// <summary>Dá para comprar e vender no Market Board?</summary>
    public bool Sellable(uint id) => GetItem(id) is { } it && it.ItemSearchCategory.RowId != 0 && !it.IsUntradable;

    /// <summary>Itens que o personagem consegue craftar: tem o nível e, nas receitas de mestre, o livro. Null = sem personagem logado. Chamar na thread do jogo.</summary>
    public HashSet<uint>? KnownRecipes()
    {
        if (!Plugin.PlayerState.IsLoaded) return null;
        var levels = new int[JobAbbr.Length];
        var jobs = Plugin.Data.GetExcelSheet<ClassJob>();
        for (uint i = 0; i < levels.Length; i++)
            if (jobs.GetRowOrDefault(8 + i) is { } job) levels[i] = Plugin.PlayerState.GetClassJobLevel(job);
        return recipeByItem.Where(kv => levels[kv.Value.CraftType.RowId] >= RecipeLevel(kv.Key)
            && (kv.Value.SecretRecipeBook.RowId == 0 || Plugin.Unlocks.IsRecipeUnlocked(kv.Value))).Select(kv => kv.Key).ToHashSet();
    }

    public uint RecipeId(uint id) => recipeByItem.TryGetValue(id, out var r) ? r.RowId : 0;
    public int Yield(uint id) => recipeByItem.TryGetValue(id, out var r) ? Math.Max(1, (int)r.AmountResult) : 1;
    public int Job(uint id) => recipeByItem.TryGetValue(id, out var r) ? (int)r.CraftType.RowId : -1;
    public string JobOf(uint id) => Job(id) is var j and >= 0 ? JobAbbr[j] : HasWorkshop(id) ? "Workshop" : "";
    public static uint JobIcon(int job) => (uint)(62008 + job);

    /// <summary>A receita aceita quick synth?</summary>
    public bool CanQuick(uint id) => recipeByItem.TryGetValue(id, out var r) && r.CanQuickSynth;

    /// <summary>Palpite inicial para um craft normal, em segundos: receitas de nível alto pedem mais passos. As medições corrigem.</summary>
    public double CraftSeconds(uint id) => 7 + 2.3 * (5 + RecipeLevel(id) * 0.2);

    public int RecipeLevel(uint id) =>
        recipeByItem.TryGetValue(id, out var r) && r.RecipeLevelTable.ValueNullable is { } lvl ? lvl.ClassJobLevel : 0;

    public IEnumerable<(uint ItemId, int Amount)> Ingredients(uint id)
    {
        if (!recipeByItem.TryGetValue(id, out var r)) yield break;
        var n = Math.Min(r.Ingredient.Count, r.AmountIngredient.Count);
        for (var i = 0; i < n; i++)
        {
            var item = r.Ingredient[i].RowId;
            var amount = r.AmountIngredient[i];
            if (item != 0 && amount != 0) yield return (item, amount);
        }
    }

    /// <summary>Tudo o que um projeto do workshop pede: soma de todas as fases de todas as partes.</summary>
    public IReadOnlyList<(uint ItemId, int Amount)> WorkshopSupplies(uint id)
    {
        lock (workshopCache)
        {
            if (workshopCache.TryGetValue(id, out var cached)) return cached;
            var totals = new Dictionary<uint, int>();
            if (workshopByItem.TryGetValue(id, out var seq))
                foreach (var partRef in seq.CompanyCraftPart)
                {
                    if (partRef.RowId == 0 || partRef.ValueNullable is not { } part) continue;
                    foreach (var procRef in part.CompanyCraftProcess)
                    {
                        if (procRef.RowId == 0 || procRef.ValueNullable is not { } proc) continue;
                        var n = Math.Min(proc.SupplyItem.Count, Math.Min(proc.SetQuantity.Count, proc.SetsRequired.Count));
                        for (var i = 0; i < n; i++)
                        {
                            if (proc.SupplyItem[i].RowId == 0 || proc.SupplyItem[i].ValueNullable is not { } sup) continue;
                            var itemId = sup.Item.RowId;
                            var amount = proc.SetQuantity[i] * proc.SetsRequired[i];
                            if (itemId != 0 && amount != 0) totals[itemId] = totals.GetValueOrDefault(itemId) + amount;
                        }
                    }
                }
            var list = totals.Select(kv => (kv.Key, kv.Value)).ToList();
            workshopCache[id] = list;
            return list;
        }
    }
}
