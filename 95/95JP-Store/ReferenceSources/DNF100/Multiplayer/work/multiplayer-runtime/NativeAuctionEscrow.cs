using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed record NativeAuctionHolding(uint Id,uint Expires,long Account,ushort Actor,short SourceSlot,
    long ItemUid,int Item,byte Kind,int Quantity,int StartingPrice,int Buyout,uint Deposit)
{
    internal NativeAuctionListingKey Key=>new(((ulong)Expires<<32)|Id);
}

// Emits one PostgreSQL transaction for each escrow change. Its caller holds
// the original character released for the duration of the operation.
internal sealed partial class NativeAuctionEscrow(Func<string,CancellationToken,Task<string>> execute,
    NativeGoldTradeStore leases,NativeTradeItemCatalog catalog,bool pilotMarket=false)
{
    private sealed record AuctionReceipt(NativeAuctionHolding Holding,NativeAuctionSale? Sale);
    private readonly string schema=pilotMarket?"dnf100_pilot_auction":"dnf100_auction";
    private readonly string mailPrefix=pilotMarket?"pilot-auction":"auction";

    private string Bootstrap=>$$"""
        BEGIN READ WRITE;
        SELECT pg_advisory_xact_lock(100100,46);
        CREATE SCHEMA IF NOT EXISTS {{schema}};
        CREATE TABLE IF NOT EXISTS {{schema}}.listings(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY CHECK(id BETWEEN 1 AND 4294967295),
            expires bigint NOT NULL CHECK(expires BETWEEN 1 AND 4294967295),
            account bigint NOT NULL, actor bigint NOT NULL, source_slot smallint NOT NULL,
            custody_uid bigint NOT NULL CHECK(custody_uid>0), item integer NOT NULL CHECK(item>0),
            kind smallint NOT NULL, quantity integer NOT NULL CHECK(quantity>0),
            starting_price integer NOT NULL CHECK(starting_price>0), buyout integer NOT NULL CHECK(buyout=-1 OR buyout>=starting_price),
            deposit bigint NOT NULL CHECK(deposit BETWEEN 0 AND 2147483647),
            item_core bytea NOT NULL CHECK(octet_length(item_core)=99), item_variants bytea, item_created text NOT NULL,
            withdrawn boolean NOT NULL DEFAULT false, sold boolean NOT NULL DEFAULT false, expiry_mail bigint
        );
        ALTER TABLE {{schema}}.listings ADD COLUMN IF NOT EXISTS sold boolean NOT NULL DEFAULT false,
            ADD COLUMN IF NOT EXISTS expiry_mail bigint;
        CREATE UNIQUE INDEX IF NOT EXISTS auction_expiry_mail ON {{schema}}.listings(expiry_mail) WHERE expiry_mail IS NOT NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS auction_open_custody ON {{schema}}.listings(custody_uid) WHERE NOT withdrawn AND NOT sold AND expiry_mail IS NULL;
        CREATE INDEX IF NOT EXISTS auction_expiry_due ON {{schema}}.listings(expires,id) WHERE NOT withdrawn AND NOT sold AND expiry_mail IS NULL;
        DROP INDEX IF EXISTS {{schema}}.auction_active_item;
        DROP INDEX IF EXISTS {{schema}}.auction_custody_item;
        CREATE TABLE IF NOT EXISTS {{schema}}.receipts(
            operation uuid PRIMARY KEY, intent text NOT NULL CHECK(length(intent)=64),
            listing_id bigint NOT NULL REFERENCES {{schema}}.listings(id), holding jsonb NOT NULL, sale jsonb
        );
        ALTER TABLE {{schema}}.receipts ADD COLUMN IF NOT EXISTS holding jsonb, ADD COLUMN IF NOT EXISTS sale jsonb;
        UPDATE {{schema}}.receipts r SET holding={{Projection}}
          FROM {{schema}}.listings l WHERE l.id=r.listing_id AND r.holding IS NULL;
        ALTER TABLE {{schema}}.receipts ALTER COLUMN holding SET NOT NULL;
        COMMIT;
        """;

    private const string Projection="""
        jsonb_build_object('id',l.id,'expires',l.expires,'account',l.account,'actor',l.actor,
            'sourceSlot',l.source_slot,'itemUid',l.custody_uid,'item',l.item,'kind',l.kind,'quantity',l.quantity,
            'startingPrice',l.starting_price,'buyout',l.buyout,'deposit',l.deposit)
        """;

    private static readonly JsonSerializerOptions JsonOptions=new(JsonSerializerDefaults.Web);

    internal Task Initialize(CancellationToken token)=>execute(Bootstrap,token);

    internal Task<NativeAuctionHolding?> Active(NativeAuctionListingKey key,CancellationToken token)=>
        Read($"SELECT {Projection} FROM {schema}.listings l WHERE {ExactKey(key)} AND NOT l.withdrawn AND NOT l.sold AND l.expiry_mail IS NULL;",token);

    internal async Task<NativeAuctionHolding?> Register(Guid operation,Guid connection,NativeTradeSelection seller,int expansion,
        NativeAuctionRegister request,long? sourceUid,uint deposit,CancellationToken token,byte[]? quotedRow=null)
    {
        if(operation==Guid.Empty||!seller.Valid||sourceUid is <=0||sourceUid is null&&quotedRow is null||request.SourceList!=0||
           !request.ValidPrice||request.StartingPrice is 0 or < -1||
           request.Hours is not (6 or 12 or 24 or 48)||deposit>int.MaxValue)return null;
        int starting=request.StartingPrice==-1?Math.Max(1,request.Buyout):request.StartingPrice;
        if(request.Buyout>0&&starting>request.Buyout)return null;
        string intent=Intent(new{register=true,seller,request,sourceUid,deposit,quotedRow});
        var existing=(await Receipt(operation,intent,token))?.Holding;
        if(existing is not null)return existing;
        var original=await NativeItemTransaction.Capture(seller.Actor,expansion,execute,token,seller);
        var source=original.View.Items.SingleOrDefault(item=>item.List==0&&item.Slot==request.SourceSlot&&
            (sourceUid is null||item.Uid==sourceUid));
        if(source is null||source.Item!=request.Item||source.ExchangeEligible is not null)return (await Receipt(operation,intent,token))?.Holding;
        (NativeTradeItemDefinition definition,uint total) validated;
        try{validated=NativeTradeInventoryPlan.ValidateOffer(source,expansion,checked((uint)request.Quantity),catalog.Resolve);}
        catch(Exception e)when(e is InvalidDataException or NotSupportedException){return (await Receipt(operation,intent,token))?.Holding;}
        if(quotedRow is not null&&!quotedRow.SequenceEqual(catalog.MainRow(source.Slot,source.Bytes,
            source.Variants is null?null:Convert.FromHexString(source.Variants))))return (await Receipt(operation,intent,token))?.Holding;
        var (definition,total)=validated;
        if(Debit(original,deposit) is not {} debited)return (await Receipt(operation,intent,token))?.Holding;
        var held=source.Bytes;
        bool split=request.Quantity<total;
        byte[]? remaining=null;
        if(split)
        {
            remaining=source.Bytes;
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(5),total-(uint)request.Quantity);
        }
        if(!definition.Instance)BinaryPrimitives.WriteInt32LittleEndian(held.AsSpan(5),request.Quantity);
        try{catalog.MailAttachment(held,source.Variants is null?null:Convert.FromHexString(source.Variants),request.Quantity);}
        catch(InvalidDataException){return (await Receipt(operation,intent,token))?.Holding;}
        var plan=new{source.Uid,source.Slot,source.Item,definition.Kind,request.Quantity,request.Hours,starting,request.Buyout,deposit,
            held=Convert.ToHexStringLower(held),left=remaining is null?null:Convert.ToHexStringLower(remaining),
            wallet=debited.Uid,afterGold=debited.Core};
        return (await Commit(operation,intent,connection,seller,original,AsSqlJson(plan),RegisterItem,token))?.Holding;
    }

    internal async Task<NativeAuctionHolding?> Withdraw(Guid operation,Guid connection,NativeTradeSelection seller,
        int expansion,NativeAuctionListingKey key,CancellationToken token)
    {
        if(operation==Guid.Empty||!seller.Valid)return null;
        string intent=Intent(new{withdraw=true,seller,key});
        var existing=(await Receipt(operation,intent,token))?.Holding;
        if(existing is not null)return existing;
        var held=await Active(key,token);
        if(held is null||held.Account!=seller.Account||held.Actor!=seller.Actor)return (await Receipt(operation,intent,token))?.Holding;
        var original=await NativeItemTransaction.Capture(seller.Actor,expansion,execute,token,seller);
        var (start,end)=NativeTradeInventoryPlan.Range(held.Kind,expansion);
        var plan=new{held.Id,held.Expires,start,end};
        return (await Commit(operation,intent,connection,seller,original,AsSqlJson(plan),WithdrawItem,token))?.Holding;
    }

    private async Task<AuctionReceipt?> Commit(Guid operation,string hash,Guid connection,NativeTradeSelection seller,
        NativeItemInventory original,string plan,string mutation,CancellationToken token)
    {
        var release=await leases.CaptureReleasedSelection(connection,seller,token);
        if(release is null)return null;
        string sql=$$"""
            BEGIN READ WRITE;
            SET LOCAL statement_timeout='5s';
            SET LOCAL lock_timeout='1s';
            CREATE FUNCTION pg_temp.auction_commit() RETURNS bigint LANGUAGE plpgsql AS $auction$
            DECLARE p jsonb := {{plan}}; selected_account bigint := {{seller.Account}}; selected_actor bigint := {{seller.Actor}};
              prior {{schema}}.receipts%rowtype; listing {{schema}}.listings%rowtype;
              source dfo_inventory.dfo_character_inventory%rowtype; held_uid bigint; destination integer;
              listing_id bigint; sale_result jsonb; mail_id bigint; recipient_name text; delivered_core bytea;
              stamp text := to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,46);
              SELECT * INTO prior FROM {{schema}}.receipts WHERE operation='{{operation:D}}';
              IF FOUND THEN
                IF prior.intent <> '{{hash}}' THEN RAISE EXCEPTION 'Conflicting native auction receipt'; END IF;
                RETURN prior.listing_id;
              END IF;
              PERFORM 1 FROM dfo_platform.persistence_accounts WHERE account_id=selected_account FOR UPDATE;
              PERFORM 1 FROM dfo_platform.persistence_characters WHERE character_id=selected_actor FOR UPDATE;
              PERFORM 1 FROM dfo_identity.account_lifecycle_owners WHERE account_id=selected_account FOR UPDATE;
              PERFORM 1 FROM dfo_identity.dfo_characters WHERE character_id=selected_actor AND account_id=selected_account FOR UPDATE;
              IF NOT ({{seller.ExistsSql}}) OR NOT EXISTS(
                    SELECT 1 FROM dfo_identity.account_lifecycle_owners o WHERE account_id=selected_account AND to_jsonb(o)={{AsSqlJson(release.Owner)}})
                 OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_accounts WHERE account_id=selected_account
                    AND revision={{release.AccountRevision}} AND owner_epoch={{release.Owner.GetProperty("epoch").GetInt64()}})
                 OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_characters WHERE character_id=selected_actor AND revision={{release.CharacterRevision}})
                 OR EXISTS(SELECT 1 FROM dfo_identity.dfo_account_lifecycle_operations WHERE account_id=selected_account AND NOT settled)
                 OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_asset_operations WHERE account_id=selected_account AND NOT is_settled)
                 OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_inventory_operations WHERE account_id=selected_account AND NOT is_settled)
                 OR EXISTS(SELECT 1 FROM dfo_inventory.item_processing_account_slots WHERE account_id=selected_account AND NOT is_settled)
              THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Native auction owner changed'; END IF;
              PERFORM 1 FROM dfo_inventory.dfo_character_inventory WHERE character_id=selected_actor ORDER BY item_uid FOR UPDATE;
              IF {{NativeItemTransaction.SnapshotExpression(seller.Actor)}} <> {{AsSqlJson(original.Snapshot)}}
              THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Native auction inventory changed'; END IF;

              {{mutation}}

              UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id=selected_account;
              UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id=selected_actor;
              INSERT INTO {{schema}}.receipts(operation,intent,listing_id,holding,sale)
                SELECT '{{operation:D}}','{{hash}}',l.id,{{Projection}},sale_result FROM {{schema}}.listings l WHERE l.id=listing_id;
              RETURN listing_id;
            EXCEPTION WHEN SQLSTATE 'P1070' THEN RETURN NULL;
            END;
            $auction$;
            SELECT pg_temp.auction_commit();
            COMMIT;
            """;
        string output=(await execute(sql,token)).Trim();
        var receipt=await Receipt(operation,hash,token);
        if(output.Length==0&&receipt is null)return null;
        if(receipt is null||output!=receipt.Holding.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new InvalidDataException("Native auction transaction has no matching receipt");
        return receipt;
    }

    private string RegisterItem=>$$"""
        SELECT * INTO STRICT source FROM dfo_inventory.dfo_character_inventory
          WHERE item_uid=(p->>'uid')::bigint AND character_id=selected_actor AND list_type=0 AND slot_index=(p->>'slot')::integer;
        held_uid := source.item_uid;
        IF p->>'left' IS NULL THEN
            DELETE FROM dfo_inventory.dfo_character_inventory WHERE item_uid=source.item_uid;
        ELSE
            held_uid := nextval(pg_get_serial_sequence('dfo_inventory.dfo_character_inventory','item_uid'));
            UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(p->>'left','hex'), updated_at=stamp WHERE item_uid=source.item_uid;
        END IF;
        IF held_uid<=0 OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory WHERE item_uid=held_uid)
            OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_items WHERE item_uid=held_uid)
            OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_retired_items WHERE item_uid=held_uid)
        THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Auction custody UID collision'; END IF;
        UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(p->>'afterGold','hex'), updated_at=stamp
          WHERE item_uid=(p->>'wallet')::bigint AND character_id=selected_actor AND list_type=0 AND slot_index=0;
        -- auction-item-custody-written
        INSERT INTO {{schema}}.listings(expires,account,actor,source_slot,custody_uid,item,kind,quantity,starting_price,buyout,deposit,item_core,item_variants,item_created)
          VALUES(floor(extract(epoch FROM statement_timestamp()))::bigint+(p->>'hours')::bigint*3600,
              selected_account,selected_actor,source.slot_index,held_uid,(p->>'item')::integer,(p->>'kind')::integer,
              (p->>'quantity')::integer,(p->>'starting')::integer,(p->>'buyout')::integer,(p->>'deposit')::bigint,
              decode(p->>'held','hex'),source.custom_ability_variants,source.created_at)
          RETURNING id INTO listing_id;
        """;

    private string WithdrawItem=>$$"""
        SELECT * INTO listing FROM {{schema}}.listings WHERE id=(p->>'id')::bigint AND expires=(p->>'expires')::bigint
            AND expires>extract(epoch FROM statement_timestamp()) AND account=selected_account AND actor=selected_actor
            AND NOT withdrawn AND NOT sold AND expiry_mail IS NULL FOR UPDATE;
        IF NOT FOUND OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory WHERE item_uid=listing.custody_uid)
            OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_items WHERE item_uid=listing.custody_uid)
            OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_retired_items WHERE item_uid=listing.custody_uid)
        THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Held item is no longer withdrawable'; END IF;
        SELECT slot INTO destination FROM generate_series((p->>'start')::integer,(p->>'end')::integer) AS slots(slot)
            WHERE NOT EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory
                WHERE character_id=selected_actor AND list_type=0 AND slot_index=slot)
            ORDER BY (slot=listing.source_slot) DESC,slot LIMIT 1;
        IF destination IS NULL THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='No native slot for withdrawn item'; END IF;
        INSERT INTO dfo_inventory.dfo_character_inventory(item_uid,character_id,list_type,slot_index,item_core,custom_ability_variants,created_at,updated_at)
            VALUES(listing.custody_uid,selected_actor,0,destination,listing.item_core,listing.item_variants,listing.item_created,stamp);
        -- auction-item-custody-written
        UPDATE {{schema}}.listings SET withdrawn=true WHERE id=listing.id;
        listing_id := listing.id;
        """;

    private async Task<AuctionReceipt?> Receipt(Guid operation,string hash,CancellationToken token)
    {
        string sql=$"SELECT jsonb_build_object('hash',intent,'holding',holding,'sale',sale) FROM {schema}.receipts WHERE operation='{operation:D}';";
        string output=await execute(sql,token);
        if(string.IsNullOrWhiteSpace(output))return null;
        using var row=JsonDocument.Parse(output);
        if(row.RootElement.GetProperty("hash").GetString()!=hash)throw new InvalidDataException("Native auction replay changes original intent");
        return row.RootElement.Deserialize<AuctionReceipt>(JsonOptions);
    }

    private async Task<NativeAuctionHolding?> Read(string sql,CancellationToken token)
    {
        string output=await execute(sql,token);
        return string.IsNullOrWhiteSpace(output)?null:JsonSerializer.Deserialize<NativeAuctionHolding>(output,JsonOptions);
    }

    private static string ExactKey(NativeAuctionListingKey key)=>$"l.id={(uint)key.Value} AND l.expires={(uint)(key.Value>>32)}";
    private static (long Uid,string Core)? Debit(NativeItemInventory inventory,uint amount)
    {
        var wallet=inventory.View.Items.Single(item=>item.List==0&&item.Slot==0);
        byte[] core=wallet.Bytes;
        if(core.Length!=99||!core.AsSpan(0,5).SequenceEqual(new byte[]{11,0,0,0,0}))
            throw new InvalidDataException("Unexpected native auction wallet shape");
        uint gold=BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(5));
        if(gold<amount||gold>int.MaxValue)return null;
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(5),gold-amount);
        return (wallet.Uid,Convert.ToHexStringLower(core));
    }
    private static string Intent<T>(T value)=>Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions)));
    private static string AsSqlJson<T>(T value)=>$"convert_from(decode('{Convert.ToHexStringLower(JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions))}','hex'),'UTF8')::jsonb";
}
