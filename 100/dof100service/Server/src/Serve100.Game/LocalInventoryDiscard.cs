using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventoryDiscardLine(uint Action,ushort Slot,uint Template,uint Count);
public sealed record LocalInventoryDiscardCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows) : LocalCommerceCommand(Seq);
public sealed record LocalInventoryDiscardDefinition(uint Template,string ResourceHash);
public interface ILocalInventoryDiscardCatalog
{LocalInventoryDiscardDefinition? GetDiscard(uint template);}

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
            var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==line.Slot)
                ??throw new InvalidDataException("Inventory discard source is absent");
            if(row.Template.TemplateId!=line.Template || line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1
                || line.Slot<row.Template.FirstBagSlot || line.Slot>LocalItemRules.BagLastSlot(row.Template,before)
                || row.Template.FateCollection || row.Template.AccountCommonInventory || row.Template.CashPackage || row.Template.PvfGiftItem
                || row.Attributes.ExpiresAt is not null || !row.Detail.IsEmpty
                || templates.Get(line.Template) is not {} current || !LocalItemRules.SameBoxSourceTemplate(row.Template,current)
                || catalog.GetDiscard(line.Template) is not {} definition || definition.Template!=line.Template
                || definition.ResourceHash!=row.Template.ResourceHash)
                throw new InvalidDataException("Inventory discard source template, quantity or resource permission changed");
            debits.Add(new(row.InstanceId,line.Count,row));
        }
        // Existing primitive rechecks exact UID, frozen fields, quantity and lock.
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
    }
}
