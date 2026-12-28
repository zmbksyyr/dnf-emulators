#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// Presets contain references only. Reordering a bag must not change what a row
// selects, and losing a piece must never let a saved row recreate it.
internal sealed class AvatarPresets
{
    internal const long Ticket = 490704493;
    internal const string Key = "avatar_presets";
    internal static readonly Encoding Names = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    public sealed record Part(int Slot,long Item,int Period,long Purchased,int Ability);
    public sealed record Preset(string Name,Part[] Parts);
    public int Selected { get; set; }
    public List<Preset> Rows { get; set; } = [new("",[]), new("",[])];

    internal static AvatarPresets Read(CharRow row)
    {
        var state = row.StateJson.Contains("\"avatar_presets\"")
            ? JsonNode.Parse(row.StateJson)?[Key]?.Deserialize<AvatarPresets>() : null;
        state ??= new();
        if (state.Rows.Count is <2 or >6 || (uint)state.Selected>=state.Rows.Count)
            throw new InvalidDataException("Invalid avatar preset count");
        state.Rows[state.Selected] = state.Rows[state.Selected] with {
            Parts = CharStore.GetWornAvatars(row).Where(a=>IsPart(a.Slot))
                .Select(a=>new Part(a.Slot,a.ItemId,a.Period,a.PurchasedAt,a.Ability)).ToArray()
        };
        return state;
    }

    internal static bool IsPart(int slot) => slot is >=0 and <=10 or 24;
    internal string Save(string json)
    {
        var root=JsonNode.Parse(json)!.AsObject();
        root[Key]=JsonSerializer.SerializeToNode(this);
        return root.ToJsonString();
    }

    internal static byte[] ActivePacket(CharRow row) => Packet(row,Read(row).Selected);

    internal static byte[] Packet(CharRow row, int index=-1)
    {
        if(row==null)return S100LogBytes.Select1585.ToArray();
        var state=Read(row);
        var worn=CharStore.GetWornAvatars(row);
        var bag=CharStore.GetAvatarInventory(row);
        var colors=CharStore.AvatarTints(row);
        var on=CharStore.GetWornAvatarSockets(row);
        var off=CharStore.GetAvatarBagSockets(row);
        var linked=AvatarLooks.Resolve(row).ToDictionary(t=>t.Slot,t=>t.Visual);
        using var bytes=new MemoryStream();
        using var writer=new BinaryWriter(bytes);
        if(index<0){writer.Write((byte)state.Selected);writer.Write((byte)state.Rows.Count);}
        for(int i=0;i<state.Rows.Count;i++)
        {
            if(index>=0 && i!=index)continue;
            var preset=state.Rows[i];
            writer.Write((byte)i);
            var name=Names.GetBytes(preset.Name);
            writer.Write(name.Length);writer.Write(name);
            long counter=bytes.Position;
            writer.Write((byte)0);
            byte count=0;
            foreach(var part in preset.Parts.OrderBy(a=>a.Slot))
            {
                bool equipped=worn.Any(a=>a.Slot==part.Slot && a.ItemId==part.Item && a.PurchasedAt==part.Purchased &&
                    a.Ability==part.Ability && a.Period==part.Period);
                var found=bag.FirstOrDefault(a=>a.ItemId==part.Item && a.PurchasedAt==part.Purchased &&
                    a.Ability==part.Ability && a.Period==part.Period);
                if(!equipped && found.ItemId==0)continue;
                int key=equipped ? CharStore.WornTint+part.Slot : found.Slot;
                byte[]? sockets=equipped ? on.GetValueOrDefault(part.Slot) : off.GetValueOrDefault(found.Slot);
                writer.Write((byte)(part.Slot==24 ? 11 : part.Slot));
                writer.Write((uint)part.Item);
                writer.Write(equipped ? linked.GetValueOrDefault(part.Slot) : 0u);
                writer.Write((uint)(colors.GetValueOrDefault(key)?.Color ?? 0));
                writer.Write(0u);
                byte[] block=new byte[30];
                if(sockets!=null)Array.Copy(sockets,block,Math.Min(30,sockets.Length));
                writer.Write(block);
                count++;
            }
            bytes.GetBuffer()[counter]=count;
        }
        return bytes.ToArray();
    }
}

public sealed partial class CharStore
{
    internal CharRow? ExpandAvatarPreset(CharRow row,ushort slot)
    {
        var presets=AvatarPresets.Read(row);
        if(presets.Rows.Count>=6 || IsLockedForOpening(row,slot))return null;
        var bag=GetInventory(row);
        int i=bag.FindIndex(t=>t.Slot==slot && t.ItemId==AvatarPresets.Ticket && t.Count>0);
        if(i<0)return null;
        if(bag[i].Count==1)bag.RemoveAt(i);
        else bag[i]=(slot,AvatarPresets.Ticket,bag[i].Count-1);
        presets.Rows.Add(new("",[]));
        return CommitCharacterState(row,presets.Save(WithInventory(row.StateJson,bag)));
    }

    internal CharRow? ChangeAvatarPreset(CharRow row,ushort op,byte[] body)
    {
        var presets=AvatarPresets.Read(row);
        var rows=presets.Rows;
        if(body.Length==0 || body[0]>=rows.Count)return null;
        int first=body[0];
        string json=row.StateJson;
        if(op==1585)
        {
            if(body.Length is <5 or >260 || BitConverter.ToUInt32(body,1)!=body.Length-5)return null;
            string name;
            try { name=AvatarPresets.Names.GetString(body,5,body.Length-5); }
            catch(DecoderFallbackException){return null;}
            if(name.Contains('\0'))return null;
            rows[first]=rows[first] with {Name=name};
        }
        else if(op==1587)
        {
            if(body.Length!=2 || body[1]>=rows.Count || body[1]==first)return null;
            int second=body[1];
            (rows[first],rows[second])=(rows[second],rows[first]);
            if(presets.Selected==first)presets.Selected=second;
            else if(presets.Selected==second)presets.Selected=first;
        }
        else if(op==1586 && body.Length==1)
        {
            if(first==presets.Selected)return row;
            var next=SwitchAvatarPreset(row,rows[first].Parts);
            if(next==null)return null;
            json=next;
            presets.Selected=first;
        }
        else return null;
        return CommitCharacterState(row,presets.Save(json));
    }

    private static string? SwitchAvatarPreset(CharRow row,AvatarPresets.Part[] target)
    {
        var gear=GetEquipment(row).ToList();
        var bag=GetAvatarInventory(row);
        var worn=GetWornAvatars(row);
        if(gear.Count(e=>AvatarPresets.IsPart(e.EquipSlot))!=worn.Count ||
            worn.Any(a=>!gear.Any(e=>e.EquipSlot==a.Slot && e.ItemId==a.ItemId)) ||
            target.Select(a=>a.Slot).Distinct().Count()!=target.Length)return null;
        var before=AvatarTints(row);
        var colors=new Dictionary<int,AvatarTint>(before);
        var keep=new HashSet<int>();
        var incoming=new List<(int Slot,long ItemId,int Period,long PurchasedAt,int Ability)>();
        var newTints=new Dictionary<int,AvatarTint>();
        var locked=GetAvatarSortLocks(row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var part in target)
        {
            int slot=part.Slot;
            if(!AvatarPresets.IsPart(slot) || part.Item<=0 || part.Item>=uint.MaxValue ||
                (slot==24 && (GetEquipSlotStat(row)&8)==0) ||
                AvatarWornSlot(part.Item)!=(slot==24 ? 9 : slot) ||
                !AvatarOptionRules.CanWear(row,part.Item,part.Ability) ||
                Packets.AvatarExpiry(part.Period,part.Purchased,now).AvatarValue==uint.MaxValue)return null;
            if(worn.Any(a=>a.Slot==slot && a.ItemId==part.Item && a.PurchasedAt==part.Purchased &&
                a.Period==part.Period && a.Ability==part.Ability)){keep.Add(slot);continue;}
            // Older saves key socket data by template and purchase timestamp.
            // Never guess which copy should carry the socket or tint.
            var candidates=bag.Where(a=>a.ItemId==part.Item && a.PurchasedAt==part.Purchased).ToArray();
            if(candidates.Length!=1 || worn.Any(a=>a.ItemId==part.Item && a.PurchasedAt==part.Purchased))return null;
            var source=candidates[0];
            if(source.Count!=1 || source.Period!=part.Period || source.Ability!=part.Ability || locked.Contains(source.Slot))return null;
            bag.Remove(source);
            incoming.Add((slot,part.Item,part.Period,part.Purchased,part.Ability));
            if(colors.Remove(source.Slot,out var tint))newTints.Add(WornTint+slot,tint);
        }
        var free=bag.Select(a=>a.Slot).ToHashSet();
        var changed=new HashSet<int>();
        foreach(var old in worn.Where(a=>!keep.Contains(a.Slot)).ToArray())
        {
            if(bag.Any(a=>a.ItemId==old.ItemId && a.PurchasedAt==old.PurchasedAt) ||
                worn.Count(a=>a.ItemId==old.ItemId && a.PurchasedAt==old.PurchasedAt)>1)return null;
            int dest=FirstFreeSlot(free,0,GetAvatarCapacity(row)-1);
            if(dest<0)return null;
            free.Add(dest);
            bag.Add((dest,old.ItemId,old.Period,old.PurchasedAt,1,old.Ability));
            if(colors.Remove(WornTint+old.Slot,out var tint))newTints.Add(dest,tint);
            worn.Remove(old);
            changed.Add(old.Slot);
        }
        worn.AddRange(incoming);
        foreach(var item in incoming)changed.Add(item.Slot);
        foreach(var pair in newTints)colors.Add(pair.Key,pair.Value);
        gear.RemoveAll(e=>AvatarPresets.IsPart(e.EquipSlot));
        gear.AddRange(worn.Select(a=>(a.Slot,(uint)a.ItemId)));
        var sockets=CollectAvatarSockets(row.StateJson);
        string json=WithEquipment(row.StateJson,gear);
        json=WithAvatarInventory(json,bag,sockets);
        json=WithWornAvatars(json,worn,sockets);
        json=WriteTints(json,colors);
        foreach(var slot in changed.Where(i=>i is >=0 and <=8 or 10))
            json=AvatarLooks.OnChange(row.StateJson,json,slot);
        var check=row with{StateJson=json};
        if(!GetAvatarInventory(check).OrderBy(a=>a.Slot).SequenceEqual(bag.OrderBy(a=>a.Slot)) ||
           !GetWornAvatars(check).OrderBy(a=>a.Slot).SequenceEqual(worn.OrderBy(a=>a.Slot)) ||
           !GetEquipment(check).OrderBy(a=>a.EquipSlot).SequenceEqual(gear.OrderBy(a=>a.EquipSlot)) ||
           AvatarTints(check).Count!=before.Count)return null;
        return json;
    }
}

public sealed partial class GameServer
{
    private bool CanUseAvatarPreset(GameSession s) => CurrentPlayer(s) && s.Phase=="Town" && !IsDuelChannel(s);

    private async Task ExpandAvatarPresetAsync(Stream stream,GameSession s,ushort slot)
    {
        var saved=s.Selected!=null && CanUseAvatarPreset(s)?_store.ExpandAvatarPreset(s.Selected,slot):null;
        if(saved==null){await SendTicket507FailAsync(stream,s,slot,220);return;}
        ApplyTicketRow(s,saved);
        byte[] ack=[1,..BitConverter.GetBytes(slot),0,..BitConverter.GetBytes(220u)];
        await SendAsync(stream,s,1,507,ack,"avatar-preset-expanded");
        await SendAsync(stream,s,0,1585,AvatarPresets.Packet(saved),"avatar-preset-list");
        long left=CharStore.GetInventory(saved).FirstOrDefault(a=>a.Slot==slot).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0?AvatarPresets.Ticket:uint.MaxValue,left),"avatar-preset-ticket");
        _log.Write($"DIAG avatar-preset-expanded char={saved.Id} rows={AvatarPresets.Read(saved).Rows.Count}");
    }

    private async Task HandleAvatarPresetAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var before=s.Selected;
        var saved=before!=null && CanUseAvatarPreset(s)?_store.ChangeAvatarPreset(before,op,body):null;
        if(saved==null || before==null){await SendAsync(stream,s,1,op,Packets.Fail(19),"avatar-preset-rejected");return;}
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,op,new byte[]{1}.Concat(body).ToArray(),"avatar-preset-ack");
        if(op==1586 && before!=saved)
        {
            await SendAsync(stream,s,0,1587,AvatarPresets.Packet(saved,AvatarPresets.Read(before).Selected),"avatar-preset-previous");
            await SendAvatarInventoryAsync(stream,s);
            await SendAsync(stream,s,0,13,Packets.WornSnapshot13(saved),"avatar-preset-worn");
            await SendAsync(stream,s,0,1437,AvatarLooks.CloneSources(saved),"avatar-preset-sources");
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"avatar-preset-appearance");
            await RestoreAppearanceAsync(stream,s);
            await SendSelfActorAsync(stream,s,TownUserInfo549For(s),"avatar-preset-actor");
            await RefreshTownSkillsAsync(stream,s);
        }
        await SendAsync(stream,s,0,1585,AvatarPresets.Packet(saved),"avatar-preset-refresh");
    }
}
