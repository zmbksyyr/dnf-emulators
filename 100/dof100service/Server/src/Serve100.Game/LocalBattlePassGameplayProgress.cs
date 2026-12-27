using System.Collections.Immutable;

namespace Serve100.Game;

// Replayed against the original, validated gameplay plan before publishing COMMIT.
// This proof cannot authorize a change to the operation itself or unrelated premium facts.
public sealed record LocalBattlePassGameplayProgress(LocalBattlePassDefinition Definition,DateTimeOffset At,
    LocalBattlePassCombatProof? Combat=null,LocalSkillMaterialConsumePlan? SkillMaterial=null,LocalAdventurePlan? Adventure=null,
    LocalEquipmentDisassemblyPlan? Disassembly=null,LocalAvatarCompoundPlan? Compound=null,
    LocalAbsoluteAvatarPlan? AbsoluteCompound=null,LocalAvatarDisassemblyPlan? AvatarDisassembly=null,LocalEmblemCompoundPlan? EmblemCompound=null)
{
    public LocalReceiptAdditions? ReceiptAdditions {get;init;}
    public int RecommendedClears {get;init;}
    public int ExpertDisassembled {get;init;}

    // Storage must prove each combat transition even outside an active season.
    // Feed that same validation's facts to mission progression in this phase.
    public LocalAssetsSnapshot ValidateAndApply(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
        =>Apply(account,before,character,planned,Combat?.Events(account,before,planned));

    public LocalAssetsSnapshot Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
        =>Apply(account,before,character,planned,null);

    private LocalAssetsSnapshot Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned,ImmutableArray<LocalBattlePassMissionEvent>? combatEvents)
    {
        if(Definition.Missions.IsEmpty||!Definition.Schedule.Active(At))return planned;
        var state=planned.Premium.BattlePass;
        // Period selection is an explicit owner command. A boundary race must not
        // reject an otherwise valid gameplay operation or reroll tasks in storage.
        if(state.Season!=Definition.ResourceHash||state.MissionState.DailyPeriod!=LocalBattlePassMissionRules.DailyPeriod(At)
            ||state.MissionState.WeeklyPeriod!=LocalBattlePassMissionRules.WeeklyPeriod(At))return planned;
        if(RecommendedClears>0)
            state=LocalBattlePassMissionRules.Apply(state,Definition,new(0,RecommendedClears),At);
        foreach(var fact in LocalBattlePassGameplayEvents.Events(account,before,character,planned,Adventure,ReceiptAdditions))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        if(Combat is not null)foreach(var fact in combatEvents??Combat.Events(account,before,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        if(SkillMaterial is not null)foreach(var fact in SkillMaterial.Events(account,before,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        // Only the store's validated typed operation can contribute. A multi-piece
        // compound counts once, regardless of the number of products or emblems.
        // Single-piece upgrades, conversions, equipment sales and extraction have no such plan.
        LocalBattlePassMissionEvent? workshop=Disassembly is not null?new(17,Disassembly.Request.Slots.Length)
            :ExpertDisassembled>0?new(17,ExpertDisassembled)
            :Compound is not null||AbsoluteCompound is not null?new(41)
            :AvatarDisassembly is not null?new(42)
            :EmblemCompound is not null?new(19):null;
        if(workshop is not null)state=LocalBattlePassMissionRules.Apply(state,Definition,workshop,At);
        return state==planned.Premium.BattlePass?planned:planned with {Premium=planned.Premium with {BattlePass=state}};
    }
    public static LocalAssetsSnapshot Normalize(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned)
        =>write.BattlePassProgress is {} proof?proof.Apply(account,before,character,planned):planned;
}
