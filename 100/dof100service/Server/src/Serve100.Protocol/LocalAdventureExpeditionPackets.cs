using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

// C433 远征状态区域的待命候选行。3060 成功样本中只出现过满级角色，行内为：
// U16 选角序号、U32 名字节数 + 名字字节、U32 等级、U8 职业、U8 成长分支（GrowType 低四位）、U8 状态。
public sealed record LocalAdventureExpeditionCandidate(ushort Selector,string Name,uint Level,byte Job,byte Grow,byte Status=3);

// 3060 的 C433 成功回包有两种已证形状：112 字节（区域 0 无候选）和 136 字节（区域 0 多一名 22 字节候选）。
// 136 字节对应 9 字节名字；候选行随名字长度变化（行 = 13 个固定字节 + 名字），其余布局不变：
// 在区域 0 成员计数 0→1、追加候选行，并在七区域表末尾多出两个零字节；区域 1–6 的属性逐字节沿用基线模板。
// 属性集合随样本不同而轮换，公式未证实，因此基线模板完全由调用方给出，不自行推导属性。
public static class LocalAdventureExpeditionPackets
{
    public const ushort InfoOpcode=433;
    public const int TemplateLength=112,SampleCandidateLength=136,CandidateFixedBytes=13,TrailingExtraBytes=2;
    public const int MaximumNameBytes=30,MaximumLevel=100;
    private const int AreaCountOffset=1,FirstCandidateOffset=15,FirstMemberCountOffset=13;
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

    /// <summary>
    /// 把已证的 112 字节基线模板投影为带一名候选的 136 字节形状（9 字节名字；名字变长/变短时长度随之变化）。
    /// 无候选时原样返回 112 字节模板副本。区域 0 的候选计数、候选行与末尾两个零字节是唯一变化，区域 1–6 原样保留。
    /// </summary>
    public static byte[] Info(ReadOnlySpan<byte> template,LocalAdventureExpeditionCandidate? candidate=null)
    {
        if(template.Length!=TemplateLength||template[0]!=1||template[AreaCountOffset]!=7
            ||BinaryPrimitives.ReadUInt16LittleEndian(template[FirstMemberCountOffset..])!=0)
            throw new ProtocolException("Invalid expedition state template");
        if(candidate is null)return template.ToArray();
        var row=candidate;
        if(row.Level is 0 or >MaximumLevel||row.Job>15||row.Grow>15||!CanName(row.Name))
            throw new ProtocolException("Invalid expedition candidate");
        byte[] name;
        try{name=Text.GetBytes(row.Name);}
        catch(EncoderFallbackException){throw new ProtocolException("Expedition candidate name cannot be encoded");}
        int length=TemplateLength+CandidateFixedBytes+name.Length+TrailingExtraBytes;
        var body=new byte[length];
        // 成功字节、区域数、区域 0 的头/状态/起止时间/属性数沿用模板；成员计数由 0 改为 1。
        template[..FirstCandidateOffset].CopyTo(body);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(FirstMemberCountOffset),1);
        int at=FirstCandidateOffset;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),row.Selector);at+=2;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at),(uint)name.Length);at+=4;
        name.CopyTo(body.AsSpan(at));at+=name.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at),row.Level);at+=4;
        body[at++]=row.Job;body[at++]=row.Grow;body[at++]=row.Status;
        // 区域 1–6 连同模板末尾的一个零字节原样搬入；136 形状（9 字节名字）在其后还多两个零字节，
        // 即尾部由 1 个零变成 3 个零（1 + 2×候选数）。
        template[FirstCandidateOffset..].CopyTo(body.AsSpan(at));at+=TemplateLength-FirstCandidateOffset;
        if(length-at!=TrailingExtraBytes)throw new InvalidOperationException("Expedition tail length drifted");
        return body;
    }
}
