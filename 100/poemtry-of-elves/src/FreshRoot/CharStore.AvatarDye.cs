#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? MoveAvatarWithTint(CharRow row,IReadOnlyList<(int EquipSlot,uint ItemId)>? equipment,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> bag,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,int Ability)>? worn,int first,int second)
    {
        if(!row.StateJson.Contains("\"avatar_dyes\"",StringComparison.Ordinal))
            return ApplyItemMove(row.AccountId,row.Id,equipment,null,bag,worn,second>=WornTint?second-WornTint:-1);
        string state=row.StateJson;
        if(equipment!=null)state=WithEquipment(state,equipment);
        var sockets=CollectAvatarSockets(row.StateJson);
        state=WithAvatarInventory(state,bag,sockets);
        if(worn!=null)
        {
            state=WithWornAvatars(state,worn,sockets);
            if(second-WornTint is >=0 and <=8 or 10)state=AvatarLooks.OnChange(row.StateJson,state,second-WornTint);
        }
        state=ExchangeTints(state,row,first,second,first);
        var check=row with{StateJson=state};
        if(!GetAvatarInventory(check).OrderBy(a=>a.Slot).SequenceEqual(bag.OrderBy(a=>a.Slot)) ||
           worn!=null && !GetWornAvatars(check).OrderBy(a=>a.Slot).SequenceEqual(worn.OrderBy(a=>a.Slot)) ||
           AvatarTints(row).Count!=AvatarTints(check).Count)return null;
        return CommitCharacterState(row,state);
    }

    internal sealed record AvatarTint(long Item, int Period, long Started, ushort Color);

    // Slot numbers in the bag and on the actor are independent. An empty
    // entry has no tint. Old characters don't need a data conversion.
    internal const int WornTint = 65536;
    internal static Dictionary<int,AvatarTint> AvatarTints(CharRow row)
    {
        if(!row.StateJson.Contains("\"avatar_dyes\"",StringComparison.Ordinal))return new();
        using var json = JsonDocument.Parse(row.StateJson);
        if (!json.RootElement.TryGetProperty("avatar_dyes", out var data)) return new();
        var tints=data.Deserialize<Dictionary<int,AvatarTint>>() ?? new();
        var bag=GetAvatarInventory(row);
        var worn=GetWornAvatars(row);
        foreach(var (key,tint) in tints.ToArray())
            if(tint==null || tint.Color is 0 or >47 || !(key<WornTint
              ? bag.Any(a=>a.Slot==key && a.ItemId==tint.Item && a.Period==tint.Period && a.PurchasedAt==tint.Started && a.Count==1)
              : worn.Any(a=>a.Slot==key-WornTint && a.ItemId==tint.Item && a.Period==tint.Period && a.PurchasedAt==tint.Started)))
                tints.Remove(key);
        return tints;
    }

    private static string WriteTints(string state,Dictionary<int,AvatarTint> tints)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        if (tints.Count == 0) root.Remove("avatar_dyes");
        else root["avatar_dyes"] = JsonSerializer.SerializeToNode(tints);
        return root.ToJsonString();
    }

    private static string ExchangeTints(string state, CharRow row, int incoming, int outgoing, int returned)
    {
        var tints = AvatarTints(row);
        if (tints.Count == 0) return state;
        tints.Remove(incoming,out var a);
        tints.Remove(outgoing,out var b);
        tints.Remove(returned);
        if (a != null) tints[outgoing] = a;
        if (b != null)
        {
            // Existing wear code assigns the current timestamp to legacy zero-time outfits when returned.
            var back=GetAvatarInventory(row with {StateJson=state}).FirstOrDefault(a=>a.Slot==returned);
            tints[returned]=b.Started<=0 && back.ItemId==b.Item && back.Period==b.Period
                ? b with {Started=back.PurchasedAt} : b;
        }
        return WriteTints(state,tints);
    }

    private static readonly HashSet<long> Excluded = [401500284,401550316,401600072,402500249,402550287,402600062,403500246,403550280,403600061,404500249,404550286,404600062,405500244,405550284,405600061,406500260,406550302,406600067,407500261,407550295,407600063,408500247,408550277,408600063,409500249,409550285,409600097,412500266,412550311,412600271,413500383,413550420,413600091,414500335,414550366,414600085,415500309,415550347,415600087,416500270,416550304,416600074];
    internal sealed record DyeResult(CharRow Row, long Material, long Remaining, ushort Color);

    internal DyeResult? DyeAvatar(CharRow row,ushort source,ushort target)
    {
        var bag = GetInventory(row);
        if (bag.Count(i => i.Slot == source) != 1 || target>=GetAvatarCapacity(row)) return null;
        var material = bag.First(i => i.Slot == source);
        if (!AvatarDyes.IsMaterial(material.ItemId) || material.Count <= 0 ||
            !AllowedBagPosition(row,material.ItemId,source)) return null;
        var avatars = GetAvatarInventory(row);
        if (avatars.Count(i => i.Slot == target) != 1) return null;
        var item = avatars.First(i => i.Slot == target);
        if (item.Count != 1 || Excluded.Contains(item.ItemId) || GiftCatalog.AvatarSlot(item.ItemId) is < 0 or > 7 ||
            Packets.AvatarExpiry(item.Period,item.PurchasedAt,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue == uint.MaxValue)
            return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (LockedForCraft(root,source) || LockedForCraft(root,AvatarSortLockBase+target) || root["avatar_locks"] != null &&
            (root["avatar_locks"] is not JsonObject locks || locks.ContainsKey(target.ToString()))) return null;
        var tints = AvatarTints(row);
        if (tints.TryGetValue(target,out var old) &&
            (old == null || old.Item != item.ItemId || old.Period != item.Period || old.Started != item.PurchasedAt))
            return null;
        int color = AvatarDyes.Color(material.ItemId,item.ItemId,old?.Color ?? 0);
        if (color < 0 || !ConsumeCraft(bag,source,material.ItemId,1)) return null;
        if (material.Count == 1 && !ClearBagPosition(root,row,source,false)) return null;
        if (color == 0) tints.Remove(target);
        else tints[target] = new(item.ItemId,item.Period,item.PurchasedAt,(ushort)color);
        var next = WriteReceivedItems(row,root.ToJsonString(),bag);
        if (next == null) return null;
        var saved = CommitCharacterState(row,WriteTints(next,tints));
        return saved == null ? null : new(saved,material.ItemId,material.Count-1,(ushort)color);
    }
}

internal static class AvatarTintRows
{
    // All three CN100 layouts carry the same optional four-byte color data,
    // preceded by its length. Keep the original rows for undyed items.
    private static byte[] AddColor(byte[] bytes,int at,ushort color)
    {
        if (color is 0 or > 47 || at < 0 || at+4 > bytes.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)) != 0) return bytes;
        var result = new byte[bytes.Length+4];
        bytes.AsSpan(0,at).CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at),4);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at+4),color);
        bytes.AsSpan(at+4).CopyTo(result.AsSpan(at+8));
        return result;
    }

    // NOTI13/14 list 1: 3-byte prefix, 153-byte item, socket blob, dye
    // blob and the trailing field. Our original socket length is zero.
    internal static byte[] Bag(byte[] bytes,Dictionary<int,CharStore.AvatarTint> tints)
    {
        if (tints.Count == 0 || bytes.Length < 168 || bytes[0] != 1 ||
            !tints.TryGetValue(BitConverter.ToUInt16(bytes,3),out var tint) ||
            tint == null || BitConverter.ToUInt32(bytes,5) != tint.Item ||
            BitConverter.ToUInt32(bytes,156) != bytes.Length-168) return bytes;
        return AddColor(bytes,bytes.Length-8,tint.Color);
    }

    // Apply after normal pet/aura and stat-row processing so their offsets
    // still refer to the unchanged original layout. Process back to front.
    internal static byte[] Scene(byte[] packet,CharRow row)
    {
        var tints = CharStore.AvatarTints(row);
        if (tints.Count == 0 || packet.Length < 511 || packet[0] != 0) return packet;
        int rows = 151 + BitConverter.ToInt32(packet,147) + 6;
        if (rows < 157 || rows+14*25 > packet.Length || packet[rows-1] != 14) return packet;
        for (int part = 7; part >= 0; part--)
        {
            int at = rows+part*25;
            if (packet[at] == part && tints.TryGetValue(CharStore.WornTint+part,out var tint) &&
                tint != null && BitConverter.ToUInt32(packet,at+1) == tint.Item)
                packet = AddColor(packet,at+5,tint.Color);
        }
        return packet;
    }

    internal static byte[] Actor(byte[] packet,CharRow row)
    {
        var tints = CharStore.AvatarTints(row);
        if (tints.Count == 0 || packet.Length < 134 || packet[0] != 1) return packet;
        // Mode1WithEquipment writes the eight dyeable parts first in
        // ascending order. Stop before any non-avatar or companion.
        var rows=new List<(int At,ushort Color)>();
        int at=134;
        for(int i=0;i<packet[133] && at+123<=packet.Length && packet[at]<=7;i++)
        {
            int length=Packets.ActorAvatarRowLength(packet,at);
            if(at+length>packet.Length)return packet;
            if(tints.TryGetValue(CharStore.WornTint+packet[at],out var tint) &&
               BitConverter.ToUInt32(packet,at+1)==tint.Item)
                rows.Add((at+length-89,tint.Color));
            at+=length;
        }
        for(int i=rows.Count-1;i>=0;i--)packet=AddColor(packet,rows[i].At,rows[i].Color);
        return packet;
    }
}

public sealed partial class GameServer
{
    // CN100 C490. Both indexes are supplied by the native dye window.
    private async Task HandleAvatarDyeAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length != 4 || !StandardEquipmentTown(s) || !CurrentPlayer(s) || s.Selected is not { } row ||
            _store.DyeAvatar(row,BitConverter.ToUInt16(body,0),BitConverter.ToUInt16(body,2)) is not { } change)
        {
            await SendAsync(stream,s,1,490,Packets.Fail(17),"avatar-dye-rejected490");
            return;
        }
        ApplyTicketRow(s,change.Row);
        ushort slot = BitConverter.ToUInt16(body,0);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack,BitConverter.ToUInt16(body,2));
        Wire.PutU32(ack,4);
        Wire.PutU16(ack,change.Color);
        Wire.PutU16(ack,0);
        await SendAsync(stream,s,1,490,ack.ToArray(),"avatar-dye490");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,change.Remaining > 0 ? change.Material : uint.MaxValue,
            change.Remaining),"avatar-dye-material14");
        await SendAvatarInventoryAsync(stream,s);
    }
}
