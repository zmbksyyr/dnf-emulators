using System.Text;

namespace Serve100.Protocol;

// C433 远征状态区域 0 的待命候选行：U16 服务器组、U32 名字节数 + 名字、U32 等级、U8 职业、U8 转职（GrowType 低四位）、U8 状态。
// 成品服多次抓包里只列满级角色，两名满级角色就有两行，首字段都相同，和角色顺序无关。
public sealed record LocalAdventureExpeditionCandidate(ushort ServerGroup,string Name,uint Level,byte Job,byte Grow,byte Status=3);

// 应答：01、U8 区域数 7，然后每个区域为 U8 区域号、9 个零字节、U8 属性数、属性、U16 成员数、成员行。
// 区域 0 是待命候选，没有属性；区域 1..6 的属性每天轮换。
public static class LocalAdventureExpeditionPackets
{
    public const ushort InfoOpcode=433;
    public const int AreaCount=6,MaximumNameBytes=30,MaximumLevel=100,MaximumCandidates=100;
    private static readonly Encoding Text=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 与 0/2 名册的 CharacterEncoding 一致，角色名按 GB18030 落字节。
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // 名字须为 2–30 个编码字节；与 90CN rosterNameBytes 的 30 字节上限及本服建角名约束一致。
    public static bool CanName(string? name)
    {
        if(string.IsNullOrEmpty(name)||name.Any(char.IsControl))return false;
        try{return Text.GetByteCount(name) is >=2 and <=MaximumNameBytes;}
        catch(EncoderFallbackException){return false;}
    }

    public static byte[] Info(IReadOnlyList<byte[]> attributes,IReadOnlyList<LocalAdventureExpeditionCandidate> candidates)
    {
        if(attributes.Count!=AreaCount||attributes.Any(row=>row.Length is 0 or >255)||candidates.Count>MaximumCandidates)
            throw new ProtocolException("Invalid expedition state");
        var writer=new PacketWriter(8192).U8(1).U8(AreaCount+1).U8(0).Raw(new byte[9]).U8(0).U16((ushort)candidates.Count);
        int length=15;
        foreach(var row in candidates)
        {
            if(row.Level is 0 or >MaximumLevel||row.Job>15||row.Grow>15||!CanName(row.Name))
                throw new ProtocolException("Invalid expedition candidate");
            var name=Text.GetBytes(row.Name);
            writer.U16(row.ServerGroup).Block(name).U32(row.Level).U8(row.Job).U8(row.Grow).U8(row.Status);
            length+=13+name.Length;
        }
        for(int i=0;i<AreaCount;i++)
        {
            writer.U8((byte)(i+1)).Raw(new byte[9]).U8((byte)attributes[i].Length).Raw(attributes[i]).U16(0);
            length+=13+attributes[i].Length;
        }
        // 原生应答按 8 字节对齐补零。
        return writer.Raw(new byte[-length&7]).Bytes();
    }
}
