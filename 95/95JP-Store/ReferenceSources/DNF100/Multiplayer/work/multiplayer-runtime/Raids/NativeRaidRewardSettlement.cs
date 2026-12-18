using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativeRaidMainAward(short Slot,long? Uid,string Core,string? Variants);
internal sealed record NativeRaidCurrencyAward(int Template,int Granted,int AccountLimit,int CharacterLimit,
    int AccountEarned,int CharacterEarned,short? Slot,int Balance);
internal sealed record NativeRaidSettlementResult(int Phase,int Container,int CardStyle,NativeRaidMainAward[] Main,
    NativeRaidCurrencyAward? Currency);
internal sealed record RaidRewardPresentation100(RaidPlannedReward100[] Cards,uint ClearSeconds);
internal sealed record UnclaimedRaidAward(NativeRaidEntryReceipt Receipt,int Phase);

internal sealed partial class NativeRaidEntryStore
{
    private sealed record OzmaRewardSeats(Guid Source,NativeTradeSelection[] Seats,bool Prepared);

    internal async Task<UnclaimedRaidAward[]> ReadUnclaimedRaidAwards(NativeTradeSelection owner,byte channel,CancellationToken token)
    {
        if(!owner.Valid||channel is not (67 or 76))return [];
        bool ozma=channel==76;
        string plans=ozma?"ozma_phase_clears":"sirocco_phase_rewards";
        string prizes=ozma?"reward_prizes":"prizes";
        string claims=ozma?"ozma_reward_claims":"sirocco_reward_claims";
        string data=await execute($"""
            SELECT coalesce(jsonb_agg(jsonb_build_object('receipt',r.receipt,'phase',r.phase)
              ORDER BY r.admitted_at,r.phase),'[]'::jsonb)
              FROM (SELECT a.receipt,a.admitted_at,p.phase FROM dnf100_raid_entry.{plans} p
                JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid
                WHERE (a.receipt->>'channel')::int={channel}
                  AND p.{prizes} @> jsonb_build_array(jsonb_build_object('owner',{SqlJson(owner)}))
                  AND NOT EXISTS (SELECT 1 FROM dnf100_raid_entry.{claims} c
                    WHERE c.raid=p.raid AND c.phase=p.phase AND c.actor={owner.Actor})
                ORDER BY a.admitted_at,p.phase LIMIT 4) r;
            """,token);
        return JsonSerializer.Deserialize<UnclaimedRaidAward[]>(data,Json)??[];
    }

    internal async Task<RaidRewardPresentation100?> ReadRaidRewardCards(NativeRaidEntryReceipt receipt,int phase,CancellationToken token)
    {
        if(receipt.Channel is not (67 or 76)||phase is not (1 or 2))return null;
        bool ozma=receipt.Channel==76;
        if(ozma&&!await PrepareOzmaRewards(receipt,phase,token))return null;
        string table=ozma?"ozma_phase_clears":"sirocco_phase_rewards";
        string prizes=ozma?"reward_prizes":"prizes";
        string clockJoin=ozma?"JOIN dnf100_raid_entry.ozma_phase_starts s ON s.raid=p.raid AND s.phase=1 AND s.started_at<=p.cleared_at":string.Empty;
        string seconds=ozma?"floor(extract(epoch FROM p.cleared_at-s.started_at))::bigint":"2";
        string data=await execute($"""
            SELECT jsonb_build_object('cards',p.{prizes},'clearSeconds',{seconds}) FROM dnf100_raid_entry.{table} p
              JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid {clockJoin}
              WHERE p.raid='{receipt.Instance:D}' AND p.phase={phase} AND a.receipt={SqlJson(receipt)} AND p.{prizes} IS NOT NULL;
            """,token);
        return string.IsNullOrWhiteSpace(data)?null:JsonSerializer.Deserialize<RaidRewardPresentation100>(data,Json);
    }

    internal async Task<NativeRaidSettlementResult?> SettleRaidReward(NativeRaidEntryReceipt receipt,int phase,
        NativeRaidEntryOwner recipient,int expansion,CancellationToken token,Action<string>? onDeferred=null)
    {
        var owner=recipient.Selection;
        NativeRaidSettlementResult? Deferred(string reason){onDeferred?.Invoke(reason);return null;}
        if(receipt.Channel is not (67 or 76)||phase is not (1 or 2)||!receipt.Roster.Contains(owner))
            return Deferred("not-on-paid-roster");
        if(await owners.CaptureReleasedSelection(recipient.Connection,owner,token) is not {} released)
            return Deferred("native-selection-not-released");
        bool ozma=receipt.Channel==76;
        if(ozma&&!await PrepareOzmaRewards(receipt,phase,token))return Deferred("phase-not-prepared");
        string phaseTable=ozma?"ozma_phase_clears":"sirocco_phase_rewards";
        string claimTable=ozma?"ozma_reward_claims":"sirocco_reward_claims";
        string prizes=ozma?"reward_prizes":"prizes";
        string frozen=await execute($"""
            SELECT jsonb_build_object('award',(
                SELECT item FROM jsonb_array_elements(p.{prizes}) item WHERE item->'owner'={SqlJson(owner)}),
                'settled',(SELECT result FROM dnf100_raid_entry.{claimTable}
                  WHERE raid=p.raid AND phase=p.phase AND actor={owner.Actor}))
            FROM dnf100_raid_entry.{phaseTable} p JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid
            WHERE p.raid='{receipt.Instance:D}' AND p.phase={phase} AND a.receipt={SqlJson(receipt)} AND p.{prizes} IS NOT NULL;
            """,token);
        if(string.IsNullOrWhiteSpace(frozen))return Deferred("frozen-plan-unavailable");
        using var document=JsonDocument.Parse(frozen);
        var prizeElement=document.RootElement.GetProperty("award");
        if(prizeElement.ValueKind==JsonValueKind.Null)return new(phase,0,0,[],null);
        var saved=document.RootElement.GetProperty("settled");
        if(saved.ValueKind!=JsonValueKind.Null)return saved.Deserialize<NativeRaidSettlementResult>(Json);
        var prize=prizeElement.Deserialize<RaidPlannedReward100>(Json);
        if(prize is null||prize.Owner!=owner||prize.Items.Length==0||(prize.Currency is null)!=(phase==1))
            throw new InvalidDataException("The raid claim does not match its frozen award");
        var inventory=await NativeItemTransaction.Capture(owner.Actor,expansion,execute,token,owner);
        var main=PlanRaidRewardMain(prize.Items,inventory.View);
        if(main is null)return Deferred("ordinary-bag-space");
        string currency=prize.Currency is {} coin?CurrencyWrites(receipt,owner,coin):"";
        string data=await execute($$"""
            BEGIN READ WRITE;
            CREATE FUNCTION pg_temp.settle_raid_reward() RETURNS jsonb LANGUAGE plpgsql AS $reward$
            DECLARE saved jsonb; result jsonb; currency_result jsonb; row jsonb; destination smallint; row_uid bigint;
              wallet_uid bigint; wallet_core bytea; wallet_slot smallint; balance integer; granted integer;
              period bigint; account_earned integer; character_earned integer;
              current_at timestamptz; stamp text;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              SELECT c.result INTO saved FROM dnf100_raid_entry.{{claimTable}} c
                WHERE raid='{{receipt.Instance:D}}' AND phase={{phase}} AND actor={{owner.Actor}};
              IF FOUND THEN RETURN saved; END IF;
              IF NOT EXISTS(
                SELECT 1 FROM dnf100_raid_entry.{{phaseTable}} p JOIN dnf100_raid_entry.admissions a ON a.instance=p.raid
                WHERE p.raid='{{receipt.Instance:D}}' AND p.phase={{phase}} AND a.receipt={{SqlJson(receipt)}}
                  AND p.{{prizes}} @> jsonb_build_array({{SqlJson(prizeElement)}}))
                THEN RETURN jsonb_build_object('deferred','frozen-award-changed'); END IF;
              {{Guard(owner,released,inventory)}}
              current_at := statement_timestamp();
              stamp := to_char(current_at AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
              FOR row IN SELECT * FROM jsonb_array_elements({{SqlJson(main)}}) LOOP
                destination := (row->>'slot')::smallint;
                row_uid := (row->>'uid')::bigint;
                IF row_uid IS NULL THEN
                  INSERT INTO dfo_inventory.dfo_character_inventory(character_id,list_type,slot_index,item_core,created_at,updated_at)
                  VALUES({{owner.Actor}},0,destination,decode(row->>'core','hex'),stamp,stamp);
                ELSE
                  UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(row->>'core','hex'),updated_at=stamp
                    WHERE character_id={{owner.Actor}} AND list_type=0 AND slot_index=destination AND item_uid=row_uid;
                  IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Raid award stack changed'; END IF;
                END IF;
              END LOOP;
              {{currency}}
              UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id={{owner.Account}};
              UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id={{owner.Actor}};
              result := jsonb_build_object('phase',{{phase}},'container',{{prize.Container}},'cardStyle',{{prize.CardStyle}},
                  'main',{{SqlJson(main)}},'currency',currency_result);
              INSERT INTO dnf100_raid_entry.{{claimTable}} VALUES('{{receipt.Instance:D}}',{{phase}},{{owner.Actor}},result);
              RETURN result;
            EXCEPTION WHEN SQLSTATE 'P1078' THEN RETURN jsonb_build_object('deferred',SQLERRM);
            END;
            $reward$;
            SELECT pg_temp.settle_raid_reward();
            COMMIT;
            """,token);
        if(string.IsNullOrWhiteSpace(data))return Deferred("transaction-returned-no-result");
        using var outcome=JsonDocument.Parse(data);
        return outcome.RootElement.TryGetProperty("deferred",out var reason)
            ?Deferred(reason.GetString()!):outcome.RootElement.Deserialize<NativeRaidSettlementResult>(Json);
    }

    private async Task<bool> PrepareOzmaRewards(NativeRaidEntryReceipt receipt,int phase,CancellationToken token)
    {
        string data=await execute($"""
            SELECT jsonb_build_object('source',c.source,'seats',c.reward_seats,'prepared',c.reward_prizes IS NOT NULL)
              FROM dnf100_raid_entry.ozma_phase_clears c JOIN dnf100_raid_entry.admissions a ON a.instance=c.raid
              WHERE c.raid='{receipt.Instance:D}' AND c.phase={phase} AND a.receipt={SqlJson(receipt)} AND c.reward_seats IS NOT NULL;
            """,token);
        if(string.IsNullOrWhiteSpace(data)||JsonSerializer.Deserialize<OzmaRewardSeats>(data,Json) is not {} eligible||
           eligible.Source==Guid.Empty||eligible.Seats.Distinct().Count()!=eligible.Seats.Length||
           !eligible.Seats.All(receipt.Roster.Contains))return false;
        if(eligible.Prepared)return true;

        var plan=catalog.ReadOzmaRewardCards().PlanRegular(phase,eligible.Seats);
        string result=await execute($"""
            BEGIN READ WRITE;
            UPDATE dnf100_raid_entry.ozma_phase_clears c SET reward_prizes=coalesce(c.reward_prizes,{SqlJson(plan)})
              FROM dnf100_raid_entry.admissions a
              WHERE c.raid='{receipt.Instance:D}' AND c.phase={phase} AND c.source='{eligible.Source:D}'
                AND c.reward_seats={SqlJson(eligible.Seats)} AND a.instance=c.raid AND a.receipt={SqlJson(receipt)}
              RETURNING true;
            COMMIT;
            """,token);
        return result.Trim()=="t";
    }

    private NativeRaidMainAward[]? PlanRaidRewardMain(RaidRewardItem100[] items,NativeTradeStockView inventory)
    {
        var occupied=inventory.Items.Where(item=>item.List==0).Select(item=>item.Slot).ToHashSet();
        var updates=new List<NativeRaidMainAward>();
        foreach(var item in items)
        {
            var definition=catalog.Resolve(item.Template);
            if(definition.DefaultList!=0||definition.AccountCommon||definition.Lifetime||definition.Rental||
               item.Quantity<=0)
                throw new InvalidDataException("Raid reward requires its native ordinary inventory family");
            var (first,last)=NativeTradeInventoryPlan.Range(definition.Kind,inventory.Expansion);
            byte[] prototype=catalog.DungeonRewardCore(definition,1);
            int remaining=item.Quantity;
            if(!definition.Instance)
            {
                foreach(var existing in inventory.Items.Where(row=>row.List==0&&row.Slot>=first&&row.Slot<=last&&
                            row.Item==item.Template&&!row.Locked&&!row.Rental&&!row.UnmappedDetails&&row.Variants is null).OrderBy(row=>row.Slot))
                {
                    var core=existing.Bytes;
                    if(!core.AsSpan(0,5).SequenceEqual(prototype.AsSpan(0,5))||
                       !core.AsSpan(9).SequenceEqual(prototype.AsSpan(9)))continue;
                    int prior=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(5));
                    if(prior<0||prior>=definition.StackLimit)continue;
                    int count=Math.Min(remaining,definition.StackLimit-prior);
                    BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),prior+count);
                    updates.Add(new(existing.Slot,existing.Uid,Convert.ToHexStringLower(core),existing.Variants));
                    remaining-=count;
                    if(remaining==0)break;
                }
            }
            for(short slot=first;slot<=last&&remaining>0;slot++)
            {
                if(!occupied.Add(slot))continue;
                int count=definition.Instance?1:Math.Min(remaining,definition.StackLimit);
                byte[] core=count==1?prototype:catalog.DungeonRewardCore(definition,count);
                updates.Add(new(slot,null,Convert.ToHexStringLower(core),null));
                remaining-=count;
            }
            if(remaining>0)return null;
        }
        return updates.ToArray();
    }

    internal bool MatchesRaidRewardReload(NativeTradeInventorySnapshot before,NativeTradeInventorySnapshot after,NativeRaidSettlementResult? result)
    {
        if(result is null||result.Main.Length==0)return before.Same(after);
        if(!before.Ready||!after.Ready||before.Expansion!=after.Expansion)return false;
        var expected=before.Rows.ToDictionary();
        foreach(var row in result.Main)
            expected[(ushort)row.Slot]=catalog.MainRow(row.Slot,Convert.FromHexString(row.Core),
                row.Variants is {} variants?Convert.FromHexString(variants):null);
        var reloaded=after.Rows.ToDictionary();
        return expected.Count==reloaded.Count&&expected.All(pair=>reloaded.TryGetValue(pair.Key,out var row)&&row.AsSpan().SequenceEqual(pair.Value));
    }

    internal bool ContainsRaidAward(NativeTradeInventorySnapshot after,NativeRaidSettlementResult result)
    {
        if(!after.Ready)return false;
        var rows=after.Rows.ToDictionary();
        return result.Main.All(item=>item.Slot>=3&&rows.TryGetValue((ushort)item.Slot,out var row)&&
            row.AsSpan().SequenceEqual(catalog.MainRow(item.Slot,Convert.FromHexString(item.Core),
                item.Variants is {} variants?Convert.FromHexString(variants):null)));
    }

    private string CurrencyWrites(NativeRaidEntryReceipt receipt,NativeTradeSelection owner,RaidRewardCurrency100 coin)
    {
        var definition=catalog.Resolve(coin.Template);
        if(definition.Kind!=3||definition.Instance||coin.Quantity<=0||coin.AccountLimit<coin.CharacterLimit||
           coin.CharacterLimit<coin.Quantity||definition.StackLimit<coin.Quantity)
            throw new InvalidDataException("Raid currency is outside the original account material terms");
        string core=Convert.ToHexStringLower(catalog.DungeonRewardCore(definition,1));
        return $$"""
            -- The native period changes on Thursday at 06:00 China time.
            period := extract(epoch FROM
              ((date_trunc('week',(current_at AT TIME ZONE 'Asia/Shanghai')-interval '3 days 6 hours')
                  +interval '3 days 6 hours') AT TIME ZONE 'Asia/Shanghai'))::bigint;
            SELECT CASE WHEN period_start=period THEN earned_count ELSE 0 END INTO account_earned
              FROM dfo_dungeon.raid_currency_accounts WHERE account_id={{owner.Account}} AND item_id={{coin.Template}} FOR UPDATE;
            SELECT CASE WHEN period_start=period THEN earned_count ELSE 0 END INTO character_earned
              FROM dfo_dungeon.raid_currency_characters WHERE character_id={{owner.Actor}} AND item_id={{coin.Template}} FOR UPDATE;
            PERFORM 1 FROM dfo_inventory.account_raid_materials WHERE account_id={{owner.Account}} ORDER BY item_uid FOR UPDATE;
            SELECT item_uid,slot_index,item_core INTO wallet_uid,wallet_slot,wallet_core
              FROM dfo_inventory.account_raid_materials WHERE account_id={{owner.Account}} AND row_kind=2
                AND substring(item_core FROM 2 FOR 4)=substring(decode('{{core}}','hex') FROM 2 FOR 4);
            balance := coalesce(get_byte(wallet_core,5)+256*get_byte(wallet_core,6)+65536*get_byte(wallet_core,7)+16777216*get_byte(wallet_core,8),0);
            account_earned := coalesce(account_earned,0);
            character_earned := coalesce(character_earned,0);
            granted := greatest(0,least({{coin.Quantity}},{{coin.AccountLimit}}-account_earned,
              {{coin.CharacterLimit}}-character_earned,{{definition.StackLimit}}-balance));
            IF granted>0 THEN
              balance := balance+granted;
              wallet_core := coalesce(wallet_core,decode('{{core}}','hex'));
              wallet_core := set_byte(set_byte(set_byte(set_byte(wallet_core,5,balance & 255),6,(balance >> 8) & 255),7,(balance >> 16) & 255),8,(balance >> 24) & 255);
              IF wallet_uid IS NULL THEN
                SELECT slot INTO wallet_slot FROM generate_series(0,63) slot
                  WHERE NOT EXISTS(SELECT 1 FROM dfo_inventory.account_raid_materials i WHERE i.account_id={{owner.Account}} AND i.slot_index=slot)
                  ORDER BY slot LIMIT 1;
                IF wallet_slot IS NULL THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Raid account material list is full'; END IF;
                INSERT INTO dfo_inventory.account_raid_materials(account_id,slot_index,item_core,row_kind)
                  VALUES({{owner.Account}},wallet_slot,wallet_core,2);
              ELSE
                UPDATE dfo_inventory.account_raid_materials SET item_core=wallet_core,updated_at=stamp
                  WHERE account_id={{owner.Account}} AND item_uid=wallet_uid AND slot_index=wallet_slot;
                IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Raid account material slot changed'; END IF;
              END IF;
            END IF;
            INSERT INTO dfo_dungeon.raid_currency_accounts VALUES({{owner.Account}},{{coin.Template}},period,account_earned+granted)
              ON CONFLICT(account_id,item_id) DO UPDATE SET period_start=excluded.period_start,earned_count=excluded.earned_count;
            INSERT INTO dfo_dungeon.raid_currency_characters VALUES({{owner.Actor}},{{coin.Template}},period,character_earned+granted)
              ON CONFLICT(character_id,item_id) DO UPDATE SET period_start=excluded.period_start,earned_count=excluded.earned_count;
            INSERT INTO dfo_dungeon.raid_currency_receipts
              (account_id,character_id,payment_operation_id,phase,operation_id,item_id,period_start,granted)
              VALUES({{owner.Account}},{{owner.Actor}},'{{receipt.Instance:D}}',1,gen_random_uuid(),{{coin.Template}},period,granted);
            currency_result := jsonb_build_object('template',{{coin.Template}},'granted',granted,'accountLimit',{{coin.AccountLimit}},
              'characterLimit',{{coin.CharacterLimit}},'accountEarned',account_earned+granted,
              'characterEarned',character_earned+granted,'slot',wallet_slot,'balance',balance);
            """;
    }
}
