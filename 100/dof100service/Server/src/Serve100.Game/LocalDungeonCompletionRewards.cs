using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// A clear-time reward owned by the settlement transaction.  It is deliberately
/// separate from the daily special-card entitlement: receiving this material
/// must never advance that daily counter.
/// </summary>
public sealed record LocalDungeonCompletionItemReward(LocalItemTemplate Template,uint Count,
    LocalItemAttributes Attributes,ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);

public sealed record LocalDungeonCompletionRewardPlan(string Policy,string ResourceHash,uint DungeonId,
    byte Maze,byte Tier,uint Total,ImmutableArray<LocalDungeonCompletionItemReward> Items);

public interface ILocalDungeonCompletionRewardCatalog
{
    string Hash { get; }
    LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight);
}

public static class LocalDungeonCompletionRewardRules
{
    public const uint TimeGuideStone=10312874;
    public const string Policy="LocalDungeonSettlementTimeGuide/v1;fixed-clear;pvf-tier-gate;range23-28;stack5;no-daily-special";
    public const string CompletionVersion="local100-free-completion/v1";
    public const uint MinimumTotal=23,MaximumTotal=28,MaximumStack=5;

    public static void Validate(LocalDungeonCompletionRewardPlan plan)
    {
        if(plan is null||plan.Policy!=Policy||plan.ResourceHash is not {Length:64}
            ||plan.ResourceHash.Any(c=>!Uri.IsHexDigit(c))||plan.DungeonId==0
            ||plan.Tier>4||plan.Total<MinimumTotal||plan.Total>MaximumTotal
            ||plan.Items.IsDefault||plan.Items.IsEmpty||plan.Items.Length>6
            ||plan.Items.Aggregate(0UL,(sum,item)=>checked(sum+item.Count))!=(ulong)plan.Total)
            throw new InvalidDataException("Completion reward lacks its bounded PVF tier qualification");
        foreach(var item in plan.Items)
        {
            if(item is null||item.Template is null||item.Template.TemplateId!=TimeGuideStone
                ||item.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(item.Template)
                ||item.Count is 0 or >MaximumStack||item.Attributes!=new LocalItemAttributes(0,0)
                ||item.Raw119.IsDefault||item.Raw119.Length!=119||item.Detail.IsDefault
                ||!LocalItemRules.SupportedNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,
                    item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Completion reward contains an invalid time-guide stack");
        }
    }

    public static ImmutableArray<LocalAssetGrant> Grants(LocalDungeonCompletionRewardPlan? plan)
    {
        if(plan is null)return [];
        Validate(plan);
        return plan.Items.Select(item=>new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
    }

    public static void ValidateGrants(LocalDungeonCompletionRewardPlan? plan,ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(grants.IsDefault)throw new InvalidDataException("Completion actual grants are absent");
        if(plan is null)
        {
            if(!grants.IsEmpty)throw new InvalidDataException("Settlement acquired an unexpected completion item");
            return;
        }
        Validate(plan);
        long expected=plan.Total;
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Location!=0||grant.Granted==0
                ||grant.TemplateId!=TimeGuideStone||grant.Granted>MaximumStack
                ||!LocalSharedMaterialRules.GrantSlot(plan.Items[0].Template,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Sum(grant=>(long)grant.Granted)!=expected)
            throw new InvalidDataException("Completion actual grants differ from the frozen time-guide stacks");
    }

    public static void ValidateCombinedGrants(LocalDungeonSpecialRewardPlan? special,
        LocalDungeonCompletionRewardPlan? completion,ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(grants.IsDefault)throw new InvalidDataException("Settlement actual grants are absent");
        var expected=new Dictionary<uint,long>();
        var templates=new Dictionary<uint,LocalItemTemplate>();
        if(special is not null)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            foreach(var row in special.Items)
            {
                expected[row.Template.TemplateId]=expected.GetValueOrDefault(row.Template.TemplateId)+row.Count;
                templates[row.Template.TemplateId]=row.Template;
            }
        }
        if(completion is not null)
        {
            Validate(completion);
            expected[TimeGuideStone]=expected.GetValueOrDefault(TimeGuideStone)+completion.Total;
            templates[TimeGuideStone]=completion.Items[0].Template;
        }
        if(expected.Count==0)
        {
            if(!grants.IsEmpty)throw new InvalidDataException("Legacy gold-only card acquired unexpected items");
            return;
        }
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Location!=0||grant.Granted==0||!expected.ContainsKey(grant.TemplateId)
                ||!LocalSharedMaterialRules.GrantSlot(templates[grant.TemplateId],grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.GroupBy(grant=>grant.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(grant=>(long)grant.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Settlement actual grants differ from its frozen item plans");
    }
}
