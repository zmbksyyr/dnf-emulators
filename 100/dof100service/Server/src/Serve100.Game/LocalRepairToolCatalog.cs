namespace Serve100.Game;

// C23 with a source slot is an item use, not an NPC transaction. Bind the
// request to the current game scene before replay; re-read the stack from the
// before-image on every validation, including inside the SQLite transaction.
internal sealed class LocalRepairToolCatalog : ILocalCommerceCatalog
{
    private readonly ILocalCommerceCatalog _catalog;
    private readonly LocalEquipmentRepairCommand _request;
    private readonly LocalAccountSnapshot _account;
    private readonly LocalDungeonState? _run;

    public LocalRepairToolCatalog(ILocalCommerceCatalog catalog,LocalEquipmentRepairCommand request,
        LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,LocalDungeonSettlementState? settlement)
    {
        if(!LocalPotionRules.CanUse(account,run,recovery,settlement))
            throw new InvalidDataException("Repair tools require a living character in town or an active dungeon");
        if(run is {Phase:LocalDungeonPhase.Ready})
        {
            if(run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y)))
                throw new InvalidDataException("Repair tool requires a loaded dungeon room");
            _run=run;
        }
        _catalog=catalog;
        _request=request;
        _account=account;
    }

    internal LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentRepairCommand request,out LocalRepairToolSource? source)
    {
        if(request!=_request || account.OwnerGuid!=_account.OwnerGuid || account.Epoch!=_account.Epoch
            || account.Selected!.Id!=_account.Selected!.Id || account.Selected.Revision!=_account.Selected.Revision)
            throw new InvalidDataException("Repair tool request or character changed");
        var item=before.Items.SingleOrDefault(row=>row.Location==0 && row.Slot==request.Npc);
        uint dungeon=_run?.Definition?.Id??0;
        if(item is null || !LocalItemQuickSlots.OpenInventory(item,before)
            || item.Template.Kind!=LocalItemKind.Stackable
            || item.Template.TemplateId!=LocalEquipmentRepairRules.RepairTool
                && !(item.Template.TemplateId==LocalEquipmentRepairRules.LostLandTool && dungeon==LocalEquipmentRepairRules.LostLandDungeon)
            || !_catalog.IsRepairTool(item.Template))
            throw new InvalidDataException("Repair tool is missing or unavailable in this scene");
        source=new(item.InstanceId,item.Template.TemplateId,_run?.RunId??Guid.Empty,dungeon);
        return LocalAssetMutations.Consume(account,before,new LocalAssetDebit(item.InstanceId,1,item));
    }

    public LocalEquipmentRepairDefinition? FindRepair(uint template)=>_catalog.FindRepair(template);
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw Unavailable();
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw Unavailable();
    public uint SalePrice(uint template)=>throw Unavailable();
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw Unavailable();
    public void RequireNpc(LocalCharacter character,uint npc)=>throw Unavailable();
    private static InvalidDataException Unavailable()=>new("A repair tool cannot authorize a shop transaction");
}
