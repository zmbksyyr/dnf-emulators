using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task OpenGiftAsync(Stream stream, GameSession s, byte[] body, ushort opcode)
    {
        if (opcode is not (27 or 44) && await TryOpenExpansionBoosterAsync(stream, s, body, opcode)) return;
        var before=s.Selected;
        GiftCatalog.Plan plan;
        var previous=s.Selected==null?new System.Collections.Generic.List<(int Slot,long ItemId,long Count)>():CharStore.GetInventory(s.Selected);
        try
        {
            if(s.Selected==null || s.Account==null || s.Selected.AccountId!=s.Account)
                throw new InvalidDataException("Gift has no authenticated character owner");
            if(body.Length>=2 && previous.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body)).ItemId
                is 490007905 or >=490018656 and <=490018660 && (!CurrentPlayer(s)||s.Phase!="Town"))
                throw new InvalidDataException("PC room boxes require town");
            plan=GiftCatalog.Build(s.Selected,body,opcode,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if((plan.Source is 490986201 or 490986202 || GiftCatalog.IsJar(plan.Source)||GiftCatalog.IsFixedUse(plan.Source))&&(!CurrentPlayer(s)||s.Phase!="Town"))
                throw new InvalidDataException("Use in town");
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or FormatException or InvalidOperationException)
        {
            _log.Write($"DIAG gift-open-rejected op={opcode} account={s.Account} char={s.Selected?.Id} slot={(body.Length>=2?System.BitConverter.ToUInt16(body,0):-1)} length={body.Length} payload={System.Convert.ToHexString(body)} reason={ex.Message}");
            if (ex is GiftCatalog.MissingMaterial missing)
            {
                await SendAsync(stream,s,1,opcode,Packets.Fail(20),"gift-missing-material");
                await ActivityFeedbackAsync(stream,s,missing.Hint);
                return;
            }
            await SendAsync(stream,s,1,opcode,opcode is 27 or 44?Packets.Fail(20):Packets.CeraPackageFailed510(4),"gift-open-rejected");
            return;
        }
        if((plan.Source==Stella21.Box||plan.Source==490022823||Stella21.Items.Any(x=>x.Id==plan.Source))&&
            (!CurrentPlayer(s)||!Activities.Active(426)||s.Phase!="Town"||plan.Source==490023182&&(!BladeSongOpen()||_store.GetBladeSong(s.Account).CharId!=s.Selected.Id))){
            await SendAsync(stream,s,1,opcode,Packets.CeraPackageFailed510(4),"stella-box-denied");return;
        }
        bool fragmentBox=EpicPieceCN.SelectBox(plan.Source);
        if((fragmentBox || GiftCatalog.RestrictedChoiceBox(plan.Source)) && (!CurrentPlayer(s) || s.Phase!="Town" || IsDuelChannel(s) ||
            EpicReplay(s,opcode,s.EpicSequence)))
        {
            await SendAsync(stream,s,1,opcode,Packets.CeraPackageFailed510(4),"piece-box-invalid");
            return;
        }
        CharRow updated;
        if(plan.Source==10312683)
        {
            await _tradeGate.WaitAsync();
            try
            {
                updated=GearChangeAllowed(s,before) && !EpicReplay(s,opcode,s.EpicSequence)
                    ? _store.CommitGift(before,plan) : null;
                if(updated!=null) ApplyTicketRow(s,updated);
            }
            finally { _tradeGate.Release(); }
        }
        else updated=_store.CommitGift(before,plan);
        if(updated==null)
        {
            await SendAsync(stream,s,1,opcode,opcode is 27 or 44?Packets.Fail(20):Packets.CeraPackageFailed510(4),"gift-open-persist-failed");
            return;
        }
        s.Selected=updated;
        int index=s.Roster.FindIndex(c=>c.Id==updated.Id);
        if(index>=0)s.Roster[index]=updated;
        if(plan.Source==10312683 || GiftCatalog.RestrictedChoiceBox(plan.Source))RememberEpic(s,opcode,s.EpicSequence);
        if(fragmentBox)
        {
            RememberEpic(s,opcode,s.EpicSequence);
            await SyncEpicPiecesAsync(s.Account);
        }
        // Notes are [stack in account common item inventory]. Their
        // container must exist before the booster result references them.
        if(plan.Rewards.Any(r=>r.Item is Stella21.Note or Stella21.Gold))
            await SyncCommonInventoryAsync(stream,s);
        // Publish the committed compass rows before the result window is built.
        if(plan.Rewards.Any(r=>JadeInventory.IsCompass(r.Item)))await SendCompassesAsync(stream,s);
        byte[] ack=opcode switch {
            27=>JarReply(before,updated,plan),
            44=>new byte[]{1}.Concat(BitConverter.GetBytes(plan.Slot)).Concat(new byte[5]).Concat(BitConverter.GetBytes((uint)plan.Source)).ToArray(),
            510=>Packets.CeraPackageOpened510(plan.Slot),
            _=>GiftCatalog.Opened(plan)
        };
        await SendAsync(stream,s,1,opcode,ack,"gift-open-ack");
        if(plan.GoldDelta!=0)await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(updated)),"jar-gold14");
        if(plan.DeferredItems.Count>0)await SendAsync(stream,s,0,488,CrystalNotice488($"有{plan.DeferredItems.Count}件道具暂存，清理背包后重新选择角色即可领取。"),"gift-delivery");
        if(plan.Rewards.Any(r=>r.Item==CharStore.HappyTokenItem))
            await SendAsync(stream,s,0,53,Wallet53(s,_store.GetCera(updated)),"gift-happy-wallet53");
        // Publish only changed slots: an unrelated quickbar item must not be re-announced.
        var seals=CharStore.GetUnsealed(updated);var durability=CharStore.GetDurability(updated);var craft=CharStore.GetItemEnchant(updated);
        var finalInv=CharStore.GetInventory(updated);
        foreach(int slot in previous.Select(i=>i.Slot).Union(finalInv.Select(i=>i.Slot)).OrderBy(i=>i)) {
            var old=previous.SingleOrDefault(i=>i.Slot==slot);var next=finalInv.SingleOrDefault(i=>i.Slot==slot);
            if(old==next || next.ItemId is Stella21.Note or Stella21.Gold)continue;
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,next.ItemId>0?next.ItemId:uint.MaxValue,next.Count,seals,durability,craft),"gift-open-item14-delta");
        }
        if(plan.Medals.Count>0)await SendAsync(stream,s,0,13,MedalInventory(updated),"gift-open-medal13");
        if(plan.Rewards.Any(r=>r.Kind is "talisman" or "rune"))await SendAsync(stream,s,0,13,TalismanInventory(updated),"gift-open-talisman13");
        if(plan.Rewards.Any(r=>JadeInventory.IsJade(r.Item)))await SendJadesAsync(stream,s);
        foreach(int slot in plan.NewAvatarSlots)
        {
            var row=plan.Avatars.Single(a=>a.Slot==slot);
            await SendAsync(stream,s,0,916,Packets.NewAvatar916(row.Slot,row.ItemId,row.Period,row.PurchasedAt,row.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),CharStore.GetAvatarBagSocket(updated,row.Slot)),"gift-open-new-avatar");
        }
        if(plan.Rewards.Any(r=>r.Kind=="premium"))await SendPremiumContractsAsync(stream,s);
        if(plan.Rewards.Any(r=>r.Kind is "creature" or "creature_food" or "creature_artifact"))await SendPetsAsync(stream,s);
        _log.Write($"DIAG gift-open-ok op={opcode} account={s.Account} char={updated.Id} source={plan.Source} rewards={plan.Rewards.Count} avatars={plan.NewAvatarSlots.Count} craft={plan.Craft.Count} talismans={plan.Talismans.Count}");
    }

    private async Task SendAvatarInventoryAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null)return;
        // Initial inventory snapshots use NOTI13, with the specialized avatar
        // expansion/count header. NOTI14 can announce an item if absent locally.
        var rows=CharStore.GetAvatarInventory(s.Selected).OrderBy(r=>r.Slot).ToList();
        var tints=CharStore.AvatarTints(s.Selected);
        var locks=CharStore.GetAvatarSortLocks(s.Selected);
        using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);
        writer.Write((byte)1);writer.Write(CharStore.GetAvatarExpansionExtraSlots(s.Selected));writer.Write((ushort)rows.Count);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var row in rows)
            writer.Write(AvatarTintRows.Bag(Packets.AvatarRow168(row.Slot,row.ItemId,row.Period,row.PurchasedAt,row.Ability,now,CharStore.GetAvatarBagSocket(s.Selected,row.Slot),locks.Contains(row.Slot)),tints).AsSpan(3));
        await SendAsync(stream,s,0,13,bytes.ToArray(),"avatar-bag-snapshot");
    }
}
