using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalWeiyangCraftPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang 234256 native craft probes, slot zero and success/reject ACKs",Craft);
        yield return ("Weiyang 234256 list 47 exchange, disassembly and 153-byte notices",Inventory);
        yield return ("Weiyang odd mounts, disassembly, two-input cost modes and seal quotes",Odd);
    }

    private static byte[] Probe(ushort op,byte[] body,ParseBodyProbe.ParseBody parse)
    {
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body);
        var probe=new ParseBodyProbe(parse);
        return NativeGameCodec.LengthCandidates(raw)
            .Select(c=>PacketCodec.Decode(c,TransportKind.Game,PacketDirection.ClientToServer))
            .First(probe.Accepts).Body;
    }

    private static Task Craft()
    {
        static LocalWeiyangCraftRequest Read(ushort op,string hex,int expected)
        {
            byte[] full=Convert.FromHexString(hex);
            var body=Probe(op,full,b=>LocalWeiyangCraftPackets.Read(op,b));
            Check.Equal(expected,body.Length);
            Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Read(op,body[..^1]));
            var parsed=LocalWeiyangCraftPackets.Read(op,body);
            Check.True(parsed.Items.SequenceEqual(LocalWeiyangCraftPackets.Read(op,full).Items));
            full[^1]=1;
            Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Read(op,full));
            return parsed;
        }
        // 234256 lines 70, 153, 384, 670, 791 and the earlier 042118 mode 0.
        var fusion=Read(1823,"60CB9E610000000049AF66400101000000E709351D0000000000000000000000",29);
        Check.True(fusion.Items.Single()==(1,490015207u)&&fusion.MaterialSlot==0);
        var four=Read(1822,"0000000000000000604C050D0009000000CE09351D06000000CE09351D07000000CE09351D08000000D309351D000000",45);
        Check.True(four.Items.Select(x=>x.Slot).SequenceEqual(new ushort[]{9,6,7,8})&&four.MaterialSlot is null);
        var real=Read(1783,"0200000002000000B0A8E1110101060000003BC6DD17020000003BC6DD1789000000000000000000",34);
        Check.True(real.Items[0]==(6,400410171u)&&real.Items[1]==(2,400410171u)&&real.Mode==1&&real.MaterialSlot==137);
        var blue=Read(1783,"0200000000000000B1A8E11101016400000047C6DD176500000047C6DD1788000000000000000000",34);
        Check.True(blue.Items[1]==(101,400410183u)&&blue.MaterialSlot==136);
        var seal=Read(1784,"E024544A0100000020E81400006E00000093C5DD178800000000000000000000",25);
        Check.True(seal.Items.Single()==(110,400410003u)&&seal.MaterialSlot==136);
        var old=Read(1783,"0200000002000000B0A8E1110100000000003BC6DD17010000003BC6DD1784000000000000000000",34);
        Check.True(old.Items[0].Slot==0&&old.Mode==0);
        var dup=Convert.FromHexString("0200000002000000B0A8E1110101060000003BC6DD17060000003BC6DD1789000000000000000000");
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Read(1783,dup));
        Check.Bytes(Convert.FromHexString("01000000006400000000000000000000"),LocalWeiyangCraftPackets.Reply(100));
        Check.Bytes(Convert.FromHexString("0104000000FFFFFFFF00000000000000"),LocalWeiyangCraftPackets.Rejected());
        return Task.CompletedTask;
    }

    private static Task Inventory()
    {
        byte[] exchange=Convert.FromHexString("2FC80000000000000000002F03003BC6DD1700000000FFFFFFFF000000000000");
        var m=LocalWeiyangCraftPackets.ReadMove(Probe(19,exchange,b=>LocalWeiyangCraftPackets.ReadMove(b)));
        Check.True(m.SourceSlot==200&&m.SourceInstance==0&&m.DestinationSlot==3&&m.DestinationInstance==400410171);
        Check.Equal(m,LocalWeiyangCraftPackets.ReadMove(exchange));
        Check.Bytes(Convert.FromHexString("012FC800000000002F0300"),
            LocalAssetsPackets.MoveAccepted(m.SourceList,m.SourceSlot,m.Count,m.DestinationList,m.DestinationSlot));
        exchange[11]=0;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadMove(exchange));
        byte[] ticket=Convert.FromHexString("3016000000000000000000300000E009351D00000000FFFFFFFF000000000000");
        m=LocalWeiyangCraftPackets.ReadMove(Probe(19,ticket,b=>LocalWeiyangCraftPackets.ReadMove(b)));
        Check.True(m.SourceList==48&&m.SourceSlot==22&&m.DestinationSlot==0&&m.DestinationInstance==490015200);
        ticket[1]=100;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadMove(ticket));
        byte[] batch=Convert.FromHexString("2FFFFF7888D717030700080009000000");
        var d=LocalWeiyangCraftPackets.ReadDisassembly(Probe(26,batch,b=>LocalWeiyangCraftPackets.ReadDisassembly(b)));
        Check.True(d.List==47&&d.ToolSlot==65535&&d.Npc==400001144&&d.Slots.SequenceEqual(new ushort[]{7,8,9}));
        Check.Bytes(Convert.FromHexString("01030700080009002FFFFF0189008F0C351D09000000"),
            LocalCommercePackets.Disassembled(d.List,d.ToolSlot,d.Slots,[(137,490015887,9)]));
        var full=new PacketWriter().U8(47).U16(ushort.MaxValue).U32(400001114).U8(2).U16(100).U16(0).Raw(new byte[108]).Bytes();
        Check.True(LocalWeiyangCraftPackets.ReadDisassembly(full).Slots.SequenceEqual(new ushort[]{100,0}));
        Check.True(LocalWeiyangCraftPackets.ReadDisassembly(Probe(26,full,b=>LocalWeiyangCraftPackets.ReadDisassembly(b)))
            .Slots.SequenceEqual(new ushort[]{100,0}));
        full[^1]=1;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadDisassembly(full));
        var all=new PacketWriter().U8(47).U16(ushort.MaxValue).U32(400001114).U8(56);
        for(ushort i=0;i<56;i++)all.U16(i);
        Check.Equal(56,LocalWeiyangCraftPackets.ReadDisassembly(all.Bytes()).Slots.Length);
        var excess=all.U16(56).Bytes();excess[7]=57;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadDisassembly(excess));
        batch[12]=8;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadDisassembly(batch));
        batch[12]=9;batch[0]=0;
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.ReadDisassembly(batch));
        var core=new byte[153];core[0]=100;core[128]=22;core[132]=46;
        var deleted=LocalWeiyangCraftPackets.Deleted(101);
        Check.Bytes([47,2,0,101,0,255,255,255,255,..new byte[147],..core],LocalWeiyangCraftPackets.Delta(47,[deleted,core]));
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Delta(48,[core]));
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Delta(47,[core,core]));
        Check.Throws<ProtocolException>(()=>LocalWeiyangCraftPackets.Delta(47,[core[..119]]));
        return Task.CompletedTask;
    }

    private static Task Odd()
    {
        static byte[] Item(ushort slot,uint template,byte id,byte value)
        {
            var core=new PacketWriter().U16(slot).U32(template).U32(50000).Raw(new byte[143]).Bytes();
            core[128]=id;core[132]=value;return core;
        }
        Check.True(LocalWeiyangOdd.ValidSlot(400410171,200)&&!LocalWeiyangOdd.ValidSlot(400410171,100));
        Check.True(LocalWeiyangOdd.ValidSlot(400410183,206)&&!LocalWeiyangOdd.ValidSlot(400410183,201));
        Check.True(LocalWeiyangOdd.ValidSlot(400410182,207)&&LocalWeiyangOdd.ValidSlot(400410003,201));
        Check.True(!LocalWeiyangOdd.ValidSlot(400410182,209)&&!LocalWeiyangOdd.ValidSlot(490015175,1));
        Check.True(LocalWeiyangOdd.Disjoint(400410182)==(490015886u,3u));
        Check.True(LocalWeiyangOdd.Disjoint(400410171)==(490015887u,3u));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Disjoint(490015175));
        var real=Item(6,400410171,8,50);
        var seal=LocalWeiyangOdd.Seal(real);
        Check.True(seal.Material==490015887&&seal.Count==500&&seal.Core[13]==1&&real[13]==0);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Seal(seal.Core));
        var red=Item(110,400410003,9,9);
        red[129]=40;red[133]=1;
        var redSeal=LocalWeiyangOdd.Seal(red);
        Check.True(redSeal.Material==490015886&&redSeal.Count==100&&redSeal.Core[13]==1);
        var other=Item(2,400410171,1,50);
        var mixture=LocalWeiyangOdd.Compound(real,other,1);
        Check.True(mixture.Count==2&&mixture.Gold==10000&&mixture.Material==490015887&&mixture.Core[0]==6);
        var only=LocalWeiyangOdd.Compound(real,other,0);
        Check.True(only.Count==4&&only.Gold==0);
        var blue=Item(100,400410183,22,4);
        var combined=LocalWeiyangOdd.Compound(blue,Item(101,400410183,22,4),1);
        Check.True(combined.Count==4&&combined.Gold==5000&&combined.Material==490015886&&combined.Core[0]==100
            &&combined.Core[128]==22&&combined.Core[132] is >=1 and <=100&&combined.Core[13]==0);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Compound(real,real,0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Compound(real,blue,0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Compound(real,other,2));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Seal(real[..119]));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Seal(Item(200,400410171,8,50)));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOdd.Seal(Item(0,400410171,8,51)));
        return Task.CompletedTask;
    }
}
