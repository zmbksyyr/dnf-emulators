#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool IsPortableForge(long id) =>
        PortableCraft.Rules.Value.Items.GetValueOrDefault(id)?[0]==2;

    // town/shonan/shonan_workshop.map and _storm: Jun, NPC 124, 1233/198.
    private static bool AtJunForge(GameSession s,CharRow row) =>
        s.Town==11 && s.Area==1 && row.Level>=75 &&
        QuestCatalog.EffectiveCompleted(row).Contains(3616u) &&
        Math.Abs((long)s.X-1233)<=180 && Math.Abs((long)s.Y-198)<=100;

    private async Task HandleForgeWeaponAsync(Stream stream,GameSession s,byte[] body)
    {
        // list, position, weapon, material position, display-name length and
        // display name, mode. The name is not used to identify the equipment.
        if (!StandardEquipmentTown(s) || s.Selected is not {} row || EpicReplay(s,430,s.EpicSequence) ||
            EpicReplay(s,80,s.EpicSequence) ||
            body.Length<14 || body.Length>142 || BitConverter.ToUInt32(body,9)!=body.Length-14 ||
            body[^1]>1)
        {
            await SendAsync(stream,s,1,430,Packets.Fail(20),"forge-request430");
            return;
        }

        byte list=body[0];
        ushort slot=BitConverter.ToUInt16(body,1),source=BitConverter.ToUInt16(body,7);
        uint item=BitConverter.ToUInt32(body,3);
        long material=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==source).ItemId;
        bool portable=body[^1]==1;
        if (!(portable ? IsPortableForge(material) && PortableEquipmentReady(s,material,source) :
                material==3326 && AtJunForge(s,row)) ||
            _store.ForgeWeapon(row,list,slot,item,source) is not {} result)
        {
            await SendAsync(stream,s,1,430,Packets.Fail(20),"forge-unavailable430");
            return;
        }
        RememberEpic(s,430,s.EpicSequence);
        ApplyTicketRow(s,result.Row);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,source);
        Wire.PutU32(ack,(uint)result.Remaining);
        ack.Add(result.Previous);
        ack.Add(result.Result);
        ack.Add(checked((byte)result.State.Forge));
        ack.Add(list);
        Wire.PutU16(ack,slot);
        await SendAsync(stream,s,1,430,ack.ToArray(),"weapon-forge430");
        await SendCraftChangesAsync(stream,s,row);
        if (list==3)
        {
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,11,item,
                CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"forge-worn14");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"forge-town2");
        }
    }
}
