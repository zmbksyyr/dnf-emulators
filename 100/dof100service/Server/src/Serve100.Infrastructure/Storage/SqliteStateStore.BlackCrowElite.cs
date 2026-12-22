using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalBlackCrowEliteStore
{
    private const string EliteDeploymentDomain="s9a1_black_crow_elite";
    private sealed record EliteDeployment(long Day,HashSet<long> Members);

    private static EliteDeployment BlackCrowDeployment(Db sql,long uid,DateTimeOffset now)
    {
        long day=LocalOculusEntryRules.Periods(now).Day;
        if(AdventureDoc(sql,uid,EliteDeploymentDomain) is not {} json)return new(day,[]);
        if(JsonSerializer.Deserialize<EliteDeployment>(json) is not {Members:not null} saved)
            throw new InvalidDataException("Invalid elite deployment");
        return saved.Day<day?new(day,[]):saved;
    }

    // C1718 在保存编成的事务中检查，0 号是玩家，事件 APC、第三套编成不受精锐出战影响。
    private static bool AllowsBlackCrowSquad(Db sql,long uid,LocalRaidSquad squad,DateTimeOffset now)
    {
        if(squad.Kind is not (1 or 2))return true;
        var ids=squad.Members.Skip(1).OfType<LocalRaidSquadMember>().Where(m=>!m.IsEventApc).Select(m=>m.CharacterId).ToArray();
        if(ids.Length==0)return true;
        if(ids.Distinct().Count()!=ids.Length||squad.Kind==1&&BlackCrowDeployment(sql,uid,now).Members.Overlaps(ids))return false;
        var saved=ParseSquads(AdventureDocument.Parse(AdventureDoc(sql,uid,RaidSquadDomain)));
        return !saved.Where(s=>s.Kind==3-squad.Kind).SelectMany(s=>s.Members.Skip(1))
            .Any(m=>m is {IsEventApc:false}&&ids.Contains(m.CharacterId));
    }

    // 入场不绑定。只有实际加载完成的这次 527 挑战，将已投影且仍与原生编成相符的精锐绑定至下一服务日。
    public async Task<bool> RecordBlackCrowDeploymentAsync(LocalAccountSnapshot account,LocalBlackCrowEliteTeam team,
        Guid challenge,DateTimeOffset now,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            if(challenge==Guid.Empty||team.Members.Length is <1 or >3||team.Owner!=current.Selected?.Id)return false;
            var assets=await ReadAssets(db,tx,current,token);
            if(!assets.Receipts.Values.Any(r=>r.Key.StartsWith("crow-entry:",StringComparison.Ordinal)
                &&r.Key.EndsWith($":{challenge:N}",StringComparison.Ordinal)&&r.Input=="mode=5"&&r.Result=="admitted"))return false;
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            var saved=ParseSquads(AdventureDocument.Parse(AdventureDoc(sql,uid,RaidSquadDomain)))
                .SingleOrDefault(s=>s.Kind==LocalBlackCrowEliteTeam.Group);
            if(saved is null)return false;
            var deployment=BlackCrowDeployment(sql,uid,now);
            bool changed=false;
            foreach(var member in team.Members)
            {
                if(member.Slot>=3||team.Resolve(current,member) is null
                    ||saved.Members[member.Slot+1] is not {IsEventApc:false} slot||slot.CharacterId!=member.NativeId
                    ||sql.Value("""
                        SELECT r.native_id FROM s9a1_roster r JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
                        WHERE c.account_id=@p0 AND r.local_id=@p1
                        """,uid,(long)member.LocalId) is not long id||id!=member.NativeId)return false;
                changed|=deployment.Members.Add(id);
            }
            if(changed)WriteAdventureDoc(sql,uid,EliteDeploymentDomain,JsonSerializer.Serialize(deployment));
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BlackCrowDeployment",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed elite deployment",ex);}
    }
}
