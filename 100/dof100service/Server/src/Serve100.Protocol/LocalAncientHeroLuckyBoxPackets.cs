namespace Serve100.Protocol;

public sealed record LocalAncientHeroLuckyBoxRequest(byte Mode,ushort SourceSlot,uint SourceTemplateId,
    int SelectedBoxIndex,ReadOnlyMemory<byte> NativePrefix);

public sealed record LocalAncientHeroLuckyBoxReward(byte BoxType,byte ResultGrade,uint TemplateId,uint Count,
    uint LimitedTemplateId=0,uint LimitedCount=0);

/// <summary>Matched native C1829/C1830/C1831 and N1987; unrelated to keyed C1122 boxes.</summary>
public static class LocalAncientHeroLuckyBoxPackets
{
    public static LocalAncientHeroLuckyBoxRequest ReadOpen(ReadOnlySpan<byte> body)
    {
        if(body.Length!=24)throw new ProtocolException("Ancient hero lucky-box request must contain24 bytes");
        var reader=new PacketReader(body);
        // Native00652CBD/00654DA5 copy a stack struct including13 opaque bytes.
        // A real C1829 contains nonzero values here: neither padding nor authorization.
        byte[] prefix=reader.Raw(13).ToArray();
        byte mode=reader.U8();ushort slot=reader.U16();uint template=reader.U32();int selected=reader.I32();reader.End();
        ValidateSelection(mode,selected);
        if(slot is 0 or ushort.MaxValue||template is 0 or >int.MaxValue)
            throw new ProtocolException("Invalid ancient hero lucky-box source");
        return new(mode,slot,template,selected,prefix);
    }

    public static ReadOnlyMemory<byte> ReadFinish(ReadOnlySpan<byte> body)
    {
        // Both00652ED0 and00655655 copy exactly the13-byte opaque prefix, no item fields.
        if(body.Length!=13)throw new ProtocolException("Ancient hero lucky-box finish must contain13 bytes");
        return body.ToArray();
    }

    // C1831 copies 13 opaque bytes. Neither the account nor the gauge comes from this request.
    public static void ReadGaugeQuery(ReadOnlySpan<byte> body)
    {
        if(body.Length!=13)throw new ProtocolException("Ancient hero lucky-box gauge query must contain 13 bytes");
    }

    public static byte[] Opened(byte mode,int selectedBoxIndex,int treasureGauge,
        IReadOnlyList<LocalAncientHeroLuckyBoxReward> rewards)
    {
        ValidateSelection(mode,selectedBoxIndex);
        if(treasureGauge<0||rewards.Count!=(mode==0?1:10))
            throw new ProtocolException("Invalid ancient hero lucky-box committed result");
        //00659430 reads193 bytes after the shared success flag. The error field is
        // part of that fixed result structure, not the shared failure's U16 code.
        var writer=new PacketWriter(194).U8(1).U8(mode).I32(0).I32(selectedBoxIndex).I32(treasureGauge);
        foreach(var reward in rewards)
        {
            //00658E36/00658E3F decrement the two one-based enum values before lookup.
            //00658F33/00659077 pass the two counts straight to the icon setter:
            //the owner supplies final awarded quantities, including any proven bonus.
            if(reward.BoxType is <1 or >4||reward.ResultGrade is <1 or >4
                ||reward.TemplateId is 0 or >int.MaxValue||reward.Count is 0 or >int.MaxValue
                ||reward.LimitedTemplateId>int.MaxValue||reward.LimitedCount>int.MaxValue
                ||(reward.LimitedTemplateId==0)!=(reward.LimitedCount==0))
                throw new ProtocolException("Invalid ancient hero lucky-box reward row");
            writer.U8(reward.BoxType).U8(reward.ResultGrade).U32(reward.TemplateId).U32(reward.Count)
                .U32(reward.LimitedTemplateId).U32(reward.LimitedCount);
        }
        // Fixed10-row structure, including nine unused rows for a single open.
        return writer.Raw(new byte[(10-rewards.Count)*18]).Bytes();
    }

    // 点开箱后客户端锁住窗口等回包，失败时只有错误码 210 会弹提示并复位窗口；其他错误码会让窗口一直锁住。
    public const ushort WindowResetError=210;
    public static byte[] Rejected(ushort error=WindowResetError)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    //006593C0 consumes no further payload on either branch after the common result.
    public static byte[] Finished()=>[1];

    public static byte[] TreasureGauge(int value)
    {
        if(value<0)throw new ProtocolException("Invalid ancient hero lucky-box treasure gauge");
        return new PacketWriter(4).I32(value).Bytes();
    }

    private static void ValidateSelection(byte mode,int selected)
    {
        if(mode>1||selected<0||selected>9||(mode==0&&selected!=0))
            throw new ProtocolException("Unsupported ancient hero lucky-box mode or selection");
    }
}
