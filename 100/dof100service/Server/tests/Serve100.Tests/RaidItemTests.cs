using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidItemPackets;

namespace Serve100.Tests;

internal static class RaidItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid items C1561, C1847, C1857, C507/292 and their replies",Packets);
        yield return("Ozma pattern stages raise the sanity limit and the town profile bytes",Patterns);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Raid item tables follow the PVF sets, gauge, fees and resolvable outputs",Tables);
        yield return("Seal cage takes three Siroco pieces and keeps the first slot",SealCageFlow);
        yield return("Fallen gear converts at full corruption only",FallenFlow);
        yield return("Quest epic exchange accepts only pieces granted by the quest box",QuestFlow);
        yield return("Ozma pattern inscription persists and stops at stage three",InscribeFlow);
        yield return("Stackable C874 converters debit one input and report the merged slot",StackableFlow);
    }

    private static Task Packets()
    {
        byte[] cage=[10,0,11,0,12,0,70,0,3,0];
        var read=ReadSealCage([..new byte[13],..cage]);
        Check.True(read.Gear.SequenceEqual(new ushort[]{10,11,12})&&read.Ticket==70&&read.Choice==3);
        Check.Throws<ProtocolException>(()=>ReadSealCage(new byte[22]));
        Check.Bytes([1,10,0,4,3,2,1,5,0],SealCageAccepted(10,0x01020304,5));
        Check.Equal(2,ReadFallen([9,0,1,0,0,0,10,0,2,0,0,0,0,0,0,0,0,0]).Length);
        Check.Throws<ProtocolException>(()=>ReadFallen(new byte[7]));
        Check.Bytes([1,9,0,4,3,2,1],FallenAccepted(9,0x01020304));
        Check.Bytes([1,4,0,0,0],QuestEpicReply(4));
        Check.Bytes([0,20,0,4,0,0,0],QuestEpicReply(4,20));
        var use=new PacketWriter().U16(70).U8(0).U32(0).U32(InscribeAction).U32(0).U32(0).Bytes();
        Check.True(LocalRaidItemModule.Parse(507,1,use) is {Action:LocalRaidItemAction.Inscribe,Ticket:70});
        use[7]=139;use[8]=0;
        Check.True(LocalRaidItemModule.Parse(507,1,use) is null);
        return Task.CompletedTask;
    }

    private static Task Patterns()
    {
        var stages=new LocalOzmaPatterns();
        Check.Equal(0u,stages.SanityBonus);
        uint[] bonus=[30,50,70];
        for(int i=0;i<3;i++)Check.Equal(bonus[i],(stages=stages.Raise(0)).SanityBonus);
        Check.Equal(70u,stages.Raise(1).Raise(2).SanityBonus);
        Check.Equal(170u,new LocalRaidState(1,null){SanityBonus=70}.SanityLimit);
        Check.Bytes([1,0,0,0,7,0,0,0,150,0,0,0,170,0,0,0,0],LocalRaidPackets.GuideSanity(7,150,170));
        Check.Equal((byte)170,LocalRaidPackets.ReadGuideSanity([170]));
        bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
            var hero=new LocalCharacter(1,0,"test",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
            hero=hero with {Gameplay=hero.Gameplay with {OzmaPatterns=new(3,1,2)}};
            // 5 字节公共头和 140 字节角色块之后是角色编号。
            Check.Bytes([3,1,2,1,0],LocalEntryPackets.Mode0(LocalEntryModule.View(hero))[142..147]);
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=native;}
        return Task.CompletedTask;
    }

    private sealed class Data:IDisposable
    {
        private readonly EffectiveConfiguration _config=EffectiveConfiguration.Load(Program.Root);
        public readonly PvfResourceProvider Pvf;
        public readonly LocalPvfItemTemplates Items;
        public readonly LocalRaidItemCatalog Catalog;
        public Data()
        {
            Pvf=new(_config.PvfPath,_config.ClientProfilePath);
            Items=new(Pvf);Catalog=new(Pvf,Items);
        }
        public LocalItemTemplate Get(uint id){Items.PrepareGm(id);return Items.GetGm(id)!;}
        public LocalAssetGrant Grant(uint id,uint count=1)=>LocalGiftBoxRules.Grant(Get(id),count,DateTimeOffset.UtcNow);
        public void Dispose(){Pvf.Dispose();_config.Dispose();}
    }

    private static Task Tables()
    {
        using var data=new Data();
        var catalog=data.Catalog;
        var cage=catalog.SealCage(490021300);
        Check.True(cage.Select(s=>s.Choice).SequenceEqual(new uint[]{1,2,3,4,5}));
        Check.Equal(35,cage.SelectMany(s=>s.Items).Select(i=>i.Item).Distinct().Count());
        Check.True(cage.All(s=>s.Items.Length==7&&s.Items.Count(i=>i.Weight>0)==3));
        Check.True(cage[0].Items.Where(i=>i.Weight>0).Select(i=>i.Item).SequenceEqual(new uint[]{100100843,100322826,100345352}));
        Check.True(catalog.SealCage(490021213).IsDefaultOrEmpty);
        Check.True(catalog.Fallen.Gauge.SequenceEqual(new[]{30,40,45,55,70,100}));
        Check.Equal(135,catalog.Fallen.Outputs.Distinct().Count());
        foreach(uint id in catalog.Fallen.Outputs)Check.True(catalog.IsFallen(id)&&catalog.Equipment(id).TemplateId==id,id.ToString());
        Check.True(!catalog.IsFallen(100100843));
        (uint Group,int Choices,uint Material,uint Count)[] quests=[(3,124,10313061,70),(4,15,10316031,55),(5,25,490021192,73)];
        foreach(var (group,choices,material,count) in quests)
        {
            var rule=catalog.QuestEpic(group)!;
            Check.Equal(choices,rule.Choices.Length);
            Check.True(rule.Cost.SequenceEqual([(material,count),(10158124u,1u)])&&rule is {Gold:0,BanTransport:true,DisjointRestricted:true});
            foreach(uint id in rule.Choices)Check.Equal(id,catalog.Equipment(id).TemplateId);
        }
        Check.True(catalog.QuestEpic(0) is null);
        for(uint i=0;i<3;i++)Check.Equal((int?)i,catalog.Pattern(490021205+i));
        Check.True(catalog.Pattern(490021300) is null);
        return Task.CompletedTask;
    }

    private sealed class Inner:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("Inner"));
    }
    private static async Task<ActivityFixture> Open(Data data,string name)
        =>await ActivityFixture.New(name,(store,inner,_)=>new LocalRaidItemExecutor(store,data.Catalog,inner,_=>0));
    private static async Task Give(ActivityFixture f,params LocalAssetGrant[] grants)
    {
        var hero=f.Account.Selected! with {Level=100};
        var plan=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[..grants],new(),nextCharacter:hero,preferQuickSlots:false);
        using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,plan,default);
        save.Commit();await f.Reseed(save.ProposedAccount);
    }
    private static async Task<RouteResult> Send(ActivityFixture f,ushort opcode,byte[] body)
    {
        f.Frames.Clear();
        var routes=new RouteRegistry(LocalRaidItemModule.Routes([
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Inner()),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,44),new Inner())]));
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),out var handler));
        return await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
    }
    private static LocalItemAsset[] Bag(ActivityFixture f,uint id)=>LocalItemRules.All(f.Assets).Where(i=>i.Location==0&&i.Template.TemplateId==id)
        .OrderBy(i=>i.Slot).ToArray();
    private static long Count(ActivityFixture f,uint id)=>Bag(f,id).Sum(i=>(long)i.Count);
    private static async Task Refused(ActivityFixture f,ushort opcode,byte[] body,string text)
    {
        long revision=f.Assets.Revision;
        var result=await Send(f,opcode,body);
        Check.Equal("LocalRaidItemRejected",result.Outcome);
        Check.True(result.Detail?.Contains(text,StringComparison.Ordinal)==true,result.Detail??"");
        Check.Equal((byte)0,f.Frames[0].Body[0]);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
    }
    private static async Task Saved(ActivityFixture f)
        =>Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));

    private static async Task SealCageFlow()
    {
        using var data=new Data();
        await using var f=await Open(data,"sealcage");
        await Give(f,data.Grant(100100843),data.Grant(100110796),data.Grant(100322830),data.Grant(490021300),data.Grant(100051047));
        ushort a=Bag(f,100100843)[0].Slot,b=Bag(f,100110796)[0].Slot,c=Bag(f,100322830)[0].Slot,ticket=Bag(f,490021300)[0].Slot;
        byte[] Body(ushort x,ushort y,ushort z,ushort set)=>[..new byte[13],..new PacketWriter().U16(x).U16(y).U16(z).U16(ticket).U16(set).Bytes()];
        await Refused(f,1847,Body(a,b,c,6),"套装");
        await Refused(f,1847,Body(a,b,b,2),"3件");
        await Refused(f,1847,Body(a,b,Bag(f,100051047)[0].Slot,2),"希洛克");
        Check.Equal("LocalRaidItemSealCage",(await Send(f,1847,Body(a,b,c,2))).Outcome);
        // 第 2 套权重 1 的三件依次为下装、戒指、辅助装备。
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{14,1847}));
        Check.Bytes(SealCageAccepted(a,100110791,2),f.Frames[1].Body);
        Check.Equal(a,Bag(f,100110791).Single().Slot);
        Check.Equal(0L,Count(f,100100843)+Count(f,100110796)+Count(f,100322830)+Count(f,490021300));
        await Saved(f);
    }

    private static async Task FallenFlow()
    {
        using var data=new Data();
        await using var f=await Open(data,"fallen");
        var upgraded=data.Grant(100250886);
        upgraded=upgraded with {Attributes=upgraded.Attributes with {Reinforcement=4},Raw119=upgraded.Raw119.SetItem(10,4)};
        await Give(f,upgraded,data.Grant(100051047),data.Grant(100100934),data.Grant(100100843));
        byte[] Body(params uint[] ids)
        {
            var writer=new PacketWriter();
            foreach(uint id in ids)writer.U16(Bag(f,id)[0].Slot).U32(id);
            return writer.Bytes();
        }
        await Refused(f,1857,Body(100250886),"100%");
        await Refused(f,1857,Body(100250886,100100843),"堕落的遗影");
        await Refused(f,1857,Body(100250886,100051047,100100934),"多余");
        var slots=new[]{Bag(f,100250886)[0].InstanceId,Bag(f,100051047)[0].InstanceId};
        Check.Equal("LocalRaidItemFallenGear",(await Send(f,1857,Body(100250886,100051047))).Outcome);
        uint output=data.Catalog.Fallen.Outputs[0];
        var made=Bag(f,output).Single(i=>i.Attributes.Reinforcement==0&&!slots.Contains(i.InstanceId));
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{14,1857}));
        Check.Bytes(FallenAccepted(made.Slot,output),f.Frames[1].Body);
        Check.True(LocalItemRules.All(f.Assets).All(i=>!slots.Contains(i.InstanceId)));
        await Saved(f);
    }

    private static async Task QuestFlow()
    {
        using var data=new Data();
        await using var f=await Open(data,"questepic");
        var rule=data.Catalog.QuestEpic(3)!;
        uint input=rule.Choices[0],output=rule.Choices[1],other=data.Catalog.QuestEpic(4)!.Choices[0];
        var marked=data.Grant(input);
        marked=marked with {Attributes=marked.Attributes with {DisjointRestricted=true,BanTransportStone=true}};
        byte[] Body(ushort slot,uint target,uint group=3)=>new PacketWriter().U32(slot).U32(input).U32(target).U32(group).Bytes();
        await Give(f,data.Grant(input),data.Grant(10158124,2));
        await Refused(f,1561,Body(Bag(f,input)[0].Slot,output),"礼盒");
        Check.Bytes(QuestEpicReply(3,20),f.Frames[0].Body);
        await Give(f,marked);
        ushort slot=Bag(f,input).Single(i=>i.Attributes.DisjointRestricted).Slot;
        await Refused(f,1561,Body(slot,output),"材料");
        await Give(f,data.Grant(10313061,71));
        await Refused(f,1561,Body(slot,other),"同一礼盒");
        await Refused(f,1561,Body(slot,output,0),"不支持");
        Check.Equal("LocalRaidItemQuestEpic",(await Send(f,1561,Body(slot,output))).Outcome);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{14,1561}));
        Check.Bytes(QuestEpicReply(3),f.Frames[1].Body);
        Check.True(Bag(f,output).Single() is {Attributes:{DisjointRestricted:true,BanTransportStone:true}} made&&made.Slot==slot);
        Check.Equal((1L,1L,1L),(Count(f,10313061),Count(f,10158124),Count(f,input)));
        await Saved(f);
    }

    private static async Task InscribeFlow()
    {
        using var data=new Data();
        await using var f=await Open(data,"inscribe");
        await Give(f,data.Grant(490021205,4),data.Grant(490021206),data.Grant(490021207));
        byte[] Body(uint id)=>new PacketWriter().U16(Bag(f,id)[0].Slot).U8(0).U32(0).U32(InscribeAction).U32(0).U32(0).Bytes();
        byte[] Use(uint id,uint template)=>new PacketWriter().U16(Bag(f,id)[0].Slot).U8(0).U32(12).U32(template).U32(0).U8(0).Bytes();
        Check.Equal("Inner",(await Send(f,44,Use(490021205,490021213))).Outcome);
        await Refused(f,44,Use(490021205,490021206),"没有这个道具");
        var first=Use(490021205,490021205);
        Check.Equal("LocalRaidItemInscribe",(await Send(f,44,first)).Outcome);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{44,14,2070,LocalServerNoticePackets.Opcode}));
        Check.Bytes(LocalPotionPackets.Accepted(LocalPotionPackets.Read(first)),f.Frames[0].Body);
        Check.Bytes([1,0,0],f.Frames[2].Body);
        await Refused(f,44,first,"重复");
        Check.Bytes(LocalPotionPackets.Rejected(LocalPotionPackets.Read(first)),f.Frames[0].Body);
        for(byte stage=2;stage<=3;stage++)
        {
            Check.Equal("LocalRaidItemInscribe",(await Send(f,507,Body(490021205))).Outcome);
            Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{507,14,2070}));
            Check.Bytes([stage,0,0],f.Frames[2].Body);
        }
        await Refused(f,507,Body(490021205),"上限");
        await Refused(f,44,first,"上限");
        await Send(f,44,Use(490021206,490021206));
        await Send(f,507,Body(490021207));
        Check.Bytes([3,1,1],f.Frames[2].Body);
        Check.Equal((1L,0L,0L),(Count(f,490021205),Count(f,490021206),Count(f,490021207)));
        await Saved(f);
        // 刻印写进角色存档，重新读取账号后仍在。
        await f.Store.ReleaseOwnerAsync(f.Session.Id,default);
        using var login=await f.Store.PrepareLoginAsync(f.Session.Id,default);
        login.Commit();
        var hero=login.Proposed.Characters.Single();
        Check.Equal(new LocalOzmaPatterns(3,1,1),hero.Gameplay.OzmaPatterns);
        Check.True(LocalEntryModule.View(hero).OzmaPatterns.SequenceEqual(new byte[]{3,1,1}));
    }

    private static async Task StackableFlow()
    {
        using var data=new Data();
        var catalog=new LocalEquipmentChangeCatalog(data.Pvf,data.Items);
        await using var f=await ActivityFixture.New("stackchange",(store,inner,_)=>new LocalEquipmentChangeExecutor(store,catalog,inner));
        foreach(uint id in new uint[]{490017541,490017552,490016873,490706212})
        {
            var rule=catalog.Rule(id)??throw new InvalidDataException("Missing converter "+id);
            var group=rule.Groups[0];
            uint input=group.Inputs[0];
            await Give(f,data.Grant(input,2),data.Grant(id));
            var before=LocalItemRules.All(f.Assets);
            ushort slot=Bag(f,input)[0].Slot;
            f.Frames.Clear();
            var route=LocalPetChangeModule.Routes([]).Single().Value;
            await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,874,(ushort)id,false,
                new PacketWriter().U8(0).U16(slot).U32(input).U16(Bag(f,id)[0].Slot).Bytes(),[]),f.Context,default);
            Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{13,874}),id+" "+string.Join(",",f.Frames.Select(x=>x.Opcode)));
            Check.Equal(0L,Count(f,id));
            var result=f.Assets.Items.Single(i=>i.Location==0&&i.Slot==BitConverter.ToUInt16(f.Frames[1].Body,3));
            Check.True(group.Outputs.Any(o=>o.Item==result.Template.TemplateId)||result.Slot==slot);
            Check.Equal(before.Sum(i=>(long)i.Count)-1,LocalItemRules.All(f.Assets).Sum(i=>(long)i.Count));
            await Saved(f);
        }
    }
}
