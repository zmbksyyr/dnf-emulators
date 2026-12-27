using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    /// <summary>
    /// 通用取得规则：PVF 里存在的物品都能发放。只读取建立实例需要的字段，不认识的字段一律忽略。
    /// 装扮、宠物、宠物装备和护石有各自的栏位，不在这里建普通实例。
    /// </summary>
    internal static LocalItemTemplate Tolerant(uint id,bool equipment,string definition,string hash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        if(!equipment&&id is 0 or 1 or 2)throw new InvalidDataException("Virtual balances require their wallet owner");
        definition=definition.Replace("\r","");
        var fields=new GiftResourceScript(definition).Fields;
        // 同名字段客户端以最后一个为准。
        string Last(string name)=>fields.LastOrDefault(f=>f.Name==name)?.Value??"";
        bool Has(string name)=>fields.Any(f=>f.Name==name);
        uint Number(string name,uint fallback,uint minimum=1,uint maximum=uint.MaxValue)
            =>uint.TryParse(Last(name),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?Math.Clamp(value,minimum,maximum):fallback;
        string type=Last(equipment?"equipment type":"stackable type"),label=Regex.Match(type,@"^`\[([^\]]+)\]`").Groups[1].Value.ToLowerInvariant();
        ushort jobs=0;
        foreach(Match job in Regex.Matches(Last("usable job"),@"`\[([^\]]+)\]`"))
        {
            int index=Array.FindIndex(JobLabels,x=>x.Equals(job.Groups[1].Value,StringComparison.OrdinalIgnoreCase));
            if(index>=0)jobs|=(ushort)(1<<index);
            else if(job.Groups[1].Value.Equals("all",StringComparison.OrdinalIgnoreCase))jobs=ushort.MaxValue;
        }
        if(jobs==0)jobs=ushort.MaxValue;
        byte minimum=(byte)Number("minimum level",1,1,255);
        LocalItemTemplate result;
        if(equipment)
        {
            ushort worn=EquipmentSlot(label)??throw new InvalidDataException("Special equipment requires an independent detail owner");
            var kind=label=="weapon"?LocalItemKind.Weapon:LocalItemKind.Equipment;
            var qualification=LocalWeaponQualification.None;
            if(kind==LocalItemKind.Weapon&&HasQualificationField(definition))
                try{qualification=ParseQualification(definition,kind,jobs,tokens,false);}
                catch(InvalidDataException){/* 读不出的技能条件不限制取得和穿戴。 */}
            result=new(id,kind,9,64,worn,1,(ushort)Number("durability",0,0,ushort.MaxValue),minimum,jobs,hash)
                {WornSlotIsNative=kind==LocalItemKind.Equipment,WeaponQualification=qualification};
        }
        else
        {
            var (first,last)=label switch
            {
                "material" or "material instant item"=>((ushort)121,(ushort)176),
                "quest"=>((ushort)177,(ushort)232),
                "material expert job"=>((ushort)233,(ushort)288),
                "avatar emblem"=>((ushort)289,(ushort)360),
                "feed" or "creature" or "creature expitem"=>((ushort)216,(ushort)271),
                "flag gem"=>(LocalMedalInventory.FirstGemSlot,LocalMedalInventory.LastGemSlot),
                _=>((ushort)65,(ushort)120)
            };
            result=new(id,LocalItemKind.Stackable,first,last,ushort.MaxValue,Number("stack limit",uint.MaxValue),0,minimum,jobs,hash)
                {WeaponQualification=LocalWeaponQualification.None,PetConsumable=first==216,MonsterCard=MonsterCard(definition),
                    AccountCommonInventory=Has("stack in account common item inventory")};
        }
        long? expiration=Deadline(Last("expiration date"))??Deadline(Last("title expiry date"))??Deadline(Last("usable period"));
        uint days=Number("usable period",0,0);
        bool daily=!equipment&&Has("daily delete item")&&Last("daily delete item")!="0",
            monthly=!equipment&&!daily&&Has("fatiguetime monthly delete");
        byte? weekly=null;
        if(!equipment&&!daily&&!monthly&&Has("weekly delete item"))
            try{weekly=LocalPvfDeletionCalendar.Weekly(Last("weekly delete item"));}catch(InvalidDataException){}
        uint lifetime=days<=int.MaxValue/86400u?days*86400u:0;
        bool timed=expiration is not null||lifetime!=0||daily||monthly||weekly is not null;
        string attach=Last("attach type");
        result=result with
        {
            PvfGiftItem=true,ResourceExpiration=expiration,RelativeLifetimeSeconds=lifetime,DailyDeletion=daily,WeeklyDeletionDay=weekly,
            FatigueTimeMonthlyDeletion=monthly,InitialSealed=attach=="`[sealing]`"||equipment&&attach=="`[sealing trade]`",
            AccountAfterFirstTrade=(timed||result.MonsterCard)&&attach is ("" or "`[free]`")&&Regex.IsMatch(Last("trade limit"),@"^1\s+`\[account\]`$")
        };
        return LocalItemRules.ValidTemplate(result)?result:throw new InvalidDataException("Item has no usable resource definition");
    }
    internal static long? Deadline(string value)
        =>DateTime.TryParseExact(value.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            &&new DateTimeOffset(date,TimeSpan.FromHours(8)).ToUnixTimeSeconds() is >0 and <=int.MaxValue and var seconds?seconds:null;
}
