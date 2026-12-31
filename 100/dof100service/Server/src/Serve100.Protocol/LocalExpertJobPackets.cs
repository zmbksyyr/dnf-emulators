namespace Serve100.Protocol;

public sealed record LocalExpertProduceRequest(uint Recipe,ushort Count,ushort Catalyst);
public sealed record LocalExpertJobView(byte Abandoned,byte Job,IReadOnlyList<uint> Recipes,uint Grade,uint Endurance)
{
    /// <summary>附魔师已能处理的卡片品级。</summary>
    public IReadOnlyList<byte> CardGrades {get;init;}=[];
}
/// <summary>Kind：0 分解机，3 附魔机。价格是每件装备（或每次附魔）的费用。</summary>
public sealed record LocalExpertStallRequest(byte Kind,uint Fee,ushort X,ushort Y,ushort PlacementToken=ushort.MaxValue);
public sealed record LocalExpertStallView(byte Kind,ushort Owner,byte Grade,uint Town,uint Area,ushort X,ushort Y,uint Fee,IReadOnlyList<byte> CardGrades);

/// <summary>副职业：N205 状态，C236 维修、C238 制作、C239 放弃、C240 升级、C593 附魔、C603 附魔机维修、C235 分解机分解，
/// C590 开摊、C591 访问、C592 收摊，N525/N526 向同场景玩家显示和撤掉摊位。</summary>
public static class LocalExpertJobPackets
{
    public const ushort DetailsOpcode=205,RepairOpcode=236,ProduceOpcode=238,GiveUpOpcode=239,UpgradeOpcode=240,EnchantOpcode=593,
        EnchanterRepairOpcode=603,SelfDisassemblyOpcode=235,StallOpenOpcode=590,StallVisitOpcode=591,StallCloseOpcode=592,
        StallNoticeOpcode=525,StallRemoveOpcode=526,StallUpdateOpcode=531,ExtractOpcode=408;
    public const byte DisassemblyStall=0,EnchantStall=3;

    public static void ReadEmpty(ReadOnlySpan<byte> body){if(body.IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Expert machine request carries unexpected data");}
    public static LocalExpertProduceRequest ReadProduce(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(Padded(body,8));
        var request=new LocalExpertProduceRequest(r.U32(),r.U16(),r.U16());
        if(request.Recipe is 0 or >int.MaxValue||request.Count==0)throw new ProtocolException("Invalid expert production request");
        return request;
    }
    public static LocalEquipmentExpertEnchantRequest ReadEnchant(ReadOnlySpan<byte> body)=>LocalEquipmentCraftPackets.ReadExpertEnchant(Padded(body,13));
    // 04A09778..04A097B3 首字节由工具种类映射为副职业 1、2 或 4，03B479CB 写六个有效字节。
    public static (byte Job,ushort Tool,ushort Source) ReadExtract(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (6 or 16))throw new ProtocolException("C408 requires a single extraction target");
        var r=new PacketReader(Padded(body,6));
        byte job=r.U8();ushort tool=r.U16();byte space=r.U8();ushort source=r.U16();
        if(job is not (1 or 2 or 4)||tool is not (>=3 and <=8 or >=65 and <=120)||space!=0||source is <9 or >64)
            throw new ProtocolException("Invalid C408 job, tool or equipment position");
        return (job,tool,source);
    }
    // 033C5D30 成功后逐条读取奖励的实际格、物品号和本次增量，最后只移除一件源装备。
    public static byte[] Extracted(ushort source,IReadOnlyList<(ushort Slot,uint Template,uint Granted)> grants)
    {
        if(grants.Count is <1 or >255||grants.Any(g=>g.Template==0||g.Granted==0))
            throw new ProtocolException("Invalid extraction rewards");
        var writer=new PacketWriter().U8(1).U8(0).U16(source).U8((byte)grants.Count);
        foreach(var grant in grants)writer.U16(grant.Slot).U32(grant.Template).U32(grant.Granted);
        return writer.Bytes();
    }
    public static (ushort Owner,ushort[] Slots) ReadSelfDisassembly(ReadOnlySpan<byte> body)
    {
        if(body.Length<4||body[2]!=0||body[3] is <1 or >56)throw new ProtocolException("Self disassembly length/count/list mismatch");
        var r=new PacketReader(Padded(body,4+2*body[3]));
        ushort owner=r.U16();r.U8();
        var slots=new ushort[r.U8()];
        for(int i=0;i<slots.Length;i++)slots[i]=r.U16();
        if(slots.Any(x=>x is <9 or >64)||slots.Distinct().Count()!=slots.Length)throw new ProtocolException("Self disassembly slots are invalid or repeated");
        return (owner,slots);
    }
    // 原生请求可能补零到固定块长。
    private static ReadOnlySpan<byte> Padded(ReadOnlySpan<byte> body,int length)
        =>body.Length>=length&&body[length..].IndexOfAnyExcept((byte)0)<0?body[..length]:throw new ProtocolException("Expert job request length mismatch");

    // 职业等级按“长度+单字节”写入，等级为 0 时长度为 0；它只是客户端回显，服务端以存档为准。最后的 U16 未使用。
    public static LocalExpertStallRequest ReadStall(ReadOnlySpan<byte> body)
    {
        if(body.Length<15||body[0] is not (DisassemblyStall or EnchantStall))throw new ProtocolException("Expert stall kind or length is invalid");
        uint length=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if(length>1)throw new ProtocolException("Expert stall grade length is invalid");
        var r=new PacketReader(Padded(body,15+(int)length)[(5+(int)length)..]);
        return new(body[0],r.U32(),r.U16(),r.U16(),r.U16());
    }
    public static ushort ReadStallOwner(ReadOnlySpan<byte> body)
    {
        ushort owner=new PacketReader(Padded(body,2)).U16();
        return owner!=0?owner:throw new ProtocolException("Expert stall owner is absent");
    }
    public static byte[] StallOpened()=>[1];
    public static byte[] StallVisited(LocalExpertStallView stall,bool self,uint endurance)
        =>stall.Kind==DisassemblyStall
            ?new PacketWriter().U8(1).U8(stall.Kind).U8(stall.Grade).U32(self?0:stall.Fee).U32(endurance).Bytes()
            :new PacketWriter().U8(1).U8(stall.Kind).U16(stall.Owner).U32(endurance).Bytes();
    public static byte[] StallShown(LocalExpertStallView stall,ushort placementToken=ushort.MaxValue)
    {
        var writer=new PacketWriter().U8(stall.Kind).U16(stall.Owner).U32(1).U8(stall.Grade).U32(stall.Town).U32(stall.Area)
            .U16(stall.X).U16(stall.Y).U32(stall.Fee).U8(placementToken==ushort.MaxValue?(byte)1:(byte)2);
        if(stall.Kind==EnchantStall)
        {
            writer.U8(checked((byte)stall.CardGrades.Count));
            foreach(byte grade in stall.CardGrades)writer.U8(grade);
        }
        return writer.Bytes();
    }
    /// <summary>N531 摊位等级/卡片品级更新：kind / owner / level DSTR / kind3 追加品级列表。</summary>
    public static byte[] StallUpdated(LocalExpertStallView stall)
    {
        var writer=new PacketWriter().U8(stall.Kind).U16(stall.Owner).U32(1).U8(stall.Grade);
        if(stall.Kind==EnchantStall)
        {
            writer.U8(checked((byte)stall.CardGrades.Count));
            foreach(byte grade in stall.CardGrades)writer.U8(grade);
        }
        return writer.Bytes();
    }
    public static byte[] StallRemoved(ushort owner)=>new PacketWriter().U16(owner).Bytes();

    // 放弃次数、职业；1/2/4 带配方；1 另带已学卡片品级；1/3 带机器等级和耐久。
    public static byte[] Details(LocalExpertJobView view)
    {
        if(view.Job>4||view.Recipes.Count>255)throw new ProtocolException("Invalid expert job projection");
        var writer=new PacketWriter().U8(view.Abandoned).U8(view.Job);
        if(view.Job is 1 or 2 or 4)
        {
            writer.U8((byte)view.Recipes.Count);
            foreach(uint recipe in view.Recipes)writer.U32(recipe);
            if(view.Job==1)
            {
                writer.U8(checked((byte)view.CardGrades.Count));
                foreach(byte grade in view.CardGrades)writer.U8(grade);
            }
        }
        if(view.Job is 1 or 3)writer.U32(view.Grade).U32(view.Endurance);
        return writer.Bytes();
    }
    public static byte[] Repaired(uint gold,uint endurance)=>new PacketWriter().U8(1).U32(gold).U32(endurance).Bytes();
    public static byte[] MachineUpgraded(uint gold,uint grade,uint endurance)=>new PacketWriter().U8(1).U32(gold).U32(grade).U32(endurance).Bytes();
    // 客户端自己把耐久补满，金币由随后的背包包刷新。
    public static byte[] EnchanterRepaired()=>[1];
    public static byte[] GaveUp(uint gold,byte count)=>new PacketWriter().U8(1).U32(gold).U8(count).Bytes();
    public static byte[] Produced(uint item,uint quantity,uint successes,uint failed,byte experience)
        =>new PacketWriter().U8(1).U8(1).U32(item).U32(quantity).U32(successes).U32(failed).U8(experience).Raw(new byte[13]).Bytes();
    // 成败、金币、U8、机器耐久、附魔师等级、最高卡片品级；等级变化时客户端把品级加入可用列表。
    public static byte[] Enchanted(bool success,uint gold,uint endurance,uint rank,uint cardGrade)
        =>new PacketWriter().U8(1).U8(success?(byte)1:(byte)0).U32(gold).U8(0).U32(endurance).U32(rank).U32(cardGrade).Bytes();
    public static byte[] RecipeLearned(ushort slot,uint instance,uint item)=>new PacketWriter().U8(1).U16(slot).U8(0).U32(instance).U32(item).Bytes();
    public static byte[] SelfDisassembled(ushort owner,IReadOnlyList<ushort> slots,IReadOnlyList<(ushort Slot,uint Template,uint Granted)> grants,uint gold,uint endurance)
        =>new PacketWriter().Raw(LocalCommercePackets.Disassembled(0,owner,slots,grants)).U32(gold).U32(endurance).Bytes();
    // ACK34 奖励种类 20：副职业编号加两套技能页。
    public static byte[] Learned(ushort quest,uint experience,byte job,IReadOnlyList<LocalSkillWireRow> first,IReadOnlyList<LocalSkillWireRow> second)
    {
        var writer=new PacketWriter().U8(1).U16(quest).U8(0).U32(experience).U8(0).U8(20).U8(job);
        foreach(var page in new[]{first,second})
        {
            writer.U8(checked((byte)page.Count));
            foreach(var row in page.OrderBy(x=>x.Id))writer.U8(checked((byte)row.Slot)).U16(row.Id).U8(row.Level);
        }
        return writer.Bytes();
    }
    public static byte[] Rejected(ushort error=19)=>new PacketWriter().U8(0).U16(error).Bytes();
    /// <summary>C238 的拒绝回包固定 16 字节；C593 等仍按 8 字节对齐。</summary>
    public static byte[] RejectedProduce(ushort error=19)=>new PacketWriter().U8(0).U16(error).Raw(new byte[13]).Bytes();
}
