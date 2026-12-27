using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Tests;

internal static class EmpireArenaTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Empire arena account day purchase rollback and cold read",AdventureStoreTests.EmpirePayment);
        yield return("Empire arena captain eligibility, reset and cumulative rewards",Rules);
        if(File.Exists(Path.Combine(Program.Root,"Data/Pvf/Script.pvf")))
        {
            yield return("Empire arena PVF ordinary and hard route, named targets and material templates",Maps);
            yield return("Empire arena two-character SQLite team, single debit, hard fight and credited rounds",Fight);
        }
    }
    private static async Task Rules()
    {
        var f=await LocalGmGameTests.New("empire-team");
        var owner=f.Account.Selected! with {Level=90};
        var partner=owner with {Id=checked((ushort)(owner.Id+1))};
        var account=f.Account with {Selected=owner,Characters=[owner,partner]};
        var team=new LocalEmpireTeam(owner.Id,partner.Id,1);
        Check.True(team.Resolve(account)==partner);
        Check.True(team.Resolve(account with {Selected=partner}) is null);
        Check.True(team.Resolve(account with {Characters=[owner,partner with {Level=89}]}) is null);
        var reset=new DateTimeOffset(2026,12,26,6,0,0,TimeSpan.FromHours(8));
        Check.Equal(LocalEmpireArenaRules.Day(reset)-1,LocalEmpireArenaRules.Day(reset.AddSeconds(-1)));
        var ticket=new LocalEmpireTicket(1,2,0,0);
        var rewards=Enumerable.Range(1,7).Select(i=>ticket.Reward((byte)i)).ToArray();
        Check.Equal(27,rewards.Sum(r=>(int)r.A));Check.Equal(30,rewards.Sum(r=>(int)r.B));
        Check.Throws<InvalidDataException>(()=>ticket.Reward(8));
        var thursday=new DateTimeOffset(2026,12,31,6,0,0,TimeSpan.FromHours(8));
        var before=thursday.AddSeconds(-1);
        var hard=ticket with {Day=LocalEmpireArenaRules.Day(before),PaidStages=7};
        var other=partner with {Job=5};
        Check.True(hard.Record(owner,other,29999,before).Best is null);
        Check.True((hard with {Mode=1}).Record(owner,other,40000,before).Best is null);
        Check.True((hard with {PaidStages=6}).Record(owner,other,40000,before).Best is null);
        var score=hard.Record(owner,other,45000,before).Record(owner,other,50000,before);
        Check.Equal(45000u,score.CurrentBest(before)!.Milliseconds);
        var faster=score.Record(other,owner,30000,before);
        var body=LocalEmpireArenaModule.BestTime(faster.CurrentBest(before));
        Check.Equal(30000u,BinaryPrimitives.ReadUInt32LittleEndian(body));
        Check.Equal((byte)5,body[4]);Check.Equal(owner.Job,body[5]);
        Check.Equal(240000u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8)));
        Check.Equal((byte)0,body[12]);Check.True(faster.CurrentBest(thursday) is null);
    }
    private static async Task Maps()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(pvf);
        var templates=new LocalPvfItemTemplates(pvf);
        templates.Prepare([10304532,10304533]);
        Check.True(templates.Get(10304532)!=null&&templates.Get(10304533)!=null);
        var f=await LocalGmGameTests.New("empire-maps");
        var c=f.Account.Selected! with {Level=90,Town=48,Area=0};
        const int gate=LocalEmpireArenaRules.Gate;
        foreach(uint id in new uint[]{320,336})
        {
            Check.True(catalog.GetForCharacter(gate,id,c with {Level=89},0,[])==null);
            Check.True(catalog.GetForCharacter(gate,id,c,0,[],1)==null);
            var d=catalog.GetForCharacter(gate,id,c,0,[])!;
            Check.Equal(id==320?6:8,d.Rooms.Length);
            Check.True(d.Start.Monsters.IsEmpty&&d.DisableDrops&&d.DisableClearReward&&!d.UsesOrdinaryRewards);
            var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,c.Id,LocalDungeonPhase.Ready,gate,[id],d){Room=d.Start};
            for(byte i=1;i<d.Rooms.Length;i++)
            {
                var room=LocalDungeonNavigation.Destination(run,i,0);
                var target=room.Monsters.Single(m=>m.BlocksRoom);
                Check.Equal(LocalEmpireArenaRules.Target(room.MapId),target.Code);
                run=run with {Room=room};
                Check.True(!LocalEmpireArenaRules.Defeated(run));
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+room.Monsters.IndexOf(target)));
                run=run with {DeadActors=run.DeadActors.Add(actor),ClearedRooms=run.ClearedRooms.Add((i,0))};
                Check.True(LocalEmpireArenaRules.Defeated(run));
                if(i==d.BossX)Check.True(LocalDungeonCombatRules.DungeonClearEvidence(run,room,false));
            }
        }
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }
    private static async Task Fight()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(pvf);
        templates.Prepare([10304532,10304533]);
        var source=await LocalGmGameTests.New("empire-pair");
        await source.Save(source.Account.Selected! with {Level=100},source.Assets with {Gold=200000});
        var captain=source.Account.Selected!;
        var owner=source.Account;
        using(var w=await source.Store.PrepareSaveAsync(owner,owner with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {w.Commit();owner=w.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Stats=captain.Stats,Gameplay=captain.Gameplay};
        using(var w=await source.Store.PrepareCreateAsync(owner,"EmpireTwo",template,2,default))
        {w.Commit();owner=w.Proposed;}
        using(var w=await source.Store.PrepareSaveAsync(owner,owner with
            {Selected=owner.Characters.Single(c=>c.Id!=captain.Id),Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();source.Account=w.Proposed;}
        source.Assets=await source.Store.ReadAssetsAsync(source.Account,default);
        await source.Save(source.Account.Selected! with {Level=90},source.Assets);
        string path=Path.Combine(Program.Work,"empire-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();owner=w.Proposed;}
        captain=owner.Characters.Single(c=>c.Level==100);
        using(var w=await store.PrepareSaveAsync(owner,owner with {Selected=captain,Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();owner=w.Proposed;}
        var lobby=captain with {Town=48,Area=0,X=543,Y=255,Direction=5,Revision=captain.Revision+1};
        using(var w=await store.PrepareSaveAsync(owner,owner with {Selected=lobby,
            Characters=owner.Characters.Select(c=>c.Id==lobby.Id?lobby:c).ToImmutableArray()},false,default))
        {w.Commit();owner=w.Proposed;}
        var skills=new LocalGameplayRulesTests.QuestCatalog();
        var dungeon=new LocalDungeonExecutor(store,new LocalTownRoutes(pvf),new LocalDungeonCatalog(pvf),
            new FoundationExecutor(),store,skills,true);
        var gameplay=new LocalDungeonCombatExecutor(store,skills,new LocalGameplayRulesTests.ProgressionCatalog(),
            new Experience(),new LocalEmpireArenaExecutor(store,dungeon,templates),true);
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),owner)
            .Add(typeof(LocalAssetsSnapshot),await store.ReadAssetsAsync(owner,default))
            .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
        async Task<IModuleOutcome> Act(SessionCommand command)
        {
            var context=new CommandContext(owner.OwnerGuid,new(true,0,null,modules));
            var effect=await gameplay.ExecuteAsync(command,context,default);
            using var prepared=effect.Prepared;
            var result=(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            foreach(var state in result.StateChanges)modules=modules.SetItem(state.GetType(),state);
            return result;
        }
        byte slot=checked((byte)owner.Characters.Select(c=>c.Id).ToList().IndexOf(lobby.Id));
        Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Pair,slot,slot)) is LocalEmpireOutcome {Accepted:false});
        Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Pair,slot,(byte)(1-slot))) is LocalEmpireOutcome {Accepted:true});
        for(int i=0;i<2;i++)
            Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Purchase,2)) is LocalEmpireOutcome {Accepted:true,Assets.Gold:50000});
        Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Purchase,1)) is LocalEmpireOutcome {Accepted:false});
        Check.True(await Act(new LocalDungeonSelectCommand(320)) is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
        Check.True(await Act(new LocalDungeonSelectCommand(336)) is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened});
        Check.True(await Act(new LocalDungeonEnterCommand(336,true,0)) is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
        Check.True(await Act(new LocalDungeonLoadedCommand()) is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});
        for(byte i=1;i<=7;i++)
        {
            Check.True(await Act(new LocalDungeonMoveCommand(i,0)) is LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted});
            var run=((LocalDungeonOutcome)await Act(new LocalDungeonLoadedCommand())).Run;
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+run.Room!.Monsters.IndexOf(run.Room.Monsters.Single(m=>m.BlocksRoom))));
            byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),lobby.Id);
            await Act(new LocalDungeonDeathCommand(actor,lobby.Id,body.ToImmutableArray()));
            Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Reward)) is LocalEmpireOutcome {Accepted:true});
            Check.True(await Act(new LocalEmpireCommand(LocalEmpireAction.Reward)) is LocalEmpireOutcome {Accepted:false});
        }
        Check.True(((LocalDungeonState)modules[typeof(LocalDungeonState)]).DungeonCleared);
        var after=await store.ReadAssetsAsync((LocalAccountSnapshot)modules[typeof(LocalAccountSnapshot)],default);
        Check.Equal(27u,after.Items.Single(i=>i.Template.TemplateId==10304532).Count);
        Check.Equal(30u,after.Items.Single(i=>i.Template.TemplateId==10304533).Count);
    }
}

internal static partial class AdventureStoreTests
{
    internal static async Task EmpirePayment()
    {
        var session=await Create("empire-ticket",200000);
        var f=session.Fixture;
        var day=new LocalEmpireTicket(LocalEmpireArenaRules.Day(DateTimeOffset.UtcNow),1,0,6)
            {Best=new(LocalOculusEntryRules.Periods(DateTimeOffset.UtcNow).Week,48123,3,7,1,2)};
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(-LocalEmpireArenaRules.Fee));
        using(var noCommit=await f.Store.SaveEmpireAsync(f.Account,f.Assets,next,null,day,default)){}
        Check.True(await f.Store.ReadEmpireAsync(f.Account,default)==null);
        Check.Equal(200000L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);
        using(var write=await f.Store.SaveEmpireAsync(f.Account,f.Assets,next,null,day,default))write.Commit();
        var cold=(await session.Reopen()).Fixture;
        Check.True(day==await cold.Store.ReadEmpireAsync(cold.Account,default));
        Check.Equal(50000L,cold.Assets.Gold);
    }
}
