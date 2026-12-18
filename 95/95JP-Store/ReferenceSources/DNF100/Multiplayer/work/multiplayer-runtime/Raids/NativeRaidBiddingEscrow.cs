using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativeRaidAuctionLot(Guid Raid,byte Index,int Template,int Count,int OpeningGold,int Gold,long? WinnerAccount,
    ushort? WinnerActor,long Revision,DateTimeOffset Deadline,bool Closed,string? WinnerName=null);
internal sealed record NativeRaidAuctionAward(RaidBiddingClient100Wire.Item Item,int OpeningGold);
internal sealed record NativeRaidAuctionPlan(Guid Raid,int Chaos,DateTimeOffset OpensAt,NativeRaidAuctionAward[] Lots);
internal sealed record NativeRaidBidReceipt(NativeRaidAuctionLot Lot,int Debited,int WalletRefund,long? RefundMail,
    int? BidderBalance=null,int? PreviousBalance=null);
internal sealed record NativeRaidAuctionSettlement(int Gold,int Fee,int Remainder,int Share,long? PrizeMail,int Dividends);
internal readonly record struct NativeRaidWalletOwner(Guid Connection,NativeTradeSelection Selection,int CarryLimit,bool ReadNativeUpgrade=false);

internal sealed class NativeRaidBiddingEscrow(Func<string,CancellationToken,Task<string>> execute,
    NativeGoldTradeStore owners,NativeTradeItemCatalog catalog,OzmaBiddingRules rules,Func<int,int>? nextRoll=null)
{
    private sealed record Wallet(NativeRaidWalletOwner Owner,NativeReleasedSelection Release,NativeItemInventory Inventory,
        long Uid,string Core,int Gold,int? StoredLimit);
    private sealed record ExpiredLot(Guid Raid,byte Index);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private const string LotProjection="""
        jsonb_build_object('raid',lot_row.raid,'index',lot_row.lot_index,'template',lot_row.template,'count',lot_row.quantity,
            'openingGold',lot_row.opening_gold,'gold',lot_row.gold,'winnerAccount',lot_row.winner_account,'winnerActor',lot_row.winner_actor,
            'winnerName',(SELECT convert_from(coalesce(nullif(name_bytes,''::bytea),name),'GBK')
                FROM dfo_identity.dfo_characters WHERE account_id=lot_row.winner_account AND character_id=lot_row.winner_actor),
            'revision',lot_row.revision,'deadline',lot_row.deadline,'closed',lot_row.settlement IS NOT NULL)
        """;
    private const string PlanProjection="""
        jsonb_build_object('raid',run_row.raid,'chaos',run_row.chaos,'opensAt',run_row.opens_at,'lots',run_row.planned_lots)
        """;
    private const string Schema="""
        BEGIN READ WRITE;
        SELECT pg_advisory_xact_lock(100100,76);
        CREATE SCHEMA IF NOT EXISTS dnf100_raid_bidding;
        CREATE TABLE IF NOT EXISTS dnf100_raid_bidding.runs(
            raid uuid PRIMARY KEY, chaos smallint NOT NULL CHECK(chaos BETWEEN 1 AND 3),
            seats jsonb NOT NULL, terms jsonb NOT NULL, fee_bps integer NOT NULL CHECK(fee_bps BETWEEN 0 AND 9999));
        ALTER TABLE dnf100_raid_bidding.runs ADD COLUMN IF NOT EXISTS planned_lots jsonb;
        ALTER TABLE dnf100_raid_bidding.runs ADD COLUMN IF NOT EXISTS opens_at timestamptz;
        ALTER TABLE dnf100_raid_bidding.runs ADD COLUMN IF NOT EXISTS break_seconds integer CHECK(break_seconds>0);
        CREATE TABLE IF NOT EXISTS dnf100_raid_bidding.lots(
            raid uuid NOT NULL REFERENCES dnf100_raid_bidding.runs(raid), lot_index smallint NOT NULL CHECK(lot_index BETWEEN 0 AND 4),
            template integer NOT NULL CHECK(template>0), quantity integer NOT NULL CHECK(quantity>0),
            opening_gold integer NOT NULL CHECK(opening_gold>0), deadline timestamptz NOT NULL, award jsonb NOT NULL,
            winner_account bigint, winner_actor integer, gold integer NOT NULL DEFAULT 0, revision bigint NOT NULL DEFAULT 0,
            settlement jsonb, PRIMARY KEY(raid,lot_index),
            CHECK((winner_account IS NULL AND winner_actor IS NULL AND gold=0)
               OR (winner_account>0 AND winner_actor>0 AND gold>=opening_gold)));
        ALTER TABLE dnf100_raid_bidding.lots ADD COLUMN IF NOT EXISTS settled_at timestamptz;
        CREATE UNIQUE INDEX IF NOT EXISTS one_active_lot_per_raid ON dnf100_raid_bidding.lots(raid) WHERE settlement IS NULL;
        CREATE TABLE IF NOT EXISTS dnf100_raid_bidding.bids(
            operation uuid PRIMARY KEY, fingerprint text NOT NULL, receipt jsonb NOT NULL);
        COMMIT;
        """;

    internal Task Initialize(CancellationToken token)=>execute(Schema,token);

    internal async Task<Dictionary<ushort,ushort>> UnreadMail(IReadOnlyList<NativeTradeSelection> recipients,CancellationToken token)
    {
        if(recipients.Count==0)return [];
        string seats=string.Join(",",recipients.Select(s=>FormattableString.Invariant($"({s.Account},{s.Actor})")));
        string rows=await execute($"""
            SELECT jsonb_object_agg(s.actor,least(32767,(
                SELECT count(*) FROM dfo_mail.mailbox_recipients r
                JOIN dfo_mail.dfo_mailbox_messages m USING(message_id)
                WHERE r.character_id=s.actor AND m.receiver_account_id=s.account AND m.receiver_character_id=s.actor
                  AND r.folder=0 AND r.deleted_flag=0 AND r.read_flag=0 AND
                  (m.unlimited_flag<>0 OR nullif(m.expire_at,'') IS NULL OR
                   m.expire_at>to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS')))))
            FROM (VALUES {seats}) s(account,actor);
            """,token);
        return JsonSerializer.Deserialize<Dictionary<ushort,ushort>>(rows,Json)??throw new InvalidDataException("Missing raid recipients' unread mail counts");
    }

    internal async Task<int> RecoverExpiredLots(CancellationToken token)
    {
        var rows=await execute("""
            SELECT coalesce(jsonb_agg(to_jsonb(due)),'[]'::jsonb)
            FROM (SELECT raid,lot_index AS index FROM dnf100_raid_bidding.lots
                  WHERE settlement IS NULL AND deadline<=clock_timestamp()
                  ORDER BY deadline,raid,lot_index LIMIT 32) due;
            """,token);
        var expired=JsonSerializer.Deserialize<ExpiredLot[]>(rows,Json)??throw new InvalidDataException("Invalid Ozma auction recovery scan");
        int settled=0;
        foreach(var lot in expired)
            if(await Settle(lot.Raid,lot.Index,token) is not null)settled++;
        return settled;
    }

    internal async Task Sweep(Action<object> diagnostic,CancellationToken token)
    {
        using var clock=new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            do
            {
                try
                {
                    int settled=await RecoverExpiredLots(token);
                    if(settled>0)diagnostic(new{kind="ozma-auction-expired-lots-recovered",settled});
                }
                catch(Exception error)when(!token.IsCancellationRequested&&error is IOException or OperationCanceledException)
                {
                    diagnostic(new{kind="ozma-auction-recovery-retry",error=error.GetType().Name});
                }
            }while(await clock.WaitForNextTickAsync(token));
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }

    // Freeze the server-selected awards before publishing the post-clear item list.
    internal async Task<NativeRaidAuctionPlan?> PrepareClearedAuction(Guid raid,int chaos,
        IReadOnlyList<NativeTradeSelection> roster,int feeBps,CancellationToken token)
    {
        if(raid==Guid.Empty||chaos is <0 or >3||roster.Count is <1 or >RaidBiddingClient100Wire.MaximumMembers||
           roster.Any(s=>!s.Valid)||roster.Select(s=>s.Account).Distinct().Count()!=roster.Count||
           roster.Select(s=>s.Actor).Distinct().Count()!=roster.Count||feeBps is <0 or >=10_000)
            throw new InvalidDataException("Ozma auction does not have a valid raid or roster");
        if(chaos==0)return null;
        var seats=roster.OrderBy(s=>s.Account).ToArray();
        // Recovery reads the original draw without consulting RNG or item metadata again.
        var existing=await Transaction<NativeRaidAuctionPlan>($$"""
            DECLARE run_row dnf100_raid_bidding.runs%rowtype;
            BEGIN
              SELECT * INTO run_row FROM dnf100_raid_bidding.runs WHERE raid='{{raid:D}}' AND chaos={{chaos}} AND
                  seats={{SqlJson(seats)}} AND terms={{Terms}} AND fee_bps={{feeBps}} AND planned_lots IS NOT NULL;
              IF NOT FOUND THEN RETURN NULL; END IF;
              RETURN {{PlanProjection}};
            END;
            """,token);
        if(existing is not null)return existing;
        var lots=rules.Draw(chaos,nextRoll??RandomNumberGenerator.GetInt32).Select(item=>
        {
            int openingGold=catalog.RaidOpeningGold(item.Template);
            _=rules.Client.MinimumOffer(openingGold,0);
            return new{Item=item,OpeningGold=openingGold,Award=catalog.StackRewardAttachment(item.Template,item.Count)};
        }).ToArray();
        string eligibility=string.Join(" AND ",seats.Select(s=>s.ExistsSql));
        return await Transaction<NativeRaidAuctionPlan>($$"""
            DECLARE run_row dnf100_raid_bidding.runs%rowtype; cleared timestamptz;
              frozen_seats jsonb := {{SqlJson(seats)}}; frozen_terms jsonb := {{Terms}};
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,76);
              IF NOT ({{eligibility}}) THEN RETURN NULL; END IF;
              SELECT cleared_at INTO cleared FROM dnf100_raid_entry.ozma_phase_clears WHERE raid='{{raid:D}}' AND phase=2
                  AND chaos={{chaos}} AND auction_seats=frozen_seats;
              IF NOT FOUND THEN RETURN NULL; END IF;
              INSERT INTO dnf100_raid_bidding.runs(raid,chaos,seats,terms,fee_bps,planned_lots,opens_at,break_seconds)
                VALUES('{{raid:D}}',{{chaos}},frozen_seats,frozen_terms,{{feeBps}},{{SqlJson(lots)}},
                    cleared+make_interval(secs=>{{rules.StartDelay}}),{{rules.BreakTime}}) ON CONFLICT DO NOTHING;
              SELECT * INTO run_row FROM dnf100_raid_bidding.runs WHERE raid='{{raid:D}}' AND chaos={{chaos}} AND
                  seats=frozen_seats AND terms=frozen_terms AND fee_bps={{feeBps}} AND planned_lots IS NOT NULL;
              IF NOT FOUND THEN RETURN NULL; END IF;
              RETURN {{PlanProjection}};
            END;
            """,token);
    }

    internal async Task<NativeRaidAuctionLot?> OpenLot(Guid raid,byte index,CancellationToken token)
    {
        if(raid==Guid.Empty||index>=RaidBiddingClient100Wire.MaximumItems)return null;
        return await Transaction<NativeRaidAuctionLot>($$"""
            DECLARE lot_row dnf100_raid_bidding.lots%rowtype; run_row dnf100_raid_bidding.runs%rowtype;
              next_award jsonb; opening_time timestamptz; previous_settled timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,76);
              SELECT * INTO lot_row FROM dnf100_raid_bidding.lots WHERE raid='{{raid:D}}' AND lot_index={{index}};
              IF FOUND THEN RETURN {{LotProjection}}; END IF;
              SELECT * INTO run_row FROM dnf100_raid_bidding.runs WHERE raid='{{raid:D}}';
              IF NOT FOUND OR run_row.planned_lots IS NULL THEN RETURN NULL; END IF;
              next_award := run_row.planned_lots->{{index}};
              IF next_award IS NULL THEN RETURN NULL; END IF;
              IF {{index}}=0 THEN opening_time := run_row.opens_at;
              ELSE
                SELECT settled_at INTO previous_settled FROM dnf100_raid_bidding.lots
                  WHERE raid='{{raid:D}}' AND lot_index={{index}}-1 AND settlement IS NOT NULL;
                IF NOT FOUND THEN RETURN NULL; END IF;
                opening_time := previous_settled+make_interval(secs=>run_row.break_seconds);
              END IF;
              IF opening_time IS NULL OR clock_timestamp()<opening_time OR
                   EXISTS(SELECT 1 FROM dnf100_raid_bidding.lots WHERE raid='{{raid:D}}' AND settlement IS NULL) THEN RETURN NULL; END IF;
              INSERT INTO dnf100_raid_bidding.lots(raid,lot_index,template,quantity,opening_gold,deadline,award)
                  VALUES('{{raid:D}}',{{index}},(next_award->'item'->>'template')::integer,(next_award->'item'->>'count')::integer,
                    (next_award->>'openingGold')::integer,clock_timestamp()+make_interval(secs=>(run_row.terms->>'windowSeconds')::integer),
                    next_award->'award') RETURNING * INTO lot_row;
              RETURN {{LotProjection}};
            END;
            """,token);
    }

    internal async Task<NativeRaidBidReceipt?> Bid(Guid operation,NativeRaidAuctionLot shown,NativeRaidWalletOwner bidder,
        RaidBiddingClient100Wire.BidRequest request,NativeRaidWalletOwner? releasedPrevious,CancellationToken token)
    {
        if(operation==Guid.Empty||shown.Raid==Guid.Empty||shown.Closed||request.Gold<=0||
           !bidder.ReadNativeUpgrade&&request.Gold>bidder.CarryLimit||
           bidder.Selection.Account==shown.WinnerAccount||bidder.Selection.Actor==shown.WinnerActor||
           releasedPrevious is {} previous&&(previous.Selection.Account!=shown.WinnerAccount||previous.Selection.Actor!=shown.WinnerActor))
            return null;
        if(rules.Client.MinimumOffer(shown.OpeningGold,shown.Gold) is not {} minimum||
           request.Gold<minimum||!request.Manual&&request.Gold!=minimum)return null;

        string intent=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new{shown.Raid,shown.Index,shown.Revision,request,bidder.Selection},Json)));
        var prior=await ReadReceipt(operation,intent,token);
        if(prior is not null)return prior;
        if(await Capture(bidder,token) is not {} debitWallet||debitWallet.Gold<request.Gold)
            return await ReadReceipt(operation,intent,token);
        Wallet? creditWallet=null;
        if(releasedPrevious is {} released)
        {
            creditWallet=await Capture(released,token);
            if(creditWallet is null)return await ReadReceipt(operation,intent,token);
        }
        int refund=creditWallet is not null&&(long)creditWallet.Gold+shown.Gold<=creditWallet.Owner.CarryLimit?shown.Gold:0;
        var wallets=creditWallet is null?new[]{debitWallet}:new[]{debitWallet,creditWallet}.OrderBy(w=>w.Owner.Selection.Account).ToArray();
        string validate=string.Join(Environment.NewLine,wallets.Select(GuardWallet));
        string debit=WriteWallet(debitWallet,debitWallet.Gold-request.Gold);
        string credit=refund==0?string.Empty:WriteWallet(creditWallet!,creditWallet!.Gold+refund);
        var identity=bidder.Selection;
        string recipient=SqlJson(new[]{identity});
        return await Transaction<NativeRaidBidReceipt>($$"""
            DECLARE lot_row dnf100_raid_bidding.lots%rowtype; run_row dnf100_raid_bidding.runs%rowtype;
              old dnf100_raid_bidding.bids%rowtype; receipt jsonb; refund_mail bigint; arrived timestamptz;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,76);
              SELECT * INTO old FROM dnf100_raid_bidding.bids WHERE operation='{{operation:D}}';
              IF FOUND THEN
                IF old.fingerprint<>'{{intent}}' THEN RAISE EXCEPTION 'Conflicting Ozma bid operation'; END IF;
                RETURN old.receipt;
              END IF;
              SELECT * INTO lot_row FROM dnf100_raid_bidding.lots WHERE raid='{{shown.Raid:D}}' AND lot_index={{shown.Index}} FOR UPDATE;
              SELECT * INTO run_row FROM dnf100_raid_bidding.runs WHERE raid='{{shown.Raid:D}}';
              IF lot_row.raid IS NULL OR lot_row.settlement IS NOT NULL OR lot_row.revision<>{{shown.Revision}} OR lot_row.template<>{{shown.Template}} OR lot_row.quantity<>{{shown.Count}} OR
                 lot_row.opening_gold<>{{shown.OpeningGold}} OR lot_row.gold<>{{shown.Gold}} OR
                 lot_row.winner_account IS DISTINCT FROM {{NullableSql(shown.WinnerAccount)}}::bigint OR
                 lot_row.winner_actor IS DISTINCT FROM {{NullableSql(shown.WinnerActor)}}::integer OR
                 run_row.terms<>{{Terms}} OR NOT (run_row.seats @> {{recipient}}) THEN RETURN NULL; END IF;
              {{validate}}
              arrived := clock_timestamp();
              IF lot_row.deadline<=arrived THEN RETURN NULL; END IF;
              {{debit}}
              {{credit}}
              IF lot_row.gold>0 AND {{refund}}=0 THEN
                refund_mail := pg_temp.raid_bidding_mail(lot_row.winner_account,lot_row.winner_actor,lot_row.gold,
                  '奥兹玛竞拍退款','raid-bid-refund:{{operation:D}}',(run_row.terms->>'mailDays')::integer,NULL,NULL,0);
              END IF;
              -- raid-bid-after-refund
              UPDATE dnf100_raid_bidding.lots SET gold={{request.Gold}},winner_account={{identity.Account}},winner_actor={{identity.Actor}},
                  revision=revision+1,deadline=arrived+make_interval(secs=>(run_row.terms->>'waitTime')::integer)
                WHERE raid=lot_row.raid AND lot_index=lot_row.lot_index RETURNING * INTO lot_row;
              receipt := jsonb_build_object('lot',{{LotProjection}},'debited',{{request.Gold}},'walletRefund',{{refund}},'refundMail',refund_mail,
                'bidderBalance',{{debitWallet.Gold-request.Gold}},'previousBalance',{{NullableSql(creditWallet?.Gold+refund)}}::integer);
              INSERT INTO dnf100_raid_bidding.bids VALUES('{{operation:D}}','{{intent}}',receipt);
              RETURN receipt;
            EXCEPTION WHEN SQLSTATE 'P1076' THEN RETURN NULL;
            END;
            """,token,enableMail:true);
    }

    internal Task<NativeRaidAuctionSettlement?> Settle(Guid raid,byte index,CancellationToken token)=>Transaction<NativeRaidAuctionSettlement>($$"""
        DECLARE lot_row dnf100_raid_bidding.lots%rowtype; run_row dnf100_raid_bidding.runs%rowtype; seat jsonb;
          fee integer := 0; rest integer := 0; share integer := 0; prize bigint; dividends integer := 0;
        BEGIN
          PERFORM pg_advisory_xact_lock(100100,76);
          SELECT * INTO lot_row FROM dnf100_raid_bidding.lots WHERE raid='{{raid:D}}' AND lot_index={{index}} FOR UPDATE;
          IF NOT FOUND OR lot_row.deadline>clock_timestamp() THEN RETURN NULL; END IF;
          IF lot_row.settlement IS NOT NULL THEN RETURN lot_row.settlement; END IF;
          SELECT * INTO STRICT run_row FROM dnf100_raid_bidding.runs WHERE raid=lot_row.raid;
          IF lot_row.gold>0 THEN
            fee := lot_row.gold::bigint*run_row.fee_bps/10000;
            share := (lot_row.gold-fee)/jsonb_array_length(run_row.seats);
            rest := lot_row.gold-fee-share*jsonb_array_length(run_row.seats);
            prize := pg_temp.raid_bidding_mail(lot_row.winner_account,lot_row.winner_actor,0,'奥兹玛竞拍所得',
                'raid-bid-prize:'||lot_row.raid||':'||lot_row.lot_index,(run_row.terms->>'mailDays')::integer,lot_row.award,lot_row.template,lot_row.quantity);
            IF share>0 THEN
              FOR seat IN SELECT value FROM jsonb_array_elements(run_row.seats) LOOP
                PERFORM pg_temp.raid_bidding_mail((seat->>'account')::bigint,(seat->>'actor')::integer,share,'奥兹玛竞拍分红',
                    'raid-bid-share:'||lot_row.raid||':'||lot_row.lot_index||':'||(seat->>'actor'),(run_row.terms->>'mailDays')::integer,NULL,NULL,0);
                dividends := dividends+1;
              END LOOP;
            END IF;
          END IF;
          -- raid-bid-after-awards
          lot_row.settlement := jsonb_build_object('gold',lot_row.gold,'fee',fee,'remainder',rest,'share',share,'prizeMail',prize,'dividends',dividends);
          UPDATE dnf100_raid_bidding.lots SET settlement=lot_row.settlement,settled_at=clock_timestamp()
            WHERE raid=lot_row.raid AND lot_index=lot_row.lot_index;
          RETURN lot_row.settlement;
        EXCEPTION WHEN SQLSTATE 'P1076' THEN RETURN NULL;
        END;
        """,token,enableMail:true);

    private async Task<Wallet?> Capture(NativeRaidWalletOwner bidder,CancellationToken token)
    {
        if(!bidder.Selection.Valid||bidder.CarryLimit<=0||
           await owners.CaptureReleasedSelection(bidder.Connection,bidder.Selection,token) is not {} release)return null;
        int? storedLimit=null;
        if(bidder.ReadNativeUpgrade)
        {
            string result=await execute($"SELECT {NativeCarryLimit(bidder.Selection.Actor)};",token);
            if(!int.TryParse(result.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int limit))return null;
            storedLimit=limit;
            bidder=bidder with{CarryLimit=Math.Max(bidder.CarryLimit,limit)};
        }
        var inventory=await NativeItemTransaction.Capture(bidder.Selection.Actor,0,execute,token,bidder.Selection);
        var wallet=inventory.View.Items.Single(i=>i.List==0&&i.Slot==0);
        byte[] core=wallet.Bytes;
        int gold=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(5));
        if(core.Length!=99||!core.AsSpan(0,5).SequenceEqual(new byte[]{11,0,0,0,0})||gold<0||gold>bidder.CarryLimit)return null;
        return new(bidder,release,inventory,wallet.Uid,wallet.Core,gold,storedLimit);
    }

    private static string NativeCarryLimit(ushort actor)=>
        $"coalesce((SELECT gold_carry_limit FROM dfo_economy.character_gold_limits WHERE character_id={actor}),0)";

    private static string GuardWallet(Wallet wallet)
    {
        var s=wallet.Owner.Selection;var release=wallet.Release;
        string carryGuard=wallet.StoredLimit is {} limit?$$"""
            PERFORM 1 FROM dfo_economy.character_gold_limits WHERE character_id={{s.Actor}} FOR UPDATE;
            IF {{NativeCarryLimit(s.Actor)}}<>{{limit}}
              THEN RAISE EXCEPTION USING ERRCODE='P1076', MESSAGE='Native raid bidder carry limit changed'; END IF;
            """:string.Empty;
        return $$"""
            PERFORM 1 FROM dfo_platform.persistence_accounts WHERE account_id={{s.Account}} FOR UPDATE;
            PERFORM 1 FROM dfo_platform.persistence_characters WHERE character_id={{s.Actor}} FOR UPDATE;
            PERFORM 1 FROM dfo_identity.account_lifecycle_owners WHERE account_id={{s.Account}} FOR UPDATE;
            PERFORM 1 FROM dfo_identity.dfo_characters WHERE character_id={{s.Actor}} AND account_id={{s.Account}} FOR UPDATE;
            {{carryGuard}}
            IF NOT ({{s.ExistsSql}}) OR NOT EXISTS(SELECT 1 FROM dfo_identity.account_lifecycle_owners o
                  WHERE account_id={{s.Account}} AND to_jsonb(o)={{SqlJson(release.Owner)}})
               OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_accounts WHERE account_id={{s.Account}}
                  AND revision={{release.AccountRevision}} AND owner_epoch={{release.Owner.GetProperty("epoch").GetInt64()}})
               OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_characters WHERE character_id={{s.Actor}} AND revision={{release.CharacterRevision}})
               OR EXISTS(SELECT 1 FROM dfo_identity.dfo_account_lifecycle_operations WHERE account_id={{s.Account}} AND NOT settled)
               OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_asset_operations WHERE account_id={{s.Account}} AND NOT is_settled)
               OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_inventory_operations WHERE account_id={{s.Account}} AND NOT is_settled)
               OR EXISTS(SELECT 1 FROM dfo_inventory.item_processing_account_slots WHERE account_id={{s.Account}} AND NOT is_settled)
              THEN RAISE EXCEPTION USING ERRCODE='P1076', MESSAGE='Native raid bidder ownership changed'; END IF;
            PERFORM 1 FROM dfo_inventory.dfo_character_inventory WHERE character_id={{s.Actor}} ORDER BY item_uid FOR UPDATE;
            IF {{NativeItemTransaction.SnapshotExpression(s.Actor)}} IS DISTINCT FROM {{SqlJson(wallet.Inventory.Snapshot)}}
              THEN RAISE EXCEPTION USING ERRCODE='P1076', MESSAGE='Native raid bidder inventory changed'; END IF;
            """;
    }

    private static string WriteWallet(Wallet wallet,int gold)
    {
        var s=wallet.Owner.Selection;
        byte[] core=Convert.FromHexString(wallet.Core);
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),gold);
        return $$"""
            UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode('{{Convert.ToHexStringLower(core)}}','hex'),
                updated_at=to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS')
              WHERE character_id={{s.Actor}} AND item_uid={{wallet.Uid}} AND list_type=0 AND slot_index=0;
            IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1076', MESSAGE='Native raid wallet disappeared'; END IF;
            UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id={{s.Account}};
            UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id={{s.Actor}};
            """;
    }

    private const string Mail="""
        CREATE FUNCTION pg_temp.raid_bidding_mail(owner_account bigint,actor integer,amount bigint,title_text text,
          delivery_key text,days integer,attachment jsonb,template integer,quantity integer) RETURNS bigint LANGUAGE plpgsql AS $mail$
        DECLARE recipient text; mail_id bigint; sent timestamp := statement_timestamp() AT TIME ZONE 'UTC';
        BEGIN
          SELECT name INTO recipient FROM dfo_identity.dfo_characters WHERE account_id=owner_account AND character_id=actor;
          IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1076', MESSAGE='Ozma auction recipient changed'; END IF;
          INSERT INTO dfo_mail.dfo_mailbox_messages(sender_character_id,sender_account_id,sender_name,receiver_character_id,
            receiver_account_id,receiver_name,title,body,gold,mail_type,source_protocol,idempotency_key,created_at,unlimited_flag,expire_at)
            VALUES(actor,owner_account,'奥兹玛竞拍',actor,owner_account,recipient,title_text,title_text,amount,1,0,delivery_key,
              to_char(sent,'YYYY-MM-DD HH24:MI:SS'),0,to_char(sent+make_interval(days=>days),'YYYY-MM-DD HH24:MI:SS'))
            RETURNING message_id INTO mail_id;
          INSERT INTO dfo_mail.mailbox_recipients(message_id,character_id,folder,created_at)
            VALUES(mail_id,actor,0,to_char(sent,'YYYY-MM-DD HH24:MI:SS'));
          IF attachment IS NOT NULL THEN
            INSERT INTO dfo_mail.mailbox_attachments(message_id,ordinal,item_type,source_list_type,source_slot_index,
              source_item_uid,item_template_id,item_kind,item_count,instance_value,durability,seal_flag,option_value,
              expire_time,marker_16,pet_serial_or_handle,extra_json,item_core,detail_json)
            VALUES(mail_id,0,(attachment->>'type')::integer,0,-1,0,template,attachment->>'kind',quantity,
              (attachment->>'value')::integer,(attachment->>'durability')::integer,(attachment->>'seal')::integer,
              (attachment->>'option')::integer,(attachment->>'expires')::integer,(attachment->>'marker')::integer,
              (attachment->>'petHandle')::integer,attachment->>'extra',decode(attachment->>'core','hex'),attachment->>'detail');
          END IF;
          RETURN mail_id;
        END;
        $mail$;
        """;

    private async Task<T?> Transaction<T>(string procedure,CancellationToken token,bool enableMail=false)where T:class
    {
        string result=await execute($$"""
            BEGIN READ WRITE;
            SET LOCAL lock_timeout='1s';
            {{(enableMail?Mail:string.Empty)}}
            CREATE FUNCTION pg_temp.raid_bidding_step() RETURNS jsonb LANGUAGE plpgsql AS $raid$
            {{procedure}}
            $raid$;
            SELECT pg_temp.raid_bidding_step();
            COMMIT;
            """,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<T>(result,Json);
    }

    private async Task<NativeRaidBidReceipt?> ReadReceipt(Guid operation,string intent,CancellationToken token)
    {
        string res=await execute($"SELECT jsonb_build_object('fingerprint',fingerprint,'receipt',receipt) FROM dnf100_raid_bidding.bids WHERE operation='{operation:D}';",token);
        if(string.IsNullOrWhiteSpace(res))return null;
        using var row=JsonDocument.Parse(res);
        if(row.RootElement.GetProperty("fingerprint").GetString()!=intent)throw new InvalidDataException("Conflicting Ozma bid operation");
        return row.RootElement.GetProperty("receipt").Deserialize<NativeRaidBidReceipt>(Json);
    }

    private static string SqlJson<T>(T value)=>$"convert_from(decode('{Convert.ToHexStringLower(JsonSerializer.SerializeToUtf8Bytes(value,Json))}','hex'),'UTF8')::jsonb";
    private static string NullableSql(IFormattable? value)=>value?.ToString(null,CultureInfo.InvariantCulture)??"NULL";
    private string Terms=>SqlJson(new{rules.Client.MinimumRaiseGold,rules.Client.BidMultiplier,rules.Client.WindowSeconds,rules.WaitTime,rules.MailDays});
}
