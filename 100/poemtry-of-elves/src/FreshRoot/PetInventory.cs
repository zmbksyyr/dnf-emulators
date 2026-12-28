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
    // Pet artifacts that are actually worn live at internal slots 272..274 and are
    // published to the client as worn slots 27..29 (red/blue/green), matching the
    // native row layout verified against the 110 server reference.
    public static bool IsWornArtifactSlot(int slot) => slot >= 272 && slot <= 274;
    public static int ArtifactStoreSlot(int wireSlot) => wireSlot - 27 + 272;
    public static int ArtifactWireSlot(int storeSlot) => storeSlot - 272 + 27;
    // Pet artifacts need a unique non-zero QualitySeed (the client object key; 110
    // rejects 0 / >=999999999). Assign it in the plan, never inside Write: the commit
    // verifies Read(candidate)==plan.Pets, so mutating during serialization fails the write.
    public static List<PetItem> NormalizeSeeds(IReadOnlyList<PetItem> pets)
    {
        var list = pets.ToList();
        var used = list.Where(p=>p.Serial>1).Select(p=>p.Serial).ToHashSet();
        for(int i=0;i<list.Count;i++)
        {
            var p=list[i];
            if(p.Serial<=1 && (IsArtifactSlot(p.Slot) || IsWornArtifactSlot(p.Slot)))
            {
                uint seed;
                do { seed=(uint)Random.Shared.Next(2,999999999); } while(!used.Add(seed));
                list[i]=p with{Serial=seed};
            }
        }
        return list;
    }
    // The client numbers the 宠物装备 grid by *position* (160 + cell index), not by the
    // slot value we store, and its move requests carry that computed slot. Any hole in
    // our 160..215 block therefore makes it ask for slots that do not exist server-side
    // ("Pet artifact source is empty"), and it never issues the reverse drag at all.
    // Compact the block to 160,161,... in the plan so both sides agree.
    public static List<PetItem> NormalizeArtifactSlots(IReadOnlyList<PetItem> pets)
    {
        var list = pets.ToList();
        var order = Enumerable.Range(0,list.Count).Where(i=>IsArtifactSlot(list[i].Slot)).OrderBy(i=>list[i].Slot).ToArray();
        int next = 160;
        foreach(int i in order)
        {
            if(list[i].Slot != next) list[i]=list[i] with{Slot=next};
            next++;
        }
        return list;
    }
    public static string Write(string state, IReadOnlyList<PetItem> pets)
    {
        var list = pets.ToList();
        var creatures = list.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        if(list.Count > 274 || list.Any(p=>p.Serial==0 || p.Item==0 || (p.Slot<0 || p.Slot>274)&&p.Slot!=1000&&p.Slot!=1001)
            || list.Select(p=>p.Slot).Distinct().Count()!=list.Count || creatures.Select(p=>p.Serial).Distinct().Count()!=creatures.Length)
            throw new InvalidDataException("Invalid pet inventory");
        var json=JsonNode.Parse(state)!.AsObject();json["pet_inventory"]=JsonSerializer.SerializeToNode(list);return json.ToJsonString();
    }
    // 110 Core: row[6] carries QualitySeed (or the creature NativeSerial) and must be
    // non-zero and < 999999999 (LocalSpecialAssetsPackets rejects 0 / >=999999999).
    // A constant 1 collides across every pet artifact instance, so the client drops the row.
    public static uint ArtifactSeed(PetItem p) => p.Serial > 1 ? p.Serial : (uint)((p.Item*2654435761UL+7UL)%999999998UL+1UL);
    public static byte[] Core(PetItem p, int? slot=null)
    {
        int s = slot ?? p.Slot;
        bool artifact=IsArtifactSlot(s) || (s>=27 && s<=29);
        var b=new byte[153];BitConverter.GetBytes((ushort)s).CopyTo(b,0);
        BitConverter.GetBytes(p.Item).CopyTo(b,2);BitConverter.GetBytes(artifact ? ArtifactSeed(p) : p.Serial).CopyTo(b,6);
        if(IsCreatureSlot(p.Slot)) {
            // Serve100.dll (S100 原生) WriteInventoryItem creature branch: [6]=serial,
            // [22]=U32 remaining seconds via ItemExpirationRules.CreatureValue, which is
            // 0 for permanent creatures. It never writes 0xFFFFFFFF there.
            BitConverter.GetBytes(0u).CopyTo(b,22);
            BitConverter.GetBytes(p.EnchantCard).CopyTo(b,14); b[18]=p.EnchantStage;
        }
        return b;
    }
    public static byte[] Actor(byte[] packet, CharRow row)
    {
        var pets=Read(row);var p=pets.SingleOrDefault(p=>p.Slot==1000);var skin=pets.SingleOrDefault(p=>p.Slot==1001);
        if(p==null&&skin==null&&!pets.Any(x=>IsWornArtifactSlot(x.Slot)))return packet;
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
            if(actorSlot<=11) rowLen=Packets.ActorAvatarRowLength(packet,offset);
            else if(actorSlot==26||actorSlot==33)rowLen=119;
            else {int extra=packet[offset+35]*4;int n=packet[offset+38+extra];rowLen=115+extra+(n>0?3*n+2:0);
            }
            offset+=rowLen;
        }
        var records=new List<byte>();int added=0;
        if(p!=null){records.AddRange(ActorRow(p,26));added++;}
        // Never clone a player's equipment row. It may carry a Black Purgatory
        // option at +102, gems, fusion or myth options. Use the clean native
        // non-creature template even when the player has no regular equipment.
        for(int wire=27;wire<=29;wire++)
        {
            var art=pets.FirstOrDefault(x=>x.Slot==ArtifactStoreSlot(wire));
            if(art==null)continue;
            records.AddRange(ArtifactActorRow(art,wire));added++;
        }
        if(skin!=null){records.AddRange(ActorRow(skin,33));added++;}
        var result=new byte[packet.Length+records.Count];packet.AsSpan(0,offset).CopyTo(result);records.ToArray().CopyTo(result,offset);packet.AsSpan(offset).CopyTo(result.AsSpan(offset+records.Count));result[133]+=(byte)added;return result;
    }
    // Worn pet artifact in Mode1: generic equipment row (NativeEquipmentFields.CreateRow,
    // non-creature branch). 27..29 take quality from Core153[6..10) (=0) and durability
    // from Core153[11..13) (=artifact value, 0 for permanent), everything else instance
    // specific is cleared.
    static byte[] ArtifactActorRow(PetItem art,int wire)
    {
        var row=S100LogBytes.TownUserInfo549.AsSpan(249,115).ToArray();
        Array.Clear(row,102,4);
        row[0]=(byte)wire;
        BitConverter.GetBytes(art.Item).CopyTo(row,1);
        BitConverter.GetBytes(0u).CopyTo(row,5);
        row[9]=0;
        BitConverter.GetBytes((ushort)0).CopyTo(row,10);
        BitConverter.GetBytes(0u).CopyTo(row,14);
        BitConverter.GetBytes(0u).CopyTo(row,18);
        BitConverter.GetBytes(0u).CopyTo(row,22);
        row[26]=0;row[27]=0;BitConverter.GetBytes((ushort)0).CopyTo(row,28);
        return row;
    }
    public static byte[] ActorRow(PetItem pet,byte slot){
        // Native fields contain length-prefixed late blocks. Padding with 119 zero
        // bytes changes where the native reader finds the next equipment row.
        var row=Convert.FromHexString("1abba1e617020000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000040000000000000008000000000000000000000000050000000000000000010000000001000000000100000000000000000400000000000000050000000000000000");row[0]=slot;BitConverter.GetBytes(pet.Item).CopyTo(row,1);BitConverter.GetBytes(pet.Serial).CopyTo(row,5);
        // Native Serve100.dll NativeEquipmentFields.CreateRow writes the Mode1 row as:
        // U8 actorSlot(0) U32 item(1) U32 creature_key_or_quality(5) U8[9] U16 dur(10)
        // U16(121)(12) U32 linked(14) U32 randomAvatar(18) U32 aux(22) U8 auxByte(26)
        // U8[27] U16(28) then, for creature slots 26/33 only, U32 creature value(30).
        // The aux dword is literally U32(Core153[14..18)) and auxByte is Core153[18],
        // i.e. the enchant card and its stage sit at 22/26 in Mode1 - not 14/18 (list3
        // layout) and not 16/20 (the 110 ActorRowBody layout we had been using).
        BitConverter.GetBytes(pet.EnchantCard).CopyTo(row,22);row[26]=pet.EnchantStage;
        BitConverter.GetBytes(0u).CopyTo(row,30);return row;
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
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);var rows=pets.Where(p=>p.Slot<272&&p.Slot!=1001).ToArray();
        w.Write((byte)7);w.Write((ushort)rows.Length);foreach(var p in rows)w.Write(Core(p));return ms.ToArray();
    }
    // Worn pet artifacts: three fixed rows at wire slots 27..29.
    public static byte[] ArtifactRows(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();
        for(int wire=27;wire<=29;wire++)
        {
            var p=pets.FirstOrDefault(x=>x.Slot==ArtifactStoreSlot(wire));
            if(p==null)
            {
                var empty=new byte[153];
                BitConverter.GetBytes((ushort)wire).CopyTo(empty,0);
                BitConverter.GetBytes(uint.MaxValue).CopyTo(empty,2);
                ms.Write(empty);
            }
            else ms.Write(Core(p,wire));
        }
        return ms.ToArray();
    }
    // Serve100.dll PetArtifactPackets.Worn: the three worn artifacts ride ONE list3
    // packet — U8(3) + U16(3) + rows at wire slots 27/28/29 (empty = item 0xFFFFFFFF),
    // 3B header with no expansion word.
    public static byte[] ArtifactWorn13(IReadOnlyList<PetItem> pets)
    {
        var rows=ArtifactRows(pets);
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
        w.Write((byte)3);w.Write((ushort)3);w.Write(rows);return ms.ToArray();
    }
    static byte[] EmptyRow(int slot)
    {
        var row=new byte[153];
        BitConverter.GetBytes((ushort)slot).CopyTo(row,0);
        BitConverter.GetBytes(uint.MaxValue).CopyTo(row,2);
        return row;
    }
    // op13 list3 snapshot of the worn pet channel: creature 26 + artifacts 27/28/29
    // (+ skin 33 when the skin slot is unlocked). Native keeps every one of these on
    // the list3 channel (CharacterPackets.EquipmentRows walks all worn rows) and then
    // refreshes 27..29 separately on op14; sending the snapshot without the artifact
    // rows leaves the three frames empty even though op14 arrives.
    public static byte[] WornSnapshot(IReadOnlyList<PetItem> pets, bool skinUnlocked)
    {
        var rows=new List<byte>();
        var pet=pets.FirstOrDefault(x=>x.Slot==1000);
        rows.AddRange(pet!=null?Core(pet,26):EmptyRow(26));
        rows.AddRange(ArtifactRows(pets));
        if(skinUnlocked){var skin=pets.FirstOrDefault(x=>x.Slot==1001);rows.AddRange(skin!=null?Core(skin,33):EmptyRow(33));}
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
        w.Write((byte)3);w.Write(checked((ushort)(skinUnlocked?5:4)));w.Write(rows.ToArray());return ms.ToArray();
    }
    public static byte[] Details(IReadOnlyList<PetItem> pets)
    {
        var creatures = pets.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)creatures.Length);
        foreach(var p in creatures){w.Write(p.Serial);w.Write(p.Satiety);w.Write((byte)0);w.Write(p.Exp);w.Write(p.Level);var name=System.Text.Encoding.GetEncoding(54936).GetBytes(p.Name);w.Write(name.Length);w.Write(name);w.Write((byte)0);}return ms.ToArray();
    }
    // Single-row op14 list3 body (U8(3)+U16(1)+153-row) — the only worn-update shape
    // this client demonstrably applies (equipment equip/unequip uses it).
    public static byte[] WornRow153(PetItem p,int wire)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
        w.Write((byte)3);w.Write((ushort)1);w.Write(Core(p,wire));return ms.ToArray();
    }
    // Native S100 login op14 delete row for a worn pet slot (S100LogBytes.ItemUpdate14A/B,
    // decoded 20261215): U8(3)+U16(1)+153B row with slot U16@0, item 0xFFFFFFFF@2,
    // everything else zero. The native server clears empty worn pet slots 27/28/29/33
    // with exactly this shape at login.
    public static byte[] WornDeleteRow153(int wire)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
        var row=new byte[153];BitConverter.GetBytes((ushort)wire).CopyTo(row,0);BitConverter.GetBytes(uint.MaxValue).CopyTo(row,2);
        w.Write((byte)3);w.Write((ushort)1);w.Write(row);return ms.ToArray();
    }
    // 110CN LocalSpecialAssetsPackets.Satiety (NOTI103): serial U32 + satiety U32.
    public static byte[] Satiety(uint serial,byte value)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
        w.Write(serial);w.Write((uint)value);return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendPetsAsync(Stream stream, GameSession s)
    {
        if(s.Selected==null)return;var pets=PetInventory.Read(s.Selected);
        await SendAsync(stream,s,0,105,PetInventory.Details(pets),"pet-details");
        // 110CN BuildWornRestoreAfterMode1: per-pet NOTI103 satiety follows the
        // creature notice, before the creature-bag list.
        foreach(var p in pets.Where(x=>PetInventory.IsCreatureSlot(x.Slot)&&x.Serial>0&&x.Satiety<=100))
            await SendAsync(stream,s,0,103,PetInventory.Satiety(p.Serial,p.Satiety),"pet-satiety103");
        await SendAsync(stream,s,0,13,PetInventory.Bag(pets),"pet-bag");
        await SendAsync(stream,s,0,13,Packets.WornSnapshot13(s.Selected),"equipment-pet-worn13");
        // The client rebuilds the local actor on dungeon return. Restore the
        // flag in slot 32 with its socket data after the replacement snapshot.
        var medal=CharStore.GetEquipment(s.Selected).FirstOrDefault(x=>x.EquipSlot==32);
        if(medal.ItemId!=0)
        {
            await SendAsync(stream,s,0,13,MedalInventory(s.Selected),"restore-medal-bag13");
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(32,32,medal.ItemId,
                CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected)),"restore-medal32");
        }
        // Serve100.dll keeps the whole worn pet channel on the list3 snapshot (26 +
        // 27/28/29, +33 when the skin slot is unlocked) and then re-sends 27..29 on
        // UPDATE_ITEM_LIST (op14). The per-slot op14 shape below is the one this client
        // demonstrably applies (same shape equipment equip/unequip uses), so the three
        // frames arrive both as rows in the snapshot and as explicit updates.
        await SendAsync(stream,s,0,14,PetInventory.ArtifactWorn13(pets),"pet-artifact-worn14");
        int last=(CharStore.GetEquipSlotStat(s.Selected)&32)!=0?33:29;
        for(int wire=27;wire<=last;wire++)
        {
            var row=pets.FirstOrDefault(x=>x.Slot==PetInventory.ArtifactStoreSlot(wire))
                ?? (wire==33?pets.FirstOrDefault(x=>x.Slot==1001):null);
            var body=row!=null?PetInventory.WornRow153(row,wire):PetInventory.WornDeleteRow153(wire);
            await SendAsync(stream,s,0,14,body,$"pet-worn-row14-{wire}");
        }
        // Reconcile the native item cache through its equipment update path too.
        // Actor appearance alone does not establish the equipped inventory item.
        var weapon=CharStore.GetEquipment(s.Selected).FirstOrDefault(e=>e.EquipSlot==11);
        await SendAsync(stream,s,0,14,Packets.WornUpdate14(12,11,weapon.ItemId,
            CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected)),"weapon-worn14-reconcile");
    }
    private MoveOutcome MovePet(GameSession s,byte src,ushort from,byte dst,ushort to,uint count)
    {
        if((src==3&&from>=27&&from<=29)||(dst==3&&to>=27&&to<=29))
            return MoveWornPetArtifact(s,src,from,dst,to,count);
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

    // Pet artifact (red/blue/green) equip and unequip: bag 7:160..215 <-> worn 3:27..29.
    private MoveOutcome MoveWornPetArtifact(GameSession s,byte src,ushort from,byte dst,ushort to,uint count)
    {
        if(s.Selected==null)return MoveFail("Pet artifact move without a character");
        if(count!=1)return MoveFail("Pet artifact moves are single-instance");
        if(!((src==3&&dst==7)||(src==7&&dst==3)))return MoveFail("Invalid pet artifact containers");
        var pets=PetInventory.Read(s.Selected);
        if(src==3&&!(from>=27&&from<=29))return MoveFail("Invalid worn pet artifact slot");
        if(src==7&&!PetInventory.IsArtifactSlot(from))return MoveFail("Source is not a pet artifact bag slot");
        int origin=src==3?PetInventory.ArtifactStoreSlot(from):from;
        var item=pets.FirstOrDefault(p=>p.Slot==origin);
        if(item==null)
        {
            // S100 sends an unequip as bag→worn: src=7:<a bag slot that holds nothing>,
            // dst=3:<the frame being emptied>, with dstInst = the worn artifact. There is
            // no bag item to read, so resolve it from the worn side instead. Without this
            // the request died with "Pet artifact source is empty" and the frame stayed.
            if(src==7&&dst==3&&to>=27&&to<=29)
            {
                var worn=pets.FirstOrDefault(p=>p.Slot==PetInventory.ArtifactStoreSlot(to));
                if(worn!=null)return MoveWornPetArtifact(s,3,(ushort)to,7,ushort.MaxValue,count);
            }
            return MoveFail("Pet artifact source is empty");
        }
        int target;
        if(dst==3)
        {
            if(!(to>=27&&to<=29))return MoveFail("Invalid worn pet artifact target");
            target=PetInventory.ArtifactStoreSlot(to);
            int want=GiftCatalog.ArtifactWornSlot(item.Item);
            if(want!=to)return MoveFail($"Pet artifact {item.Item} does not fit slot {to}");
        }
        else if(dst==7)
        {
            if(to==ushort.MaxValue)target=CharStore.FirstFreeSlot(pets.Where(p=>PetInventory.IsArtifactSlot(p.Slot)).Select(p=>p.Slot).ToHashSet(),160,215);
            else if(PetInventory.IsArtifactSlot(to))target=to;
            else return MoveFail("Invalid pet artifact bag target");
            if(target<0)return MoveFail("Pet artifact bag is full");
        }
        else return MoveFail("Unsupported pet artifact route");
        var other=pets.FirstOrDefault(p=>p.Slot==target);
        if(other!=null)
        {
            // The displaced artifact must fit where it lands. Swapping worn→bag
            // lands it on `from` (a wire worn slot); bag→worn returns it to the bag
            // where any artifact fits. Comparing against `from` unconditionally
            // rejected every bag→worn move onto an occupied slot ("no reaction").
            if(src==3&&GiftCatalog.ArtifactWornSlot(other.Item)!=from)return MoveFail("Pet artifact target is occupied");
            pets.Remove(other);pets.Add(other with{Slot=origin});
        }
        pets.Remove(item);pets.Add(item with{Slot=target});
        var updated=_store.CommitPets(s.Selected,pets);
        if(updated==null)return MoveFail("Pet artifact save failed");
        s.Selected=updated;
        return new MoveOutcome(true,"",item.Item,count,(ushort)(dst==3?to:target),false,false,new());
    }
}

public sealed partial class CharStore
{
    public CharRow CommitPets(CharRow expected,IReadOnlyList<PetItem> pets)
        => CommitGift(expected,new GiftCatalog.Plan(0,0,GetInventory(expected),GetAvatarInventory(expected),new(),new()){Pets=pets.ToList()});
}



