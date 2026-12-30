using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static partial class TitleQuestTests
{
    private static async Task Storage()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var rules=new LocalTitleBookCatalog(pvf).Rules;
        var catalog=new LocalInventoryActionCatalog(pvf,new LocalEmblemSocketCatalog(pvf),new LocalQuestCatalog(pvf));
        Check.Equal(263,rules.Length);
        foreach(var rule in rules)
        {
            var item=catalog.TitleReward(rule.Item);
            Check.True(item is {Kind:LocalItemKind.Equipment,WornSlot:13,WornSlotIsNative:true,StackLimit:1,InitialSealed:false});
            Check.True(catalog.TitleFits(item,rule.Category,rule.Slot));
        }
        var source=catalog.TitleReward(26648);
        for(ushort cell=0;cell<100;cell++)Check.Equal(cell>=10&&cell%10<5,catalog.TitleFits(source,4,cell));
        var f=await Fixture.Create("titles-storage");
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(source,1,DateTimeOffset.UtcNow,123456));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        var original=f.Assets.Items.Single(x=>x.Template.TemplateId==26648);
        var executor=new Executor();
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new LocalInventoryActionExecutor(f.Store,catalog,
            new LocalAssetsExecutor(f.Store,new FoundationExecutor())),()=>rules);
        await using var session=new GameSession(8,executor);
        await f.Reconnect(session.Id);
        var titles=new LocalTitleQuestModule(()=>rules);
        var client=new Client(f,session,titles);
        await client.Enter(LocalDungeonState.Empty);
        var routes=titles.Observe(LocalInventoryActionModule.Routes([],f.Catalog,titles,f.Store,catalog));
        var handlers=LocalItemGainNoticeModule.Routes(routes,id=>"title"+id)
            .ToDictionary(k=>k.Key.Opcode,k=>k.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Move(ushort op,ushort seq,byte list,int slot,uint item,int cell,string status="LocalPhysicalTitleMoved")
        {
            frames.Clear();
            var body=new PacketWriter().I32(list).I32(slot).U32(item).I32(1).I32(cell).Bytes();
            var result=await handlers[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,seq,false,body,[]),context,default);
            Check.Equal(status,result.Outcome);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(op,frames[0].Opcode);Check.Equal(seq,frames[0].Sequence);
            if(status=="LocalInventoryActionRejected")
            {
                Check.Bytes(new PacketWriter().U8(0).U16(20).U32(list).U32(1).Bytes(),frames.Single().Body);
                return;
            }
            Check.True(frames[0].Body is [1,..]&&frames[0].Body.Length==17);
            Check.True(frames.All(p=>p.Opcode!=488));
            Check.True(frames.Any(p=>p.Opcode==14));
            bool corrected=list==0||status=="LocalPhysicalTitleReplayed"||frames.Any(p=>p.Opcode==14&&p.Body[0]==0);
            Check.Equal(corrected,frames.Any(p=>p.Opcode==344));
            if(!corrected)
            {
                Check.Bytes(new PacketWriter().U8(1).U32(3).U32(13).U32(1).I32(cell).Bytes(),frames[0].Body);
                Check.Equal((byte)3,frames[1].Body[0]);
                Check.Equal(op==405?item:uint.MaxValue,BitConverter.ToUInt32(frames[1].Body,5));
            }
        }
        const string rejected="LocalInventoryActionRejected",replayed="LocalPhysicalTitleReplayed";
        await Move(404,300,0,original.Slot,26648,1,rejected);
        await Move(404,301,0,original.Slot,26648,0);
        // 实机 22:39:42–43，连续两次从身上放回同一格。
        await Move(405,312,3,13,26648,0);
        await Move(404,322,3,13,26648,0);
        var saved=f.Facts();
        var page=titles.Project(session,f.Account.Selected!,1);
        Check.Equal(45,page.Length);
        await Move(404,323,3,13,26648,0,replayed);
        Check.Equal(saved,f.Facts());Check.Bytes(page,frames.Single(p=>p.Opcode==344).Body);
        Check.Equal(original.InstanceId,f.Account.Selected!.Gameplay.StoredTitles[256].InstanceId);
        // 23:24:26 序 192/193：同次点击存回后，C405 使用点击时空格的物品号 0。
        var empty=new PacketWriter().I32(3).I32(13).U32(0).I32(1).I32(0).Bytes();
        var packet=NativePaddedRequestTests.Selected(405,[..empty,0,0,0,0],empty);
        frames.Clear();
        await handlers[405].HandleAsync(packet,context,default);
        Check.Equal((ushort)405,frames.Single().Opcode);
        Check.Bytes(new PacketWriter().U8(0).U16(2).U32(3).U32(1).Bytes(),frames.Single().Body);
        f.Sync(session);
        Check.Equal(saved,f.Facts());
        Check.True(f.Assets.Worn.All(x=>x.Slot!=13));
        Check.Bytes(page,titles.Project(session,f.Account.Selected!,1));
        Check.Throws<ProtocolException>(()=>LocalInventoryActionModule.Parse(404,324,empty));
        Check.Throws<ProtocolException>(()=>LocalInventoryActionModule.Parse(405,325,new PacketWriter().I32(0).I32(13).U32(0).I32(1).I32(0).Bytes()));
        await Move(405,329,3,13,26648,0);
        Check.Equal(original.InstanceId,f.Assets.Worn.Single(x=>x.Slot==13).InstanceId);
        await Move(405,330,3,13,26649,1,rejected);
        // 仅最后一次真实战斗上报归零，达成前或物品不符时禁止从任务格取物。
        var hero=f.Account.Selected!;
        await f.Save(hero with {Gameplay=hero.Gameplay with {TitleQuestRemaining=ImmutableDictionary<uint,ushort>.Empty.Add(Quest,1)}});
        await client.Enter(Battle(f.Account));
        Success(await client.Report(331),0);
        await client.Enter(LocalDungeonState.Empty);
        await Move(405,332,3,13,26648,1,rejected);
        await Move(405,333,0,-1,26649,1,rejected);
        var selected=f.Account.Selected!;
        var clone=await session.SubmitAsync(new LocalCloneTitleCommand(selected.Id,selected.Revision,26649,ImmutableDictionary<int,uint>.Empty));
        Check.True(clone.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.Completed});
        await Move(405,334,3,13,26649,1);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{405,14,14,2,2,344,560}));
        Check.True(f.Account.Selected!.Gameplay.CloneTitle==null);
        Check.True(LocalItemRules.Same(original,f.Assets.Items.Single(x=>x.InstanceId==original.InstanceId)));
        var worn=f.Assets.Worn.Single(x=>x.Slot==13);
        Check.True(worn.InstanceId!=Guid.Empty&&worn.Template.TemplateId==26649);
        Check.Equal(11,titles.Project(session,f.Account.Selected!,1).Length);
        CheckList(titles.Project(session,f.Account.Selected!),0);
        saved=f.Facts();
        await Move(405,335,3,13,26649,1,replayed);Check.Equal(saved,f.Facts());
        await Move(404,336,3,13,26649,1);
        Check.Equal(worn.InstanceId,f.Account.Selected!.Gameplay.StoredTitles[257].InstanceId);
        // 实物入簿可以选择动画，存入另一件后仍回显原选择，取走展示实物才取消。
        await titles.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,560,336,false,
            new PacketWriter().U32(26649).Bytes(),[]),context,default);
        Check.Bytes(LocalTitleQuestPackets.CloneResult(26649),frames[^1].Body);
        var other=f.Assets.Items.Single(x=>x.InstanceId==original.InstanceId);
        await Move(404,337,0,other.Slot,26648,0);
        Check.Equal((ushort)560,frames[^1].Opcode);
        Check.Bytes(LocalTitleQuestPackets.CloneResult(26649),frames[^1].Body);
        await Move(405,337,0,-1,26649,1);
        Check.Bytes(LocalTitleQuestPackets.CloneResult(0),frames[^1].Body);
        Check.True(f.Account.Selected!.Gameplay.CloneTitle==null);
        int actualSlot=BinaryPrimitives.ReadInt32LittleEndian(frames[0].Body.AsSpan(5));
        saved=f.Facts();
        await Move(405,338,0,-1,26649,1,replayed);
        Check.Equal(actualSlot,BinaryPrimitives.ReadInt32LittleEndian(frames[0].Body.AsSpan(5)));
        Check.Equal(saved,f.Facts());
        await f.Reconnect(session.Id);await client.Enter(LocalDungeonState.Empty);
        await Move(405,339,3,13,26649,1,rejected);
        Check.True(f.Account.Selected!.Gameplay.IssuedTitleQuests!.SetEquals([Quest]));
        Check.Equal(45,titles.Project(session,f.Account.Selected!,1).Length);
        Check.Equal(worn.InstanceId,f.Assets.Items.Single(x=>x.Template.TemplateId==26649).InstanceId);
        var native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            void Appearance(bool equipped)
            {
                var details=frames.Where(p=>p.Opcode==2).ToArray();
                Check.True(details.Select(p=>p.Body[0]).SequenceEqual(new byte[]{0,1}));
                var body=details[0].Body;
                int count=156+BitConverter.ToInt32(body,147);
                Check.Equal(equipped?1:0,(int)body[count]);
                Check.Equal(count+1+(equipped?25:0)+126,body.Length);
                if(!equipped)return;
                Check.Equal((byte)13,body[count+1]);
                Check.Equal(26649u,BitConverter.ToUInt32(body,count+2));
            }
            await Move(404,340,0,actualSlot,26649,1);
            await Move(405,341,3,13,26649,1);
            Check.True(LocalItemRules.Same(worn,f.Assets.Worn.Single(x=>x.Slot==13)));
            Appearance(true);
            var handler=LocalAssetsModule.Routes([]).Single(p=>p.Key.Opcode==19).Value;
            async Task Equip(byte source,ushort slot,byte destination,ushort target,ushort seq)
            {
                frames.Clear();
                var body=new PacketWriter().U8(source).U16(slot).U32(26649).U32(1).U8(destination).U16(target)
                    .U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,19,seq,false,body,[]),context,default);
                Check.Equal("LocalAssetsMoved",result.Outcome);
                f.Sync(session);
                Appearance(destination==3);
            }
            await Equip(3,13,0,(ushort)actualSlot,342);
            await Equip(0,(ushort)actualSlot,3,13,343);
            await Move(404,344,3,13,26649,1);
            Appearance(false);
            // 同一次换戴的 C404、C405 连续抵达。穿戴路径只有原生回执、槽 13 和两份外观。
            await Move(405,345,3,13,26648,0);
            foreach(ushort seq in new ushort[]{2772,2786,2803})
            {
                bool first=seq!=2786;
                await Move(404,seq,3,13,first?26648u:26649u,first?0:1);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{404,14,2,2}));
                await Move(405,(ushort)(seq+1),3,13,first?26649u:26648u,first?1:0);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{405,14,2,2}));
                Check.Equal((first?worn:original).InstanceId,f.Assets.Worn.Single(x=>x.Slot==13).InstanceId);
                Check.Equal((first?original:worn).InstanceId,f.Account.Selected!.Gameplay.StoredTitles.Single().Value.InstanceId);
                Check.True(f.Account.Selected.Gameplay.IssuedTitleQuests!.SetEquals([Quest]));
            }
        }
        finally{NativeGameCodec.Enabled=native;}
    }
}
