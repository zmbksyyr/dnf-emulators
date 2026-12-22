#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;
using Npgsql;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string HopeQueue="pending_hope_card";

    // Validate all members before writing any. A rejected peer cancels the whole transition.
    internal bool SaveHopeGroup(CharRow[] before,CharRow?[] after)
        => before.Length<=4 && CommitPartyStates(before,after);

    internal bool CommitPartyStates(CharRow[] before,CharRow?[] after)
    {
        if(before.Length is <1 or >16 || after.Length!=before.Length ||
           before.Select(p=>p.AccountId).Distinct().Count()!=before.Length ||
           before.Where((p,i)=>after[i]?.Id!=p.Id || after[i]?.AccountId!=p.AccountId).Any()) return false;
        if(before.Select((p,i)=>p==after[i]).All(x=>x)) return true;
        if(PostgresUp)
        {
            using var db=new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var tx=db.BeginTransaction();
            foreach(int i in Enumerable.Range(0,before.Length).OrderBy(i=>before[i].Id))
            {
                using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@state,revision=revision+1 WHERE account_id=@a AND id=@id AND state_json=@old",db,tx);
                cmd.Parameters.AddWithValue("state",after[i]!.StateJson);
                cmd.Parameters.AddWithValue("a",before[i].AccountId);
                cmd.Parameters.AddWithValue("id",before[i].Id);
                cmd.Parameters.AddWithValue("old",before[i].StateJson);
                if(cmd.ExecuteNonQuery()!=1)return false;
            }
            tx.Commit();
            return true;
        }
        lock(_gate)
        {
            var slots=before.Select(p=>_file.Characters.FindIndex(c=>c.Id==p.Id && c.AccountId==p.AccountId && c.StateJson==p.StateJson)).ToArray();
            if(slots.Any(i=>i<0))return false;
            var original=slots.Select(i=>_file.Characters[i]).ToArray();
            bool saved=false;
            try
            {
                for(int i=1;i<slots.Length;i++)_file.Characters[slots[i]]=original[i] with {StateJson=after[i]!.StateJson};
                // CommitCharacterState serializes the entire roster to a temporary file and atomically replaces it.
                saved=CommitCharacterState(original[0],after[0]!.StateJson)!=null;
                return saved;
            }
            finally
            {
                if(!saved)for(int i=0;i<slots.Length;i++)_file.Characters[slots[i]]=original[i];
            }
        }
    }

    internal static CharRow? PlanHopeCard(GameSession s)
    {
        if(s.Hope is not {} run || !run.Won(s) || s.Selected is not {} row)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root.ContainsKey("hope_settled") || root.ContainsKey(HopeQueue))return null;
        run.Count=OperationHope.FragmentCount(Random.Shared);
        run.Gold=checked((int)SettlementCardRound.RollGold(row.Level));
        root["hope_settled"]=run.Token.ToString("N");
        root[HopeQueue]=new JsonObject {["count"]=run.Count,["gold"]=run.Gold,["entry"]=run.Token.ToString("N")};
        return row with {StateJson=root.ToJsonString()};
    }

    internal CharRow? ClaimHopeCard(CharRow row)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root[HopeQueue] is not JsonObject pending ||
           pending["entry"]?.GetValue<string>() is not {} key || !Guid.TryParseExact(key,"N",out _) ||
           root[HopeStamp]?.GetValue<string>()!=key || root["hope_settled"]?.GetValue<string>()!=key ||
           pending["count"]?.GetValue<uint>() is not {} count || !OperationHope.IsFragmentReward(OperationHope.BrightFragment,count) ||
           pending["gold"]?.GetValue<int>() is not {} gold || gold<0 || GetGold(row)>int.MaxValue-gold)return null;
        var bag=GetInventory(row);
        if(!PlaceInBag(row,bag,OperationHope.BrightFragment,(int)count,out var slot,gear:false) || LockedInBag(row,slot.Slot))return null;
        root.Remove(HopeQueue);
        root["gold"]=GetGold(row)+gold;
        var written=WriteReceivedItems(row,root.ToJsonString(),bag);
        return written==null ? null : CommitCharacterState(row,written);
    }
}
