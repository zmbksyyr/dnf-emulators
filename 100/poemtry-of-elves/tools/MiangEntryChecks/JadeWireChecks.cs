using FreshRoot;
using System.Buffers.Binary;

internal static class JadeWireChecks
{
    public static void Run()
    {
        var catalog=MiangCatalog.Current;
        var codes=new Dictionary<string,byte>();
        void Check(bool ok,string message){if(!ok) throw new InvalidDataException(message);}
        foreach(bool real in new[]{true,false})
        {
            var defs=real?catalog.Data.RealOddOptions:catalog.Data.VirtualOddOptions;
            Check(defs.Length==(real?48:131),"odddata count");
            foreach(var opt in defs)
            {
                long item=catalog.Data.OddDefinitions.Values.First(o=>o.Real==real && o.Mounts[0]==opt.Mount).ItemId;
                byte[] raw=new byte[153];
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),(uint)item);
                raw[128]=opt.Id;
                raw[132]=unchecked((byte)opt.Minimum);
                var before=raw.ToArray();
                var packet=JadeWire.ForClient(raw);
                var id=packet[128];
                Check(id is >0 and <=134 and not 48,opt.Name);
                Check(codes.TryAdd(opt.Name,id)||codes[opt.Name]==id,"shared "+opt.Name);
                Check(raw.SequenceEqual(before) && packet[..128].SequenceEqual(raw[..128]) && packet[129..].SequenceEqual(raw[129..]),"mutation");
                var ground=Packets.GroundDeath(1,1,[new DungeonGroundDrop(1,1,item,1,1,Raw:raw)]);
                Check(ground.AsSpan(8+128,16).SequenceEqual(packet.AsSpan(128,16)),"ground");
                var preview=new byte[208];
                JadeInventory.AuctionFields(preview,raw);
                Check(preview.AsSpan(25+92,16).SequenceEqual(packet.AsSpan(128,16)),"preview");
                var row=new CharRow(1,"local",0,"local",100,11,JadeInventory.WriteState("{}",[new JadeItem(real?0:100,item,raw)]));
                Check(JadeInventory.Bag(row).AsSpan(3+128,16).SequenceEqual(packet.AsSpan(128,16)),"bag");
            }
        }
        Check(codes.Count==133 && codes.Values.Distinct().Count()==133,"enum collision");
        Check(codes["dool power"]==124 && codes["aura magical defence"]==121 &&
              codes["mp regen"]==34 && codes["increase damage"]==131 &&
              codes["decrease sleep"]==99 && codes["decrease hold"]==96,"known client IDs");
        var ticket=JadeInventory.CreateCompass(490015277);
        Check(ticket.SequenceEqual(JadeWire.ForClient(ticket)),"compass");
        var rng=new Random(1234);
        int count=0;
        foreach(var odd in catalog.Data.OddDefinitions.Values)
        for(int floor=1;floor<=18;floor++)
        {
            var raw=catalog.CreateOddRaw(odd.ItemId,floor,rng);
            var wire=JadeWire.ForClient(raw);
            var opts=odd.Real?catalog.Data.RealOddOptions:catalog.Data.VirtualOddOptions;
            for(int i=0;i<MiangCatalog.RarityRank(odd.Rarity);i++)
            {
                var def=opts[raw[128+i]-1];
                Check(codes[def.Name]==wire[128+i] && def.Mount==odd.Mounts[Math.Min(i,odd.Mounts.Length-1)],"mount");
            }
            count++;
        }
        Console.WriteLine($"PASS Jade wire 179 definitions / 133 ids, {count} item-floor cases");
    }
}
