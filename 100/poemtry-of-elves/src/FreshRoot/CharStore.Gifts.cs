using System.Collections.Generic;
using System;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Data.Common;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static CharRow PreviewGift(CharRow row,GiftCatalog.Plan plan){
        string state=PetInventory.Write(WithAvatarInventory(WithInventory(row.StateJson,plan.Inventory),plan.Avatars,null,plan.InitialSockets),PetInventory.NormalizeArtifactSlots(PetInventory.NormalizeSeeds(plan.Pets)));
        if(plan.Medals.Count>0){var bag=GetMedals(row);if(!TryAddMedals(bag,plan.Medals))throw new InvalidDataException("Medal inventory is full");state=WithMedals(state,bag);}
        if(plan.Craft.Count>0){var craft=GetCraftState(row);foreach(var kv in plan.Craft)craft[kv.Key]=kv.Value;state=WithCraftState(state,craft);}
        if(plan.Talismans.Count>0){var root=System.Text.Json.Nodes.JsonNode.Parse(state)!.AsObject();root["talisman_inventory"]=System.Text.Json.JsonSerializer.SerializeToNode(plan.Talismans);state=root.ToJsonString();}
        return row with{StateJson=FinalizeGiftState(row,plan,state)};
    }
    public CharRow CommitGift(CharRow expected,GiftCatalog.Plan plan)
    {
        var planPets=PetInventory.NormalizeArtifactSlots(PetInventory.NormalizeSeeds(plan.Pets));
        string state=WithAvatarInventory(WithInventory(expected.StateJson,plan.Inventory),plan.Avatars,null,plan.InitialSockets);
        state=PetInventory.Write(state,planPets);
        var previous=GetInventory(expected);
        var invClean=new System.Collections.Generic.List<(int Slot,long ItemId,long Count)>();
        var miangJades=JadeInventory.ReadState(state);
        var miangCompasses=JadeInventory.ReadCompassState(state);
        bool miangChanged=false;
        foreach(var item in plan.Inventory) {
            bool isNew=!previous.Any(old=>old.Slot==item.Slot&&old.ItemId==item.ItemId);
            if(isNew && JadeInventory.IsCompass(item.ItemId)) {
                for(long c=0;c<item.Count;c++){int cs=JadeInventory.FreeCompassSlot(miangCompasses);if(cs<0)return null;var raw=JadeInventory.CreateCompass(item.ItemId);BitConverter.GetBytes((ushort)cs).CopyTo(raw,0);miangCompasses.Add(new(cs,item.ItemId,raw));}
                miangChanged=true;continue;
            }
            if(isNew && JadeInventory.IsJade(item.ItemId)) {
                for(long c=0;c<item.Count;c++){int js=JadeInventory.FreeSlot(miangJades,item.ItemId);if(js<0)return null;var raw=JadeInventory.Create(item.ItemId,1);BitConverter.GetBytes((ushort)js).CopyTo(raw,0);miangJades.Add(new(js,item.ItemId,raw));}
                miangChanged=true;continue;
            }
            invClean.Add(item);
            int maximum=RepairCatalog.MaxDurability((int)item.ItemId);
            if(maximum>0&&isNew)state=WithDurability(state,item.Slot,maximum);
        }
        if(miangChanged){state=WithInventory(state,invClean);state=JadeInventory.WriteState(state,miangJades);state=JadeInventory.WriteCompassState(state,miangCompasses);}
        if(plan.Medals.Count>0){var bag=GetMedals(expected);if(!TryAddMedals(bag,plan.Medals))return null;state=WithMedals(state,bag);}
        if(plan.Craft.Count>0){var craft=GetCraftState(expected);foreach(var kv in plan.Craft)craft[kv.Key]=kv.Value;state=WithCraftState(state,craft);}
        if(plan.Talismans.Count>0){var root=System.Text.Json.Nodes.JsonNode.Parse(state)!.AsObject();root["talisman_inventory"]=System.Text.Json.JsonSerializer.SerializeToNode(plan.Talismans);state=root.ToJsonString();}
        if(GiftCatalog.RestrictedChoiceBox(plan.Source)){
            state=ApplyPurifiedSoulGift(expected,plan,state);
            if(state==null)return null;
        }
        state=FinalizeGiftState(expected,plan,state);
        var candidate=expected with {StateJson=state};
        if(!GetInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(invClean.OrderBy(i=>i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Avatars.OrderBy(i=>i.Slot))
            || !PetInventory.Read(candidate).OrderBy(i=>i.Slot).SequenceEqual(planPets.OrderBy(i=>i.Slot)))return null;
        if(EpicPieceCN.SelectBox(plan.Source))
        {
            if(plan.OpenCount is <1 or >100 || plan.Rewards.Count!=plan.OpenCount)return null;
            var reward=plan.Rewards[0];
            if(plan.Rewards.Any(r=>r.Kind!="stackable" || r.Item!=reward.Item ||
                !EpicPieceCN.ValidGift(plan.Source,r.Item,r.Count)))return null;
            // Only remove the specified boxes. Never persist fragment rows in the bag.
            var root=System.Text.Json.Nodes.JsonNode.Parse(expected.StateJson).AsObject();
            if(!EpicSpend(root,previous,plan.Slot,plan.Source,(int)plan.OpenCount) ||
                !previous.OrderBy(i=>i.Slot).SequenceEqual(invClean.OrderBy(i=>i.Slot)))return null;
            return CommitPieces(expected,WithInventory(root.ToJsonString(),previous),
                new(){{(uint)reward.Item,checked((int)plan.Rewards.Sum(r=>r.Count))}});
        }
        long tokens=plan.Rewards.Where(r=>r.Item==HappyTokenItem).Sum(r=>r.Count);
        if(tokens<0 || tokens>int.MaxValue)return null;
        // A mixed premium plan cannot be split across independent transactions.
        if(plan.Rewards.Any(r=>r.Kind=="premium"))
            return tokens==0 ? CommitPremiumGift(expected,state,plan.Rewards) : null;
        return CommitCharacterState(expected,state,happyCredit:(int)tokens);
    }
    private CharRow CommitCharacterState(CharRow expected,string state,int ceraCost=0,int? level=null,int happyCredit=0,int ceraCredit=0)
    {
        state=EnsureMythOptions(state);
        var updated=expected with {StateJson=state,Level=level??expected.Level};
        if(PostgresUp)
        {
            try
            {
                using var connection=new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)(object)connection).Open();
                using var tx=ceraCost>0 || ceraCredit>0 || happyCredit>0 ? connection.BeginTransaction() : null;
                using var command=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous",connection);
                command.Parameters.AddWithValue("next",state);command.Parameters.AddWithValue("previous",expected.StateJson);
                command.Parameters.AddWithValue("id",expected.Id);command.Parameters.AddWithValue("account",expected.AccountId);
                command.Transaction=tx;
                if(command.ExecuteNonQuery()!=1)return null;
                if(tx!=null)
                {
                    if(ceraCost>0)DebitInTransaction(connection,tx,expected.AccountId,ceraCost);
                    if(ceraCredit>0)
                    {
                        using var credit = new NpgsqlCommand(
                            "UPDATE accounts SET cera=cera+@amount WHERE id=@id AND cera BETWEEN 0 AND @limit",
                            connection, tx);
                        credit.Parameters.AddWithValue("amount", ceraCredit);
                        credit.Parameters.AddWithValue("id", expected.AccountId);
                        credit.Parameters.AddWithValue("limit", int.MaxValue-ceraCredit);
                        if(credit.ExecuteNonQuery()!=1) return null;
                    }
                    if(happyCredit>0)CreditHappyTokens(connection,tx,expected.AccountId,happyCredit);
                    tx.Commit();
                }
                return updated;
            }
            catch(Exception ex)
            {
                _log.Write("DIAG gift persistence rejected (database was not switched): "+ex.Message);
                return null;
            }
        }
        lock(_gate)
        {
            int index=_file.Characters.FindIndex(c=>c.Id==expected.Id && c.AccountId==expected.AccountId && c.StateJson==expected.StateJson);
            if(index<0)return null;
            bool hadWallet = _file.AccountCera.TryGetValue(expected.AccountId,out int wallet);
            if(ceraCredit<0 || wallet>int.MaxValue-ceraCredit || ceraCost<0 || wallet<ceraCost)return null;
            bool hadTokens=_file.HappyTokens.TryGetValue(expected.AccountId,out int previousTokens);
            if(happyCredit<0 || previousTokens<0 || previousTokens>int.MaxValue-happyCredit)return null;
            if(happyCredit>0)_file.HappyTokens[expected.AccountId]=previousTokens+happyCredit;
            if(ceraCost>0 || ceraCredit>0)_file.AccountCera[expected.AccountId]=wallet-ceraCost+ceraCredit;
            _file.Characters[index]=updated;
            string temporary=_filePath+".gift-"+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(output,_file);output.Flush(true);
                }
                File.Move(temporary,_filePath,true);
                return updated;
            }
            catch(Exception ex)
            {
                _file.Characters[index]=expected;
                if(ceraCost>0 || ceraCredit>0)
                {
                    if(hadWallet)_file.AccountCera[expected.AccountId]=wallet;
                    else _file.AccountCera.Remove(expected.AccountId);
                }
                if(happyCredit>0)
                {
                    if(hadTokens)_file.HappyTokens[expected.AccountId]=previousTokens;
                    else _file.HappyTokens.Remove(expected.AccountId);
                }
                try { if(File.Exists(temporary))File.Delete(temporary); } catch(IOException) {} catch(UnauthorizedAccessException) {}
                _log.Write("DIAG gift persistence failed; source and rewards rolled back: "+ex.Message);
                return null;
            }
        }
    }
}


