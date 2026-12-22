using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

/// <summary>商店购买的结果：余额、本月购买次数（按模板）和对应月份。</summary>
public sealed record LocalAdventureShopChange(byte Shop,uint Template,int Count,int Cost,uint Valor,uint Honor,
    ImmutableDictionary<uint,uint> Purchases,int Month);

/// <summary>
/// 冒险团商店 C1406：U8 商店 + U32 模板 + I32 数量（成品服 20261222-012611 #590/#596/#619）。
/// 货架来自 PVF etc/adventurersystem/adventurersystem2018.etc 的 [adventurer shop list]，每行
/// “模板 冒险团等级 价格 每月限购 类型”；0 号店扣骁勇结晶、1 号店扣荣耀结晶、3 号店扣冒险硬币（佣兵存档 Normal.Tokens）。
/// 成品服把本月购买次数记在远征文档 Purchases（[{Shop,Template,Count}]），Month=yyyyMM 换月清零；
/// 买完骁勇 212→210（两件各 1），硬币店 10316425 价格 60。佣兵红宝石 10316361 仍走原来的佣兵逻辑。
/// 月份按中国游戏日（东八区 06:00 换日）算，与佣兵红宝石限购一致。
/// </summary>
public static class LocalAdventureShop
{
    public const uint Ruby=10316361;

    // PVF adventurersystem2018.etc：[exp to get shop point] 15000000 1，[max shop point] 250。
    public const long ValorExperience=15_000_000;
    public const uint ValorLimit=250;

    /// <summary>
    /// 冒险团经验换骁勇结晶：从 CountedExperience 之后的新增经验每 1500 万得 1 个，余数留在 ValorRemainder。
    /// 成品服存档 CountedExperience 3193146384 对应 212 个加余数 13146384，即从 0 开始累计；到上限后多出的不保留。
    /// </summary>
    public static (uint Valor,long Remainder) Accrue(uint valor,long remainder,long counted,long experience)
    {
        long total=checked(Math.Max(0,remainder)+Math.Max(0,experience-Math.Max(0,counted)));
        return ((uint)Math.Min(ValorLimit,valor+total/ValorExperience),total%ValorExperience);
    }

    public static (byte Shop,uint Template,int Count)? Read(ReadOnlySpan<byte> body)
    {
        // 原生请求按加密块补齐，第 9 字节之后必须全是 0。
        if(body.Length<9||body[9..].IndexOfAnyExcept((byte)0)>=0)return null;
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[5..]);
        return (body[0],BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),count);
    }

    public static int Month(DateTimeOffset now)
    {
        var day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
        return day.Year*100+day.Month;
    }

    /// <summary>
    /// 购买失败时的客户端提示码（IDA sub_141B2CA10 的跳转表，含义与 115 服务端仓库的说明一致）：
    /// 235 冒险团等级、19 限购、22 余额、204 背包满；其余返回 1（保持原来的通用失败）。
    /// </summary>
    public static ushort FailureCode(LocalAdventureProfile profile,byte[] payload,LocalMercenaryRules rules,DateTimeOffset now)
    {
        if(Read(payload) is not var (shop,template,count)||count is <=0 or >999)return 1;
        if(shop==3&&template==Ruby)
        {
            var state=LocalMercenary.Current(profile.Mercenary,now);
            return count>rules.RubyLimit-state.Bought?(ushort)19:(long)count*rules.RubyPrice>state.Tokens?(ushort)22:(ushort)1;
        }
        var item=rules.Shop.FirstOrDefault(row=>row.Shop==shop&&row.Template==template);
        if(item is null)return 1;
        if(profile.Level<item.Level)return 235;
        uint bought=profile.PurchaseMonth==Month(now)?profile.Purchases.GetValueOrDefault(template):0;
        if(bought+(long)count>item.Limit)return 19;
        long balance=shop switch{0=>profile.Valor,1=>profile.Honor,3=>profile.Mercenary.Tokens,_=>0};
        return (long)item.Price*count>balance?(ushort)22:(ushort)204;
    }

    public static (LocalAdventureShopChange Change,LocalMercenaryState Mercenary,LocalAssetsSnapshot Assets)? Plan(
        LocalAccountSnapshot account,LocalAdventureProfile profile,LocalAssetsSnapshot before,byte[] payload,
        LocalMercenaryRules rules,DateTimeOffset now)
    {
        if(Read(payload) is not var (shop,template,count)||count is <=0 or >999)return null;
        var item=rules.Shop.FirstOrDefault(row=>row.Shop==shop&&row.Template==template);
        if(item is null||profile.Level<item.Level)return null;
        int month=Month(now);
        var purchases=profile.PurchaseMonth==month?profile.Purchases:ImmutableDictionary<uint,uint>.Empty;
        uint bought=purchases.GetValueOrDefault(template);
        if(bought+(long)count>item.Limit)return null;
        long cost=(long)item.Price*count;
        uint valor=profile.Valor,honor=profile.Honor;
        var mercenary=profile.Mercenary;
        switch(shop)
        {
            case 0 when cost<=valor:valor-=(uint)cost;break;
            case 1 when cost<=honor:honor-=(uint)cost;break;
            case 3 when cost<=mercenary.Tokens:mercenary=mercenary with {Tokens=mercenary.Tokens-(int)cost};break;
            default:return null;
        }
        LocalAssetsSnapshot assets;
        try{assets=LocalAssetMutations.PlanGrant(account,before,LocalGiftBoxRules.Grant(item.Item,(uint)count,now));}
        catch(InvalidDataException){return null;}
        var change=new LocalAdventureShopChange(shop,template,count,(int)cost,valor,honor,
            purchases.SetItem(template,bought+(uint)count),month);
        return (change,mercenary,assets);
    }
}
