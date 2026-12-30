using System.Collections.Immutable;

namespace Serve100.Game;

// Account aggregate. A changed resource season cannot silently reset purchased rights or claims.
public sealed record LocalBattlePassState(string Season="",bool Certificate=false,bool Deluxe=false,int Level=1,int Experience=0,
    string Claims="00000000000000000000000000000000000000000000000000000000")
{
    public static LocalBattlePassState Empty { get; }=new();
    public bool Advanced=>Certificate||Deluxe;
    public LocalBattlePassMissionState MissionState {get;init;}=new();
}
public sealed record LocalBattlePassReward(uint Template,uint Count,byte Tier);
public sealed record LocalBattlePassMaximumBonus(int Experience,uint Template,uint Count,uint MailTitle,uint MailBody);
public sealed record LocalBattlePassDefinition(string ResourceHash,uint Certificate,uint Package,uint BuyCode,
    ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>> Rewards,ImmutableArray<int> Experience)
{
    public LocalBattlePassSchedule Schedule {get;init;}=LocalBattlePassSchedule.Disabled;
    public LocalBattlePassMaximumBonus? MaximumBonus {get;init;}
    public ImmutableDictionary<int,LocalBattlePassMissionDefinition> Missions {get;init;}=ImmutableDictionary<int,LocalBattlePassMissionDefinition>.Empty;
    public int GoldenMissionExpRatio {get;init;}=1;
    public int WeeklyMissionRewardLimit {get;init;}=3;
    public ImmutableArray<ImmutableArray<int>> DailyMissionRows {get;init;}=[];
    public ImmutableArray<ImmutableArray<int>> WeeklyMissionRows {get;init;}=[];
    public ImmutableArray<int> SeasonMissionIds {get;init;}=[];
}
public sealed record LocalBattlePassOffer(LocalBattlePassDefinition Definition,bool Deluxe);
public sealed record LocalBattlePassClaim(byte Action,byte Tier,int Level);
public sealed record LocalBattlePassPlan(LocalAssetsSnapshot Assets,LocalBattlePassClaim Request,LocalBattlePassDefinition Definition,DateTimeOffset ClaimedAt);

public static class LocalBattlePassRules
{
    public static void Validate(LocalBattlePassState state)
    {
        if(state is null||state.Season is null||state.Season.Length is not (0 or 64)||state.Level is <1 or >100||state.Experience<0
            ||state.Claims is null||state.Claims.Length!=56||!state.Claims.All(Uri.IsHexDigit)
            ||state.Season.Length==0&&(state.Certificate||state.Deluxe||state.Level!=1||state.Experience!=0||state.Claims.Any(c=>c!='0')))
            throw new InvalidDataException("Invalid saved Battle Pass account state");
        LocalBattlePassMissionRules.Validate(state.MissionState);
        if(state.Season.Length==0&&state.MissionState.DailyPeriod!=0)
            throw new InvalidDataException("Battle Pass missions require a bound season");
    }
    public static LocalBattlePassState Bind(LocalBattlePassState state,LocalBattlePassDefinition definition)
    {
        Validate(state);
        if(definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.Experience.Length!=100)
            throw new InvalidDataException("Battle Pass resource identity is incomplete");
        if(state.Season.Length!=0&&state.Season!=definition.ResourceHash)
            throw new InvalidDataException("Battle Pass resource season changed; explicit season migration required");
        return state with {Season=definition.ResourceHash};
    }
    public static LocalAccountPremium Buy(LocalAccountPremium premium,LocalCashOffer offer)
    {
        var pass=offer.BattlePass??throw new InvalidDataException("Battle Pass quote is absent");
        pass.Definition.Schedule.RequireActive(DateTimeOffset.UtcNow);
        if(!LocalServerActivities.Current.Contains((ushort)2520)||offer.TemplateId!=(pass.Deluxe?pass.Definition.Package:pass.Definition.Certificate)
            ||offer.Count!=1||offer.Cera==0||offer.Gold!=0||offer.Premium is not null||offer.PetTemplate is not null
            ||offer.NameTag is not null||offer.RevivalCoins||offer.NativeFreePointOnly||!offer.BonusItems.IsEmpty||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.AccountRestriction!=0||offer.CharacterRestriction!=0||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0
            ||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0||offer.OriginalCommodity!=0)
            throw new InvalidDataException("Battle Pass purchase must be its complete immediate account service");
        var state=Bind(premium.BattlePass,pass.Definition);
        // The matching certificate/package item descriptions define the asymmetrical purchase dependency.
        if(pass.Deluxe)
        {
            if(state.Deluxe||state.Level>=50)throw new InvalidDataException("Deluxe already purchased or Battle Pass level is at least 50");
            state=state with {Deluxe=true,Level=50,Experience=0};
        }
        else
        {
            if(state.Advanced)throw new InvalidDataException("Account already has advanced Battle Pass qualification");
            state=state with {Certificate=true};
        }
        return premium with {BattlePass=state};
    }
    public static bool Claimed(LocalBattlePassState state,int level,byte tier)
    {
        if(level is <1 or >100||tier>1)throw new InvalidDataException("Invalid Battle Pass reward key");
        var bytes=Convert.FromHexString(state.Claims);int bit=tier*112+level-1;
        return (bytes[bit/8]&(1<<(bit%8)))!=0;
    }
    public static LocalBattlePassPlan Claim(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassClaim request,
        LocalBattlePassDefinition definition,ILocalItemTemplates templates,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        definition.Schedule.RequireActive(now);
        var state=Bind(before.Premium.BattlePass,definition);
        if(request.Action>2||request.Tier>1||request.Level<1||request.Level>state.Level||request.Tier==1&&!state.Advanced)
            throw new InvalidDataException("Battle Pass reward qualification is not met");
        // FreshRoot/GameServer.BattlePass.cs fe7b0a06. C1768 全领携带确认窗口所见等级及资格。
        // 确认前若升级或取得高级资格，旧窗口不能少领等级，也不能顺带领取刚解锁的高级轨。
        if(request.Action==1&&(request.Level!=state.Level||request.Tier!=(state.Advanced?1:0)))
            throw new InvalidDataException("Battle Pass reward qualification is not met");
        if(request.Action==2)
        {
            // User-approved local test v1: one PVF threshold and one complete
            // reward per click. This is an explicit policy, not recovered server behavior.
            var bonus=definition.MaximumBonus??throw new InvalidDataException("Battle Pass maximum-level reward is absent");
            if(state.Level!=100||bonus.Experience<=0||state.Experience<bonus.Experience)
                throw new InvalidDataException("Battle Pass maximum-level experience is insufficient");
            var template=templates.Get(bonus.Template)??throw new InvalidDataException("Battle Pass bonus template is unavailable");
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Battle Pass bonus needs a complete instance planner");
            var granted=LocalAssetMutations.PlanGrant(account,before,[LocalGiftBoxRules.Grant(template,bonus.Count,now)]);
            state=state with {Experience=state.Experience-bonus.Experience};
            return new(granted with {Premium=before.Premium with {BattlePass=state}},request,definition,now);
        }
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var bits=Convert.FromHexString(state.Claims);
        // AF044 receive_all_btn/UI+678 sends action1 after confirmation.
        // Action2 belongs to max_level_bonus_btn/UI+658, never ordinary level rewards.
        int first=request.Action==1?1:request.Level,last=request.Level;
        for(int level=first;level<=last;level++)
        for(byte tier=request.Action==1?(byte)0:request.Tier;tier<=(request.Action==1?(state.Advanced?1:0):request.Tier);tier++)
        {
            if(Claimed(state,level,tier))continue;
            var rewards=definition.Rewards.GetValueOrDefault(level,[]).Where(r=>r.Tier==tier).ToArray();
            if(rewards.Length==0)continue;
            foreach(var reward in rewards)
            {
                var template=templates.Get(reward.Template)??throw new InvalidDataException("Battle Pass reward template has no verified delivery owner");
                if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Battle Pass equipment reward needs an explicit instance planner");
                grants.Add(LocalGiftBoxRules.Grant(template,reward.Count,now));
            }
            int bit=tier*112+level-1;bits[bit/8]|=(byte)(1<<(bit%8));
        }
        if(grants.Count==0)throw new InvalidDataException("Battle Pass reward already claimed or absent");
        var next=LocalAssetMutations.PlanGrant(account,before,grants.ToArray());
        state=state with {Claims=Convert.ToHexString(bits)};
        return new(next with {Premium=before.Premium with {BattlePass=state}},request,definition,now);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassPlan plan,ILocalItemTemplates templates)
    {
        var expected=Claim(account,before,plan.Request,plan.Definition,templates,plan.ClaimedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets))throw new InvalidDataException("Battle Pass claim differs from complete rewards and account claim bits");
    }
}
