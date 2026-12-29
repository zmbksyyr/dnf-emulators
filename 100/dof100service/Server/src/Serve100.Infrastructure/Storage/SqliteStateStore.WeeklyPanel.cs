using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalWeeklyPanelStore
{
    private const string WeeklyPanelDomain="s9a1_adventure_weekly_columns";
    public async Task<LocalWeeklyPanelResult> WeeklyPanelAsync(LocalAccountSnapshot account,LocalWeeklyPanelCommand command,
        ImmutableArray<byte> defaults,CancellationToken token)
    {
        bool save=command.Opcode==783;
        if(save&&!LocalWeeklyPanel.Valid(command.Selection))return new("Rejected");
        try
        {
            using var db=await OpenLocal(token,writer:save,readOnly:!save);
            using var tx=save?await db.BeginWriteAsync(token):db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            if(command.Opcode is 4 or 783)
            {
                var sql=new Db(db,tx);long uid=AdventureUid(sql,current.Account);
                var saved=AdventureDoc(sql,uid,WeeklyPanelDomain);
                if(save)
                {
                    string value=JsonSerializer.Serialize(command.Selection);
                    if(value!=saved)WriteAdventureDoc(sql,uid,WeeklyPanelDomain,value);
                    tx.CommitWrite();
                    return new("Saved",Selection:command.Selection);
                }
                var config=saved==null?defaults:JsonSerializer.Deserialize<ImmutableArray<byte>>(saved);
                if(config.IsDefault||!LocalWeeklyPanel.Valid(config))return new("Rejected");
                return new("Restored",Selection:config);
            }
            LocalWeeklyCharacter Member(LocalCharacter c,ImmutableArray<LocalWeeklyColumn> columns)=>new(c,c.Id==current.Selected!.Id,columns);
            if(command.Opcode==781)
                return new("Roster",[..current.Characters.OrderBy(c=>c.StorageSlot).Select(c=>Member(c,[]))]);
            if(command.Opcode!=782||command.Names.Length is <1 or >14||command.Names.Distinct(StringComparer.Ordinal).Count()!=command.Names.Length)
                return new("Rejected");
            var members=command.Names.Select(name=>current.Characters.SingleOrDefault(c=>c.Name==name)).ToArray();
            if(members.Any(c=>c is null))return new("Rejected");
            var now=OnlineClock.GetUtcNow();var period=LocalOculusEntryRules.Periods(now);
            using var weeks=db.StoreCommand();weeks.Transaction=tx;
            weeks.CommandText="""
                SELECT receipt_key FROM local_receipt_entries WHERE character_id IN
                  (SELECT id FROM local_entry_characters WHERE account=$account) AND receipt_key GLOB $entries
                """;
            BindAccount(weeks);
            weeks.Parameters.AddWithValue("$entries",LocalCountedDungeon.Prefix+"*");
            var entries=new List<string>();
            using(var rows=weeks.ExecuteReader())while(rows.Read())entries.Add(rows.GetString(0));
            int revelation=Math.Max(0,LocalCountedDungeon.RevelationEntries(entries,period.Week));
            // 同一快照按主键前缀取数，不读其他角色的背包、掉落以及结算明细。
            string[] prefixes=["prey:","fiendwar:","siroco:","ozma-normal:","hope-entry:","hope-ticket:","valley-dazzle-",
                "evildom-entry:","evildom-credit:",LocalCountedDungeon.Prefix,"oculus-entry:","exile-entry:",
                "exile-entry-ticket:","crow-entry:","crow-restore:","siroco-attempt:","dungeon-special:",LocalDungeonSpecialRewardCredits.Prefix];
            using var query=db.StoreCommand();query.Transaction=tx;
            query.CommandText=string.Join(" UNION ALL ",prefixes.Select((_,n)=>
                $"SELECT receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries WHERE character_id=$id AND receipt_key GLOB $p{n}"));
            for(int n=0;n<prefixes.Length;n++)query.Parameters.AddWithValue("$p"+n,prefixes[n]+"*");
            var id=query.Parameters.Add("$id",SqliteType.Integer);
            var result=ImmutableArray.CreateBuilder<LocalWeeklyCharacter>();
            foreach(var actor in members.OfType<LocalCharacter>())
            {
                id.Value=actor.Id;
                result.Add(Member(actor,actor.Level<95?[]:LocalWeeklyPanel.Counts(actor,ReadEntries(query,token),revelation,now)));
            }
            return new("Counts",result.ToImmutable());
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("WeeklyPanel",ex);}
        catch(JsonException ex){throw new InvalidDataException("周常面板设置不可读。",ex);}
    }
}
