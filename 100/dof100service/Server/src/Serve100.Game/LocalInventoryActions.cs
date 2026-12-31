using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum LocalInventoryAction { PetBead,BrightUpgrade,Pattern,StoryBook,Transport,Open,DepositTitle,WithdrawTitle,CraftEpic,DaybreakExtra,RevelationExtra,RevelationRewardExtra }
public sealed record LocalInventoryActionCommand(LocalInventoryAction Action,ushort Sequence,ushort Source,
    byte List=0,ushort Target=0,ushort Material=0,ushort Extra=0,uint Template=0):SessionCommand;

public interface ILocalInventoryActionCatalog
{
    LocalEquipmentEnchantDefinition? PetBead(uint template);
    bool IsPet(LocalSpecialTemplate template);
    ILocalEmblemCatalog Emblems {get;}
    uint BrightUpgrade(uint emblem);
    LocalItemTemplate Item(uint template);
    ushort StoryQuest(uint source);
    /// <summary>道具带 [cargo transport stone] 标签时返回它的规则编号，否则为 null。</summary>
    int? StoneType(uint item);
    /// <summary>右键只打开变换窗口的道具，真正的消耗在窗口提交时处理。</summary>
    bool OpensConverter(uint item)=>false;
    /// <summary>当前城镇区域是否为赛丽亚房间（PVF 房间表口径）。</summary>
    bool IsSeriaRoom(ushort town,ushort area)=>false;
    LocalInventoryAction? DungeonTicket(uint item);
    bool Transportable(uint stone,LocalItemTemplate template);
    LocalTitleRule? TitleRule(int category,ushort cell);
    LocalItemTemplate TitleReward(uint item);
    bool TitleFits(LocalItemTemplate template,int category,ushort cell);
    (LocalEpicPieceRecipe Recipe,LocalItemTemplate Template) EpicRecipe(uint equipment);
}

public sealed partial record LocalGameplayProfile
{
    public ImmutableHashSet<ushort> StoryVolumes {get;init;}=[];
    public ImmutableDictionary<int,LocalItemAsset> StoredTitles {get;init;}=ImmutableDictionary<int,LocalItemAsset>.Empty;
}

public sealed record LocalInventoryActionPlan(LocalInventoryActionCommand Request,long Time,int Roll,
    ILocalInventoryActionCatalog Catalog,LocalCharacter Character,LocalAssetsSnapshot Assets,
    Guid Socketed=default,ushort ResultSlot=0,uint ResultItem=0,LocalEpicPieceRecipe? Epic=null,int Millisecond=0,ushort? ReturnedToBag=null);
public sealed record LocalTitleMove(ushort Slot,ushort? ReturnedToBag);
public sealed record LocalInventoryActionReplay(Guid Owner,long Epoch,ushort Actor,LocalInventoryActionCommand Request,
    long Revision,long AccountRevision,LocalTitleMove? TitleMove=null):IModuleState;

public sealed record LocalInventoryActionResult(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalInventoryActionReplay? Replay=null,ushort Slot=0,uint Item=0,ushort? ReturnedToBag=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Status=="Used"&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

public static class LocalInventoryActionRules
{
    public const uint Ticket=490706394,Converter=490021213;
    public static bool GunbladerBook(uint item)=>item is >=10303196 and <=10303198 or >=490008331 and <=490008333 or 490023497;
    public static bool Volume(uint item)=>item is >=10149044 and <=10149088 or >=10160467 and <=10160469 or >=10162995 and <=10162998 or 10317368;
    public static LocalInventoryActionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventoryActionCommand use,
        ILocalInventoryActionCatalog catalog,long time,int roll,int millisecond=0)
    {
        LocalAssetsRules.Validate(before,account);
        var actor=LocalEmblemRules.RequireTownCharacter(account,before,time,"Item use");
        var inventory=LocalItemRules.All(before);
        if(use.Action is LocalInventoryAction.DepositTitle or LocalInventoryAction.WithdrawTitle)
            return Title(account,before,use,catalog,time,actor);
        if(use.Action==LocalInventoryAction.CraftEpic)
        {
            var (recipe,output)=catalog.EpicRecipe(use.Template);
            LocalAssetDebit Soul(uint template,uint count)
            {
                var soul=inventory.SingleOrDefault(x=>x.Template.TemplateId==template&&LocalSharedMaterialRules.IsShared(x));
                if(soul is null||soul.Attributes.Locked||soul.Count<count||soul.Attributes.ExpiresAt<=time)
                    throw new InvalidDataException("Insufficient souls for epic recipe");
                return new(soul.InstanceId,count,soul);
            }
            var grant=LocalGiftBoxRules.Grant(output,1,DateTimeOffset.FromUnixTimeSeconds(time),checked((uint)roll));
            var made=LocalAssetsRules.PlanChange(account,before,[Soul(10099775,recipe.Legendary),Soul(10158124,recipe.Epic)],[grant],new(),preferQuickSlots:false);
            return new(use,time,roll,catalog,actor,made,ResultItem:output.TemplateId,Epic:recipe);
        }
        LocalItemAsset Bag(ushort slot)
        {
            var row=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
            if(row==null||!LocalItemQuickSlots.OpenInventory(row,before)||row.Attributes.Locked||row.Count==0
                ||row.Attributes.ExpiresAt is {} date&&date<=time||row.Template.ResourceExpiration is {} limit&&limit<=time)
                throw new InvalidDataException("Missing, locked or expired item");
            return row;
        }
        var source=Bag(use.Source);
        uint id=source.Template.TemplateId;
        if(use.Action==LocalInventoryAction.StoryBook&&(!Volume(id)||source.Count!=1||use.List!=0||use.Material!=0||use.Extra!=0))
            throw new InvalidDataException("Wrong story book source");
        if(source.Template.Kind!=LocalItemKind.Stackable||use.Template!=0&&id!=use.Template
            ||actor.Level<source.Template.MinimumLevel||actor.Job>15||(source.Template.UsableJobs&(1<<actor.Job))==0)
            throw new InvalidDataException("Wrong consumable or character");
        var debits=new List<LocalAssetDebit>{new(source.InstanceId,1,source)};
        if(use.Action==LocalInventoryAction.PetBead)
        {
            var rule=catalog.PetBead(id)??throw new InvalidDataException("Not a creature bead");
            var state=actor.Gameplay.SpecialAssets;
            var pet=state.Items.SingleOrDefault(x=>x.Location==use.List&&x.Slot==use.Target);
            if(!(use.List==7&&use.Target<160||use.List==3&&use.Target==26)
                ||pet?.Pet is null||pet.Attributes.Locked||pet.Attributes.ExpiresAt is {} expires&&expires<=time
                ||pet.Template.ResourceExpiration is {} end&&end<=time||!catalog.IsPet(pet.Template)
                ||rule.BeadTemplateId!=id||rule.ResourceHash!=source.Template.ResourceHash
                ||!rule.EquipmentTypes.Contains("[creature]")||!rule.UpgradeLevels.Contains(source.Attributes.EnchantUpgradeCount)
                ||actor.Level<rule.MinimumLevel||actor.Level>rule.MaximumLevel
                ||pet.Template.MinimumLevel<rule.MinimumItemLevel||pet.Template.MinimumLevel>rule.MaximumItemLevel
                ||!rule.LimitedTemplateIds.IsEmpty&&!rule.LimitedTemplateIds.Contains(pet.Template.TemplateId)
                ||!rule.TargetTemplateIds.IsEmpty&&!rule.TargetTemplateIds.Contains(pet.Template.TemplateId))
                throw new InvalidDataException("Creature or bead is ineligible");
            var bytes=pet.Core153.ToArray();
            if(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(14))==rule.CardTemplateId&&bytes[18]==source.Attributes.EnchantUpgradeCount)
                throw new InvalidDataException("Pet already has this enchantment");
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14),rule.CardTemplateId);
            bytes[18]=source.Attributes.EnchantUpgradeCount;
            var updated=pet with {Core153=bytes.ToImmutableArray(),Attributes=pet.Attributes with
                {Enchantment=rule.CardTemplateId,EnchantUpgradeCount=source.Attributes.EnchantUpgradeCount}};
            foreach(var cost in rule.Materials)
            {
                uint left=cost.Value;
                foreach(var material in inventory.Where(x=>x.Location==0&&x.Template.TemplateId==cost.Key&&x.InstanceId!=source.InstanceId
                    &&x.Template.Kind==LocalItemKind.Stackable&&!x.Attributes.Locked&&LocalItemQuickSlots.OpenInventory(x,before)
                    &&(x.Attributes.ExpiresAt is null||x.Attributes.ExpiresAt>time)).OrderBy(x=>x.Slot))
                {
                    uint amount=Math.Min(material.Count,left);
                    debits.Add(new(material.InstanceId,amount,material));
                    left-=amount;if(left==0)break;
                }
                if(left!=0)throw new InvalidDataException("Missing pet enchant materials");
            }
            var next=actor with {Gameplay=actor.Gameplay with {SpecialAssets=state with {Items=state.Items.Replace(pet,updated)}}};
            return new(use,time,roll,catalog,next,LocalAssetsRules.Consume(account,before,[..debits]));
        }
        var frozen=catalog.Item(id);
        if(frozen.ResourceHash!=source.Template.ResourceHash||actor.Level<frozen.MinimumLevel)throw new InvalidDataException("Item definition changed");
        switch(use.Action)
        {
            case LocalInventoryAction.DaybreakExtra when source.Count==1&&use.Template==id&&use.List==0&&catalog.DungeonTicket(id)==use.Action:
            {
                var now=DateTimeOffset.FromUnixTimeSeconds(time).AddMilliseconds(millisecond);
                var credit=LocalHarlemDaily.DaybreakCredit(before,source,now);
                return new(use,time,roll,catalog,actor,LocalAssetMutations.PlanChange(account,before,[..debits],[],new(),credit,actor),Millisecond:millisecond);
            }
            case LocalInventoryAction.RevelationExtra or LocalInventoryAction.RevelationRewardExtra
                when source.Count==1&&use.Template==id&&use.List==0&&catalog.DungeonTicket(id)==use.Action:
            {
                var period=LocalOculusEntryRules.Periods(DateTimeOffset.FromUnixTimeSeconds(time));
                if(LocalRevelationUsage.Read(before.Receipts.Keys,period).Daily<=0)
                    throw new InvalidDataException("No spent Revelation entry today");
                // 账号周入场、周奖在扣券的 SQLite 写事务中复核，不能从单角色背包推断。
                var credit=LocalRevelationUsage.Credit(source,period,use.Action==LocalInventoryAction.RevelationRewardExtra);
                return new(use,time,roll,catalog,actor,LocalAssetMutations.PlanChange(account,before,[..debits],[],new(),credit,actor));
            }
            case LocalInventoryAction.Open when GunbladerBook(id)&&use.Template==id&&use.List==0&&source.Count==1:
            case LocalInventoryAction.Open when id is Ticket or Converter||catalog.OpensConverter(id)||catalog.StoneType(id) is not null&&catalog.IsSeriaRoom(actor.Town,actor.Area):
                return new(use,time,roll,catalog,actor,before);
            case LocalInventoryAction.BrightUpgrade when id==Ticket:
            {
                var gear=Bag(use.Target);var supply=Bag(use.Material);
                if(gear.Template.Kind!=LocalItemKind.Equipment||gear.Raw119.Length!=119||!LocalEmblemRules.IsEmblem(supply.Template)
                    ||supply.Template.ResourceHash!=catalog.Item(supply.Template.TemplateId).ResourceHash)
                    throw new InvalidDataException("Invalid bright emblem target");
                var sockets=catalog.Emblems.EquipmentSocketTypes(gear.Template.WornSlot);
                if(sockets.Length is <1 or >2||sockets.Length!=gear.Raw119[60]||use.Extra>=sockets.Length
                    ||catalog.Emblems.SocketEquipment(gear.Template.TemplateId) is not {} eq||eq.Hash!=gear.Template.ResourceHash
                    ||eq.WornSlot!=gear.Template.WornSlot)throw new InvalidDataException("Missing socket");
                var raw=gear.Raw119.ToArray();
                int offset=LocalEquipmentEmblemRules.FirstEmblemOffset+4*use.Extra;
                uint output=catalog.BrightUpgrade(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset)));
                if(output==0||output!=catalog.BrightUpgrade(supply.Template.TemplateId)
                    ||!LocalEmblemRules.Matches(sockets[use.Extra],catalog.Emblems.EmblemColor(output)))
                    throw new InvalidDataException("Bright emblem inputs do not match");
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(offset),output);
                debits.Add(new(supply.InstanceId,1,supply));
                var paid=LocalAssetsRules.Consume(account,before,[..debits]);
                var assets=paid with {Items=paid.Items.Replace(gear,gear with {Raw119=raw.ToImmutableArray()})};
                return new(use,time,roll,catalog,actor,assets,gear.InstanceId,use.Target,output);
            }
            case LocalInventoryAction.Pattern when id==Converter&&roll is >=0 and <3:
            {
                foreach(var group in new[]{use.Target,use.Material,use.Extra}.GroupBy(x=>x))
                {
                    var item=Bag(group.Key);
                    if(item.Template.TemplateId is <490021205 or >490021207||item.Count<group.Count()
                        ||catalog.Item(item.Template.TemplateId).ResourceHash!=item.Template.ResourceHash)
                        throw new InvalidDataException("Expected three Ozma patterns");
                    debits.Add(new(item.InstanceId,(uint)group.Count(),item));
                }
                var output=catalog.Item(490021205u+(uint)roll);
                var now=DateTimeOffset.FromUnixTimeSeconds(time);
                var paid=LocalAssetsRules.Consume(account,before,[..debits]);
                var assets=LocalAssetsRules.PlanChange(account,before,[..debits],[LocalGiftBoxRules.Grant(output,1,now)],new(),preferQuickSlots:false);
                var grant=LocalAssetMutations.Granted(paid,assets).Single(x=>x.TemplateId==output.TemplateId);
                return new(use,time,roll,catalog,actor,assets,ResultSlot:grant.Slot,ResultItem:output.TemplateId);
            }
            case LocalInventoryAction.StoryBook when Volume(id):
            {
                ushort chapter=catalog.StoryQuest(id);
                // C44 identifies its template. C507/139 identifies the chapter instead.
                if(chapter is 0 or >=30000||(use.Target==0?use.Template!=id:use.Target!=chapter||use.Template!=0)
                    ||LocalStoryBooks.Find(account,actor,chapter) is not null)
                    throw new InvalidDataException("Story is already unlocked or unavailable");
                var next=actor with {Gameplay=actor.Gameplay with {StoryVolumes=actor.Gameplay.StoryVolumes.Add(chapter)}};
                return new(use,time,roll,catalog,next,LocalAssetsRules.Consume(account,before,[..debits]));
            }
            case LocalInventoryAction.Transport when catalog.StoneType(id) is not null:
            {
                var gear=Bag(use.Target);
                if(!catalog.IsSeriaRoom(actor.Town,actor.Area)||gear.Slot is <9 or >64||gear.Count!=1||source.Count>ushort.MaxValue+1u
                    ||gear.Template.Kind==LocalItemKind.Stackable||gear.Template.ResourceExpiration!=null||gear.Template.RelativeLifetimeSeconds!=0
                    ||gear.Attributes is not {ExpiresAt:null,BanTransportStone:false,InheritedTransportRestriction:false,Amalgamation:0,FusionSource:null}
                    ||!catalog.Transportable(id,gear.Template))
                    throw new InvalidDataException("Equipment cannot be transported");
                int slot=Enumerable.Range(0,before.AccountCargoCapacity).FirstOrDefault(i=>!inventory.Any(x=>x.Location==12&&x.Slot==i),-1);
                if(slot<0)throw new InvalidDataException("Account vault is closed or full");
                var paid=LocalAssetsRules.Consume(account,before,[..debits]);
                var moved=gear with {Location=12,Slot=checked((ushort)slot)};
                var assets=LocalItemRules.WithItems(paid,LocalItemRules.All(paid).Select(x=>x.InstanceId==gear.InstanceId?moved:x));
                return new(use,time,roll,catalog,actor,assets,ResultSlot:moved.Slot,ResultItem:gear.Template.TemplateId);
            }
            default:throw new InvalidDataException("Consumable does not match its action");
        }
    }

    private static LocalInventoryActionPlan Title(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventoryActionCommand request,
        ILocalInventoryActionCatalog catalog,long time,LocalCharacter actor)
    {
        bool deposit=request.Action==LocalInventoryAction.DepositTitle;
        if(request.List is not (0 or 3)||request.Target>4||request.Material>255||request.Template is 0 or uint.MaxValue)
            throw new InvalidDataException("Unknown title page or source");
        int key=request.Target*256+request.Material;
        var shelf=actor.Gameplay.StoredTitles;
        var stored=shelf.GetValueOrDefault(key);
        var inventory=LocalItemRules.All(before);
        var rule=catalog.TitleRule(request.Target,request.Material);
        bool earned=rule!=null&&LocalTitleQuestRules.OnShelf(actor,rule);
        // 精灵版 FinishTitleAchievement / GameServer.TitleBook：完成格可以直接穿戴一次。
        // 奖励模板来自本版 QST 与格位的联合校验。已有同款实物时只允许移动原件。
        if(!deposit&&stored is null)
        {
            if(request.List!=3||!earned||rule is null||rule.Item!=request.Template||rule.Disabled||actor.Level<rule.MinimumLevel
                ||inventory.Any(x=>x.Template.TemplateId==rule.Item)||actor.Gameplay.ReservedAssets().Any(x=>x.Template.TemplateId==rule.Item))
                throw new InvalidDataException("No unclaimed title for this slot");
            var grant=LocalGiftBoxRules.Grant(catalog.TitleReward(rule.Item),1,DateTimeOffset.FromUnixTimeSeconds(time),50000);
            stored=new(Guid.Empty,grant.Template,1,0,grant.Template.FirstBagSlot,grant.Attributes,grant.Raw119,[]);
        }
        ushort EmptySlot(LocalItemAsset title)
        {
            int first=LocalItemRules.BagFirstSlot(title.Template),last=LocalItemRules.BagLastSlot(title,before);
            int empty=Enumerable.Range(first,last-first+1).FirstOrDefault(n=>!inventory.Any(x=>x.Location==0&&x.Slot==n),-1);
            if(empty<0)throw new InvalidDataException("No room for title");
            return (ushort)empty;
        }
        ushort slot=request.Source;
        if(request.List==3)
        {
            if(slot!=13)throw new InvalidDataException("Expected worn title slot");
        }
        else if(!deposit&&slot==ushort.MaxValue&&stored is not null)
            slot=EmptySlot(stored);
        var held=inventory.SingleOrDefault(x=>x.Location==request.List&&x.Slot==slot);
        static bool Valid(LocalItemAsset row)=>row.Template is {Kind:LocalItemKind.Equipment,WornSlot:13,WornSlotIsNative:true}
            &&row.Count==1&&!row.Attributes.Locked&&row.Raw119.Length==119;
        // 固定格不能收另一种称号，直接换戴时原件退到背包。活动格仍按原规则交换。
        bool returnWorn=!deposit&&request.List==3&&held!=null&&rule!=null;
        if((deposit?held:stored)?.Template.TemplateId!=request.Template
            ||held is not null&&(!Valid(held)||held.Template.TemplateId==stored?.Template.TemplateId
                ||!returnWorn&&!catalog.TitleFits(held.Template,request.Target,request.Material)
                ||held.Location==0&&!LocalItemQuickSlots.OpenInventory(held,before)||held.Attributes.ExpiresAt<=time)
            ||stored is not null&&(!Valid(stored)||!catalog.TitleFits(stored.Template,request.Target,request.Material)||request.List==3&&
                (stored.Attributes.ExpiresAt<=time||!LocalAssetsRules.WearerAllows(account,stored,13,time,true))))
            throw new InvalidDataException("Title is locked, expired, ineligible or no longer at the expected position");
        var items=inventory.ToList();
        if(held is not null)items.Remove(held);
        ushort? returned=null;
        if(returnWorn)
        {
            returned=EmptySlot(held!);
            items.Add(LocalBindingOnWearRules.Position(held!,3,0) with {Location=0,Slot=returned.Value});
            held=null;
        }
        if(stored is not null)
        {
            var moved=LocalBindingOnWearRules.Position(stored,0,request.List) with {Location=request.List,Slot=slot};
            if(!LocalItemRules.Position(moved,before)||request.List==0&&!LocalItemQuickSlots.OpenInventory(moved,before))
                throw new InvalidDataException("Invalid destination for title");
            items.Add(moved);
        }
        var titles=held is null?shelf.Remove(key):shelf.SetItem(key,held with {Location=0,Slot=held.Template.FirstBagSlot});
        var clone=actor.Gameplay.CloneTitle;
        if(clone is not null&&clone.Cell==key&&(held is null||clone.Visible(titles,time)==0))clone=null;
        var issued=actor.Gameplay.IssuedTitleQuests;
        if(earned)issued=(issued??ImmutableHashSet<uint>.Empty).Add(rule!.Quest);
        var character=actor with {Gameplay=actor.Gameplay with {StoredTitles=titles,CloneTitle=clone,IssuedTitleQuests=issued}};
        return new(request,time,0,catalog,character,LocalItemRules.WithItems(before,items),ResultSlot:slot,ResultItem:request.Template,ReturnedToBag:returned);
    }

    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventoryActionPlan plan)
    {
        var check=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Roll,plan.Millisecond);
        if(!LocalItemRules.SameAssets(check.Assets,plan.Assets)||check.Socketed!=plan.Socketed||check.Epic!=plan.Epic
            ||check.ResultItem!=plan.ResultItem||check.ResultSlot!=plan.ResultSlot||check.ReturnedToBag!=plan.ReturnedToBag
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=check.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Item action does not match its costs or output");
    }
}

public sealed class LocalInventoryActionExecutor(ILocalAssetsStore store,ILocalInventoryActionCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalInventoryActionCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string status,string? reason=null)=>new("LocalInventoryAction",new LocalInventoryActionResult(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("LeaseLost");
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town})return Reject("Rejected","Requires town");
        try
        {
            before=await store.ReadAssetsAsync(account,token);
            // 客户端双击会连发不同序号的相同 C404/C405。仅在上次移动已提交且两端版本都未变时回显原落点。
            bool title=request.Action is LocalInventoryAction.DepositTitle or LocalInventoryAction.WithdrawTitle;
            var prior=context.Snapshot.Get<LocalInventoryActionReplay>();
            var replay=new LocalInventoryActionReplay(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                title?request with {Sequence=0}:request,before.Revision,before.AccountRevision);
            if(title&&prior?.TitleMove is {} move&&replay==prior with {TitleMove=null})
                return new("LocalInventoryAction",new LocalInventoryActionResult("TitleReplayed",account,before,
                    Slot:move.Slot,Item:request.Template,ReturnedToBag:move.ReturnedToBag));
            if(replay==prior)return Reject("Replay");
            var now=DateTimeOffset.UtcNow;
            var plan=LocalInventoryActionRules.Plan(account,before,request,catalog,now.ToUnixTimeSeconds(),
                request.Action switch {LocalInventoryAction.Pattern=>RandomNumberGenerator.GetInt32(3),
                    LocalInventoryAction.CraftEpic=>RandomNumberGenerator.GetInt32(1,999999999),_=>0},now.Millisecond);
            if(request.Action==LocalInventoryAction.Open)return Reject("Opened");
            var write=await store.PrepareInventoryActionAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var assets=write.ProposedAssets;
                var success=new CommandEffect("LocalInventoryAction",new LocalInventoryActionResult("Used",write.ProposedAccount,assets,
                    Replay:replay with {Revision=assets.Revision,AccountRevision=assets.AccountRevision,
                        TitleMove=title?new(plan.ResultSlot,plan.ReturnedToBag):null},
                    Slot:plan.ResultSlot,Item:plan.ResultItem,ReturnedToBag:plan.ReturnedToBag));
                return new("LocalInventoryAction",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("PersistenceFailure")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("LeaseLost");}
        catch(LocalEntryPersistenceException ex){return Reject("PersistenceFailure",ex.Phase);}
        catch(Exception ex)when(ex is InvalidDataException or FileNotFoundException or OverflowException){return Reject("Rejected",ex.Message);}
    }
}
