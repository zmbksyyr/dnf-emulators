using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalCollectBoxAction { Restore,Select,Insert,Remove,Extend }
public sealed record LocalCollectBoxCommand(LocalCollectBoxAction Action,byte Group=0,ushort Slot=0,uint Item=0):SessionCommand;
public sealed record LocalCollectBoxBonus(int Stats=0,int Attack=0,int Independent=0,int Element=0,int Resist=0,int Fame=0);
public sealed record LocalCollectBoxCell(byte Group,uint Item,LocalCollectBoxBonus Bonus);
public sealed record LocalCollectBoxBook(byte Selected,ImmutableArray<LocalItemAsset> Personal,ImmutableArray<LocalItemAsset> Shared);
public sealed record LocalCollectBoxLoad(LocalCollectBoxBook Book,string? PersonalVersion,string? SharedVersion);
public sealed record LocalCollectBoxPlan(LocalCollectBoxLoad Before,LocalCollectBoxBook After,LocalAssetsSnapshot Next);
public interface ILocalCollectBoxStore
{
    Task<(LocalCollectBoxLoad Saved,LocalAssetsSnapshot? Assets)?> ReadCollectBoxAsync(LocalAccountSnapshot account,bool assets,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareCollectBoxAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCollectBoxPlan plan,CancellationToken token);
}
public sealed record LocalCollectBoxState(Guid Owner,long Epoch,ushort Character,byte Selected,
    ImmutableDictionary<byte,ImmutableArray<uint>> Pages,LocalCollectBoxBonus Bonus):IModuleState
{
    public int FameFor(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&account.Selected?.Id==Character?Bonus.Fame:0;
}
public sealed record LocalCollectBoxOutcome(string Status,string? Reason=null,LocalCollectBoxState? State=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>State is null?[]:Account is not null&&Assets is not null?[Account,Assets,State]:[State];
}

public sealed class LocalCollectBoxRules
{
    // 本版进城实际下发 1..11，最后是已选中的仲夏页；没有典藏后加的第 12 页。
    public const byte Last=11;
    public static bool Shared(byte group)=>group is 10 or 11;
    private readonly ImmutableArray<LocalCollectBoxCell> _cells;
    private readonly ImmutableDictionary<uint,LocalCollectBoxCell> _items;
    public LocalCollectBoxRules(IEnumerable<LocalCollectBoxCell> cells)
    {
        _cells=cells.ToImmutableArray();
        if(!_cells.Select(c=>c.Group).Distinct().Order().Select(g=>(int)g).SequenceEqual(Enumerable.Range(1,Last))
            ||_cells.Select(x=>x.Item).Distinct().Count()!=_cells.Length)
            throw new InvalidDataException("Invalid collection layout");
        _items=_cells.ToImmutableDictionary(c=>c.Item);
    }

    private static bool Eligible(LocalItemAsset row)=>row.Template.Kind==LocalItemKind.Stackable
        &&row.Location==0&&row.Count>0&&!row.Attributes.PinnedForSort&&row.Attributes.ExpiresAt is null
        &&LocalItemRules.OrdinaryNew(row);

    public LocalCollectBoxState View(LocalAccountSnapshot account,LocalCollectBoxBook book)
    {
        var owned=new HashSet<uint>();
        if(book.Selected is 0 or >Last||book.Personal.IsDefault||book.Shared.IsDefault)
            throw new InvalidDataException("Invalid saved collection page");
        foreach(bool shared in new[]{false,true})
        foreach(var row in shared?book.Shared:book.Personal)
            if(row is not {Count:1,Template:not null,Attributes:not null}||!Eligible(row)
                ||!_items.TryGetValue(row.Template.TemplateId,out var cell)||Shared(cell.Group)!=shared||!owned.Add(cell.Item))
                throw new InvalidDataException("Invalid saved collection item");
        var pages=_cells.GroupBy(x=>x.Group).ToImmutableDictionary(g=>g.Key,g=>g.Where(x=>owned.Contains(x.Item)).Select(x=>x.Item).ToImmutableArray());
        var bonuses=pages[book.Selected].Select(id=>_items[id].Bonus).ToArray();
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,book.Selected,pages,
            new(bonuses.Sum(b=>b.Stats),bonuses.Sum(b=>b.Attack),bonuses.Sum(b=>b.Independent),
                bonuses.Sum(b=>b.Element),bonuses.Sum(b=>b.Resist),bonuses.Sum(b=>b.Fame)));
    }

    public LocalCollectBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCollectBoxLoad saved,LocalCollectBoxCommand command)
    {
        var book=saved.Book;
        if(command.Group is 0 or >Last)throw new InvalidDataException("请选择有效的收集箱主题。");
        if(command.Action==LocalCollectBoxAction.Select)return new(saved,book with {Selected=command.Group},before);
        if(command.Action==LocalCollectBoxAction.Extend)throw new InvalidDataException("收集箱已长期生效，无需延期。");
        if(book.Selected!=command.Group||!_items.TryGetValue(command.Item,out var cell)||cell.Group!=command.Group)
            throw new InvalidDataException("请先选择与宝珠或卡片对应的收集箱主题。");
        bool shared=Shared(book.Selected);
        var rows=shared?book.Shared:book.Personal;
        var current=rows.SingleOrDefault(x=>x.Template.TemplateId==command.Item);
        LocalAssetsSnapshot next;
        if(command.Action==LocalCollectBoxAction.Insert)
        {
            if(current is not null)throw new InvalidDataException("该物品已登记。");
            var source=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==command.Slot);
            if(source is null||source.Template.TemplateId!=command.Item||!Eligible(source)
                ||!LocalItemQuickSlots.OpenInventory(source,before))
                throw new InvalidDataException("请检查背包物品和锁定状态。");
            next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new());
            // 保留原模板、绑定与核心；取回按原样合并或由库存事务分配新实例。
            rows=rows.Add(source with {Count=1});
        }
        else if(command.Action==LocalCollectBoxAction.Remove&&current is not null)
        {
            next=LocalAssetMutations.PlanChange(account,before,[],
                [new(current.Template,1,current.Attributes,current.Raw119,current.Detail)],new(),preferQuickSlots:false);
            rows=rows.Remove(current);
        }
        else throw new InvalidDataException("收集箱中没有该物品。");
        return new(saved,shared?book with {Shared=rows}:book with {Personal=rows},next);
    }
}

public sealed class LocalCollectBoxExecutor(ILocalCollectBoxStore store,Lazy<LocalCollectBoxRules> rules,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCollectBoxCommand request)return await inner.ExecuteAsync(command,context,token);
        LocalCollectBoxState? view=null;
        CommandEffect Fail(string reason)=>new("LocalCollectBox",new LocalCollectBoxOutcome("Rejected",reason,view));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:not null}||!LocalEntryRules.Owns(account,context.SessionId)
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail("请回到城镇操作收集箱。");
        try
        {
            bool restore=request.Action==LocalCollectBoxAction.Restore;
            if(await store.ReadCollectBoxAsync(account,!restore,token) is not {} data)return Fail("当前存档不支持收集箱。");
            view=rules.Value.View(account,data.Saved.Book);
            if(restore)return new("LocalCollectBox",new LocalCollectBoxOutcome("Restored",State:view));
            var before=data.Assets!;
            var plan=rules.Value.Plan(account,before,data.Saved,request);
            var updated=rules.Value.View(account,plan.After);
            var write=await store.PrepareCollectBoxAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected,plan.Next);
                var outcome=new LocalCollectBoxOutcome("Applied",State:updated,Account:write.ProposedAccount,Assets:write.ProposedAssets);
                return new("LocalCollectBox",Prepared:new Prepared(write,outcome,Fail("保存失败，物品未移动。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return new("LocalCollectBox",new LocalCollectBoxOutcome("Lease"));}
        catch(LocalEntryPersistenceException){return Fail("保存失败，物品未移动。");}
        catch(InvalidDataException ex){return Fail(ex.Message==LocalAssetMutations.DestinationFullReason?"请在背包对应栏位留出空间。":ex.Message);}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalCollectBoxOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalCollectBox",outcome);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
