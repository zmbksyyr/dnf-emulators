using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfRandomGiftPools
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];

    internal static bool IsRandomType(string type)=>type.StartsWith("`[booster]`",StringComparison.Ordinal)||type.StartsWith("`[booster random]`",StringComparison.Ordinal);

    // 每个字段是一组奖池：抽取次数后面跟“物品、权重、数量”，broadcast 多一列公告标志，装扮多期限和属性两列。
    internal static ImmutableArray<LocalGiftBoxRandomPool> Parse(IReadOnlyList<GiftResourceScript.Field> fields,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial=null)
    {
        var pools=ImmutableArray.CreateBuilder<LocalGiftBoxRandomPool>();
        foreach(var field in fields)
        {
            if(field.Name.StartsWith('/'))continue;
            bool grown=field.Name=="grow type",conditional=grown||field.Name=="charactor",avatars=field.Name is "avatar" or "special avatar";
            ushort jobs=ushort.MaxValue;byte minimum=1,maximum=255;byte? grow=null;
            var numbers=GiftResourceScript.Numbers(field.Value);int header=1;
            if(conditional)
            {
                header=grown?4:3;
                if(numbers.Length<header)continue;
                string name=Regex.Match(field.Value,@"`\[([^\]]+)\]`").Groups[1].Value;int index=Array.IndexOf(Jobs,name);
                if(name!="all"&&index<0)continue;
                if(index>=0)jobs=(ushort)(1<<index);
                minimum=(byte)Math.Clamp(numbers[0],1,255);maximum=(byte)Math.Clamp(numbers[1],minimum,255);
                if(grown)grow=(byte)numbers[2];
            }
            if(numbers.Length<=header||numbers[header-1]<=0)continue;
            var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();
            foreach(var row in LocalPvfGiftBoxCatalog.Tuples(numbers[header..],avatars?5:field.Name=="broadcast"?4:3))
            {
                if(!LocalPvfGiftBoxCatalog.Identity(row[0])||row[1]<0||row[2] is <=0 or >uint.MaxValue)continue;
                uint id=(uint)row[0],count=(uint)row[2];LocalGiftBoxReward reward;
                if(avatars)
                {
                    // 旧礼包 [avatar] 的 3 是第三款，实际期限取该款的 [avatar type select]。
                    // 直接当成天数会让永久武器装扮三天后消失。显式限时档沿用原天数。
                    long period=field.Name=="avatar"&&row[3]==3?0:row[3];
                    reward=resolveSpecial is null?resolve(id,count,"Avatar reward has no resource factory"):resolveSpecial(id,count,3,period);
                    byte ability=(byte)Math.Clamp(row[4],0,254);
                    if(reward.SpecialProduct is {} product)
                        reward=reward with {FixedAbility=product.Abilities.TryGetValue(ability,out ushort legal)&&(legal&product.Template.UsableJobs)!=0
                            ?ability:product.Abilities.Where(a=>(a.Value&product.Template.UsableJobs)!=0).Select(a=>a.Key).DefaultIfEmpty((byte)0).Min()};
                }
                else reward=resolve(id,count,null);
                if(row.Length==4)reward=reward with {Broadcast=row[3]!=0};
                entries.Add(new((ulong)row[1],reward));
            }
            if(entries.Any(e=>e.Weight>0))
                pools.Add(new((int)Math.Min(numbers[header-1],255),entries.ToImmutable()){UsableJobs=jobs,MinimumLevel=minimum,MaximumLevel=maximum,GrowType=grow});
        }
        return pools.Count==0?throw new InvalidDataException("Random gift has no reward pool"):pools.ToImmutable();
    }
}
