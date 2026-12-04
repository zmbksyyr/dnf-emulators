using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dnf100.Multiplayer.Raids;

internal readonly record struct NativeRaidEntryOwner(Guid Connection,NativeTradeSelection Selection);
internal sealed record NativeRaidTicketDebit(ushort Actor,long Uid,short Slot,int Before,int After);
internal readonly record struct NativeRaidPreparedSeat(NativeRaidEntryOwner Owner,byte Squad,byte PreyPosition=0);
internal sealed record NativeRaidStartReservation(Guid Instance,Guid BattleId,RaidWaitingRoom Camp,DateTimeOffset ExpiresAt,
    ImmutableArray<NativeRaidPreparedSeat> Seats,bool IsHardSirocco=false);
internal readonly record struct NativeRaidBattleSeat(ushort Actor,byte Squad,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]byte PreyPosition=0);
internal sealed record NativeRaidBattleStart(Guid Id,RaidWaitingRoom Camp,NativeRaidBattleSeat[] Seats);
internal sealed record NativeRaidEntryReceipt(Guid Instance,byte Channel,int Template,NativeTradeSelection[] Roster,
    NativeRaidTicketDebit[] Debits,NativeRaidBattleStart Battle);
internal sealed record NativePreyPreparation(Guid Raid,DateTimeOffset AdmittedAt,DateTimeOffset ReadyAt,PreyFlightPlan100 Plan);

// ServerS5A9 CommitRaidStart freezes the roster and saves every member's fee in
// one transaction. CN100 stores inventory slots and owner revisions in PostgreSQL.
internal sealed partial class NativeRaidEntryStore(Func<string,CancellationToken,Task<string>> execute,
    NativeGoldTradeStore owners,NativeTradeItemCatalog catalog)
{
    private sealed record Debit(NativeRaidTicketDebit Receipt,int Expiry,string? RemainingCore);
    private sealed record Participant(NativeTradeSelection Selection,NativeReleasedSelection Release,
        NativeItemInventory Inventory,Debit Debit);
    private sealed record AdmissionTerms(RaidWaitingRoom? Camp,RaidCost? Fee,int Minimum,int Capacity,int Squads);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    internal async Task<Dictionary<ushort,RaidClient100LobbyPackets.OzmaEngraving>> ReadOzmaEngravings(
        IReadOnlyList<(uint Mid,ushort Actor,ushort Slot)> seats,CancellationToken token)
    {
        string values=string.Join(",",seats.Select(s=>FormattableString.Invariant($"('{s.Mid}',{s.Actor},{s.Slot})")));
        string result=await execute($"""
            SELECT coalesce(jsonb_object_agg(c.character_id,coalesce(convert_from(e.state_wire,'UTF8')::jsonb->'body',
                jsonb_build_object())),jsonb_build_object())
            FROM (VALUES {values}) s(mid,actor,slot)
            JOIN dfo_identity.dfo_accounts a ON a.m_id::text=s.mid
            JOIN dfo_identity.dfo_characters c ON c.account_id=a.account_id AND c.character_id=s.actor AND c.slot_index=s.slot AND c.delete_flag=0
            LEFT JOIN dfo_dungeon.dfo_ozma_engraving e ON e.character_id=c.character_id AND e.account_id=c.account_id;
            """,token);
        var rows=JsonSerializer.Deserialize<Dictionary<ushort,RaidClient100LobbyPackets.OzmaEngraving>>(result,Json);
        if(rows is null||rows.Values.Any(v=>v.Sanity>3||v.Hp>3||v.Damage>3))throw new InvalidDataException("Invalid Ozma engraving levels");
        return rows;
    }

    internal Task Initialize(CancellationToken token)=>execute("""
        BEGIN READ WRITE;
        SELECT pg_advisory_xact_lock(100100,78);
        CREATE SCHEMA IF NOT EXISTS dnf100_raid_entry;
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.admissions(
          instance uuid PRIMARY KEY, fingerprint text NOT NULL, admitted_at timestamptz NOT NULL, receipt jsonb NOT NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS raid_admission_battle ON dnf100_raid_entry.admissions ((receipt->'battle'->>'id'));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.ozma_phase_starts(
          raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance), phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2),
          started_at timestamptz NOT NULL, PRIMARY KEY(raid,phase));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.team_phase_starts(
          raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance), phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2),
          started_at timestamptz NOT NULL, PRIMARY KEY(raid,phase));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_first_clears(
          raid uuid PRIMARY KEY REFERENCES dnf100_raid_entry.admissions(instance),
          cleared_at timestamptz NOT NULL, first_dungeon integer NOT NULL, first_world uuid NOT NULL UNIQUE,
          second_dungeon integer NOT NULL, second_world uuid NOT NULL UNIQUE,
          CHECK(first_dungeon<second_dungeon AND first_world<>second_world));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_final_clears(
          raid uuid PRIMARY KEY REFERENCES dnf100_raid_entry.admissions(instance),
          cleared_at timestamptz NOT NULL, dungeon integer NOT NULL, boss_map integer NOT NULL,
          world uuid NOT NULL UNIQUE, controller integer NOT NULL CHECK(controller BETWEEN 1 AND 65534));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_hard_first_clears(
          raid uuid PRIMARY KEY REFERENCES dnf100_raid_entry.admissions(instance),
          cleared_at timestamptz NOT NULL, sources jsonb NOT NULL CHECK(jsonb_array_length(sources)=3));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_hard_final_clears(
          raid uuid PRIMARY KEY REFERENCES dnf100_raid_entry.admissions(instance),
          cleared_at timestamptz NOT NULL, proof jsonb NOT NULL);
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_phase_rewards(
          raid uuid NOT NULL REFERENCES dnf100_raid_entry.admissions(instance),
          phase smallint NOT NULL CHECK(phase BETWEEN 1 AND 2),
          minimum_clears integer NOT NULL CHECK(minimum_clears>0), route_proof jsonb NOT NULL,
          eligible jsonb NOT NULL, PRIMARY KEY(raid,phase));
        ALTER TABLE dnf100_raid_entry.sirocco_phase_rewards ADD COLUMN IF NOT EXISTS prizes jsonb;
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.sirocco_reward_claims(
          raid uuid NOT NULL, phase smallint NOT NULL, actor integer NOT NULL,
          result jsonb NOT NULL, PRIMARY KEY(raid,phase,actor),
          FOREIGN KEY(raid,phase) REFERENCES dnf100_raid_entry.sirocco_phase_rewards(raid,phase));
        CREATE TABLE IF NOT EXISTS dnf100_raid_entry.prey_battles(
          raid uuid PRIMARY KEY REFERENCES dnf100_raid_entry.admissions(instance),
          battle uuid NOT NULL UNIQUE, ready_at timestamptz NOT NULL, plan jsonb NOT NULL);
        COMMIT;
        """,token);

    // Only a prepared native combat allocation can start the paid phase. The
    // requested roster must still match that allocation and its released leases.
    internal async Task<NativeRaidEntryReceipt?> CommitPrepared(RaidClient100Definition definition,NativeRaidStartReservation? reservation,
        IReadOnlyList<NativeRaidEntryOwner> roster,CancellationToken token)
    {
        if((RaidClient100Definition.ForChannel(definition.Channel)!=definition&&!definition.IsHardSirocco)||
           reservation is null||reservation.Instance==Guid.Empty||reservation.BattleId==Guid.Empty||reservation.Seats.IsDefault||
           reservation.IsHardSirocco!=definition.IsHardSirocco||
           roster.Count<1||roster.Count>definition.Capacity||roster.Any(p=>p.Connection==Guid.Empty||!p.Selection.Valid)||
           roster.Select(p=>p.Connection).Distinct().Count()!=roster.Count||
           roster.Select(p=>p.Selection.Account).Distinct().Count()!=roster.Count||
           roster.Select(p=>p.Selection.Actor).Distinct().Count()!=roster.Count)return null;

        var raid=ReadTerms(definition);
        if(raid.Capacity!=definition.Capacity||raid.Squads!=definition.Squads||raid.Camp?.Town!=definition.Town||
           raid.Fee!=new RaidCost(definition.EntryTicket,1))
            throw new InvalidDataException("Raid admission terms differ from the installed raid definition");
        if(roster.Count<raid.Minimum||reservation.Camp!=raid.Camp||reservation.Seats.Length!=roster.Count||
           reservation.Seats.Any(seat=>seat.Squad<1||seat.Squad>raid.Squads)||
           reservation.Seats.GroupBy(seat=>seat.Squad).Any(squad=>squad.Count()>4))return null;
        if(definition.Prey)
        {
            if(reservation.Seats.Any(seat=>!definition.ValidPreyPosition(seat.PreyPosition)||seat.PreyPosition/10!=seat.Squad)||
               reservation.Seats.Select(seat=>seat.PreyPosition).Distinct().Count()!=reservation.Seats.Length)return null;
        }
        else if(reservation.Seats.Any(seat=>seat.PreyPosition!=0))return null;

        var sorted=roster.OrderBy(p=>p.Selection.Account).ToArray();
        var reserved=reservation.Seats.OrderBy(seat=>seat.Owner.Selection.Account).ToArray();
        if(!reserved.Select(seat=>seat.Owner).SequenceEqual(sorted))return null;
        var seats=sorted.Select(p=>p.Selection).ToArray();
        Guid instance=reservation.Instance;
        var battle=new NativeRaidBattleStart(reservation.BattleId,reservation.Camp,
            reserved.Select(seat=>new NativeRaidBattleSeat(seat.Owner.Selection.Actor,seat.Squad,seat.PreyPosition)).ToArray());
        string fingerprint=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new{definition.Channel,definition.EntryTicket,catalog.PvfSha256,seats,battle},Json)));
        if(await ReadReceipt(instance,fingerprint,token) is {} saved)return saved;
        if(reservation.ExpiresAt<=DateTimeOffset.UtcNow)return null;
        if(definition.IsHardSirocco)_=catalog.ReadSiroccoHardCombat();

        var ticket=catalog.Resolve(definition.EntryTicket);
        if(ticket.Instance||ticket.DefaultList!=0||ticket.Rental||ticket.AccountCommon||ticket.StackLimit<1)
            throw new InvalidDataException("Raid ticket must use the native main-bag stack format");
        var plan=new List<Participant>(seats.Length);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var seat in sorted)
        {
            if(await owners.CaptureReleasedSelection(seat.Connection,seat.Selection,token) is not {} release)
                return await ReadReceipt(instance,fingerprint,token);
            var inventory=await NativeItemTransaction.Capture(seat.Selection.Actor,0,execute,token,seat.Selection);
            if(FindTicket(inventory,ticket,now) is not {} debit)return await ReadReceipt(instance,fingerprint,token);
            plan.Add(new(seat.Selection,release,inventory,debit));
        }
        var proposed=new NativeRaidEntryReceipt(instance,definition.Channel,definition.EntryTicket,seats,
            plan.Select(p=>p.Debit.Receipt).ToArray(),battle);
        long expiresMs=reservation.ExpiresAt.ToUnixTimeMilliseconds();
        string guards=string.Join('\n',plan.Select(Guard));
        string writes=string.Join('\n',plan.Select(Apply));
        string phaseStarts=definition.Channel==76?"ozma_phase_starts":"team_phase_starts";
        string preparePrey="";
        if(definition.Prey)
        {
            var flight=PreyFlightPlan100.Prepare(catalog.ReadPreyRaid(),battle.Id);
            preparePrey=$"""
                INSERT INTO dnf100_raid_entry.prey_battles VALUES('{instance:D}','{battle.Id:D}',
                    admitted+make_interval(secs=>{flight.PreparationSeconds}),{SqlJson(flight)});
                """;
        }
        string result=await execute($$"""
            BEGIN READ WRITE;
            SET LOCAL lock_timeout='1s';
            CREATE FUNCTION pg_temp.commit_raid_entry() RETURNS jsonb LANGUAGE plpgsql AS $raid_entry$
            DECLARE prior dnf100_raid_entry.admissions%rowtype; admitted timestamptz; stamp text;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              SELECT * INTO prior FROM dnf100_raid_entry.admissions WHERE instance='{{instance:D}}';
              IF FOUND THEN
                IF prior.fingerprint<>'{{fingerprint}}' THEN RAISE EXCEPTION 'Raid entry receipt conflicts with frozen terms'; END IF;
                RETURN prior.receipt;
              END IF;
              IF EXISTS(SELECT 1 FROM dnf100_raid_entry.admissions WHERE receipt->'battle'->>'id'='{{battle.Id:D}}')
              THEN RETURN NULL; END IF;
              {{guards}}
              admitted := clock_timestamp();
              IF extract(epoch FROM admitted)*1000 >= {{expiresMs}} THEN RETURN NULL; END IF;
              stamp := to_char(admitted AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
              {{writes}}
              INSERT INTO dnf100_raid_entry.admissions VALUES('{{instance:D}}','{{fingerprint}}',admitted,{{SqlJson(proposed)}});
              {{preparePrey}}
              -- raid-entry-before-phase-start
              INSERT INTO dnf100_raid_entry.{{phaseStarts}}(raid,phase,started_at) VALUES('{{instance:D}}',1,admitted);
              RETURN {{SqlJson(proposed)}};
            EXCEPTION WHEN SQLSTATE 'P1078' THEN RETURN NULL;
            END;
            $raid_entry$;
            SELECT pg_temp.commit_raid_entry();
            COMMIT;
            """,token);
        return Parse(result);
    }

    internal async Task<NativePreyPreparation?> ReadPreyPreparation(Guid raid,Guid battle,CancellationToken token)
    {
        if(raid==Guid.Empty||battle==Guid.Empty)return null;
        string result=await execute($"""
            SELECT jsonb_build_object('raid',p.raid,'admittedAt',a.admitted_at,'readyAt',p.ready_at,'plan',p.plan)
            FROM dnf100_raid_entry.prey_battles p JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid
            WHERE p.raid='{raid:D}' AND p.battle='{battle:D}' AND (a.receipt->>'channel')::int=50
              AND a.receipt->'battle'->>'id'='{battle:D}';
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<NativePreyPreparation>(result,Json);
    }

    internal async Task<DateTimeOffset?> ReadFirstPhaseStart(NativeRaidEntryReceipt receipt,CancellationToken token)
    {
        string table=receipt.Channel switch
        {
            67=>"team_phase_starts",
            76=>"ozma_phase_starts",
            _=>throw new InvalidDataException("First phase clock is scoped to its paid late raid")
        };
        string result=await execute($"""
            SELECT to_json(p.started_at) FROM dnf100_raid_entry.{table} p JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid
            WHERE p.raid='{receipt.Instance:D}' AND p.phase=1 AND (a.receipt->>'channel')::int={receipt.Channel}
              AND a.receipt->'battle'->>'id'='{receipt.Battle.Id:D}';
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<DateTimeOffset>(result,Json);
    }

    internal async Task<bool> RecordSiroccoFirstClear(NativeRaidEntryReceipt receipt,SiroccoPhaseOneClear100 clear,
        NativeSiroccoSecondPreparation plan,SiroccoRouteClear100[] routes,CancellationToken token)=>
        await RecordSiroccoTransition(receipt,clear,plan,routes,false,token) is not null;

    internal async Task<bool> RecordSiroccoFinalClear(NativeRaidEntryReceipt receipt,NativeSiroccoSecondPreparation plan,
        int dungeon,int map,Guid world,ushort controller,SiroccoRouteClear100[] routes,CancellationToken token)
    {
        if(receipt.Channel!=67||receipt.Template!=RaidClient100Definition.Sirocco.EntryTicket||
           receipt.Instance==Guid.Empty||receipt.Battle.Id==Guid.Empty||world==Guid.Empty||
           controller is 0 or ushort.MaxValue||!plan.Opening.Final.Coffins.Any(row=>row.Dungeon==dungeon&&row.Map==map)||
           !routes.Any(row=>row.World==world&&row.Dungeon==dungeon&&row.Map==map))
            return false;
        var rule=catalog.ReadSiroccoStart().OrdinaryPhases[1];
        if(!ValidateSiroccoRoutes(rule,routes))return false;
        var prizes=PlanSiroccoRewards(receipt,2,rule.MinimumClears,routes);
        string result=await execute($$"""
            BEGIN READ WRITE;
            {{FreezeSiroccoRewardsSql}}
            CREATE FUNCTION pg_temp.finalize_sirocco() RETURNS boolean LANGUAGE plpgsql AS $final$
            DECLARE prior dnf100_raid_entry.sirocco_final_clears%rowtype; moment timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              moment:=clock_timestamp();
              IF NOT EXISTS(SELECT 1
                FROM dnf100_raid_entry.admissions a
                JOIN dnf100_raid_entry.sirocco_first_clears c ON c.raid=a.instance
                JOIN dnf100_raid_entry.team_phase_starts s ON s.raid=a.instance AND s.phase=2
                WHERE a.instance='{{receipt.Instance:D}}' AND a.receipt->'battle'->>'id'='{{receipt.Battle.Id:D}}'
                  AND c.cleared_at<=s.started_at AND moment>=s.started_at
                  AND moment<s.started_at+make_interval(secs=>{{plan.Seconds}})) THEN RETURN false; END IF;
              SELECT * INTO prior FROM dnf100_raid_entry.sirocco_final_clears WHERE raid='{{receipt.Instance:D}}';
              IF FOUND AND (prior.dungeon,prior.boss_map,prior.world,prior.controller)
                IS DISTINCT FROM ({{dungeon}},{{map}},'{{world:D}}'::uuid,{{controller}}) THEN RETURN false; END IF;
              IF NOT pg_temp.freeze_sirocco_rewards('{{receipt.Instance:D}}',2,{{rule.MinimumClears}},{{SqlJson(routes)}},{{SqlJson(prizes)}})
                THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.sirocco_final_clears VALUES
                ('{{receipt.Instance:D}}',moment,{{dungeon}},{{map}},'{{world:D}}',{{controller}}) ON CONFLICT(raid) DO NOTHING;
              RETURN true;
            END;
            $final$;
            SELECT pg_temp.finalize_sirocco();
            COMMIT;
            """,token);
        return result.Trim()=="t";
    }

    internal Task<DateTimeOffset?> StartSiroccoSecondPhase(NativeRaidEntryReceipt receipt,SiroccoPhaseOneClear100 clear,
        NativeSiroccoSecondPreparation plan,SiroccoRouteClear100[] routes,CancellationToken token)=>
        RecordSiroccoTransition(receipt,clear,plan,routes,true,token);

    private async Task<DateTimeOffset?> RecordSiroccoTransition(NativeRaidEntryReceipt receipt,SiroccoPhaseOneClear100 clear,
        NativeSiroccoSecondPreparation plan,SiroccoRouteClear100[] routes,bool advance,CancellationToken token)
    {
        if(receipt.Channel!=67||receipt.Template!=RaidClient100Definition.Sirocco.EntryTicket||
           receipt.Instance==Guid.Empty||receipt.Battle.Id==Guid.Empty||
           plan.RequiredFirstClears is not [var first,var second]||clear.FirstDungeon!=first||clear.SecondDungeon!=second||
           clear.FirstWorld==Guid.Empty||clear.SecondWorld==Guid.Empty||clear.FirstWorld==clear.SecondWorld||
           !routes.Any(row=>row.World==clear.FirstWorld&&row.Dungeon==first)||
           !routes.Any(row=>row.World==clear.SecondWorld&&row.Dungeon==second))
            return null;
        var rule=catalog.ReadSiroccoStart().OrdinaryPhases[0];
        if(!ValidateSiroccoRoutes(rule,routes))return null;
        var prizes=PlanSiroccoRewards(receipt,1,rule.MinimumClears,routes);
        long cleared=clear.At.ToUnixTimeMilliseconds();
        string advanceSql=advance?"TRUE":"FALSE";
        string result=await execute($$"""
            BEGIN READ WRITE;
            SET LOCAL lock_timeout='1s';
            {{FreezeSiroccoRewardsSql}}
            CREATE FUNCTION pg_temp.record_sirocco_transition() RETURNS json LANGUAGE plpgsql AS $phase_start$
            DECLARE initial timestamptz; ready timestamptz; clear_at timestamptz:=to_timestamp({{cleared}}/1000.0);
              moment timestamptz; prior dnf100_raid_entry.sirocco_first_clears%rowtype;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              SELECT s.started_at INTO initial
              FROM dnf100_raid_entry.team_phase_starts s JOIN dnf100_raid_entry.admissions a ON a.instance=s.raid
              WHERE s.raid='{{receipt.Instance:D}}' AND s.phase=1 AND (a.receipt->>'channel')::int=67
                AND (a.receipt->>'template')::int={{receipt.Template}}
                AND a.receipt->'battle'->>'id'='{{receipt.Battle.Id:D}}';
              IF NOT FOUND THEN RETURN NULL; END IF;
              ready:=clear_at+make_interval(secs=>{{plan.MovieSeconds}});
              moment:=clock_timestamp();
              IF clear_at<initial OR clear_at>=initial+make_interval(secs=>{{plan.FirstPhaseSeconds}}) OR moment<clear_at
                  OR ({{advanceSql}} AND moment<ready)
                THEN RETURN NULL; END IF;
              SELECT * INTO prior FROM dnf100_raid_entry.sirocco_first_clears WHERE raid='{{receipt.Instance:D}}';
              IF FOUND THEN
                IF (prior.cleared_at,prior.first_dungeon,prior.first_world,prior.second_dungeon,prior.second_world)
                    IS DISTINCT FROM (clear_at,{{first}},'{{clear.FirstWorld:D}}'::uuid,{{second}},'{{clear.SecondWorld:D}}'::uuid)
                  THEN RETURN NULL; END IF;
              END IF;
              IF NOT pg_temp.freeze_sirocco_rewards('{{receipt.Instance:D}}',1,{{rule.MinimumClears}},{{SqlJson(routes)}},{{SqlJson(prizes)}})
                THEN RETURN NULL; END IF;
              INSERT INTO dnf100_raid_entry.sirocco_first_clears VALUES
                ('{{receipt.Instance:D}}',clear_at,{{first}},'{{clear.FirstWorld:D}}',{{second}},'{{clear.SecondWorld:D}}')
                ON CONFLICT(raid) DO NOTHING;
              IF NOT {{advanceSql}} THEN RETURN to_json(clear_at); END IF;
              INSERT INTO dnf100_raid_entry.team_phase_starts VALUES ('{{receipt.Instance:D}}',2,moment) ON CONFLICT DO NOTHING;
              SELECT started_at INTO moment FROM dnf100_raid_entry.team_phase_starts WHERE raid='{{receipt.Instance:D}}' AND phase=2;
              RETURN to_json(moment);
            END;
            $phase_start$;
            SELECT pg_temp.record_sirocco_transition();
            COMMIT;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<DateTimeOffset>(result,Json);
    }

    private static bool ValidateSiroccoRoutes(SiroccoRaidPhase100 rule,SiroccoRouteClear100[] routes)=>
        routes.Length>0&&routes.Select(route=>route.World).Distinct().Count()==routes.Length&&
        routes.All(route=>route.World!=Guid.Empty&&rule.Dungeons.Contains(route.Dungeon)&&route.Map>0&&route.Actors.Length>0);

    internal async Task<bool> RecordSiroccoHardFirstClear(NativeRaidEntryReceipt receipt,SiroccoHardPhaseRules100 phase,
        DateTimeOffset cleared,SiroccoRouteClear100[] routes,CancellationToken token)
    {
        if(receipt.Channel!=67||receipt.Template!=RaidClient100Definition.SiroccoHard.EntryTicket||
           receipt.Instance==Guid.Empty||receipt.Battle.Id==Guid.Empty||phase!=catalog.ReadSiroccoHardCombat().Phases[0]||
           !ValidateSiroccoRoutes(phase.Source,routes)||routes.Any(route=>!phase.Maps[route.Dungeon].Contains(route.Map)))return false;
        var required=new List<SiroccoRouteClear100>();
        foreach(int dungeon in phase.Source.RequiredClears)
        {
            if(routes.LastOrDefault(route=>route.Dungeon==dungeon) is not {} source)return false;
            required.Add(source);
        }
        if(required.Count!=3)return false;
        var prizes=PlanSiroccoRewards(receipt,1,phase.Source.MinimumClears,routes,hard:true);
        int phaseSeconds=catalog.ReadSiroccoStart().PhaseSeconds[0];
        string result=await execute($$"""
            BEGIN READ WRITE;
            {{FreezeSiroccoRewardsSql}}
            CREATE FUNCTION pg_temp.record_sirocco_hard_first() RETURNS boolean LANGUAGE plpgsql AS $hard_first$
            DECLARE previous dnf100_raid_entry.sirocco_hard_first_clears%rowtype;
              cleared timestamptz:=to_timestamp({{cleared.ToUnixTimeMilliseconds()}}/1000.0);
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.admissions a
                JOIN dnf100_raid_entry.team_phase_starts s ON s.raid=a.instance AND s.phase=1
                WHERE a.instance='{{receipt.Instance:D}}' AND a.receipt={{SqlJson(receipt)}}
                  AND s.started_at<=cleared AND cleared<s.started_at+make_interval(secs=>{{phaseSeconds}})
                  AND cleared<=clock_timestamp()) THEN RETURN false; END IF;
              SELECT * INTO previous FROM dnf100_raid_entry.sirocco_hard_first_clears WHERE raid='{{receipt.Instance:D}}';
              IF FOUND AND (previous.cleared_at,previous.sources) IS DISTINCT FROM (cleared,{{SqlJson(required)}})
                THEN RETURN false; END IF;
              IF NOT pg_temp.freeze_sirocco_rewards('{{receipt.Instance:D}}',1,{{phase.Source.MinimumClears}},{{SqlJson(routes)}},{{SqlJson(prizes)}})
                THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.sirocco_hard_first_clears VALUES
                ('{{receipt.Instance:D}}',cleared,{{SqlJson(required)}}) ON CONFLICT(raid) DO NOTHING;
              RETURN true;
            END;
            $hard_first$;
            SELECT pg_temp.record_sirocco_hard_first();
            COMMIT;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<DateTimeOffset?> StartSiroccoHardSecondPhase(NativeRaidEntryReceipt receipt,CancellationToken token)
    {
        if(receipt.Channel!=67||receipt.Template!=RaidClient100Definition.SiroccoHard.EntryTicket||
           receipt.Instance==Guid.Empty||receipt.Battle.Id==Guid.Empty)return null;
        var terms=catalog.ReadSiroccoStart();
        string result=await execute($$"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(100100,78);
            INSERT INTO dnf100_raid_entry.team_phase_starts(raid,phase,started_at)
            SELECT a.instance,2,clock_timestamp()
            FROM dnf100_raid_entry.admissions a
            JOIN dnf100_raid_entry.sirocco_hard_first_clears c ON c.raid=a.instance
            JOIN dnf100_raid_entry.sirocco_phase_rewards p ON p.raid=a.instance AND p.phase=1
            WHERE a.instance='{{receipt.Instance:D}}' AND a.receipt={{SqlJson(receipt)}}
              AND c.cleared_at+make_interval(secs=>{{terms.MovieSeconds}})<=clock_timestamp()
            ON CONFLICT(raid,phase) DO NOTHING;
            SELECT to_json(s.started_at) FROM dnf100_raid_entry.team_phase_starts s
            JOIN dnf100_raid_entry.admissions a ON a.instance=s.raid
            WHERE s.raid='{{receipt.Instance:D}}' AND s.phase=2 AND a.receipt={{SqlJson(receipt)}};
            COMMIT;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<DateTimeOffset>(result,Json);
    }

    internal async Task<bool> RecordSiroccoHardFinal(NativeRaidEntryReceipt receipt,SiroccoHardTerminal100 terminal,
        SiroccoRouteClear100[] routes,CancellationToken token)
    {
        var hard=catalog.ReadSiroccoHardCombat();
        var phase=hard.Phases[1];
        var sources=terminal.Coffins;
        if(receipt.Channel!=67||receipt.Template!=RaidClient100Definition.SiroccoHard.EntryTicket||
           terminal.HealthBefore==0||terminal.HealthBefore>hard.MaximumHealth||sources.Length is <1 or >3||
           sources.Select(row=>row.Dungeon).Distinct().Count()!=sources.Length||
           sources.Select(row=>row.World).Distinct().Count()!=sources.Length||
           sources.Any(row=>row.World==Guid.Empty||row.Run==Guid.Empty||row.Controller is 0 or ushort.MaxValue||
                row.Damage>hard.MaximumHealth||!hard.Coffins.Any(coffin=>coffin.Dungeon==row.Dungeon&&coffin.Map==row.Map))||
           !ValidateSiroccoRoutes(phase.Source,routes)||routes.Any(row=>!phase.Maps[row.Dungeon].Contains(row.Map)))return false;
        if(terminal.Resonance?sources.Sum(row=>(long)row.Damage)<terminal.HealthBefore:
           sources.Length!=1||!routes.Any(row=>row.World==sources[0].World&&row.Dungeon==sources[0].Dungeon&&row.Map==sources[0].Map))
            return false;
        var prizes=PlanSiroccoRewards(receipt,2,phase.Source.MinimumClears,routes,hard:true);
        int phaseSeconds=catalog.ReadSiroccoStart().PhaseSeconds[1];
        string result=await execute($$"""
            BEGIN READ WRITE;
            {{FreezeSiroccoRewardsSql}}
            CREATE FUNCTION pg_temp.record_sirocco_hard_final() RETURNS boolean LANGUAGE plpgsql AS $hard_final$
            DECLARE previous dnf100_raid_entry.sirocco_hard_final_clears%rowtype;
                cleared timestamptz:=to_timestamp({{terminal.At.ToUnixTimeMilliseconds()}}/1000.0);
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              IF NOT EXISTS(SELECT 1 FROM dnf100_raid_entry.admissions a
                JOIN dnf100_raid_entry.team_phase_starts s ON s.raid=a.instance AND s.phase=2
                JOIN dnf100_raid_entry.sirocco_hard_first_clears c ON c.raid=a.instance
                WHERE a.instance='{{receipt.Instance:D}}' AND a.receipt={{SqlJson(receipt)}}
                  AND c.cleared_at<=s.started_at AND s.started_at<=cleared
                  AND cleared<s.started_at+make_interval(secs=>{{phaseSeconds}}) AND cleared<=clock_timestamp()) THEN RETURN false; END IF;
              SELECT * INTO previous FROM dnf100_raid_entry.sirocco_hard_final_clears WHERE raid='{{receipt.Instance:D}}';
              IF FOUND AND (previous.cleared_at,previous.proof) IS DISTINCT FROM (cleared,{{SqlJson(terminal)}})
                THEN RETURN false; END IF;
              IF NOT pg_temp.freeze_sirocco_rewards('{{receipt.Instance:D}}',2,{{phase.Source.MinimumClears}},{{SqlJson(routes)}},{{SqlJson(prizes)}})
                THEN RETURN false; END IF;
              INSERT INTO dnf100_raid_entry.sirocco_hard_final_clears VALUES
                ('{{receipt.Instance:D}}',cleared,{{SqlJson(terminal)}}) ON CONFLICT(raid) DO NOTHING;
              RETURN true;
            END;
            $hard_final$;
            SELECT pg_temp.record_sirocco_hard_final();
            COMMIT;
            """,token);
        return result.Trim()=="t";
    }

    private RaidPlannedReward100[] PlanSiroccoRewards(NativeRaidEntryReceipt receipt,int phase,int minimum,SiroccoRouteClear100[] routes,bool hard=false)
    {
        var qualified=routes.SelectMany(route=>route.Actors).GroupBy(actor=>actor).Where(group=>group.Count()>=minimum)
            .Select(group=>group.Key).ToHashSet();
        return catalog.ReadSiroccoRewards(hard).Plan(phase,receipt.Roster.Where(seat=>qualified.Contains(seat.Actor)));
    }

    // Called in the same transaction as the stage clear while holding the
    // raid-entry lock. Each world can count once for its actual paid squad.
    private const string FreezeSiroccoRewardsSql="""
        CREATE FUNCTION pg_temp.freeze_sirocco_rewards(instance_id uuid,phase_number integer,minimum integer,routes jsonb,awards jsonb)
        RETURNS boolean LANGUAGE plpgsql AS $eligibility$
        DECLARE paid jsonb; qualified jsonb;
        BEGIN
          SELECT receipt INTO paid FROM dnf100_raid_entry.admissions WHERE instance=instance_id AND (receipt->>'channel')::int=67;
          IF NOT FOUND OR EXISTS(
            SELECT 1 FROM jsonb_array_elements(routes) route
             WHERE jsonb_array_length(route->'actors') NOT BETWEEN 1 AND 4 OR route->'actors' IS DISTINCT FROM (
               SELECT jsonb_agg((seat->>'actor')::int ORDER BY (seat->>'actor')::int)
               FROM jsonb_array_elements(paid->'battle'->'seats') seat
               WHERE route->'actors' @> jsonb_build_array(seat->'actor'))
          ) THEN RETURN false; END IF;
          SELECT coalesce(jsonb_agg(roster.seat ORDER BY (roster.seat->>'account')::bigint),'[]'::jsonb)
          INTO qualified FROM jsonb_array_elements(paid->'roster') AS roster(seat)
          WHERE (SELECT count(DISTINCT route->>'world') FROM jsonb_array_elements(routes) route
            WHERE (route->'actors') @> jsonb_build_array((roster.seat->>'actor')::int))>=minimum;
          IF qualified IS DISTINCT FROM (
            SELECT coalesce(jsonb_agg(award->'owner' ORDER BY (award->'owner'->>'account')::bigint),'[]'::jsonb)
            FROM jsonb_array_elements(awards) award) THEN RETURN false; END IF;
          INSERT INTO dnf100_raid_entry.sirocco_phase_rewards AS saved(raid,phase,minimum_clears,route_proof,eligible,prizes)
            VALUES(instance_id,phase_number,minimum,routes,qualified,awards)
          ON CONFLICT(raid,phase) DO UPDATE SET prizes=coalesce(saved.prizes,EXCLUDED.prizes)
          WHERE (saved.minimum_clears,saved.route_proof,saved.eligible)
              =(EXCLUDED.minimum_clears,EXCLUDED.route_proof,EXCLUDED.eligible);
          RETURN FOUND;
        END;
        $eligibility$;
        """;

    internal int MinimumMembers(RaidClient100Definition definition)=>ReadTerms(definition).Minimum;

    private AdmissionTerms ReadTerms(RaidClient100Definition definition)
    {
        switch(definition.Channel)
        {
            case 45:
                var fiendwar=catalog.ReadFiendwarRaid();
                return new(fiendwar.Script.WaitingRoom,fiendwar.Script.EntryCost,fiendwar.MinimumMembers,fiendwar.MemberMax,fiendwar.MemberMax/4);
            case 50:
                var prey=catalog.ReadPreyRaid();
                return new(prey.Camp,prey.Fee,prey.StartMinimum,prey.Capacity,prey.Capacity/4);
            case 67:
                var sirocco=catalog.ReadSiroccoStart();
                return definition.IsHardSirocco
                    ?new(sirocco.Camp,sirocco.HardFee,sirocco.Minimum,sirocco.Capacity,sirocco.HardPartyLimit)
                    :new(sirocco.Camp,sirocco.Fee,sirocco.Minimum,sirocco.Capacity,sirocco.Capacity/4);
            default:
                var ozma=catalog.ReadOzmaRaid();
                return new(ozma.Camp,ozma.Fee,ozma.StartMinimum,ozma.Capacity,ozma.MaxSquads);
        }
    }

    private static Debit? FindTicket(NativeItemInventory inventory,NativeTradeItemDefinition ticket,long now)
    {
        foreach(var item in inventory.View.Items.Where(i=>i.List==0&&i.Slot>=3&&i.Item==ticket.Item).OrderBy(i=>i.Slot))
        {
            byte[] core=item.Bytes;
            if(core.Length!=99||core[0]!=ticket.Kind||item.Uid<=0||item.Locked||item.Rental||item.ExchangeEligible is not null||
               item.UnmappedDetails||item.Variants is not null||core[73]!=0||core[80]!=0||core[81]!=0)continue;
            int expiry=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(41));
            int count=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(5));
            if(count<=0||count>ticket.StackLimit||expiry is not (0 or -1)&&expiry<=now)continue;
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),count-1);
            return new(new(inventory.View.Actor,item.Uid,item.Slot,count,count-1),expiry,
                count==1?null:Convert.ToHexStringLower(core));
        }
        return null;
    }

    private static string Guard(Participant member)=>Guard(member.Selection,member.Release,member.Inventory);

    internal static string Guard(NativeTradeSelection s,NativeReleasedSelection release,NativeItemInventory inventory)
    {
        return $$"""
            PERFORM 1 FROM dfo_platform.persistence_accounts WHERE account_id={{s.Account}} FOR UPDATE;
            PERFORM 1 FROM dfo_platform.persistence_characters WHERE character_id={{s.Actor}} FOR UPDATE;
            PERFORM 1 FROM dfo_identity.account_lifecycle_owners WHERE account_id={{s.Account}} FOR UPDATE;
            PERFORM 1 FROM dfo_identity.dfo_characters WHERE character_id={{s.Actor}} AND account_id={{s.Account}} FOR UPDATE;
            IF NOT ({{s.ExistsSql}}) OR NOT EXISTS(SELECT 1 FROM dfo_identity.account_lifecycle_owners o
                WHERE account_id={{s.Account}} AND to_jsonb(o)={{SqlJson(release.Owner)}})
              OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_accounts WHERE account_id={{s.Account}}
                AND revision={{release.AccountRevision}} AND owner_epoch={{release.Owner.GetProperty("epoch").GetInt64()}})
              OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_characters WHERE character_id={{s.Actor}} AND revision={{release.CharacterRevision}})
              OR EXISTS(SELECT 1 FROM dfo_identity.dfo_account_lifecycle_operations WHERE account_id={{s.Account}} AND NOT settled)
              OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_asset_operations WHERE account_id={{s.Account}} AND NOT is_settled)
              OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_inventory_operations WHERE account_id={{s.Account}} AND NOT is_settled)
              OR EXISTS(SELECT 1 FROM dfo_inventory.item_processing_account_slots WHERE account_id={{s.Account}} AND NOT is_settled)
              THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Native raid entry owner changed'; END IF;
            PERFORM 1 FROM dfo_inventory.dfo_character_inventory WHERE character_id={{s.Actor}} ORDER BY item_uid FOR UPDATE;
            IF {{NativeItemTransaction.SnapshotExpression(s.Actor)}} IS DISTINCT FROM {{SqlJson(inventory.Snapshot)}}
              THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Native raid entry inventory changed'; END IF;
            """;
    }

    private static string Apply(Participant member)
    {
        var debit=member.Debit;var row=debit.Receipt;
        string source=$"WHERE character_id={row.Actor} AND item_uid={row.Uid} AND list_type=0 AND slot_index={row.Slot}";
        string mutation=debit.RemainingCore is {} core
            ?$"UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode('{core}','hex'), updated_at=stamp {source};"
            :$"DELETE FROM dfo_inventory.dfo_character_inventory {source};";
        return $$"""
            IF {{debit.Expiry}} NOT IN (-1,0) AND {{debit.Expiry}}<=extract(epoch FROM admitted)
              THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Raid ticket expired before admission'; END IF;
            {{mutation}}
            IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Raid ticket slot changed'; END IF;
            UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id={{member.Selection.Account}};
            UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id={{row.Actor}};
            -- raid-entry-ticket-debited
            """;
    }

    private async Task<NativeRaidEntryReceipt?> ReadReceipt(Guid instance,string fingerprint,CancellationToken token)
    {
        string result=await execute($"SELECT jsonb_build_object('fingerprint',fingerprint,'receipt',receipt) FROM dnf100_raid_entry.admissions WHERE instance='{instance:D}';",token);
        if(string.IsNullOrWhiteSpace(result))return null;
        using var row=JsonDocument.Parse(result);
        if(row.RootElement.GetProperty("fingerprint").GetString()!=fingerprint)
            throw new InvalidDataException("Raid entry receipt conflicts with frozen terms");
        return row.RootElement.GetProperty("receipt").Deserialize<NativeRaidEntryReceipt>(Json);
    }

    private static NativeRaidEntryReceipt? Parse(string value)=>string.IsNullOrWhiteSpace(value)?null:JsonSerializer.Deserialize<NativeRaidEntryReceipt>(value,Json);
    private static string SqlJson<T>(T value)=>$"convert_from(decode('{Convert.ToHexStringLower(JsonSerializer.SerializeToUtf8Bytes(value,Json))}','hex'),'UTF8')::jsonb";
}
