using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed class LocalGuildHongbaoTaker
{
    public string Account { get; set; } = "";
    public string Name { get; set; } = "";
    public uint Amount { get; set; }
    public long At { get; set; }
}
public sealed class LocalGuildHongbao
{
    public uint Id { get; set; }
    public uint Item { get; set; }
    public string Sender { get; set; } = "";
    public byte Shares { get; set; }
    /// <summary>可分的点券总额。</summary>
    public uint Total { get; set; }
    public long ExpiresAt { get; set; }
    public List<LocalGuildHongbaoTaker> Takers { get; set; } = [];
    public int Remaining=>Shares-Takers.Count;
    public bool Live(long now)=>Remaining>0&&ExpiresAt>now;
    public bool Claimable(string account,long now)=>Live(now)&&Takers.All(t=>t.Account!=account);
}

/// <summary>公会红包规则。道具、价格、分配比例和上限取自 PVF etc/chn_hongbao/chn_hongbao.etc。</summary>
public static class LocalGuildHongbaoRules
{
    // [hongbao]：道具、点券价格、第四列（80–100）按“分给成员的百分比”使用；资源没有写明该列含义。
    private static readonly ImmutableDictionary<uint,(uint Cera,uint Percent)> Items=new Dictionary<uint,(uint,uint)>
    {
        [490003263]=(50000,100),[490003264]=(20000,95),[490003265]=(10000,90),[490003266]=(5000,80)
    }.ToImmutableDictionary();
    public const uint DailyCera=50000;
    public const int DailyTakes=5, MinShares=5, MaxShares=30, ListLimit=500;
    // 客户端按“时:分:秒”显示剩余时间，资源没有写有效期；领完或过期后再保留一天供查看记录。
    private const long Lifetime=86400, History=86400;
    // 每日购买额记在角色的商城限购计数里，单位为最便宜一档的 5000 点券，正好整除四档价格。
    private const uint Counter=490003263, CeraUnit=5000;

    public static bool IsItem(uint item)=>Items.ContainsKey(item);
    public static uint SpentToday(LocalCharacter character,DateTimeOffset now)
        =>LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Daily,now,character.Gameplay.CharacterCashPurchases.GetValueOrDefault(Counter)).Used*CeraUnit;
    public static ImmutableDictionary<uint,LocalCashPurchaseCount> CountPurchase(ImmutableDictionary<uint,LocalCashPurchaseCount> purchases,
        uint cera,DateTimeOffset now)
    {
        var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Daily,now,purchases.GetValueOrDefault(Counter));
        uint used=checked(window.Used+cera/CeraUnit);
        if(used>DailyCera/CeraUnit)throw new InvalidDataException("Guild hongbao daily purchase limit is reached");
        return purchases.SetItem(Counter,new(window.Start,used));
    }

    public static bool Full(LocalGuild guild,long now)=>guild.Hongbaos.Count(h=>h.Live(now))>=ListLimit;
    public static LocalGuildHongbao Give(LocalGuild guild,string sender,uint item,byte shares,long now)
    {
        guild.Hongbaos.RemoveAll(h=>h.ExpiresAt+History<=now);
        // 客户端列表固定 500 行，放不下时先去掉最早结束的。
        while(guild.Hongbaos.Count>=ListLimit)guild.Hongbaos.Remove(guild.Hongbaos.First(h=>!h.Live(now)));
        var (cera,percent)=Items[item];
        var added=new LocalGuildHongbao{Id=guild.NextHongbaoId++,Item=item,Sender=sender,Shares=shares,Total=cera*percent/100,ExpiresAt=now+Lifetime};
        guild.Hongbaos.Add(added);
        return added;
    }
    /// <summary>随机领一份：平均值两倍以内，最后一份拿走余额，所以每份至少 1 点券、总和等于总额。</summary>
    public static uint Take(LocalGuildHongbao hongbao,string account,string name,long now)
    {
        int left=(int)(hongbao.Total-hongbao.Takers.Sum(t=>t.Amount)),shares=hongbao.Remaining;
        uint amount=(uint)(shares==1?left:RandomNumberGenerator.GetInt32(1,2*left/shares));
        hongbao.Takers.Add(new(){Account=account,Name=name,Amount=amount,At=now});
        return amount;
    }
    /// <summary>今日已领个数按账号算，跨角色、跨公会累计。</summary>
    public static int TakenToday(IEnumerable<LocalGuild> guilds,string account,DateTimeOffset now)
    {
        long day=LocalCashPurchaseLimits.DayStart(now);
        return guilds.SelectMany(g=>g.Hongbaos).SelectMany(h=>h.Takers).Count(t=>t.Account==account&&t.At>=day);
    }
}
