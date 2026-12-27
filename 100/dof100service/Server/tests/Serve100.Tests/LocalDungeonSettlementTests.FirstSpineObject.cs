using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class FirstSpineCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[definition.Id];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==definition.Id?definition:null;
    }
    // 实测日志：进入 25/maze2 的 53493 后服务端先写 DungeonCleared，80458 的 C39
    // 被"已经通关"拒绝，随后 C33 报"Passive hunt target is not complete"。
    // 3205/3210/3446 的三个终点房都只有非阻塞生成物，通关须等对应的宽被动物件收据。
    private static async Task FirstSpineObjectCompletesBeforeClear()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var definitions=new LocalDungeonCatalog(resources,catalog).PreparedDefinitions();
        foreach(var (id,map) in new (ushort Quest,uint Map)[]{(3205,53493u),(3210,53508u),(3446,53627u)})
        {
            var quest=catalog.Get(id)!;
            var definition=definitions.Single(d=>d.QuestConnections.Contains(id)&&quest.DestinationDungeons.Contains((int)d.Id));
            var room=definition.Rooms.Single(r=>r.MapId==map);
            Check.True(definition.IsBossRoom(room),$"quest {id} room is not the boss room");
            Check.True(room.Monsters.All(m=>!m.BlocksRoom),$"quest {id} room has a blocking spawn");
            uint code=(uint)quest.Data[2];
            Check.True(room.PassiveObjectCodes.Contains(code),$"quest {id} room lacks object {code}");
            var f=await Seed("first-spine-object-"+id,room,quests:new LocalGameplayRulesTests.QuestCatalog(quest),dungeonId:definition.Id);
            f.Run=f.Run with {Definition=definition,Room=room,Gate=4,RewardLevel=31,Phase=LocalDungeonPhase.Loading,
                StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create((room.X,room.Y)),
                InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty};
            var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new FirstSpineCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
            var loaded=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);
            Check.True(!f.Run.DungeonCleared,$"quest {id} was cleared before object {code}");
            Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)),$"quest {id} room clear fact disappeared");
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
            var effect=await Combat(f,Death(code,ushort.MaxValue));
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??$"quest {id} passive report was not prepared");
            var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
            Check.Equal(LocalDungeonCombatRules.PassiveSourceVersion(code),outcome.ProvenanceVersion);
            Check.Equal((uint?)code,outcome.PassiveObjectCode);
            Check.Equal(0U,outcome.ExperienceAward);
            Check.True(outcome.QuestChanged);
            Check.True(f.Run.DungeonCleared,$"quest {id} object death did not complete the run");
            Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[id].Remaining[0]);
            Check.True(f.Run.DeadPassiveObjects.Contains((room.X,room.Y,code)));
            Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
            Check.True(LocalDungeonSettlementRules.ScriptedClearSupported(f.Run),$"quest {id} lacks scripted clear proof");
            Check.Equal((ushort)0,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
            var entered=await Execute(f,Confirmation(0,f.Account.Selected.Id));
            Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,$"quest {id} settlement: {entered.Reason??entered.Status}");
        }
    }
}
