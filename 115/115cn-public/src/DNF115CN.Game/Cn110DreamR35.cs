#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110DreamR35
{
    public sealed record Session(long CharacterId, int ResourceGeneration, bool Connected, bool RewardRestored);
    public static Session Enter(long characterId, bool questReady, bool fameReady, int resourceGeneration)
    {
        if(!questReady) throw new InvalidOperationException("missing quest");
        if(!fameReady) throw new InvalidOperationException("missing fame");
        return new(characterId,resourceGeneration,true,false);
    }
    public static Session Disconnect(Session s) => s with { Connected=false };
    public static bool BlocksOtherDungeon(Session s) => s.Connected;
    public static bool AcceptResourceGeneration(Session s, int currentGeneration) => s.ResourceGeneration==currentGeneration;
    public static Session FinishNightmare(Session s, bool exited) => exited ? s with { RewardRestored=true } : s;
}
