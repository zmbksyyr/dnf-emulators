using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetGrowthTests
{
    private static readonly string Hash=new('A',64);
    private const string Table="2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
    private sealed class Catalog:ILocalPetGrowthCatalog,ILocalPetCareCatalog
    {
        public LocalPetCareDefinition Pet=new(100330838,Hash,258,Hash,1,20,1,20,60,360,100,10,Hash);
        public LocalPetGrowthDefinition Definition=>LocalPetGrowthCatalog.Parse(Pet,Table,Hash);
        public LocalPetGrowthDefinition? Get(uint id)=>id==100330838?Definition:null;
        public LocalPetCareDefinition? GetPet(uint id)=>id==100330838?Pet:null;
        public LocalPetFeedDefinition? GetFeed(uint id)=>null;
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>PetGrowthTests.Hash;public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet growth PVF cumulative level thresholds maximum20 and native N102 six-byte contract",Rules);
        yield return("Pet growth first room clear shares death transaction rollback replay reconnect and native handler notification",Transaction);
        yield return("Pet growth and first hunt share the room clear revision and replay once",FirstHunt);
        yield return("Pet growth dedicated proof rejects forged EXP fields death and unfed unknown pets",Proof);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF golden Bobi experience table55 maximum20 and native cumulative315 boundary",Actual);
        yield return("Pet growth quest forms use PVF floors, satiety clock, room receipt and N102 through level 50",QuestForms);
    }
    private static LocalSpecialAsset Pet(LocalAccountSnapshot account)=>account.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C,LocalDungeonState Run)> Create(
        LocalSpecialTemplate? actual=null,ILocalPetCareCatalog? careCatalog=null)
    {
        var f=await QuestCinematicTests.Fixture.Create("pet-growth");var c=new Catalog();var character=f.Account.Selected!;
        var template=actual??(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:100330838) with {ResourceHash=Hash});
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[LocalGiftSpecialRewards.Pet(template,DateTimeOffset.UtcNow,"Bobi")]);
        await f.Save(character with {Gameplay=profile});character=f.Account.Selected!;
        await f.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with {Items=[Pet(f.Account) with {Location=3,Slot=26}]}}});
        var care=LocalPetCareRules.Plan(f.Account,f.Assets,careCatalog??c,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),LocalPetClockMode.Spending,false);
        using(var write=await f.Store.PreparePetCareAsync(f.Account,f.Assets,care,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0),new(2,5,0)]);
        var second=new LocalDungeonRoom(1,0,76127,[new(3,5,0)]);
        var definition=new LocalDungeonDefinition(3,1,1,2,0,room){Rooms=[room,second],ResourceHash=Hash};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
        {RunId=Guid.NewGuid(),ActorFirst=402,RewardLevel=22,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return(f,c,run);
    }
    private static CommandContext Context(QuestCinematicTests.Fixture f,LocalDungeonState run)=>f.Context() with
        {Snapshot=f.Context().Snapshot with {Modules=f.Context().Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
    private static LocalDungeonCombatExecutor Executor(QuestCinematicTests.Fixture f,ILocalPetGrowthCatalog c,ILocalDungeonDropCatalog? drops=null)=>new(f.Store,f.Catalog,
        new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true,drops,petGrowth:c);
    private static LocalDungeonDeathCommand Death(QuestCinematicTests.Fixture f,ushort actor)
    {
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);
        return new(actor,f.Account.Selected.Id,body.ToImmutableArray());
    }
    private static async Task<LocalDungeonCombatOutcome> Apply(QuestCinematicTests.Fixture f,ILocalPetGrowthCatalog c,LocalDungeonState run,ushort actor,
        ILocalDungeonDropCatalog? drops=null)
    {
        var effect=await Executor(f,c,drops).ExecuteAsync(Death(f,actor),Context(f,run),default);using var prepared=effect.Prepared;
        Check.True(prepared?.Commit() is null);var outcome=(LocalDungeonCombatOutcome)(prepared?.Success??effect).Outcome!;
        if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}return outcome;
    }
    private static Task Rules()
    {
        var d=new Catalog().Definition;
        foreach(var(exp,level) in new (uint,byte)[]{(0,1),(1,1),(2,2),(4,2),(5,3),(314,19),(315,20),(350,20),(uint.MaxValue,20)})
            Check.Equal(level,LocalPetGrowthRules.Level(d,exp));
        Check.Bytes(Convert.FromHexString("14003B010000"),LocalPetGrowthPackets.Experience(20,0,315));
        Check.Throws<ProtocolException>(()=>LocalPetGrowthPackets.Experience(20,1,315));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet,Table.Replace("2 5 9","2 2 9",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet with {MaximumLevel=50},Table,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet,Table+" 6000",Hash));
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):IModuleOutcome
    {public string Status=>"PetGrowthBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,Func<LocalDungeonState> run,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetGrowthBoot"}?ValueTask.FromResult(new CommandEffect("PetGrowthBoot",new Boot(f.Account,f.Assets,run()))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Transaction()
    {
        var(f,c,run)=await Create();ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        var first=await Apply(f,c,run,402);run=first.Run;Check.True(first.PetGrowth is null);Check.Equal(0u,Pet(f.Account).Pet!.Exp);
        string facts=f.Facts();var final=Death(f,403);
        using(var discard=(await Executor(f,c).ExecuteAsync(final,Context(f,run),default)).Prepared!){Check.True(discard is not null);}
        Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER reject_pet_growth BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'pet growth rollback'); END");
        try{var rolled=await Executor(f,c).ExecuteAsync(final,Context(f,run),default);Check.True(rolled.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)rolled.Outcome!).Result);}
        finally{f.Sql("DROP TRIGGER reject_pet_growth");}
        Check.Equal(facts,f.Facts());Check.True(!f.Assets.Receipts.ContainsKey(LocalPetGrowthRules.Key(run,run.Room!)));
        var cleared=await Apply(f,c,run,403);run=cleared.Run;Check.Equal(new LocalPetGrowthNotification(1,0,1),cleared.PetGrowth);
        Check.Equal(1u,Pet(f.Account).Pet!.Exp);Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
        facts=f.Facts();var replay=await Apply(f,c,run,403);Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.True(replay.PetGrowth is null);Check.Equal(facts,f.Facts());
        // The next room's actual C39 handler commits before publishing N102.
        await using var active=new GameSession(8,new Bootstrap(f,()=>run,Executor(f,c)));
        await f.Reconnect(active.Id);var care=LocalPetCareRules.Plan(f.Account,f.Assets,c,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),LocalPetClockMode.Spending,false);
        using(var write=await f.Store.PreparePetCareAsync(f.Account,f.Assets,care,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch,Room=run.Definition!.Rooms[1],InitializedRooms=run.InitializedRooms.Add((1,0))};
        await active.SubmitAsync(new ObserveFrameCommand("PetGrowthBoot"));
        var frames=new List<WirePacket>();var route=new RouteContext(active,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalDungeonCombatModule.Routes([],f.Catalog).Single(route=>route.Key.Opcode==39).Value;
        var request=Death(f,LocalDungeonNavigation.ActorBase(run));var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,9,request.CompleteBody.AsSpan()),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,route,default);
        Check.Bytes(Convert.FromHexString("020002000000"),frames.Single(x=>x.Opcode==102).Body);
        Check.Equal((ushort)38,frames[0].Opcode);Check.Equal(2u,Pet(active.Snapshot.Get<LocalAccountSnapshot>()!).Pet!.Exp);
        facts=f.Facts();frames.Clear();await handler.HandleAsync(packet,route,default);Check.True(frames.All(x=>x.Opcode!=102));Check.Equal(facts,f.Facts());
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)2,Pet(f.Account).Pet!.Level);Check.Equal(2u,Pet(f.Account).Pet!.Exp);
    }
    private static async Task FirstHunt()
    {
        var (f,c,run)=await Create();
        var drops=DungeonDropResourceTests.FirstHuntCatalog(run.Definition!,probabilities:"1 5 0 0 10000 0 0");
        run=(await Apply(f,c,run,402,drops)).Run;
        long revision=f.Assets.Revision+1;
        var cleared=await Apply(f,c,run,403,drops);
        Check.Equal(LocalDungeonCombatStatus.Accepted,cleared.Result);
        Check.Equal(new LocalPetGrowthNotification(1,0,1),cleared.PetGrowth);
        run=cleared.Run;var room=run.Room!;
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,saved,run,room,403);
        Check.True(death.FirstHunt is {Kind:LocalDungeonHuntKind.Named,History:LocalDungeonHuntHistory.First,Code:2});
        string index=LocalDungeonFirstHuntRules.IndexKey(LocalDungeonHuntKind.Named,2,run.Definition!.Difficulty);
        Check.Equal(revision,saved.Receipts[LocalDungeonCombatRules.DeathKey(run,room,403)].Revision);
        Check.Equal(revision,saved.Receipts[index].Revision);
        Check.Equal(revision,saved.Receipts[LocalPetGrowthRules.Key(run,room)].Revision);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,
            saved with {Receipts=saved.Receipts.Remove(index)},run,room,403));
        var replay=await Apply(f,c,run,403,drops);
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.True(replay.PetGrowth is null);
        Check.Equal(1u,Pet(f.Account).Pet!.Exp);Check.Equal(revision,f.Assets.Revision);
    }
    private static async Task Proof()
    {
        var(f,c,run)=await Create();var first=await Apply(f,c,run,402);run=first.Run;
        var raw=await new LocalDungeonCombatExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true)
            .ExecuteAsync(Death(f,403),Context(f,run),default);
        LocalDungeonCombatOutcome death;using(var prepared=raw.Prepared!){death=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;}
        // Prepared storage materializes revision; restore candidate values for a new proof.
        string deathKey=LocalDungeonCombatRules.DeathKey(run,run.Room!,403);
        var next=death.Assets! with {Revision=f.Assets.Revision,Receipts=death.Assets!.Receipts.SetItem(deathKey,death.Assets.Receipts[deathKey] with {Revision=0})};
        var character=death.Account.Selected! with {Revision=f.Account.Selected!.Revision};
        var plan=LocalPetGrowthRules.Plan(f.Account,f.Assets,character,next,run,403,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),c)
            ??throw new InvalidDataException("Synthetic pet growth qualification was not prepared");
        LocalPetGrowthRules.ValidatePlan(f.Account,f.Assets,plan);
        foreach(var bad in new[]{plan with {Notification=plan.Notification with {Experience=99}},plan with {Actor=402},
            plan with {Assets=plan.Assets with {Receipts=plan.Assets.Receipts.Remove(deathKey)}}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePetGrowthAsync(f.Account,f.Assets,bad,default);});
        var target=Pet(f.Account);var forged=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with
            {Items=[target with {Pet=target.Pet! with {Exp=99,Name="Forged"}}]}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePetGrowthAsync(f.Account,f.Assets,plan with {Character=forged},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        foreach(var pet in new[]{target.Pet! with {Level=20,Exp=315},target.Pet! with {ModeFlag=1},target.Pet! with {SatietyClock=target.Pet.SatietyClock! with {Baseline=0}},target.Pet! with {SatietyClock=null}})
        {
            var account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=f.Account.Selected.Gameplay.SpecialAssets with {Items=[target with {Pet=pet}]}}}};
            Check.True(LocalPetGrowthRules.Plan(account,f.Assets,account.Selected,next,run,403,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),c) is null);
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var care=new LocalPetCareCatalog(provider);care.Prepare();var growth=new LocalPetGrowthCatalog(provider,care);growth.Prepare();var definition=growth.Get(100330838)!;
        Check.Equal(55,definition.Thresholds.Length);Check.Equal(315u,definition.Thresholds[18]);Check.Equal((byte)20,LocalPetGrowthRules.Level(definition,315));Check.True(growth.Get(63023) is null);
        return Task.CompletedTask;
    }
    private static async Task QuestForms()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(provider);
        quests.Prepare([2102,2104,2105,2108,2109,2110,2111,2112,20624,20625,20626,20627,20628]);
        var commerce=new LocalCommerceCatalog(provider);
        var care=commerce.PetCare;var growth=commerce.PetGrowth;
        care.Prepare(quests.All);growth.Prepare();
        var forms=quests.All.Select(q=>q.PetQuest!).ToArray();
        var templates=forms.SelectMany(s=>s.Sources).Concat(forms.Where(s=>s.Output!=null).Select(s=>s.Output!.TemplateId)).Distinct().ToArray();
        Check.Equal(18,templates.Length);
        foreach(uint id in templates)
        {
            var d=growth.Get(id)!;
            Check.True(d.Pet.QuestForm&&d.Pet==care.GetPet(id));
            Check.Equal((byte)50,LocalPetGrowthRules.Level(d,d.Thresholds[48]));
        }
        Check.True(growth.Get(63007) is null&&care.GetPet(63007) is null&&growth.Get(63023) is null);
        Check.Equal((byte)20,growth.Get(100330838)!.Pet.MaximumLevel);
        Check.Bytes(Convert.FromHexString("200096030000"),LocalPetGrowthPackets.Experience(32,0,918));
        Check.Throws<ProtocolException>(()=>LocalPetGrowthPackets.Experience(51,0,0));
        var source=new LocalPvfSpecialTemplates(provider);source.Prepare([63001]);
        var (f,_,run)=await Create(source.Get(63001)!,care);
        Check.True(Pet(f.Account).Pet is {Level:1,Exp:0,SatietyClock.Mode:LocalPetClockMode.Spending});
        var first=await Apply(f,growth,run,402);
        Check.True(first.PetGrowth is null);
        var clear=await Apply(f,growth,first.Run,403);
        Check.Equal(new LocalPetGrowthNotification(20,0,316),clear.PetGrowth);
        Check.Equal((byte)32,LocalPetGrowthRules.Level(growth.Get(63001)!,918));
        Check.True((await Apply(f,growth,clear.Run,403)).PetGrowth is null);
        await f.Reconnect(Guid.NewGuid());
        Check.True(Pet(f.Account).Pet is {Level:20,Exp:316});
    }
}
