using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public static string? NativeGmItemIssue(SqliteConnection db,SqliteTransaction tx,long cid,int list,int slot,long template)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT CASE
              WHEN i.template<>$p2 THEN '物品已变化，请刷新背包。'
              WHEN coalesce(g.pending_change_ability,0)<>0 THEN '装备有待确认的遴选。'
              WHEN g.cargo_locked=1 OR p.state<>0 OR p.sort_lock<>0 THEN '物品已锁定或尚未解锁。'
              WHEN g.template<>i.template OR p.template<>i.template OR o.template<>i.template OR
                   d.template<>i.template OR d.data<>i.data OR a.template<>i.template OR a.data<>i.data
                   THEN '物品附加记录与当前物品不一致，请先检查存档。'
              WHEN t.template IS NOT NULL THEN '无法从普通背包删除带护石实例的物品。'
              ELSE '' END
            FROM native_item i
            LEFT JOIN native_item_growth g USING(character_id,list,slot)
            LEFT JOIN native_item_protection p USING(character_id,list,slot)
            LEFT JOIN native_item_origin o USING(character_id,list,slot)
            LEFT JOIN native_cash_avatar_period a USING(character_id,list,slot)
            LEFT JOIN native_talisman_instance t USING(character_id,list,slot)
            LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id AND d.list=i.list AND d.slot=i.slot
            WHERE i.character_id=$c AND i.list=$p0 AND i.slot=$p1
            """;
        cmd.Parameters.AddWithValue("$c",cid);
        cmd.Parameters.AddWithValue("$p0",list);
        cmd.Parameters.AddWithValue("$p1",slot);
        cmd.Parameters.AddWithValue("$p2",template);
        return cmd.ExecuteScalar() switch
        {
            ""=>null,
            string issue=>issue,
            _=>"该槽位物品已不存在，请刷新背包。"
        };
    }

    private static void GuardNativeGmItems(SqliteConnection db,SqliteTransaction tx,LocalGmItemCommand op)
    {
        if(db is not NativeStorageSql.PlayersConnection)
        {
            if(op.Options!=null)throw new InvalidDataException("装备遴选仅支持原生存档。");
            return;
        }
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT n.id FROM s9a1_roster r JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id
            JOIN s9a1_accounts m ON m.native_id=n.account_id WHERE r.local_id=$id AND m.local_key=$account
            """;
        cmd.Parameters.AddWithValue("$id",op.Character);
        cmd.Parameters.AddWithValue("$account",op.Account);
        if(cmd.ExecuteScalar() is not long cid)throw new LocalEntryLeaseException();
        foreach(var item in op.Items)
            if(NativeGmItemIssue(db,tx,cid,item.List,item.Slot,item.Template) is {} issue)
                throw new InvalidDataException(issue);
        if(op.Options is not {} opt)return;
        // These native-only fields have no equivalent in Raw119. Keep them attached to
        // the fenced instance, in the same transaction as the receipt and revision.
        var target=op.Items.Single();
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$c",cid);
        cmd.Parameters.AddWithValue("$l",target.List);
        cmd.Parameters.AddWithValue("$s",target.Slot);
        cmd.Parameters.AddWithValue("$t",target.Template);
        cmd.CommandText="""
            SELECT amalgamation,custom_ability_grades FROM native_item_growth
            WHERE character_id=$c AND list=$l AND slot=$s
            """;
        using(var row=cmd.ExecuteReader())
            if(row.Read()&&(row.GetInt64(1) is <0 or >65535||row.GetInt64(0)!=0
                &&!opt.KnownMaterials.Contains(checked((uint)row.GetInt64(0)))))
                throw new InvalidDataException("现有残香或词条无法无损修改。");
        cmd.CommandText="""
            INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                enchant,enchant_level,change_ability,amalgamation,custom_ability_grades)
            VALUES($c,$l,$s,$t,0,0,0,0,0,$o,$m,$g)
            ON CONFLICT(character_id,list,slot) DO UPDATE SET
                change_ability=excluded.change_ability,amalgamation=excluded.amalgamation,
                custom_ability_grades=excluded.custom_ability_grades
            WHERE template=excluded.template AND cargo_locked=0 AND pending_change_ability=0
            """;
        cmd.Parameters.AddWithValue("$o",opt.Option);
        cmd.Parameters.AddWithValue("$m",opt.Material);
        cmd.Parameters.AddWithValue("$g",opt.Grades);
        if(cmd.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
        if(opt is {Option:0,Material:0,Grades:0})
        {
            cmd.CommandText=$"""
                DELETE FROM native_item_growth WHERE character_id=$c AND list=$l AND slot=$s AND template=$t
                AND upgrade=0 AND amplify_type=0 AND amplify_value=0 AND enchant=0 AND enchant_level=0
                AND forge=0 AND cargo_locked=0 AND seal_state=0 AND NOT {NativeSaveExport.ExtraGrowth}
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            UPDATE native_inventory SET revision=revision+1,updated_utc=$now
            WHERE character_id=$c AND revision<9223372036854775807
            """;
        cmd.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToString("O"));
        if(cmd.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
    }
}
