using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed record PetItem(int Slot, uint Item, uint Serial, string Name = "", byte Level = 1, uint Exp = 0, byte Satiety = 100, uint EnchantCard = 0, byte EnchantStage = 0);

public static class PetInventory
{
    public static List<PetItem> Read(CharRow row)
    {
        using var doc = JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("pet_inventory", out var pets)
            ? JsonSerializer.Deserialize<List<PetItem>>(pets.GetRawText()) ?? new() : new();
    }
    public static bool IsCreatureSlot(int slot) => (slot >= 0 && slot <= 159) || slot == 1000 || slot == 1001;
    public static bool IsArtifactSlot(int slot) => slot >= 160 && slot <= 215;
    public static bool IsFoodSlot(int slot) => slot >= 216 && slot <= 271;
    public static string Write(string state, IReadOnlyList<PetItem> pets)
    {
        var creatures = pets.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        if(pets.Count > 274 || pets.Any(p=>p.Serial==0 || p.Item==0 || (p.Slot<0 || p.Slot>271)&&p.Slot!=1000&&p.Slot!=1001)
            || pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count || creatures.Select(p=>p.Serial).Distinct().Count()!=creatures.Length)
            throw new InvalidDataException("Invalid pet inventory");
        var json=JsonNode.Parse(state)!.AsObject();json["pet_inventory"]=JsonSerializer.SerializeToNode(pets);return json.ToJsonString();
    }
    public static byte[] Core(PetItem p, int? slot=null)
    {
        int s = slot ?? p.Slot;
        var b=new byte[153];BitConverter.GetBytes((ushort)s).CopyTo(b,0);
        BitConverter.GetBytes(p.Item).CopyTo(b,2);BitConverter.GetBytes(IsArtifactSlot(s) ? 1u : p.Serial).CopyTo(b,6);
        if(IsCreatureSlot(p.Slot)) { BitConverter.GetBytes(-1).CopyTo(b,22); BitConverter.GetBytes(p.EnchantCard).CopyTo(b,14); b[18]=p.EnchantStage; }
        return b;
    }
    public static byte[] Actor(byte[] packet, CharRow row)
    {
        var pets=Read(row);var p=pets.SingleOrDefault(p=>p.Slot==1000);var skin=pets.SingleOrDefault(p=>p.Slot==1001);if(p==null&&skin==null)return packet;
        // DIAG fix-seal-actor: walk rows by content, not fixed lengths.
        // Avatar rows (actorSlot<=11: slots 0-10 + title 24->11) are 123B, no unseal segment.
        // Equipment rows (actorSlot>=12: weapon 11->12, armor 12-17->13-18) carry the
        // unseal segment: count byte at [offset+38]; row = 115 + (n>0 ? 3n+2 : 0).
        // Fixed-length walking put the 119B pet row inside the last equipment row
        // once any worn item was unsealed (test4: -17B with 5 unsealed items).
        int offset=134;
        for(int i=0;i<packet[133];i++)
        {
            int actorSlot=packet[offset];
            int rowLen;
            if(actorSlot<=11) rowLen=123;
            else if(actorSlot==26||actorSlot==33)rowLen=119;
            else {int extra=packet[offset+35]*4;int n=packet[offset+38+extra];rowLen=115+extra+(n>0?3*n+2:0);}
            offset+=rowLen;
        }
        var records=new List<byte>();if(p!=null)records.AddRange(ActorRow(p,26));if(skin!=null)records.AddRange(ActorRow(skin,33));
        var result=new byte[packet.Length+records.Count];packet.AsSpan(0,offset).CopyTo(result);records.ToArray().CopyTo(result,offset);packet.AsSpan(offset).CopyTo(result.AsSpan(offset+records.Count));result[133]+=(byte)(records.Count/119);return result;
    }
    public static byte[] ActorRow(PetItem pet,byte slot){
        // Native fields contain length-prefixed late blocks. Padding with 119 zero
        // bytes changes where the native reader finds the next equipment row.
        var row=Convert.FromHexString("1abba1e617020000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000040000000000000008000000000000000000000000050000000000000000010000000001000000000100000000000000000400000000000000050000000000000000");row[0]=slot;BitConverter.GetBytes(pet.EnchantCard).CopyTo(row,13);row[17]=pet.EnchantStage;BitConverter.GetBytes(pet.Item).CopyTo(row,1);BitConverter.GetBytes(pet.Serial).CopyTo(row,5);BitConverter.GetBytes(uint.MaxValue).CopyTo(row,30);return row;
    }

    public static byte[] Scene(byte[] packet,CharRow row)
    {
        var p=Read(row).SingleOrDefault(p=>p.Slot==1000);if(p==null)return packet;
        int rows=151+BitConverter.ToInt32(packet,147)+6;
        int tail=rows+14*25+(BitConverter.ToUInt32(packet,rows+9*25+12)>0?4:0);
        int at=tail+34;if(at+9>packet.Length||BitConverter.ToUInt32(packet,at+4)!=0)throw new InvalidDataException("Unexpected scene pet layout");
        var visual=Read(row).SingleOrDefault(p=>p.Slot==1001)??p;BitConverter.GetBytes(visual.Item).CopyTo(packet,at);packet[at+8]=1;return packet;
    }
    public static byte[] Bag(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);var rows=pets.Where(p=>p.Slot<1000&&p.Slot!=1001).ToArray();
        w.Write((byte)7);w.Write((ushort)rows.Length);foreach(var p in rows)w.Write(Core(p));return ms.ToArray();
    }
    public static byte[] Details(IReadOnlyList<PetItem> pets)
    {
        var creatures = pets.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)creatures.Length);
        foreach(var p in creatures){w.Write(p.Serial);w.Write(p.Satiety);w.Write((byte)0);w.Write(p.Exp);w.Write(p.Level);var name=System.Text.Encoding.GetEncoding(54936).GetBytes(p.Name);w.Write(name.Length);w.Write(name);w.Write((byte)0);}return ms.ToArray();
    }
    public static byte[] Worn(IReadOnlyList<PetItem> pets,bool skinUnlocked=false)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)3);w.Write((ushort)(skinUnlocked?2:1));
        var p=pets.SingleOrDefault(p=>p.Slot==1000);if(p!=null)w.Write(Core(p,26));else{var empty=new byte[153];empty[0]=26;BitConverter.GetBytes(uint.MaxValue).CopyTo(empty,2);w.Write(empty);}if(skinUnlocked){var skin=pets.SingleOrDefault(p=>p.Slot==1001);if(skin!=null)w.Write(Core(skin,33));else{var empty=new byte[153];BitConverter.GetBytes((ushort)33).CopyTo(empty,0);BitConverter.GetBytes(uint.MaxValue).CopyTo(empty,2);w.Write(empty);}}return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendPetsAsync(Stream stream, GameSession s)
    {
        if(s.Selected==null)return;var pets=PetInventory.Read(s.Selected);
        await SendAsync(stream,s,0,105,PetInventory.Details(pets),"pet-details");
        await SendAsync(stream,s,0,13,PetInventory.Bag(pets),"pet-bag");
        await SendAsync(stream,s,0,13,Packets.WornSnapshot13(s.Selected),"equipment-pet-worn13");
        // Reconcile the native item cache through its equipment update path too.
        // Actor appearance alone does not establish the equipped inventory item.
        var weapon=CharStore.GetEquipment(s.Selected).FirstOrDefault(e=>e.EquipSlot==11);
        await SendAsync(stream,s,0,14,Packets.WornUpdate14(12,11,weapon.ItemId,
            CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected)),"weapon-worn14-reconcile");
    }
    private MoveOutcome MovePet(GameSession s,byte src,ushort from,byte dst,ushort to,uint count)
    {
        if((src==7&&from>271)||(dst==7&&to>271&&to!=ushort.MaxValue))return MoveFail("Pet bag slot out of range");
        if((src==3||dst==3)&&(count!=1 || (src==7&&from>159) || (dst==7&&to>159&&to!=ushort.MaxValue)))return MoveFail("Unsupported pet equip route");
        if(!((src==7 && (dst==7 || dst==3))||(src==3&&dst==7)))return MoveFail("Unsupported pet route");
        if(((src==3&&from==33)||(dst==3&&to==33))&&(CharStore.GetEquipSlotStat(s.Selected)&32)==0)return MoveFail("Pet skin slot locked");
        var pets=PetInventory.Read(s.Selected!);int origin=src==3?(from==33?1001:1000):from;
        if(src==3&&from!=26&&from!=33)return MoveFail("Invalid pet worn slot");
        int target=dst==3?(to==33?1001:1000):to;
        if(dst==3&&to!=26&&to!=33&&to!=ushort.MaxValue)return MoveFail("Invalid pet target slot");
        if(target==ushort.MaxValue)target=CharStore.FirstFreeSlot(pets.Where(p=>p.Slot<160).Select(p=>p.Slot).ToHashSet(),0,159);
        if(target<0 || (target>271&&target!=1000&&target!=1001)||origin==target)return MoveFail("Pet bag full or invalid slot");
        if(src==7&&dst==7){
            bool sameZone=(PetInventory.IsCreatureSlot(origin)&&PetInventory.IsCreatureSlot(target))
                ||(PetInventory.IsArtifactSlot(origin)&&PetInventory.IsArtifactSlot(target))
                ||(PetInventory.IsFoodSlot(origin)&&PetInventory.IsFoodSlot(target));
            if(!sameZone)return MoveFail("Cross-category pet bag move");
        }
        var pet=pets.SingleOrDefault(p=>p.Slot==origin);
        var other=pets.SingleOrDefault(p=>p.Slot==target);
        if(pet==null&&other==null)return MoveFail("Both pet slots are empty");
        if(pet!=null)pets.Remove(pet);
        if(other!=null){pets.Remove(other);pets.Add(other with{Slot=origin});}
        if(pet!=null)pets.Add(pet with{Slot=target});
        var updated=_store.CommitPets(s.Selected!,pets);if(updated==null)return MoveFail("Pet save failed");s.Selected=updated;
        return new MoveOutcome(true,"",(pet??other)!.Item,count,(ushort)(dst==3?(target==1001?33:26):target),false,false,new());
    }
}

public sealed partial class CharStore
{
    public CharRow CommitPets(CharRow expected,IReadOnlyList<PetItem> pets)
        => CommitGift(expected,new GiftCatalog.Plan(0,0,GetInventory(expected),GetAvatarInventory(expected),new(),new()){Pets=pets.ToList()});
}



