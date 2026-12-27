using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? ConsignMiang(CharRow row, long item, int slot, int fee, out byte[] raw)
    {
        raw = null;
        bool compass = JadeInventory.IsCompass(item);
        if (slot < 0 || slot >= (compass ? 100 : 200) || fee < 1 || GetGold(row) < fee) return null;
        var bag = compass ? JadeInventory.ReadCompasses(row) : JadeInventory.Read(row);
        var matches = bag.Where(x => x.Slot == slot).ToArray();
        if (matches.Length != 1 || matches[0].ItemId != item ||
            !MiangAuction.CanSell(item, matches[0].Raw)) return null;
        raw = (byte[])matches[0].Raw.Clone();
        bag.Remove(matches[0]);
        var state = compass ? JadeInventory.WriteCompassState(row.StateJson,bag)
                            : JadeInventory.WriteState(row.StateJson,bag);
        return CommitCharacterState(row, WithGold(state, GetGold(row) - fee));
    }

    internal CharRow? UndoMiang(CharRow saved, CharRow original) =>
        CommitCharacterState(saved, original.StateJson);
}

internal static class MiangAuction
{
    internal static bool Handles(long id) => JadeInventory.IsCompass(id) || JadeInventory.IsJade(id);
    internal static bool CanSell(long id, byte[] raw)
    {
        if (raw?.Length != 153 || BitConverter.ToUInt32(raw,2) != id) return false;
        var cat = MiangCatalog.Current;
        if (cat.FindCompass(id) is {} compass)
            return compass.Trade && BitConverter.ToUInt32(raw,6)==1;
        var odd = cat.FindOdd(id);
        return odd?.Attach == "trade" || odd?.Attach == "sealing" && raw[13] == 1;
    }

    internal static IEnumerable<(long ItemId,int Level,int Rarity,string SubCat)> Templates()
    {
        var cat = MiangCatalog.Current;
        foreach (var odd in cat.Data.OddDefinitions.Values.Where(o=>o.Attach is "trade" or "sealing"))
            yield return (odd.ItemId,1,odd.Rarity,odd.Real ? "JADE:real" : "JADE:virtual");
        foreach (var c in cat.CompassesByItemId.Values.Where(c=>c.Trade))
            yield return (c.ItemId,c.Floor,2,"MIANG:compass");
    }

    internal static byte[] Roll(long id) => JadeInventory.IsCompass(id)
        ? JadeInventory.CreateCompass(id) : JadeInventory.Create(id,Random.Shared.Next(1,19));

    // Estimated single-ticket prices between the quoted floors. The 3-floor
    // bundle and raid carry fees are not single-ticket offers.
    private static readonly uint[] CompassPrices = [
        0, 100_000, 200_000, 400_000, 750_000, 1_300_000, 2_300_000, 4_800_000,
        7_000_000, 10_000_000, 15_000_000, 22_000_000, 32_000_000, 47_000_000,
        68_000_000, 98_000_000, 140_000_000, 200_000_000, 280_000_000
    ];

    internal static uint Price(long id, byte[] raw)
    {
        var cat = MiangCatalog.Current;
        if (cat.FindCompass(id) is {} c)
        {
            if (c.Floor != 18 || !c.Party || raw == null) return CompassPrices[c.Floor];
            var options = raw.AsSpan(128,8);
            int bonus = cat.DropBonus(options,id) + cat.DropBonus(options,400410000);
            int extra = 0;
            foreach (byte option in options)
                if (cat.Data.Effects.TryGetValue(option,out var effect) && effect.Type.StartsWith("AddVillain",StringComparison.Ordinal))
                    extra++;
            return 280_000_000u + (uint)Math.Min(570_000_000L, extra*190_000_000L + Math.Max(0,bonus)*5_700_000L);
        }
        var odd = cat.FindOdd(id);
        if (odd == null) throw new ArgumentOutOfRangeException(nameof(id));
        if (!odd.Real)
        {
            int power = raw == null ? 30 : cat.VirtualOddPower(raw);
            // Bot sweep threshold is 70% of the public listing reference.
            return (uint)(power switch {
                < 30 => 10_000 + power * 2_700,
                < 40 => 90_000 + (power-30)*2_000,
                < 50 => 360_000 + (power-40)*7_000,
                < 60 => 720_000 + (power-50)*15_000,
                <= 70 => 1_580_000 + (power-60)*27_000,
                _ => 1_850_000 + (power-70)*100_000
            });
        }
        int skill = 0, damage = 0;
        for (int i=0; raw != null && i<4; i++)
        {
            int type=raw[128+i], value=unchecked((sbyte)raw[132+i]);
            if (value <= 0) continue;
            if (type == 6) skill += value;
            else if (type is >=1 and <=12) damage += value;
        }
        return odd.Rarity switch {
            2 => skill+damage>0 ? 250_000u : 200_000u,
            3 when skill>0 => 200_000_000u + (uint)Math.Min(30,skill)*4_000_000u,
            3 => 55_000_000u + (uint)Math.Min(50,damage)*500_000u,
            6 => 310_000_000u,
            4 => 15_000_000u + (uint)skill*5_000_000u + (uint)damage*1_000_000u,
            _ => throw new InvalidOperationException("Unknown jade rarity")
        };
    }

    // Native C183: mode, bag, slot, template, quantity, bid, buyout, unit quote, metadata.
    internal static bool Parse(byte[] body,out uint id,out int slot,out uint price)
    {
        id = price = 0;
        slot = -1;
        if (body.Length < 28 || body[0]!=0) return false;
        id = BitConverter.ToUInt32(body,4);
        slot = BitConverter.ToUInt16(body,2);
        price = BitConverter.ToUInt32(body,16);
        return Handles(id) && body[1]==(JadeInventory.IsCompass(id)?48:47)
            && BitConverter.ToUInt32(body,8)==1 && price is >0 and <=int.MaxValue;
    }
}

public sealed partial class GameServer
{
    private static bool ValidAuctionInstance(AuctionListing l) =>
        !MiangAuction.Handles(l.ItemId) || l.Count==1 && MiangAuction.CanSell(l.ItemId,l.RawItem);

    private async System.Threading.Tasks.Task RegisterMiangAsync(System.IO.Stream stream,GameSession s,byte[] body)
    {
        async System.Threading.Tasks.Task Fail(string why)
        {
            _log.Write($"DIAG miang-list-reject char={s.Selected.Id} reason={why} len={body.Length} header={Convert.ToHexString(body.AsSpan(0,Math.Min(body.Length,28)))}");
            await SendAsync(stream,s,1,183,Packets.Fail(20),"miang-register-rejected");
        }
        if (!MiangAuction.Parse(body,out uint id,out int slot,out uint price) ||
            !IsTradeableItem(id,out _) || s.Phase!="Town" || (JadeInventory.IsCompass(id) && slot==s.MiangPlacedSlot)) {await Fail("request");return;}
        var state=await EnsureAuctionStateAsync();
        int fee=Math.Max(1,(int)((long)price/100*AuctionListFeePermille/10));
        await _auctionLock.WaitAsync();
        try
        {
            var row=_store.FindCharacter(s.Selected.Id);
            if(row==null || row.AccountId!=s.Account || !CurrentPlayer(s)){await Fail("session");return;}
            var template=AuctionBotPool.FirstOrDefault(x=>x.ItemId==id);
            if(template.ItemId==0){await Fail("template");return;}
            var after=_store.ConsignMiang(row,id,slot,fee,out var raw);
            if(after==null){await Fail("slot-trade-or-gold");return;}
            long now=AuctionNow();
            var listing=new AuctionListing {
                Id=state.NextId++,SellerCharId=row.Id,SellerAccount=row.AccountId,SellerName=row.Name,
                ItemId=id,Count=1,RawItem=raw,UnitPrice=price,TotalPrice=price,
                Level=template.Level,Rarity=template.Rarity,ListedAt=now,ExpiresAt=now+AuctionListHours*3600L
            };
            state.Listings.Add(listing);
            try { SaveAuctionState(state,true); }
            catch
            {
                state.Listings.Remove(listing);
                var restored=_store.UndoMiang(after,row);
                if(restored==null)throw new InvalidOperationException($"Miang rollback failed char={row.Id} item={id} slot={slot}");
                RefreshAuctionSelected(s,restored);
                await Fail("persistence");return;
            }
            AddAuctionHistory(state,row.Id,"sell",id,1,0,0,$"list fee={fee}");
            RefreshAuctionSelected(s,after);
            _log.Write($"DIAG miang-listed char={row.Id} listing={listing.Id} item={id} slot={slot} price={price} fee={fee}");
        }
        finally {_auctionLock.Release();}
        await SendAsync(stream,s,1,183,new byte[]{1,0},"miang-register");
        await SendItemMain13Async(stream,s);
        if(JadeInventory.IsCompass(id))await SendCompassesAsync(stream,s);
        else await SendJadesAsync(stream,s);
    }
}
