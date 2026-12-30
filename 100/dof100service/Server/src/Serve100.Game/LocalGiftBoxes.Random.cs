using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    private static LocalGiftBoxRandomPool[] EligiblePools(LocalCharacter character,ImmutableArray<LocalGiftBoxRandomPool> pools)
    {
        var eligible=pools.Where(pool=>character.Job<16 && (pool.UsableJobs&(1<<character.Job))!=0
            && character.Level>=pool.MinimumLevel && character.Level<=pool.MaximumLevel
            && (pool.GrowType is null || pool.GrowType==(character.Gameplay.Progression.GrowType&15))).ToArray();
        if(eligible.Length==0)throw Refusal("当前角色的职业或等级没有可以抽取的奖励。");
        return eligible;
    }
    private static ImmutableArray<LocalGiftBoxReward> Draw(LocalCharacter character,
        ImmutableArray<LocalGiftBoxRandomPool> pools,DateTimeOffset now,Func<ulong,ulong>? random,
        Action<IReadOnlyList<LocalGiftBoxRandomPool>>? beforeDraw=null,uint openCount=1)
    {
        if(pools.IsDefaultOrEmpty || pools.Length>4096)throw new InvalidDataException("Gift random pools are unavailable");
        // 资源里不存在的奖励不参与抽取，其余奖励保持 PVF 的相对权重。
        var eligible=EligiblePools(character,pools).Select(pool=>pool with
            {DrawCount=checked(pool.DrawCount*(int)openCount),Entries=pool.Entries.Where(e=>e.Weight>0 && e.Reward.Available && e.Reward.Count>0).ToImmutableArray()})
            .Where(pool=>!pool.Entries.IsEmpty).ToArray();
        if(eligible.Length==0)throw Refusal(MissingReward);
        int draws=0;foreach(var pool in eligible)draws=checked(draws+pool.DrawCount);
        if(draws>4096)throw Refusal("一次打开的数量过多，请减少数量。");
        var totals=new ulong[eligible.Length];
        for(int p=0;p<eligible.Length;p++)foreach(var entry in eligible[p].Entries)totals[p]=checked(totals[p]+entry.Weight);
        beforeDraw?.Invoke(eligible);
        var result=ImmutableArray.CreateBuilder<LocalGiftBoxReward>(draws);
        for(int p=0;p<eligible.Length;p++)
            for(int n=0;n<eligible[p].DrawCount;n++)
            {
                // Server policy: independent draws with replacement from each matching PVF group.
                // The client transmits no random seed or result; freeze these choices before the shared commit.
                ulong pick=random?.Invoke(totals[p])??RandomBelow(totals[p]);
                if(pick>=totals[p])throw new InvalidDataException("Gift random source returned an out-of-range draw");
                foreach(var entry in eligible[p].Entries)
                {
                    if(pick<entry.Weight){result.Add(entry.Reward);break;}
                    pick-=entry.Weight;
                }
            }
        return result.ToImmutable();
    }

    private static ulong RandomBelow(ulong upper)
    {
        ulong threshold=unchecked(0UL-upper)%upper;Span<byte> bytes=stackalloc byte[8];ulong value;
        do{RandomNumberGenerator.Fill(bytes);value=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);}while(value<threshold);
        return value%upper;
    }

    private static ImmutableArray<LocalAssetDebit> MaterialDebits(LocalAssetsSnapshot before,LocalItemAsset source,
        ImmutableArray<LocalGiftBoxMaterial> materials,DateTimeOffset now,bool consumeSource=true,uint openCount=1)
    {
        if(materials.IsDefault || materials.Length>255 || materials.Any(m=>m.TemplateId is 0 or uint.MaxValue || m.Count==0))
            throw new InvalidDataException("Gift material requirements are invalid");
        var debits=new Dictionary<Guid,LocalAssetDebit>();
        uint cost=LocalGoldenDustRules.OpenCost(source.Template.TemplateId);
        if(cost>1)
        {
            if(!consumeSource||!LocalFestivalCalendar.Active(LocalGoldenDustRules.Event,now.ToUnixTimeSeconds()))
                throw Refusal("请在黄金之沙活动期间使用。");
            if(openCount>source.Count/cost)throw Refusal($"每次需要同一格中的 {cost} 份材料。");
        }
        if(consumeSource)debits.Add(source.InstanceId,new(source.InstanceId,checked(openCount*cost),source));
        foreach(var requirement in materials)
        {
            uint remaining=checked(requirement.Count*openCount);
            foreach(var row in LocalItemRules.All(before).Where(r=>r.Location==0 && r.Template.TemplateId==requirement.TemplateId
                && (consumeSource || r.InstanceId!=source.InstanceId)
                && r.Slot<=LocalItemRules.BagLastSlot(r,before) && !r.Attributes.Locked
                && (r.Attributes.ExpiresAt is null || r.Attributes.ExpiresAt>now.ToUnixTimeSeconds())).OrderBy(r=>r.Slot))
            {
                uint used=debits.GetValueOrDefault(row.InstanceId)?.Count??0;
                uint take=Math.Min(remaining,row.Count-used);if(take==0)continue;
                debits[row.InstanceId]=new(row.InstanceId,checked(used+take),row);remaining-=take;
                if(remaining==0)break;
            }
            if(remaining!=0)throw Refusal("打开礼盒需要的材料不足，请检查数量、锁定和使用期限。");
        }
        return debits.Values.ToImmutableArray();
    }

    public static LocalGiftBoxRequestChoices ResolveChoices(LocalCashPackageOpenCommand command,int expected)
    {
        // expected 为 0 表示整类领取，奖励以资源为准，不核对客户端列出的数量。
        if(expected==0 && command.Candidates is [{Items.IsDefault:false,Attributes.IsDefault:false} whole])return whole;
        if(expected is <0 or >255 || command.RandomRequest || command.Candidates.IsDefault)
            throw new InvalidDataException("Gift selection shape does not match its resource");
        if(command.Candidates.IsEmpty)return new(command.Selections,[]);
        var choices=command.Candidates.Where(c=>!c.Items.IsDefault && c.Items.Length==expected).ToArray();
        if(choices.Length!=1 || choices[0].Attributes.IsDefault)
            throw new InvalidDataException("Gift selection requires the resource's exact ID and attribute rows");
        return choices[0];
    }
}
