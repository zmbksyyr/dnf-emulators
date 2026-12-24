using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class ArtifactCloneCN
{
    internal static bool Ticket(long id) => id is 490706392 or 490707221 or 490708652 or 490710886;

    // V34 [change avatar]. 490707221 contains just the first 112 entries.
    private static readonly Dictionary<long,(long Result,bool First)> Pairs = new()
    {
        [401550200]=(401550201,true),
        [401560131]=(401560132,true),
        [401570102]=(401570103,true),
        [401520115]=(401520116,true),
        [401500166]=(401500167,true),
        [401530109]=(401530110,true),
        [401510139]=(401510140,true),
        [401540136]=(401540137,true),
        [402550183]=(402550184,true),
        [402560111]=(402560112,true),
        [402570076]=(402570077,true),
        [402520102]=(402520103,true),
        [402500148]=(402500149,true),
        [402530093]=(402530094,true),
        [402510120]=(402510121,true),
        [402540120]=(402540121,true),
        [404550176]=(404550177,true),
        [404560106]=(404560107,true),
        [404570082]=(404570083,true),
        [404520094]=(404520095,true),
        [404500143]=(404500144,true),
        [404530088]=(404530089,true),
        [404510118]=(404510119,true),
        [404540115]=(404540116,true),
        [406550189]=(406550190,true),
        [406560116]=(406560117,true),
        [406570081]=(406570082,true),
        [406520106]=(406520107,true),
        [406500153]=(406500154,true),
        [406530096]=(406530097,true),
        [406510123]=(406510124,true),
        [406540124]=(406540125,true),
        [408550171]=(408550172,true),
        [408560102]=(408560103,true),
        [408570082]=(408570083,true),
        [408520090]=(408520091,true),
        [408500144]=(408500145,true),
        [408530084]=(408530085,true),
        [408510114]=(408510115,true),
        [408540111]=(408540112,true),
        [405550179]=(405550180,true),
        [405560107]=(405560108,true),
        [405570076]=(405570077,true),
        [405520097]=(405520098,true),
        [405500143]=(405500144,true),
        [405530088]=(405530089,true),
        [405510116]=(405510117,true),
        [405540115]=(405540116,true),
        [409550180]=(409550181,true),
        [409560110]=(409560111,true),
        [409570076]=(409570077,true),
        [409520099]=(409520100,true),
        [409500148]=(409500149,true),
        [409530090]=(409530091,true),
        [409510118]=(409510119,true),
        [409540081]=(409540082,true),
        [403550175]=(403550176,true),
        [403560108]=(403560109,true),
        [403570084]=(403570085,true),
        [403520095]=(403520096,true),
        [403500144]=(403500145,true),
        [403530089]=(403530090,true),
        [403510120]=(403510121,true),
        [403540116]=(403540117,true),
        [407550190]=(407550191,true),
        [407560122]=(407560123,true),
        [407570097]=(407570098,true),
        [407520109]=(407520110,true),
        [407500158]=(407500159,true),
        [407530103]=(407530104,true),
        [407510134]=(407510135,true),
        [407540130]=(407540131,true),
        [412550191]=(412550192,true),
        [412560117]=(412560118,true),
        [412570083]=(412570084,true),
        [412520109]=(412520110,true),
        [412500150]=(412500151,true),
        [412530101]=(412530102,true),
        [412510124]=(412510125,true),
        [412540125]=(412540126,true),
        [413550314]=(413550315,true),
        [413560250]=(413560251,true),
        [413570225]=(413570226,true),
        [413520234]=(413520235,true),
        [413500280]=(413500281,true),
        [413530235]=(413530236,true),
        [413510255]=(413510256,true),
        [413540255]=(413540256,true),
        [414550264]=(414550265,true),
        [414560215]=(414560216,true),
        [414570202]=(414570203,true),
        [414520196]=(414520197,true),
        [414500236]=(414500237,true),
        [414530205]=(414530206,true),
        [414510221]=(414510222,true),
        [414540218]=(414540219,true),
        [415550243]=(415550244,true),
        [415560190]=(415560191,true),
        [415570170]=(415570171,true),
        [415520177]=(415520178,true),
        [415500208]=(415500209,true),
        [415530186]=(415530187,true),
        [415510189]=(415510190,true),
        [415540190]=(415540191,true),
        [416550202]=(416550203,true),
        [416560155]=(416560156,true),
        [416570146]=(416570147,true),
        [416520144]=(416520145,true),
        [416500171]=(416500172,true),
        [416530154]=(416530155,true),
        [416510159]=(416510160,true),
        [416540157]=(416540158,true),
        [401550235]=(401550201,false),
        [401560163]=(401560132,false),
        [401570127]=(401570103,false),
        [401520151]=(401520116,false),
        [401500203]=(401500167,false),
        [401530138]=(401530110,false),
        [401510172]=(401510140,false),
        [401540172]=(401540137,false),
        [402550213]=(402550184,false),
        [402560139]=(402560112,false),
        [402570097]=(402570077,false),
        [402520134]=(402520103,false),
        [402500179]=(402500149,false),
        [402530118]=(402530094,false),
        [402510149]=(402510121,false),
        [402540152]=(402540121,false),
        [404550206]=(404550177,false),
        [404560134]=(404560107,false),
        [404570103]=(404570083,false),
        [404520126]=(404520095,false),
        [404500174]=(404500144,false),
        [404530113]=(404530089,false),
        [404510147]=(404510119,false),
        [404540147]=(404540116,false),
        [406550223]=(406550190,false),
        [406560148]=(406560117,false),
        [406570106]=(406570082,false),
        [406520142]=(406520107,false),
        [406500188]=(406500154,false),
        [406530125]=(406530097,false),
        [406510156]=(406510124,false),
        [406540160]=(406540125,false),
        [408550201]=(408550172,false),
        [408560130]=(408560103,false),
        [408570103]=(408570083,false),
        [408520122]=(408520091,false),
        [408500175]=(408500145,false),
        [408530109]=(408530085,false),
        [408510143]=(408510115,false),
        [408540143]=(408540112,false),
        [405550209]=(405550180,false),
        [405560135]=(405560108,false),
        [405570097]=(405570077,false),
        [405520129]=(405520098,false),
        [405500174]=(405500144,false),
        [405530113]=(405530089,false),
        [405510145]=(405510117,false),
        [405540147]=(405540116,false),
        [409550210]=(409550181,false),
        [409560138]=(409560111,false),
        [409570097]=(409570077,false),
        [409520131]=(409520100,false),
        [409500179]=(409500149,false),
        [409530115]=(409530091,false),
        [409510147]=(409510119,false),
        [409540113]=(409540082,false),
        [403550206]=(403550176,false),
        [403560137]=(403560109,false),
        [403570106]=(403570085,false),
        [403520128]=(403520096,false),
        [403500176]=(403500145,false),
        [403530115]=(403530090,false),
        [403510150]=(403510121,false),
        [403540149]=(403540117,false),
        [407550220]=(407550191,false),
        [407560150]=(407560123,false),
        [407570118]=(407570098,false),
        [407520141]=(407520110,false),
        [407500189]=(407500159,false),
        [407530128]=(407530104,false),
        [407510163]=(407510135,false),
        [407540162]=(407540131,false),
        [412550223]=(412550192,false),
        [412560147]=(412560118,false),
        [412570106]=(412570084,false),
        [412520143]=(412520110,false),
        [412500183]=(412500151,false),
        [412530128]=(412530102,false),
        [412510155]=(412510125,false),
        [412540159]=(412540126,false),
        [413550346]=(413550315,false),
        [413560280]=(413560251,false),
        [413570248]=(413570226,false),
        [413520268]=(413520235,false),
        [413500313]=(413500281,false),
        [413530262]=(413530236,false),
        [413510286]=(413510256,false),
        [413540289]=(413540256,false),
        [414550296]=(414550265,false),
        [414560245]=(414560216,false),
        [414570225]=(414570203,false),
        [414520230]=(414520197,false),
        [414500269]=(414500237,false),
        [414530232]=(414530206,false),
        [414510252]=(414510222,false),
        [414540252]=(414540219,false),
        [415550275]=(415550244,false),
        [415560220]=(415560191,false),
        [415570193]=(415570171,false),
        [415520211]=(415520178,false),
        [415500241]=(415500209,false),
        [415530213]=(415530187,false),
        [415510220]=(415510190,false),
        [415540224]=(415540191,false),
        [416550234]=(416550203,false),
        [416560185]=(416560156,false),
        [416570169]=(416570147,false),
        [416520178]=(416520145,false),
        [416500204]=(416500172,false),
        [416530181]=(416530155,false),
        [416510190]=(416510160,false),
        [416540191]=(416540158,false),
    };

    internal static long Output(long card,long input) =>
        Ticket(card) && Pairs.TryGetValue(input,out var pair) && (card!=490707221 || pair.First) ? pair.Result : 0;
}

public sealed partial class CharStore
{
    private static bool ProtectedOutfit(CharRow row,JsonObject root,int slot,long id,int period,long purchased)
    {
        if (!GearSlotsOpen(row,AvatarSortLockBase+slot) || GetAvatarSortLocks(row).Contains(slot) ||
            (root["avatar_locks"]!=null && (root["avatar_locks"] is not JsonObject locks || locks.ContainsKey(slot.ToString()))) ||
            ProjectSkillSwitch(row).Rows.Any(r=>r.List==1 && r.Slot==slot))return true;
        return root["avatar_looks"] is JsonObject looks && looks.Any(pair=>pair.Value is JsonArray {Count:5} v &&
            v[2]!.GetValue<long>()==id && v[3]!.GetValue<int>()==period && v[4]!.GetValue<long>()==purchased);
    }

    internal CharRow? ConvertArtifactClone(CharRow row,ushort source,long card,int slot,out string reason)
    {
        reason="ticket or avatar slot";
        if(!ArtifactCloneCN.Ticket(card) || !AllowedBagPosition(row,card,source) || LockedInBag(row,source) ||
            slot<0 || slot>=GetAvatarCapacity(row))return null;
        var avatars=GetAvatarInventory(row);
        var a=avatars.FirstOrDefault(x=>x.Slot==slot);
        if(a.Count!=1 || a.Period!=3 || avatars.Count(x=>x.Slot==slot)!=1)return null;
        long product=ArtifactCloneCN.Output(card,a.ItemId);
        reason="recipe, job or option";
        if(product==0 || GiftCatalog.AvatarSlot(product)!=GiftCatalog.AvatarSlot(a.ItemId) ||
            !AvatarOptionRules.CanWear(row,a.ItemId,a.Ability) || !AvatarOptionRules.CanWear(row,product,a.Ability))return null;
        reason="locked or registered";
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(ProtectedOutfit(row,root,slot,a.ItemId,a.Period,a.PurchasedAt))return null;
        if(root["avatar_inventory"] is not JsonArray items || items.Count!=avatars.Count ||
            FindAvatarRow(root,"avatar_inventory",slot) is not JsonArray {Count:>=6} cell ||
            cell[1]!.GetValue<long>()!=a.ItemId)return null;
        if(root["avatar_dyes"] is JsonObject dyes && dyes[slot.ToString()] is JsonObject tint){
            if(!AvatarTints(row).ContainsKey(slot))return null;
            tint["Item"]=product;
        }
        // Keep the original instance, ability, socket bytes and purchase time.
        cell[1]=product;
        var bag=GetInventory(row);
        reason="payment or concurrent change";
        if(!EpicSpend(root,bag,source,card,1))return null;
        var state=WithInventory(root.ToJsonString(),bag);
        var preview=row with { StateJson=state };
        if(!GetInventory(preview).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ||
            !GetAvatarInventory(preview).Any(x=>x.Slot==slot && x.ItemId==product && x.Ability==a.Ability))return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task<bool> TryArtifactCloneAsync(Stream stream,GameSession s,ushort source,byte flag,uint extra,uint action,uint list,uint index)
    {
        if(s.Selected is not {} before)return false;
        long card=CharStore.GetInventory(before).FirstOrDefault(v=>v.Slot==source).ItemId;
        if(!ArtifactCloneCN.Ticket(card))return false;
        string reason="form or scene";
        CharRow? saved=null;
        if(action==65 && flag==0 && extra==0 && list==1 && index<CharStore.GetAvatarCapacity(before) &&
           PortableEquipmentReady(s,card,source) && !EpicReplay(s,507,s.EpicSequence))
            saved=_store.ConvertArtifactClone(before,source,card,(int)index,out reason);
        if(saved==null){
            _log.Write($"DIAG clone-rejected char={before.Id} ticket={card} action={action} list={list} slot={index} why={reason}");
            await SendTicket507FailAsync(stream,s,source,action);
            return true;
        }
        RememberEpic(s,507,s.EpicSequence);
        ApplyTicketRow(s,saved);
        var ack=new byte[8];ack[0]=1;
        BitConverter.GetBytes(source).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"artifact-clone507");
        await SendItemDelta14Async(stream,s,before);
        var a=CharStore.GetAvatarInventory(saved).Single(x=>x.Slot==index);
        var packet=Packets.UpdateAvatar14(a.Slot,a.ItemId,a.Period,a.PurchasedAt,a.Ability,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),CharStore.GetAvatarBagSocket(saved,a.Slot));
        await SendAsync(stream,s,0,14,AvatarTintRows.Bag(packet,CharStore.AvatarTints(saved)),"artifact-clone14");
        _log.Write($"DIAG clone-ok char={before.Id} ticket={card} slot={index} product={a.ItemId}");
        return true;
    }
}
