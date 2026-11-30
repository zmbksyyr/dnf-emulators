using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed record PetItem(int Slot, uint Item, uint Serial, string Name = "", byte Level = 1, uint Exp = 0, byte Satiety = 100);

public static class PetInventory
{
    public static List<PetItem> Read(CharRow row)
    {
        using var doc = JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("pet_inventory", out var pets)
            ? JsonSerializer.Deserialize<List<PetItem>>(pets.GetRawText()) ?? new() : new();
    }
    public static string Write(string state, IReadOnlyList<PetItem> pets)
    {
        if(pets.Count > 161 || pets.Any(p=>p.Serial==0 || p.Item==0 || (p.Slot<0 || p.Slot>159)&&p.Slot!=1000)
            || pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count || pets.Select(p=>p.Serial).Distinct().Count()!=pets.Count)
            throw new InvalidDataException("Invalid pet inventory");
        var json=JsonNode.Parse(state)!.AsObject();json["pet_inventory"]=JsonSerializer.SerializeToNode(pets);return json.ToJsonString();
    }
    public static byte[] Core(PetItem p, int? slot=null)
    {
        var b=new byte[153];BitConverter.GetBytes((ushort)(slot??p.Slot)).CopyTo(b,0);
        BitConverter.GetBytes(p.Item).CopyTo(b,2);BitConverter.GetBytes(p.Serial).CopyTo(b,6);
        BitConverter.GetBytes(-1).CopyTo(b,22);return b;
    }
    public static byte[] Actor(byte[] packet, CharRow row)
    {
        var p=Read(row).SingleOrDefault(p=>p.Slot==1000);if(p==null)return packet;
        int offset=134;for(int i=0;i<packet[133];i++){int actorSlot=packet[offset];offset+=actorSlot<=11?123:115;}
        var actor=new byte[119];actor[0]=26;BitConverter.GetBytes(p.Item).CopyTo(actor,1);BitConverter.GetBytes(p.Serial).CopyTo(actor,5);BitConverter.GetBytes(-1).CopyTo(actor,24);
        var result=new byte[packet.Length+actor.Length];packet.AsSpan(0,offset).CopyTo(result);actor.CopyTo(result,offset);packet.AsSpan(offset).CopyTo(result.AsSpan(offset+actor.Length));result[133]++;return result;
    }
    public static byte[] Scene(byte[] packet,CharRow row)
    {
        var p=Read(row).SingleOrDefault(p=>p.Slot==1000);if(p==null)return packet;
        int rows=151+BitConverter.ToInt32(packet,147)+6;
        int tail=rows+14*25+(BitConverter.ToUInt32(packet,rows+9*25+12)>0?4:0);
        int at=tail+34;if(at+9>packet.Length||BitConverter.ToUInt32(packet,at+4)!=0)throw new InvalidDataException("Unexpected scene pet layout");
        BitConverter.GetBytes(p.Item).CopyTo(packet,at);packet[at+8]=1;return packet;
    }
    public static byte[] Bag(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);var rows=pets.Where(p=>p.Slot!=1000).ToArray();
        w.Write((byte)7);w.Write((ushort)rows.Length);foreach(var p in rows)w.Write(Core(p));return ms.ToArray();
    }
    public static byte[] Details(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)pets.Count);
        foreach(var p in pets){w.Write(p.Serial);w.Write(p.Satiety);w.Write((byte)0);w.Write(p.Exp);w.Write(p.Level);var name=System.Text.Encoding.GetEncoding(54936).GetBytes(p.Name);w.Write(name.Length);w.Write(name);w.Write((byte)0);}return ms.ToArray();
    }
    public static byte[] Worn(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)3);w.Write((ushort)1);
        var p=pets.SingleOrDefault(p=>p.Slot==1000);if(p!=null)w.Write(Core(p,26));else{var empty=new byte[153];empty[0]=26;BitConverter.GetBytes(uint.MaxValue).CopyTo(empty,2);w.Write(empty);}return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendPetsAsync(Stream stream, GameSession s)
    {
        if(s.Selected==null)return;var pets=PetInventory.Read(s.Selected);
        await SendAsync(stream,s,0,105,PetInventory.Details(pets),"pet-details");
        await SendAsync(stream,s,0,13,PetInventory.Bag(pets),"pet-bag");
        await SendAsync(stream,s,0,13,PetInventory.Worn(pets),"pet-worn");
    }
    private MoveOutcome MovePet(GameSession s,byte src,ushort from,byte dst,ushort to,uint count)
    {
        if(count!=1 || !((src==7 && (dst==7 || dst==3))||(src==3&&dst==7)))return MoveFail("Unsupported pet route");
        var pets=PetInventory.Read(s.Selected!);int origin=src==3?1000:from;
        if(src==3&&from!=26)return MoveFail("Invalid pet worn slot");
        int target=dst==3?1000:to;
        if(dst==3&&to!=26&&to!=ushort.MaxValue)return MoveFail("Invalid pet target slot");
        if(target==ushort.MaxValue)target=CharStore.FirstFreeSlot(pets.Where(p=>p.Slot!=1000).Select(p=>p.Slot).ToHashSet(),0,159);
        if(target<0 || (target>159&&target!=1000)||origin==target)return MoveFail("Pet bag full or invalid slot");
        var pet=pets.SingleOrDefault(p=>p.Slot==origin);
        var other=pets.SingleOrDefault(p=>p.Slot==target);
        if(pet==null&&other==null)return MoveFail("Both pet slots are empty");
        if(pet!=null)pets.Remove(pet);
        if(other!=null){pets.Remove(other);pets.Add(other with{Slot=origin});}
        if(pet!=null)pets.Add(pet with{Slot=target});
        var updated=_store.CommitPets(s.Selected!,pets);if(updated==null)return MoveFail("Pet save failed");s.Selected=updated;
        return new MoveOutcome(true,"",(pet??other)!.Item,count,(ushort)(dst==3?26:target),false,false,new());
    }
}

public sealed partial class CharStore
{
    public CharRow CommitPets(CharRow expected,IReadOnlyList<PetItem> pets)
        => CommitGift(expected,new GiftCatalog.Plan(0,0,GetInventory(expected),GetAvatarInventory(expected),new(),new()){Pets=pets.ToList()});
}



