using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Frozen free-card artifact creation, owned by the existing gameplay transaction.</summary>
public static class LocalDungeonCardArtifactRules
{
    public const string FreePolicy="PVFFreeArtifactCard/v1";
    public static void Validate(LocalDungeonCardRewardPlan reward)
    {
        if(reward.Artifact is not {} artifact)
        {
            if(reward.Policy==FreePolicy)throw new InvalidDataException("Artifact card lost its frozen source");
            return;
        }
        var template=artifact.Template;
        if(reward.Policy is not (FreePolicy or LocalDungeonSettlementRules.ZeroGoldFreePolicy)
            ||!reward.Items.IsDefaultOrEmpty||artifact.QualitySeed is 0 or >=999999999
            ||template is null||template.Kind!=LocalSpecialItemKind.PetArtifact||!LocalSpecialAssetsRules.ValidTemplate(template)
            ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null)
            throw new InvalidDataException("Artifact card is outside its complete static creation source");
        _=LocalGiftSpecialRewards.Artifact(template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
    }

    public static LocalCharacter Grant(LocalCharacter character,LocalDungeonCardRewardPlan reward,
        out ImmutableArray<LocalSpecialAsset> grants)
    {
        Validate(reward);grants=default;
        if(reward.Artifact is not {} artifact)return character;
        var gift=LocalGiftSpecialRewards.Artifact(artifact.Template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[gift]);
        grants=profile.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
        if(grants.Length!=1)throw new InvalidDataException("Artifact card did not prepare one complete special instance");
        return character with {Gameplay=profile};
    }

    public static void ValidateReceipt(LocalDungeonCardRewardPlan reward,ImmutableArray<LocalSpecialAsset> grants)
    {
        Validate(reward);
        if(reward.Artifact is not {} artifact)
        {
            if(!grants.IsDefault)throw new InvalidDataException("Ordinary free card acquired an unexpected special instance");
            return;
        }
        if(grants.IsDefault||grants.Length!=1)throw new InvalidDataException("Artifact card has no committed special grant");
        var actual=grants[0];LocalSpecialAssetsRules.Validate(new(grants));
        var expected=LocalGiftSpecialRewards.Artifact(artifact.Template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
        var pending=new LocalSpecialAsset(Guid.Empty,artifact.Template,7,actual.Slot,expected.Attributes,expected.Core153,Artifact:expected.Artifact);
        if(actual.Template!=artifact.Template||actual.Location!=7||actual.Slot is <160 or >215
            ||actual.InstanceId==Guid.Empty)
            throw new InvalidDataException("Artifact card grant does not match its frozen source");
        if(actual.Artifact is not {} detail||detail.DetailId==Guid.Empty||!LocalSpecialReceiptRules.Matches([pending],grants))
            throw new InvalidDataException("Artifact card grant lost its complete core or detail");
    }
}
