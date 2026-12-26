namespace Serve100.Game;

// The 100CN GM shortcut is free. CH78 checks [SINGLE ENTRY COST] at start and pays when the countdown ends.
public sealed class LocalOzmaGuide(ILocalDungeonCatalog catalog,LocalGmPolicy policy,TimeProvider? clock=null)
{
    public const int Gate=196;
    public const uint Entrance=LocalOzmaRun.Fork;
    // 0325 / 0424：新团优先采用已核实的 TYPE 0；资源不全时沿用 TYPE 1。建团后固定路线。
    internal bool HasAlternateEntrance=>catalog.OzmaGuideDungeon(LocalOzmaRun.AlternateFork) is
        {Id:LocalOzmaRun.AlternateFork,Difficulty:0,EntryFatigueCost:0,RoomFatigueCost:0,
            DisableExperience:true,DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false};
    public const uint Ticket=490021188;
    public const uint GuideTicket=490021190;
    internal ILocalRaidAuctionCatalog? AuctionCatalog=>catalog as ILocalRaidAuctionCatalog;
    public bool FreeSiroco(LocalAccountSnapshot account,LocalRaidState raid)
        =>raid is {ValidSiroco:true,Siroco.Single:true}&&account.Account==LocalAccountSnapshot.LocalAccount&&policy.CanUse(account.Account);
    public bool ClassicReady(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>raid is {ValidClassic:true,Classic:{} run}&&LocalClassicRewards.InLobby(channel,run)
        &&account.Selected is {Gameplay.Initialized:true} actor&&LocalRaid.Eligible(channel.Kind,actor)
        &&catalog.ClassicRewardItem(run.RewardItem)!=null&&catalog.ClassicRewardItem(LocalNormalFiend.Song)!=null
        &&(raid.Timer!=null||run.Available(0).Any(id=>catalog.ClassicRaidDungeon(id)!=null));
    public bool SirocoReady(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>raid is {ValidSiroco:true,Siroco:{} run}&&(raid.Key&0xffff) is >0 and <65535
        &&account is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=100,Gameplay.Initialized:true} character}
        &&LocalRaid.EntryFlags(character).GetValueOrDefault((ushort)12312)!=0
        &&channel is {Ready:true,Kind:LocalChannelKind.Siroco,Position:{Town:83,Area:2}}
        &&catalog.SirocoDungeon(run.Single?100000387u:100000231u) is {EntryFatigueCost:0,RoomFatigueCost:0}
        &&catalog.SirocoDungeon(run.Single?100000401u:100000245u)?.SirocoRewards is not null
        &&catalog.SirocoDungeon(run.Single?100000411u:100000269u)?.SirocoRewards is not null;
    public bool NormalReady(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>raid is {ValidOzma:true,Guide.Normal:true}
        &&account is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=100,Gameplay.Initialized:true} character}
        &&LocalRaid.EntryFlags(character).GetValueOrDefault((ushort)12422)!=0
        &&channel is {Ready:true,Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}}
        &&catalog.OzmaNormalDungeon(100000592) is {Id:100000592,EntryFatigueCost:0,RoomFatigueCost:0}
        &&catalog.OzmaNormalDungeon(100000601)?.OzmaRewards is not null
        &&catalog.OzmaNormalDungeon(100000610)?.OzmaRewards is not null;
    public TimeProvider Time {get;}=clock??TimeProvider.System;
    public bool Ready(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>account.Account==LocalAccountSnapshot.LocalAccount&&policy.CanUse(account.Account)&&SingleReady(account,channel,raid);
    public bool SingleReady(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid)
        =>account is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=100,Gameplay.Initialized:true} character}
        &&LocalRaid.EntryFlags(character).GetValueOrDefault((ushort)12422)!=0
        &&channel is {Ready:true,Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}}
        &&raid is {ValidOzma:true,Guide.Normal:false}&&(raid.Key&0xffff) is >0 and <65535
        &&(raid.Guide.Alternate?HasAlternateEntrance:catalog.OzmaGuideEntrance is {Id:Entrance,EntryFatigueCost:0,RoomFatigueCost:0,
            DisableExperience:true,DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false});
}

public sealed record LocalRaidTimer(long Origin,uint StartedAt,int Reported)
{
    public const int Duration=3600;
    public bool Running=>Reported>=0;
    public static LocalRaidTimer Begin(TimeProvider time)=>new(time.GetTimestamp(),0,-1);
    public int Elapsed(TimeProvider time)=>(int)Math.Clamp(time.GetElapsedTime(Origin).TotalSeconds,0,Duration);
    public bool Due(TimeProvider time,int preparation=3)=>Running?Reported<Duration&&Elapsed(time)>=Reported+5:Elapsed(time)>=preparation;
    public LocalRaidTimer? Advance(TimeProvider time,int preparation=3)
    {
        if(!Due(time,preparation))return null;
        if(!Running)return new(time.GetTimestamp(),checked((uint)time.GetUtcNow().ToUnixTimeSeconds()),0);
        return this with {Reported=Elapsed(time)/5*5};
    }
}
