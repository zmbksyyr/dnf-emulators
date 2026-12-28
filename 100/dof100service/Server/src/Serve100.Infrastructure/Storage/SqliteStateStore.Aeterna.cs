using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

// 永恒大陆探险进度，整个账号共用一份文档。
public sealed partial class SqliteStateStore:ILocalAeternaStore
{
    private const string AeternaDomain="s9a1_aeterna";
    private Func<LocalAeternaRules>? _aeternaRules;
    public void BindAeterna(Func<LocalAeternaRules> rules)=>_aeternaRules=rules;

    public Task<LocalAeternaProgress> ReadAeternaAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>ReadAeterna(sql,uid),token);

    public async Task<LocalAeternaProgress> SaveAeternaAsync(LocalAccountSnapshot account,LocalAeternaProgress before,
        LocalAeternaProgress after,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Expedition requires a players database");
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            SaveAeterna(sql,uid,before,after);
            var saved=ReadAeterna(sql,uid);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
            return saved;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AeternaCommit",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAeternaAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalAssetsSnapshot next,LocalAeternaProgress before,LocalAeternaProgress after,CancellationToken token,Guid evolved=default)
        =>_playersRoot==null?throw new InvalidDataException("Expedition requires a players database")
            :PrepareGameplayChangeCore(account,assets,account.Selected!,next,null,token,evolved:evolved,
                onWrite:sql=>SaveAeterna(sql,AdventureUid(sql,account.Account),before,after));

    private void ApplyAeternaClears(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalAssetsSnapshot next,
        IEnumerable<string> receipts)
    {
        if(_aeternaRules is null||db is not NativeStorageSql.PlayersConnection)return;
        foreach(string key in receipts)
        {
            if(!key.StartsWith(LocalAeternaEncounter.ClearPrefix,StringComparison.Ordinal))continue;
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            var state=ReadAeterna(sql,uid).Visit(OnlineClock.GetUtcNow());
            var (experience,group)=LocalAeternaEncounter.Victory(next.Receipts[key].Result);
            WriteAdventureDoc(sql,uid,AeternaDomain,JsonSerializer.Serialize(state.Clear(_aeternaRules(),group,experience)));
        }
    }
    private static LocalAeternaProgress ReadAeterna(Db sql,long uid)
    {
        string? raw=AdventureDoc(sql,uid,AeternaDomain);
        try
        {
            var state=raw is null?new LocalAeternaProgress{Fresh=true}
                :JsonSerializer.Deserialize<LocalAeternaProgress>(raw)??throw new InvalidDataException("Empty expedition save");
            if(state.Level==0||state.Experience<0||state.Slots.IsDefault||state.Slots.Length!=4)
                throw new InvalidDataException("Expedition save fields are out of range");
            return state with {Version=Version(uid,raw)};
        }
        catch(JsonException ex){throw new InvalidDataException("Malformed expedition save",ex);}
    }
    private static void SaveAeterna(Db sql,long uid,LocalAeternaProgress before,LocalAeternaProgress after)
    {
        if(Version(uid,AdventureDoc(sql,uid,AeternaDomain))!=before.Version)throw new LocalEntryLeaseException();
        WriteAdventureDoc(sql,uid,AeternaDomain,JsonSerializer.Serialize(after));
    }
}
