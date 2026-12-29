#nullable enable
using System;
namespace DNF115CN.Game.Protocol;
public static class Cn110CompanionR38
{
    public sealed record Companion(int Channel,bool Busy,bool InRaid,bool Ready,int Hp,int Mp,int Generation);
    public static Companion MoveChannel(Companion c,int channel)=>c.Busy?c:c with{Channel=channel};
    public static bool CanInvite(Companion c,bool raidInvite)=>!c.Busy && (!raidInvite || !c.InRaid);
    public static Companion JoinRaid(Companion c,int leaderChannel)=>c with{Channel=leaderChannel,InRaid=true,Ready=true};
    public static Companion RefreshLobby(Companion c,int hp,int mp)=>c with{Hp=Math.Max(0,hp),Mp=Math.Max(0,mp)};
    public static Companion Transition(Companion c,bool reconnect,bool firstEntry)=>firstEntry||reconnect?c with{Generation=c.Generation+1}:c;
    public static bool TrainingRequestValid(bool prepared,bool cancelled,bool disconnected)=>prepared&&!cancelled&&!disconnected;
    public static bool ConsumesPlayerResources=>false;
    public static (string clone,string sun) Versions()=>("1.2.2","1.0.7");
}
