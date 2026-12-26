using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task AltarFlow()
    {
        var catalog=ValleyTowerTests.ActualCatalog();
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var drops=LocalIndependentDropCatalog.Prepare(pvf,new LocalPvfItemTemplates(pvf));
        foreach(uint altar in new uint[]{11007,11006})
        {
            var f=await Seed($"altar-{altar}");
            var role=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
                {Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=0,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,role,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=LocalDungeonState.Empty;
            var executor=new LocalDungeonExecutor(f.Store,new ValleyTowerTowns(),catalog,new FoundationExecutor(),f.Store,f.Quests,true);
            async Task<LocalDungeonOutcome> Exec(SessionCommand command)
                =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonStatus.SelectorOpened,(await Exec(new LocalDungeonSelectCommand(0))).Result);
            var request=new LocalDungeonEnterCommand(altar,true,0);
            var entry=await Exec(request);
            Check.True(entry.Result==LocalDungeonStatus.EntryStarted,entry.Reason??entry.Result.ToString());
            Check.Equal(LocalDungeonStatus.EntryReplay,(await Exec(request)).Result);
            long day=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow);
            Check.Equal(2,LocalAltarRules.Remaining(f.Assets,altar,day));
            Check.Equal(3,LocalAltarRules.Remaining(f.Assets,altar,day+1));
            Check.Equal(3,LocalAltarRules.Remaining(f.Assets,altar==11006?11007u:11006u,day));
            int rounds=altar==11006?15:7;
            for(int wave=0;wave<rounds;wave++)
            {
                if(f.Run.Phase==LocalDungeonPhase.Loading)
                {
                    Check.Equal(LocalDungeonStatus.Loaded,(await Exec(new LocalDungeonLoadedCommand())).Result);
                    Check.True(LocalDungeonFlow.WireMonsters(f.Run.Definition!,f.Run.Room!).Length==0);
                }
                var stage=f.Run.Altar!;
                Check.Equal(wave,stage.Completed);
                Check.Equal(LocalAltarPhase.Interval,stage.Phase);
                byte choice=altar==11007&&stage.Choose?(byte)(2-wave%2):(byte)0;
                var start=new LocalAltarCommand(f.Run.RunId,stage,stage.Due,choice);
                Check.True((await Exec(start)).Apply);
                Check.True(!(await Exec(start)).Apply);
                var wire=LocalAltarModule.Spawn(f.Run);
                if(altar==11007&&wave==3)
                {
                    var id=BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(3));
                    var enemy=f.Run.Room!.Monsters[id-LocalDungeonNavigation.ActorBase(f.Run)];
                    Check.Equal(56719u,enemy.Code);
                    Check.True(drops.RollAltar(f.Run,id,enemy).Any(d=>d.Template?.TemplateId==3307&&d.StackCount==1));
                }
                int count=BinaryPrimitives.ReadUInt16LittleEndian(wire);
                Check.True(count>0&&wire.Length==4+17*count);
                ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                if(wave==0)
                {
                    var early=await Combat(f,Death((ushort)(first+count),role.Id));
                    Check.True(early.Prepared is null&&early.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                }
                for(int i=count-1;i>=0;i--)
                    await Kill(f,BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(3+i*17)));
                Check.Equal(wave+1,f.Run.Altar!.Completed);
                Check.Equal(wave+1==rounds,f.Run.DungeonCleared);
                if(f.Run.Altar.Phase==LocalAltarPhase.Door)
                {
                    Check.True(altar==11006&&wave is 4 or 9);
                    var moved=await Exec(new LocalDungeonMoveCommand((byte)(f.Run.Room!.X+1),0));
                    Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??moved.Result.ToString());
                }
            }
            Check.Equal(LocalAltarPhase.Cleared,f.Run.Altar!.Phase);
            Check.Equal(f.Run.ClearElapsedMilliseconds,LocalAltarRules.BestTime(f.Assets,altar));
            Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);
            var now=DateTimeOffset.UtcNow;
            foreach(var phase in new[]{LocalAltarPhase.Ranking,LocalAltarPhase.Reward,LocalAltarPhase.Returning})
            {
                Check.True((await Exec(new LocalAltarCommand(f.Run.RunId,f.Run.Altar!,now))).Apply);
                Check.Equal(phase,f.Run.Altar!.Phase);
                now=f.Run.Altar.Due;
            }
            var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
            var returned=f.Apply(await revival.ExecuteAsync(new LocalDungeonReturnCommand {AltarRun=f.Run.RunId},f.Context,default));
            Check.True(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
        }
    }
}
