using System.Collections.Generic;
using System.Linq;
namespace FreshRoot;

public static partial class Packets
{
    // N1360/N1361 的原生格式（对齐反编译 Serve100.dll 的
    // Serve100.Network.Builders.SkillSwitchPackets）：行 = [enabled U8 / part U8 /
    // list U8 / slot U16]，只发实际存在的行，不做 38 部位补全。
    // N1361 = U16 技能 + 行表；N1360 = 只有行表（增量）。
    private const byte SkillSwitchNoList=49;
    private static void PutSwitchRow(List<byte> list,byte enabled,int part,int sourceList,int slot)
    {
        list.Add(enabled);
        list.Add((byte)part);
        list.Add((byte)sourceList);
        Wire.PutU16(list,(ushort)slot);
    }

    // N1361 全量：U16 技能 + U8 行数 + 行。
    public static byte[] SkillSwitchAll(ushort skill,IReadOnlyList<CharStore.SwitchRow> rows)
    {
        var list=new List<byte>(3+rows.Count*5);
        Wire.PutU16(list,skill);
        list.Add((byte)rows.Count);
        foreach(var row in rows) PutSwitchRow(list,1,row.EquipSlot,row.List,row.Slot);
        return list.ToArray();
    }

    // N1360 全量行表：Mode1 之后把登记行重新投影回去用，只带行、不带技能。
    public static byte[] SkillSwitchRows(IReadOnlyList<CharStore.SwitchRow> rows)
    {
        var list=new List<byte>(1+rows.Count*5);
        list.Add((byte)rows.Count);
        foreach(var row in rows) PutSwitchRow(list,1,row.EquipSlot,row.List,row.Slot);
        return list.ToArray();
    }

    // N1360 增量：新增/变更行 enabled=1，被移除的部位 enabled=0 + list49/槽0xFFFF。
    public static byte[] SkillSwitchDelta(IReadOnlyList<CharStore.SwitchRow> before,IReadOnlyList<CharStore.SwitchRow> after)
    {
        var changed=new List<CharStore.SwitchRow>();
        foreach(var row in after)
        {
            var old=before.FirstOrDefault(x=>x.EquipSlot==row.EquipSlot);
            if(old==null||old.List!=row.List||old.Slot!=row.Slot||old.Item!=row.Item) changed.Add(row);
        }
        var removed=before.Where(old=>after.All(row=>row.EquipSlot!=old.EquipSlot)).ToList();
        var list=new List<byte>(1+(changed.Count+removed.Count)*5);
        list.Add((byte)(changed.Count+removed.Count));
        foreach(var row in changed) PutSwitchRow(list,1,row.EquipSlot,row.List,row.Slot);
        foreach(var row in removed) PutSwitchRow(list,0,row.EquipSlot,SkillSwitchNoList,ushort.MaxValue);
        return list.ToArray();
    }
}