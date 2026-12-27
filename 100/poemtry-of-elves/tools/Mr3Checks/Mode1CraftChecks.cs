using FreshRoot;
using static System.BitConverter;

internal static class Mode1CraftChecks
{
    internal static void Run()
    {
        var errors = new HashSet<string>();
        void Require(bool condition, string label) { if (!condition) errors.Add(label); }
        foreach (var template in new[] { S100LogBytes.TownUserInfo549, S100LogBytes.DungeonOp2_549 })
        foreach (var slot in new[] {11,12,17,20,25,32})
        foreach (var sockets in new[]{0,1,2})
        foreach (var seals in new[]{0,1,3})
        {
            const uint item = 101040587, card = 4123456;
            int key = 65536 + slot;
            var gems = Convert.FromHexString("0100020003000400");
            uint[] emblems = sockets == 0 ? null : Enumerable.Repeat(123u,sockets).ToArray();
            var craft = new Dictionary<int,CharStore.CraftState> {
                [key] = new(item,3,321,10,123456,"0102030405",Convert.ToHexString(gems),emblems,card)
            };
            var seal = new Dictionary<int,(byte,byte[],byte[],byte[])>();
            if(seals>0) seal[key]=((byte)seals,new byte[3],new byte[3],new byte[3]);
            var packet = Packets.Mode1WithEquipment([(slot,item)],template,null,seal,craft);
            int shift = sockets*4 + (seals==0 ? 0 : 3*seals+2);
            var row = packet.AsSpan(134,115+shift);
            Require(packet.Length==template.Length-230+shift && packet[133]==1,"row length");
            Require(row[9]==10 && ToUInt32(row[5..])==123456,"upgrade/quality");
            Require(ToUInt32(row[18..])==0,"avatar selection overwritten");
            Require(ToUInt32(row[22..])==card && row[26]==0,"enchant");
            Require(row[27]==3 && ToUInt16(row[28..])==321,"amplification");
            Require(row[35]==sockets && row[38+sockets*4]==seals,"vectors");
            Require(ToUInt32(row[(57+shift)..])==8 && row.Slice(61+shift,8).SequenceEqual(gems),"gems");
            Require(ToUInt32(row[(70+shift)..])==5 && row.Slice(74+shift,5).SequenceEqual(Convert.FromHexString("0102030405")),"myth block");
            Require(packet.AsSpan(249+shift).SequenceEqual(template.AsSpan(479)),"tail");
        }
        if(errors.Count!=0) throw new Exception(string.Join(", ",errors));
        Console.WriteLine("PASS town/dungeon equipment projection 108 cases");
    }
}
