using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal sealed record NativeAuctionSale(long ItemUid,short Slot,int Quantity,int Amount,int Proceeds,long MailId);

internal sealed partial class NativeAuctionEscrow
{
    // The 100 client reads a total from its 208-byte listing row. Its C334
    // writer divides by the listed count before multiplying by the chosen count.
    internal async Task<NativeAuctionSale?> Buy(Guid operation,Guid connection,NativeTradeSelection buyer,int expansion,
        NativeAuctionPurchase request,int taxPercent,CancellationToken token)
    {
        if(operation==Guid.Empty||!buyer.Valid||request.Amount<=0||request.Quantity is <=0||taxPercent is not (3 or 5))return null;
        string intent=Intent(new{buy=true,buyer,request,taxPercent});
        var existing=(await Receipt(operation,intent,token))?.Sale;
        if(existing is not null)return existing;
        var listed=await Active(request.Listing,token);
        if(listed is null||listed.Account==buyer.Account||listed.Actor==buyer.Actor||listed.Item!=request.Item||
           listed.Buyout<=0||listed.Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return (await Receipt(operation,intent,token))?.Sale;
        int quantity=request.Quantity??listed.Quantity;
        if(quantity>listed.Quantity)return (await Receipt(operation,intent,token))?.Sale;
        int amount=quantity==listed.Quantity?listed.Buyout:listed.Buyout/listed.Quantity*quantity;
        if(amount<=0||amount!=request.Amount)return (await Receipt(operation,intent,token))?.Sale;

        var definition=catalog.Resolve(listed.Item);
        if(definition.Kind!=listed.Kind||definition.Instance&&(quantity!=1||listed.Quantity!=1))return null;
        var original=await NativeItemTransaction.Capture(buyer.Actor,expansion,execute,token,buyer);
        if(Debit(original,checked((uint)amount)) is not {} debited)return (await Receipt(operation,intent,token))?.Sale;
        var (start,end)=NativeTradeInventoryPlan.Range(listed.Kind,expansion);
        int proceeds=checked((int)((long)amount*(100-taxPercent)/100));
        bool spendTransfer=definition.Attach.Replace("`","").Trim().Trim('[',']').Trim().Equals("trade limit",StringComparison.OrdinalIgnoreCase);
        var plan=new{listed.Id,listed.Expires,listed.Item,listed.ItemUid,seller=listed.Account,sellerActor=listed.Actor,
            observedQuantity=listed.Quantity,observedAmount=listed.Buyout,quantity,amount,proceeds,start,end,
            stack=!definition.Instance,spendTransfer,wallet=debited.Uid,afterGold=debited.Core,
            boughtValue=QuantityBytes(quantity),remainingValue=QuantityBytes(listed.Quantity-quantity),
            deliveryKey=mailPrefix+"-proceeds:"+operation.ToString("D")};
        return (await Commit(operation,intent,connection,buyer,original,AsSqlJson(plan),PurchaseItem,token))?.Sale;
    }

    private string PurchaseItem=>$$"""
        SELECT * INTO listing FROM {{schema}}.listings
          WHERE id=(p->>'id')::bigint AND expires=(p->>'expires')::bigint AND expires>extract(epoch FROM statement_timestamp())
            AND NOT withdrawn AND NOT sold AND expiry_mail IS NULL AND account=(p->>'seller')::bigint AND actor=(p->>'sellerActor')::bigint
            AND account<>selected_account AND actor<>selected_actor AND item=(p->>'item')::integer
            AND custody_uid=(p->>'itemUid')::bigint AND quantity=(p->>'observedQuantity')::integer AND buyout=(p->>'observedAmount')::integer
          FOR UPDATE;
        IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Auction price or custody changed'; END IF;
        SELECT name INTO recipient_name FROM dfo_identity.dfo_characters
          WHERE character_id=listing.actor AND account_id=listing.account AND delete_flag=0 FOR SHARE;
        IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Auction seller is no longer available'; END IF;
        SELECT slot INTO destination FROM generate_series((p->>'start')::integer,(p->>'end')::integer) AS slots(slot)
          WHERE NOT EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory
            WHERE character_id=selected_actor AND list_type=0 AND slot_index=slot) ORDER BY slot LIMIT 1;
        IF destination IS NULL THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='No native slot for purchased item'; END IF;
        held_uid := listing.custody_uid;
        IF (p->>'quantity')::integer < listing.quantity THEN
          held_uid := nextval(pg_get_serial_sequence('dfo_inventory.dfo_character_inventory','item_uid'));
          IF held_uid=listing.custody_uid OR EXISTS(SELECT 1 FROM {{schema}}.listings WHERE custody_uid=held_uid AND NOT withdrawn AND NOT sold AND expiry_mail IS NULL)
          THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Purchased split UID aliases custody'; END IF;
        END IF;
        IF held_uid<=0 OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory WHERE item_uid=held_uid)
          OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_items WHERE item_uid=held_uid)
          OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_retired_items WHERE item_uid=held_uid)
        THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Purchased item UID collision'; END IF;

        delivered_core := listing.item_core;
        IF (p->>'stack')::boolean THEN
          delivered_core := overlay(delivered_core PLACING decode(p->>'boughtValue','hex') FROM 6 FOR 4);
        END IF;
        IF (p->>'spendTransfer')::boolean THEN
          IF get_byte(delivered_core,9)<32 THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='No remaining item transfer'; END IF;
          delivered_core := set_byte(delivered_core,9,get_byte(delivered_core,9)-32);
        END IF;
        UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(p->>'afterGold','hex'), updated_at=stamp
          WHERE item_uid=(p->>'wallet')::bigint AND character_id=selected_actor AND list_type=0 AND slot_index=0;
        INSERT INTO dfo_inventory.dfo_character_inventory(item_uid,character_id,list_type,slot_index,item_core,custom_ability_variants,created_at,updated_at)
          VALUES(held_uid,selected_actor,0,destination,delivered_core,listing.item_variants,listing.item_created,stamp);
        IF (p->>'quantity')::integer = listing.quantity THEN
          UPDATE {{schema}}.listings SET sold=true WHERE id=listing.id;
        ELSE
          UPDATE {{schema}}.listings SET quantity=listing.quantity-(p->>'quantity')::integer,
            buyout=listing.buyout-(p->>'amount')::integer,
            starting_price=least(listing.buyout-(p->>'amount')::integer,
              greatest(1,listing.starting_price-(listing.starting_price/listing.quantity)*(p->>'quantity')::integer)),
            item_core=overlay(listing.item_core PLACING decode(p->>'remainingValue','hex') FROM 6 FOR 4)
            WHERE id=listing.id;
        END IF;
        -- auction-item-custody-written
        INSERT INTO dfo_mail.dfo_mailbox_messages(sender_character_id,sender_account_id,sender_name,receiver_character_id,
          receiver_account_id,receiver_name,title,body,gold,mail_type,source_protocol,idempotency_key,created_at,unlimited_flag,expire_at)
          VALUES(listing.actor,listing.account,'拍卖行',listing.actor,listing.account,recipient_name,'拍卖行成交',
            '拍卖成交所得',(p->>'proceeds')::bigint,1,0,p->>'deliveryKey',stamp,1,'9999-12-31 23:59:59')
          RETURNING message_id INTO mail_id;
        INSERT INTO dfo_mail.mailbox_recipients(message_id,character_id,folder,created_at) VALUES(mail_id,listing.actor,0,stamp);
        -- auction-mail-written
        sale_result := jsonb_build_object('itemUid',held_uid,'slot',destination,'quantity',(p->>'quantity')::integer,
          'amount',(p->>'amount')::integer,'proceeds',(p->>'proceeds')::integer,'mailId',mail_id);
        listing_id := listing.id;
        """;

    private static string QuantityBytes(int quantity)
    {
        Span<byte> bytes=stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes,quantity);
        return Convert.ToHexStringLower(bytes);
    }
}
