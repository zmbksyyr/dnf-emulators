namespace Serve100.Game;

// The 100CN guide flow was observed only for a single local GM with free admission.
// It is never a substitute for a normal raid ticket or a persisted weekly completion.
public sealed class LocalOzmaGuide(ILocalDungeonCatalog catalog,LocalGmPolicy policy,TimeProvider? clock=null)
{
    public const int Gate=196;
    public const uint Entrance=400001551;
    public TimeProvider Time {get;}=clock??TimeProvider.System;
    public bool Ready(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>account.Account==LocalAccountSnapshot.LocalAccount&&policy.CanUse(account.Account)
        &&account is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=100,Gameplay.Initialized:true} character}
        &&LocalRaid.EntryFlags(character).GetValueOrDefault((ushort)12422)!=0
        &&channel is {Ready:true,Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}}
        &&raid.Key>>16==78&&(raid.Key&0xffff) is >0 and <65535
        &&raid.Options is {Raid:7,Option0:1,Option1:0,Option2:0,Filter:7}
        &&catalog.OzmaGuideEntrance is {Id:Entrance,EntryFatigueCost:0,RoomFatigueCost:0,
            DisableExperience:true,DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false};
}

public sealed record LocalRaidTimer(long Origin,uint StartedAt,int Reported)
{
    public const int Duration=3600;
    public bool Running=>Reported>=0;
    public static LocalRaidTimer Begin(TimeProvider time)=>new(time.GetTimestamp(),0,-1);
    public int Elapsed(TimeProvider time)=>(int)Math.Clamp(time.GetElapsedTime(Origin).TotalSeconds,0,Duration);
    public bool Due(TimeProvider time)=>Running?Reported<Duration&&Elapsed(time)>=Reported+5:Elapsed(time)>=3;
    public LocalRaidTimer? Advance(TimeProvider time)
    {
        if(!Due(time))return null;
        if(!Running)return new(time.GetTimestamp(),checked((uint)time.GetUtcNow().ToUnixTimeSeconds()),0);
        return this with {Reported=Elapsed(time)/5*5};
    }
}
