namespace Serve100.Game;

// FreshRoot 1.4 GameServer.WeddingTrial.cs。原始任务提示为二人队，本服按独立单人
// 考验执行，不创建婚姻关系。两个赫顿玛尔主街场景中大司祭的位置相同。
public static class LocalWeddingTrial
{
    public const ushort Clear=20737,Delivery=20738,Priest=20013;
    public static bool AtPriest(LocalCharacter c)=>c is {Town:39,Area:0}
        &&Math.Abs(c.X-2306)<=150&&Math.Abs(c.Y-156)<=100;

    private static bool Ordinary(LocalDungeonState run)=>run is {PartyMemberCount:1,TutorialScene:null,
        Definition:{QuestConnections.IsEmpty:true,EventDungeon:false,HellDungeon:false,DisableExperience:false,
            DisableClearReward:false,UsesOrdinaryRewards:true,DedicatedDropsOnly:false,LegacyStage:null,
            Tournament:null,Hope:null,SpiritHeaven:null,ClassicReward:null,SirocoRewards:null,OzmaRewards:null,
            Aeterna:null,GuildOwner:0} map}
        &&(map.Id==10||run.Gate is 2 or 4 or 5 or 6 or 7 or 11 or 12 or 15 or 17 or 19 or 21 or 22 or 24
            or 28 or 32 or 39 or 42 or 45 or 49 or 148 or 149 or 153 or 185);

    public static LocalDungeonState Bind(LocalCharacter c,LocalDungeonState run,int partySize,ILocalQuestCatalog? quests)
    {
        bool eligible=partySize==1&&c.Gameplay.Quests.Active.GetValueOrDefault(Clear) is {Remaining:[>0],GmReady:false}
            &&quests?.Get(Clear) is {Grade:"wedding",Subtype:22} q&&LocalQuestsRules.IsCurrentDungeonCandidate(c,q,quests)
            &&Ordinary(run);
        return eligible?run with {WeddingTrialRun=run.RunId}:run.WeddingTrialRun==Guid.Empty?run:run with {WeddingTrialRun=Guid.Empty};
    }

    // C46 首次结果与计数同事务提交。调用方从已提交的死亡回执排除脚本清场与无归属退场。
    internal static LocalCharacter Settle(LocalCharacter c,LocalDungeonState run)
    {
        if(run.RunId==Guid.Empty||run.WeddingTrialRun!=run.RunId||run.CharacterId!=c.Id||!run.DungeonCleared
            ||run.TitleGmKill||run.Death is not null||c.Gameplay.Progression.Hp==0||!Ordinary(run)
            ||c.Gameplay.Quests.Active.GetValueOrDefault(Clear) is not {Remaining:[>0],GmReady:false} active)return c;
        string key=$"dungeon-clear:{run.RunId:N}";
        return active.Receipts.Contains(key)?c:LocalQuestsRules.Set(c,Clear,
            active with {Remaining=[active.Remaining[0]-1],Receipts=active.Receipts.Add(key)});
    }
}
