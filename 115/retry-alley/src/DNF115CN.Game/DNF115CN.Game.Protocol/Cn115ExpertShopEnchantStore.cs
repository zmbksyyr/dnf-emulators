using System;
using System.IO;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol;

/// <summary>Inventory, recipe materials, two wallets, machine durability and receipt commit in one SQLite transaction.</summary>
public sealed class Cn115ExpertShopEnchantStore(SqliteConnectionFactory database, SqliteInventoryStore inventory, PvfExpertJobCatalog catalog, PvfExpertUpgradeRules progression)
{
    public void EnsureSchema(){using var db=database.Open();using var q=db.CreateCommand();q.CommandText="""
        CREATE TABLE IF NOT EXISTS cn115_expert_enchant(
          character_id INTEGER NOT NULL,operation_key TEXT NOT NULL,account_id INTEGER NOT NULL,
          provider_account INTEGER NOT NULL,provider_character INTEGER NOT NULL,request_hash BLOB NOT NULL,
          entity INTEGER NOT NULL,card_id INTEGER NOT NULL,fee INTEGER NOT NULL CHECK(fee>=0),
          buyer_gold_after INTEGER NOT NULL,provider_gold_after INTEGER NOT NULL,machine_level INTEGER NOT NULL,
          endurance_before INTEGER NOT NULL,endurance_after INTEGER NOT NULL CHECK(endurance_after>=0),created_at INTEGER NOT NULL,
          PRIMARY KEY(character_id,operation_key));
        """ + Cn115ExpertServiceProgression.Schema;q.ExecuteNonQuery();}
    public InventoryUseResult? Execute(long account,long character,string buyerOwner,string providerOwner,
        ExpertShopStateCn115 shop,string key,byte[] identity,Cn115ExpertEnchantWire.Request request,
        Cn115ExpertEnchantRules.Plan plan,Action beforeCommit)
    {
        var prior=inventory.FindUse(account,character,key,identity);if(prior!=null)return prior;
        if(shop.Job!=ExpertJobCn115.Enchant||account<=0||character<=0||string.IsNullOrWhiteSpace(buyerOwner)
            ||string.IsNullOrWhiteSpace(providerOwner)||request.SourceSpace!=plan.Equipment.Address.Space
            ||request.SourceSlot!=plan.Equipment.Address.Slot||request.TargetSpace!=plan.Card.Address.Space
            ||request.TargetSlot!=plan.Card.Address.Slot)throw new ArgumentException("Invalid enchant service identity");
        var definition=catalog.Find(ExpertJobCn115.Enchant)??throw new InvalidDataException("Missing enchanter EXJ");
        var repair=definition.RepairAt(shop.Level)??throw new InvalidDataException("Missing enchanter level");
        if(shop.Charge>definition.StoreChargeLimit||definition.DurabilityReduction.Count==0
            ||definition.DurabilityReduction[0]<=0||shop.Durability>repair.Maximum)throw new InvalidDataException("Invalid enchant machine quote");
        // [SERVER_POLICY] Deterministic success, one profession experience point, one fee and first authored durability reduction.
        // Self-service has no wallet transfer. Native fields without an established use stay neutral.
        uint fee=shop.Character==character?0:shop.Charge;int reduction=definition.DurabilityReduction[0];
        if(shop.Durability<reduction)return null;
        uint buyerGold=checked((uint)inventory.Gold(account,character)),providerGold=checked((uint)inventory.Gold(shop.Account,shop.Character));
        if(buyerGold<fee||(ulong)providerGold+fee>uint.MaxValue)return null;
        uint buyerAfter=buyerGold-fee,providerAfter=checked(providerGold+fee);int enduranceAfter=shop.Durability-reduction;
        byte[] response=Cn115ExpertEnchantWire.Success(1,0,0,(uint)enduranceAfter,(uint)shop.Level,request.RecipeItem);
        return inventory.EnhanceOnceValidatedProjected(null,account,character,key,identity,plan.Equipment,plan.Replacement,
            plan.Materials,buyerGold,0,plan.Shared,response,ensureCurrentSelection:beforeCommit,
            consumeProjectedCommon:true,commitDomain:Commit);

        bool Commit(SqliteConnection db,SqliteTransaction tx)
        {
            using var q=db.CreateCommand();q.Transaction=tx;
            void P(string n,object value)=>q.Parameters.AddWithValue(n,value);
            P("$a",account);P("$c",character);P("$buyer",buyerOwner);P("$pa",shop.Account);P("$pc",shop.Character);
            P("$provider",providerOwner);P("$level",shop.Level);P("$charge",shop.Charge);
            P("$before",shop.Durability);P("$after",enduranceAfter);P("$bg",buyerGold);P("$pg",providerGold);
            P("$fee",fee);P("$ba",buyerAfter);P("$pga",providerAfter);
            q.CommandText="""
                SELECT EXISTS(SELECT 1 FROM cn115_expert_shop_owner bo
                  JOIN character b ON b.character_id=bo.character_id AND b.account_id=bo.account_id
                  WHERE bo.account_id=$a AND bo.character_id=$c AND bo.owner_token=$buyer)
                AND EXISTS(SELECT 1 FROM cn115_expert_shop s
                  JOIN cn115_expert_shop_owner so ON so.character_id=s.character_id AND so.account_id=s.account_id AND so.owner_token=s.owner_token
                  JOIN character c ON c.character_id=s.character_id AND c.account_id=s.account_id
                  JOIN character_expert_job e ON e.character_id=c.character_id AND e.job=1
                  JOIN cn115_expert_machine m ON m.character_id=c.character_id AND m.job=1
                  JOIN character_wallet w ON w.character_id=c.character_id
                  WHERE s.account_id=$pa AND s.character_id=$pc AND s.owner_token=$provider AND s.is_open=1
                    AND s.job=1 AND s.level=$level AND s.charge=$charge AND m.level=$level
                    AND m.durability=$before AND w.gold=$pg)
                AND EXISTS(SELECT 1 FROM character_wallet WHERE character_id=$c AND gold=$bg)
                """;
            if (Convert.ToInt32(q.ExecuteScalar())!=1) return false;
            if (fee>0)
            {
                q.CommandText="UPDATE character_wallet SET gold=$ba WHERE character_id=$c AND gold=$bg AND gold >= $fee";
                if(q.ExecuteNonQuery()!=1)return false;
                q.CommandText="UPDATE character_wallet SET gold=$pga WHERE character_id=$pc AND gold=$pg";
                if(q.ExecuteNonQuery()!=1)return false;
            }
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();P("$now",now);
            if(!Cn115ExpertServiceProgression.Commit(db,tx,progression,shop.Account,shop.Character,character,key,now))return false;
            q.CommandText="UPDATE cn115_expert_machine SET durability=$after,updated_at=$now WHERE character_id=$pc AND job=1 AND level=$level AND durability=$before";
            if(q.ExecuteNonQuery()!=1)return false;
            q.CommandText="UPDATE cn115_expert_shop SET updated_at=$now WHERE character_id=$pc AND account_id=$pa AND owner_token=$provider AND is_open=1 AND charge=$charge AND level=$level";
            if(q.ExecuteNonQuery()!=1)return false;
            P("$k",key);P("$hash",SHA256.HashData(identity));P("$entity",request.Entity);P("$card",plan.Card.Item);
            q.CommandText="""
                INSERT INTO cn115_expert_enchant(character_id,operation_key,account_id,provider_account,provider_character,
                    request_hash,entity,card_id,fee,buyer_gold_after,provider_gold_after,machine_level,endurance_before,endurance_after,created_at)
                VALUES($c,$k,$a,$pa,$pc,$hash,$entity,$card,$fee,$ba,$pga,$level,$before,$after,$now)
                """;
            return q.ExecuteNonQuery()==1;
        }
    }
}
