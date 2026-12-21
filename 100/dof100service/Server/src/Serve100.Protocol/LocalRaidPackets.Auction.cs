using System.Buffers.Binary;

namespace Serve100.Protocol;

public static partial class LocalRaidPackets
{
    public const ushort BidOpcode=1901,AuctionStartOpcode=2067,AuctionItemsOpcode=2068,AuctionJoinOpcode=2069;
    public enum AuctionStatus:byte { Leading,Sold,Unsold }
    public enum AuctionScene:byte { Preview=8,Bidding=9,Intermission=10,Finished=11 }

    // C1901 carries only the amount and manual flag. The seat and lot come from the room.
    public static (bool Manual,int Gold) ReadBid(ReadOnlySpan<byte> body)
    {
        if(body.Length is <5 or >20||body[0]>1||body[5..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid raid bid body");
        int gold=BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
        if(gold<1)throw new ProtocolException("Invalid raid bid price");
        return(body[0]==1,gold);
    }

    public static byte[] AuctionState(AuctionScene scene)=>scene is >=AuctionScene.Preview and <=AuctionScene.Finished
        ?[(byte)scene,1]:throw new ProtocolException("Invalid auction scene");

    public static byte[] AuctionStart(uint template,int opening)
    {
        if(template is 0 or >int.MaxValue||opening<=0)throw new ProtocolException("Invalid raid lot");
        return new PacketWriter(12).U32(template).U32(0).U32((uint)opening).Bytes();
    }

    public static byte[] AuctionItems(IReadOnlyList<(uint Template,uint Count)> rows)
    {
        if(rows.Count>5||rows.Any(r=>r.Template is 0 or >int.MaxValue||r.Count is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid raid auction item list");
        var writer=new PacketWriter(4+9*rows.Count).U32((uint)rows.Count);
        foreach(var row in rows)writer.U32(row.Template).U32(row.Count).U8(0);
        return writer.Bytes();
    }

    public static byte[] AuctionJoin(IReadOnlyList<(ushort Actor,bool Joined)> rows)
    {
        if(rows.Count>12||rows.Select(r=>r.Actor).Distinct().Count()!=rows.Count)
            throw new ProtocolException("Invalid raid auction roster");
        var writer=new PacketWriter(4+3*rows.Count).U32((uint)rows.Count);
        foreach(var row in rows)writer.U16(Actor(row.Actor)).U8(row.Joined?(byte)1:(byte)0);
        return writer.Bytes();
    }

    public static byte[] AuctionUpdate(ushort actor,string name,byte lot,int gold,AuctionStatus status)
    {
        if(lot>=5||status>AuctionStatus.Unsold||(status==AuctionStatus.Unsold
            ?actor!=0||name.Length!=0||gold!=0:actor is 0 or ushort.MaxValue||gold<=0))
            throw new ProtocolException("Inconsistent raid bid result");
        byte[] bytes=status==AuctionStatus.Unsold?[]:EncodeText(name,31);
        return new PacketWriter(21+bytes.Length).U8(1).U16(actor).Block(bytes).U8(lot)
            .U32((uint)gold).U32(0).U32((uint)gold).U8((byte)status).Bytes();
    }
}
