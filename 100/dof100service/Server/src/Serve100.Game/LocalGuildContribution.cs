namespace Serve100.Game;

/// <summary>一次通关给公会的收益：公会经验、个人贡献度、公会积分。</summary>
public readonly record struct LocalGuildClearReward(uint Experience,uint Contribution,uint Points);

/// <summary>通关贡献度和公会积分。数值参考《精灵的诗歌》（10/250）和 PVF 的 [Guild Mileage for Dungeon Clear] 10。</summary>
public static class LocalGuildContributionRules
{
    public const uint Ordinary=10,Raid=250,Points=10;

    /// <summary>主线、深渊等普通副本。塔、洞察之眼、攻坚战和半团本的单个节点不算。</summary>
    public static bool IsOrdinary(LocalDungeonState run)=>run is {TutorialScene:null,Definition:{DedicatedDropsOnly:false} definition}
        &&(definition.UsesOrdinaryRewards||definition.DiscoveredOrdinary);

    /// <summary>打完一个副本：都给公会经验，普通副本另给贡献度和积分。</summary>
    public static LocalGuildClearReward Clear(LocalDungeonState run,byte level)
        =>new(LocalGuildExperienceRules.Clear(level,run.Definition!.BasisLevel),IsOrdinary(run)?Ordinary:0,IsOrdinary(run)?Points:0);

    /// <summary>
    /// 整个团本刚刚打完：希洛克、奥兹玛、黑鸦之境、魔界大战、流放者山脉。
    /// 只认本次在线期间“进行中→已打完”的变化，重登恢复出来的已完成状态不会再算。
    /// </summary>
    public static bool RaidCleared(SessionSnapshot before,SessionSnapshot after)
        =>before.Get<LocalRaidState>() is {Key:>0,Finished:false} raid&&after.Get<LocalRaidState>() is {Finished:true} done
                &&done.Key==raid.Key&&done.Instance==raid.Instance
            ||before.Get<LocalBlackCrowState>() is {Phase:LocalBlackCrowPhase.Running}
                &&after.Get<LocalBlackCrowState>() is {Phase:LocalBlackCrowPhase.Cleared}
            ||before.Get<LocalEvildomWarState>() is {Phase:LocalEvildomWarPhase.Running}
                &&after.Get<LocalEvildomWarState>() is {Phase:LocalEvildomWarPhase.FinalCleared}
            ||before.Get<LocalExileState>() is {Phase:LocalExilePhase.Running}
                &&after.Get<LocalExileState>() is {Phase:LocalExilePhase.FinalCleared};
}
