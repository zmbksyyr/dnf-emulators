using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed record NativeAuctionQuery(int Offset,int[] Templates,bool Own);
internal sealed record NativeAuctionListingRow(NativeAuctionHolding Holding,string Core,string? Variants);
internal sealed record NativeAuctionPage(int Total,NativeAuctionListingRow[] Rows);

internal static partial class NativeAuctionWire
{
    internal const int SearchPageSize=10,ListingRecordSize=208;
    private const ushort AllCategories=50031;

    internal static bool IsListingQuery(ushort command)=>command is Search or Browse or OwnListings;
    internal static ushort ListingReplyOpcode(ushort command)=>command==Browse?Search:command;
    internal static byte[] ListingFailure()=>[0,1,0];

    internal static NativeAuctionQuery ReadListingQuery(ushort command,ReadOnlySpan<byte> body)
    {
        if(command==OwnListings)
        {
            ReadOrdinary(body,1);
            return new(0,[],true);
        }

        // 49bdc30 and 49be090 append three u16 option keys, three control
        // bytes, and the 164-byte advanced selector written by 49d0330.
        int itemCount=command==Search&&body.Length>7?body[7]:0;
        if(itemCount>20||command==Search&&itemCount==0)
            throw new InvalidDataException("The auction template count is invalid");
        int descriptor=command==Search?10+8*itemCount:12;
        var fields=ReadOrdinary(body,descriptor+173);
        int offset=Int(fields,1);
        if(offset<0||offset%SearchPageSize!=0)
            throw new InvalidDataException("The auction result offset is invalid");
        // A name search already carries the resolved PVF template IDs. The
        // UI can keep category and per-template selector values from a prior search.
        if(command==Browse&&(BinaryPrimitives.ReadUInt16LittleEndian(fields[5..])!=AllCategories||
           fields[7]!=8||fields[8]!=0||fields[9]!=31||fields[10]!=0||fields[11]!=100||
           !Unfiltered(fields[descriptor..])))
            throw new InvalidDataException("Unsupported native auction filter");

        var templates=new int[itemCount];
        for(int i=0;i<templates.Length;i++)
        {
            templates[i]=Int(fields,10+8*i);
            if(templates[i]<=0)throw new InvalidDataException("The auction template is invalid");
        }
        return new(offset,templates.Distinct().ToArray(),false);
    }

    private static bool Unfiltered(ReadOnlySpan<byte> fields)
    {
        for(int i=0;i<6;i+=2)
            if(BinaryPrimitives.ReadUInt16LittleEndian(fields[i..]) is not (0 or 30000))return false;
        return fields[6]==0&&fields[7] is 0 or 31 or 100 or 110 or 115 or 120&&fields[8] is 0 or 255&&
            fields[9..].IndexOfAnyExcept((byte)0)<0;
    }

    internal static byte[] ListingReply(NativeAuctionQuery query,NativeAuctionPage page,NativeTradeItemCatalog catalog)
    {
        int count=page.Rows.Length;
        if(page.Total<count||count>(query.Own?byte.MaxValue:SearchPageSize)||query.Own&&count!=page.Total)
            throw new InvalidDataException("The native auction page is inconsistent");
        int header=query.Own?4:8;
        var body=new byte[header+count*ListingRecordSize];
        body[0]=1;
        if(query.Own)body[3]=checked((byte)count);
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2),page.Total);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),checked((ushort)count));
        }
        for(int i=0;i<count;i++)
        {
            var listing=page.Rows[i];
            var core=Convert.FromHexString(listing.Core);
            var variants=listing.Variants is null?null:Convert.FromHexString(listing.Variants);
            var holding=listing.Holding;
            var item=catalog.Resolve(holding.Item);
            var inventory=catalog.MainRow(holding.SourceSlot,core,variants);
            WriteListing(body.AsSpan(header+i*ListingRecordSize,ListingRecordSize),holding,inventory,item.Instance,query.Own);
        }
        return body;
    }

    private static void WriteListing(Span<byte> record,NativeAuctionHolding holding,ReadOnlySpan<byte> inventory,bool instance,bool own)
    {
        if(inventory.Length!=153||Int(inventory,2)!=holding.Item||holding.Quantity<=0||
           (instance?holding.Quantity!=1:Int(inventory,6)!=holding.Quantity))
            throw new InvalidDataException("Auction listing and item snapshot disagree");

        // C188 loads its own 208-byte record (499e-beb). C186 loads the
        // public record directly (499e-9cd); the two item offsets differ.
        BinaryPrimitives.WriteUInt64LittleEndian(record,holding.Key.Value);
        BinaryPrimitives.WriteInt32LittleEndian(record[(own?8:12)..],
            (holding.Buyout>0?holding.Buyout:holding.StartingPrice)/holding.Quantity);
        BinaryPrimitives.WriteInt32LittleEndian(record[(own?12:16)..],holding.Buyout);
        inventory.Slice(110,4).CopyTo(record[(own?200:20)..]);
        var item=record.Slice(own?30:25,134);
        item[0]=holding.Kind;
        inventory.Slice(2,4).CopyTo(item[2..]);
        item[6]=inventory[10];
        inventory.Slice(6,4).CopyTo(item[7..]);
        // The search reader discards equipment with a nonpositive display value.
        // An untouched native equipment instance can have Value=0 in storage.
        if(instance&&Int(item,7)==0)BinaryPrimitives.WriteInt32LittleEndian(item[7..],1);
        inventory.Slice(11,2).CopyTo(item[11..]);
        inventory.Slice(14,4).CopyTo(item[13..]);
        inventory.Slice(19,3).CopyTo(item[17..]);
        inventory.Slice(56,4).CopyTo(item[33..]);
        inventory.Slice(97,4).CopyTo(item[70..]);
        inventory.Slice(114,5).CopyTo(item[82..]);
        inventory.Slice(120,4).CopyTo(item[88..]);
        inventory.Slice(128,20).CopyTo(item[92..]);
    }
}

internal sealed partial class NativeAuctionEscrow
{
    internal async Task<int> AveragePrice(int item,CancellationToken token)
    {
        if(item<=0)throw new ArgumentOutOfRangeException(nameof(item));
        string result=await execute(FormattableString.Invariant($"""
            SELECT COALESCE(trunc(avg(buyout/quantity)),0)::int FROM {schema}.listings
            WHERE item={item} AND buyout>0 AND quantity>0 AND NOT withdrawn AND NOT sold
                AND expiry_mail IS NULL AND expires>extract(epoch FROM statement_timestamp());
            """),token);
        return int.Parse(result,System.Globalization.CultureInfo.InvariantCulture);
    }

    internal async Task<NativeAuctionPage> List(NativeTradeSelection owner,NativeAuctionQuery query,CancellationToken token)
    {
        if(!owner.Valid)throw new InvalidDataException("The auction query lacks a selected owner");
        string scope=query.Own
            ?FormattableString.Invariant($"l.account={owner.Account} AND l.actor={owner.Actor}")
            :"TRUE";
        string templates=query.Templates.Length==0?string.Empty:$"AND l.item IN ({string.Join(',',query.Templates)})";
        int limit=query.Own?byte.MaxValue:NativeAuctionWire.SearchPageSize;
        string sql=FormattableString.Invariant($$"""
            WITH matching AS MATERIALIZED(
                SELECT l.* FROM {{schema}}.listings l
                JOIN dfo_identity.dfo_characters d ON d.account_id=l.account AND d.character_id=l.actor AND d.delete_flag=0
                WHERE {{scope}} {{templates}} AND NOT l.withdrawn AND NOT l.sold AND l.expiry_mail IS NULL
                    AND l.expires>extract(epoch FROM statement_timestamp()) AND ({{owner.ExistsSql}})
            ), page AS (
                SELECT l.id,{{Projection}} AS holding,encode(l.item_core,'hex') AS core,encode(l.item_variants,'hex') AS variants
                FROM matching l ORDER BY l.id LIMIT {{limit}} OFFSET {{query.Offset}}
            )
            SELECT jsonb_build_object('total',(SELECT count(*) FROM matching),
                'rows',coalesce((SELECT jsonb_agg(to_jsonb(p)-'id' ORDER BY p.id) FROM page p),'[]'::jsonb));
            """);
        string output=await execute(sql,token);
        return JsonSerializer.Deserialize<NativeAuctionPage>(output,JsonOptions)
            ??throw new InvalidDataException("No auction listing page returned");
    }
}
