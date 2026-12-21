using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineCommunicatorTests
{
    private const ushort Id=12122;
    private const string Text="[grade]\n`[epic]`\n[type]\n`[use item n meet npc]`\n[sub type]\n1\n[int data]\n1 10312154 1 100000198\n[/int data]\n[level]\n95 10000\n[npc index]\n100000301\n[complete npc index]\n100000198\n[go guide]\n76 0 100000198 -1 `[bottom]`\n[pre required quest]\n12121\n[/pre required quest]\n";
    private static LocalQuestDefinition Definition()=>LocalQuestCatalog.Parse(Id,Text) with
    {CommunicatorTarget=new(new('A',64),new('B',64),new(76,0,1783,300,5)),NpcRangeTarget=new(100000198,76,0,1916,292,new('B',64))};
    private static LocalQuestTriggerCommand Echo=>new(Id,0x10,0){HasExplicitTrigger=true};
    private static LocalQuestTriggerCommand Meet=>new(Id,0x20,0){HasExplicitTrigger=true};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline communicator native507 bounded nineteen-byte request and success failure consumers",Wire);
        yield return("Mainline communicator use and meeting survive transaction rollback real recovery barrier and new owner",Transaction);
        yield return("Mainline communicator completion preserves unlimited repeat transport and persisted cooldown",RepeatAfterClaim);
        yield return("Mainline communicator owner rejects forged progress stale routes receipts and unrelated replay",Rejections);
        yield return("Mainline communicator Host commits before507 then23 and24 and retains commit after send failure",Host);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Mainline communicator actual12121 item12122 scene and12123 dependency stay resource-bound",ActualResources);}
    private static async Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(provider);quests.Prepare(new ushort[]{12121,12122,12123});var q=quests.Get(Id)!;
        Check.True(LocalCommunicatorRules.Supported(q),q.UnsupportedReason??"communicator resources");
        Check.True(quests.Get(12121)!.Rewards.Any(r=>r.Template==10312154&&r.Count==1));
        Check.True(quests.Get(12123)!.Required.Any(g=>g.Contains(Id)));Check.Equal((byte)97,quests.Get(12123)!.MinimumLevel);
        Check.Equal(new LocalTownPoint(76,0,1783,300,5),q.CommunicatorTarget!.Arrival);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(new uint[]{10312154});var template=templates.Get(10312154)!;
        Check.True(template is not null);Check.Equal((ushort)65,template!.FirstBagSlot);Check.Equal((ushort)120,template.LastBagSlot);
        Check.Equal((byte)96,template.MinimumLevel);Check.Equal(1U,template.StackLimit);
        Check.Equal(template.ResourceHash,q.CommunicatorTarget.ItemHash);
        string item=provider.ReadText("stackable/10312001/10312154.stk",1024*1024);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312154,false,item,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312155,false,item,template.ResourceHash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312154,false,item.Replace("3000","3001"),template.ResourceHash));
        var catalog=new LocalCommerceCatalog(provider);bool previous=ResourcePins.Strict;
        try{ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);catalog.Prepare();}
        finally{ResourcePins.Strict=previous;}
        var f=await QuestCinematicTests.Fixture.Create("communicator-shop");var c=f.Account.Selected!;
        await f.Save(c with {Level=96,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(12121,1)}}});
        var purchase=new LocalNpcBuyCommand(25,10312154,1,100000198,100000311);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(f.Account.Selected!,purchase.Npc,purchase.Shop,purchase.Template));
        await f.Position(76,0,1783,300);
        var offer=catalog.ResolveNpc(f.Account.Selected!,purchase.Npc,purchase.Shop,purchase.Template);
        Check.Equal(10000u,offer.UnitPrice);Check.True(offer.Materials.IsEmpty&&!offer.Equipment);
        var wallet=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(Gold:10000-f.Assets.Gold));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,wallet,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var executor=new LocalCommerceExecutor(f.Store,catalog,templates,new FoundationExecutor());
        var bought=await NpcPurchaseTests.Buy(f,executor,purchase);
        var source=f.Assets.Items.Single(r=>r.Template.TemplateId==10312154);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(1u,source.Count);Check.Equal(template.ResourceHash,source.Template.ResourceHash);
        var context=f.Context();
        var replay=await executor.ExecuteAsync(purchase,new(f.Account.OwnerGuid,context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),bought.Replay!)}),default);
        Check.True(replay.Prepared is null&&replay.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Replayed});
        var denied=await executor.ExecuteAsync(purchase with {Sequence=26},f.Context(),default);
        Check.True(denied.Prepared is null&&denied.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(0L,f.Assets.Gold);Check.True(LocalItemRules.Same(source,f.Assets.Items.Single(r=>r.Template.TemplateId==10312154)));
    }
    private static byte[] Body(ushort slot)=>new PacketWriter(19).U16(slot).U8(0).U32(0).U32(239).U32(0).U32(0).Bytes();
    private static Task Wire()
    {
        var original=Definition().CommunicatorTarget! with {ItemHash=LocalCommunicatorTarget.OriginalItemHash};
        var alternate=original with {ItemHash=LocalCommunicatorTarget.AlternateItemHash};
        Check.True(original.MatchesItem(original.ItemHash)&&!original.MatchesItem(alternate.ItemHash));
        Check.True(alternate.MatchesItem(alternate.ItemHash)&&alternate.MatchesItem(original.ItemHash));
        Check.True(!alternate.MatchesItem(new string('F',64)));
        byte[] known=Convert.FromHexString("69000000000000EF0000000000000000000000");
        var useEcho=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("21005A2F100000"));
        var meetEcho=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("21005A2F200000"));
        Check.True(useEcho.HasExplicitTrigger&&meetEcho.HasExplicitTrigger);Check.Equal((byte)0x10,useEcho.Trigger);Check.Equal((byte)0x20,meetEcho.Trigger);
        Check.Equal(Id,useEcho.Id);Check.Equal(Id,meetEcho.Id);
        Check.Bytes(known,Body(105));var dto=LocalCommunicatorPackets.Read(known);Check.Equal((ushort)105,dto.Slot);
        Check.Bytes(Convert.FromHexString("01690000EF000000"),LocalCommunicatorPackets.Accepted(105));
        Check.Bytes(Convert.FromHexString("000000690000EF000000"),LocalCommunicatorPackets.Rejected(105));
        foreach(byte[] bad in new[]{known[..18],known.Concat(new byte[]{0}).ToArray(),new byte[]{0xfb,1}.Concat(known).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalCommunicatorPackets.Read(bad));
        foreach(int at in new[]{2,3,7,11,15}){var bad=(byte[])known.Clone();bad[at]++;Check.Throws<ProtocolException>(()=>LocalCommunicatorPackets.Read(bad));}
        foreach(string bad in new[]{Text.Replace("10312154","10312155"),Text.Replace("76 0","75 0"),Text.Replace("[sub type]\n1","[sub type]\n-1")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(Id,bad));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12123,Text));return Task.CompletedTask;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool Source=true,Target=true,Present=true,Room=false;
        public bool IsRoom(ushort t,ushort a)=>Room;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>t==76?Target:Source;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget t)=>Present&&c.Town==76&&c.Area==0;
    }
    private sealed class Fixture
    {
        public QuestCinematicTests.Fixture F=null!;public LocalQuestDefinition Quest=Definition();public Towns Towns=new();
        public LocalGameplayRulesTests.QuestCatalog Catalog=null!;public ICommandExecutor Executor=null!;public long Now=10000;
        public LocalTownRecovery Recovery=LocalTownRecovery.Empty;public LocalDungeonState Run=LocalDungeonState.Empty;
        public LocalCommunicatorReplay? Replay;
        public LocalCommunicatorCommand Request=>new(F.Assets.Items.Single().Slot,0,0,239,0,0);
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??F.Account)
                .Add(typeof(LocalAssetsSnapshot),assets??F.Assets).Add(typeof(LocalDungeonState),Run).Add(typeof(LocalTownRecovery),Recovery);
            if(Replay is not null)states=states.Add(typeof(LocalCommunicatorReplay),Replay);
            return new(F.Account.OwnerGuid,new(true,0,null,states));
        }
        public async Task<IModuleOutcome> Apply(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;var result=published.Outcome!;
            foreach(var state in result.StateChanges)switch(state)
            {
                case LocalAccountSnapshot a:F.Account=a;break;
                case LocalAssetsSnapshot a:F.Assets=a;break;
                case LocalTownRecovery r:Recovery=r;break;
                case LocalDungeonState r:Run=r;break;
                case LocalCommunicatorReplay r:Replay=r;break;
            }
            return result;
        }
        public async Task Use(LocalCommunicatorStatus expected=LocalCommunicatorStatus.Used,LocalCommunicatorCommand? request=null)
            =>Check.Equal(expected,((LocalCommunicatorOutcome)await Apply(request??Request)).Result);
        public async Task QuestCommand(SessionCommand command,LocalGameplayStatus expected)
            =>Check.Equal(expected,((LocalGameplayOutcome)await Apply(command)).Result);
        public uint Remaining()=>LocalQuestsRules.Remaining(F.Account.Selected!,F.Assets,Quest,Catalog);
        public string Facts()=>F.Facts()+"|"+LocalTownRules.Point(F.Account.Selected!);
        public static async Task<Fixture> Create(Guid? owner=null)
        {
            var x=new Fixture();x.Catalog=new(LocalQuestCatalog.Parse(12121,LocalGameplayRulesTests.MeetNpc),x.Quest){Award=25};
            x.F=await QuestCinematicTests.Fixture.Create("communicator",owner:owner,catalog:x.Catalog);
            var c=x.F.Account.Selected!;
            await x.F.Save(c with {Level=96,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(12121,1)}}});
            var item=new LocalItemTemplate(10312154,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,96,ushort.MaxValue,new('A',64));
            var next=LocalAssetsRules.PlanGrant(x.F.Account,x.F.Assets,new LocalAssetGrant(item,1,new(0,0)));
            using(var w=await x.F.Store.PrepareGameplayChangeAsync(x.F.Account,x.F.Assets,x.F.Account.Selected!,next,default))
            {w.Commit();x.F.Account=w.ProposedAccount;x.F.Assets=w.ProposedAssets;}
            var quests=new LocalQuestsExecutor(x.F.Store,x.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),x.Towns);
            x.Executor=new LocalRevivalExecutor(x.F.Store,new LocalCommunicatorExecutor(x.F.Store,x.Catalog,x.Towns,quests,()=>x.Now));
            await x.QuestCommand(new LocalQuestAcceptCommand(Id),LocalGameplayStatus.Accepted);return x;
        }
    }
    private static async Task Transaction()
    {
        var f=await Fixture.Create();Check.Equal(513U,f.Remaining());string original=f.Facts();var item=f.F.Assets.Items.Single();
        await f.QuestCommand(Echo,LocalGameplayStatus.Rejected);await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);Check.Equal(original,f.Facts());
        var preview=await f.Executor.ExecuteAsync(f.Request,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.Equal(original,f.Facts());Check.Equal((ushort)39,(await f.F.Store.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default)).Selected!.Town);
        f.F.Sql("CREATE TRIGGER reject_communicator BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'communicator atomic rollback'); END");
        try{await f.Use(LocalCommunicatorStatus.PersistenceFailure);}finally{f.F.Sql("DROP TRIGGER reject_communicator");}
        Check.Equal(original,f.Facts());Check.True((await f.F.Store.ReadAssetsAsync(f.F.Account,default)).Receipts.IsEmpty);
        await f.Use();Check.Equal(512U,f.Remaining());Check.True(LocalItemRules.Same(item,f.F.Assets.Items.Single()));
        Check.Equal((ushort)76,f.F.Account.Selected!.Town);Check.Equal(1U,f.F.Account.Selected.Gameplay.Quests.Active[Id].UsedItemCount);
        string saved=f.Facts();await f.Use(LocalCommunicatorStatus.Replay);Check.Equal(saved,f.Facts());
        await f.Use(LocalCommunicatorStatus.Rejected,f.Request with {Slot=(ushort)(item.Slot+1)});Check.Equal(saved,f.Facts());
        var echo=(LocalGameplayOutcome)await f.Apply(Echo);Check.Equal(LocalGameplayStatus.Progressed,echo.Result);Check.Equal(LocalQuestReply.AckOnly,echo.QuestReply);
        Check.True(echo.StateChanges.IsEmpty);Check.Equal(saved,f.Facts());await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);
        Check.True(((LocalTownRecoveryOutcome)await f.Apply(new LocalTownRecoveryConfirmedCommand())).Restored);
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);
        var old=f.Context();await f.F.Reconnect(Guid.NewGuid());f.Recovery=LocalTownRecovery.Empty;f.Replay=null;
        var stale=await f.Executor.ExecuteAsync(f.Request,old,default);Check.Equal(LocalCommunicatorStatus.LeaseLost,((LocalCommunicatorOutcome)stale.Outcome!).Result);
        LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,f.F.Assets,f.Quest);Check.Equal(512U,f.Remaining());
        f.F.Sql("CREATE TRIGGER reject_unrelated_position BEFORE UPDATE OF town,area,x,y,direction ON local_entry_characters BEGIN SELECT RAISE(ABORT,'ordinary quest must not write position columns'); END");
        try{await f.QuestCommand(Meet,LocalGameplayStatus.Progressed);}finally{f.F.Sql("DROP TRIGGER reject_unrelated_position");}
        Check.Equal(0U,f.Remaining());saved=f.Facts();
        await f.QuestCommand(Meet,LocalGameplayStatus.Progressed);Check.Equal(saved,f.Facts());
        f.F.Sql("CREATE TRIGGER reject_communicator_claim BEFORE UPDATE OF receipts_json ON local_character_receipts BEGIN SELECT RAISE(ABORT,'communicator claim rollback'); END");
        try{await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.PersistenceFailure);}finally{f.F.Sql("DROP TRIGGER reject_communicator_claim");}
        Check.Equal(saved,f.Facts());await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[Id]);Check.Equal(2,f.F.Assets.Receipts.Count);
        saved=f.Facts();await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);Check.Equal(saved,f.Facts());
    }
    private static async Task RepeatAfterClaim()
    {
        var f=await Fixture.Create();var item=f.F.Assets.Items.Single();await f.Use();await f.Apply(new LocalTownRecoveryConfirmedCommand());
        await f.QuestCommand(Meet,LocalGameplayStatus.Progressed);await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);
        var receipt=f.F.Assets.Receipts.Single(r=>r.Key.StartsWith("communicator:")).Value;var experience=f.F.Account.Selected!.Gameplay.Progression.Experience;
        await f.F.Position(39,0,2000,240);await f.Use(LocalCommunicatorStatus.Rejected);f.Now+=3000;
        await f.Use();Check.Equal(2,f.F.Assets.Receipts.Count);Check.True(!f.F.Account.Selected!.Gameplay.Quests.Active.ContainsKey(Id));
        Check.Equal(experience,f.F.Account.Selected.Gameplay.Progression.Experience);Check.True(LocalItemRules.Same(item,f.F.Assets.Items.Single()));
        Check.True(LocalItemRules.SameReceipt(receipt,f.F.Assets.Receipts[receipt.Key]));
        await f.F.Reconnect(Guid.NewGuid());f.Recovery=LocalTownRecovery.Empty;f.Replay=null;
        LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,f.F.Assets,f.Quest,true);
        await f.F.Position(39,0,2000,240);f.Now+=2999;await f.Use(LocalCommunicatorStatus.Rejected);f.Now++;await f.Use();
    }
    private static async Task Rejections()
    {
        var f=await Fixture.Create();var c=f.F.Account.Selected!;var a=c.Gameplay.Quests.Active[Id];
        foreach(var bad in new[]{a with {Answer=0},a with {UsedItemCount=1},a with {NpcMet=true},a with {Remaining=[0]}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.ValidateActive(f.Quest,bad));
        foreach(var bad in new[]{c with {Level=95},c with {Town=76},c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(12121)}}}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.Plan(f.F.Account with {Selected=bad},f.F.Assets,f.Quest,f.Request,f.Now,f.Towns));
        foreach(var changed in new[]{f.Quest with {Hash=new('C',64)},f.Quest with {CommunicatorTarget=f.Quest.CommunicatorTarget! with {ItemHash=new('D',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.Plan(f.F.Account,f.F.Assets,changed,f.Request,f.Now,f.Towns));
        var plan=LocalCommunicatorRules.Plan(f.F.Account,f.F.Assets,f.Quest,f.Request,f.Now,f.Towns);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var _=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,plan.Character,plan.Assets,default);});
        f.Towns.Source=false;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var _=await f.F.Store.PrepareCommunicatorAsync(f.F.Account,f.F.Assets,plan,default);});f.Towns.Source=true;
        f.Towns.Target=false;await f.Use(LocalCommunicatorStatus.Rejected);f.Towns.Target=true;
        f.Towns.Room=true;await f.Use(LocalCommunicatorStatus.Rejected);f.Towns.Room=false;
        await f.Use();var saved=f.F.Assets;var pair=saved.Receipts.Single();
        foreach(var bad in new (string Field,JsonNode Value)[]{("Character",JsonValue.Create((ushort)(f.F.Account.Selected!.Id+1))!),
            ("QuestHash",JsonValue.Create(new string('C',64))!),("ItemHash",JsonValue.Create(new string('D',64))!),
            ("SceneHash",JsonValue.Create(new string('E',64))!),("Instance",JsonValue.Create(Guid.Empty)!)})
        {
            var input=JsonNode.Parse(pair.Value.Input)!;input[bad.Field]=bad.Value;
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,saved with
                {Receipts=saved.Receipts.SetItem(pair.Key,pair.Value with {Input=input.ToJsonString()})},f.Quest));
        }
        f.Replay=f.Replay! with {Instance=Guid.NewGuid()};await f.Use(LocalCommunicatorStatus.Rejected);
        f.Replay=null;await f.Use(LocalCommunicatorStatus.Rejected);
        await f.Apply(new LocalTownRecoveryConfirmedCommand());f.Towns.Present=false;await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);f.Towns.Present=true;
        await f.QuestCommand(Echo with {HasExplicitTrigger=false},LocalGameplayStatus.Rejected);
        await f.QuestCommand(Meet with {Increment=1},LocalGameplayStatus.Rejected);
        await f.QuestCommand(new LocalQuestTriggerCommand(Id,0,0),LocalGameplayStatus.Rejected);
        // Abandon never erases the permanent use fact; a later real use restores
        // only this active objective and does not issue another reward receipt.
        await f.QuestCommand(new LocalQuestAbandonCommand(Id),LocalGameplayStatus.Abandoned);
        await f.QuestCommand(new LocalQuestAcceptCommand(Id),LocalGameplayStatus.Accepted);Check.Equal(513U,f.Remaining());
        await f.F.Position(39,0,2000,240);f.Now+=3000;await f.Use();Check.Equal(512U,f.Remaining());Check.Equal(1,f.F.Assets.Receipts.Count);
    }
    private sealed record BootstrapOutcome(Fixture F):IModuleOutcome
    {public string Status=>"SyntheticCommunicator";public ImmutableArray<IModuleState> StateChanges=>[F.F.Account,F.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture f=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CommunicatorBootstrap"}?ValueTask.FromResult(new CommandEffect("SyntheticCommunicator",new BootstrapOutcome(f)))
                :f.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task Host()
    {
        var bootstrap=new Bootstrap();await using var session=new GameSession(8,bootstrap);
        var f=await Fixture.Create(session.Id);bootstrap.f=f;
        await session.SubmitAsync(new ObserveFrameCommand("CommunicatorBootstrap"),default);
        var frames=new List<WirePacket>();bool fail=false;
        var context=new RouteContext(session,(bytes,_)=>
        {
            if(fail)throw new IOException("Synthetic send failure after commit");
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalRevivalModule.Routes(LocalCommunicatorModule.Routes([])).Single(x=>x.Key.Opcode==507).Value;
        WirePacket Packet(ushort slot)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,77,Body(slot)),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(Packet((ushort)(f.Request.Slot+1)),context,default);Check.Equal(1,frames.Count);
        Check.Bytes(LocalCommunicatorPackets.Rejected((ushort)(f.Request.Slot+1)),frames[0].Body);frames.Clear();
        fail=true;await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(Packet(f.Request.Slot),context,default));
        var committed=session.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal((ushort)76,committed.Selected!.Town);
        Check.Equal(1,(await f.F.Store.ReadAssetsAsync(committed,default)).Receipts.Count);long revision=committed.Selected.Revision;
        fail=false;await handler.HandleAsync(Packet(f.Request.Slot),context,default);
        Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,23),(0,24)}));
        Check.Bytes(LocalCommunicatorPackets.Accepted(f.Request.Slot),frames[0].Body);
        Check.Equal(revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
    }
}
