using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashPackageContent(LocalItemTemplate Template,uint Count);
public sealed record LocalCashPackageOffer(LocalItemTemplate Template,ImmutableArray<LocalCashPackageContent> Contents);

public static class LocalCashPackageRules
{
    public const uint SaintPackageId=490709585;

    public static LocalAssetsSnapshot Open(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        LocalCashPackageOffer offer,DateTimeOffset now)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==slot)
            ??throw new InvalidDataException("Cash package source slot is empty");
        var character=account.Selected!;long seconds=now.ToUnixTimeSeconds();
        if(!source.Template.CashPackage || !LocalItemRules.SameBoxSourceTemplate(source.Template,offer.Template) || source.Attributes.Locked
            || source.Attributes.ExpiresAt is not {} expiry || expiry<=seconds || !LocalItemRules.OrdinaryNew(source)
            || character.Level<source.Template.MinimumLevel || character.Job>=16 || (source.Template.UsableJobs&(1<<character.Job))==0
            || offer.Contents.IsDefaultOrEmpty || offer.Contents.Length>255)
            throw new InvalidDataException("Cash package source, expiry or buyer is unavailable");
        var grants=offer.Contents.Select(content=>
        {
            var template=content.Template;
            if(!template.CashPackageReward || !LocalItemRules.ValidTemplate(template) || content.Count==0
                || template.ResourceExpiration is not {} deadline || deadline<=seconds)
                throw new InvalidDataException("Cash package complete reward is unavailable or expired");
            var raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)deadline));
            return new LocalAssetGrant(template,content.Count,new(0,0,ExpiresAt:deadline),raw.ToImmutableArray());
        }).ToImmutableArray();
        return LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],grants,new());
    }
}
