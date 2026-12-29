using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// One transaction fences all parked accounts. No participant pays unless the entire roster qualifies.
public sealed partial class SqliteStateStore : ILocalRaidAuctionStore
{
    public Task<LocalRaidAdmission[]> AdmitRaidAsync(LocalRaidState team,IReadOnlyList<LocalRaidAdmission> inputs,CancellationToken token)
    {
        if(team.Channel is not (45 or 50 or 67 or 76)||team.Timer!=null||!team.ValidOzma&&!team.ValidSiroco&&!(team.ValidClassic&&team.Classic!.Single==false)
            ||inputs.Count<2||inputs.Count>(team.Channel switch {45=>8,67=>16,_=>12})
            ||inputs.Select(i=>i.Account.Account).Distinct(StringComparer.Ordinal).Count()!=inputs.Count)
            throw new InvalidDataException("Invalid raid membership");
        return WriteRaidAsync(inputs,team,null,token);
    }
    public Task<LocalRaidAdmission[]> SettleRaidAuctionAsync(LocalRaidSale sale,IReadOnlyList<LocalRaidAdmission> inputs,CancellationToken token)
    {
        if(inputs.Count<1||inputs.Count>(sale.Siroco?16:12)||inputs.Count(s=>s.Account.Selected!.Id==sale.Winner.Actor)!=1
            ||inputs.Select(s=>s.Account.Account).Distinct(StringComparer.Ordinal).Count()!=inputs.Count)
            throw new InvalidDataException("Invalid raid auction roster");
        return WriteRaidAsync(inputs,null,sale,token);
    }
    private async Task<LocalRaidAdmission[]> WriteRaidAsync(IReadOnlyList<LocalRaidAdmission> inputs,
        LocalRaidState? team,LocalRaidSale? sale,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var transaction=await db.BeginWriteAsync(token);BeginPlayersWrite(db,transaction);
            var now=DateTimeOffset.UtcNow;
            var results=new LocalRaidAdmission[inputs.Count];
            var heads=new ReceiptHead[inputs.Count];
            for(int i=0;i<inputs.Count;i++)
            {
                var side=inputs[i];var before=side.Assets;var expected=side.Account;
                using var scope=LocalAccountContext.Use(expected.Account);
                var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,side.Account);
                if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=side.Account.EmptyRosterProbe,LastSceneTransition=side.Account.LastSceneTransition},side.Account))
                    throw new LocalEntryLeaseException();
                var (actual,head)=await ReadAssetsAndReceipts(db,transaction,current,token);
                heads[i]=head;
                if(!LocalItemRules.SameAssets(actual,side.Assets))throw new LocalEntryLeaseException();
                LocalAssetsSnapshot next;
                LocalCharacter actor=expected.Selected!;
                if(sale is null)
                {
                    var ticket=LocalRaid.Tickets(team!,actual,now).FirstOrDefault()??throw new InvalidDataException("Raid requires a valid ticket for every member");
                    next=LocalAssetsRules.Consume(expected,before,[new(ticket.InstanceId,1,ticket)]);
                }
                else
                {
                    (actor,next)=sale.Plan(side,inputs.Count,now);
                    actor=actor with {Gameplay=actor.Gameplay.MaterializePendingAssets(Guid.NewGuid)};
                    AppendReceipts(db,transaction,actor.Id,next.Receipts,[sale.Key],token);
                }
                long revision=checked(before.Revision+1);
                var materialized=next with {Revision=revision,LastMove=null};
                var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,actor,materialized);
                materialized=BindCarrySnapshot(proposed,materialized);
                LocalAssetsRules.Validate(materialized,proposed);
                using(var update=db.StoreCommand())
                {
                    string mail=sale is null?"":",gameplay_json=$gameplay";
                    update.Transaction=transaction;update.CommandText=$"""
                        UPDATE local_entry_characters SET revision=$nextRevision,gold=$gold{mail}
                        WHERE id=$id AND account=$account AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                            AND phase=$phase AND selected_id=$id AND asset_revision=$assetRevision AND cera=$oldCera);
                        """;
                    BindAccount(update);LocalExpected(update,expected);
                    if(sale!=null)update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,actor.Id,actor.Gameplay,token));
                    update.Parameters.AddWithValue("$nextRevision",revision);update.Parameters.AddWithValue("$gold",materialized.Gold);
                    update.Parameters.AddWithValue("$id",expected.Selected!.Id);update.Parameters.AddWithValue("$revision",before.Revision);
                    update.Parameters.AddWithValue("$assetRevision",before.AccountRevision);update.Parameters.AddWithValue("$oldCera",before.Cera);
                    if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                }
                await SaveAssetRows(db,transaction,before,materialized,token);
                results[i]=new(proposed,materialized);
            }
            for(int i=0;i<inputs.Count;i++)
            {
                using var scope=LocalAccountContext.Use(inputs[i].Account.Account);
                var saved=await ReadLocalSnapshot(db,transaction,token);
                // The winning bid and shares are part of this transaction.
                // A separate reader cannot see these receipts before commit.
                var (savedAssets,head)=await ReadAssetsAndReceipts(db,transaction,saved,token,
                    new(heads[i],sale is null?0:1,results[i].Assets.Receipts));
                heads[i]=head;
                LocalAssetsRules.Validate(savedAssets,saved);
                var facts=saved with {EmptyRosterProbe=results[i].Account.EmptyRosterProbe,LastSceneTransition=results[i].Account.LastSceneTransition};
                if(!LocalAssetsRules.SameAccountFacts(facts,results[i].Account) || !LocalItemRules.SameAssets(savedAssets,results[i].Assets))
                    throw new InvalidDataException("Stored raid balances differ from the transaction");
            }
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,transaction,token);try{transaction.CommitWrite();}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19){throw new LocalEntryPersistenceException("RaidCommit",ex);}
            if(sale is not null)
                for(int i=0;i<results.Length;i++)
                    _receiptSnapshots[results[i].Assets.CharacterId]=new(heads[i],new(results[i].Assets.Receipts));
            return results;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidPrepare",ex);}
    }
}
