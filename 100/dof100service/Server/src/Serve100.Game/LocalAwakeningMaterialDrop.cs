using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public interface ILocalAwakeningMaterialDropCatalog
{
    string Hash {get;}
    ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
}

public static class LocalAwakeningMaterialDropRules
{
    public const string Policy="AwakeningSeals/v2;native-selection-unresolved;no-local-rate-fallback";
    // Retain the v1 receipt qualification for already committed ground items.
    // This mapping does not establish which level the native world table uses.
    public static uint ItemForLevel(byte level)=>level is >=31 and <=40?3051U:level is >=41 and <=100?3052U:0;
    public static bool Eligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.Definition is {DisableDrops:false,Tournament:null}&&monster is {AiScriptIndex:null,Dummy:false,BlocksRoom:true}
            &&monster.Type<=3&&ItemForLevel(monster.Level)!=0;
    public static bool IsSealReward(LocalDungeonDropReward reward)
        =>reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0
            &&reward.Template is {TemplateId:3051 or 3052,Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,
                MinimumLevel:1,UsableJobs:ushort.MaxValue,CashPackage:false,CashPackageReward:false,ResourceExpiration:null} template
            &&LocalItemRules.ValidTemplate(template);
    public static string CombineHash(string ordinary,string material)
    {
        foreach(string hash in new[]{ordinary,material})
            if(hash.Length!=0&&(hash.Length!=64||!hash.All(Uri.IsHexDigit)))throw new InvalidDataException("Drop rule hash is malformed");
        if(material.Length==0)return ordinary;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("local100-combined-drop/v1\n"+ordinary+"\n"+material)));
    }
}
