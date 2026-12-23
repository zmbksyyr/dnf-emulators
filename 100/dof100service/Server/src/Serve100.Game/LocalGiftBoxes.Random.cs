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
        if(eligible.Length==0)throw new InvalidDataException("Gift random pool does not match the character");
        return eligible;
    }
    private static ImmutableArray<LocalGiftBoxReward> Draw(LocalCharacter character,
        ImmutableArray<LocalGiftBoxRandomPool> pools,DateTimeOffset now,Func<ulong,ulong>? random,
        Action<IReadOnlyList<LocalGiftBoxRandomPool>>? beforeDraw=null,uint openCount=1)
    {
        if(pools.IsDefaultOrEmpty || pools.Length>4096)throw new InvalidDataException("Gift random pools are unavailable");
        var eligible=EligiblePools(character,pools);
        var totals=new ulong[eligible.Length];int draws=0;
        // Validate every possible result before drawing; removing/retrying unsupported outcomes biases the pool.
        for(int p=0;p<eligible.Length;p++)
        {
            var pool=eligible[p];
            if(pool.UnavailableReason is {} why)throw new InvalidDataException(why);
            if(pool.DrawCount is <1 or >255 || pool.Entries.IsDefaultOrEmpty || pool.Entries.Length>32768
                || (draws=checked(draws+pool.DrawCount*(int)openCount))>4096)
                throw new InvalidDataException("Gift random pool size or draw count is invalid");
            if(openCount!=1)eligible[p]=pool with {DrawCount=checked(pool.DrawCount*(int)openCount)};
            foreach(var entry in pool.Entries)
            {
                if(entry.Weight==0)continue;
                var reward=entry.Reward;
                if(reward.Count==0 || reward.TemplateId==uint.MaxValue
                    || reward.Template is null && reward.SpecialProduct is null && reward.Wallet is null
                    || reward.Template is {} template && (!LocalItemRules.ValidTemplate(template) || template.TemplateId!=reward.TemplateId)
                    || reward.Template is {Kind:not LocalItemKind.Stackable} && reward.Count>56
                    || reward.Wallet is {} wallet && !ValidWalletReward(reward,wallet)
                    || reward.SpecialProduct is {} special && (!LocalSpecialAssetsRules.ValidTemplate(special.Template)
                        || special.Template.TemplateId!=reward.TemplateId || special.ResourcePeriod!=0 && special.Template.RelativeLifetimeSeconds==0
                        || !RandomSpecialCount(reward,special,character.Gameplay.SpecialAssets.AvatarExpansion) || !RandomSpecialAbility(reward,special))
                    || reward.Template?.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds()
                    || reward.SpecialProduct?.Template.ResourceExpiration is {} specialEnd && specialEnd<=now.ToUnixTimeSeconds())
                    throw new InvalidDataException(reward.UnavailableReason??"Gift random pool contains an unavailable complete reward");
                // Validate deterministic construction too, before any lottery draw. This allocates no UID
                // or native serial and uses a fixed probe quality, never an extra random draw.
                if(reward.Template is {} ordinary)Grant(ordinary,reward.Count,now,1);
                if(reward.SpecialProduct is {} product)
                {
                    byte ability=product.Template.Kind!=LocalSpecialItemKind.Avatar?(byte)0:
                        reward.FixedAbility??product.Abilities.Keys.Single();
                    LocalGiftSpecialRewards.Create(product,ability,now,1);
                }
                if(entry.Weight>(ulong)long.MaxValue-totals[p])throw new InvalidDataException("Gift random weight sum is invalid");
                totals[p]+=entry.Weight;
            }
            if(totals[p] is 0 or >long.MaxValue)throw new InvalidDataException("Gift random weight sum is invalid");
        }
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

    private static bool RandomSpecialAbility(LocalGiftBoxReward reward,LocalGiftSpecialProduct product)
    {
        if(product.Template.Kind!=LocalSpecialItemKind.Avatar)return true;
        byte ability=reward.FixedAbility??(product.Abilities.Count==1?product.Abilities.Keys.Single():(byte)255);
        return ability!=255 && product.Abilities.TryGetValue(ability,out ushort jobs) && (jobs&product.Template.UsableJobs)!=0;
    }
    private static bool RandomSpecialCount(LocalGiftBoxReward reward,LocalGiftSpecialProduct product,ushort expansion)
    {
        var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,expansion);
        return reward.Count<=bag.Last-bag.First+1;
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
        if(consumeSource)debits.Add(source.InstanceId,new(source.InstanceId,openCount,source));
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
            if(remaining!=0)throw new InvalidDataException("Gift required materials are insufficient");
        }
        return debits.Values.ToImmutableArray();
    }

    public static LocalGiftBoxRequestChoices ResolveChoices(LocalCashPackageOpenCommand command,int expected)
    {
        if(expected is <1 or >255 || command.RandomRequest || command.Candidates.IsDefault)
            throw new InvalidDataException("Gift selection shape does not match its resource");
        if(command.Candidates.IsEmpty)return new(command.Selections,[]);
        var choices=command.Candidates.Where(c=>!c.Items.IsDefault && c.Items.Length==expected).ToArray();
        if(choices.Length!=1 || choices[0].Attributes.IsDefault)
            throw new InvalidDataException("Gift selection requires the resource's exact ID and attribute rows");
        return choices[0];
    }
}
