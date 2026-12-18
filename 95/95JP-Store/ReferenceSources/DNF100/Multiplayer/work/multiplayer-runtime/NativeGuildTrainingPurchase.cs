using System.Buffers.Binary;
using System.Text.Json;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class NativeGuildDirectory
{
    private const int GuildCoinItem=490011648;
    private sealed record TrainingDebit(long Uid,short Slot,int Expiry,byte[]? Remaining);

    internal async Task<int> PurchaseTraining(NativeRoleFriends.Owner owner,NativeTradeSelection selection,Guid connection,
        NativeGoldTradeStore owners,int expansion,uint benefit,CancellationToken token)
    {
        if(benefit is <5001 or >5016||owner.Actor!=selection.Actor||owner.Mid!=selection.Mid||owner.Slot!=selection.Slot)return 21;
        await EnsureHallTables(token);
        var release=await owners.CaptureReleasedSelection(connection,selection,token);
        if(release is null)return 21;
        var bag=await NativeItemTransaction.Capture(owner.Actor,expansion,database.Execute,token,selection);
        var price=TrainingPrice(benefit);
        var gold=bag.View.Items.SingleOrDefault(row=>row.List==0&&row.Slot==0&&row.Item==0&&row.Bytes is [11,..]);
        if(gold is null||gold.Bytes.Length!=99)return 21;
        byte[] wallet=gold.Bytes;
        uint balance=BinaryPrimitives.ReadUInt32LittleEndian(wallet.AsSpan(5));
        int remaining=price.Coins;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var debits=new List<TrainingDebit>();
        foreach(var item in bag.View.Items.Where(row=>row.List==0&&row.Slot>=3&&row.Item==GuildCoinItem).OrderBy(row=>row.Slot))
        {
            byte[] core=item.Bytes;
            if(core.Length!=99||core[0]!=4||item.Uid<=0||item.Locked||item.Rental||item.UnmappedDetails||
               item.ExchangeEligible is not null||item.Variants is not null||core[73]!=0||core[80]!=0||core[81]!=0)continue;
            int expiry=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(41));
            int count=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(5));
            if(count is <=0 or >9999999||expiry is not (0 or -1)&&expiry<=now)continue;
            int amount=Math.Min(count,remaining);
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),count-amount);
            debits.Add(new(item.Uid,item.Slot,expiry,count==amount?null:core));
            remaining-=amount;
            if(remaining==0)break;
        }
        bool canPay=remaining==0&&balance>=price.Gold;
        if(canPay)BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(5),balance-(uint)price.Gold);
        string mutations=string.Join(Environment.NewLine,debits.Select(ApplyDebit));
        string output=await database.Execute($$"""
            BEGIN READ WRITE;
            CREATE TEMP TABLE training_purchase_result(value integer) ON COMMIT DROP;
            DO $purchase$
            DECLARE chosen bigint;
                stamp text:=to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS');
            BEGIN
              {{NativeRaidEntryStore.Guard(selection,release,bag)}}
              SELECT g.guild_id INTO chosen FROM dfo_social.guild_members own
                  JOIN dfo_social.dfo_guilds g USING(guild_id)
                  JOIN {{NpcTable}} npc ON npc.guild_id=g.guild_id AND npc.npc={{Trainer}}
                WHERE g.active AND own.character_id={{owner.Actor}} AND own.account_id={{selection.Account}}
                  AND npc.level>=({{benefit}}-5001)%4+1 AND npc.contract_until>extract(epoch FROM statement_timestamp())
                FOR UPDATE OF g,own,npc;
              IF chosen IS NULL THEN INSERT INTO training_purchase_result VALUES(21); RETURN; END IF;
              IF EXISTS(SELECT FROM dnf100_compat_social.guild_training_unlocks
                WHERE guild_id=chosen AND character_id={{owner.Actor}} AND benefit={{benefit}}) THEN
                INSERT INTO training_purchase_result VALUES(0); RETURN;
              END IF;
              IF NOT {{(canPay?"true":"false")}} THEN INSERT INTO training_purchase_result VALUES(17); RETURN; END IF;
              UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode('{{Convert.ToHexStringLower(wallet)}}','hex'),updated_at=stamp
                WHERE character_id={{owner.Actor}} AND list_type=0 AND slot_index=0 AND item_uid={{gold.Uid}};
              IF NOT FOUND THEN RAISE EXCEPTION 'Training wallet ownership changed'; END IF;
              {{mutations}}
              UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id={{selection.Account}};
              UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id={{owner.Actor}};
              INSERT INTO dnf100_compat_social.guild_training_unlocks(guild_id,character_id,benefit)
                VALUES(chosen,{{owner.Actor}},{{benefit}});
              INSERT INTO training_purchase_result VALUES(0);
            EXCEPTION WHEN SQLSTATE 'P1078' THEN
              INSERT INTO training_purchase_result VALUES(21);
            END $purchase$;
            SELECT value FROM training_purchase_result;
            COMMIT;
            """,token);
        if(!int.TryParse(output.Trim(),out int status)||status is not (0 or 17 or 21))
            throw new InvalidDataException("Native guild training purchase receipt is invalid");
        return status;

        string ApplyDebit(TrainingDebit debit)
        {
            string where=$"WHERE character_id={owner.Actor} AND item_uid={debit.Uid} AND list_type=0 AND slot_index={debit.Slot}";
            string change=debit.Remaining is {} core?
                $"UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode('{Convert.ToHexStringLower(core)}','hex'),updated_at=stamp {where};":
                $"DELETE FROM dfo_inventory.dfo_character_inventory {where};";
            return $"""
                IF {debit.Expiry} NOT IN (-1,0) AND {debit.Expiry}<=extract(epoch FROM statement_timestamp())
                  THEN RAISE EXCEPTION USING ERRCODE='P1078', MESSAGE='Training coins expired'; END IF;
                {change}
                IF NOT FOUND THEN RAISE EXCEPTION 'Training coin slot changed'; END IF;
                """;
        }
    }
}
