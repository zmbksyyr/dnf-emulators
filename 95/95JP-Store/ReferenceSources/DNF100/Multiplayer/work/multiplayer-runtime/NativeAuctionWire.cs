using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal readonly record struct NativeAuctionListingKey(ulong Value);
internal readonly record struct NativeAuctionRegister(byte SourceList,ushort SourceSlot,int Item,int Quantity,
    int StartingPrice,int Buyout,int UnitBuyout,int Hours)
{
    internal bool ValidPrice=>Quantity>0&&(Buyout==-1?UnitBuyout==-1:Buyout>0&&UnitBuyout>0&&UnitBuyout==Buyout/Quantity);
}
internal readonly record struct NativeAuctionPurchase(NativeAuctionListingKey Listing,int Amount,int? Quantity,int Item);

internal static partial class NativeAuctionWire
{
    internal const ushort AveragePrice=182,Register=183,Withdraw=184,Buy=185,Search=186,Browse=187,OwnListings=188,OwnBids=189,BuyQuantity=334;

    internal static bool IsMutation(ushort command)=>command is Register or Withdraw or Buy or BuyQuantity;
    internal static byte[] MutationReply(ushort command,bool accepted)=>accepted
        ?command==BuyQuantity?[1]:[1,0]
        :command==BuyQuantity?[0,0xd2,0]:[0,0xd2,0,0];

    internal static bool TryReadOrdinaryAverage(ReadOnlySpan<byte> body,out int item)
    {
        item=body is [0,_,_,_,_,..]&&body.Length<=32?Int(body,1):0;
        return item>0;
    }

    internal static byte[] AverageReply(int price)
    {
        // 339a4d0 consumes its success byte before reading a mode, two
        // dwords, and two six-dword vectors. The price must be nonzero.
        var body=new byte[58];
        body[0]=1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2),Math.Max(1,price));
        return body;
    }

    // 49b1180..49b127b writes the 28-byte ordinary registration fields and
    // appends three option descriptors through 49d08e0. Preserve the exact
    // slot and template so the same item can be checked before escrow.
    // 49ab0ba..49ab0d4 checks total / quantity against the unit buyout before
    // 49ab207 passes both to the writer.
    internal static NativeAuctionRegister ReadRegistration(ReadOnlySpan<byte> body)
    {
        var fields=ReadOrdinary(body,40);
        return new(fields[1],BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]),
            Int(fields,4),Int(fields,8),Int(fields,12),Int(fields,16),Int(fields,20),Int(fields,24));
    }

    // 499e0eb emits the first eight bytes of the selected 208-byte row.
    // Both purchase writers echo that same value. The server must match all
    // eight bytes to its listing, even if the low 32 bits alone are unique.
    internal static NativeAuctionListingKey ReadWithdrawal(ReadOnlySpan<byte> body) =>
        Key(ReadOrdinary(body,9),1);

    // 499df93 and 499e3da emit mode, total, row key and template. 499e21c
    // emits total, quantity, row key and template with no window mode byte.
    internal static NativeAuctionPurchase ReadPurchase(ushort command,ReadOnlySpan<byte> body)
    {
        if(command==Buy)
        {
            var fields=ReadOrdinary(body,17);
            return new(Key(fields,5),Int(fields,1),null,Int(fields,13));
        }
        if(command==BuyQuantity)
        {
            var fields=ReadExact(body,20);
            return new(Key(fields,8),Int(fields,0),Int(fields,4),Int(fields,16));
        }
        throw new ArgumentOutOfRangeException(nameof(command));
    }

    internal static bool IsOrdinaryList(ReadOnlySpan<byte> body)=>body.Length is >=1 and <=16&&body.IndexOfAnyExcept((byte)0)<0;

    private static ReadOnlySpan<byte> ReadOrdinary(ReadOnlySpan<byte> body,int size)
    {
        var fields=ReadExact(body,size);
        if(fields[0]!=0)throw new InvalidDataException("The request does not use the ordinary auction window");
        return fields;
    }

    private static ReadOnlySpan<byte> ReadExact(ReadOnlySpan<byte> body,int size)
    {
        if(body.Length<size||body.Length-size>=16||body[size..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Invalid 100 auction request length or cipher padding");
        return body[..size];
    }

    private static int Int(ReadOnlySpan<byte> body,int offset)=>BinaryPrimitives.ReadInt32LittleEndian(body[offset..]);
    private static NativeAuctionListingKey Key(ReadOnlySpan<byte> body,int offset)=>new(BinaryPrimitives.ReadUInt64LittleEndian(body[offset..]));
}
