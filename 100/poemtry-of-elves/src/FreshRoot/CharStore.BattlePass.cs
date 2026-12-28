using System.Collections.Generic;using System;using System.IO;using System.Linq;using System.Text.Json;using System.Data.Common;using Npgsql;

namespace FreshRoot;

// 阿拉德战令账号进度。S100 把它存在 settings 表 kind=-2520；
// 现行后端是 file-fallback（postgres 连不上，启动日志有证），
// 所以存在 FileDb 的 BattlePass 字典里（key=账号），随 store.json 一起保存。
// 不改 store.json 的现有内容：缺这个节时 GetBattlePass 返回默认值。
public sealed partial class CharStore
{
    public sealed class BattlePassMissionRow
    {
        public int Id { get; set; }
        public int Count { get; set; }
        public bool Ready { get; set; }
        public bool Claimed { get; set; }
    }

    public sealed class BattlePassState
    {
        public string AccountId { get; set; } = "";
        public long Revision {get;set;}
        public int Level { get; set; } = 1;
        public int Experience { get; set; }
        public bool Premium { get; set; }
        public bool LuxuryPurchased { get; set; }
        // 28 字节领取位图：免费 track 占 0-13，付费 track 占 14-27；
        // 等级 L、track T 的位 = 字节[T*14 + (L-1)/8] 的第 (L-1)%8 位。
        public byte[] Claimed { get; set; } = new byte[28];
        // 锚点日（周一起始日）；Day/Week 是当前轮换期；-1 = 未初始化。
        public long AnchorDay { get; set; } = -1;
        public long Day { get; set; } = -1;
        public long Week { get; set; } = -1;
        public long LastLoginDay { get; set; } = -1;
        public long BoostDay { get; set; } = -1;
        public bool BoostGiven { get; set; }
        public byte BoostClaims { get; set; }
        public List<BattlePassMissionRow> Daily { get; set; } = new();
        public List<BattlePassMissionRow> Weekly { get; set; } = new();
        public List<BattlePassMissionRow> Seasonal { get; set; } = new();
    }


    private static BattlePassState CopyPass(BattlePassState value)=>JsonSerializer.Deserialize<BattlePassState>(JsonSerializer.Serialize(value))!;
    public BattlePassState GetBattlePass(string account){
        if(PostgresUp){using var c=new NpgsqlConnection(_cfg.ConnectionString);((DbConnection)c).Open();using var cmd=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2520",c);cmd.Parameters.AddWithValue("a",account);var bytes=((DbCommand)cmd).ExecuteScalar() as byte[];return bytes==null?new(){AccountId=account}:JsonSerializer.Deserialize<BattlePassState>(bytes)!;}
        lock(_gate)return _file.BattlePass.TryGetValue(account,out var state)?CopyPass(state):new(){AccountId=account};
    }
    // Progress/claims and every awarded item share the same durable commit.
    public CharRow SaveBattlePass(CharRow expected,BattlePassState state,IReadOnlyList<(int Item,int Count)> grants=null,int consumeSlot=-1,int ceraCost=0)
        => SavePassTransaction(expected,state,grants,consumeSlot,ceraCost,false);

    internal CharRow? SaveBattlePassCapsule(CharRow expected,BattlePassState state,int slot)
        => SavePassTransaction(expected,state,null,slot,0,true);

    private CharRow? SavePassTransaction(CharRow expected,BattlePassState state,IReadOnlyList<(int Item,int Count)> grants,int consumeSlot,int ceraCost,bool capsule){
        if(_startedOnPostgres!=PostgresUp || expected==null||state.AccountId!=expected.AccountId||state.Level is <1 or >100||state.Experience<0||state.Claimed.Length!=28||ceraCost<0||GetCera(expected)<ceraCost)return null;
        var inventory=GetInventory(expected);
        if(capsule && !CanSpendCapsule(expected,consumeSlot,GrowthCapsules.PassItem))return null;
        if(consumeSlot>=0){int at=inventory.FindIndex(i=>i.Slot==consumeSlot&&i.Count>0&&(capsule ? i.ItemId==GrowthCapsules.PassItem : i.ItemId==BattlePassCatalog.Value.Certificate||i.ItemId==BattlePassCatalog.Value.Package));if(at<0)return null;var old=inventory[at];if(old.Count==1)inventory.RemoveAt(at);else inventory[at]=(old.Slot,old.ItemId,old.Count-1);}
        foreach(var grant in grants??Array.Empty<(int,int)>()){
            if(grant.Item<=0||grant.Count<=0)return null;bool gear=IsKnownEquipment(grant.Item);int at=gear?-1:inventory.FindIndex(i=>i.ItemId==grant.Item);
            if(at>=0){var old=inventory[at];long total=checked(old.Count+grant.Count);if(total>int.MaxValue)return null;inventory[at]=(old.Slot,old.ItemId,total);}
            else {var range=gear?(Start:9,End:64):CategoryRange(grant.Item);int slot=FirstFreeSlot(inventory.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return null;inventory.Add((slot,grant.Item,grant.Count));}
        }
        var next=expected with{StateJson=EnsureMythOptions(WithInventory(expected.StateJson,inventory))};var saved=CopyPass(state);saved.Revision=checked(saved.Revision+1);
        if(PostgresUp){try{using var c=new NpgsqlConnection(_cfg.ConnectionString);((DbConnection)c).Open();using var tx=((DbConnection)c).BeginTransaction();
            using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c)){((DbCommand)guard).Transaction=tx;guard.Parameters.AddWithValue("a",state.AccountId);if(((DbCommand)guard).ExecuteScalar()==null){tx.Rollback();return null;}}
            byte[] existing=null;using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2520",c)){((DbCommand)read).Transaction=tx;read.Parameters.AddWithValue("a",state.AccountId);existing=((DbCommand)read).ExecuteScalar() as byte[];}
            if((existing==null?0:JsonSerializer.Deserialize<BattlePassState>(existing)!.Revision)!=state.Revision){tx.Rollback();return null;}
            using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c)){((DbCommand)update).Transaction=tx;update.Parameters.AddWithValue("n",next.StateJson);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(((DbCommand)update).ExecuteNonQuery()!=1){tx.Rollback();return null;}}
            using(var write=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,-2520,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c)){((DbCommand)write).Transaction=tx;write.Parameters.AddWithValue("a",state.AccountId);write.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(saved));((DbCommand)write).ExecuteNonQuery();}if(ceraCost>0)DebitInTransaction(c,tx,next.AccountId,ceraCost);tx.Commit();state.Revision=saved.Revision;return next;
        }catch(Exception e){_log.Write("DIAG battlepass database commit rejected: "+e.Message);return null;}}
        lock(_gate){int index=_file.Characters.FindIndex(r=>r.Id==expected.Id&&r.AccountId==expected.AccountId&&r.StateJson==expected.StateJson);_file.BattlePass.TryGetValue(state.AccountId,out var before);if(index<0||(before?.Revision??0)!=state.Revision)return null;
            int wallet=_file.AccountCera.GetValueOrDefault(next.AccountId);
            if(ceraCost<0 || wallet<ceraCost)return null;
            if(ceraCost>0)_file.AccountCera[next.AccountId]=wallet-ceraCost;
            string temp=_filePath+".battlepass-"+Guid.NewGuid().ToString("N")+".tmp";try{_file.Characters[index]=next;_file.BattlePass[state.AccountId]=saved;using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,_file);f.Flush(true);}File.Move(temp,_filePath,true);state.Revision=saved.Revision;return next;}
            catch(Exception e){if(ceraCost>0)_file.AccountCera[next.AccountId]=wallet;_file.Characters[index]=expected;if(before==null)_file.BattlePass.Remove(state.AccountId);else _file.BattlePass[state.AccountId]=before;try{File.Delete(temp);}catch{} _log.Write("DIAG battlepass commit rolled back: "+e.Message);return null;}
        }
    }
}
