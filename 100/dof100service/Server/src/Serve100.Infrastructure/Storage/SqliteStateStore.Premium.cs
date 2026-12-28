using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMasterExpiryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalSkillMasterExpiry expiry,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,before,null,token,skillMasterExpiry:expiry,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,CancellationToken token)
    {
        LocalCashFreePurchaseProof? free=next.Cera==before.Cera&&!LocalItemRules.SameCashPurchases(before,next)
            ?new(purchase.Lines,purchase.PurchasedAt):null;
        return await PrepareGameplayChangeCore(expected,before,character,next,null,token,premium:purchase,premiumCatalog:catalog,
            premiumAvatars:avatars,freePurchase:free,freeCatalog:catalog,freeTemplates:templates);
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,premium:purchase,premiumCatalog:catalog);
    private static async Task<LocalAccountPremium> ReadPremium(SqliteConnection db,SqliteTransaction transaction,byte slotExpansion,CancellationToken token)
    {
        using var query=db.StoreCommand();query.Transaction=transaction;
        query.CommandText="SELECT premium_type,expires_at FROM local_account_premium WHERE account=$account";
        BindAccount(query);
        using var rows=await query.ExecuteReaderAsync(token);var state=LocalAccountPremium.Empty;
        while(await rows.ReadAsync(token))state=rows.GetInt32(0) switch
        {
            LocalPremiumRules.Conqueror=>state with {ConquerorExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.SkillMaster=>state with {SkillMasterExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.Crystal=>state with {CrystalExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.Growth=>state with {GrowthExpiresAt=rows.GetInt64(1)},
            _=>throw new InvalidDataException("Unimplemented saved account premium type")
        };
        await rows.DisposeAsync();
        if(db is NativeStorageSql.PlayersConnection)
        {
            using var diamond=db.StoreCommand();diamond.Transaction=transaction;
            diamond.CommandText="SELECT until_utc FROM native_black_diamond WHERE account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key=$account)";
            BindAccount(diamond);
            if(await diamond.ExecuteScalarAsync(token) is long until)state=state with {BlackDiamondExpiresAt=until};
        }
        state=state with {CharacterSlotExpansion=slotExpansion,Services=await ReadCharacterServices(db,transaction,token)};
        using(var pass=db.StoreCommand())
        {
            pass.Transaction=transaction;pass.CommandText="SELECT state_json FROM local_account_battle_pass WHERE account=$account";
            BindAccount(pass);
            if(await pass.ExecuteScalarAsync(token) is string json)
                state=state with {BattlePass=System.Text.Json.JsonSerializer.Deserialize<LocalBattlePassState>(json)
                    ??throw new InvalidDataException("Saved Battle Pass state is absent")};
        }
        state=state with {Privilege=await ReadPrivilege(db,transaction,token)};
        LocalPremiumRules.Validate(state);return state;
    }
    // Older web GM builds wrote these grants only to native_premium. Reconcile by
    // absolute deadline so a later shop renewal wins and restarts never add days.
    private static void ImportGmPremiums(NativeSaveExport.Database sql)
    {
        sql.Execute("""
            INSERT INTO s9a1_local_account_premium(account,premium_type,expires_at)
            SELECT m.local_key,p.type,p.until_utc FROM native_premium p JOIN s9a1_accounts m ON m.native_id=p.account_id
            WHERE p.type IN (22,27,84,97) AND p.until_utc BETWEEN 1 AND 253402300799
            ON CONFLICT(account,premium_type) DO UPDATE SET expires_at=excluded.expires_at WHERE expires_at<excluded.expires_at;
            INSERT INTO s9a1_local_account_character_services(account,slot,expires_at)
            SELECT m.local_key,p.type-248,p.until_utc FROM native_premium p JOIN s9a1_accounts m ON m.native_id=p.account_id
            WHERE p.type BETWEEN 249 AND 255 AND p.until_utc BETWEEN 1 AND 4294967295
            ON CONFLICT(account,slot) DO UPDATE SET expires_at=excluded.expires_at WHERE expires_at<excluded.expires_at;
            INSERT INTO native_black_diamond(account_id,until_utc)
            SELECT account_id,until_utc FROM native_premium WHERE type=56 AND until_utc BETWEEN 1 AND 253402300799
            ON CONFLICT(account_id) DO UPDATE SET until_utc=excluded.until_utc WHERE until_utc<excluded.until_utc;
            """);
    }
    private static async Task SavePremium(SqliteConnection db,SqliteTransaction transaction,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token)
    {
        if(before.Premium==next.Premium)return;
        if(before.Premium.CharacterSlotExpansion!=next.Premium.CharacterSlotExpansion)
        {
            _=LocalCharacterSlots.Capacity(next.Premium);
            using var slots=db.StoreCommand();slots.Transaction=transaction;
            slots.CommandText="UPDATE local_entry_accounts SET character_slot_expansion=$next WHERE account=$account AND character_slot_expansion=$before";
            BindAccount(slots);
            slots.Parameters.AddWithValue("$next",next.Premium.CharacterSlotExpansion);
            slots.Parameters.AddWithValue("$before",before.Premium.CharacterSlotExpansion);
            if(await slots.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
        await SavePrivilege(db,transaction,before.Premium.Privilege,next.Premium.Privilege,token);
        await SaveCharacterServices(db,transaction,before.Premium.Services,next.Premium.Services,token);
        if(before.Premium.BattlePass!=next.Premium.BattlePass)
        {
            LocalBattlePassRules.Validate(next.Premium.BattlePass);
            using var pass=db.StoreCommand();pass.Transaction=transaction;
            pass.CommandText="INSERT INTO local_account_battle_pass(account,state_json) VALUES($account,$state) ON CONFLICT(account) DO UPDATE SET state_json=excluded.state_json";
            BindAccount(pass);
            pass.Parameters.AddWithValue("$state",System.Text.Json.JsonSerializer.Serialize(next.Premium.BattlePass));
            if(await pass.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
        // 成长契约(84)必须一起落库：漏掉它会让回读的 premium 与内存快照不一致，
        // 开带成长契约的礼包时整笔被判定为 "Stored gameplay facts differ" 而拒绝（客户端看到物品栏空间不足并断线）。
        foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.Crystal,LocalPremiumRules.Growth})
        {
            long previous=LocalPremiumRules.Deadline(before.Premium,type),expiry=LocalPremiumRules.Deadline(next.Premium,type);
            if(previous==expiry)continue;
            using var command=db.StoreCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES($account,$type,$expiry)
                ON CONFLICT(account,premium_type) DO UPDATE SET expires_at=excluded.expires_at WHERE expires_at=$before;
                """;
            BindAccount(command);
            command.Parameters.AddWithValue("$type",type);command.Parameters.AddWithValue("$expiry",expiry);
            command.Parameters.AddWithValue("$before",previous);
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
    }
}
