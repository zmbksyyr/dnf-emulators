using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;
public sealed partial class CharStore
{
    public sealed record AvatarParcel(string Sender,long Item,long Purchased,int Ability,long Expires);
    public static List<AvatarParcel> Parcels(CharRow row) =>
        (JsonNode.Parse(row.StateJson)?["shop_parcels"]?.Deserialize<List<AvatarParcel>>()??new())
            .Where(x=>x.Expires>DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToList();
    private static string WithParcels(string state,List<AvatarParcel> items)
    {
        var data=JsonNode.Parse(state).AsObject();
        data["shop_parcels"]=JsonSerializer.SerializeToNode(items);
        return data.ToJsonString();
    }
    public static bool CanPostAvatar(long id) => AbsoluteAvatarCatalog.TryGetInput(id,out int grade,out _) && grade is 1 or 2;
    public CharRow PostAvatar(CharRow row,int slot,long id,int recipientId)
    {
        if(recipientId==row.Id || recipientId<=0 || !CanPostAvatar(id))return null;
        var recipient=FindCharacter(recipientId);
        if(recipient==null || recipient.AccountId!=row.AccountId)return null;
        var bag=GetInventory(row);
        if(!BladeSongConsume(bag,490710937,1,new()) || !BladeSongConsume(bag,490710574,10,new()))return null;
        var avatars=GetAvatarInventory(row);
        var source=avatars.FirstOrDefault(x=>x.Slot==slot&&x.ItemId==id);
        if(source.Count!=1 || source.Period!=3 || !avatars.Remove(source))return null;
        var parcels=Parcels(recipient);
        if(parcels.Count>=100)return null;
        parcels.Add(new(row.Name,id,source.PurchasedAt,source.Ability,DateTimeOffset.UtcNow.AddDays(60).ToUnixTimeSeconds()));
        var after=row with{StateJson=WithAvatarInventory(WithInventory(row.StateJson,bag),avatars)};
        var receiver=recipient with{StateJson=WithParcels(recipient.StateJson,parcels)};
        return SaveServicePair(row,after,recipient,receiver)?after:null;
    }
    public CharRow CollectAvatar(CharRow row)
    {
        var parcels=Parcels(row);
        if(parcels.Count==0)return null;
        var avatars=GetAvatarInventory(row);
        int slot=FirstFreeSlot(avatars.Select(i=>i.Slot).ToHashSet(),0,ushort.MaxValue-1);
        if(slot<0)return null;
        var parcel=parcels[0];
        avatars.Add((slot,parcel.Item,3,parcel.Purchased,1,parcel.Ability));
        parcels.RemoveAt(0);
        return CommitCharacterState(row,WithAvatarInventory(WithParcels(row.StateJson,parcels),avatars));
    }
}