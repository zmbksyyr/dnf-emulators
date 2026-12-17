using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// 称号宝珠（[enchant waste] 里只为称号做的那几颗）→ 附魔卡号。
// 卡号取自宝珠脚本的 [monster card id]，客户端用它渲染称号 tooltip 的附魔行。
public static class TitleBeads
{
    public static readonly Lazy<Dictionary<long,uint>> Cards=new(()=>{
        using var f=typeof(TitleBeads).Assembly.GetManifestResourceStream("FreshRoot.title-beads.json")!;
        return JsonSerializer.Deserialize<Dictionary<long,uint>>(f)!;});
}

public sealed partial class CharStore
{
    // Use the same per-slot state as equipment moves, including duplicate titles.
    public static Dictionary<int,CraftState> GetItemEnchant(CharRow row) => GetCraftState(row);

    // 称号宝珠附魔：op19 之外的 272 号命令，body 与 S100 EquipmentEnchantRequest 一致
    // （U8 0 / U16 材料槽 / U8 目标 list / U16 目标槽 / U32 选择上下文）。材料是宝珠，
    // 目标是背包(0)或已穿戴(3)的称号。
    public CharRow? EnchantTitle(CharRow expected,ushort materialSlot,byte list,ushort targetSlot,uint context,out string reason)
    {
        reason="";
        if(context!=0){reason=$"context={context}";return null;}
        var inv=GetInventory(expected);
        var bead=inv.FirstOrDefault(i=>i.Slot==materialSlot&&i.Count>0);
        if(bead.ItemId==0){reason=$"material slot {materialSlot} empty";return null;}
        if(!TitleBeads.Cards.Value.TryGetValue(bead.ItemId,out var card)){reason=$"not a title bead: {bead.ItemId}";return null;}
        long targetItem=0;
        if(list==0)
        {
            if(targetSlot==materialSlot){reason="self target";return null;}
            targetItem=inv.FirstOrDefault(i=>i.Slot==targetSlot&&i.Count>0).ItemId;
        }
        else if(list==3) targetItem=GetEquipment(expected).FirstOrDefault(e=>ActorSlotForEquipSlot(e.EquipSlot)==targetSlot).ItemId;
        else {reason=$"list={list}";return null;}
        if(targetItem==0){reason=$"target slot {targetSlot} empty (list {list})";return null;}
        if(!GiftCatalog.IsTitle(targetItem)){reason=$"target {targetItem} is not a title";return null;}
        var key=list==3 ? 65536+InternalSlotForActorSlot(targetSlot) : targetSlot;
        var map=GetCraftState(expected);
        var old=map.GetValueOrDefault(key)??new CraftState(targetItem);
        if(old.Item!=targetItem || old.EnchantCard==card){reason="stale or unchanged title";return null;}
        map[key]=old with {EnchantCard=card};
        ConsumeFromSlot(inv,materialSlot,bead.ItemId,1);
        return CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),map));
    }
}

public sealed partial class GameServer
{
    // 272 (ENCHANT_BY_BEAD) 同时承载宠物宝珠和称号宝珠，按目标容器分流。
    private async Task HandleBeadEnchantAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=10 || body[0]!=0 || !CurrentPlayer(s) || s.Phase!="Town")
        {
            await SendAsync(stream,s,1,272,Packets.Fail(20),"invalid-bead-request");
            return;
        }
        var sourceSlot=BitConverter.ToUInt16(body,1);
        var source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==sourceSlot && i.Count>0);
        // Keep existing pet and profession equipment enchantment paths.
        if(!TitleBeads.Cards.Value.ContainsKey(source.ItemId))
        {
            await HandlePetBeadAsync(stream,s,body);
            return;
        }
        var saved=_store.EnchantTitle(s.Selected,sourceSlot,body[3],BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6),out var reason);
        if(saved==null)
        {
            _log.Write($"DIAG title-bead-rejected char={s.Selected?.Id} slot={(body.Length>3?BitConverter.ToUInt16(body,1):-1)} list={(body.Length>3?body[3]:-1)} target={(body.Length>5?BitConverter.ToUInt16(body,4):-1)} why={reason} payload={Convert.ToHexString(body)}");
            await SendAsync(stream,s,1,272,Packets.Fail(20),"title-bead-rejected272");
            return;
        }
        ApplyTicketRow(s,saved);
        var inv=CharStore.GetInventory(s.Selected);
        var seals=CharStore.GetUnsealed(s.Selected);var dur=CharStore.GetDurability(s.Selected);
        var enchant=CharStore.GetItemEnchant(s.Selected);
        uint gold=(uint)Math.Max(0,CharStore.GetGold(s.Selected));
        ushort extra=CharStore.GetExpansionExtraSlots(s.Selected);
        await SendAsync(stream,s,0,13,(s.Phase=="Town"?Packets.ItemMain13Town(gold,inv,extra,seals,dur,enchant):Packets.ItemMain13(gold,inv,extra,seals,dur,enchant)),"title-bead-bag13");
        if(body[3]==0)
        {
            var target=inv.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body,4));
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(target.Slot,target.ItemId,Math.Max(1,target.Count),seals,dur,enchant),"title-bead-row14");
        }
        else await SendAsync(stream,s,0,13,Packets.WornSnapshot13(s.Selected),"title-bead-worn13");
        await SendAsync(stream,s,1,272,new byte[]{1,body[3],body[4],body[5]},"title-bead-ok272");
        await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"title-bead-actor2");
        _log.Write($"DIAG title-bead-ok char={s.Selected?.Id} material={BitConverter.ToUInt16(body,1)} list={body[3]} target={BitConverter.ToUInt16(body,4)}");
    }
}