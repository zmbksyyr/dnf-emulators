using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;
namespace DNF115CN.Game.Protocol;
/// <summary>Enchanter EXJ rarity recipes. Pinned loader 1482DB620 writes EXJ+704,
/// and 1482DEFB0 resolves the authored recipe by the first value of each base-result pair.</summary>
public sealed class PvfExpertEnchantmentRecipes
{
    public sealed record Entry(byte Rarity, uint RecipeItem, byte RequiredLevel, uint CardId, uint ResultItem);
    private readonly IReadOnlyDictionary<uint, Entry> entries;
    private readonly IReadOnlyDictionary<(byte Rarity, uint Card), Entry> groups;
    public IReadOnlyCollection<Entry> Entries { get; }
    public Entry? Find(uint cardId) => entries.TryGetValue(cardId, out var value) ? value : null;
    public Entry? Find(byte rarity, uint cardId) => groups.TryGetValue((rarity, cardId), out var value) ? value : null;
    public PvfExpertEnchantmentRecipes(PvfContentSource source) : this(source.Read("character/expertjob/enchanter.exj")) { }
    public PvfExpertEnchantmentRecipes(IReadOnlyList<PvfToken> tokens)
    {
        var result = new Dictionary<(byte Rarity, uint Card), Entry>();
        var rarities = new HashSet<byte>();
        bool seen = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!Tag(tokens[i], "[rarity recipe]")) continue;
            if (seen) throw new InvalidDataException("Repeated enchanter rarity recipe table");
            seen = true;
            i++;
            while (i < tokens.Count && !Tag(tokens[i], "[/rarity recipe]"))
            {
                RequireTag(tokens, ref i, "[rarity]");
                byte rarity = checked((byte)Integer(tokens, ref i));
                if (!rarities.Add(rarity)) throw new InvalidDataException("Repeated enchanter rarity");
                RequireTag(tokens, ref i, "[recipe]");
                uint recipe = Positive(tokens, ref i);
                RequireTag(tokens, ref i, "[expert job level]");
                byte level = checked((byte)Positive(tokens, ref i));
                RequireTag(tokens, ref i, "[base result]");
                int count = 0;
                while (i < tokens.Count && !Tag(tokens[i], "[/base result]"))
                {
                    uint card = Positive(tokens, ref i), item = Positive(tokens, ref i);
                    if (!result.TryAdd((rarity, card), new(rarity, recipe, level, card, item)))
                        throw new InvalidDataException("Ambiguous enchanter card recipe");
                    count++;
                }
                if (count == 0) throw new InvalidDataException("Empty enchanter base result");
                RequireTag(tokens, ref i, "[/base result]");
                RequireTag(tokens, ref i, "[/rarity]");
            }
            RequireTag(tokens, ref i, "[/rarity recipe]");
            i--;
        }
        if (!seen || result.Count == 0) throw new InvalidDataException("Missing enchanter rarity recipes");
        groups = result;
        Entries = result.Values.OrderBy(row => row.Rarity).ThenBy(row => row.CardId).ToArray();
        // Native 1482DEFB0 traverses the ordered rarity map and returns its first matching recipe.
        entries = Entries.GroupBy(row => row.CardId).ToDictionary(group => group.Key, group => group.First());
    }
    private static bool Tag(PvfToken token, string tag) => token.Kind == 3 && token.Text == tag;
    private static void RequireTag(IReadOnlyList<PvfToken> tokens, ref int i, string tag)
    {
        if (i >= tokens.Count || !Tag(tokens[i++], tag)) throw new InvalidDataException("Missing enchanter tag " + tag);
    }
    private static int Integer(IReadOnlyList<PvfToken> tokens, ref int i)
    {
        if (i >= tokens.Count || tokens[i].Kind != 0) throw new InvalidDataException("Non-integer enchanter rule");
        return tokens[i++].Bits;
    }
    private static uint Positive(IReadOnlyList<PvfToken> tokens, ref int i)
    {
        int value = Integer(tokens, ref i);
        if (value <= 0) throw new InvalidDataException("Non-positive enchanter rule");
        return checked((uint)value);
    }
}
