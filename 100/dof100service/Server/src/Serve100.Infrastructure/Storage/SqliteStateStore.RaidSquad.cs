using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

// 小队模式精锐编成：账号文档 raid_squad {"Kinds":{"2":[null,{CharacterId,Skills,IsEventApc,EventApcId},…]}}，
// 角色文档 raid_squad_write 记最近一次保存的连接和请求序号。两份文档和原生字段一致，在同一事务里写。
public sealed partial class SqliteStateStore : ILocalRaidSquadStore
{
    private const string RaidSquadDomain="raid_squad",RaidSquadWriteDomain="raid_squad_write";

    public async Task<ImmutableArray<LocalRaidSquad>> ReadRaidSquadsAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return [];
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var squads=ParseSquads(AdventureDocument.Parse(AdventureDoc(sql,AdventureUid(sql,current.Account),RaidSquadDomain)));
            tx.CommitWrite();
            return squads;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidSquadQuery",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed raid squad save",ex);}
    }

    public async Task<ImmutableArray<LocalRaidSquad>?> WriteRaidSquadAsync(LocalAccountSnapshot account,LocalRaidSquad squad,int frame,
        CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return null;
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            if(!AllowsBlackCrowSquad(sql,uid,squad,DateTimeOffset.UtcNow))return null;
            foreach(var member in squad.Members)
                if(member is {IsEventApc:false}
                    &&sql.Value("SELECT count(*) FROM character WHERE id=@p0 AND account_id=@p1",member.CharacterId,uid) is not >0L)return null;
            if(sql.Value("""
                SELECT r.native_id FROM s9a1_roster r JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
                WHERE c.account_id=@p0 AND r.local_id=@p1
                """,uid,(long)current.Selected!.Id) is not long character)return null;
            var doc=AdventureDocument.Parse(AdventureDoc(sql,uid,RaidSquadDomain));
            if(doc["Kinds"] is not JsonObject kinds)doc["Kinds"]=kinds=new JsonObject();
            kinds[squad.Kind.ToString(CultureInfo.InvariantCulture)]=new JsonArray([..squad.Members.Select(member=>
                member is null?null:JsonSerializer.SerializeToNode(member))]);
            WriteAdventureDoc(sql,uid,RaidSquadDomain,doc.ToJsonString());
            sql.Execute("""
                INSERT INTO native_character_doc(character_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
                ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,character,RaidSquadWriteDomain,
                new JsonObject{["Lease"]=current.OwnerGuid.ToString("N"),["Frame"]=frame}.ToJsonString(),DateTimeOffset.UtcNow.ToString("O"));
            var squads=ParseSquads(doc);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return squads;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidSquadSave",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed raid squad save",ex);}
    }

    private static ImmutableArray<LocalRaidSquad> ParseSquads(JsonObject doc)
    {
        if(doc["Kinds"] is not JsonObject kinds)return [];
        var squads=ImmutableArray.CreateBuilder<LocalRaidSquad>();
        foreach(var (key,value) in kinds)
        {
            if(!int.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out int kind)||kind is <1 or >3||value is not JsonArray rows)continue;
            var members=rows.Take(LocalRaidSquad.Slots).Select(row=>row.Deserialize<LocalRaidSquadMember>()).ToList();
            while(members.Count<LocalRaidSquad.Slots)members.Add(null);
            if(members.Any(m=>m is not null&&(m.Skills.IsDefault||m.Skills.Length!=LocalRaidSquad.SkillCount)))
                throw new InvalidDataException("Invalid raid squad skill list");
            squads.Add(new(kind,members.ToImmutableArray()));
        }
        return squads.ToImmutable();
    }
}
