#nullable enable
using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn110EliteSquadR37
{
    public sealed record Ally(int Id,int OwnerId,int Room,bool Following,int Generation);
    public static Ally[] Continue(Ally[] existing)=>existing;
    public static Ally[] NabelTransition(Ally[] existing,int room)=>existing.Select(x=>x with { Room=room }).ToArray();
    public static Ally[] ApplyPreload(Ally[] allies,int currentRoom,int preloadRoom)=>allies.Select(x=>x.Room==currentRoom ? x : x).ToArray();
    public static Ally[] RestoreToOwnerRoom(Ally[] allies,int ownerId,int actualRoom)=>allies.Select(x=>x.OwnerId==ownerId ? x with { Room=actualRoom } : x).ToArray();
    public static bool LatePreloadMayOverwriteActualRoom=>false;
    public static (string intelligence,string clone,string sun) BundledScriptVersions()=>("1.0.0","1.2.2","1.0.7");
}
