#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task RenamePetAsync(Stream stream, GameSession s, byte[] body)
    {
        var before = s.Selected;
        int len = body.Length >= 7 ? BitConverter.ToInt32(body,3) : 0;
        var encoding = Encoding.GetEncoding(54936);
        if (before == null || !StandardEquipmentTown(s) || EpicReplay(s,100,s.EpicSequence) || len is <=0 or >20 ||
            len+7!=body.Length || body[2] is not (0 or 7))
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-invalid100");
            return;
        }
        string requested = encoding.GetString(body,7,len);
        if (string.IsNullOrWhiteSpace(requested) || requested.Any(char.IsControl) ||
            !encoding.GetBytes(requested).AsSpan().SequenceEqual(body.AsSpan(7)))
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-invalid100");
            return;
        }
        string name = requested=="没有名字" ? "" : requested;
        var pending=s.PetRenameTarget;
        var saved = pending.HasValue && pending.Value.Character!=before.Id ? null :
            _store.RenamePet(before,body[2],BitConverter.ToUInt16(body),name,pending?.Serial);
        if (saved == null)
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-rejected100");
            return;
        }
        RememberEpic(s,100,s.EpicSequence);
        s.PetRenameTarget=null;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,100,Packets.Ack(body[..3]),"pet-name100");
        var actor = new List<byte>();
        Wire.PutU16(actor,(ushort)saved.Id);
        var text = encoding.GetBytes(name);
        Wire.PutU32(actor,(uint)text.Length);
        actor.AddRange(text);
        await SendAsync(stream,s,0,101,actor.ToArray(),"pet-name101");
        foreach(var peer in _online.Values.Distinct().Where(p=>p!=s && CurrentPlayer(p) &&
            p.Phase=="Town" && p.Stream!=null && SharesTown(s,p)).ToArray())
            await SendToSessionAsync(peer,0,101,actor.ToArray(),"pet-name-peer101");
        if(body[2]==0)await SendCraftChangesAsync(stream,s,before);
        await SendPetsAsync(stream,s);
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-name-scene2");
    }


    // C44 opens the picker only. C100, C430 and C451 commit the item.
    private async Task<bool> TryOpenSixToolAsync(Stream stream,GameSession s,byte list,ushort slot,uint instance,uint code)
    {
        if(list is not (0 or 7) || s.Selected is not {} row)return false;
        long id=list==7 ? PetInventory.Read(row).FirstOrDefault(p=>p.Slot==slot)?.Item??0 :
            CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot && i.Count>0).ItemId;
        bool tool=id==25 || (list==0 && (ArtifactCloneCN.Ticket(id) || AvatarChangeCN.Tool(id)!=0 || IsPortableForge(id) || OpensConversion(id)));
        if(!tool && !ArtifactCloneCN.Ticket(code) && code!=25 && AvatarChangeCN.Tool(code)==0 && !IsPortableForge(code) && !OpensConversion(code))return false;
        if(!tool || !StandardEquipmentTown(s) || (code!=0 && code!=id) ||
           (list==0 && !PortableEquipmentReady(s,id,slot)) ||
           (id==25 && !CharStore.CanOpenRename(row,list,slot)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"tool-denied44");
            return true;
        }
        if(id==25)
            s.PetRenameTarget=(row.Id,PetInventory.Read(row).Single(p=>p.Slot==1000).Serial);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(list);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)id);
        await SendAsync(stream,s,1,44,ack.ToArray(),"tool-open44");
        return true;
    }
}

public sealed partial class CharStore
{
    internal static bool CanOpenRename(CharRow row,byte list,int slot)
    {
        var pets=PetInventory.Read(row);
        if(pets.Count(p=>p.Slot==1000 && p.Serial>0)!=1 ||
           pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count)return false;
        return list==7 ? PetInventory.IsFoodSlot(slot) && pets.Any(p=>p.Slot==slot && p.Item==25 && p.Serial>0)
            : list==0 && GearSlotsOpen(row,slot) && GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==25 && i.Count>0);
    }

    internal CharRow? RenamePet(CharRow row,byte list,int slot,string name,uint? expectedSerial)
    {
        if(!CanOpenRename(row,list,slot))return null;
        var pets=PetInventory.Read(row);
        var pet=pets.Single(p=>p.Slot==1000);
        if(pet.Name==name || (expectedSerial.HasValue && pet.Serial!=expectedSerial))return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if(root["pet_rename_ms"] is {} then && now-then.GetValue<long>()<10000)return null;
        // Edit only the two referenced rows, preserving unknown legacy fields.
        var rows=root["pet_inventory"]!.AsArray();
        rows[pets.IndexOf(pet)]!["Name"]=name;
        root["pet_rename_ms"]=now;
        string next;
        if(list==7)
        {
            int index=pets.FindIndex(p=>p.Slot==slot);
            if(pets[index].Serial==1)rows.RemoveAt(index);
            else rows[index]!["Serial"]=pets[index].Serial-1;
            next=root.ToJsonString();
        }
        else
        {
            var bag=GetInventory(row);
            if(!EpicSpend(root,bag,slot,25,1))return null;
            next=WithInventory(root.ToJsonString(),bag);
        }
        return CommitCharacterState(row,next);
    }
}
