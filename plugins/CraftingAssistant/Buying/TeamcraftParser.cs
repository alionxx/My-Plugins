using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;
namespace CraftingAssistant.Buying;

public static class TeamcraftParser
{
    static readonly Regex Line = new(@"^\s*(\d+)\s*x?\s+(.+?)\s*$", RegexOptions.Compiled);

    public static List<Need> Parse(string text, Lumina.Excel.ExcelSheet<Item> items)
    {
        var byName = items.Where(i => i.ItemSearchCategory.RowId != 0)
            .GroupBy(i => i.Name.ExtractText().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First());
        var result = new List<Need>();
        foreach (var raw in text.Split('\n'))
        {
            var m = Line.Match(raw);
            if (!m.Success) continue;
            var name = m.Groups[2].Value.Trim();
            if (byName.TryGetValue(name.ToLowerInvariant(), out var item))
                result.Add(new Need(item.RowId, name, int.Parse(m.Groups[1].Value)));
        }
        return result;
    }
}
