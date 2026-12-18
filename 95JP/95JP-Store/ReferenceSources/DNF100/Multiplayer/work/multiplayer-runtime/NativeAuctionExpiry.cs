using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed record NativeAuctionExpiry(uint ListingId,ushort Actor,long ItemUid,int Quantity,uint Gold,long MailId);

internal sealed partial class NativeAuctionEscrow
{
    private sealed record DueReturn(NativeAuctionHolding Holding,string Core,string? Variants);

    internal async Task<IReadOnlyList<NativeAuctionExpiry>> ExpireDue(int limit,CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit,1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit,64);
        string candidates=await execute($"""
            SELECT jsonb_build_object('holding',{Projection},'core',encode(l.item_core,'hex'),'variants',encode(l.item_variants,'hex'))
              FROM {schema}.listings l
              WHERE NOT l.withdrawn AND NOT l.sold AND l.expiry_mail IS NULL AND l.expires<=extract(epoch FROM statement_timestamp())
              ORDER BY l.expires,l.id LIMIT {limit};
            """,token);
        var settled=new List<NativeAuctionExpiry>();
        foreach(string row in candidates.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            token.ThrowIfCancellationRequested();
            var due=JsonSerializer.Deserialize<DueReturn>(row,JsonOptions)??throw new InvalidDataException("Invalid expiry candidate");
            var attachment=catalog.MailAttachment(Convert.FromHexString(due.Core),
                due.Variants is null?null:Convert.FromHexString(due.Variants),due.Holding.Quantity);
            if(await Expire(due,attachment,token) is {} paid)settled.Add(paid);
        }
        return settled;
    }

    private async Task<NativeAuctionExpiry?> Expire(DueReturn due,NativeAuctionMailAttachment attachment,CancellationToken token)
    {
        var held=due.Holding;
        string sql=$$"""
            BEGIN READ WRITE;
            SET LOCAL statement_timeout='5s';
            SET LOCAL lock_timeout='1s';
            CREATE FUNCTION pg_temp.auction_expire() RETURNS jsonb LANGUAGE plpgsql AS $auction_expire$
            DECLARE listing {{schema}}.listings%rowtype; attachment jsonb := {{AsSqlJson(attachment)}};
              recipient_name text; mail_id bigint;
              stamp text := to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,46);
              SELECT * INTO listing FROM {{schema}}.listings
                WHERE id={{held.Id}} AND expires={{held.Expires}} AND expires<=extract(epoch FROM statement_timestamp())
                  AND account={{held.Account}} AND actor={{held.Actor}} AND custody_uid={{held.ItemUid}} AND item={{held.Item}}
                  AND quantity={{held.Quantity}} AND deposit={{held.Deposit}} AND item_core=decode(attachment->>'core','hex')
                  AND encode(item_variants,'hex') IS NOT DISTINCT FROM ({{AsSqlJson(due.Variants)}} #>> '{}')
                  AND NOT withdrawn AND NOT sold AND expiry_mail IS NULL FOR UPDATE;
              IF NOT FOUND THEN RETURN NULL; END IF;
              SELECT name INTO recipient_name FROM dfo_identity.dfo_characters
                WHERE character_id=listing.actor AND account_id=listing.account AND delete_flag=0 FOR SHARE;
              IF NOT FOUND THEN RETURN NULL; END IF;
              IF EXISTS(SELECT 1 FROM dfo_inventory.dfo_character_inventory WHERE item_uid=listing.custody_uid)
                OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_items WHERE item_uid=listing.custody_uid)
                OR EXISTS(SELECT 1 FROM dfo_social.guild_cargo_retired_items WHERE item_uid=listing.custody_uid)
              THEN RAISE EXCEPTION USING ERRCODE='P1070', MESSAGE='Auction return aliases a native bag item'; END IF;

              INSERT INTO dfo_mail.dfo_mailbox_messages(sender_character_id,sender_account_id,sender_name,receiver_character_id,
                receiver_account_id,receiver_name,title,body,gold,mail_type,source_protocol,idempotency_key,created_at,unlimited_flag,expire_at)
                VALUES(listing.actor,listing.account,'拍卖行',listing.actor,listing.account,recipient_name,'拍卖行到期返还',
                  '退回未售物品和保证金',listing.deposit,1,0,'{{mailPrefix}}-expiry:'||listing.id,stamp,1,'9999-12-31 23:59:59')
                RETURNING message_id INTO mail_id;
              INSERT INTO dfo_mail.mailbox_recipients(message_id,character_id,folder,created_at) VALUES(mail_id,listing.actor,0,stamp);
              INSERT INTO dfo_mail.mailbox_attachments(message_id,ordinal,item_type,source_list_type,source_slot_index,
                source_item_uid,item_template_id,item_kind,item_count,instance_value,durability,seal_flag,option_value,
                expire_time,marker_16,pet_serial_or_handle,extra_json,item_core,detail_json)
                VALUES(mail_id,0,(attachment->>'type')::integer,0,listing.source_slot,listing.custody_uid,listing.item,attachment->>'kind',
                  listing.quantity,(attachment->>'value')::integer,(attachment->>'durability')::integer,(attachment->>'seal')::integer,
                  (attachment->>'option')::integer,(attachment->>'expires')::integer,(attachment->>'marker')::integer,
                  (attachment->>'petHandle')::integer,attachment->>'extra',decode(attachment->>'core','hex'),attachment->>'detail');
              -- auction-expiry-mail-written
              UPDATE {{schema}}.listings SET expiry_mail=mail_id WHERE id=listing.id;
              RETURN jsonb_build_object('listingId',listing.id,'actor',listing.actor,'itemUid',listing.custody_uid,
                'quantity',listing.quantity,'gold',listing.deposit,'mailId',mail_id);
            EXCEPTION WHEN SQLSTATE 'P1070' THEN RETURN NULL;
            END;
            $auction_expire$;
            SELECT pg_temp.auction_expire();
            COMMIT;
            """;
        string result=await execute(sql,token);
        return string.IsNullOrWhiteSpace(result)?null:JsonSerializer.Deserialize<NativeAuctionExpiry>(result,JsonOptions);
    }
}
