using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>典藏版 Packets.AdventureElite：N1382 的角色资料不是完整的 N2，装备行采用本客户端原生投影。</summary>
public static class LocalBlackCrowElitePackets
{
    public const ushort Load=1810,Details=1382,Actors=1887,Group=2;
    public static ushort Read(ReadOnlySpan<byte> body)=>body.Length==2?BinaryPrimitives.ReadUInt16LittleEndian(body)
        :throw new ProtocolException("Elite party must select one group");
    public static byte[] Characters(ushort owner,IReadOnlyList<(byte Slot,LocalCharacterView Actor)> members)
        =>Characters(owner,members,100);
    public static byte[] EmpirePartner(ushort owner,LocalCharacterView partner)=>Characters(owner,[(1,partner)],90);
    private static byte[] Characters(ushort owner,IReadOnlyList<(byte Slot,LocalCharacterView Actor)> members,byte minimumLevel)
    {
        if(owner==0||members.Count is <1 or >3||members.Select(m=>m.Slot).Distinct().Count()!=members.Count
            ||members.Select(m=>m.Actor.Id).Distinct().Count()!=members.Count)throw new ProtocolException("Invalid elite roster");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        var writer=new PacketWriter().U8(1).U16(owner).U8((byte)members.Count);
        foreach(var (slot,c) in members)
        {
            var name=encoding.GetBytes(c.Name);
            if(slot>=3||c.Id==0||name.Length is 0 or >30||c.Stats.Length!=LocalEntryPackets.StatsBytes||c.Level<minimumLevel||c.Level>100)
                throw new ProtocolException("Invalid elite character");
            writer.U8(slot).Block(name).U16(c.Id).U8(c.Level).U8(c.Job).U8(c.GrowType).Raw(new byte[7])
                .Block(c.Stats).Raw(new byte[14]).U8(c.EquipmentSlotMask);
            var worn=c.Worn.ToList();
            if(c.Weapon is {} weapon&&!worn.Any(w=>w.Slot==12))
                worn.Add(new(12,weapon.TemplateId,weapon.QualitySeed,weapon.Durability,new byte[119]));
            if(worn.Count>32||worn.Select(w=>w.Slot).Distinct().Count()!=worn.Count)
                throw new ProtocolException("Invalid elite equipment");
            writer.U8((byte)worn.Count);
            foreach(var row in worn.OrderBy(w=>w.Slot))
            {
                LocalEquipmentPackets.Validate(row);
                writer.Raw(LocalEquipmentPackets.NativeActorRow(row));
            }
            // 启用技能由编成槽保存；这里与原服一致，传角色本人真正学过的技能及快捷栏。
            var skills=c.Skills.Where(s=>s.Level!=0&&s.Id<512).OrderBy(s=>s.Id).ToArray();
            if(skills.Length>255||skills.Select(s=>s.Id).Distinct().Count()!=skills.Length)
                throw new ProtocolException("Invalid elite skills");
            writer.Raw(new byte[8]).U8((byte)skills.Length).U8(0);
            foreach(var skill in skills)
                writer.U8(skill.Slot<255?(byte)skill.Slot:byte.MaxValue).U16(skill.Id).U8(skill.Level);
            writer.U32(0).Raw(new byte[37]);
        }
        return writer.Bytes();
    }
}
