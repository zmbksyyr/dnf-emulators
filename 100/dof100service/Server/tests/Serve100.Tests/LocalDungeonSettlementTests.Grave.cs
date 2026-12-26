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
        Check.Equal((byte)11,f.Run.Room!.Y);
        await GraveClimb(f);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal(LocalDungeonStatus.Rejected,(await GraveExecute(f,new LocalDungeonMoveCommand(0,9))).Result);
        await Kill(f,actor);
        Check.True(f.Run.DungeonCleared);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var history=(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single();
        long day=f.Run.GraveEntry!.Period;
        Check.Equal(1,LocalGraveRules.Cleared(history,day));
        Check.True(history.Receipts.ContainsKey(LocalGraveRules.EntryKey(f.Run.RunId)));
        var clearReceipt=history.Receipts[LocalGraveRules.ClearKey(f.Run.RunId)];
        Check.Throws<InvalidDataException>(()=>LocalGraveRules.Cleared(history with {Receipts=history.Receipts.SetItem(clearReceipt.Key,clearReceipt with {Result="changed"})},day));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Confirmation(actor,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.True(!f.Assets.Receipts.Keys.Any(key=>key.StartsWith("dungeon-settlement:",StringComparison.Ordinal)));
        await GraveClimb(f);
        Check.Equal(2,f.Run.Definition!.GraveFloor);
        Check.True(actor!=LocalDungeonNavigation.ActorBase(f.Run));
        await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        await GraveClimb(f);
        Check.Equal(3,f.Run.Definition!.GraveFloor);Check.Equal((byte)2,f.Run.GraveEntry!.Rank);
        await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        await GraveClimb(f);
        Check.Equal(4,f.Run.Definition!.GraveFloor);
        long coins=f.Assets.Coin;var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        Check.Equal(LocalRevivalStatus.Dead,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default)).Outcome!).Result);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await revival.ExecuteAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Context,default)).Outcome!).Result);
        Check.Equal(coins,f.Assets.Coin);Check.True(f.Run.Death is not null);
        await GraveReturn(f);
        Check.Equal(3,LocalGraveRules.Cleared((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single(),day));
        var mail=await GraveAction(f,LocalGraveAction.Recover);
        Check.True(mail.Accepted&&mail.Mail>0);
        Check.Equal(9u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
        Check.Equal(0L,(await GraveAction(f,LocalGraveAction.Recover)).Mail);
        var histories=Enumerable.Range(0,6).Select(index=>RosterHistory((ushort)(10+index),Guid.NewGuid(),day)).ToImmutableArray();
        Check.True(LocalGraveRules.CanEnter(histories,10,day));
        Check.True(!LocalGraveRules.CanEnter(histories,16,day));
        Check.True(LocalGraveRules.CanEnter(histories,16,day+7));
        Check.Equal(6,LocalGraveRules.Roster(histories,day).Length);
    }

    private static async Task GraveClimb(Fixture f)
    {
        var move=await GraveExecute(f,new LocalDungeonMoveCommand(0,(byte)(f.Run.Room!.Y-1)));
        Check.Equal(LocalDungeonStatus.RoomStarted,move.Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await GraveExecute(f,new LocalDungeonLoadedCommand())).Result);
    }
    private static async Task<LocalGraveOutcome> GraveAction(Fixture f,LocalGraveAction action)
        =>(LocalGraveOutcome)f.Apply(await GraveExecutor(f).ExecuteAsync(new LocalGraveCommand(action),f.Context,default)).Outcome!;

    internal static async Task GraveWeeklyRewards()
    {
        var f=await GraveFixture("grave-weekly");
        var enter=new LocalDungeonEnterCommand(LocalGraveRules.Dungeon,true,0){Difficulty=LocalGraveRules.Difficulty};
        await GraveSelect(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GraveExecute(f,enter)).Result);
        await GraveExecute(f,new LocalDungeonLoadedCommand());
        for(int floor=1;floor<=11;floor++)
        {
            await GraveClimb(f);
            Check.Equal(floor,f.Run.GraveEntry!.Floor);
            Check.Equal((byte)(10-(floor-1)%10),f.Run.Room!.Y);
            await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        }
        Check.Equal(9,f.Run.GraveVisit!.Ranks[0]);
        var week=LocalGraveRules.Board(await f.Store.ReadAbaddonHistoryAsync(f.Account,default),f.Run.CharacterId,DateTimeOffset.UtcNow.AddDays(7));
        Check.True(week.Total==0&&week.Members.IsEmpty&&week.Previous==11);
        Check.True((await GraveAction(f,LocalGraveAction.End)).Accepted);
        Check.Equal(LocalDungeonStatus.Rejected,(await GraveExecute(f,new LocalDungeonMoveCommand(0,9))).Result);
        var result=await GraveAction(f,LocalGraveAction.Score);
        Check.True(result.Accepted&&result.Mail>0&&result.Board!.Total==42);
        Check.Equal(42u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
        Check.Equal(0L,(await GraveAction(f,LocalGraveAction.Score)).Mail);
        await GraveReturn(f);
        await GraveExecute(f,enter);
        await GraveExecute(f,new LocalDungeonLoadedCommand());
        await GraveClimb(f);
        await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        Check.Equal(0,f.Run.GraveVisit!.Prize!.Amount);
        var table=f.Run.Definition!.GraveRewards!;
        var award=LocalGraveRules.Allocate(table,f.Run.GraveVisit with {Total=1499},f.Run.GraveEntry! with {Floor=20,Monster=200});
        Check.Equal(1,award.Amount);Check.Equal(1500,award.Total);
        await GraveClimb(f);
        f.Run=f.Run with {GraveVisit=f.Run.GraveVisit! with {Loaded=System.Diagnostics.Stopwatch.GetTimestamp()-61*System.Diagnostics.Stopwatch.Frequency}};
        var expired=await Combat(f,Death(LocalDungeonNavigation.ActorBase(f.Run),f.Run.CharacterId));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)expired.Outcome!).Result);
    }
}
