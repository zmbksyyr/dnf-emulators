using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 玩家交易：两个账号的扣除与入账在同一个 SQLite 写事务里完成。每侧先按各自账号上下文围栏
/// （owner/epoch/phase/选中角色/资产修订号）并确认库内资产与会话快照完全一致，再在事务内重算计划、
/// 写回两侧并读回核对；任何一步失败整笔回滚，两侧资产都不变。
/// </summary>
public sealed partial class SqliteStateStore : ILocalTradeStore
{
    public async Task<(LocalTradeSideResult A,LocalTradeSideResult B)> CommitTradeAsync(LocalTradeSideInput a,LocalTradeSideInput b,CancellationToken token)
    {
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)
            throw new InvalidDataException("Trade requires the preheated item carry and attachment policy");
        if(a.Account.Account==b.Account.Account)throw new LocalTradeRejectedException(LocalTradeError.Invalid,"Trade requires two different accounts");
        var inputs=new[]{a,b};
        try
        {
            using var db=await OpenAssetsDatabase(token);using var transaction=await db.BeginWriteAsync(token);BeginPlayersWrite(db,transaction);
            var used=new HashSet<Guid>();
            foreach(var side in inputs)
            {
                using var scope=LocalAccountContext.Use(side.Account.Account);
                var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,side.Account);
                if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=side.Account.EmptyRosterProbe,LastSceneTransition=side.Account.LastSceneTransition},side.Account))
                    throw new LocalEntryLeaseException();
                var actual=await ReadAssets(db,transaction,current,token);
                if(!LocalItemRules.SameAssets(actual,side.Assets))throw new LocalEntryLeaseException();
                used.UnionWith((await ReadAccountAssetIdentities(db,transaction,current,token)).Identities);
            }
            Guid Allocate(){Guid id;do{id=Guid.NewGuid();}while(!used.Add(id));return id;}
            var (nextA,nextB)=LocalTradeRules.Plan(a.Account,a.Assets,a.Give,b.Account,b.Assets,b.Give,policy,Allocate);
            var results=new LocalTradeSideResult[2];
            for(int i=0;i<2;i++)
            {
                var side=inputs[i];var before=side.Assets;var expected=side.Account;
                using var scope=LocalAccountContext.Use(expected.Account);
                long revision=checked(before.Revision+1);
                var materialized=(i==0?nextA:nextB) with {Revision=revision,LastMove=null};
                var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,expected.Selected!,materialized);
                materialized=BindCarrySnapshot(proposed,materialized);
                LocalAssetsRules.Validate(materialized,proposed);
                using(var update=db.StoreCommand())
                {
                    update.Transaction=transaction;update.CommandText="""
                        UPDATE local_entry_characters SET revision=$nextRevision,gold=$gold
                        WHERE id=$id AND account=$account AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                            AND phase=$phase AND selected_id=$id AND asset_revision=$assetRevision AND cera=$oldCera);
                        """;
                    BindAccount(update);LocalExpected(update,expected);
                    update.Parameters.AddWithValue("$nextRevision",revision);update.Parameters.AddWithValue("$gold",materialized.Gold);
                    update.Parameters.AddWithValue("$id",expected.Selected!.Id);update.Parameters.AddWithValue("$revision",before.Revision);
                    update.Parameters.AddWithValue("$assetRevision",before.AccountRevision);update.Parameters.AddWithValue("$oldCera",before.Cera);
                    if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                }
                await SaveAssetRows(db,transaction,before,materialized,token);
                results[i]=new(proposed,materialized);
            }
            for(int i=0;i<2;i++)
            {
                using var scope=LocalAccountContext.Use(inputs[i].Account.Account);
                var saved=await ReadLocalSnapshot(db,transaction,token);var savedAssets=await ReadAssets(db,transaction,saved,token);
                LocalAssetsRules.Validate(savedAssets,saved);
                var facts=saved with {EmptyRosterProbe=results[i].Account.EmptyRosterProbe,LastSceneTransition=results[i].Account.LastSceneTransition};
                if(!LocalAssetsRules.SameAccountFacts(facts,results[i].Account) || !LocalItemRules.SameAssets(savedAssets,results[i].Assets))
                    throw new InvalidDataException("Stored trade facts differ from the authorized complete exchange");
            }
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,transaction,token);try{transaction.CommitWrite();}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19){throw new LocalEntryPersistenceException("TradeCommit",ex);}
            return(results[0],results[1]);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("TradePrepare",ex);}
    }
}
