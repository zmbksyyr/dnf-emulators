using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public interface ILocalAwakeningMaterialDropCatalog
{
    string Hash {get;}
    ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
    ImmutableArray<LocalDungeonDropReward> RollOculus(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>throw new InvalidDataException("Material catalog has no prepared Oculus sources");
}

public sealed record LocalAwakeningMaterialDropProof(string Policy,string OrdinaryHash,string MaterialHash,int FirstDrop,int Count);

public static class LocalAwakeningMaterialDropRules
{
    public const string Policy="AwakeningSeals/v3;user-authorized-A21-port;independent-plus-world";
    // Retain the v1 receipt qualification for already committed ground items.
    // This mapping does not establish which level the native world table uses.
    public static uint ItemForLevel(byte level)=>level is >=31 and <=40?3051U:level is >=41 and <=100?3052U:0;
    public static bool Eligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.Definition is {DisableDrops:false,Tournament:null}&&monster is {AiScriptIndex:null,Dummy:false,BlocksRoom:true,HellPhase:not 8}
            &&monster.Type<=3;
    public static bool LegacyEligible(LocalDungeonState run,LocalDungeonMonster monster)=>Eligible(run,monster)&&ItemForLevel(monster.Level)!=0;
    public static bool IsMaterialTemplate(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Stackable}
            &&LocalItemRules.ValidTemplate(template)
            &&!template.CashPackage&&!template.CashPackageReward&&!template.PvfGiftItem
            &&!template.FateCollection&&!template.AccountCommonInventory
            &&template.ResourceExpiration is null
            &&template.FirstBagSlot>=65&&template.LastBagSlot<=344;
    public static void ValidateSelection(ImmutableArray<LocalDungeonDropReward> rewards)
    {
        if(rewards.IsDefault||rewards.Length>3||rewards.Any(reward=>!IsWorldMaterialReward(reward))
            ||rewards.GroupBy(reward=>reward.Template!.TemplateId).Any(group=>group.Count()>2))
            throw new InvalidDataException("A21 world-material selection exceeds its independent and world reward bounds");
    }
    public static void ValidateCommitted(LocalDungeonState run,LocalDungeonMonster monster,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(result.MaterialPolicy is not {} proof)
        {
            // Preserve the historical null grammar and its narrower v1 source
            // qualification; old receipts cannot acquire the new level policy.
            if(!run.Definition!.UsesOrdinaryRewards&&(result.Drops.Any(drop=>!IsSealReward(drop.Reward)
                    ||drop.Reward.Template!.TemplateId!=ItemForLevel(monster.Level))
                ||result.DropRuleHash.Length!=0&&(input.Source!=LocalDungeonCombatRules.Source||input.Version!=LocalDungeonCombatRules.Version
                    ||!LegacyEligible(run,monster))))
                throw new InvalidDataException("Restricted dungeon death contains an unqualified historical material reward");
            return;
        }
        if(proof.Policy!=Policy||!Eligible(run,monster)||input.Source!=LocalDungeonCombatRules.Source
            ||input.Version!=LocalDungeonCombatRules.Version||input.ScriptTerminal is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||proof.FirstDrop<0||proof.Count<0||proof.Count>3||proof.FirstDrop>result.Drops.Length
            ||proof.Count!=result.Drops.Length-proof.FirstDrop||proof.MaterialHash is not {Length:64}
            ||proof.OrdinaryHash is null||!proof.MaterialHash.All(Uri.IsHexDigit)
            ||!run.Definition!.UsesOrdinaryRewards&&(proof.FirstDrop!=0||proof.OrdinaryHash.Length!=0)
            ||proof.FirstDrop>0&&proof.OrdinaryHash.Length==0
            ||result.Drops.Take(proof.FirstDrop).Any(drop=>IsWorldMaterialReward(drop.Reward))
            ||CombineHash(proof.OrdinaryHash,proof.MaterialHash)!=result.DropRuleHash)
            throw new InvalidDataException("Committed A21 material policy differs from its frozen source and reward segment");
        ValidateSelection(result.Drops.Skip(proof.FirstDrop).Select(drop=>drop.Reward).ToImmutableArray());
    }
    public static bool IsSealReward(LocalDungeonDropReward reward)
        =>reward is not null&&reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0&&reward.StackCount==0
            &&reward.Template is {TemplateId:3051 or 3052,Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,
                MinimumLevel:1,UsableJobs:ushort.MaxValue,CashPackage:false,CashPackageReward:false,ResourceExpiration:null} template
            &&LocalItemRules.ValidTemplate(template);
    public static bool IsWorldMaterialReward(LocalDungeonDropReward reward)
        =>reward is not null&&reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0&&reward.StackCount==0
            &&reward.Template is {} template&&IsMaterialTemplate(template);
    public static string CombineHash(string ordinary,string material)
    {
        foreach(string hash in new[]{ordinary,material})
            if(hash.Length!=0&&(hash.Length!=64||!hash.All(Uri.IsHexDigit)))throw new InvalidDataException("Drop rule hash is malformed");
        if(material.Length==0)return ordinary;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("local100-combined-drop/v1\n"+ordinary+"\n"+material)));
    }
}
