using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> GriefFixture(string name,Guid? owner=null)
    {
        var f=await StormFixture(name,owner);
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,100,[LocalGriefRules.FirstDungeon]);
        return f;
    }
    private static LocalDungeonExecutor GriefExecutor(Fixture f,ILocalAssetsStore? assets=null)=>new(f.Store,new AbaddonTowns(),GriefTests.Catalog(),
        new FoundationExecutor(),assets??f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> GriefExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await GriefExecutor(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task GriefSelect(Fixture f)
        =>Check.Equal(LocalDungeonStatus.SelectorOpened,(await GriefExecute(f,new LocalDungeonSelectCommand(0))).Result);
    private static async Task GriefReturn(Fixture f)
    {
        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        f.Apply(await revival.ExecuteAsync(new LocalDungeonReturnCommand(),f.Context,default));
        f.Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        await GriefSelect(f);
    }
    internal static async Task GriefLifecycle()
    {
        var f=await GriefFixture("grief-lifecycle");var character=f.Account.Selected!;var catalog=GriefTests.Catalog();
        Check.True(catalog.AvailableForCharacter(100,character).SequenceEqual(new uint[]{LocalGriefRules.FirstDungeon}));
        Check.True(catalog.AvailableForCharacter(100,character with {Level=89}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(101,character).IsEmpty);
        Check.True(catalog.GetForCharacter(100,5115,character,0,[],0) is {GriefFloor:1});
        Check.True(catalog.GetForCharacter(100,5115,character,0,[],1) is null);
        Check.True(catalog.GetForCharacter(100,5116,character,0,[],0) is {GriefFloor:2});
        await GriefSelect(f);
        var enter=new LocalDungeonEnterCommand(LocalGriefRules.FirstDungeon,true,0);
        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GriefExecute(f,enter)).Result);
        Check.Equal((uint)5115,f.Run.Definition!.Id);Check.Equal(1,f.Run.Definition.GriefFloor);
        Check.Equal((uint)5115,f.Run.RequestedDungeon);Check.Equal(f.Run.RunId,f.Run.GriefEntry!.Run);
        Check.Equal((uint)0,f.Run.GriefEntry.Ticket);Check.Equal(fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
        LocalGriefRules.RequireEntry(f.Assets,f.Run);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await GriefExecute(f,enter)).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await GriefExecute(f,new LocalDungeonLoadedCommand())).Result);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);Check.Equal((ushort)402,actor);
        await Kill(f,actor);
        Check.True(f.Run.DungeonCleared);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var history=(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single();
        Check.Equal(1,LocalGriefRules.Cleared(history));Check.Equal(2,LocalGriefRules.NextFloor(history));
        Check.True(history.Receipts.ContainsKey(LocalGriefRules.EntryKey(f.Run.RunId)));
        Check.True(history.Receipts.ContainsKey(LocalGriefRules.ClearKey(f.Run.RunId)));
        var clearReceipt=history.Receipts[LocalGriefRules.ClearKey(f.Run.RunId)];
        var projected=(await f.Store.ReadValleyViewHistoryAsync(f.Account,default)).Single();
        string proof=LocalValleyView.DeathKeys(projected).Single();
        Check.True(LocalItemRules.SameReceipt(history.Receipts[proof],projected.Receipts[proof]));
        Check.Equal(2,LocalGriefRules.NextFloor(projected));
        Check.Throws<InvalidDataException>(()=>LocalGriefRules.Cleared(projected with {Receipts=projected.Receipts.Remove(proof)}));
        Check.Throws<InvalidDataException>(()=>LocalGriefRules.Cleared(history with {Receipts=history.Receipts.SetItem(clearReceipt.Key,clearReceipt with {Result="changed"})}));
        // A floor clear is durable, but the retail result-board/reward exchange is
        // not yet confirmed for this client; every settlement callback stays rejected.
        long clearedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Confirmation(actor,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(clearedRevision,f.Account.Selected.Revision);
        Check.True(!f.Assets.Receipts.Keys.Any(key=>key.StartsWith("dungeon-settlement:",StringComparison.Ordinal)));
        await GriefReturn(f);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);Check.True(f.Run.Definition is null);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GriefExecute(f,enter)).Result);
        Check.Equal((uint)5116,f.Run.Definition!.Id);Check.Equal(2,f.Run.Definition.GriefFloor);
        Check.Equal((uint)5115,f.Run.RequestedDungeon);Check.Equal((uint)0,f.Run.GriefEntry!.Ticket);
        Check.Equal(LocalDungeonStatus.Loaded,(await GriefExecute(f,new LocalDungeonLoadedCommand())).Result);
        await GriefReturn(f);
        // 未通关的入场不占免费次数，同一层可以反复重试。
        for(int retry=0;retry<2;retry++)
        {
            Check.Equal(LocalDungeonStatus.EntryStarted,(await GriefExecute(f,enter)).Result);
            Check.Equal((uint)5116,f.Run.Definition!.Id);Check.Equal((uint)0,f.Run.GriefEntry!.Ticket);
            Check.Equal(LocalDungeonStatus.Loaded,(await GriefExecute(f,new LocalDungeonLoadedCommand())).Result);
            if(retry==1)await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
            await GriefReturn(f);
        }
        var before=(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single();
        long day=LocalGriefRules.Day([before],DateTimeOffset.UtcNow);
        Check.Equal(4,LocalGriefRules.Entries(before,day));Check.Equal(2,LocalGriefRules.Spent(before,day));
        long revision=f.Account.Selected!.Revision;long assetRevision=f.Assets.Revision;
        var rejected=await GriefExecute(f,enter);
        Check.Equal(LocalDungeonStatus.Rejected,rejected.Result);
        Check.True(rejected.Reason!.Contains("invitation ticket",StringComparison.Ordinal));
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(assetRevision,f.Assets.Revision);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);
        await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(GriefTests.Ticket(4473),1,new(0,0))));
        Check.Equal(LocalDungeonStatus.EntryStarted,(await GriefExecute(f,enter)).Result);
        Check.Equal((uint)5117,f.Run.Definition!.Id);Check.Equal((uint)4473,f.Run.GriefEntry!.Ticket);
        Check.Equal(0U,LocalItemRules.All(f.Assets).Where(item=>item.Template.TemplateId==4473).Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Equal(LocalDungeonStatus.Loaded,(await GriefExecute(f,new LocalDungeonLoadedCommand())).Result);
        long coins=f.Assets.Coin;var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        Check.Equal(LocalRevivalStatus.Dead,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default)).Outcome!).Result);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await revival.ExecuteAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Context,default)).Outcome!).Result);
        Check.Equal(coins,f.Assets.Coin);Check.True(f.Run.Death is not null);
        await GriefReturn(f);
        Check.Equal(5,LocalGriefRules.Entries((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single(),day));
        var again=await GriefExecute(f,enter);
        Check.Equal(LocalDungeonStatus.Rejected,again.Result);
        Check.True(again.Reason!.Contains("invitation ticket",StringComparison.Ordinal));
    }
}
