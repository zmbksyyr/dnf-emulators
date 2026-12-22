namespace Serve100.Protocol;

public sealed record LocalRaidCardItem(uint Template,ushort Quantity,uint Extra=0);
public sealed record LocalRaidCard(ushort Actor,string Name,IReadOnlyList<LocalRaidCardItem> Items);

public static partial class LocalRaidPackets
{
    public const ushort MovieReportOpcode=651,SkipMovieOpcode=586,CardsOpcode=587,MovieOpcode=588;

    // C651 is a playback report, not a reward claim. The rest is native zero padding.
    public static bool ReadMovieCompleted(ReadOnlySpan<byte> body)
    {
        if(body.Length is <1 or >16||body[0]>1||body[1..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid raid movie action");
        return body[0]==1;
    }

    public static byte[] RewardMovie(bool ozma,bool final,uint elapsedSeconds)
        =>new PacketWriter(10).U8(0).U8(final?(byte)1:(byte)0).U32(elapsedSeconds).U16(0).U8(0)
            .U8(ozma?(byte)0:(byte)1).Bytes();

    // CH78 超时 N588 首字节为 1。C651 播完后仍为 N574 状态 3，直到 C657 离团。
    public static byte[] GuideFailureMovie(byte phase,ushort deaths)
        =>new PacketWriter(10).U8(1).U8(phase).U32(GuideSeconds).U16(deaths).U16(0).Bytes();
    public static byte[] GuideFailureState(byte phase)=>[3,phase];

    public static byte[] RewardCards(byte kind,IReadOnlyList<LocalRaidCard> rows)
    {
        if(kind is not (0 or 1 or 3)||rows.Count is <1 or >20||rows.Select(row=>row.Actor).Distinct().Count()!=rows.Count)
            throw new ProtocolException("Invalid raid card roster");
        var writer=new PacketWriter().U8(kind).U8((byte)rows.Count);
        foreach(var row in rows)
        {
            if(row.Items.Count>byte.MaxValue)throw new ProtocolException("Too many raid card items");
            // Status and style are ordinary. The mail does not attest a gold card.
            writer.U16(Actor(row.Actor)).U8(0).Block(EncodeText(row.Name,MaximumNameBytes)).U8(0).U8((byte)row.Items.Count);
            foreach(var item in row.Items)
            {
                if(item.Template is 0 or >int.MaxValue||item.Quantity==0)
                    throw new ProtocolException("Invalid raid card reward");
                writer.U8(0).U32(item.Template).U16(item.Quantity).U8(0).U32(item.Extra).U32(0);
            }
        }
        return writer.Bytes();
    }

    public static byte[] RewardState(bool completed,bool final)=>[completed?(byte)4:(byte)3,final?(byte)1:(byte)0];
}
