namespace Serve100.Protocol;

public sealed record LocalExpertProduceRequest(uint Recipe,ushort Count,ushort Catalyst);
public sealed record LocalExpertJobView(byte Abandoned,byte Job,IReadOnlyList<uint> Recipes,uint Grade,uint Endurance);

/// <summary>副职业：N205 状态，C236 维修、C238 制作、C239 放弃、C240 升级、C593 附魔、C603 道具维修、C235 自助分解。</summary>
public static class LocalExpertJobPackets
{
    public const ushort DetailsOpcode=205,RepairOpcode=236,ProduceOpcode=238,GiveUpOpcode=239,UpgradeOpcode=240,EnchantOpcode=593,
        KitRepairOpcode=603,SelfDisassemblyOpcode=235;

    public static void ReadEmpty(ReadOnlySpan<byte> body){if(body.IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Expert machine request carries unexpected data");}
    public static LocalExpertProduceRequest ReadProduce(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(Padded(body,8));
        var request=new LocalExpertProduceRequest(r.U32(),r.U16(),r.U16());
        if(request.Recipe is 0 or >int.MaxValue||request.Count==0)throw new ProtocolException("Invalid expert production request");
        return request;
    }
    public static LocalEquipmentExpertEnchantRequest ReadEnchant(ReadOnlySpan<byte> body)=>LocalEquipmentCraftPackets.ReadExpertEnchant(Padded(body,13));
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

    // 0x143089D70：放弃次数、职业；1/2/4 带配方；1 另带卡片附加分类；1/3 带机器等级和耐久。
    public static byte[] Details(LocalExpertJobView view)
    {
        if(view.Job>4||view.Recipes.Count>255)throw new ProtocolException("Invalid expert job projection");
        var writer=new PacketWriter().U8(view.Abandoned).U8(view.Job);
        if(view.Job is 1 or 2 or 4)
        {
            writer.U8((byte)view.Recipes.Count);
            foreach(uint recipe in view.Recipes)writer.U32(recipe);
            if(view.Job==1)writer.U8(0);
        }
        if(view.Job is 1 or 3)writer.U32(view.Grade).U32(view.Endurance);
        return writer.Bytes();
    }
    public static byte[] Repaired(uint gold,uint endurance)=>new PacketWriter().U8(1).U32(gold).U32(endurance).Bytes();
    public static byte[] MachineUpgraded(uint gold,uint grade,uint endurance)=>new PacketWriter().U8(1).U32(gold).U32(grade).U32(endurance).Bytes();
    public static byte[] KitRepaired()=>[1];
    public static byte[] GaveUp(uint gold,byte count)=>new PacketWriter().U8(1).U32(gold).U8(count).Bytes();
    public static byte[] Produced(uint item,uint quantity,uint successes,uint failed,byte experience)
        =>new PacketWriter().U8(1).U8(1).U32(item).U32(quantity).U32(successes).U32(failed).U8(experience).Bytes();
    // 0x14302D1F0 依次读：成败、U32（未使用）、U8、耐久、配方等级提示、卡片。
    public static byte[] Enchanted(bool success,uint card,uint endurance)
        =>new PacketWriter().U8(1).U8(success?(byte)1:(byte)0).U32(card).U8(0).U32(endurance).U32(0).U32(card).Bytes();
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
    public static byte[] Rejected(ushort error=20)=>new PacketWriter().U8(0).U16(error).Bytes();
}
