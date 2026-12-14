using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalInventoryExpiryCommand : SessionCommand;

public static class LocalInventoryExpiryRules
{
    // Retire only complete ordinary daily-delete instances whose saved resource
    // still matches the prepared PVF. Never renew or reinterpret a saved deadline.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ILocalItemTemplates templates,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        var expired=before.Items.Where(row=>row.Location is 0 or 2 or 12
            && row.Template.DailyDeletion && row.Template.Kind==LocalItemKind.Stackable
            && row.Attributes.ExpiresAt is {} end && end<=now.ToUnixTimeSeconds()
            && LocalItemRules.OrdinaryNew(row)
            && templates.Get(row.Template.TemplateId) is {} prepared
            && LocalItemRules.SameBoxSourceTemplate(row.Template,prepared)).ToArray();
        if(expired.Length==0)return before;
        var ids=expired.Select(row=>row.InstanceId).ToHashSet();
        var receipts=before.Receipts;
        foreach(var row in expired)
        {
            string key="inventory:daily-expiry:"+row.InstanceId.ToString("N");
            if(receipts.ContainsKey(key))throw new InvalidDataException("Expired asset still exists after its retirement receipt");
            receipts=receipts.Add(key,new(key,JsonSerializer.Serialize(row),
                JsonSerializer.Serialize(new {Removed=row.Count,CheckedAt=now.ToUnixTimeSeconds()})));
        }
        return LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>!ids.Contains(row.InstanceId)))
            with {Receipts=receipts};
    }
}
