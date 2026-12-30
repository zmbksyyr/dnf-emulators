#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EndkeeperAdmission(PvfEndkeeperEntryCatalog entries, Cn115ShopInventory shop)
{
    public bool SupportsEvent(QuestAdventureProfile profile)
    {
        if (profile.DisableDrop || profile.Id!=PvfEndkeeperEntryCatalog.EventId || !profile.Ordinary || profile.Quest!=0 || profile.Rooms.Length!=1) return false;
        var map=profile.Rooms[0].Map;
        return map.MapId is 400007767 or 400007768 && map.Records.Count(r=>r.Length>=12 &&
            BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))==entries.EventReward.Boss)==1;
    }

    public bool ValidateEventPlan(QuestAdventureProfile profile,Cn115Inventory inventory) =>
        EventGroundDrop(profile,entries.EventReward.Boss,inventory) is not null;

    public byte[]? EventGroundDrop(QuestAdventureProfile profile, uint defeated, Cn115Inventory inventory)
    {
        var reward=entries.EventReward;
        if (defeated!=reward.Boss || !SupportsEvent(profile)) return null;
        return inventory.NewGroundState(reward.Item,reward.Count);
    }

    public EndkeeperAdmission? Quote(QuestAdventureProfile profile, CharacterRecord character)
    {
        var rule=entries.Find(profile.Id);
        if(rule==null || entries.Fingerprint!=PvfEndkeeperEntryCatalog.RequiredFingerprint || !profile.Ordinary || profile.Quest!=0 ||
           !rule.EarlyProcessEntryCost || rule.RequiredItems.Count!=1 || rule.LimitPartyCount<1 || character.Level<rule.MinimumRequiredLevel ||
           profile.Rooms.Length!=1 || profile.NoFatigue || profile.StartFatigue is not >0 || rule.FreeEntryClearCount!=30)return null;
        if(profile.Id==PvfEndkeeperEntryCatalog.EventId && !SupportsEvent(profile))return null;
        var item=rule.RequiredItems[0];
        // [SERVER_POLICY] No external PC-room or pass benefits are assumed for the isolated profile.
        if(item.ItemId!=10362429 || item.DefaultCount!=(profile.Id==PvfEndkeeperEntryCatalog.NormalId?49:98))return null;
        var slots=shop.Destination((uint)item.ItemId);
        if(slots.Space!=0 || slots.First<1 || slots.Last<slots.First)return null;
        return new(profile.Id,rule.MinimumRequiredLevel,(uint)item.ItemId,item.DefaultCount,rule.FreeEntryClearCount,slots.First,slots.Last){OmenPool=entries.OmenPool};
    }
}
