using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalInventoryExpiryCommand : SessionCommand;

public static class LocalInventoryExpiryRules
{
    private static bool Due(long? deadline,long now)=>deadline is >0 && deadline<=now;

    public static bool HasExpiredBag(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        long seconds=now.ToUnixTimeSeconds();
        foreach(var row in assets.Items)
            if(row.Location==0 && Due(row.Attributes.ExpiresAt,seconds))return true;
        foreach(var row in assets.Weapons)
            if(row.Location==0 && Due(row.Attributes?.ExpiresAt,seconds))return true;
        return false;
    }

    // List 0 uses the instance's saved deadline, including locked and quick-slot
    // items. Only the initial town projection also checks daily-delete cargo.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ILocalItemTemplates? templates,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        long seconds=now.ToUnixTimeSeconds();
        var expired=before.Items.Where(row=>Due(row.Attributes.ExpiresAt,seconds)
            && (row.Location==0 || row.Location is 2 or 12 && templates is not null
                && row.Template.DailyDeletion && row.Template.Kind==LocalItemKind.Stackable
                && LocalItemRules.OrdinaryNew(row)
                && templates.Get(row.Template.TemplateId) is {} prepared
                && LocalItemRules.SameBoxSourceTemplate(row.Template,prepared)))
            .Concat(before.Weapons.Where(row=>row.Location==0 && Due(row.Attributes?.ExpiresAt,seconds))
                .Select(LocalItemRules.FromWeapon)).ToArray();
        if(expired.Length==0)return before;
        var ids=expired.Select(row=>row.InstanceId).ToHashSet();
        var next=before with
        {
            Items=before.Items.RemoveAll(row=>ids.Contains(row.InstanceId)),
            Weapons=before.Weapons.RemoveAll(row=>ids.Contains(row.Weapon.InstanceId)),
            LastMove=null
        };
        foreach(var row in expired)
        {
            string key="inventory:daily-expiry:"+row.InstanceId.ToString("N");
            if(next.Receipts.ContainsKey(key))throw new InvalidDataException("Expired asset still exists after its retirement receipt");
            next=LocalReceiptAdditions.Append(next,new(key,JsonSerializer.Serialize(row),
                JsonSerializer.Serialize(new {Removed=row.Count,CheckedAt=seconds,
                    row.Attributes.NativeLockOverlay,row.Attributes.NativeSortLocked})));
        }
        return next;
    }
}
