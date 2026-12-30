using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalDungeonSaveStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonStepAsync(LocalDungeonSaveWindow window,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalBattlePassCombatProof? combat,(LocalDungeonState Run,LocalDungeonRoom Room,ushort Actor)? partyKill,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,next,null,token,battlePassCombat:combat,partyKill:partyKill,
            dungeonGold:combat==null&&next.Gold>before.Gold,dungeonWindow:window);

    // 仍从标准 PrepareGameplayChangeCore 进入。只合并普通战斗与背包拾取，
    // 有特殊资产、共享仓库或额外业务凭据时先冲刷，再交给原事务。
    private static bool CanStageDungeon(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter actor,
        LocalAssetsSnapshot next,LocalReceiptAdditions receipts,bool kill)
        =>actor.State==account.Selected!.State
            &&actor.Gameplay.SpecialAssets==account.Selected.Gameplay.SpecialAssets
            &&receipts.Keys.Length==1&&receipts.Keys[0].StartsWith(kill?"dungeon-death:":"dungeon-pickup:",StringComparison.Ordinal)
            &&next.Receipts[receipts.Keys[0]].SpecialGrants.IsDefault
            &&next.PendingExchange==null&&next.Exchange==before.Exchange&&SameCargo(before,next)
            &&LocalItemRules.SameAssets(before with {Items=next.Items,Weapons=next.Weapons,Gold=next.Gold,Receipts=next.Receipts},next);

    private sealed class DungeonStep(SqliteStateStore store,LocalDungeonSaveWindow window,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAccountSnapshot proposed,LocalAssetsSnapshot assets,ImmutableArray<string> keys,
        LocalBattlePassGameplayProgress? progress,ImmutableArray<LocalActivityFact> facts):IPreparedLocalAssetsWrite
    {
        public LocalBattlePassGameplayProgress? BattlePassProgress=>progress;
        public LocalAccountSnapshot ProposedAccount=>proposed;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()=>window.Append(store,account,before,proposed,assets,keys,facts);
        public void Dispose(){}
    }

    private DungeonStep StageDungeon(LocalDungeonSaveWindow window,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot next,LocalReceiptAdditions additions,LocalBattlePassCombatProof? combat,
        (LocalDungeonState Run,LocalDungeonRoom Room,ushort Actor)? partyKill,
        LocalBattlePassGameplayProgress? progress,ImmutableArray<LocalActivityFact> facts)
    {
        if(progress==null&&combat!=null)_=combat.Events(account,before,next);
        LocalOculusGuideBindingRules.ValidateTransition(before,next,additions);
        long revision=checked(before.Revision+1);
        if(before.Items!=next.Items||before.Weapons!=next.Weapons)
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==Guid.Empty
                ?row with {InstanceId=Guid.NewGuid(),Attributes=row.Attributes with {NativeSortLocked=false}}:row));
        var grants=next.Receipts[additions.Keys[0]].MetadataOnly?[]:LocalAssetMutations.Granted(before,next);
        var assets=additions.Materialize(before,next,revision,grants) with
        {
            Revision=revision,AccountRevision=progress==null?before.AccountRevision:checked(before.AccountRevision+1)
        };
        combat?.ValidateMaterialized(account,before,assets);
        var proposed=LocalAssetsRules.ProposedGameplayAccount(account,before,actor,assets);
        if(partyKill is {} kill)
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,kill.Run,kill.Room,kill.Actor,allowScriptTerminal:false);
        return new(this,window,account,before,proposed,assets,additions.Keys,progress,facts);
    }

    public async Task SaveDungeonWindowAsync(LocalDungeonSaveWindow window)
    {
        var expected=window.Original!;
        var before=window.Before!;
        var actor=window.Latest!.Selected!;
        var next=window.Assets!;
        var keys=window.Keys;
        var token=CancellationToken.None;
        using var scope=LocalAccountContext.Use(expected.Account);
        // The slow player's roster, receipt history and serialization never own the writer turn.
        ReceiptHead head;
        string original,profile;
        using(var reader=await OpenLocal(token,readOnly:true))
        using(var read=reader.BeginTransaction(deferred:true))
        {
            var current=await ReadLocalSnapshot(reader,read,token);
            FenceAssets(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with
                {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var saved=await ReadAssetsAndReceipts(reader,read,current,token);
            if(!LocalItemRules.SameAssets(saved.Assets,before))throw new LocalEntryLeaseException();
            head=saved.Receipts;
            using var query=reader.StoreCommand();query.Transaction=read;
            query.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
            query.Parameters.AddWithValue("$id",actor.Id);
            original=(string)query.ExecuteScalar()!;
            profile=ReferenceEquals(actor.Gameplay,expected.Selected!.Gameplay)?original:
                await SerializeGameplayAsync(reader,read,actor.Id,actor.Gameplay,token);
            read.Commit();
        }
        var stats=JsonSerializer.Serialize(actor.Stats);
        var entries=keys.Select(key=>EncodeReceipt(next.Receipts[key])).ToArray();
        using var db=await OpenLocal(token,writer:true);
        using var tx=await db.BeginWriteAsync(token);
        BeginPlayersWrite(db,tx);
        // GM edits and owner replacement win even between the read snapshot and BEGIN IMMEDIATE.
        // Never resubmit the window against a freshly read revision.
        if(ReadHead(db,tx,actor.Id)!=head)throw new LocalEntryLeaseException();
        using(var update=db.StoreCommand())
        {
            update.Transaction=tx;
            update.CommandText="""
                UPDATE local_entry_characters SET revision=$next,level=$level,stats_json=$stats,gameplay_json=$profile,gold=$gold
                WHERE id=$id AND account=$account AND revision=$revision AND gold=$oldGold AND gameplay_json=$original
                  AND EXISTS (SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                    AND phase=$phase AND selected_id=$id AND asset_revision=$shared AND cera=$cera)
                """;
            BindAccount(update);LocalExpected(update,expected);
            update.Parameters.AddWithValue("$id",actor.Id);update.Parameters.AddWithValue("$next",next.Revision);
            update.Parameters.AddWithValue("$level",actor.Level);update.Parameters.AddWithValue("$stats",stats);update.Parameters.AddWithValue("$profile",profile);
            update.Parameters.AddWithValue("$gold",next.Gold);update.Parameters.AddWithValue("$revision",before.Revision);
            update.Parameters.AddWithValue("$oldGold",before.Gold);update.Parameters.AddWithValue("$original",original);
            update.Parameters.AddWithValue("$shared",before.AccountRevision);update.Parameters.AddWithValue("$cera",before.Cera);
            if(update.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
        }
        if(next.AccountRevision!=before.AccountRevision)
        {
            using var shared=db.StoreCommand();shared.Transaction=tx;
            shared.CommandText="UPDATE local_entry_accounts SET asset_revision=$next WHERE account=$account AND asset_revision=$old";
            BindAccount(shared);shared.Parameters.AddWithValue("$next",next.AccountRevision);
            shared.Parameters.AddWithValue("$old",before.AccountRevision);
            if(shared.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
            await SavePremium(db,tx,before,next,token);
        }
        AppendEncodedReceipts(db,tx,actor.Id,entries,token);
        ApplyActivityFacts(db,tx,expected,window.Facts);
        if(before.Items!=next.Items||before.Weapons!=next.Weapons)
            await SaveAssetRows(db,tx,before,next,token);
        var final=ReadHead(db,tx,actor.Id);
        final.CheckAppend(head,keys.Length);
        FlushPlayers(db,tx,token);
        tx.CommitWrite();
        _receiptSnapshots[actor.Id]=new(final,new(next.Receipts));
    }
}
