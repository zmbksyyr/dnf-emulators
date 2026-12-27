using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class QuestTicketResourceTests
{
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Ticket="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n50\n[stackable type]\n`[etc]` 1\n[stack limit]\n100\n[attach type]\n`[trade]`\n[action type]\n`[first awaken clear]` 1 1\n[/action type]\n[use action packet]\n1\n[cool time]\n1000\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n[expiration date]\n`2030-11-30 06:00:00`\n";
    private const string Quest="[grade]\n`[side]`\n[job]\n`[all]`\n[grow type]\n-1\n[level]\n60 10000\n[type]\n`[unmigrated objective]`\n[int data]\n900 3\n[/int data]\n[reward type]\n`[slot expansion]`\n[reward int data]\n0\n[/reward int data]\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest ticket intact etc1 acquisition preserves expiration and isolates minimum0",Acquisition);
        yield return("Quest ticket resource action arguments restrictions and native identities remain frozen",Definitions);
        yield return("Quest ticket bounded gift dependency preparation exposes seven DPL rewards",Dependencies);
        yield return("Quest ticket metadata supports unimplemented objectives without relaxing ordinary quests",Metadata);
        yield return("Quest ticket action110 table preserves its own exclusions without broadening them",Policy);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual quest dialogue gold legacy awakening towers and raid mode gates",RestoredObjectives);
        yield return("Quest ticket actual675 empty prerequisite exception is bound to the original decoded source",MagicStonePrerequisite);
        yield return("Equipment slot actual PVF manual projection enables all three native130 tickets and removes cleared targets",EquipmentSlotProjection);
        yield return("Equipment slot GM tickets prepared after startup commit via 507 and refresh the current character",GrantedSlotTickets);
        yield return("Quest ticket actual DPL village-only resources commit second awakening and all equipment slots inside Seria room",RoomTicketTransactions);
    }

    private static Task RestoredObjectives()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        ushort[] gold=[8702,8703,8704,8705,8706,8709,8710,8734],awakening=[943,958,975,982,5154];
        ushort[] ids=[..gold,..awakening,2929,6400,6401,6402,6403,12476,8744,8746,16001,12435];
        quests.Prepare(ids);
        var dungeonRewards=LocalSupportGiftCatalog.LoadAttendance(resources,new LocalPvfItemTemplates(resources),dungeon:true);
        Check.True(dungeonRewards.Select(i=>i.TemplateId).SequenceEqual(Enumerable.Range(490023294,14).Select(i=>(uint)i)));
        foreach(var id in ids)Check.True(quests.Get(id) is {UnsupportedReason:null},id+" "+quests.Get(id)?.UnsupportedReason);
        foreach(var id in gold)Check.True(quests.Get(id) is {Kind:LocalQuestKind.MeetNpc,GoldAward:100,Rewards.IsEmpty:true});
        foreach(var id in awakening)Check.True(quests.Get(id) is {Kind:LocalQuestKind.HuntMonster,AwakeningAward:null,AdvancementChain:2,Data:[53,2,62110,1]});
        Check.True(LocalDailyQuestRules.Supported(quests.Get(8746)!));
        Check.True(quests.Get(6400) is {GoldAward:100});
        var c=new LocalCharacter(1,0,"quest",0,100,0,7,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,c.Revision,[]);
        foreach(ushort id in new ushort[]{943,2929,6400,6401,6402,6403,12476,8744,8746,16001,12435})
        {
            var q=quests.Get(id)!;
            uint count=q.Kind==LocalQuestKind.RaidClear?(uint)q.Data[2]:1;
            c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Active=c.Gameplay.Quests.Active.Add(id,LocalQuestsRules.ImportActive(q,count))}}};
        }
        uint Left(ushort id)=>LocalQuestsRules.Remaining(c,assets,quests.Get(id)!,quests);
        void Advance(LocalQuestDungeonEvent e)=>c=LocalQuestsRules.AdvanceDungeon(c,assets,e,quests);
        Advance(new("wrong",53,LocalQuestDungeonEventKind.MonsterKilled,62110,Difficulty:1));
        Check.Equal(1u,Left(943));
        Advance(new("right",53,LocalQuestDungeonEventKind.MonsterKilled,62110,Difficulty:2));
        Check.Equal(0u,Left(943));
        Advance(new("unrelated",5215,LocalQuestDungeonEventKind.DungeonCleared));
        Check.Equal(1u,Left(2929));
        Advance(new("grief",5214,LocalQuestDungeonEventKind.DungeonCleared));
        Advance(new("dazzle",7703,LocalQuestDungeonEventKind.DungeonCleared));
        Advance(new("grave",100002473,LocalQuestDungeonEventKind.MonsterKilled,109079575,3));
        foreach(ushort id in new ushort[]{2929,6400,12476})Check.Equal(0u,Left(id));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,quests.Get(6401)!,0,0,quests));
        var single=new LocalRaidState(68u<<16,new(6,"single",1,0,0,7)){Siroco=new(true){Cleared=[100000411],LastRun=Guid.NewGuid()}};
        void End(LocalRaidState team,uint dungeon)=>c=LocalQuestsRules.AdvanceRaid(c,team,dungeon);
        End(single,100000401);Check.Equal(1u,Left(8744));
        End(single,100000411);End(single,100000411);
        Check.Equal(0u,Left(8744));Check.Equal(1u,Left(8746));Check.Equal(5u,Left(16001));
        End(new(67u<<16,new(6,"normal",0,0,0,1)){Siroco=new(false){Cleared=[100000270],LastRun=Guid.NewGuid()}},100000270);
        Check.Equal(0u,Left(8746));Check.Equal(4u,Left(16001));
        var ozma=new LocalRaidState(76u<<16,new(7,"ozma",0,0,0,1))
            {Guide=new(){Normal=true,Cleared=[100000610],LastRun=Guid.NewGuid()}};
        End(ozma,100000610);Check.Equal(5u,Left(12435));
        End(ozma with {Guide=ozma.Guide with {Cleared=[100000610,100000595]}},100000610);
        Check.Equal(4u,Left(12435));
        return Task.CompletedTask;
    }
    private sealed class TicketItems(LocalItemTemplate template):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private sealed class TicketTown:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area==1;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task RoomTicketTransactions()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var skills=new LocalSkillCatalog(resources);skills.Prepare([0]);
        var f=await QuestCinematicTests.Fixture.Create("actual-room-tickets");
        var c=f.Account.Selected!;
        await f.Save(c with {Level=100,Gameplay=LocalSkillsRules.Advance(0,100,c.Gameplay,0x11,skills)});
        await f.Position(38,1,450,234);
        var index=resources.ReadIndex("stackable",1024*1024);
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach(uint id in new uint[]{490016729,490016730,490016731,490016732})
        {
            string path=index.Entries[id],text=resources.ReadText(path,1024*1024),hash=resources.Probe(path).Sha256;
            var ticket=LocalQuestTicketResources.Parse(id,text,hash);
            Check.True(ticket.UsablePlaces.SequenceEqual(new[]{"village"}));
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            var raw=new byte[119];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56,4),checked((int)template.ResourceExpiration!.Value));
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,
                new(0,0,ExpiresAt:template.ResourceExpiration),raw.ToImmutableArray()));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
            var executor=new LocalQuestTicketExecutor(f.Store,key=>key==id?ticket:null,quests,skills,
                new LocalGameplayRulesTests.ProgressionCatalog(),new TicketItems(template),new TicketTown(),f.Executor(),()=>now);
            var request=new LocalQuestTicketCommand(source.Slot,0,0,ticket.NativeAction,0,0,1);
            var effect=await executor.ExecuteAsync(request,f.Context(),default);
            Check.True(effect.Prepared is not null,((LocalQuestTicketOutcome?)effect.Outcome)?.Reason??"Ticket did not prepare");
            using(var prepared=effect.Prepared!)
            {
                Check.True(prepared.Commit() is null);
                var outcome=(LocalQuestTicketOutcome)prepared.Success.Outcome!;
                Check.Equal(LocalQuestTicketStatus.Used,outcome.Result);f.Account=outcome.Account;f.Assets=outcome.Assets!;
            }
            Check.True(LocalItemRules.All(f.Assets).All(i=>i.InstanceId!=source.InstanceId));
            if(id==490016729)Check.Equal((byte)0x21,f.Account.Selected!.Gameplay.Progression.GrowType);
            else foreach(uint quest in ticket.Arguments)
                Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[(ushort)quest]);
            string committed=f.Facts();
            var duplicate=await executor.ExecuteAsync(request with {Sequence=2},f.Context(),default);
            Check.Equal(LocalQuestTicketStatus.Rejected,((LocalQuestTicketOutcome)duplicate.Outcome!).Result);
            Check.True(duplicate.Prepared is null);Check.Equal(committed,f.Facts());
        }
        Check.Equal((byte)0x13,LocalEquipmentSlotRules.UnlockMask(f.Account.Selected!.Gameplay.Quests));
        Check.Equal(4,f.Assets.Receipts.Count);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)0x21,f.Account.Selected!.Gameplay.Progression.GrowType);
        Check.Equal((byte)0x13,LocalEquipmentSlotRules.UnlockMask(f.Account.Selected.Gameplay.Quests));
        Check.Equal(4,f.Assets.Receipts.Count);
        Check.True(!LocalItemRules.All(f.Assets).Any());
    }

    private sealed class NoSkills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>throw new InvalidOperationException("Equipment quest unexpectedly accessed skills");
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>throw new InvalidOperationException("Equipment quest unexpectedly reset skills");
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }
    private sealed class Bootstrap(ICommandExecutor next):ICommandExecutor,IFrameHandler
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):next.ExecuteAsync(command,context,token);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Use of a prepared ticket was misrouted");
    }
    private static async Task GrantedSlotTickets()
    {
        bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
            await GrantedSlotTicketsNative();
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=native;}
    }
    private static async Task GrantedSlotTicketsNative()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([649,650,674,675,2635,2636]);
        var items=new LocalPvfItemTemplates(resources);
        var commerce=new LocalCommerceCatalog(resources);
        var f=await QuestCinematicTests.Fixture.Create("gm-granted-slot-tickets");
        await f.Save(f.Account.Selected! with {Level=100});
        await f.Position(38,1,450,234);
        var executor=new Bootstrap(new LocalQuestTicketExecutor(f.Store,commerce.FindQuestTicket,quests,new NoSkills(),
            new LocalGameplayRulesTests.ProgressionCatalog(),items,new TicketTown(),f.Executor()));
        await using var session=new GameSession(8,executor);
        await f.Reconnect(session.Id);
        var handler=new LocalQuestTicketModule(quests).Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),executor)]).Single().Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=0;
        foreach(var (id,mask) in new (uint,byte)[]{(10319001,1),(490709732,0x11),(490709725,0x13)})
        {
            Check.True(commerce.FindQuestTicket(id) is null&&items.GetGrantedQuestTicket(id) is null);
            items.PrepareGm(id);
            var grant=LocalGiftBoxRules.Grant(items.GetGm(id)!,1,DateTimeOffset.UtcNow);
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
            await session.SubmitAsync(new Seed(f.Account,f.Assets));
            byte[] body=new byte[19];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body,source.Slot);body[7]=130;
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,++sequence,[..body,..new byte[13]]);
            var packet=Serve100.Protocol.Native.NativeGameCodec.LengthCandidates(raw)
                .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer)).First(BodyProbes.For(507)!.Accepts);
            Check.Bytes(body,packet.Body);
            frames.Clear();
            var used=await handler.HandleAsync(packet,context,default);
            Check.True(used.Outcome=="LocalQuestTicketUsed",used.Detail??used.Outcome);
            f.Sync(session);
            Check.True(LocalItemRules.All(f.Assets).All(i=>i.InstanceId!=source.InstanceId));
            Check.Equal(mask,LocalEquipmentSlotRules.UnlockMask(f.Account.Selected!.Gameplay.Quests));
            Check.True(frames.All(p=>p.Class==0)&&frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,2,342,561,21,1330}));
            Check.Bytes([0,1,0,(byte)source.Slot,0,255,255,255,255,..new byte[147]],frames[0].Body);
            Check.Equal((byte)1,frames[1].Body[0]);Check.Equal((byte)0x13,frames[1].Body[129]);
            Check.Bytes(LocalActorProjection.Mode1(context,LocalEntryModule.View(f.Account.Selected!),true),frames[1].Body);
            Check.Equal((byte)0x10,frames[4].Body[4]);Check.Equal((byte)100,frames[4].Body[5]);
            Check.Bytes([1,1,..new byte[14]],frames[5].Body);
            frames.Clear();
            Check.Equal("LocalQuestTicketReplay",(await handler.HandleAsync(packet,context,default)).Outcome);
            Check.True(frames.All(p=>p.Class==0)&&frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,2,342,561,21,1330}));
            var repeated=await handler.HandleAsync(packet with {Sequence=++sequence},context,default);
            Check.Equal("LocalQuestTicketRejected",repeated.Outcome);
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)0x13,LocalEquipmentSlotRules.UnlockMask(f.Account.Selected!.Gameplay.Quests));
        Check.Equal(3,f.Assets.Receipts.Count);
    }
    private static Task EquipmentSlotProjection()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([649,650,674,675,2635,2636]);
        Check.True(quests.All.All(q=>q.UnsupportedReason is null));
        foreach(ushort id in new ushort[]{674,675,2635})
        {
            var hunt=quests.Get(id)!;
            Check.True(hunt is {Kind:LocalQuestKind.HuntMonster,Grade:"side",Parent:0});
            var dungeon=new LocalDungeonDefinition(checked((uint)hunt.Data[0]),1,0,0,0,new(0,0,1,[])){Difficulty=2};
            Check.True(LocalQuestsRules.IsStandaloneDungeonOffer(hunt,dungeon));
            Check.True(!LocalQuestsRules.IsStandaloneDungeonOffer(hunt,dungeon with {Difficulty=1}));
            Check.True(!LocalQuestsRules.IsStandaloneDungeonOffer(hunt,dungeon with {Id=99999}));
        }
        foreach(var (id,gold) in new (ushort,uint)[]{(649,150000),(650,400000),(2636,500000)})
        {
            var handIn=quests.Get(id)!;
            Check.True(handIn is {Kind:LocalQuestKind.Seeking,Materials.IsEmpty:false});
            Check.Equal(gold,handIn.GoldRequirement);
        }
        Check.True(quests.TicketQuests.All(q=>q.EquipmentSlotQuest&&q.UnsupportedReason is null));
        var c=new LocalCharacter(1,0,"SLOTS",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=1}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        byte[] Manual(LocalCharacter character)=>LocalQuestsModule.ProjectionPackets(character,assets,quests).Single(p=>p.Opcode==21).Body;
        Check.Bytes(LocalQuestsPackets.Available(100,[674,675,2635]),Manual(c));
        var index=resources.ReadIndex("stackable",1024*1024);
        foreach(var row in new (uint Item,ushort First,ushort Last)[]{(490016730,674,649),(490016731,675,650),(490016732,2635,2636)})
        {
            string path=index.Entries[row.Item];
            var ticket=LocalQuestTicketResources.Parse(row.Item,resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
            Check.Equal(130u,ticket.NativeAction);Check.True(!ticket.ActionPacket);
            Check.True(ticket.Arguments.Contains(row.First)&&ticket.Arguments.Contains(row.Last));
            var terminal=quests.TicketQuests.Single(q=>q.Id==row.Last);
            Check.Equal("slot expansion",terminal.RewardType);
            Check.Equal(row.Last==649?0:row.Last==650?1:2,terminal.RewardArguments.Single());
            var partial=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(row.First,1)}}};
            Check.True(LocalQuestTicketRules.EquipmentSlotCandidates(partial,quests).Contains(row.Last));
            var completion=LocalQuestTicketRules.Complete(c,ticket,quests.TicketQuests,new NoSkills());
            Check.True(completion.Completed.Order().SequenceEqual(new[]{row.First,row.Last}.Order()));
            Check.Equal(c.Gameplay.Progression,completion.Character.Gameplay.Progression);
            Check.True(completion.Character.Gameplay.Quests.Active.IsEmpty);Check.Equal(0L,completion.Gold);Check.True(completion.Titles.IsEmpty);
            Check.Throws<InvalidDataException>(()=>LocalQuestTicketRules.Complete(completion.Character,ticket,quests.TicketQuests,new NoSkills()));
            Check.True(!LocalQuestTicketRules.EquipmentSlotCandidates(completion.Character,quests).Any(id=>ticket.Arguments.Contains(id)));
            c=completion.Character;
        }
        Check.Bytes(LocalQuestsPackets.Available(100,[]),Manual(c));
        Check.Equal(6,c.Gameplay.Quests.Cleared.Count);
        Check.Equal((byte)0x13,LocalEquipmentSlotRules.UnlockMask(c.Gameplay.Quests));
        return Task.CompletedTask;
    }

    private static Task MagicStonePrerequisite()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        string text=resources.ReadText(resources.ReadIndex("quest",1024*1024).Entries[675],1024*1024);
        var quest=LocalQuestCatalog.ParseTicket(675,text);Check.True(quest.Required.IsEmpty);Check.True(quest.UnsupportedReason is null);
        Check.Equal((byte)65,quest.MinimumLevel);Check.Equal("佩戴魔法石的资格 (1/2)",quest.Name);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(676,text));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(675,text+"\n"));
        // 普通任务已能解析 675 的原生空前置。仍须保留勇士难度和全部三个击杀条件。
        var ordinary=LocalQuestCatalog.Parse(675,text);
        Check.True(ordinary.Required.IsEmpty&&ordinary.Kind==LocalQuestKind.HuntMonster);
        Check.True(ordinary.Data.SequenceEqual(new[]{82,2,61710,1,82,2,56503,1,82,2,56502,1}));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(675,text.Replace("[/pre required quest]","30000\n[/pre required quest]")));
        return Task.CompletedTask;
    }

    private static Task Acquisition()
    {
        var acquired=LocalPvfGiftItemTemplates.Parse(490016728,false,Ticket,Hash);
        Check.Equal((byte)50,acquired.MinimumLevel);Check.Equal(Hash,acquired.ResourceHash);
        Check.True(acquired.PvfGiftItem);Check.Equal(1922220000L,acquired.ResourceExpiration!.Value);
        string third=Ticket.Replace("50\n[stackable type]","0\n[stackable type]",StringComparison.Ordinal)
            .Replace("[first awaken clear]` 1 1","[third awaken clear]` 0",StringComparison.Ordinal);
        var original=LocalQuestTicketResources.Parse(10314891,third,Hash);
        var template=LocalPvfGiftItemTemplates.Parse(10314891,false,third,Hash);
        Check.Equal((byte)0,original.MinimumLevel);Check.Equal((byte)1,template.MinimumLevel);
        Check.Equal(Hash,template.ResourceHash);Check.Equal((uint)241,original.NativeAction);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10314891,false,third,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1_234_567,false,Ticket.Replace("first awaken clear","unknown effect",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1_234_567,false,Ticket.Replace("1 1\n[/action type]","1 2\n[/action type]",StringComparison.Ordinal),Hash));
        return Task.CompletedTask;
    }

    private static Task Definitions()
    {
        string text=Ticket+"[maximum level]\n75\n[impossible jobs]\n`gun blader`\n[/impossible jobs]\n[unable use grow type]\n12 3 12 4\n[impossible contents]\n`hardcore mode` `ban redeemitem`\n[/impossible contents]\n[need material]\n490011834 180\n";
        var ticket=LocalQuestTicketResources.Parse(490016728,text,Hash);
        Check.Equal(LocalQuestTicketKind.FirstAwakening,ticket.Kind);Check.Equal((uint)119,ticket.NativeAction);
        Check.Equal((uint)1000,ticket.CooldownMilliseconds);Check.Equal((ushort)(1<<15),ticket.ImpossibleJobs);
        Check.Equal(2,ticket.UnableUseGrowTypes.Length);Check.Equal((byte)75,ticket.MaximumLevel);
        Check.True(ticket.UsablePlaces.SequenceEqual(new[]{"village","seria room"}));
        Check.Equal(new LocalQuestItemRequirement(490011834,180),ticket.PurchaseMaterials.Single());
        var any=LocalQuestTicketResources.Parse(490016730,Ticket.Replace("[first awaken clear]` 1 1","[any quest clear]` 674 649",StringComparison.Ordinal).Replace("[use action packet]\n1","[use action packet]\n0",StringComparison.Ordinal),Hash);
        Check.Equal((uint)130,any.NativeAction);Check.True(!any.ActionPacket);Check.True(any.Arguments.SequenceEqual(new uint[]{674,649}));
        foreach(string invalid in new[]{"`[any quest clear]` 649 649","`[any quest clear]` 0","`[epic quest clear]` 256","`[third awaken clear]` 1"})
            Check.Throws<InvalidDataException>(()=>LocalQuestTicketResources.Parse(123,Ticket.Replace("`[first awaken clear]` 1 1",invalid,StringComparison.Ordinal),Hash));
        Check.True(LocalQuestTicketResources.Parse(123,Ticket+"[unknown permission]\n1\n",Hash).UnsupportedReason is not null);
        return Task.CompletedTask;
    }

    private static Task Dependencies()
    {
        const uint box=490016727;
        uint[] ids=[490016728,490016729,490016730,490016731,490016732,490016733,490016791];
        var texts=new Dictionary<string,string>();var stackable=new Dictionary<long,string>{{box,"stackable/box.stk"}};
        string source="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[booster]` 0\n[stack limit]\n100\n[attach type]\n`[trade]`\n[booster info]\n";
        foreach(uint id in ids)
        {
            string path=$"stackable/{id}.stk";stackable[id]=path;texts[path]=Ticket;
            source+=$"[etc]\n1 {id} 10000 1\n[/etc]\n";
        }
        texts["stackable/box.stk"]=source+"[/booster info]\n";
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",stackable},{"equipment",new Dictionary<long,string>()}});
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([box]);
        Check.Equal(7,catalog.Tickets.Count);Check.Equal(8,catalog.Templates.Count);
        var definition=catalog.Get(box)!;var rewards=definition.RandomPools.SelectMany(pool=>pool.Entries).Select(entry=>entry.Reward).ToArray();
        Check.Equal(7,rewards.Length);Check.True(rewards.All(r=>r.Template is not null&&r.UnavailableReason is null));
        var frozen=catalog.Tickets;catalog.Prepare([box]);Check.True(frozen.SequenceEqual(catalog.Tickets));
        return Task.CompletedTask;
    }

    private static Task Metadata()
    {
        var q=LocalQuestCatalog.ParseTicket(649,Quest);
        Check.Equal("unmigrated objective",q.ObjectiveType);Check.Equal((byte)60,q.MinimumLevel);Check.Equal((byte)255,q.MaximumLevel);
        Check.Equal("slot expansion",q.RewardType);Check.Equal(0,q.RewardArguments.Single());Check.True(q.UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(649,Quest));
        string qualifications="[pre required quest]\n674\n[/pre required quest]\n[pre required quest answer]\n100 1\n[/pre required quest answer]\n[collision quest]\n200\n[/collision quest]\n[disable quest clear]\n[impossible achievement quest]\n[isNotClear LevelUp System]\n";
        q=LocalQuestCatalog.ParseTicket(649,Quest+qualifications);
        Check.Equal((ushort)674,q.Required.Single().Single());Check.Equal(((ushort)100,(byte)1),q.Answers.Single());
        Check.Equal((ushort)200,q.Collisions.Single());Check.Equal(3,q.ProhibitedFlags.Length);
        Check.True(LocalQuestCatalog.ParseTicket(649,Quest+"[unknown qualification]\n1\n").UnsupportedReason is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(649,Quest+"[pre required quest]\n0\n[/pre required quest]\n"));
        string rewards=Quest.Replace("`[slot expansion]`","`[item]`",StringComparison.Ordinal).Replace("0\n[/reward int data]","0 100 40001 1 40002 `[job]` 15 3 2\n[/reward int data]",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(649,rewards);Check.Equal((uint)100,q.GoldAward);Check.Equal(2,q.RewardRows.Length);
        Check.Equal(15,q.RewardRows[1].Job);Check.Equal(3,q.RewardRows[1].Grow);Check.Equal(1,q.Rewards.Length);
        string emptyReward=Quest.Replace("`[slot expansion]`","",StringComparison.Ordinal)
            .Replace("0\n[/reward int data]","0 0\n[/reward int data]",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(975,emptyReward);Check.True(q.ProhibitedFlags.IsEmpty);Check.Equal(0u,q.GoldAward);
        Check.True(LocalQuestCatalog.ParseTicket(975,emptyReward.Replace("0 0\n[/reward int data]","0 1\n[/reward int data]",StringComparison.Ordinal)).ProhibitedFlags.Contains("reward type: "));
        string variant="[change depend on grow job]\n[character]\n`[creator mage]` -1 -1\n[name]\n`Variant name`\n[/change depend on grow job]\n";
        string named=Quest+"[name]\n`Root name`\n"+variant+variant.Replace("creator mage","demonic swordman",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(6420,named);Check.Equal("Root name",q.Name);Check.True(q.UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,named+"[name]\n`Duplicate root`\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,Quest+variant.Replace("[/change depend on grow job]\n","",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,Quest+"[/change depend on grow job]\n"));
        string hide=Quest+"[condition quest hide]\n3156\n[/condition quest hide]\n";
        q=LocalQuestCatalog.ParseTicket(649,hide);Check.Equal((ushort)3156,q.ConditionQuestHide.Single());
        Check.True(q.ProhibitedFlags.Contains("condition quest hide"));
        Check.True(LocalQuestCatalog.ParseTicket(4873,hide).ProhibitedFlags.Contains("condition quest hide"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(4873,hide.Replace("3156","0",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Policy()
    {
        var policy=LocalQuestCatalog.ParseTicketPolicy("[available quest grade]\n0\n[/available quest grade]\n[except quest index]\n649 650\n[/except quest index]\n[coupon item index]\n[/coupon item index]\n[level section reward]\n[/level section reward]\n",Hash);
        Check.Equal(0,policy.AvailableQuestGrades.Single());Check.True(policy.ExceptQuestIds.SequenceEqual(new ushort[]{649,650}));
        Check.True(policy.CouponItemIds.IsEmpty);Check.Equal(Hash,policy.ResourceHash);
        Check.True(LocalQuestCatalog.ParseTicket(649,Quest).UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicketPolicy("[except quest index]\n30000\n",Hash));
        return Task.CompletedTask;
    }
}
