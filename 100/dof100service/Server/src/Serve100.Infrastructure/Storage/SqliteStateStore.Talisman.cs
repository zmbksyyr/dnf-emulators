using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalTalismanStore
{
    // 成品服对每件护石同时写 native_item（data=1）和 native_talisman_instance，两边保持一致才能互换存档。
    private const string TalismanScope="(i.list=46 AND i.slot<=328 OR i.list=3 AND i.slot BETWEEN 34 AND 36)";

    public async Task<(ImmutableArray<LocalTalismanRow> Rows,LocalAssetsSnapshot? Assets)> ReadTalismanRowsAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token)
    {
        if(_playersRoot is null)return ([],null);
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var rows=TalismanRows(sql,CompassOwner(sql,current));
            var bag=assets?await ReadAssets(db,tx,current,token):null;
            if(bag is not null)LocalAssetsRules.Validate(bag,current);
            tx.CommitWrite();
            return (rows,bag);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("TalismanRows",ex);}
    }

    private static ImmutableArray<LocalTalismanRow> TalismanRows(Db sql,long owner)
        =>sql.Read($"""
            SELECT i.list,i.slot,i.template,t.instance,t.sockets,
                coalesce(p.state,0)<>0 OR coalesce(p.sort_lock,0)<>0 OR coalesce(g.cargo_locked,0)<>0
            FROM native_item i
            LEFT JOIN native_talisman_instance t ON t.character_id=i.character_id AND t.list=i.list AND t.slot=i.slot AND t.template=i.template
            LEFT JOIN native_item_protection p ON p.character_id=i.character_id AND p.list=i.list AND p.slot=i.slot AND p.template=i.template
            LEFT JOIN native_item_growth g ON g.character_id=i.character_id AND g.list=i.list AND g.slot=i.slot AND g.template=i.template
            WHERE i.character_id=@p0 AND {TalismanScope} ORDER BY i.list,i.slot
            """,r=>
            {
                byte list=checked((byte)r.GetInt32(0));
                ushort slot=checked((ushort)r.GetInt32(1));
                // 缺实例记录的行仍显示，首次写入时补上实例。
                return new LocalTalismanRow(list,slot,checked((uint)r.GetInt64(2)),r.IsDBNull(3)?$"?{list}:{slot}":r.GetString(3),
                    ImmutableArray.Create(r.IsDBNull(4)?new byte[8]:(byte[])r[4]),r.GetInt32(5)!=0);
            },owner).ToImmutableArray();

    public ValueTask<IPreparedLocalAssetsWrite> PrepareTalismanChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalTalismanChange change,CancellationToken token)
    {
        if(_playersRoot is null||change.Remove.IsDefault||change.Put.IsDefault
            ||change.Remove.IsEmpty&&change.Put.IsEmpty&&ReferenceEquals(before,next))
            throw new InvalidDataException("Empty talisman change or missing native inventory");
        return PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,talismanChange:change);
    }

    private static void WriteTalismanRows(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalTalismanChange change)
    {
        var sql=new Db(db,tx);
        long owner=CompassOwner(sql,current);
        var live=TalismanRows(sql,owner).ToDictionary(x=>(x.List,x.Slot));
        var staged=new Dictionary<string,(int Slot,uint Template)>();
        foreach(var row in change.Remove)
        {
            if(!row.Valid||row.Locked||!live.Remove((row.List,row.Slot),out var prior)||!prior.Same(row))
                throw new InvalidDataException("Talisman source changed before commit");
            if(change.Put.Any(x=>x.Instance==row.Instance))
            {
                // 借列表 255 中转，使互换两格时来源、锁定等附属记录仍跟随原实例。
                int slot=staged.Count;
                NativeSaveExport.RelocateItem(sql,owner,row.List,row.Slot,255,slot,row.Template);
                staged.Add(row.Instance,(slot,row.Template));
            }
            else NativeSaveExport.RemoveItem(sql,owner,row.List,row.Slot);
        }
        foreach(var row in change.Put)
        {
            if(!row.Valid||row.Locked||!live.TryAdd((row.List,row.Slot),row))throw new InvalidDataException("Invalid or occupied talisman destination");
            bool moved=staged.Remove(row.Instance,out var source);
            if(moved)
            {
                NativeSaveExport.RelocateItem(sql,owner,255,source.Slot,row.List,row.Slot,source.Template);
                if(source.Template!=row.Template)NativeSaveExport.ChangeItemTemplate(sql,owner,row.List,row.Slot,row.Template);
            }
            else sql.Execute("INSERT INTO native_item(character_id,list,slot,template,data,durability) VALUES(@p0,@p1,@p2,@p3,1,0)",
                owner,row.List,row.Slot,row.Template);
            sql.Execute("""
                INSERT INTO native_talisman_instance(character_id,list,slot,template,instance,sockets) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                ON CONFLICT(character_id,list,slot) DO UPDATE SET template=excluded.template,sockets=excluded.sockets
                """,owner,row.List,row.Slot,row.Template,row.Instance[0]=='?'?Guid.NewGuid().ToString("D"):row.Instance,row.Sockets.ToArray());
        }
        var stored=TalismanRows(sql,owner);
        if(staged.Count!=0||stored.Length!=live.Count||stored.Any(x=>!live.TryGetValue((x.List,x.Slot),out var expected)
            ||x.Template!=expected.Template||!x.Sockets.AsSpan().SequenceEqual(expected.Sockets.AsSpan())))
            throw new InvalidDataException("Talisman rows did not round-trip");
    }
}
