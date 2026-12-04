using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// 阿拉德冒险 / 每周精锐的持久化（local_arad_state / local_weekly_elite）。
// 这两个方法族在源码误删中丢失（快照版本早于它们的引入），此处按 ILocalAdventureGroupStore
// 的接口契约、以及反编译产物 _review/recover/Infrastructure 中的同名实现复原，未改动语义。
public sealed partial class SqliteStateStore
{
    private const string AradSchemaSql="""
        CREATE TABLE IF NOT EXISTS local_arad_state (
            account TEXT PRIMARY KEY,
            state_json TEXT NOT NULL DEFAULT '{}',
            revision INTEGER NOT NULL DEFAULT 0);
        """;

    private const string WeeklyEliteSchemaSql="""
        CREATE TABLE IF NOT EXISTS local_weekly_elite (
            account TEXT NOT NULL,
            group_id INTEGER NOT NULL CHECK(group_id BETWEEN 1 AND 255),
            slots TEXT NOT NULL DEFAULT '-1,-1,-1',
            skills TEXT NOT NULL DEFAULT '',
            revision INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(account,group_id));
        """;

    private static int _aradSchemaReady;
    private static int _weeklyEliteSchemaReady;

    // 同一账号的“整块读-改-写”必须串行，否则并发写会互相整块覆盖。
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> AradGates=new(StringComparer.Ordinal);

    private static SemaphoreSlim AradGate(string account)=>AradGates.GetOrAdd(account,_=>new SemaphoreSlim(1,1));

    private static async Task EnsureAradSchemaAsync(SqliteConnection db,CancellationToken token)
    {
        if(Volatile.Read(ref _aradSchemaReady)!=0)return;
        using var create=db.CreateCommand();
        create.CommandText=AradSchemaSql;
        await create.ExecuteNonQueryAsync(token);
        Volatile.Write(ref _aradSchemaReady,1);
    }

    private static async Task EnsureWeeklyEliteSchemaAsync(SqliteConnection db,CancellationToken token)
    {
        if(Volatile.Read(ref _weeklyEliteSchemaReady)!=0)return;
        using var create=db.CreateCommand();
        create.CommandText=WeeklyEliteSchemaSql;
        await create.ExecuteNonQueryAsync(token);
        // 旧库只有 slots 没有 skills：补列失败说明列已存在，忽略。
        using var alter=db.CreateCommand();
        alter.CommandText="ALTER TABLE local_weekly_elite ADD COLUMN skills TEXT NOT NULL DEFAULT ''";
        try{await alter.ExecuteNonQueryAsync(token);}
        catch(SqliteException){}
        Volatile.Write(ref _weeklyEliteSchemaReady,1);
    }

    // 老存档缺字段时反序列化结果是 default(ImmutableArray<T>)（内部数组为 null），
    // 直接取 .Length / foreach 会 NRE，序列化也会抛异常，所以读写两侧都过同一套归一化。
    private static LocalAradState Normalize(LocalAradState state)=>state with
    {
        AbilityRanks=state.AbilityRanks.IsDefaultOrEmpty?ImmutableArray.Create<ushort>(0,0,0,0):state.AbilityRanks,
        WeeklyConfig=state.WeeklyConfig.IsDefault?ImmutableArray<byte>.Empty:state.WeeklyConfig,
        Mercenaries=state.Mercenaries.IsDefault?ImmutableArray<LocalAradMercenary>.Empty:state.Mercenaries,
        Presets=state.Presets??ImmutableDictionary<int,string>.Empty
    };

    public async Task<LocalAradState> ReadAradAsync(string account,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            await EnsureAradSchemaAsync(db,token);
            using var read=db.CreateCommand();
            read.CommandText="SELECT state_json FROM local_arad_state WHERE account=$a";
            read.Parameters.AddWithValue("$a",account);
            object? value=await read.ExecuteScalarAsync(token);
            if(value is null or DBNull)return LocalAradState.Empty;
            var decoded=JsonSerializer.Deserialize<LocalAradState>((string)value);
            return decoded is null?LocalAradState.Empty:Normalize(decoded);
        }
        // JsonException / InvalidOperationException 也要包成持久化异常，否则会穿透打死连接。
        catch(Exception error) when(error is not OperationCanceledException and not LocalEntryPersistenceException)
        {
            throw new LocalEntryPersistenceException("AradRead",error);
        }
    }

    public async Task<LocalAradState> WriteAradAsync(string account,LocalAradState state,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            await EnsureAradSchemaAsync(db,token);
            using var write=db.CreateCommand();
            write.CommandText="""
                INSERT INTO local_arad_state(account,state_json,revision) VALUES($a,$j,1)
                ON CONFLICT(account) DO UPDATE SET state_json=$j,revision=revision+1
                """;
            var normalized=Normalize(state);
            write.Parameters.AddWithValue("$a",account);
            write.Parameters.AddWithValue("$j",JsonSerializer.Serialize(normalized));
            await write.ExecuteNonQueryAsync(token);
            return normalized;
        }
        catch(Exception error) when(error is not OperationCanceledException and not LocalEntryPersistenceException)
        {
            throw new LocalEntryPersistenceException("AradWrite",error);
        }
    }

    // 按账号串行化的读-改-写；调用方需要“读到的旧值 + 新值”时用 WriteAradAsync 的返回值。
    public async Task<LocalAradState> MutateAradAsync(string account,Func<LocalAradState,LocalAradState> mutate,CancellationToken token)
    {
        var gate=AradGate(account);
        await gate.WaitAsync(token);
        try
        {
            var state=Normalize(mutate(await ReadAradAsync(account,token)));
            return await WriteAradAsync(account,state,token);
        }
        finally{gate.Release();}
    }

    public async Task<ImmutableDictionary<ushort,LocalWeeklyEliteGroup>> ReadWeeklyEliteAsync(string account,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            await EnsureWeeklyEliteSchemaAsync(db,token);
            using var read=db.CreateCommand();
            read.CommandText="SELECT group_id,slots,skills FROM local_weekly_elite WHERE account=$a";
            read.Parameters.AddWithValue("$a",account);
            using var reader=await read.ExecuteReaderAsync(token);
            var builder=ImmutableDictionary.CreateBuilder<ushort,LocalWeeklyEliteGroup>();
            while(await reader.ReadAsync(token))
            {
                ushort group=(ushort)reader.GetInt64(0);
                builder[group]=new LocalWeeklyEliteGroup(ParseSlots(reader.GetString(1)),
                    ParseSkills(reader.IsDBNull(2)?string.Empty:reader.GetString(2)));
            }
            return builder.ToImmutable();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("WeeklyEliteRead",error);}
    }

    public async Task WriteWeeklyEliteAsync(string account,ushort group,LocalWeeklyEliteGroup groupState,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            await EnsureWeeklyEliteSchemaAsync(db,token);
            using var write=db.CreateCommand();
            write.CommandText="""
                INSERT INTO local_weekly_elite(account,group_id,slots,skills,revision) VALUES($a,$g,$s,$k,1)
                ON CONFLICT(account,group_id) DO UPDATE SET slots=$s,skills=$k,revision=revision+1
                """;
            write.Parameters.AddWithValue("$a",account);
            write.Parameters.AddWithValue("$g",(long)group);
            write.Parameters.AddWithValue("$s",string.Join(",",groupState.Slots.Take(3)));
            write.Parameters.AddWithValue("$k",EncodeSkills(groupState.Skills));
            await write.ExecuteNonQueryAsync(token);
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("WeeklyEliteWrite",error);}
    }

    // slots 固定 3 列，缺省 -1（未选）；多余列丢弃。
    private static int[] ParseSlots(string raw)
    {
        int[] slots=[-1,-1,-1];
        string[] parts=raw.Split(',');
        for(int i=0;i<3 && i<parts.Length;i++)
            if(int.TryParse(parts[i],out int parsed))slots[i]=parsed;
        return slots;
    }

    // skills 每个槽位用 '|' 分隔，槽位内技能 id 用 ',' 分隔。
    private static int[][] ParseSkills(string raw)
    {
        int[][] skills=[[],[],[]];
        string[] parts=raw.Split('|');
        for(int i=0;i<3 && i<parts.Length;i++)
        {
            if(parts[i].Length==0)continue;
            skills[i]=parts[i].Split(',')
                .Select(value=>int.TryParse(value,out int parsed)?parsed:0)
                .Where(value=>value>0)
                .ToArray();
        }
        return skills;
    }

    private static string EncodeSkills(int[][] skills)
        =>string.Join("|",skills.Take(3).Select(list=>string.Join(",",
            (list??Array.Empty<int>()).Where(value=>value>0))));

    // 取消代表角色：删掉 (account,job,packed_grow) 一行，再由调用方重新投影。
    public async Task<LocalAdventureGroupState> UnregisterRepresentativeAsync(string account,byte job,byte packedGrow,CancellationToken token)
    {
        try
        {
            using(var db=await OpenAssetsDatabase(token))
            using(var transaction=db.BeginTransaction(deferred:false))
            {
                await ReadOrCreateAdventureAsync(db,transaction,account,token);
                using var delete=db.CreateCommand();delete.Transaction=transaction;
                delete.CommandText="DELETE FROM local_adventure_representatives WHERE account=$a AND job=$j AND packed_grow=$g";
                delete.Parameters.AddWithValue("$a",account);
                delete.Parameters.AddWithValue("$j",(long)job);
                delete.Parameters.AddWithValue("$g",(long)packedGrow);
                await delete.ExecuteNonQueryAsync(token);
                token.ThrowIfCancellationRequested();transaction.Commit();
            }
            return await ReadAdventureGroupAsync(account,token);
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureUnregister",error);}
    }
}
