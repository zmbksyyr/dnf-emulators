using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalWisdomRules
{
    public const uint Fragment=10313459,PillarMarker=109010702;
    public static bool IsPillarRewardActor(LocalDungeonState run,LocalDungeonMonster monster)=>
        run.Definition is {Id:Dungeon,WisdomReward:{PillarRewards:true}}&&
        monster is {Code:PillarMarker,HellPhase:8,Type:0,Dummy:false,AiScriptIndex:null};
    // Keep the confirmed independent monster material and the other old boss
    // materials at the boss. Equipment, fragments and stones belong to the pillar.
    public static ImmutableArray<LocalDungeonDropReward> PhaseRewards(LocalWisdomReward reward,byte difficulty,ushort phase)
    {
        Validate(reward);
        var materials=difficulty==0?reward.NormalMaterials:reward.AdventureMaterials;
        if(!reward.PillarRewards)
        {
            if(phase!=3)return [];
            if(reward.ExtraEpic is {} second)materials=materials.Insert(0,second);
            return reward.Reward is {} item?materials.Insert(0,item):materials;
        }
        if(phase==3)return materials.Where(row=>row.Template?.TemplateId is not (Fragment or Ticket)).ToImmutableArray();
        if(phase!=8)return [];
        var rows=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        if(reward.Reward is {} equipment)rows.Add(equipment);
        if(reward.ExtraEpic is {} extra)rows.Add(extra);
        foreach(var row in materials.Where(row=>row.Template?.TemplateId is Fragment or Ticket))
        {
            if(row.StackCount>13)throw new InvalidDataException("Wisdom pillar material count exceeds its frozen bound");
            for(uint i=0;i<row.StackCount;i++)rows.Add(row with {StackCount=1});
        }
        if(rows.Count>LocalDungeonDropRules.MaximumDropsPerDeath)throw new InvalidDataException("Wisdom pillar exceeds ground capacity");
        return rows.ToImmutable();
    }
    public static ushort RequirePillarPrerequisites(LocalAccountSnapshot? account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,long beforeRevision=long.MaxValue)
    {
        RequireEntry(assets,run);ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room}),boss=0;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            var monster=room.Monsters[i];
            if(monster.HellPhase is not (1 or 2 or 3)&&!(monster.HellPhase==0&&monster.BlocksRoom))continue;
            ushort actor=checked((ushort)(first+i));
            if(!run.DeadActors.Contains(actor)||!assets.Receipts.TryGetValue(LocalDungeonCombatRules.DeathKey(run,room,actor),out var prior)
                ||prior.Revision>=beforeRevision)throw new InvalidDataException("Wisdom pillar still requires committed ordinary monsters and earlier phases");
            // The shared material reader has already validated the retained death
            // before calling back without an account; the actor proof below still
            // checks its admission and complete frozen result.
            if(account is not null)LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            if(monster.HellPhase==3&&monster.Type==3)boss=actor;
        }
        if(boss==0)throw new InvalidDataException("Wisdom pillar has no committed boss dependency");
        return boss;
    }
    public static void RequirePillarDeathRewards(LocalAccountSnapshot? account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,long revision)
    {
        if(run.Definition is not {Id:Dungeon,WisdomReward:{PillarRewards:true} reward} definition)return;
        int index=input.Actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(index<0||index>=room.Monsters.Length)throw new InvalidDataException("Wisdom reward actor is absent");
        var monster=room.Monsters[index];
        // 领主同时有普通怪掉落（药剂、印章、金币、卡片等），不能和入场计划逐条比；只有柱子只出计划内的东西。
        if(monster.HellPhase!=8)return;
        if(!IsPillarRewardActor(run,monster)||input.Code!=PillarMarker||input.ScriptTerminal is not null||input.CompanionActor!=0
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||result.QuestDrop is not null||result.MaterialPolicy is not null)
            throw new InvalidDataException("Wisdom reward does not belong to its final pillar marker");
        ushort boss=RequirePillarPrerequisites(account,assets,run,room,revision);
        if(input.CleanupBossActor!=0&&input.CleanupBossActor!=boss)
            throw new InvalidDataException("Wisdom pillar differs from its committed boss dependency");
        var expected=PhaseRewards(reward,definition.Difficulty,monster.HellPhase);
        var actual=result.Drops.Select(row=>row.Reward.ExpiresAt is not null?row.Reward with {ExpiresAt=null}:row.Reward).ToImmutableArray();
        if(JsonSerializer.Serialize(expected)!=JsonSerializer.Serialize(actual))
            throw new InvalidDataException("Wisdom drops differ from the admitted phase and single-item ground plan");
    }
}
