using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 副职业摊位服务：客人的装备、材料、费用与摊主的收入、耐久、经验在同一个写事务里提交。
/// 两侧都先核对库内资产与会话快照一致，写完再读回核对，任何一步失败整笔回滚。
/// </summary>
public sealed partial class SqliteStateStore : ILocalExpertServiceStore
{
    public async Task<(LocalTradeSideResult Customer,LocalTradeSideResult Owner)> CommitExpertServiceAsync(LocalExpertServicePlan plan,CancellationToken token)
    {
        var sides=new[]{plan.Customer,plan.Owner};
        if(plan.Customer.Account.Account==plan.Owner.Account.Account)throw new InvalidDataException("Expert service requires two different accounts");
        long paid=plan.Customer.Before.Gold-plan.Customer.After.Gold;
        if(paid<0||plan.Owner.After.Gold-plan.Owner.Before.Gold!=paid)throw new InvalidDataException("Expert service fee is not conserved");
        for(int i=0;i<2;i++)
        {
            var side=sides[i];
            LocalAssetsRules.Validate(side.Before,side.Account);
            if(!LocalAssetsRules.ValidateGameplayPlanReceipts(side.Account,side.Before,side.Character,side.After,
                expertEnchanted:i==0?plan.Result.Enchanted:default).Keys.IsEmpty)throw new InvalidDataException("Expert service cannot create receipts");
            LocalAssetCarryingRules.ValidateTransition(side.Account,side.Before,side.After,side.Character);
        }
        try
        {
            using var db=await OpenLocal(token);using var transaction=await db.BeginWriteAsync(token);BeginPlayersWrite(db,transaction);
            var used=new HashSet<Guid>();
            foreach(var side in sides)
            {
                using var scope=LocalAccountContext.Use(side.Account.Account);
                var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,side.Account);
                if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=side.Account.EmptyRosterProbe,LastSceneTransition=side.Account.LastSceneTransition},side.Account)
                    ||!LocalItemRules.SameAssets(await ReadAssets(db,transaction,current,token),side.Before))throw new LocalEntryLeaseException();
                used.UnionWith((await ReadAccountAssetIdentities(db,transaction,current,token)).Identities);
            }
            Guid Allocate(){Guid id;do{id=Guid.NewGuid();}while(!used.Add(id));return id;}
            var results=new LocalTradeSideResult[2];
            for(int i=0;i<2;i++)
            {
                var side=sides[i];var before=side.Before;var expected=side.Account;
                using var scope=LocalAccountContext.Use(expected.Account);
                long revision=checked(before.Revision+1);
                var materialized=LocalItemRules.WithItems(side.After,LocalItemRules.All(side.After).Select(x=>x.InstanceId==Guid.Empty?x with {InstanceId=Allocate()}:x))
                    with {Revision=revision,LastMove=null};
                var character=side.Character with {Revision=revision};
                var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,materialized);
                materialized=BindCarrySnapshot(proposed,materialized);
                LocalAssetsRules.Validate(materialized,proposed);
                using(var update=db.StoreCommand())
                {
                    update.Transaction=transaction;update.CommandText="""
                        UPDATE local_entry_characters SET revision=$nextRevision,gold=$gold,gameplay_json=$gameplay
                        WHERE id=$id AND account=$account AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                            AND phase=$phase AND selected_id=$id AND asset_revision=$assetRevision AND cera=$oldCera);
                        """;
                    BindAccount(update);LocalExpected(update,expected);
                    update.Parameters.AddWithValue("$nextRevision",revision);update.Parameters.AddWithValue("$gold",materialized.Gold);
                    update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,character.Id,character.Gameplay,token));
                    update.Parameters.AddWithValue("$id",character.Id);update.Parameters.AddWithValue("$revision",before.Revision);
                    update.Parameters.AddWithValue("$assetRevision",before.AccountRevision);update.Parameters.AddWithValue("$oldCera",before.Cera);
                    if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                }
                await SaveAssetRows(db,transaction,before,materialized,token);
                if(i==0&&plan.Result.Disassembly is {} disassembly)
                {
                    UpdateEpicPieces(db,transaction,expected,disassembly.Pieces,null);
                    if(_playersRoot is not null)ApplyActivityFacts(db,transaction,expected,
                        LocalActivityFacts.Disassembled(disassembly.Count,disassembly.BladeCount));
                }
                results[i]=new(proposed,materialized);
            }
            for(int i=0;i<2;i++)
            {
                using var scope=LocalAccountContext.Use(sides[i].Account.Account);
                var saved=await ReadLocalSnapshot(db,transaction,token);var savedAssets=await ReadAssets(db,transaction,saved,token);
                LocalAssetsRules.Validate(savedAssets,saved);
                var facts=saved with {EmptyRosterProbe=results[i].Account.EmptyRosterProbe,LastSceneTransition=results[i].Account.LastSceneTransition};
                if(!LocalAssetsRules.SameAccountFacts(facts,results[i].Account)||!LocalItemRules.SameAssets(savedAssets,results[i].Assets))
                    throw new InvalidDataException("Stored expert service differs from the authorized complete exchange");
            }
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,transaction,token);try{transaction.CommitWrite();}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19){throw new LocalEntryPersistenceException("ExpertServiceCommit",ex);}
            return(results[0],results[1]);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("ExpertServicePrepare",ex);}
    }
}
