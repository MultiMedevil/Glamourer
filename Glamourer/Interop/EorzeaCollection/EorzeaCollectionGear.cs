using Penumbra.GameData.Enums;
using Penumbra.GameData.Structs;

namespace Glamourer.Interop.EorzeaCollection;

/// <summary> Utility to find the gear of a glamour in the visible texts of its page. </summary>
public static class EorzeaCollectionGear
{
    /// <summary> The maximum number of texts between two pieces of gear so that they are still regarded as part of the same list. </summary>
    /// <remarks> This is used to discard item names in comments or titles of other glamours. </remarks>
    private const int MaxItemDistance = 15;

    /// <summary> The maximum number of texts after an item in which dyes for this item are searched. </summary>
    private const int MaxDyeDistance = 6;

    /// <summary> A piece of gear with its applied dyes. </summary>
    public readonly record struct Piece(EquipItem Item, StainIds Stains);

    /// <summary> Find the largest list of gear on a page. </summary>
    /// <param name="lines"> The visible texts of the page. </param>
    /// <param name="items"> All items appearing on the page by their name. </param>
    /// <param name="stains"> All dyes by their name. </param>
    public static IReadOnlyList<Piece> Find(IReadOnlyList<EorzeaCollectionPage.Line> lines, IReadOnlyDictionary<string, EquipItem> items,
        IReadOnlyDictionary<string, StainId> stains)
    {
        List<Piece> best      = [];
        List<Piece> current   = [];
        var         lastIndex = 0;
        for (var i = 0; i < lines.Count; ++i)
        {
            if (!items.TryGetValue(lines[i].Text, out var item))
                continue;

            if (i - lastIndex > MaxItemDistance)
                current = [];

            lastIndex = i;
            current.Add(new Piece(item, FindStains(lines, i, items, stains)));
            if (CountTypes(current) > CountTypes(best))
                best = current;
        }

        return best;
    }

    private static int CountTypes(List<Piece> pieces)
        => pieces.Select(p => p.Item.Type).Distinct().Count();

    private static StainIds FindStains(IReadOnlyList<EorzeaCollectionPage.Line> lines, int index, IReadOnlyDictionary<string, EquipItem> items,
        IReadOnlyDictionary<string, StainId> stains)
    {
        var ret     = StainIds.None;
        var channel = 0;
        var end     = Math.Min(lines.Count, index + 1 + MaxDyeDistance);
        for (var i = index + 1; i < end && channel < StainId.NumStains; ++i)
        {
            var (text, marked) = lines[i];
            if (items.ContainsKey(text))
                break;

            if (stains.TryGetValue(text, out var stain))
                ret = ret.With(channel++, stain);
            // An undyed channel, regardless of the language.
            else if (marked || text.Equals("Undyed", StringComparison.OrdinalIgnoreCase))
                ++channel;
        }

        return ret;
    }
}
