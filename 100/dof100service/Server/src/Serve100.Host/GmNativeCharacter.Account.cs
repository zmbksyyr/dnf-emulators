using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal static partial class GmNativeCharacter
{
    private const int LoveLimit=999;

    private static void TouchInventory(Store s)
    {
        if(s.Execute("""
            UPDATE native_inventory SET revision=revision+1,updated_utc=$p0
            WHERE character_id=$c AND revision<9223372036854775807
            """,s.Stamp)!=1)
            throw new InvalidDataException("角色背包尚未初始化或版本已达上限。");
    }

    private static object Wedding(Store s)
    {
        var pair=s.Rows("""
            SELECT w.couple_id,w.state,w.ring_level,w.ceremony_type,p.id,coalesce(p.name,w.virtual_partner_name)
            FROM native_wedding_couple w
            LEFT JOIN character p ON p.id=CASE WHEN w.first_char_id=$c THEN w.second_char_id ELSE w.first_char_id END
            WHERE w.first_char_id=$c OR w.second_char_id=$c ORDER BY w.couple_id DESC LIMIT 1
            """,r=>new {id=r.GetInt64(0),state=r.GetInt32(1),ring=r.GetInt32(2),type=r.GetInt32(3),
                partner=r.IsDBNull(4)?(long?)null:r.GetInt64(4),name=r.IsDBNull(5)?null:r.GetString(5)}).FirstOrDefault();
        var member=s.Rows("""
            SELECT love_points,capsule_gage,capsule_owned,capsule_taken FROM native_wedding_member WHERE character_id=$c
            """,r=>new {love=r.GetInt32(0),gage=r.GetInt32(1),owned=r.GetInt32(2),taken=r.GetInt32(3)}).FirstOrDefault();
        int state=pair?.state??0;
        return new
        {
            s.AccountId,s.CharacterId,coupleId=pair?.id,state,stateLabel=state==0?"单身":$"婚姻状态 {state}",
            partnerCharacterId=pair?.partner,partnerName=pair?.name,partnerVirtual=pair is {partner:null,name:not null},
            ceremonyType=pair?.type??0,ringLevel=pair?.ring??-1,lovePoints=member?.love??0,maxLovePoints=LoveLimit,
            capsuleGage=member?.gage??0,capsuleMaxGage=10,capsuleOwned=member?.owned??0,capsuleTaken=member?.taken??0,
            healingUntilUnix=(long?)s.Scalar("SELECT until_unix FROM native_wedding_healing WHERE character_id=$c")??0,
            s.Revision,editable=true,online=false
        };
    }

    private static object SetLove(Store s,JsonElement body)
    {
        long lovePoints=Integer(body,"lovePoints",0,LoveLimit);
        TouchInventory(s);
        s.Execute("""
            INSERT INTO native_wedding_member(character_id,love_points) VALUES($c,$p0)
            ON CONFLICT(character_id) DO UPDATE SET love_points=excluded.love_points
            """,lovePoints);
        return new {message="心意点已保存。",lovePoints};
    }

    private sealed record Contract(int Type,string? Name,int Term,int Tickets,int? TargetItem,int? DailyLimit,
        Dictionary<string,int[]> Effects);

    // 249..255 是 GM 目录编号，游戏使用角色服务槽 1..7。
    private static readonly Contract[] Contracts=
    [
        new(1,null,30,1,9,null,new(){["[items]"]=[8,150,10,50],["[fatigue]"]=[25],["[coin]"]=[3]}),
        new(3,null,51,1,11,null,new(){["[items]"]=[8,300,10,100],["[fatigue]"]=[25],["[coin]"]=[3]}),
        new(5,null,0,0,null,null,new(){["[fatigue]"]=[50],["[exp]"]=[5],["[coin]"]=[0]}),
        new(8,null,30,1,16,null,new(){}),
        new(9,null,30,1,18,null,new(){["[items]"]=[10,50],["[coin]"]=[2],["[gold bonus]"]=[1],["[over equipinfo]"]=[1,1,5],["[return iteminfo]"]=[1,1,10],["[inventory limit]"]=[50]}),
        new(10,null,30,1,19,null,new(){["[items]"]=[1085,50],["[coin]"]=[2],["[gold bonus]"]=[1],["[over equipinfo]"]=[1,2,5],["[return iteminfo]"]=[1,1,10],["[inventory limit]"]=[50]}),
        new(11,null,30,1,20,null,new(){["[items]"]=[8,50],["[coin]"]=[2],["[gold bonus]"]=[1],["[over equipinfo]"]=[1,3,5],["[return iteminfo]"]=[1,1,10],["[inventory limit]"]=[50]}),
        new(12,null,1,0,null,null,new(){["[fatigue]"]=[50],["[exp]"]=[10]}),
        new(13,null,30,1,22,null,new(){["[fatigue]"]=[20]}),
        new(14,null,30,1,23,null,new(){["[fatigue]"]=[30]}),
        new(16,null,30,1,29,null,new(){["[expire time]"]=[1189198800],["[unlimit fatigue]"]=[1]}),
        new(22,"霸王之契约特惠",1,18,35,null,new(){["[over equipinfo]"]=[5,1,10,2,10,3,10,4,10,5,10]}),
        new(27,"达人之契约特惠",1,17,47,null,new(){["[over skill]"]=[5]}),
        new(29,"拍卖行优惠券",1,3,137,null,new(){}),
        new(33,"遗忘之契约特惠",1,14,197,null,new(){}),
        new(56,null,1,0,null,null,new(){["[fatigue]"]=[21],["[exp]"]=[5]}),
        new(80,"加百利的契约特惠",1,6,2660357,null,new(){}),
        new(84,"成长之契约特惠",1,12,2660408,null,new(){["[bonus exp]"]=[20],["[quest item drop rate]"]=[20],["[independent drop rate]"]=[20,23,27,30]}),
        new(88,"表情A礼包",1,2,2660544,null,new(){}),
        new(92,"表情B礼包",1,2,2660546,null,new(){}),
        new(97,"晶之契约礼包",1,12,10000387,null,new(){}),
        new(100,"疲劳值燃烧契约礼包",1,5,10012575,null,new(){}),
        new(121,null,1,2,10314129,null,new(){}),
        new(128,"QQ PC S",0,0,null,null,new(){["[exp]"]=[20]}),
        new(129,"QQ PC A",0,0,null,null,new(){["[exp]"]=[20]}),
        new(130,"QQ PC B",0,0,null,null,new(){["[exp]"]=[10]}),
        new(131,"优享礼遇",0,1,null,null,new(){}),
        new(249,"魔王之契约：双倍袖珍罐服务",7,0,null,8,new(){["[lottery_onemore]"]=[8]}),
        new(250,"魔王之契约：任务助手",7,0,null,1,new(){["[quest_helper]"]=[1]}),
        new(251,"魔王之契约：7 种 Buff 效果",7,0,null,10,new(){["[buff_service]"]=[10]}),
        new(252,"魔王之契约：HP/MP 自动恢复",7,0,null,1,new(){["[recovery_hp_mp]"]=[1]}),
        new(253,"魔王之契约：免费解除虚弱状态",7,0,null,10,new(){["[free_stamina]"]=[10]}),
        new(254,"魔王之契约：自动修理",7,0,null,6,new(){["[auto_repair]"]=[6]}),
        new(255,"魔王之契约：高效开罐",7,0,null,60,new(){["[lottery_fastbreak]"]=[60]})
    ];

    private static bool Implemented(int type)=>type is 22 or 27 or 56 or 84 or 97 or 131 or >=249 and <=255;

    // 启动时 ImportGmPremiums 已归并旧记录。这里只看游戏会在登录时读取的期限。
    private static Dictionary<int,long> Deadlines(Store s)
        =>s.Rows("""
            SELECT 56,until_utc FROM native_black_diamond WHERE account_id=$a
            UNION ALL SELECT premium_type,expires_at FROM s9a1_local_account_premium
                WHERE account=(SELECT local_key FROM s9a1_accounts WHERE native_id=$a)
            UNION ALL SELECT slot+248,expires_at FROM s9a1_local_account_character_services
                WHERE account=(SELECT local_key FROM s9a1_accounts WHERE native_id=$a) AND slot BETWEEN 1 AND 7
            """,r=>(type:r.GetInt32(0),until:r.GetInt64(1))).ToDictionary(x=>x.type,x=>x.until);

    private static object Premiums(Store s)
    {
        long now=s.Now.ToUnixTimeSeconds();
        var deadlines=Deadlines(s);
        deadlines[LocalPrivilegeRules.PurchaseType]=Privilege(s).ExpiresAt;
        var types=Contracts.Select(c=>
        {
            long until=deadlines.GetValueOrDefault(c.Type);
            long remainingSeconds=Math.Max(0,until-now);
            return new
            {
                c.Type,c.Name,c.Term,c.Tickets,c.TargetItem,c.Effects,until,implemented=Implemented(c.Type),
                active=Implemented(c.Type)&&remainingSeconds>0,remainingSeconds,
                dailyUsed=(int?)null,c.DailyLimit
            };
        }).ToArray();
        return new {s.AccountId,s.CharacterId,now,types,s.Revision,editable=true};
    }

    private const string PrivilegeDomain="s9a1_privilege_service";
    private static LocalPrivilegeState Privilege(Store s)
    {
        try
        {
            var state=s.Document(PrivilegeDomain,true).Deserialize<LocalPrivilegeState>()
                ??throw new InvalidDataException("优享礼遇账号数据缺失。");
            LocalPrivilegeRules.Validate(state);
            return state;
        }
        catch(JsonException ex){throw new InvalidDataException("优享礼遇账号数据无法解析。",ex);}
    }

    private static void SavePrivilege(Store s,LocalPrivilegeState before,long until)
    {
        // 调整期限不能重置已领标记。取消后再开通也不重复发当日或累计奖励。
        var next=before with {StartedAt=until==0?0:before.Active(s.Now)?before.StartedAt:s.Now.ToUnixTimeSeconds(),ExpiresAt=until};
        LocalPrivilegeRules.Validate(next);
        s.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES($a,$p0,$p1,$p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,PrivilegeDomain,JsonSerializer.Serialize(next),s.Stamp);
    }

    private static object Grant(Store s,JsonElement body,bool diamond)
    {
        int type=diamond?56:(int)Integer(body,"type",1,255);
        if(!Implemented(type))throw new InvalidDataException("本服尚未接入此契约，未续期。");
        var privilege=type==LocalPrivilegeRules.PurchaseType?Privilege(s):null;
        long now=s.Now.ToUnixTimeSeconds(),old=privilege?.ExpiresAt??Deadlines(s).GetValueOrDefault(type);
        // 同账号不同角色各有独立的角色版本，仍须核对当前契约是否被另一角色改过。
        if(body.TryGetProperty("expectedUntil",out _)&&Integer(body,"expectedUntil",0,long.MaxValue)!=old)
            throw new InvalidDataException("gm_revision_changed");
        string dayField=diamond?"value":"days";
        bool absolute=body.TryGetProperty("until",out _);
        if(absolute==body.TryGetProperty(dayField,out _))throw new InvalidDataException("请选择一种契约期限。");
        long until=absolute?Integer(body,"until",0,uint.MaxValue):Math.Max(now,old)+Integer(body,dayField,1,3650)*86400;
        if(absolute&&until!=0&&privilege==null)throw new InvalidDataException("只有优享礼遇支持指定到期时间。");
        long maximum=type>=249||privilege!=null?uint.MaxValue:DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        if(until>maximum||until!=0&&until<=now)throw new InvalidDataException("到期时间超出范围。");

        // 旧表仍可能持有同一项。取消时同时移除，避免下次启动把旧期限导入回来。
        if(until==0)s.Execute("DELETE FROM native_premium WHERE account_id=$a AND type=$p0",type);
        if(privilege!=null)SavePrivilege(s,privilege,until);
        else if(until==0)
        {
            if(type==56)s.Execute("DELETE FROM native_black_diamond WHERE account_id=$a");
            else if(type>=249)s.Execute("""
                DELETE FROM s9a1_local_account_character_services
                WHERE account=(SELECT local_key FROM s9a1_accounts WHERE native_id=$a) AND slot=$p0
                """,type-248);
            else s.Execute("""
                DELETE FROM s9a1_local_account_premium
                WHERE account=(SELECT local_key FROM s9a1_accounts WHERE native_id=$a) AND premium_type=$p0
                """,type);
        }
        else if(type==56)
            s.Execute("""
                INSERT INTO native_black_diamond(account_id,until_utc) VALUES($a,$p0)
                ON CONFLICT(account_id) DO UPDATE SET until_utc=excluded.until_utc
                """,until);
        else if(type>=249)
            s.Execute("""
                INSERT INTO s9a1_local_account_character_services(account,slot,expires_at)
                VALUES((SELECT local_key FROM s9a1_accounts WHERE native_id=$a),$p0,$p1)
                ON CONFLICT(account,slot) DO UPDATE SET expires_at=excluded.expires_at
                """,type-248,until);
        else
            s.Execute("""
                INSERT INTO s9a1_local_account_premium(account,premium_type,expires_at)
                VALUES((SELECT local_key FROM s9a1_accounts WHERE native_id=$a),$p0,$p1)
                ON CONFLICT(account,premium_type) DO UPDATE SET expires_at=excluded.expires_at
                """,type,until);
        if(s.Execute("UPDATE s9a1_local_entry_accounts SET asset_revision=asset_revision+1 WHERE account=(SELECT local_key FROM s9a1_accounts WHERE native_id=$a)")!=1)
            throw new InvalidDataException("契约所属账号不存在。");
        long saved=privilege!=null?Privilege(s).ExpiresAt:Deadlines(s).GetValueOrDefault(type);
        if(saved!=until)throw new InvalidDataException("契约期限回读不一致，已取消修改。");
        return new {message=until==0?"契约已关闭。":old>now?"契约期限已更新。":"契约已开通。",
            detail=new {before=new {active=old>now,until=old},after=new {active=saved>now,until=saved}}};
    }

    private static object Mercenary(Store s)
    {
        var doc=AdventureDocument.Effective(s.Document("adventure_arad",true),s.Document("adventure_mercenary",true));
        return new
        {
            s.AccountId,s.CharacterId,capsules=(int?)doc["Capsules"]??0,goldRecruits=(int?)doc["GoldRecruits"]??0,
            freeRecruit=!((bool?)doc["FreeRecruit"]??false),selectedRegion=(int?)doc["SelectedRegion"]??0,week=(int?)doc["Week"]??0,
            rubyBalance=(int?)doc["S9A1RubyBalance"]??0,rubyPurchases=(int?)doc["S9A1RubyPurchases"]??0,
            roles=Members("Roles"),runs=Members("Runs"),parties=Members("Parties"),
            entrances=doc["Entrances"]??new JsonObject(),clears=doc["Clears"]??new JsonObject(),online=false
        };
        JsonObject[] Members(string key)
        {
            if(doc[key] is not JsonArray array)return [];
            return array.OfType<JsonObject>().Select(row=>new JsonObject(row.Select(kv=>
                new KeyValuePair<string,JsonNode?>(JsonNamingPolicy.CamelCase.ConvertName(kv.Key),kv.Value?.DeepClone())))).ToArray();
        }
    }
}
