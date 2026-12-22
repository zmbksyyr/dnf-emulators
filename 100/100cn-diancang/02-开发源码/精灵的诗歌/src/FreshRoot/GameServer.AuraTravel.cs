using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record AuraDestination(uint Town,byte Area,int Level);
    private sealed record AuraTravelData(long[] Auras,AuraDestination[] Destinations);
    private static readonly Lazy<AuraTravelData> AuraTravel=new(()=>{
        var asm=typeof(GameServer).Assembly;
        using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("aura-travel.json")))!;
        var travel=JsonSerializer.Deserialize<AuraTravelData>(input)!;
        return travel with { Auras = [..travel.Auras,..ModCatalog.Data.Travel] };
    });
    private async Task AuraTravelAsync(Stream stream,GameSession s,byte[] body)
    {
        // Captured native462: two FFFFFFFF source sentinels, town U32,
        // area U8, x/y U16, direction U8. This path consumes no inventory item.
        bool owner=s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town";
        if(!owner||body.Length!=18||BitConverter.ToUInt32(body,0)!=uint.MaxValue||BitConverter.ToUInt32(body,4)!=uint.MaxValue){_log.Write("DIAG aura-travel rejected invalid owner or request");return;}
        var aura=CharStore.GetWornAvatars(s.Selected!).SingleOrDefault(a=>a.Slot==9);
        uint town=BitConverter.ToUInt32(body,8);byte area=body[12];ushort x=BitConverter.ToUInt16(body,13),y=BitConverter.ToUInt16(body,15);
        var destination=AuraTravel.Value.Destinations.SingleOrDefault(d=>d.Town==town&&d.Area==area);
        if(!AuraTravel.Value.Auras.Contains(aura.ItemId)||destination==null||s.Selected!.Level<destination.Level||x>short.MaxValue||y>short.MaxValue||body[17]>7){_log.Write($"DIAG aura-travel rejected unavailable aura/destination town={town} area={area}");return;}
        s.Town=town;s.Area=area;s.X=x;s.Y=y;s.Dir=body[17];
        RememberPublicTown(s);
        await TownBurstAsync(stream,s);
        await SyncTownPresenceAsync(s,36,Array.Empty<byte>());
        _log.Write($"DIAG aura-travel accepted char={s.Selected!.Id} town={town} area={area} x={x} y={y}");
    }
}
