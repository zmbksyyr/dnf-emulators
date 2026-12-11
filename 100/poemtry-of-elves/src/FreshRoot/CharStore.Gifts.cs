using System;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Data.Common;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static CharRow PreviewGift(CharRow row,GiftCatalog.Plan plan)=>row with{StateJson=PetInventory.Write(WithAvatarInventory(WithInventory(row.StateJson,plan.Inventory),plan.Avatars),plan.Pets)};
    public CharRow CommitGift(CharRow expected,GiftCatalog.Plan plan)
    {
        string state=WithAvatarInventory(WithInventory(expected.StateJson,plan.Inventory),plan.Avatars);
        state=PetInventory.Write(state,plan.Pets);
        var previous=GetInventory(expected);
        foreach(var item in plan.Inventory) {
            int maximum=RepairCatalog.MaxDurability((int)item.ItemId);
            if(maximum>0&&!previous.Any(old=>old.Slot==item.Slot&&old.ItemId==item.ItemId))state=WithDurability(state,item.Slot,maximum);
        }
        var candidate=expected with {StateJson=state};
        if(!GetInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Inventory.OrderBy(i=>i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Avatars.OrderBy(i=>i.Slot))
            || !PetInventory.Read(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Pets.OrderBy(i=>i.Slot)))return null;
        return plan.Rewards.Any(r=>r.Kind=="premium")?CommitPremiumGift(expected,state,plan.Rewards):CommitCharacterState(expected,state);
    }
    private CharRow CommitCharacterState(CharRow expected,string state)
    {
        var updated=expected with {StateJson=state};
        if(PostgresUp)
        {
            try
            {
                using var connection=new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)(object)connection).Open();
                using var command=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous",connection);
                command.Parameters.AddWithValue("next",state);command.Parameters.AddWithValue("previous",expected.StateJson);
                command.Parameters.AddWithValue("id",expected.Id);command.Parameters.AddWithValue("account",expected.AccountId);
                return ((DbCommand)(object)command).ExecuteNonQuery()==1?updated:null;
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
                try { if(File.Exists(temporary))File.Delete(temporary); } catch(IOException) {} catch(UnauthorizedAccessException) {}
                _log.Write("DIAG gift persistence failed; source and rewards rolled back: "+ex.Message);
                return null;
            }
        }
    }
}


