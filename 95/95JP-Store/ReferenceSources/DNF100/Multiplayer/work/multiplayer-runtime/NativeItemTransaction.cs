using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed record NativeItemSql(string Setup,string Variables,string Validate,string Apply);
internal sealed record NativeItemInventory(NativeTradeStockView View,JsonElement Snapshot);

// 整件保留原 UID；拆分通过 100 原生 PostgreSQL identity 分配接收部分的 UID。
internal sealed class NativeItemTransaction(NativeItemInventory first,NativeItemInventory second,IReadOnlyList<NativeTradeLine> firstLines,IReadOnlyList<NativeTradeLine> secondLines,NativeTradeItemCatalog catalog)
{
    internal object Intent=>new{first=first.Snapshot,second=second.Snapshot,firstExpansion=first.View.Expansion,secondExpansion=second.View.Expansion,firstLines,secondLines,pvf=catalog.PvfSha256};
    internal NativeTradeInventoryPlan? Prepared {get;private set;}
    internal IReadOnlyDictionary<long,long>? CommittedIdentities {get;private set;}

    internal void VerifyReloaded(ushort actor,byte[] body,bool committed)
    {
        var snapshot=new NativeTradeInventorySnapshot();snapshot.Observe(13,body);
        if(!snapshot.Ready)throw new InvalidDataException("Reloaded native item inventory is malformed");
        var expected=ExpectedMainRows(actor,committed);var rows=snapshot.Rows.Where(p=>p.Key>=3&&BinaryPrimitives.ReadInt32LittleEndian(p.Value.AsSpan(2))>0).ToArray();
        if(rows.Length!=expected.Count||rows.Any(p=>!expected.TryGetValue(checked((short)p.Key),out var want)||!p.Value.AsSpan().SequenceEqual(want)))
            throw new InvalidDataException("Reloaded native full inventory differs from the committed item plan");
    }

    internal IReadOnlyDictionary<short,byte[]> ExpectedMainRows(ushort actor,bool committed)
    {
        var inventory=actor==first.View.Actor?first:actor==second.View.Actor?second:throw new InvalidDataException("Foreign item result actor");
        var stocks=inventory.View.Items.Where(i=>i.List==0&&i.Slot>=3&&i.Item>0).ToDictionary(i=>i.Slot);
        if(committed){
            var plan=Prepared??throw new InvalidOperationException("Item transaction has no prepared result");
            foreach(var move in plan.Moves.Where(m=>m.From==actor))
                if(move.SourceAfter is null)stocks.Remove(move.Original.Slot);
                else stocks[move.Original.Slot]=move.Original with{Core=move.SourceAfter};
            foreach(var move in plan.Moves.Where(m=>m.To==actor))
            {
                if(move.MergeInto is {} target)stocks[move.Destination]=target with{Core=move.ReceivedCore};
                else stocks.Add(move.Destination,move.Original with{Slot=move.Destination,Core=move.ReceivedCore});
            }
        }
        return stocks.Values.Where(i=>i.List==0&&i.Slot>=3&&i.Item>0).ToDictionary(i=>i.Slot,i=>catalog.MainRow(i.Slot,i.Bytes,i.Variants is null?null:Convert.FromHexString(i.Variants)));
    }

    internal static async Task<NativeItemInventory> Capture(ushort actor,int expansion,Func<string,CancellationToken,Task<string>> execute,CancellationToken token,NativeTradeSelection? selection=null)
    {
        string inventory=SnapshotExpression(actor);
        if(selection is {} owner)
        {
            if(!owner.Valid||owner.Actor!=actor)throw new InvalidDataException("Native inventory capture has an unrelated selection");
            inventory=$"case when {owner.ExistsSql} then {inventory} end";
        }
        else if(actor is not (3 or 5))throw new InvalidOperationException("An authenticated inventory owner is required");
        string text=await execute("select "+inventory+";",token);
        if(string.IsNullOrWhiteSpace(text))throw new InvalidDataException("Native inventory is not owned by the selected actor");
        using var document=JsonDocument.Parse(text);
        return ReadInventory(actor,expansion,document.RootElement);
    }

    internal static async Task<(NativeItemInventory First,NativeItemInventory Second)> CapturePair(
        NativeTradeSelection first,int firstExpansion,NativeTradeSelection second,int secondExpansion,
        Func<string,CancellationToken,Task<string>> execute,CancellationToken token)
    {
        if(!first.Valid||!second.Valid||first.Actor==second.Actor||first.Account==second.Account)
            throw new InvalidDataException("Native trade inventory requires two selected owners");
        string text=await execute($"""
            SELECT jsonb_build_array(
              CASE WHEN {first.ExistsSql} THEN {SnapshotExpression(first.Actor)} END,
              CASE WHEN {second.ExistsSql} THEN {SnapshotExpression(second.Actor)} END);
            """,token);
        using var document=JsonDocument.Parse(text);
        return (ReadInventory(first.Actor,firstExpansion,document.RootElement[0]),
            ReadInventory(second.Actor,secondExpansion,document.RootElement[1]));
    }

    private static NativeItemInventory ReadInventory(ushort actor,int expansion,JsonElement entry)
    {
        if(entry.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Native inventory is not owned by the selected actor");
        var snapshot=entry.Clone();
        var rows=new List<NativeTradeStock>();
        foreach(var row in snapshot.EnumerateArray())
        {
            var core=row.GetProperty("core").GetString()!;var feature=row.GetProperty("feature");
            bool hasFeature=feature.ValueKind!=JsonValueKind.Null;int item=BinaryPrimitives.ReadInt32LittleEndian(Convert.FromHexString(core).AsSpan(1));
            if(hasFeature&&(feature.GetProperty("character_id").GetInt32()!=actor||feature.GetProperty("item_id").GetInt32()!=item))throw new InvalidDataException("Native equipment feature owner differs");
            bool fusion=hasFeature&&feature.GetProperty("fusion_state").ValueKind!=JsonValueKind.Null&&!string.IsNullOrEmpty(feature.GetProperty("fusion_state").GetString());
            rows.Add(new(row.GetProperty("uid").GetInt64(),row.GetProperty("list").GetByte(),row.GetProperty("slot").GetInt16(),core,
                row.GetProperty("variants").ValueKind==JsonValueKind.Null?null:row.GetProperty("variants").GetString(),
                row.GetProperty("locked").GetBoolean(),row.GetProperty("rental").GetBoolean(),hasFeature?feature.GetProperty("exchange_eligible").GetBoolean():null,
                fusion||row.GetProperty("avatar").GetBoolean()));
        }
        return new(new(actor,expansion,rows),snapshot);
    }

    internal async Task<NativeItemSql> Prepare(IReadOnlyDictionary<ushort,NativeTradeSelection> owners,string operation,string intentHash,Func<string,CancellationToken,Task<string>> execute,CancellationToken token)
    {
        if(!owners.TryGetValue(first.View.Actor,out var firstOwner)||!owners.TryGetValue(second.View.Actor,out var secondOwner))
            throw new InvalidDataException("Frozen item participants differ from gold transaction");
        var (currentFirst,currentSecond)=await CapturePair(firstOwner,first.View.Expansion,secondOwner,second.View.Expansion,execute,token);
        VerifyFrozen(first,currentFirst);VerifyFrozen(second,currentSecond);
        var plan=NativeTradeInventoryPlan.Build(currentFirst.View,currentSecond.View,firstLines,secondLines,catalog.Resolve);
        if(plan.Moves.Count==0)throw new InvalidDataException("Item submission has no offers");
        foreach(var move in plan.Moves)catalog.MainRow(move.Destination,Convert.FromHexString(move.ReceivedCore),move.Original.Variants is null?null:Convert.FromHexString(move.Original.Variants));
        Prepared=plan;
        var moves=plan.Moves.Select(m=>new{uid=m.Original.Uid,from=m.From,to=m.To,fromAccount=owners[m.From].Account,toAccount=owners[m.To].Account,source=m.Original.Slot,destination=m.Destination,count=m.Count,item=m.Original.Item,kind=m.Original.Bytes[0],
            before=m.Original.Core,after=m.ReceivedCore,sourceAfter=m.SourceAfter,split=m.SourceAfter is not null,
            newIdentity=m.NeedsIdentity,mergeUid=m.MergeInto?.Uid,mergeBefore=m.MergeInto?.Core,
            mergeCount=m.MergeInto is {} target?NativeTradeInventoryPlan.Quantity(target.Bytes):0,
            mergeHash=m.MergeInto is {} merged?Convert.ToHexStringLower(SHA256.HashData(merged.Bytes)):null,
            countBefore=catalog.Resolve(m.Original.Item).Instance?1:BinaryPrimitives.ReadInt32LittleEndian(m.Original.Bytes.AsSpan(5)),
            valueBefore=BinaryPrimitives.ReadInt32LittleEndian(m.Original.Bytes.AsSpan(5)),valueAfter=BinaryPrimitives.ReadInt32LittleEndian(Convert.FromHexString(m.ReceivedCore).AsSpan(5)),
            sourceValueAfter=m.SourceAfter is null?0:BinaryPrimitives.ReadInt32LittleEndian(Convert.FromHexString(m.SourceAfter).AsSpan(5)),
            beforeHash=Convert.ToHexStringLower(SHA256.HashData(m.Original.Bytes)),afterHash=Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(m.ReceivedCore))),
            sourceAfterHash=m.SourceAfter is null?null:Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(m.SourceAfter)))}).ToArray();
        string encoded=JsonSerializer.Serialize(moves).Replace("'","''");
        string validate=$$"""
            PERFORM 1 FROM dfo_inventory.dfo_character_inventory WHERE character_id=ANY(character_ids) ORDER BY item_uid FOR UPDATE;
            PERFORM 1 FROM dfo_inventory.character_equipment_features WHERE character_id=ANY(character_ids) ORDER BY item_uid FOR UPDATE;
            IF ({{SnapshotExpression(first.View.Actor)}}) <> '{{first.Snapshot.GetRawText().Replace("'","''")}}'::jsonb
               OR ({{SnapshotExpression(second.View.Actor)}}) <> '{{second.Snapshot.GetRawText().Replace("'","''")}}'::jsonb
               THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Frozen native item inventory changed'; END IF;
            IF EXISTS(SELECT 1 FROM jsonb_array_elements(item_moves) v WHERE (v->>'newIdentity')::boolean) AND NOT coalesce((
              SELECT s.increment_by=1 AND s.min_value=1 AND NOT s.cycle
                AND coalesce(s.last_value,0)>=greatest(
                  coalesce((SELECT max(item_uid) FROM dfo_inventory.dfo_character_inventory),0),
                  coalesce((SELECT max(item_uid) FROM dfo_social.guild_cargo_items),0),
                  coalesce((SELECT max(item_uid) FROM dfo_social.guild_cargo_retired_items),0))
              FROM pg_sequences s JOIN pg_namespace ns ON ns.nspname=s.schemaname
                JOIN pg_class seq ON seq.relnamespace=ns.oid AND seq.relname=s.sequencename
              WHERE seq.oid=pg_get_serial_sequence('dfo_inventory.dfo_character_inventory','item_uid')::regclass),false)
              THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native ordinary item identity sequence invalid'; END IF;
            """;
        string apply=$$"""
            WITH removed AS (
              DELETE FROM dfo_inventory.dfo_character_inventory WHERE item_uid IN (SELECT (v->>'uid')::bigint FROM jsonb_array_elements(item_moves) v) RETURNING *
            ) INSERT INTO compat_trade_removed SELECT * FROM removed;
            GET DIAGNOSTICS n=ROW_COUNT;
            IF n<>jsonb_array_length(item_moves) THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native outgoing item count changed'; END IF;
            INSERT INTO dfo_inventory.dfo_character_inventory(item_uid,character_id,list_type,slot_index,item_core,custom_ability_variants,created_at,updated_at)
              SELECT r.item_uid,r.character_id,r.list_type,r.slot_index,decode(v->>'sourceAfter','hex'),r.custom_ability_variants,r.created_at,to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS')
              FROM compat_trade_removed r JOIN jsonb_array_elements(item_moves) v ON r.item_uid=(v->>'uid')::bigint WHERE (v->>'split')::boolean;
            GET DIAGNOSTICS n=ROW_COUNT;
            IF n<>(SELECT count(*) FROM jsonb_array_elements(item_moves) v WHERE (v->>'split')::boolean) THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native split source count changed'; END IF;
            FOR item_move IN SELECT value FROM jsonb_array_elements(item_moves) LOOP
              received_uid=CASE WHEN item_move->>'mergeUid' IS NOT NULL THEN (item_move->>'mergeUid')::bigint
                WHEN (item_move->>'newIdentity')::boolean THEN nextval(pg_get_serial_sequence('dfo_inventory.dfo_character_inventory','item_uid'))
                ELSE (item_move->>'uid')::bigint END;
              IF received_uid<=0 OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_items WHERE item_uid=received_uid)
                OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_retired_items WHERE item_uid=received_uid)
                OR (item_move->>'newIdentity')::boolean AND EXISTS(SELECT 1 FROM compat_trade_removed WHERE item_uid=received_uid)
                THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native transferred item identity conflict'; END IF;
              IF item_move->>'mergeUid' IS NOT NULL THEN
                UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(item_move->>'after','hex'),
                  updated_at=to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS')
                WHERE item_uid=received_uid AND character_id=(item_move->>'to')::bigint AND list_type=0
                  AND slot_index=(item_move->>'destination')::bigint AND item_core=decode(item_move->>'mergeBefore','hex');
              ELSE
                INSERT INTO dfo_inventory.dfo_character_inventory(item_uid,character_id,list_type,slot_index,item_core,custom_ability_variants,created_at,updated_at)
                SELECT received_uid,(item_move->>'to')::bigint,0,(item_move->>'destination')::bigint,decode(item_move->>'after','hex'),custom_ability_variants,created_at,to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS')
                FROM compat_trade_removed WHERE item_uid=(item_move->>'uid')::bigint AND character_id=(item_move->>'from')::bigint AND list_type=0 AND slot_index=(item_move->>'source')::bigint AND item_core=decode(item_move->>'before','hex');
              END IF;
              GET DIAGNOSTICS n=ROW_COUNT;
              IF n<>1 THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native full item transfer failed'; END IF;
              IF NOT (item_move->>'split')::boolean THEN
                UPDATE dfo_inventory.character_equipment_features SET character_id=(item_move->>'to')::bigint WHERE item_uid=(item_move->>'uid')::bigint AND character_id=(item_move->>'from')::bigint;
              END IF;
              INSERT INTO dfo_inventory.inventory_audit_log(session_id,owner_scope,owner_id,character_id,account_id,action_name,list_type,slot_index,item_id,item_kind,value_before,value_after,count_before,count_after,count_delta,before_core_hash,after_core_hash,payload_json)
                VALUES('{{operation}}','character',(item_move->>'from')::bigint,(item_move->>'from')::bigint,(item_move->>'fromAccount')::bigint,'compat_reserved_trade_item_v47',0,(item_move->>'source')::bigint,(item_move->>'item')::integer,(item_move->>'kind')::integer,(item_move->>'valueBefore')::bigint,(item_move->>'sourceValueAfter')::bigint,(item_move->>'countBefore')::bigint,(item_move->>'countBefore')::bigint-(item_move->>'count')::bigint,-(item_move->>'count')::bigint,item_move->>'beforeHash',item_move->>'sourceAfterHash',(jsonb_build_object('operationId','{{operation}}','intentHash','{{intentHash}}','uid',item_move->'uid','sourceUid',item_move->'uid','receivedUid',received_uid,'to',item_move->'to','reservedDiagnostic',true))::text),
                      ('{{operation}}','character',(item_move->>'to')::bigint,(item_move->>'to')::bigint,(item_move->>'toAccount')::bigint,'compat_reserved_trade_item_v47',0,(item_move->>'destination')::bigint,(item_move->>'item')::integer,(item_move->>'kind')::integer,(item_move->>'mergeCount')::bigint,(item_move->>'valueAfter')::bigint,(item_move->>'mergeCount')::bigint,(item_move->>'mergeCount')::bigint+(item_move->>'count')::bigint,(item_move->>'count')::bigint,item_move->>'mergeHash',item_move->>'afterHash',(jsonb_build_object('operationId','{{operation}}','intentHash','{{intentHash}}','uid',received_uid,'sourceUid',item_move->'uid','receivedUid',received_uid,'from',item_move->'from','reservedDiagnostic',true))::text);
              -- native-item-participant-written
            END LOOP;
            """;
        return new("CREATE TEMP TABLE compat_trade_removed (LIKE dfo_inventory.dfo_character_inventory);",$"item_moves jsonb := '{encoded}'; item_move jsonb; received_uid bigint;",validate,apply);
    }

    internal async Task VerifyReceipt(IReadOnlyDictionary<ushort,NativeTradeSelection> owners,string operation,string intentHash,Func<string,CancellationToken,Task<string>> execute,CancellationToken token)
    {
        var plan=Prepared??=NativeTradeInventoryPlan.Build(first.View,second.View,firstLines,secondLines,catalog.Resolve);
        string text=await execute($"select json_build_object('actor',character_id,'account',account_id,'slot',slot_index,'item',item_id,'delta',count_delta,'payload',payload_json::jsonb) from dfo_inventory.inventory_audit_log where action_name='compat_reserved_trade_item_v47' and session_id='{operation}';",token);
        var rows=text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(line=>{using var doc=JsonDocument.Parse(line);return doc.RootElement.Clone();}).ToArray();
        if(rows.Length!=plan.Moves.Count*2)throw new InvalidDataException("Native item receipt is incomplete");
        var identities=new Dictionary<long,long>();
        foreach(var move in plan.Moves)
        {
            var pair=rows.Where(r=>r.GetProperty("payload").GetProperty("sourceUid").GetInt64()==move.Original.Uid).ToArray();
            if(pair.Length!=2)throw new InvalidDataException("Native item receipt repeats a source identity");
            long received=pair[0].GetProperty("payload").GetProperty("receivedUid").GetInt64();
            if(received<=0||move.NeedsIdentity&&(first.View.Items.Concat(second.View.Items).Any(i=>i.Uid==received))||
               !move.NeedsIdentity&&received!=(move.MergeInto?.Uid??move.Original.Uid)||identities.ContainsValue(received))
                throw new InvalidDataException("Native item receipt identity differs");
            foreach(var row in pair)
            {
                var payload=row.GetProperty("payload");int actor=row.GetProperty("actor").GetInt32();bool outgoing=actor==move.From;
                if(actor!=move.From&&actor!=move.To||row.GetProperty("account").GetInt64()!=owners[outgoing?move.From:move.To].Account||
                    row.GetProperty("slot").GetInt16()!=(outgoing?move.Original.Slot:move.Destination)||row.GetProperty("item").GetInt32()!=move.Original.Item||row.GetProperty("delta").GetInt64()!=(outgoing?-(long)move.Count:move.Count)||
                    payload.GetProperty("operationId").GetString()!=operation||payload.GetProperty("intentHash").GetString()!=intentHash||payload.GetProperty("receivedUid").GetInt64()!=received||payload.GetProperty("uid").GetInt64()!=(outgoing?move.Original.Uid:received))
                    throw new InvalidDataException("Native item receipt does not match the frozen quote");
            }
            if(pair.Select(r=>r.GetProperty("actor").GetInt32()).Distinct().Count()!=2)throw new InvalidDataException("Native item receipt lacks a participant");
            identities.Add(move.Original.Uid,received);
        }
        CommittedIdentities=identities;
    }

    private static void VerifyFrozen(NativeItemInventory frozen,NativeItemInventory current)
    {
        if(JsonElement.DeepEquals(frozen.Snapshot,current.Snapshot))return;
        var before=frozen.Snapshot.EnumerateArray().ToDictionary(row=>row.GetProperty("uid").GetInt64());
        var after=current.Snapshot.EnumerateArray().ToDictionary(row=>row.GetProperty("uid").GetInt64());
        var differences=new List<string>();
        foreach(long uid in before.Keys.Union(after.Keys).Order()){
            if(!before.TryGetValue(uid,out var old)||!after.TryGetValue(uid,out var now)){differences.Add($"{uid}:membership");continue;}
            var fields=old.EnumerateObject().Where(p=>!now.TryGetProperty(p.Name,out var value)||!JsonElement.DeepEquals(p.Value,value)).Select(p=>p.Name).ToArray();
            if(fields.Length>0)differences.Add($"{uid}:{string.Join(',',fields)}");
        }
        // Field names identify native save normalization without logging item cores or account credentials.
        throw new InvalidDataException($"Frozen native inventory changed before submission; actor={frozen.View.Actor}; rows={differences.Count}; {string.Join(';',differences.Take(12))}");
    }

    internal static string SnapshotExpression(ushort actor)=>$$"""
        (SELECT coalesce(jsonb_agg(jsonb_build_object('uid',i.item_uid,'list',i.list_type,'slot',i.slot_index,'core',encode(i.item_core,'hex'),'variants',encode(i.custom_ability_variants,'hex'),'created',i.created_at,
          'feature',(SELECT to_jsonb(f) FROM dfo_inventory.character_equipment_features f WHERE f.item_uid=i.item_uid),
          'locked',EXISTS(SELECT 1 FROM dfo_inventory.character_item_locks l WHERE l.character_id=i.character_id AND l.inventory_list_type=i.list_type AND l.slot=i.slot_index),
          'rental',EXISTS(SELECT 1 FROM dfo_inventory.character_rental_items r WHERE r.character_id=i.character_id AND r.inventory_template_id=(get_byte(i.item_core,1)::bigint+get_byte(i.item_core,2)::bigint*256+get_byte(i.item_core,3)::bigint*65536+get_byte(i.item_core,4)::bigint*16777216)),
          'avatar',EXISTS(SELECT 1 FROM dfo_inventory.character_avatar_detail a
              WHERE a.item_uid=i.item_uid AND a.character_id=i.character_id AND
                a.item_id=(get_byte(i.item_core,1)::bigint+get_byte(i.item_core,2)::bigint*256+
                    get_byte(i.item_core,3)::bigint*65536+get_byte(i.item_core,4)::bigint*16777216))) ORDER BY i.item_uid),'[]'::jsonb)
        FROM dfo_inventory.dfo_character_inventory i WHERE i.character_id={{actor}})
        """;
}
