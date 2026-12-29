using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftSpecialProduct(LocalSpecialTemplate Template,ImmutableDictionary<byte,ushort> Abilities,
    uint Model,long ResourcePeriod,byte AttachType)
{
    public string InitialPetName {get;init;}="";
}
// Pending complete instances only. The shared prepared transaction owns GUIDs, detail IDs and pet serials.
public static class LocalGiftSpecialRewards
{
    // C160 无可选属性的装扮传 FF，PVF 将这类装扮表示为唯一的 0 号属性。
    internal static byte SelectedAbility(ImmutableDictionary<byte,ushort> abilities,byte selected)
    {
        if(selected!=byte.MaxValue)return selected;
        if(abilities.Count==1&&abilities.ContainsKey(0))return 0;
        throw new InvalidDataException("Avatar gift requires a selectable ability");
    }
    // 没有让玩家选属性的来源用第一个合法属性；宠物没有属性。
    public static byte DefaultAbility(LocalGiftSpecialProduct product)=>product.Template.Kind!=LocalSpecialItemKind.Avatar?(byte)0
        :product.Abilities.Where(row=>(row.Value&product.Template.UsableJobs)!=0).Select(row=>row.Key).DefaultIfEmpty((byte)0).Min();
    public static LocalSpecialAssetGrant Create(LocalGiftSpecialProduct product,byte ability,DateTimeOffset now,uint? qualitySeed=null)
        =>(product=product.Template.ResourceExpiration is {} end&&end<=now.ToUnixTimeSeconds()
            // 活动截止日期已过的奖励按没有截止日期发放。
            ?product with {Template=product.Template with {ResourceExpiration=null}}:product).Template.Kind switch
        {
            LocalSpecialItemKind.Avatar=>Avatar(new(product.Template,product.Abilities){Model=product.Model,ResourcePeriod=product.ResourcePeriod},ability,now,qualitySeed),
            LocalSpecialItemKind.Pet when ability==0=>Pet(product.Template,now,product.InitialPetName),
            LocalSpecialItemKind.PetArtifact when ability==0=>Artifact(product.Template,now,qualitySeed),
            _=>throw new InvalidDataException("Gift special reward option does not match its complete detail owner")
        };
    public static LocalSpecialAssetGrant Avatar(LocalAvatarBoxProduct product,byte ability,DateTimeOffset now,uint? qualitySeed=null)
    {
        if(product.Template.Kind!=LocalSpecialItemKind.Avatar || ability==255
            || product.ResourcePeriod!=0 && product.Template.RelativeLifetimeSeconds==0
            || !product.Abilities.TryGetValue(ability,out ushort jobs) || (jobs&product.Template.UsableJobs)==0)
            throw new InvalidDataException("Gift avatar requires an explicit legal ability");
        var (attributes,core)=Core(product.Template,ability,qualitySeed,now);
        return new(product.Template,attributes,core,new(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(product.Template),[],0));
    }
    public static LocalSpecialAssetGrant Pet(LocalSpecialTemplate template,DateTimeOffset now,string name="")
    {
        if(template.Kind!=LocalSpecialItemKind.Pet || !LocalSpecialAssetsRules.ValidTemplate(template))
            throw new InvalidDataException("Gift pet template is invalid");
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template.TemplateId);
        byte binding=template.InitialSealed?(byte)1:(byte)0;core[13]=binding;
        long? expiry=Expiration(template,now);if(expiry is {} end)BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)end));
        var result=new LocalSpecialAssetGrant(template,new(0,0,Binding:binding,ExpiresAt:expiry),core.ToImmutableArray(),
            Pet:new(Guid.Empty,0,name,1,0,100,0,0,0,0,0));
        LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[result]);return result;
    }
    public static LocalSpecialAssetGrant Artifact(LocalSpecialTemplate template,DateTimeOffset now,uint? qualitySeed=null)
    {
        if(template.Kind!=LocalSpecialItemKind.PetArtifact)throw new InvalidDataException("Gift artifact template is invalid");
        var (attributes,core)=Core(template,template.MaximumDurability,qualitySeed,now);
        return new(template,attributes,core,Artifact:new(Guid.Empty,checked((byte)template.WornSlot)));
    }
    private static long? Expiration(LocalSpecialTemplate template,DateTimeOffset now)
    {
        long? expiry=template.ResourceExpiration;
        if(template.RelativeLifetimeSeconds>0)
        {
            long relative=checked(now.ToUnixTimeSeconds()+template.RelativeLifetimeSeconds);
            expiry=expiry is {} absolute?Math.Min(absolute,relative):relative;
        }
        if(template.DailyDeletion || template.WeeklyDeletionDay is not null)
        {
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
            if(template.DailyDeletion){if(reset<=local)reset=reset.AddDays(1);}
            else
            {
                reset=reset.AddDays((7+template.WeeklyDeletionDay!.Value-(int)reset.DayOfWeek)%7);
                if(reset<=local)reset=reset.AddDays(7);
            }
            expiry=Math.Min(expiry??int.MaxValue,reset.ToUnixTimeSeconds());
        }
        if(expiry is {} end && (end<=0 || end<=now.ToUnixTimeSeconds() || end>int.MaxValue))
            throw new InvalidDataException("Gift special reward has expired or exceeds the native expiration range");
        return expiry;
    }
    private static (LocalItemAttributes Attributes,ImmutableArray<byte> Core) Core(LocalSpecialTemplate template,ushort durability,uint? qualitySeed,DateTimeOffset now)
    {
        if(!LocalSpecialAssetsRules.ValidTemplate(template))throw new InvalidDataException("Gift special template is invalid");
        uint seed=qualitySeed??(uint)RandomNumberGenerator.GetInt32(1,999999999);
        if(seed is 0 or >=999999999)throw new InvalidDataException("Gift special quality seed is invalid");
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template.TemplateId);
        byte binding=template.InitialSealed?(byte)1:(byte)0;core[13]=binding;
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),seed);BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),durability);
        long? expiry=Expiration(template,now);if(expiry is {} end)BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)end));
        return(new(seed,durability,Binding:binding,ExpiresAt:expiry),core.ToImmutableArray());
    }
}
