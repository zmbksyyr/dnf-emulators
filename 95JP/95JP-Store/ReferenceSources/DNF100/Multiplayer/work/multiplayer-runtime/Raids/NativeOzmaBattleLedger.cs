using System.Text.Json;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativeOzmaBossRun(Guid Raid,Guid BattleId,Guid Source,byte Phase,int Dungeon,int Maze,int EntranceMap,int BossMap,
    ushort[] Squad,NativeOzmaBossActor[] BossTargets,int RouteGeneration);
internal sealed record NativeOzmaPhaseClear(Guid Raid,Guid Source,byte Phase,int Dungeon,int BossMap,byte Chaos,Guid? ReliefSource=null);
internal sealed record NativeOzmaFinalClear(NativeOzmaPhaseClear Clear,NativeTradeSelection[] Eligible);
internal sealed record NativeOzmaRelief(Guid Source,DateTimeOffset OpenedAt,DateTimeOffset ShieldReturnsAt,
    DateTimeOffset GuardAt,DateTimeOffset ReopensAt)
{
    internal bool AllowsDefeat(DateTimeOffset now)=>now>=OpenedAt&&now<ShieldReturnsAt;
}

// The raid combat owner calls this after its native dungeon admission/clear
// barriers. Native C16 and client damage reports do not call this API.
internal sealed class NativeOzmaBattleLedger(Func<string,CancellationToken,Task<string>> execute,OzmaRaidDefinition definition)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    internal Task Initialize(CancellationToken token)=>execute("""
        BEGIN READ WRITE;
        SELECT pg_advisory_xact_lock(100100,80);
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_boss_runs(
            source uuid PRIMARY KEY, raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
            phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2), dungeon integer NOT NULL, boss_map integer NOT NULL,
            admitted_at timestamptz NOT NULL, declaration jsonb NOT NULL, retired_at timestamptz);
        ALTER TABLE dnf100_raid_entry.ozma_boss_runs ADD COLUMN IF NOT EXISTS retired_at timestamptz;
        ALTER TABLE dnf100_raid_entry.ozma_boss_runs ADD COLUMN IF NOT EXISTS route_generation integer NOT NULL DEFAULT 0;
        ALTER TABLE dnf100_raid_entry.ozma_boss_runs ADD COLUMN IF NOT EXISTS area_buff_cleared_at timestamptz;
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_route_clears(
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance), phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2),
            dungeon integer NOT NULL, route_generation integer NOT NULL DEFAULT 0,
            source uuid NOT NULL UNIQUE REFERENCES dnf100_raid_entry.ozma_boss_runs(source),
            cleared_at timestamptz NOT NULL, PRIMARY KEY(raid,phase,route_generation,dungeon));
        ALTER TABLE dnf100_raid_entry.ozma_route_clears ADD COLUMN IF NOT EXISTS route_generation integer NOT NULL DEFAULT 0;
        DO $migration$
        BEGIN
            IF EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='dnf100_raid_entry.ozma_route_clears'::regclass
                        AND conname='ozma_route_clears_pkey' AND cardinality(conkey)=3) THEN
                ALTER TABLE dnf100_raid_entry.ozma_route_clears DROP CONSTRAINT ozma_route_clears_pkey;
                ALTER TABLE dnf100_raid_entry.ozma_route_clears ADD PRIMARY KEY(raid,phase,route_generation,dungeon);
            END IF;
        END;
        $migration$;
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_route_resets(
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
            route_generation integer NOT NULL CHECK(route_generation>0), source uuid NOT NULL UNIQUE,
            reset_at timestamptz NOT NULL, PRIMARY KEY(raid,route_generation));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_khazan_relief(
            source uuid PRIMARY KEY REFERENCES dnf100_raid_entry.ozma_boss_runs(source),
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
            route_generation integer NOT NULL CHECK(route_generation>=0), opened_at timestamptz NOT NULL);
        CREATE INDEX IF NOT EXISTS ozma_relief_route ON dnf100_raid_entry.ozma_khazan_relief(raid,route_generation,opened_at DESC);
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_phase_clears(
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance), phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2),
            source uuid NOT NULL UNIQUE REFERENCES dnf100_raid_entry.ozma_boss_runs(source), cleared_at timestamptz NOT NULL,
            chaos smallint NOT NULL CHECK(chaos BETWEEN 0 AND 3), auction_seats jsonb NOT NULL, receipt jsonb NOT NULL,
            PRIMARY KEY(raid,phase));
        ALTER TABLE dnf100_raid_entry.ozma_phase_clears ADD COLUMN IF NOT EXISTS reward_seats jsonb;
        ALTER TABLE dnf100_raid_entry.ozma_phase_clears ADD COLUMN IF NOT EXISTS reward_prizes jsonb;
        UPDATE dnf100_raid_entry.ozma_phase_clears SET reward_seats=auction_seats WHERE phase=2 AND reward_seats IS NULL;
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_reward_claims(
          raid uuid NOT NULL, phase smallint NOT NULL, actor integer NOT NULL,
          result jsonb NOT NULL, PRIMARY KEY(raid,phase,actor),
          FOREIGN KEY(raid,phase) REFERENCES dnf100_raid_entry.ozma_phase_clears(raid,phase));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_support_clears(
            source uuid PRIMARY KEY REFERENCES dnf100_raid_entry.ozma_boss_runs(source),
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
            dungeon integer NOT NULL, cleared_at timestamptz NOT NULL);
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_chaos_clears(
            source uuid PRIMARY KEY REFERENCES dnf100_raid_entry.ozma_boss_runs(source),
            raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
            generation integer NOT NULL, dungeon integer NOT NULL, cleared_at timestamptz NOT NULL,
            revoked_at timestamptz);
        CREATE UNIQUE INDEX IF NOT EXISTS ozma_active_chaos_route ON dnf100_raid_entry.ozma_chaos_clears(raid,generation,dungeon)
            WHERE revoked_at IS NULL;
        COMMIT;
        """,token);

    internal async Task<bool> BeginSecondPhase(Guid raid,Guid battleId,CancellationToken token)=>
        await StartSecondPhase(raid,battleId,token) is not null;

    internal async Task<DateTimeOffset?> StartSecondPhase(Guid raid,Guid battleId,CancellationToken token)
    {
        if(raid==Guid.Empty||battleId==Guid.Empty)return null;
        string result=await Transaction("begin_ozma_phase","jsonb",$$"""
            DECLARE moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.admissions WHERE instance='{{raid:D}}'
                   AND (receipt->>'channel')::int=76 AND (receipt->>'template')::int={{definition.Fee.ItemId}}
                   AND receipt->'battle'->>'id'='{{battleId:D}}')
                 OR NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid='{{raid:D}}' AND phase=1)
              THEN RETURN NULL; END IF;
              INSERT INTO dnf100_raid_entry.ozma_phase_starts VALUES('{{raid:D}}',2,clock_timestamp()) ON CONFLICT DO NOTHING;
              SELECT started_at INTO moment FROM dnf100_raid_entry.ozma_phase_starts WHERE raid='{{raid:D}}' AND phase=2;
              RETURN to_jsonb(moment);
            END;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<DateTimeOffset>(result,Json);
    }

    // Only the active battle owner can supply the authored reset event.
    // Replaying the event returns its original generation without changing the current one.
    internal async Task<int?> ResetFirstPhaseRoute(Guid raid,Guid battleId,Guid source,int expectedGeneration,int stackCount,
        CancellationToken token)
    {
        var stage=definition.Phases[0];
        if(raid==Guid.Empty||battleId==Guid.Empty||source==Guid.Empty||expectedGeneration is <0 or int.MaxValue||
           stage.RouteResetStackCount!=stackCount)return null;
        int next=expectedGeneration+1;
        string result=await Transaction("reset_ozma_route","integer",$$"""
            DECLARE existing dnf100_raid_entry.ozma_route_resets%rowtype; started timestamptz; current_time_utc timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.admissions WHERE instance='{{raid:D}}'
                   AND (receipt->>'channel')::int=76 AND (receipt->>'template')::int={{definition.Fee.ItemId}}
                   AND receipt->'battle'->>'id'='{{battleId:D}}') THEN RETURN NULL; END IF;
              SELECT * INTO existing FROM dnf100_raid_entry.ozma_route_resets WHERE source='{{source:D}}';
              IF FOUND THEN
                IF existing.raid='{{raid:D}}' AND existing.route_generation={{next}} THEN RETURN existing.route_generation; END IF;
                RETURN NULL;
              END IF;
              IF {{CurrentRouteGeneration($"'{raid:D}'")}}<>{{expectedGeneration}} OR
                   EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid='{{raid:D}}' AND phase=1) THEN RETURN NULL; END IF;
              SELECT started_at INTO started FROM dnf100_raid_entry.ozma_phase_starts WHERE raid='{{raid:D}}' AND phase=1;
              IF NOT FOUND THEN RETURN NULL; END IF;
              current_time_utc:=clock_timestamp();
              IF current_time_utc>=started+make_interval(secs=>{{stage.Seconds}}) THEN RETURN NULL; END IF;
              INSERT INTO dnf100_raid_entry.ozma_route_resets(raid,route_generation,source,reset_at)
                VALUES('{{raid:D}}',{{next}},'{{source:D}}',current_time_utc);
              RETURN {{next}};
            END;
            """,token);
        return int.TryParse(result,out int applied)?applied:null;
    }

    // Only the raid's native battle owner supplies the room projections here.
    // Selection requests cannot supply a maze, boss roster, or death receipt.
    internal NativeOzmaBossRun? IdentifyLoadedBoss(Guid raid,Guid battleId,Guid source,byte phase,int dungeon,int maze,
        NativeDungeonRoom entrance,NativeDungeonRoom boss,IReadOnlyList<ushort> squad,int routeGeneration=0)
    {
        var layout=RouteMaze(phase,dungeon,maze);
        if(layout is null||!layout.MatchesEntrance(entrance)||layout.MatchLoadedBoss(boss) is not {} targets)
            return null;
        return new(raid,battleId,source,phase,dungeon,maze,(int)entrance.Map,(int)boss.Map,squad.ToArray(),targets,routeGeneration);
    }

    internal async Task<bool> BindLoadedBossRun(NativeOzmaBossRun run,CancellationToken token,ushort[]? currentRoomActors=null)
    {
        var phase=Phase(run.Phase);
        if(run.Source==Guid.Empty||run.Raid==Guid.Empty||run.BattleId==Guid.Empty||phase is null||run.RouteGeneration<0||
           run.Phase!=1&&run.RouteGeneration!=0||
           run.Squad.Length is <1 or >4||run.Squad.Any(actor=>actor==0)||run.Squad.Distinct().Count()!=run.Squad.Length)return false;
        if(currentRoomActors is not null&&!run.Squad.Order().SequenceEqual(currentRoomActors.Order()))return false;
        string squadGroup=currentRoomActors is null?"GROUP BY seat->'squad'":"";
        var layout=RouteMaze(run.Phase,run.Dungeon,run.Maze);
        if(layout is null||!layout.StartMaps.Contains(run.EntranceMap)||!layout.BossMaps.Contains(run.BossMap)||
           !layout.MatchesTargets(run.BossTargets))return false;
        var declaration=SqlJson(run with{Squad=run.Squad.Order().ToArray(),BossTargets=run.BossTargets.OrderBy(actor=>actor.Id).ToArray()});
        var prerequisites=phase.ClearPrerequisites.GetValueOrDefault(run.Dungeon,
            phase.OpenAfterClears.GetValueOrDefault(run.Dungeon,[]));
        string requireClears=prerequisites.IsEmpty?"":$$"""
            IF (SELECT count(*) FROM dnf100_raid_entry.ozma_route_clears
                WHERE raid='{{run.Raid:D}}' AND phase={{run.Phase}} AND route_generation={{run.RouteGeneration}}
                  AND dungeon IN ({{string.Join(',',prerequisites)}}))<> {{prerequisites.Length}}
            THEN RETURN false; END IF;
            """;
        string checkRelief=run.Phase==1&&run.Dungeon==definition.Khazan.ReliefDungeon?$$"""
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_khazan_relief WHERE raid='{{run.Raid:D}}' AND
                  route_generation={{run.RouteGeneration}} AND current_time_utc<opened_at+make_interval(secs=>{{definition.Khazan.ReopenSeconds}}))
              THEN RETURN false; END IF;
            """:"";
        string result=await Transaction("bind_ozma_boss_run","boolean",$$"""
            DECLARE paid jsonb; prior dnf100_raid_entry.ozma_boss_runs%rowtype; ready_at timestamptz; current_time_utc timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              IF {{run.Phase}}=1 AND {{CurrentRouteGeneration($"'{run.Raid:D}'")}}<>{{run.RouteGeneration}} THEN RETURN false; END IF;
              SELECT * INTO prior FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{run.Source:D}}';
              IF FOUND THEN RETURN prior.retired_at IS NULL AND
                  (prior.declaration||jsonb_build_object('routeGeneration',prior.route_generation))={{declaration}}; END IF;
              SELECT receipt INTO paid FROM dnf100_raid_entry.admissions WHERE instance='{{run.Raid:D}}';
              IF NOT FOUND OR (paid->>'channel')::int<>76 OR (paid->>'template')::int<>{{definition.Fee.ItemId}}
                 OR paid->'battle'->>'id' IS DISTINCT FROM '{{run.BattleId:D}}' THEN RETURN false; END IF;
              IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(paid->'battle'->'seats') AS roster(seat)
                   WHERE ({{declaration}}->'squad') @> jsonb_build_array(seat->'actor')
                   {{squadGroup}} HAVING count(*)=jsonb_array_length({{declaration}}->'squad'))
                OR EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid='{{run.Raid:D}}' AND phase={{run.Phase}})
                OR EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_route_clears WHERE raid='{{run.Raid:D}}' AND phase={{run.Phase}}
                          AND route_generation={{run.RouteGeneration}} AND dungeon={{run.Dungeon}})
                OR ({{run.Phase}}=1 AND EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_chaos_clears
                    WHERE raid='{{run.Raid:D}}' AND generation={{run.RouteGeneration}} AND dungeon={{run.Dungeon}} AND revoked_at IS NULL))
              THEN RETURN false; END IF;
              {{requireClears}}
              SELECT started_at INTO ready_at FROM dnf100_raid_entry.ozma_phase_starts WHERE raid='{{run.Raid:D}}' AND phase={{run.Phase}};
              IF NOT FOUND THEN RETURN false; END IF;
              current_time_utc:=clock_timestamp();
              IF current_time_utc>=ready_at+make_interval(secs=>{{phase.Seconds}}) THEN RETURN false; END IF;
              {{checkRelief}}
              INSERT INTO dnf100_raid_entry.ozma_boss_runs(source,raid,phase,dungeon,boss_map,admitted_at,declaration,route_generation)
                VALUES('{{run.Source:D}}','{{run.Raid:D}}',{{run.Phase}},
                {{run.Dungeon}},{{run.BossMap}},current_time_utc,{{declaration}},{{run.RouteGeneration}});
              RETURN true;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<NativeOzmaRelief?> ConfirmReliefClear(Guid raid,Guid source,int bossMap,
        IReadOnlyList<NativeOzmaBossActor> defeated,CancellationToken token)
    {
        if(!ValidDefeat(raid,source,bossMap,defeated))return null;
        var rules=definition.Khazan;
        string targets=SqlJson(defeated.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_khazan_relief","jsonb",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; window_at timestamptz; started timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{source:D}}' AND raid='{{raid:D}}'
                AND phase=1 AND dungeon={{rules.ReliefDungeon}} AND boss_map={{bossMap}} AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} OR
                 {{CurrentRouteGeneration("bound.raid")}}<>bound.route_generation THEN RETURN NULL; END IF;
              SELECT opened_at INTO window_at FROM dnf100_raid_entry.ozma_khazan_relief WHERE source=bound.source;
              IF NOT FOUND THEN
                IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=1) THEN RETURN NULL; END IF;
                SELECT started_at INTO started FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=1;
                IF NOT FOUND THEN RETURN NULL; END IF;
                window_at:=clock_timestamp();
                IF window_at>=started+make_interval(secs=>{{definition.Phases[0].Seconds}}) OR EXISTS(
                    SELECT 1 FROM dnf100_raid_entry.ozma_khazan_relief WHERE raid=bound.raid AND route_generation=bound.route_generation
                      AND window_at<opened_at+make_interval(secs=>{{rules.ReopenSeconds}})) THEN RETURN NULL; END IF;
                INSERT INTO dnf100_raid_entry.ozma_khazan_relief VALUES(bound.source,bound.raid,bound.route_generation,window_at);
              END IF;
              RETURN jsonb_build_object('source',bound.source,'openedAt',window_at,
                'shieldReturnsAt',window_at+make_interval(secs=>{{rules.ReliefSeconds}}),
                'guardAt',window_at+make_interval(secs=>{{rules.VerifiedGuardSeconds}}),
                'reopensAt',window_at+make_interval(secs=>{{rules.ReopenSeconds}}));
            END;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<NativeOzmaRelief>(result,Json);
    }

    internal async Task<DateTimeOffset?> ConfirmAreaBuff(NativeOzmaBossRun run,OzmaAreaBuff buff,CancellationToken token)
    {
        if(run.Phase!=1||run.Dungeon!=buff.Dungeon||!ValidDefeat(run.Raid,run.Source,run.BossMap,run.BossTargets))return null;
        string targets=SqlJson(run.BossTargets.OrderBy(actor=>actor.Id).ToArray());
        string stamp=await Transaction("clear_ozma_area_buff","timestamptz",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{run.Source:D}}' AND raid='{{run.Raid:D}}'
                AND boss_map={{run.BossMap}} AND dungeon={{buff.Dungeon}} AND phase=1 AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}}
                OR {{CurrentRouteGeneration("bound.raid")}}<>bound.route_generation THEN RETURN NULL; END IF;
              IF bound.area_buff_cleared_at IS NOT NULL THEN RETURN bound.area_buff_cleared_at; END IF;
              moment:=clock_timestamp();
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=1
                  AND moment<started_at+make_interval(secs=>{{definition.Phases[0].Seconds}}))
                OR EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=1)
                OR EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_boss_runs WHERE raid=bound.raid AND phase=1
                  AND dungeon=bound.dungeon AND route_generation=bound.route_generation
                  AND area_buff_cleared_at>moment-make_interval(secs=>{{buff.Reopen.Seconds}})) THEN RETURN NULL; END IF;
              UPDATE dnf100_raid_entry.ozma_boss_runs SET area_buff_cleared_at=moment WHERE source=bound.source;
              RETURN moment;
            END;
            """,token);
        return DateTimeOffset.TryParse(stamp.Trim(),System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal,out var value)?value:null;
    }

    internal async Task<bool> ConfirmRouteClear(Guid raid,Guid source,int bossMap,IReadOnlyList<NativeOzmaBossActor> defeated,
        CancellationToken token)
    {
        if(!ValidDefeat(raid,source,bossMap,defeated))return false;
        var firstPhase=definition.Phases[0];
        int[] supportingDungeons=firstPhase.ClearPrerequisites.Keys.Except(firstPhase.CompletionDungeons).Order().ToArray();
        if(supportingDungeons.Length==0)return false;
        string targets=SqlJson(defeated.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_route_dungeon","boolean",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; prior uuid; started timestamptz; moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{source:D}}' AND raid='{{raid:D}}'
                AND phase=1 AND boss_map={{bossMap}} AND retired_at IS NULL AND dungeon IN ({{string.Join(',',supportingDungeons)}});
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} THEN RETURN false; END IF;
              IF {{CurrentRouteGeneration("bound.raid")}}<>bound.route_generation THEN RETURN false; END IF;
              SELECT source INTO prior FROM dnf100_raid_entry.ozma_route_clears WHERE raid=bound.raid AND phase=1 AND
                  dungeon=bound.dungeon AND route_generation=bound.route_generation;
              IF FOUND THEN RETURN prior=bound.source; END IF;
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=1) THEN RETURN false; END IF;
              SELECT started_at INTO started FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=1;
              IF NOT FOUND THEN RETURN false; END IF;
              moment:=clock_timestamp();
              IF moment>=started+make_interval(secs=>{{firstPhase.Seconds}}) THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.ozma_route_clears(raid,phase,dungeon,source,cleared_at,route_generation)
                VALUES(bound.raid,1,bound.dungeon,bound.source,moment,bound.route_generation);
              RETURN true;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<bool> RetireBossRun(Guid raid,Guid source,CancellationToken token)
    {
        if(raid==Guid.Empty||source==Guid.Empty)return false;
        string result=await Transaction("retire_ozma_boss_run","boolean",$$"""
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              UPDATE dnf100_raid_entry.ozma_boss_runs SET retired_at=coalesce(retired_at,clock_timestamp())
                WHERE source='{{source:D}}' AND raid='{{raid:D}}' AND area_buff_cleared_at IS NULL AND NOT EXISTS(
                  SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE source='{{source:D}}') AND NOT EXISTS(
                  SELECT 1 FROM dnf100_raid_entry.ozma_route_clears WHERE source='{{source:D}}') AND NOT EXISTS(
                  SELECT 1 FROM dnf100_raid_entry.ozma_khazan_relief WHERE source='{{source:D}}') AND NOT EXISTS(
                  SELECT 1 FROM dnf100_raid_entry.ozma_support_clears WHERE source='{{source:D}}') AND NOT EXISTS(
                  SELECT 1 FROM dnf100_raid_entry.ozma_chaos_clears WHERE source='{{source:D}}');
              RETURN FOUND;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<bool> ConfirmChaosSwitch(NativeOzmaBossRun run,CancellationToken token)
    {
        if(run.Phase!=1||!IsChaosSwitch(run.Dungeon)||!ValidDefeat(run.Raid,run.Source,run.BossMap,run.BossTargets))return false;
        string targets=SqlJson(run.BossTargets.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_chaos_switch","boolean",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; prior uuid; moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{run.Source:D}}'
                AND raid='{{run.Raid:D}}' AND phase=1 AND dungeon={{run.Dungeon}} AND boss_map={{run.BossMap}}
                AND route_generation={{run.RouteGeneration}} AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} OR
                 {{CurrentRouteGeneration("bound.raid")}}<>bound.route_generation THEN RETURN false; END IF;
              SELECT source INTO prior FROM dnf100_raid_entry.ozma_chaos_clears WHERE raid=bound.raid
                AND generation=bound.route_generation AND dungeon=bound.dungeon AND revoked_at IS NULL;
              IF FOUND THEN RETURN prior=bound.source; END IF;
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=1) OR
                 EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_chaos_clears WHERE source=bound.source) THEN RETURN false; END IF;
              moment:=clock_timestamp();
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=1
                AND moment<started_at+make_interval(secs=>{{definition.Phases[0].Seconds}})) THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.ozma_chaos_clears(raid,generation,dungeon,source,cleared_at)
                VALUES(bound.raid,bound.route_generation,bound.dungeon,bound.source,moment);
              RETURN true;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<bool> RevokeChaosSwitch(Guid raid,Guid source,CancellationToken token)
    {
        if(raid==Guid.Empty||source==Guid.Empty)return false;
        string result=await Transaction("revoke_ozma_chaos_switch","boolean",$$"""
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid='{{raid:D}}' AND phase=1) THEN RETURN false; END IF;
              UPDATE dnf100_raid_entry.ozma_chaos_clears SET revoked_at=coalesce(revoked_at,clock_timestamp())
                WHERE source='{{source:D}}' AND raid='{{raid:D}}' AND generation={{CurrentRouteGeneration($"'{raid:D}'")}};
              RETURN FOUND;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<bool> ConfirmSecondPhaseSupport(NativeOzmaBossRun run,CancellationToken token)
    {
        if(run.Phase!=2||!IsSecondSupport(run.Dungeon)||!ValidDefeat(run.Raid,run.Source,run.BossMap,run.BossTargets))return false;
        string targets=SqlJson(run.BossTargets.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_second_support","boolean",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{run.Source:D}}'
                AND raid='{{run.Raid:D}}' AND phase=2 AND dungeon={{run.Dungeon}} AND boss_map={{run.BossMap}} AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} THEN RETURN false; END IF;
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_support_clears WHERE source=bound.source) THEN RETURN true; END IF;
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=2) OR
                (bound.dungeon={{definition.Throne.Health.AstarosDungeon}} AND EXISTS(
                    SELECT 1 FROM dnf100_raid_entry.ozma_support_clears WHERE raid=bound.raid AND dungeon=bound.dungeon))
              THEN RETURN false; END IF;
              moment:=clock_timestamp();
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=2
                  AND moment<started_at+make_interval(secs=>{{definition.Phases[1].Seconds}})) THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.ozma_support_clears VALUES(bound.source,bound.raid,bound.dungeon,moment);
              RETURN true;
            END;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<NativeOzmaFinalClear?> ConfirmFinalBossClear(NativeOzmaBossRun run,IReadOnlyList<Guid> thrones,CancellationToken token)
    {
        var phase=definition.Phases[1];
        if(run.Phase!=2||!phase.CompletionDungeons.Contains(run.Dungeon)||!ValidDefeat(run.Raid,run.Source,run.BossMap,run.BossTargets)||
           thrones.Count<1||thrones.Count>phase.CompletionDungeons.Length||!thrones.Contains(run.Source)||
           thrones.Any(source=>source==Guid.Empty)||thrones.Distinct().Count()!=thrones.Count)return null;
        string sources=SqlJson(thrones);
        string targets=SqlJson(run.BossTargets.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_final_phase","jsonb",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; prior dnf100_raid_entry.ozma_phase_clears%rowtype;
              grade smallint; paid jsonb; seats jsonb; moment timestamptz; payload jsonb;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{run.Source:D}}'
                AND raid='{{run.Raid:D}}' AND phase=2 AND dungeon={{run.Dungeon}} AND boss_map={{run.BossMap}} AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} THEN RETURN NULL; END IF;
              SELECT * INTO prior FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=2;
              IF FOUND THEN
                IF prior.source<>bound.source THEN RETURN NULL; END IF;
                RETURN jsonb_build_object('clear',prior.receipt,'eligible',prior.auction_seats);
              END IF;
              SELECT chaos INTO grade FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=1;
              IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_support_clears
                  WHERE raid=bound.raid AND dungeon={{definition.Throne.Health.AstarosDungeon}}) THEN RETURN NULL; END IF;
              moment:=clock_timestamp();
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=2
                  AND moment<started_at+make_interval(secs=>{{phase.Seconds}})) THEN RETURN NULL; END IF;
              IF (SELECT count(DISTINCT dungeon) FROM dnf100_raid_entry.ozma_boss_runs
                    WHERE raid=bound.raid AND phase=2 AND retired_at IS NULL
                      AND dungeon IN ({{string.Join(',',phase.CompletionDungeons)}}) AND {{sources}} ? source::text)
                  <>jsonb_array_length({{sources}}) THEN RETURN NULL; END IF;

              SELECT receipt INTO paid FROM dnf100_raid_entry.admissions WHERE instance=bound.raid;
              WITH credited AS (
                SELECT r.source,r.declaration FROM dnf100_raid_entry.ozma_boss_runs r
                  JOIN dnf100_raid_entry.ozma_support_clears c USING(source) WHERE c.raid=bound.raid
                UNION ALL
                SELECT r.source,r.declaration FROM dnf100_raid_entry.ozma_boss_runs r
                  WHERE r.raid=bound.raid AND {{sources}} ? r.source::text
              ), actors AS (
                SELECT participant.actor::int AS id FROM credited c
                  CROSS JOIN LATERAL jsonb_array_elements_text(c.declaration->'squad') AS participant(actor)
                  GROUP BY participant.actor HAVING count(DISTINCT c.source)>={{phase.MinimumClears}}
              )
              SELECT coalesce(jsonb_agg(roster.seat ORDER BY (roster.seat->>'account')::bigint),'[]'::jsonb)
                INTO seats FROM jsonb_array_elements(paid->'roster') AS roster(seat)
                JOIN actors ON actors.id=(roster.seat->>'actor')::int;
              payload:=jsonb_build_object('raid',bound.raid,'source',bound.source,'phase',2,'dungeon',bound.dungeon,
                'bossMap',bound.boss_map,'chaos',grade);
              INSERT INTO dnf100_raid_entry.ozma_phase_clears(raid,phase,source,cleared_at,chaos,auction_seats,receipt,reward_seats)
              VALUES(bound.raid,2,bound.source,moment,grade,seats,payload,seats);
              RETURN jsonb_build_object('clear',payload,'eligible',seats);
            END;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<NativeOzmaFinalClear>(result,Json);
    }

    // The first-phase grade is reused by the final clear and auction.
    internal async Task<NativeOzmaPhaseClear?> ConfirmBossClear(Guid raid,Guid source,int bossMap,
        IReadOnlyList<NativeOzmaBossActor> defeated,CancellationToken token)
    {
        if(!ValidDefeat(raid,source,bossMap,defeated))return null;
        string targets=SqlJson(defeated.OrderBy(actor=>actor.Id).ToArray());
        string result=await Transaction("clear_ozma_phase","jsonb",$$"""
            DECLARE bound dnf100_raid_entry.ozma_boss_runs%rowtype; before dnf100_raid_entry.ozma_phase_clears%rowtype;
              started timestamptz; moment timestamptz; payload jsonb; relief uuid; grade smallint; seats jsonb;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,80);
              SELECT * INTO bound FROM dnf100_raid_entry.ozma_boss_runs WHERE source='{{source:D}}' AND raid='{{raid:D}}'
                AND phase=1 AND boss_map={{bossMap}} AND retired_at IS NULL;
              IF NOT FOUND OR bound.declaration->'bossTargets' IS DISTINCT FROM {{targets}} THEN RETURN NULL; END IF;
              IF {{CurrentRouteGeneration("bound.raid")}}<>bound.route_generation OR
                 bound.dungeon NOT IN ({{string.Join(',',definition.Phases[0].CompletionDungeons)}}) THEN RETURN NULL; END IF;
              SELECT * INTO before FROM dnf100_raid_entry.ozma_phase_clears WHERE raid=bound.raid AND phase=bound.phase;
              IF FOUND THEN
                IF before.source<>bound.source THEN RETURN NULL; END IF;
                RETURN before.receipt;
              END IF;
              SELECT started_at INTO started FROM dnf100_raid_entry.ozma_phase_starts WHERE raid=bound.raid AND phase=bound.phase;
              IF NOT FOUND THEN RETURN NULL; END IF;
              moment:=clock_timestamp();
              IF moment>=started+make_interval(secs=>{{definition.Phases[0].Seconds}}) THEN RETURN NULL; END IF;
              SELECT source INTO relief FROM dnf100_raid_entry.ozma_khazan_relief WHERE raid=bound.raid AND route_generation=bound.route_generation
                  AND opened_at<=moment AND moment<opened_at+make_interval(secs=>{{definition.Khazan.ReliefSeconds}})
                  ORDER BY opened_at DESC LIMIT 1;
              IF NOT FOUND THEN RETURN NULL; END IF;
              SELECT count(*) INTO grade FROM dnf100_raid_entry.ozma_chaos_clears
                WHERE raid=bound.raid AND generation=bound.route_generation AND revoked_at IS NULL
                  AND dungeon IN ({{string.Join(',',definition.ChaosRoutes.Select(route=>route.Switch))}});
              WITH sources AS (
                SELECT source FROM dnf100_raid_entry.ozma_route_clears WHERE raid=bound.raid AND phase=1 AND route_generation=bound.route_generation
                UNION SELECT source FROM dnf100_raid_entry.ozma_khazan_relief WHERE raid=bound.raid AND route_generation=bound.route_generation
                UNION SELECT source FROM dnf100_raid_entry.ozma_chaos_clears WHERE raid=bound.raid AND generation=bound.route_generation AND revoked_at IS NULL
                UNION SELECT bound.source
              ), actors AS (
                SELECT participant.actor::int AS id FROM sources s JOIN dnf100_raid_entry.ozma_boss_runs r USING(source)
                  CROSS JOIN LATERAL jsonb_array_elements_text(r.declaration->'squad') AS participant(actor)
                  WHERE r.raid=bound.raid AND r.phase=1 AND r.route_generation=bound.route_generation
                  GROUP BY participant.actor HAVING count(DISTINCT r.source)>={{definition.Phases[0].MinimumClears}}
              )
              SELECT coalesce(jsonb_agg(roster.seat ORDER BY (roster.seat->>'account')::bigint),'[]'::jsonb)
                INTO seats FROM dnf100_raid_entry.admissions a
                CROSS JOIN LATERAL jsonb_array_elements(a.receipt->'roster') AS roster(seat)
                JOIN actors ON actors.id=(roster.seat->>'actor')::int WHERE a.instance=bound.raid;
              payload:=jsonb_build_object('raid',bound.raid,'source',bound.source,'phase',bound.phase,'dungeon',bound.dungeon,
                'bossMap',bound.boss_map,'chaos',grade,'reliefSource',relief);
              INSERT INTO dnf100_raid_entry.ozma_phase_clears(raid,phase,source,cleared_at,chaos,auction_seats,receipt,reward_seats)
              VALUES(bound.raid,bound.phase,bound.source,moment,grade,'[]'::jsonb,payload,seats);
              RETURN payload;
            END;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<NativeOzmaPhaseClear>(result,Json);
    }

    private OzmaRaidPhase? Phase(byte number)=>number>0&&number<=definition.Phases.Length?definition.Phases[number-1]:null;
    private static string CurrentRouteGeneration(string raidExpression)=>
        $"(SELECT coalesce(max(route_generation),0) FROM dnf100_raid_entry.ozma_route_resets WHERE raid={raidExpression})";

    private static bool ValidDefeat(Guid raid,Guid source,int bossMap,IReadOnlyList<NativeOzmaBossActor> defeated)=>
        raid!=Guid.Empty&&source!=Guid.Empty&&bossMap>0&&defeated.Count is >=1 and <=byte.MaxValue&&
        defeated.All(actor=>actor.Id is not (0 or ushort.MaxValue)&&actor.Template>0)&&defeated.Select(actor=>actor.Id).Distinct().Count()==defeated.Count;

    private OzmaRaidMaze? RouteMaze(byte phase,int dungeon,int maze)
    {
        var stage=Phase(phase);
        return stage is null||
            !(phase==1?stage.ClearPrerequisites.ContainsKey(dungeon)||definition.AreaBuffs.ContainsKey(dungeon)||dungeon==definition.Khazan.ReliefDungeon||IsChaosSwitch(dungeon):
                stage.CompletionDungeons.Contains(dungeon)||IsSecondSupport(dungeon))?null:
            stage.Dungeons.Single(row=>row.Id==dungeon).Route.Mazes.SingleOrDefault(layout=>layout.Ordinal==maze);
    }
    private bool IsSecondSupport(int dungeon)=>dungeon==definition.Throne.ArmisDungeon||dungeon==definition.Throne.Health.AstarosDungeon;
    private bool IsChaosSwitch(int dungeon)=>definition.ChaosRoutes.Any(route=>route.Switch==dungeon);
    private Task<string> Transaction(string name,string type,string procedure,CancellationToken token)=>execute($$"""
        BEGIN READ WRITE;
        SET LOCAL lock_timeout='1s';
        CREATE FUNCTION pg_temp.{{name}}() RETURNS {{type}} LANGUAGE plpgsql AS $ozma_phase$
        {{procedure}}
        $ozma_phase$;
        SELECT pg_temp.{{name}}();
        COMMIT;
        """,token);

    private static string SqlJson<T>(T value)=>$"convert_from(decode('{Convert.ToHexStringLower(JsonSerializer.SerializeToUtf8Bytes(value,Json))}','hex'),'UTF8')::jsonb";
}
