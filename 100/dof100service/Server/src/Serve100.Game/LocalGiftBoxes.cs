using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftBoxSelection(uint TemplateId,byte Option);
public sealed record LocalGiftBoxReward(uint TemplateId,uint Count,LocalItemTemplate? Template,string? UnavailableReason=null)
{
    public byte AttachType { get; init; }
}
public sealed record LocalGiftBoxCategory(ImmutableArray<LocalGiftBoxReward> Rewards,ImmutableArray<uint> RequiredItems)
{
    public byte Index { get; init; }
    public byte SubIndex { get; init; }
    public string? UnavailableReason { get; init; }
}
// -1: fixed package, 0: a complete category, positive: exact number of distinct choices.
public sealed record LocalGiftBoxDefinition(LocalItemTemplate Template,int SelectionCount,ImmutableArray<LocalGiftBoxCategory> Categories);

public static class LocalGiftBoxRules
{
    public static LocalAssetsSnapshot Open(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        ImmutableArray<LocalGiftBoxSelection> selections,LocalGiftBoxDefinition definition,DateTimeOffset now,
        byte categoryIndex=0,byte categorySubIndex=0)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==slot)
            ??throw new InvalidDataException("Gift box source slot is empty");
        var character=account.Selected??throw new LocalEntryLeaseException();
        if(source.Template!=definition.Template || source.Attributes.Locked || !LocalItemRules.OrdinaryNew(source)
            || source.Attributes.ExpiresAt is {} expiry && expiry<=now.ToUnixTimeSeconds()
            || character.Level<source.Template.MinimumLevel || character.Job>=16 || (source.Template.UsableJobs&(1<<character.Job))==0
            || slot<source.Template.FirstBagSlot || slot>LocalItemRules.BagLastSlot(source,before))
            throw new InvalidDataException("Gift box source, expiry or character is unavailable");
        if(selections.IsDefault || selections.Length>255 || selections.Any(s=>s is null || s.TemplateId is 0 or uint.MaxValue || s.Option!=0)
            || selections.Select(s=>s.TemplateId).Distinct().Count()!=selections.Length
            || definition.Categories.IsDefaultOrEmpty || definition.SelectionCount is <-1 or >255)
            throw new InvalidDataException("Gift box choices are invalid");
        ImmutableArray<LocalGiftBoxReward> rewards;
        if(definition.SelectionCount==-1)
        {
            if(selections.Length!=0 || definition.Categories.Length!=1)
                throw new InvalidDataException("Fixed gift box cannot accept choices");
            var category=definition.Categories[0];
            if(category.UnavailableReason is {} reason)throw new InvalidDataException(reason);
            rewards=category.Rewards;
        }
        else
        {
            if(selections.Length==0 || definition.SelectionCount>0 && selections.Length!=definition.SelectionCount)
                throw new InvalidDataException("Gift box requires its exact selection count");
            // Native request contains item identities, never client-supplied reward quantities.
            var ids=selections.Select(s=>s.TemplateId).ToHashSet();
            var matching=definition.Categories.Where(c=>c.Index==categoryIndex && c.SubIndex==categorySubIndex
                && !c.Rewards.IsDefaultOrEmpty && !c.RequiredItems.IsDefault
                && c.RequiredItems.All(ids.Contains) && selections.All(s=>c.Rewards.Any(r=>r.TemplateId==s.TemplateId))
                && (definition.SelectionCount!=0 || c.Rewards.Length==ids.Count)).ToArray();
            if(matching.Length==0)throw new InvalidDataException("Gift box choices do not belong to one resource category");
            var category=matching[0];
            if(category.UnavailableReason is {} reason)throw new InvalidDataException(reason);
            rewards=selections.Select(s=>category.Rewards.Single(r=>r.TemplateId==s.TemplateId)).ToImmutableArray();
            if(matching.Skip(1).Any(c=>c.UnavailableReason is not null || rewards.Any(r=>
                c.Rewards.Single(other=>other.TemplateId==r.TemplateId)!=r)))
                throw new InvalidDataException("Gift box choices are ambiguous across resource categories");
        }
        if(rewards.IsDefaultOrEmpty || rewards.Length>255)
            throw new InvalidDataException("Gift box complete rewards are unavailable");
        var grants=rewards.Select(reward=>
        {
            if(reward.Template is not {} template || template.TemplateId!=reward.TemplateId)
                throw new InvalidDataException(reward.UnavailableReason??"Gift box reward requires unsupported instance details");
            return Grant(template,reward.Count,now);
        }).ToImmutableArray();
        return LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],grants,new());
    }

    public static LocalAssetGrant Grant(LocalItemTemplate template,uint count,DateTimeOffset now)
    {
        if(!LocalItemRules.ValidTemplate(template) || count==0 || template.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Gift box reward template, quantity or expiry is unavailable");
        var raw=new byte[119];
        if(template.ResourceExpiration is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
        uint quality=template.Kind==LocalItemKind.Stackable?0u:(uint)RandomNumberGenerator.GetInt32(1,999999999);
        return new(template,count,new(quality,template.MaximumDurability,ExpiresAt:template.ResourceExpiration),raw.ToImmutableArray());
    }
}
