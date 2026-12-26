using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> GraveFixture(string name,Guid? owner=null)
    {
        var f=await StormFixture(name,owner);
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,100,[LocalGraveRules.Dungeon]);
        return f;
    }
    private static LocalDungeonExecutor GraveExecutor(Fixture f,ILocalAssetsStore? assets=null)=>new(f.Store,new AbaddonTowns(),GraveTests.Catalog(),
        new FoundationExecutor(),assets??f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> GraveExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await GraveExecutor(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task GraveSelect(Fixture f)
        =>Check.Equal(LocalDungeonStatus.SelectorOpened,(await GraveExecute(f,new LocalDungeonSelectCommand(0))).Result);
    private static async Task GraveReturn(Fixture f)
    {
        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        f.Apply(await revival.ExecuteAsync(new LocalDungeonReturnCommand(),f.Context,default));
        f.Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        await GraveSelect(f);
    }
    private static LocalAbaddonHistory RosterHistory(ushort character,Guid run,long period)
    {
        var entry=new LocalGraveEntry(LocalGraveRules.Policy,character,run,LocalGraveRules.Dungeon,1,LocalGraveRules.Dungeon,period,1,
            new string('a',64),100,0);
        string key=LocalGraveRules.EntryKey(run);
        return new(character,"",ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(key,
            new(key,JsonSerializer.Serialize(entry),"admitted",1)));
    }
    internal static async Task GraveLifecycle()
    {
        var f=await GraveFixture("grave-lifecycle");var character=f.Account.Selected!;var catalog=GraveTests.Catalog();
        Check.True(catalog.AvailableForCharacter(100,character).Contains(LocalGraveRules.Dungeon));
        Check.True(catalog.AvailableForCharacter(100,character with {Level=99}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(101,character).IsEmpty);
        Check.True(catalog.GetForCharacter(100,100002473,character,0,[],2,0) is {GraveFloor:1});
        Check.True(catalog.GetForCharacter(100,100002473,character,0,[],0,0) is null);
        Check.True(catalog.GetForCharacter(100,100002473,character with {Level=99},0,[],2,0) is null);
        var enter=new LocalDungeonEnterCommand(LocalGraveRules.Dungeon,true,0){Difficulty=LocalGraveRules.Difficulty};
        await GraveSelect(f);
        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonStatus.Rejected,(await GraveExecute(f,enter with {Difficulty=0})).Result);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);Check.Equal(fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        Check.Equal((uint)100002473,f.Run.Definition!.Id);Check.Equal(1,f.Run.Definition.GraveFloor);
        Check.Equal((uint)100002473,f.Run.RequestedDungeon);Check.Equal(f.Run.RunId,f.Run.GraveEntry!.Run);
        Check.Equal(GraveTests.MonsterFor(1),f.Run.GraveEntry.Monster);Check.Equal(GraveTests.RankFor(1),f.Run.GraveEntry.Rank);
        Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
        LocalGraveRules.RequireEntry(f.Assets,f.Run);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await GraveExecute(f,enter)).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await GraveExecute(f,new LocalDungeonLoadedCommand())).Result);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);Check.Equal((ushort)402,actor);
        await Kill(f,actor);
        Check.True(f.Run.DungeonCleared);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var history=(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single();
        Check.Equal(1,LocalGraveRules.Cleared(history));Check.Equal(2,LocalGraveRules.NextFloor(history));
        Check.True(history.Receipts.ContainsKey(LocalGraveRules.EntryKey(f.Run.RunId)));
        Check.True(history.Receipts.ContainsKey(LocalGraveRules.ClearKey(f.Run.RunId)));
        var clearReceipt=history.Receipts[LocalGraveRules.ClearKey(f.Run.RunId)];
        Check.Throws<InvalidDataException>(()=>LocalGraveRules.Cleared(history with {Receipts=history.Receipts.SetItem(clearReceipt.Key,clearReceipt with {Result="changed"})}));
        // The result board/reward exchange is not verified for this client: every
        // settlement callback is rejected, while the floor clear receipt remains.
        long clearedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Confirmation(actor,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(clearedRevision,f.Account.Selected.Revision);
        Check.True(!f.Assets.Receipts.Keys.Any(key=>key.StartsWith("dungeon-settlement:",StringComparison.Ordinal)));
        await GraveReturn(f);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);Check.True(f.Run.Definition is null);
        // Floor 2: another normal-quality stage; re-entry derives it from the clear receipt.
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        Check.Equal(2,f.Run.Definition!.GraveFloor);Check.Equal((uint)100002473,f.Run.Definition.Id);
        Check.Equal(GraveTests.MonsterFor(2),f.Run.GraveEntry!.Monster);Check.Equal(GraveTests.RankFor(2),f.Run.GraveEntry.Rank);
        Check.Equal(LocalDungeonStatus.Loaded,(await GraveExecute(f,new LocalDungeonLoadedCommand())).Result);
        await Kill(f,402);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(2,LocalGraveRules.Cleared((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single()));
        await GraveReturn(f);
        long day=LocalOculusEntryRules.Periods(DateTimeOffset.UtcNow).Week;
        var before=(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single();
        Check.Equal(1,LocalGraveRules.Roster([before],day).Length);
        Check.Equal(2,before.Receipts.Keys.Count(key=>key.StartsWith("grave-entry:",StringComparison.Ordinal)));
        // Floor 3 is a named-quality stage: clearing a non-Boss type still completes the run.
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        Check.Equal(3,f.Run.Definition!.GraveFloor);Check.Equal((byte)2,f.Run.GraveEntry!.Rank);
        Check.Equal(LocalDungeonStatus.Loaded,(await GraveExecute(f,new LocalDungeonLoadedCommand())).Result);
        await Kill(f,402);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(3,LocalGraveRules.Cleared((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single()));
        await GraveReturn(f);
        // Death on floor 4 leaves the cleared-floor progress unchanged and coin revival is refused.
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        Check.Equal(4,f.Run.Definition!.GraveFloor);
        Check.Equal(LocalDungeonStatus.Loaded,(await GraveExecute(f,new LocalDungeonLoadedCommand())).Result);
        long coins=f.Assets.Coin;var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        Check.Equal(LocalRevivalStatus.Dead,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default)).Outcome!).Result);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await revival.ExecuteAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Context,default)).Outcome!).Result);
        Check.Equal(coins,f.Assets.Coin);Check.True(f.Run.Death is not null);
        await GraveReturn(f);
        Check.Equal(3,LocalGraveRules.Cleared((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single()));
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        Check.Equal(4,f.Run.Definition!.GraveFloor);
        // Weekly roster: six distinct characters may enter; a seventh is refused.
        var histories=Enumerable.Range(0,6).Select(index=>RosterHistory((ushort)(10+index),Guid.NewGuid(),day)).ToImmutableArray();
        Check.True(LocalGraveRules.CanEnter(histories,10,day));
        Check.True(!LocalGraveRules.CanEnter(histories,16,day));
        Check.True(LocalGraveRules.CanEnter(histories,16,day+7));
        Check.Equal(6,LocalGraveRules.Roster(histories,day).Length);
    }
}
