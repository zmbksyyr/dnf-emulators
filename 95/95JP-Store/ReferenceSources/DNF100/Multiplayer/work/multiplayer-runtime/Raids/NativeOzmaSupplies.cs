using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

internal sealed record OzmaSupplyReceipt(ushort Wallet,int Balance,short ProductSlot,int Template,int Stack);

internal sealed partial class NativeRaidEntryStore
{
    internal async Task<OzmaSupplyReceipt?> BuyRaidSupply(int channel,NativeRaidEntryOwner player,int expansion,int item,int count,
        CancellationToken token)
    {
        if(channel is not (67 or 76))return null;
        bool revive=item==1;
        if(revive&&count!=1)return null;
        var shop=channel==67?"itemshop/100000332_siroco_aganzo.shp":"itemshop/400000183_ozma_lucille.shp";
        var terms=revive?null:catalog.RaidShopPotion(shop,item,count,DateTimeOffset.UtcNow);
        if(!revive&&terms is null)return null;
        var owner=player.Selection;
        if(await owners.CaptureReleasedSelection(player.Connection,owner,token) is not {} release)return null;
        var inventory=await NativeItemTransaction.Capture(owner.Actor,expansion,execute,token,owner);
        var bag=inventory.View.Items.Where(row=>row.List==0).ToArray();
        ushort walletSlot=(ushort)(revive?1:0);
        var wallet=bag.SingleOrDefault(row=>row.Slot==walletSlot&&row.Item==walletSlot);
        if(wallet is null)return null;
        byte[] cash=wallet.Bytes;
        int price=terms?.Price??1;
        long balance=(long)BitConverter.ToInt32(cash,5)-(long)count*price;
        if(balance is <0 or >int.MaxValue)return null;
        BinaryPrimitives.WriteInt32LittleEndian(cash.AsSpan(5),(int)balance);
        string writes=Update(wallet,cash);
        short slot=-1;
        int stack=0;
        if(terms is {} product)
        {
            var held=bag.Where(row=>row.Item==item).ToArray();
            long total=held.Sum(row=>(long)BitConverter.ToInt32(row.Bytes,5));
            if(total<0||total+count>product.Limit)return null;
            var (first,last)=NativeTradeInventoryPlan.Range(product.Core[0],expansion);
            var existing=held.FirstOrDefault(row=>row.Slot>=first&&row.Slot<=last&&!row.Locked&&!row.Rental&&
                !row.UnmappedDetails&&row.Variants is null&&row.Bytes.AsSpan(9).SequenceEqual(product.Core.AsSpan(9)));
            stack=count;
            if(existing is not null)
            {
                slot=existing.Slot;
                stack=checked(stack+BitConverter.ToInt32(existing.Bytes,5));
                var bytes=existing.Bytes;
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(5),stack);
                writes+=Update(existing,bytes);
            }
            else
            {
                for(short candidate=first;candidate<=last;candidate++)
                    if(!bag.Any(row=>row.Slot==candidate)){slot=candidate;break;}
                if(slot<0)return null;
                writes+=$" INSERT INTO dfo_inventory.dfo_character_inventory(character_id,list_type,slot_index,item_core,created_at,updated_at) VALUES({owner.Actor},0,{slot},decode('{Convert.ToHexString(product.Core)}','hex'),stamp,stamp);";
            }
        }
        string result=await execute($$"""
            BEGIN READ WRITE;
            SET LOCAL lock_timeout='2s';
            CREATE FUNCTION pg_temp.spend_ozma_supply() RETURNS boolean LANGUAGE plpgsql AS $supply$
            DECLARE stamp text;
            BEGIN
              PERFORM pg_advisory_xact_lock(100100,78);
              {{Guard(owner,release,inventory)}}
              stamp:=to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
              {{writes}}
              UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id={{owner.Account}};
              UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id={{owner.Actor}};
              RETURN true;
            EXCEPTION WHEN SQLSTATE 'P1078' THEN RETURN false;
            END;
            $supply$;
            SELECT pg_temp.spend_ozma_supply();
            COMMIT;
            """,token);
        return result.Trim()=="t"?new(walletSlot,(int)balance,slot,item,stack):null;

        string Update(NativeTradeStock row,byte[] core)=>$" UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode('{Convert.ToHexString(core)}','hex'),updated_at=stamp WHERE character_id={owner.Actor} AND item_uid={row.Uid} AND list_type=0 AND slot_index={row.Slot}; IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1078'; END IF;";
    }
}
