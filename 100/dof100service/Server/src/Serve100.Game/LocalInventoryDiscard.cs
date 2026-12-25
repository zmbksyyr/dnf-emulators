using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventoryDiscardLine(uint Action,ushort Slot,uint Template,uint Count);
public sealed record LocalInventoryDiscardCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows) : LocalCommerceCommand(Seq);
public sealed record LocalInventoryDiscardDefinition(uint Template,string ResourceHash);
public interface ILocalInventoryDiscardCatalog : ILocalItemTemplates
{
    LocalInventoryDiscardDefinition? GetDiscard(uint template);
    (LocalItemTemplate? Template,LocalInventoryDiscardDefinition? Permission) ResolveDiscard(LocalItemTemplate saved)
        =>(Get(saved.TemplateId),GetDiscard(saved.TemplateId));
}

public static class LocalInventoryDiscardRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalInventoryDiscardCommand request,ILocalItemTemplates templates)
    {
        if(request.List!=0 || request.Context!=0 || request.State!=0 || request.Rows.IsDefaultOrEmpty || request.Rows.Length>64
            || request.Rows.Any(r=>r is null || r.Action!=1 || r.Count==0 || r.Count>int.MaxValue)
            || request.Rows.Select(r=>r.Slot).Distinct().Count()!=request.Rows.Length)
            throw new InvalidDataException("Unsupported ordinary inventory discard request");
        if(templates is not ILocalInventoryDiscardCatalog catalog)throw new InvalidDataException("Inventory discard resource policy is unavailable");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var line in request.Rows)
        {
            InvalidDataException Reject(string reason)
            {
                var failure=new InvalidDataException(reason);
                failure.Data[nameof(LocalInventoryDiscardLine)]=line;
                return failure;
            }
            var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==line.Slot)
                ??throw Reject("Inventory discard source is absent");
            if(row.Template.TemplateId!=line.Template || line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1
                || !LocalItemQuickSlots.OpenInventory(row,before))
                throw Reject("Inventory discard source changed");
            if(row.Template.FateCollection || row.Template.AccountCommonInventory || row.Template.PetConsumable
                || LocalMedalInventory.Dedicated(row.Template) || !row.Detail.IsEmpty)
                throw Reject("Inventory discard protected category");
            if(row.Attributes.Locked)throw Reject("Inventory discard locked");
            if(row.Attributes.ExpiresAt is {} end && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw Reject("Inventory discard expired");
            // Resolve only the verified server-side instance, never an arbitrary client ID.
            var (current,definition)=catalog.ResolveDiscard(row.Template);
            if(current is null)throw Reject("Inventory discard resource unavailable");
            if(!LocalItemRules.SameBoxSourceTemplate(row.Template,current))throw Reject("Inventory discard template changed");
            if(definition is null || definition.Template!=line.Template || definition.ResourceHash!=row.Template.ResourceHash)
                throw Reject("Inventory discard not permitted");
            debits.Add(new(row.InstanceId,line.Count,row));
        }
        // Existing primitive rechecks exact UID, frozen fields, quantity and lock.
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
    }
}
