using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static Task NativePetProjection()
    {
        bool saved=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
            var pet=new LocalCreatureView(100330838,1,"",1,0,100,0,0,0,0,true);
            var view=new LocalCharacterView(1,"Tester",0,100,0,0,new byte[LocalEntryPackets.StatsBytes],true){Pet=pet};
            // 3060 145343/decoded.jsonl lines 1523 and 1629 differ by this 107-byte row.
            byte[] expected=new byte[107];Convert.FromHexString("1A56EDFA0501000000").CopyTo(expected,0);
            expected[62]=5;expected[71]=1;expected[76]=1;expected[81]=1;expected[90]=4;expected[98]=5;
            var single=LocalEntryPackets.Mode1(view);Check.Equal((byte)1,single[130]);
            Check.Bytes(expected,single[131..238]);Check.Equal((byte)1,single[^22]);
            var empty=LocalEntryPackets.Mode1(view with {Pet=null});Check.Equal(single.Length-107,empty.Length);
            Check.Equal((byte)0,empty[130]);Check.Bytes(empty[131..^22],single[238..^22]);Check.Equal((byte)0,empty[^22]);
            var town=LocalEntryPackets.Mode0(view);Check.Bytes(Convert.FromHexString("56EDFA050000000001"),town[^92..^83]);
            var dressed=view with {Worn=[new(14,100001,17,30,new byte[119])],PetSkin=pet with {NativeSerial=2}};
            var changed=LocalEntryPackets.Mode1(dressed,true);Check.Equal((byte)3,changed[130]);
            Check.Bytes(expected,changed[234..341]);expected[0]=33;expected[5]=2;Check.Bytes(expected,changed[341..448]);
            // N13/N14 使用库存行，随后 N2 重建宠物时必须保留同一张卡和升级数。
            var core=new byte[153];
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(14),490708076);core[18]=2; // 非零测试值，单独验证升级数字节
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(56),1798790400);
            var enchanted=pet with {TemplateId=400990574,NativeSerial=17,Core119=core[..119],RemainingSeconds=600};
            var item=new LocalSpecialItemView(14,enchanted.TemplateId,0,0,core,Pet:enchanted);
            var bag=LocalSpecialAssetsPackets.PetBag([item]);
            var worn=LocalSpecialAssetsPackets.PetWorn(item with {Slot=26});
            Check.Bytes(core[14..19],bag[17..22]);Check.Bytes(bag[17..22],worn[17..22]);
            var projected=view with {Pet=enchanted,PetSkin=dressed.PetSkin};
            foreach(var (body,start) in new[]{(LocalEntryPackets.Mode1(projected),131),(LocalEntryPackets.Mode3(projected),34+LocalEntryPackets.StatsBytes)})
            {
                Check.Equal((byte)26,body[start]);
                Check.Bytes(worn[17..22],body[(start+22)..(start+27)]);
                Check.Equal(600,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(start+30)));
                Check.Bytes(core[56..60],body[(start+35)..(start+39)]);
                Check.Bytes(expected,body[(start+107)..(start+214)]);
            }
            var renamed=LocalEntryPackets.Mode0(view with {Pet=pet with {Name="BOB"},PetSkin=pet with {TemplateId=200,NativeSerial=2}});
            Check.Bytes(Convert.FromHexString("C800000003000000424F4201"),renamed[^95..^83]);Check.Bytes(town[^83..],renamed[^83..]);
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode1(view with {PetSkin=pet}));
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=saved;}
        return Task.CompletedTask;
    }
    private static async Task PetWornTcp(uint nextTemplate)
    {
        string folder=Path.Combine(Program.Work,"pet-worn-tcp-"+nextTemplate);Directory.CreateDirectory(folder);string path=Path.Combine(folder,"special.db");
        var seed=await Seed(path);var first=seed.Items.Single(x=>x.Pet is not null);byte[] core=first.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),nextTemplate);BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),2);
        var second=first with {InstanceId=Guid.NewGuid(),Template=first.Template with {TemplateId=nextTemplate},Slot=1,Core153=core.ToImmutableArray(),
            Pet=first.Pet! with {DetailId=Guid.NewGuid(),NativeSerial=2,Name="SECOND"}};
        // Independent offline synthetic fixture. No running player database is used.
        using(var db=Open(path))
        {
            using var read=db.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
            var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)read.ExecuteScalar()!)!;
            using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET gameplay_json=$next; UPDATE local_asset_sequences SET next=3 WHERE name='pet_serial'";
            update.Parameters.AddWithValue("$next",JsonSerializer.Serialize(profile with {SpecialAssets=seed with {Items=seed.Items.Add(second)}}));update.ExecuteNonQuery();
        }
        static byte[] Request(byte from,ushort slot,uint template,byte to,ushort destination,uint target=0)=>new PacketWriter()
            .U8(from).U16(slot).U32(template).U32(1).U8(to).U16(destination).U32(target).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        static void Worn(WirePacket packet,uint template,uint serial)
        {
            Check.Equal(122,packet.Body.Length);Check.Bytes([3,1,0,26,0],packet.Body[..5]);
            Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(5)));
            Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(9)));
            Check.Equal(template==uint.MaxValue?0:-1,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(25)));
        }
        static void ActorPet(WirePacket packet,uint template,uint serial)
        {
            Check.True(packet.Body[0] is 1 or 3);int at=packet.Body[0]==1?129:121;int count=packet.Body[at-1];bool found=false;
            for(int i=0;i<count;i++)
            {
                byte slot=packet.Body[at];int length=slot==26?60:slot<=11?69:56;
                if(slot==26)
                {
                    Check.True(!found);found=true;Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at+1)));
                    Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at+5)));
                    Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(at+24)));
                }
                at+=length;
            }
            Check.Equal(template!=uint.MaxValue,found);
        }
        static async Task Updated(Socket socket,ushort sequence,uint template,uint serial)
        {
            await Expected(socket,1,19,sequence);await Expected(socket,0,13,sequence);ActorPet(await Expected(socket,0,2,sequence),template,serial);
            await Expected(socket,0,13,sequence);await Expected(socket,0,14,sequence);
            Worn(await Expected(socket,0,14,sequence),template,serial);
            await Expected(socket,0,105,sequence);await Expected(socket,0,2,sequence);
        }
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();var entry=await Enter(socket);
            Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==122),uint.MaxValue,0);
            await Send(socket,19,Request(7,0,200,3,26),90);await Updated(socket,90,200,first.Pet!.NativeSerial);
            // The observed broken UI sent an empty target despite an equipped pet. It must stay rejected.
            long revision=fixture.Account.Selected!.Revision;
            await Send(socket,19,Request(7,1,nextTemplate,3,26),91);Check.Bytes(LocalAssetsPackets.MoveRejected(7,3),(await Expected(socket,1,19,91)).Body);
            ActorPet(await Expected(socket,0,2,91),200,1);
            var bag=(await Expected(socket,0,13,91)).Body;Check.Equal((byte)7,bag[0]);
            Check.Equal(nextTemplate,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5)));
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(9)));
            Worn(await Expected(socket,0,14,91),200,1);
            Check.Equal((byte)2,(await Expected(socket,0,105,91)).Body[0]);Check.Equal((byte)0,(await Expected(socket,0,2,91)).Body[0]);
            Check.Equal(revision,fixture.Account.Selected.Revision);
            await Send(socket,19,Request(7,1,nextTemplate,3,26,200),92);await Updated(socket,92,nextTemplate,2);
            var wornView=Serve100.Host.LocalEntryModule.View(fixture.Account.Selected!);
            Check.True(wornView.Pet is {TownDisplay:true,RemainingSeconds:-1});
            Check.True(LocalEntryPackets.Mode0(wornView).AsSpan().IndexOf("SECOND"u8)>=0);
            var rows=fixture.Account.Selected.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(first with {Slot=1},rows.Single(x=>x.InstanceId==first.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(second with {Location=3,Slot=26},rows.Single(x=>x.InstanceId==second.InstanceId)));
        }
        await using(var restarted=await Fixture.Create(folder))
        {
            using var socket=await restarted.Open();var entry=await Enter(socket);
            Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==122),nextTemplate,2);
            // Enter 的 C120 序号 12 返回完整 Mode1，前一轮 C143 还有一份绑定用 Mode1。
            ActorPet(entry.Single(x=>x.Opcode==2&&x.Sequence==12&&x.Body[0]==1),nextTemplate,2);
            await Send(socket,19,Request(3,26,nextTemplate,7,0),93);await Updated(socket,93,uint.MaxValue,0);
            Check.True(Serve100.Host.LocalEntryModule.View(restarted.Account.Selected!).Pet is null);
            var rows=restarted.Account.Selected!.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(second with {Slot=0},rows.Single(x=>x.InstanceId==second.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(first with {Slot=1},rows.Single(x=>x.InstanceId==first.InstanceId)));
        }
    }
}
