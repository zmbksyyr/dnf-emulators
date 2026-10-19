using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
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
    private static async Task<LocalAccountPremium> ReadPremium(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        var state=LocalAccountPremium.Empty;
        using(var pass=db.CreateCommand())
        {
            pass.Transaction=transaction;pass.CommandText="SELECT state_json FROM local_account_battle_pass WHERE account='local'";
            if(await pass.ExecuteScalarAsync(token) is string json)
                state=state with {BattlePass=System.Text.Json.JsonSerializer.Deserialize<LocalBattlePassState>(json)
                    ??throw new InvalidDataException("Saved Battle Pass state is absent")};
        }
        LocalPremiumRules.Validate(state);return state;
    }
    private static async Task SavePremium(SqliteConnection db,SqliteTransaction transaction,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token)
    {
        if(before.Premium==next.Premium)return;
        if(before.Premium.BattlePass!=next.Premium.BattlePass)
        {
            LocalBattlePassRules.Validate(next.Premium.BattlePass);
            using var pass=db.CreateCommand();pass.Transaction=transaction;
            pass.CommandText="INSERT INTO local_account_battle_pass(account,state_json) VALUES('local',$state) ON CONFLICT(account) DO UPDATE SET state_json=excluded.state_json";
            pass.Parameters.AddWithValue("$state",System.Text.Json.JsonSerializer.Serialize(next.Premium.BattlePass));
            if(await pass.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
    }
}
