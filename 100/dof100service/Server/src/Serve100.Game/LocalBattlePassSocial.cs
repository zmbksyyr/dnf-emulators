namespace Serve100.Game;

// 账号在同一赛季一天最多发起一次。好友关系以实际写事务读取的双方名单为准。
public sealed record LocalBattlePassSocial(string Season="",long Day=0,bool Gave=false,int Received=0,byte Claimed=0)
{
    public LocalBattlePassSocial Current(string season,long day)
    {
        if(Season==season&&Day>day)throw new InvalidDataException("Battle Pass social period moved backwards");
        return Season==season&&Day==day?this:new(season,day);
    }
    public (LocalBattlePassSocial Next,int Experience) Action(byte mode,byte tier)
    {
        if(mode==0&&tier==0&&!Gave)return(this with {Gave=true},50);
        if(mode==1&&tier<=2&&(Claimed&(1<<tier))==0&&Received>=(5<<tier))
            return(this with {Claimed=(byte)(Claimed|(1<<tier))},100+50*tier);
        return(this,0);
    }
}
public sealed record LocalBattlePassSocialPlan(LocalBattlePassSocial Before,byte Mode,byte Tier,
    LocalBattlePassDefinition Definition,DateTimeOffset Now)
{
    public LocalAssetsSnapshot Apply(LocalAssetsSnapshot assets)
    {
        Definition.Schedule.RequireActive(Now);
        var (_,exp)=Before.Action(Mode,Tier);
        if(exp==0||Before!=Before.Current(Definition.ResourceHash,LocalBattlePassMissionRules.DailyPeriod(Now)))
            throw new InvalidDataException("Battle Pass social action is unavailable");
        var pass=LocalBattlePassMissionRules.AddExperience(assets.Premium.BattlePass,Definition,exp);
        return assets with {Premium=assets.Premium with {BattlePass=pass}};
    }
}
public interface ILocalBattlePassSocialStore
{
    ValueTask<LocalBattlePassSocial> ReadBattlePassSocialAsync(LocalAccountSnapshot account,string season,long day,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassSocialAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassSocialPlan plan,CancellationToken token);
}
