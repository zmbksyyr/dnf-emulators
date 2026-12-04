using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

internal static class RaidBiddingClient100Wire
{
    // The CN100 22c4e0 constructor binds these through separate notification
    // and command reply registries. C1901 is unrelated to ordinary C185.
    internal const ushort BidOpcode=1901,StartOpcode=2067,ItemsOpcode=2068,JoinStateOpcode=2069;
    internal const int MaximumMembers=12,MaximumItems=5;
    // N574 dispatch (2d415e7 -> 22f4a0). State 8 opens window 31e after
    // looking up the local participant. N2068 alone only builds the item list.
    internal enum Scene:byte { Preview=8, Bidding=9, Intermission=10, Finished=11 }
    internal static (ushort Opcode,byte[] Body) SceneChange(Scene scene)=>
        (LateRaidBoard100.StateOpcode,LateRaidBoard100.State((byte)scene,1));
    internal enum BidStatus : byte { Leading, Sold, Unsold }
    internal readonly record struct BidRequest(bool Manual,int Gold);
    internal readonly record struct Item(int Template,int Count,byte Flags=0);
    internal readonly record struct Participant(ushort Actor,bool Joined);

    // 2312c9..2312ed writes an inverted auto-bid flag and the total bid.
    // There is no item or actor in this request. The caller must resolve the
    // active lot and authenticated member from the connection.
    internal static BidRequest ReadBid(ReadOnlySpan<byte> body)
    {
        if(body.Length is <5 or >20||body[0]>1||body[5..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Invalid raid bid request or cipher padding");
        int gold=BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
        if(gold<=0)throw new InvalidDataException("The raid bid does not name a positive amount");
        return new(body[0]==1,gold);
    }

    // 22d3b0 reads three u32s; 2306f5 compares the first with the
    // next item's template and 23073b puts the third into its opening price.
    internal static byte[] Start(int template,int extra,int openingGold)
    {
        if(template<=0||openingGold<=0)throw new InvalidDataException("Invalid raid auction lot");
        byte[] body=new byte[12];
        I32(body,0,template);I32(body,4,extra);I32(body,8,openingGold);
        return body;
    }

    // 22d060 reads the row count and a template, item count, and packed flag.
    internal static byte[] Items(IReadOnlyList<Item> rows)
    {
        if(rows.Count>MaximumItems)throw new InvalidDataException("Too many Ozma auction lots");
        byte[] body=new byte[4+rows.Count*9];
        I32(body,0,rows.Count);
        int offset=4;
        foreach(var row in rows)
        {
            if(row.Template<=0||row.Count<=0)throw new InvalidDataException("Invalid raid auction item");
            I32(body,offset,row.Template);I32(body,offset+4,row.Count);body[offset+8]=row.Flags;
            offset+=9;
        }
        return body;
    }

    // 22d1b0 builds a map from actor to a one-byte participation value.
    internal static byte[] JoinState(IReadOnlyList<Participant> rows)
    {
        if(rows.Count>MaximumMembers)throw new InvalidDataException("Too many Ozma auction members");
        byte[] body=new byte[4+rows.Count*3];
        I32(body,0,rows.Count);
        var seen=new HashSet<ushort>();
        int offset=4;
        foreach(var row in rows)
        {
            if(row.Actor==0||!seen.Add(row.Actor))throw new InvalidDataException("Invalid raid auction member");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset),row.Actor);
            body[offset+2]=row.Joined?(byte)1:(byte)0;
            offset+=3;
        }
        return body;
    }

    // C1901 at 22cde9 reads the actor, then 4fb41d0 consumes a u32 byte
    // length and the game-encoded name before the lot and the three prices.
    // 231510 stores the third price as the current highest bid.
    internal static byte[] BidUpdate(ushort actor,string? winnerName,byte lot,int displayGold,int extra,int highestGold,BidStatus status)
    {
        byte[] name=NativeRoleFriends.GameNames.GetBytes(winnerName??string.Empty);
        if(lot>=MaximumItems||status>BidStatus.Unsold||
           (status==BidStatus.Unsold?actor!=0||name.Length!=0||displayGold!=0||highestGold!=0:
                actor==0||name.Length is 0 or >=32||string.IsNullOrWhiteSpace(winnerName)||winnerName.Any(char.IsControl)||displayGold<=0||highestGold<=0))
            throw new InvalidDataException("Inconsistent raid auction bid update");
        byte[] body=new byte[21+name.Length];
        body[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),actor);
        I32(body,3,name.Length);
        name.CopyTo(body,7);
        int offset=7+name.Length;
        body[offset]=lot;I32(body,offset+1,displayGold);I32(body,offset+5,extra);I32(body,offset+9,highestGold);body[offset+13]=(byte)status;
        return body;
    }

    internal static byte[] NoActiveAuction()=>[0,19,0];
    private static void I32(byte[] body,int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),value);
}
