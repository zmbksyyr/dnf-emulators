using System.Globalization;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native5AB9590 ->5ABC082/5ABD792: recoveryitem19 has nine fields.
// Account services, coupons, timed products and purchase limits need their
// own delivery owners; none may silently become an ordinary bag grant.
internal sealed class LocalPvfCashShopCatalog(CommerceResourceTexts resources)
{
    public sealed record Offer(uint Commodity, long Item, long Count, long Cera);
    private sealed record RecoveryRow(uint Commodity,long Item,long Count,long Reserved1,long Reserved2,long Cera,long Flag1,long Flag2);
    private ImmutableDictionary<uint,RecoveryRow>? _recovery;
    private ImmutableDictionary<uint,RecoveryRow> Recovery=>_recovery??=RecoveryRows(resources.Text("etc/(r)cerashop.etc"));
    public IEnumerable<uint> Commodities=>Recovery.Keys.Order();

    public Offer Resolve(LocalCharacter character, uint commodity)
    {
        string script = resources.Text("etc/(r)cerashop.etc").Replace("\r", "");
        if(!Recovery.TryGetValue(commodity,out var row))throw new InvalidDataException("Cash commodity is not an ordinary recovery product");
        var offer = Ordinary(row);
        RejectSpecialRules(script, commodity, offer.Item);
        string definition = resources.Text(resources.Resolve("stackable", offer.Item)).Replace("\r", "");
        if (!Regex.IsMatch(CommerceResourceTexts.Section(definition, "stackable type"), @"^\s*`\[waste\]`\s+0\s*$"))
            throw new InvalidDataException("Cash product requires a special delivery owner");
        foreach (Match tag in Regex.Matches(definition, @"(?im)^\[([^/\]\r\n]+)\]\s*$"))
            if (Regex.IsMatch(tag.Groups[1].Value, @"(?i)action|cash|contract|package|purchase|buy|limit count|one a day|usable period|expiration|expiry"))
                throw new InvalidDataException("Cash product has unsupported service, expiry or purchase rules");
        long minimum = (long)CommerceResourceTexts.Number(definition, "minimum level", 1);
        if (character.Level < minimum || CommerceResourceTexts.Section(definition, "usable job").Trim() != "`[all]`")
            throw new InvalidDataException("Cash product does not permit the selected character");
        // Explicit per-product bonuses cannot disappear at checkout.
        string bonuses = resources.Text("etc/chn_cerashop_multibonus.etc");
        if (CommerceResourceTexts.Numbers(bonuses).Contains(commodity))
            throw new InvalidDataException("Cash product bonus delivery is not supported");
        return offer;
    }

    internal static Offer ParseRecovery(string script, uint commodity)
    {
        var rows=RecoveryRows(script);
        return rows.TryGetValue(commodity,out var row)?Ordinary(row):throw new InvalidDataException("Cash commodity is not an ordinary recovery product");
    }
    private static ImmutableDictionary<uint,RecoveryRow> RecoveryRows(string script)
    {
        string block = CommerceResourceTexts.Block(script.Replace("\r", ""), "recoveryitem");
        var rows = Regex.Matches(block, @"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed = rows.Count == 0 ? 0 : rows[^1].Index + rows[^1].Length;
        if (rows.Count is <1 or >4096 || !string.IsNullOrWhiteSpace(block[consumed..]))
            throw new InvalidDataException("Cash recovery catalog has an unsupported row grammar");
        var result=ImmutableDictionary.CreateBuilder<uint,RecoveryRow>();
        foreach(Match row in rows)
        {
            long raw= Integer(row,1);
            if(raw is <=0 or >uint.MaxValue || !result.TryAdd((uint)raw,new((uint)raw,Integer(row,2),Integer(row,3),Integer(row,4),Integer(row,5),Integer(row,6),Integer(row,7),Integer(row,8))))
                throw new InvalidDataException("Cash recovery catalog commodity identity is invalid or duplicated");
        }
        return result.ToImmutable();
    }
    private static Offer Ordinary(RecoveryRow row)
    {
        long item = row.Item, count = row.Count, cera = row.Cera;
        if (item is <= 0 or > uint.MaxValue || count is <= 0 or > ushort.MaxValue || cera is <= 0 or > int.MaxValue
            || row.Reserved1!=0 || row.Reserved2!=0 || row.Flag1!=0 || row.Flag2!=0)
            throw new InvalidDataException("Cash commodity has unsupported currency, limits or delivery flags");
        return new(row.Commodity, item, count, cera);
    }

    private static long Integer(Match row, int group)
        => long.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out long value)?value:throw new InvalidDataException("Cash recovery integer exceeds its supported range");

    private static void RejectSpecialRules(string script, uint commodity, long item)
    {
        var restricted = CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script, "buy restrict item"));
        if (restricted.Length % 5 != 0) throw new InvalidDataException("Cash purchase restriction grammar is unsupported");
        if (Enumerable.Range(0, restricted.Length / 5).Any(i => restricted[i * 5 + 1] == commodity)
            || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script, "buy only cera point")).Contains(item))
            throw new InvalidDataException("Cash commodity requires unsupported limits or point payment");
        var discounts = CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script, "discount list"));
        if (discounts.Length % 2 != 0 || Enumerable.Range(0, discounts.Length / 2).Any(i => discounts[i * 2] == commodity))
            throw new InvalidDataException("Cash commodity discount rules are unsupported");
    }
}
