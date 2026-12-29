using System;
using System.Buffers.Binary;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>One immediate transaction covers exact sources, stacks, both wallets,
/// the selected provider machine and two durable replay/audit receipts.</summary>
public sealed class Cn115ExpertShopDisjointStore(SqliteConnectionFactory database,
    SqliteInventoryStore inventory, PvfExpertJobCatalog catalog)
{
    // C235 native dispatch derives a reward container from the item definition.
    // Shared materials reuse the current fixed account-material projection.
    internal static bool ValidRewardTarget(ItemAddress address,uint item)
    {
        int index=SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(item);
        return index>=0 ? address.Space==36 && address.Slot==363+index
            : address.Space==0 && address.Slot>=9;
    }

    public void EnsureSchema()
    {
        using var db = database.Open(); using var q = db.CreateCommand();
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS cn115_expert_disjoint(
                character_id INTEGER NOT NULL,operation_key TEXT NOT NULL,account_id INTEGER NOT NULL,
                provider_account INTEGER NOT NULL,provider_character INTEGER NOT NULL,
                request_hash BLOB NOT NULL,entity INTEGER NOT NULL,source_count INTEGER NOT NULL,
                fee INTEGER NOT NULL CHECK(fee>=0),buyer_gold_after INTEGER NOT NULL,
                provider_gold_after INTEGER NOT NULL,machine_level INTEGER NOT NULL,
                endurance_before INTEGER NOT NULL,endurance_after INTEGER NOT NULL CHECK(endurance_after>=0),
                created_at INTEGER NOT NULL,PRIMARY KEY(character_id,operation_key));
            """;
        q.ExecuteNonQuery();
    }

    public InventoryUseResult? Execute(long account,long character,string buyerOwner,string providerOwner,
        ExpertShopStateCn115 shop,string key,byte[] identity,Cn115ExpertShopDisjointWire.Request request,
        IReadOnlyList<InventoryItemRecord> sources,Cn115StackGrantPlanner.Plan plan,
        IReadOnlyList<Cn115ExpertShopDisjointWire.Reward> rewards,Action? beforeCommit = null)
    {
        if (account<=0 || character<=0 || shop.Job!=ExpertJobCn115.Extraction || !shop.Open
            || string.IsNullOrWhiteSpace(buyerOwner) || string.IsNullOrWhiteSpace(providerOwner)
            || request.Slots.Length!=sources.Count || sources.Count is <1 or >255)
            throw new ArgumentException("Invalid expert service identity");
        if (request.Entity==0 || request.Space!=0 || request.Slots.Distinct().Count()!=sources.Count
            || sources.Where((row,i)=>row.Address.Space!=request.Space || row.Address.Slot!=request.Slots[i]
                || row.Address.Slot<9).Any())
            throw new ArgumentException("Expert source address mismatch");
        if (rewards.Count!=plan.NewItems.Length+plan.Updates.Length || rewards.Count>255)
            throw new ArgumentException("Expert reward plan mismatch");
        var expected = new Dictionary<ushort,(uint Item,uint Count)>();
        foreach (var row in plan.NewItems)
        {
            if (!ValidRewardTarget(row.Address,row.Item) || row.State.Length<10
                || !expected.TryAdd((ushort)row.Address.Slot,(row.Item,BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)))))
                throw new ArgumentException("Invalid expert reward target");
        }
        foreach (var row in plan.Updates)
        {
            if (!ValidRewardTarget(row.Before.Address,row.Before.Item) || row.Before.State.Length<10 || row.After.Length<10)
                throw new ArgumentException("Invalid expert stack target");
            uint before=BinaryPrimitives.ReadUInt32LittleEndian(row.Before.State.AsSpan(6));
            uint after=BinaryPrimitives.ReadUInt32LittleEndian(row.After.AsSpan(6));
            if (after<=before || !expected.TryAdd((ushort)row.Before.Address.Slot,(row.Before.Item,after-before)))
                throw new ArgumentException("Invalid expert stack delta");
        }
        foreach (var reward in rewards)
            if (!expected.Remove(reward.Slot,out var value) || value.Item!=reward.Item || value.Count!=reward.Quantity)
                throw new ArgumentException("Expert wire reward mismatch");
        var definition=catalog.Find(ExpertJobCn115.Extraction) ?? throw new InvalidDataException("Missing EXJ definition");
        var repair=definition.RepairAt(shop.Level) ?? throw new InvalidDataException("Missing EXJ machine level");
        if (shop.Charge>definition.StoreChargeLimit || definition.DurabilityReduction.Count==0
            || definition.DurabilityReduction[0]<=0 || shop.Durability>repair.Maximum)
            throw new InvalidDataException("Invalid expert machine quote");
        // [SERVER_POLICY] One posted fee and the first authored reduction per ordinary source.
        // Self-service has no wallet transfer. Extra native WORD remains zero and opaque.
        uint fee=shop.Character==character ? 0 : checked(shop.Charge*(uint)sources.Count);
        int reduction=checked(definition.DurabilityReduction[0]*sources.Count);
        if (shop.Durability<reduction) return null;
        uint buyerGold=checked((uint)inventory.Gold(account,character));
        uint providerGold=checked((uint)inventory.Gold(shop.Account,shop.Character));
        if (buyerGold<fee || (ulong)providerGold+fee>uint.MaxValue) return null;
        uint buyerAfter=buyerGold-fee,providerAfter=checked(providerGold+fee);
        int enduranceAfter=shop.Durability-reduction;
        byte[] response=Cn115ExpertShopDisjointWire.Success(request,0,rewards,buyerAfter,(uint)enduranceAfter);
        return inventory.DisjointOnce(account,character,key,identity,sources,plan.NewItems,plan.Updates,
            buyerGold,response,requireUnreferencedSources:true,commitDomain:Commit,beforeCommit:beforeCommit);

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
                  JOIN character_expert_job e ON e.character_id=c.character_id AND e.job=3
                  JOIN cn115_expert_machine m ON m.character_id=c.character_id AND m.job=3
                  JOIN character_wallet w ON w.character_id=c.character_id
                  WHERE s.account_id=$pa AND s.character_id=$pc AND s.owner_token=$provider AND s.is_open=1
                    AND s.job=3 AND s.level=$level AND s.charge=$charge AND m.level=$level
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
            q.CommandText="UPDATE cn115_expert_machine SET durability=$after,updated_at=$now WHERE character_id=$pc AND job=3 AND level=$level AND durability=$before";
            if(q.ExecuteNonQuery()!=1)return false;
            q.CommandText="UPDATE cn115_expert_shop SET updated_at=$now WHERE character_id=$pc AND account_id=$pa AND owner_token=$provider AND is_open=1 AND charge=$charge AND level=$level";
            if(q.ExecuteNonQuery()!=1)return false;
            P("$k",key);P("$hash",SHA256.HashData(identity));P("$entity",request.Entity);P("$count",sources.Count);
            q.CommandText="""
                INSERT INTO cn115_expert_disjoint(character_id,operation_key,account_id,provider_account,provider_character,
                    request_hash,entity,source_count,fee,buyer_gold_after,provider_gold_after,machine_level,endurance_before,endurance_after,created_at)
                VALUES($c,$k,$a,$pa,$pc,$hash,$entity,$count,$fee,$ba,$pga,$level,$before,$after,$now)
                """;
            return q.ExecuteNonQuery()==1;
        }
    }
}
