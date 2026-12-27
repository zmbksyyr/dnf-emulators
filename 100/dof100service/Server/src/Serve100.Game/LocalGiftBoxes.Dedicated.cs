using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    internal static LocalTalismanChange GrantTalismans(ImmutableArray<LocalGiftBoxReward> rewards,ImmutableArray<LocalTalismanRow> stored)
    {
        var taken=stored.Where(r=>r.List==46).Select(r=>r.Slot).ToHashSet();
        var put=ImmutableArray.CreateBuilder<LocalTalismanRow>();
        foreach(var reward in rewards)
        {
            if(reward.Dedicated is not (LocalGiftDedicated.Talisman or LocalGiftDedicated.Rune))continue;
            bool rune=reward.Dedicated==LocalGiftDedicated.Rune;
            int slot=rune?LocalTalismanRow.FirstRune:0,end=rune?LocalTalismanRow.FirstSocket:LocalTalismanRow.FirstRune;
            for(uint n=0;n<reward.Count;n++)
            {
                while(slot<end&&taken.Contains((ushort)slot))slot++;
                if(slot>=end)throw Refusal((rune?"符文":"护石")+"栏已满，请先整理出空位。");
                taken.Add((ushort)slot);
                put.Add(new(46,(ushort)slot,reward.TemplateId,Guid.NewGuid().ToString("D"),
                    rune?ImmutableArray.Create(new byte[8]):LocalTalismanRules.RandomSockets(RandomNumberGenerator.GetInt32)));
            }
        }
        return new([],put.ToImmutable());
    }
    internal static ImmutableArray<LocalWeiyangCompass> GrantCompasses(ImmutableArray<LocalGiftBoxReward> rewards,
        ImmutableArray<ushort> slots,LocalWeiyangData? data)
    {
        var tickets=ImmutableArray.CreateBuilder<LocalWeiyangCompass>();
        foreach(var reward in rewards.Where(r=>r.Dedicated==LocalGiftDedicated.Compass))
            for(uint n=0;n<reward.Count;n++)
            {
                if(tickets.Count>=slots.Length)throw Refusal("司南栏已满，请先整理出空位。");
                ushort slot=slots[tickets.Count];
                tickets.Add(data is null?LocalWeiyangCompass.Create(reward.TemplateId,slot,Guid.NewGuid())
                    :LocalWeiyangCompass.Create(reward.TemplateId,slot,Guid.NewGuid(),data.CreateCompass(reward.TemplateId,Random.Shared)));
            }
        return tickets.ToImmutable();
    }

    /// <summary>能直接给玩家看的失败原因；其余由调用方给出通用提示。</summary>
    public static string? PlayerMessage(Exception error)=>error.Data.Contains(RefusalKey)?error.Message
        :error.Data[LocalAssetMutations.FullBagKey] is string bag?bag+"已满，请先整理出空位。"
        :error.Data[nameof(LocalAssetLimitKind)] switch
        {
            LocalAssetLimitKind.Gold=>"角色携带金币会超过上限，请先存入金库。",
            LocalAssetLimitKind.Weight=>"负重已满，请先整理背包。",
            _=>error.Message switch
            {
                LocalAssetMutations.DestinationFullReason=>"物品栏已满，请先整理出空位。",
                "Gift box source slot is empty" or "Cash package source slot is empty" or "Avatar box source slot is empty"=>"该位置已没有这个礼盒，请重新打开背包。",
                "Insufficient CERA"=>"点券不足。",
                "Insufficient gold"=>"金币不足。",
                "Insufficient NPC purchase materials"=>"兑换材料不足，请检查数量、锁定和使用期限。",
                _=>null
            }
        };
}
