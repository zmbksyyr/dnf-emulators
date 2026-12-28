using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameSession
{
    internal uint CooldownPotion;
    internal long PotionStart, PotionRun;
    internal byte[] PotionTimer(bool effect)
    {
        if(CooldownPotion==0 || PotionRun!=DungeonEnteredAt.UtcTicks || PlayerDead || Phase!="Dungeon")return [0];
        int duration=CooldownPotion==2600021?600:effect && CooldownPotion is not (10163825 or 10163828)?180:1800;
        long remaining=PotionStart+duration-DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(remaining<=0)return [0];
        return [1,..BitConverter.GetBytes(CooldownPotion),..BitConverter.GetBytes((uint)remaining)];
    }
}

public sealed partial class CharStore
{
    internal CharRow? SpendCooldownPotion(CharRow row,int slot,long id)
    {
        var bag=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(!EpicSpend(root,bag,slot,id,1))return null;
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),bag));
    }
}

public sealed partial class GameServer
{
    private static bool Group13(long id)=>id is 2600021 or 10088631 or 10088637 or 10088698 or 10163825 or 10163828;
    private async Task UseCooldownPotionAsync(Stream stream,GameSession s,ushort slot,uint instance,uint supplied,long id)
    {
        var before=s.Selected;
        // Group 13 effects are applied natively by C44. Do not add a second
        // server-side modifier. The DPL variants are restricted to their maps.
        if(!CurrentPlayer(s)||s.Phase!="Dungeon"||s.PlayerDead||s.SettlementStarted||s.DungeonId==0||
           (supplied!=0 && supplied!=id)|| (id is 10163825 or 10163828 && s.DungeonId is not (5347 or 5348)) ||
           s.PotionTimer(false)[0]!=0 || _store.SpendCooldownPotion(before,slot,id) is not {} saved)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"cooldown-potion-denied");
            return;
        }
        ApplyTicketRow(s,saved);
        s.PotionRun=s.DungeonEnteredAt.UtcTicks;
        s.PotionStart=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        s.CooldownPotion=(uint)id;
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);ack.Add(0);Wire.PutU32(ack,instance);Wire.PutU32(ack,(uint)id);
        await SendAsync(stream,s,1,44,ack.ToArray(),"cooldown-potion44");
        await SendCraftChangesAsync(stream,s,before);
    }
}
