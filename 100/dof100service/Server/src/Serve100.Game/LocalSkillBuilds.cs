using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalSkillBuild(ImmutableArray<LocalLearnedSkill> Skills,ushort Sp,ushort Tp);

public sealed partial record LocalGameplayProfile
{
    // Absence is the migration marker; never replace an existing duel build.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalSkillBuild? DuelSkills { get; init; }
}

public static class LocalSkillBuilds
{
    public static bool IsDuel(LocalChannelState? channel)=>channel?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
    public static LocalSkillBuild Capture(LocalGameplayProfile profile)=>new(profile.Skills,profile.Progression.Sp,profile.Progression.Tp);
    public static void Validate(LocalGameplayProfile profile)
    {if(profile.DuelSkills is {} duel)LocalSkillsRules.Validate(duel.Skills);}
    public static LocalGameplayProfile InitializeDuel(LocalGameplayProfile profile)
    {
        Validate(profile);
        return profile.DuelSkills is null?profile with {DuelSkills=Capture(profile)}:profile;
    }
    // A temporary rule/projection value only, never published as the character's
    // ordinary build. Shared progression and quest eligibility remain current.
    public static LocalGameplayProfile ForDuel(LocalGameplayProfile profile)
    {
        var build=profile.DuelSkills??Capture(profile);
        LocalSkillsRules.Validate(build.Skills);
        return profile with {Skills=build.Skills,Progression=profile.Progression with {Sp=build.Sp,Tp=build.Tp},DuelSkills=null};
    }
    public static LocalCharacter Display(LocalCharacter character,bool duel)=>duel?character with {Gameplay=ForDuel(character.Gameplay)}:character;
    public static LocalGameplayProfile SaveDuel(LocalGameplayProfile original,LocalGameplayProfile planned)=>original with {DuelSkills=Capture(planned)};
    public static LocalGameplayProfile ApplyProgression(LocalGameplayProfile before,LocalProgressionState next)
    {
        var duel=before.DuelSkills;
        // Only earned progression deltas are shared; purchases/refunds never
        // pass through this function or copy another build's remaining balance.
        if(duel is not null)duel=duel with {
            Sp=checked((ushort)(duel.Sp+next.Sp-before.Progression.Sp)),
            Tp=checked((ushort)(duel.Tp+next.Tp-before.Progression.Tp))};
        return before with {Progression=next,DuelSkills=duel};
    }
}
