using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalTagItemKind:byte { RosterImage,BattlePassExperience,Creation,AccountCargo,TownEffect,OculusTime,PetSeal }
/// <summary>PVF [action type] 里的一种直接生效道具。A、B 为标签后的参数。</summary>
public sealed record LocalTagItem(LocalTagItemKind Kind,int A=0,int B=0)
{
    /// <summary>[action usable dungeon]，只有副本道具填写。</summary>
    public string Dungeons {get;init;}="";
}
public interface ILocalTagItemCatalog
{
    LocalTagItem? Get(uint item);
    /// <summary>能装下这只宠物（蛋或孵化、进化后）的宠物胶囊，没有时为 0。</summary>
    uint Capsule(uint pet)=>0;
}
/// <summary>用宠物封印胶囊把宠物栏里的宠物变成可交易的宠物胶囊。</summary>
public sealed record LocalPetSealCommand(ushort Slot,ushort Pet):SessionCommand;

public sealed record LocalRosterImage(byte Group,ushort Number);
/// <summary>选角界面背景。基础组 0–5 所有账号自带，其余要用背景券学习。</summary>
public sealed record LocalRosterImages(byte Group,ushort Number,ImmutableArray<LocalRosterImage> Owned)
{
    public const string Domain="s9a1_roster_image";
    public static LocalRosterImages Empty {get;}=new(0,0,[]);
    public static LocalRosterImages Parse(string? text)=>text is null?Empty:JsonSerializer.Deserialize<LocalRosterImages>(text)
        ??throw new InvalidDataException("Invalid roster background document");
    public bool Selectable(byte group,ushort number)=>group==0&&number<=5||Owned.Contains(new(group,number));
}

public sealed record LocalTagItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,ImmutableArray<LocalDocumentChange> Documents,Guid SealedPet=default);
public interface ILocalTagItemStore:ILocalAssetsStore,ILocalDocumentStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareTagItemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTagItemPlan plan,CancellationToken token);
}

public sealed record LocalTagItemCommand(ushort Slot,uint Item):SessionCommand;
/// <summary>选角界面读取（两项为空）或选择背景。</summary>
public sealed record LocalRosterImageCommand(byte? Group=null,ushort Number=0):SessionCommand;
public sealed record LocalTagItemOutcome(LocalTagItemKind Kind,string? Reason=null,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null,LocalRosterImages? Images=null):IModuleOutcome
{
    public LocalOculusState? Oculus {get;init;}
    public string Status=>Assets is not null||Images is not null?"Applied":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Account is null||Assets is null?[]:Oculus is null?[Account,Assets]:[Account,Assets,Oculus];
}

public static class LocalTagItemRules
{
    // [book of genesis add piece of creation] 发放的道具：创造之痕。
    public const uint Creation=490022976;
    public const uint SealCapsule=2683241;

    public static LocalTagItemPlan Seal(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalItemAsset source,ushort slot,
        ILocalTagItemCatalog catalog,ILocalItemTemplates templates,DateTimeOffset now)
    {
        var character=account.Selected!;
        var state=character.Gameplay.SpecialAssets;
        var pet=state.Items.SingleOrDefault(x=>x.Location==7&&x.Slot==slot&&x.Pet is not null)
            ??throw LocalUseItemRules.Refuse("请选择宠物栏里的宠物，道具已保留。");
        if(pet.Attributes.Locked)throw LocalUseItemRules.Refuse("宠物已锁定，请先解锁，道具已保留。");
        uint capsule=catalog.Capsule(pet.Template.TemplateId);
        if(capsule==0||pet.Attributes.ExpiresAt is not null)
            throw LocalUseItemRules.Refuse("这只宠物不能封印，道具已保留。");
        var template=templates.Get(capsule)??throw new InvalidDataException("宠物胶囊资源缺失。");
        var next=character with {Revision=checked(character.Revision+1),
            Gameplay=character.Gameplay with {SpecialAssets=state with {Items=state.Items.Remove(pet)}}};
        return new(next,LocalAssetMutations.PlanChange(account,assets,[new(source.InstanceId,1,source)],
            [LocalGiftBoxRules.Grant(template,1,now)],new()),[],pet.InstanceId);
    }

    public static LocalTagItemPlan Plan(LocalTagItem effect,LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalItemAsset source,
        string? images,LocalBattlePassDefinition? pass,LocalAccountCargoDefinition? cargo,ILocalItemTemplates templates,DateTimeOffset now)
    {
        var character=account.Selected! with {Revision=checked(account.Selected!.Revision+1)};
        LocalAssetDebit[] spent=[new(source.InstanceId,1,source)];
        LocalAssetsSnapshot Consume()=>LocalAssetMutations.PlanChange(account,assets,[..spent],[],new());
        switch(effect.Kind)
        {
            case LocalTagItemKind.RosterImage:
                var owned=LocalRosterImages.Parse(images);
                var image=new LocalRosterImage((byte)effect.A,(ushort)effect.B);
                if(owned.Selectable(image.Group,image.Number))throw LocalUseItemRules.Refuse("已经拥有这张背景画面，道具已保留。");
                return new(character,Consume(),[new(true,LocalRosterImages.Domain,images,
                    JsonSerializer.Serialize(owned with {Owned=owned.Owned.Add(image)}))]);
            case LocalTagItemKind.BattlePassExperience:
                if(pass is null||!pass.Schedule.Active(now))throw LocalUseItemRules.Refuse("阿拉德探险记尚未开放，道具已保留。");
                if(assets.Premium.BattlePass.Level>=100)throw LocalUseItemRules.Refuse("阿拉德探险记已达到最高等级，道具已保留。");
                return new(character,Consume() with {Premium=assets.Premium with
                    {BattlePass=LocalBattlePassMissionRules.AddExperience(assets.Premium.BattlePass,pass,effect.A)}},[]);
            case LocalTagItemKind.Creation:
                var piece=templates.Get(Creation)??throw new InvalidDataException("Creation material template is unavailable");
                return new(character,LocalAssetMutations.PlanChange(account,assets,[..spent],[LocalGiftBoxRules.Grant(piece,(uint)effect.A,now)],new()),[]);
            case LocalTagItemKind.AccountCargo:
                if(assets.AccountCargoCapacity==0)throw LocalUseItemRules.Refuse("请先开通帐号金库，道具已保留。");
                var stage=cargo?.Stages.SingleOrDefault(s=>s.Previous==assets.AccountCargoCapacity)
                    ??throw LocalUseItemRules.Refuse("帐号金库已达到最高等级，道具已保留。");
                return new(character,Consume() with {AccountCargoCapacity=stage.Capacity},[]);
            case LocalTagItemKind.TownEffect:return new(character,Consume(),[]);
            default:throw new InvalidDataException("Unknown tag item");
        }
    }
}

public sealed class LocalTagItemExecutor(ILocalTagItemStore store,ILocalTagItemCatalog catalog,Func<LocalBattlePassDefinition?> pass,
    Func<LocalAccountCargoDefinition?> cargo,ILocalItemTemplates templates,ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(command is LocalRosterImageCommand choose)return await Images(choose,account,context.SessionId,token);
        if(command is LocalPetSealCommand seal)return await Seal(seal,account,context,token);
        if(command is not LocalTagItemCommand use)return await inner.ExecuteAsync(command,context,token);
        var effect=catalog.Get(use.Item)??throw new InvalidDataException("Tag item was routed without its definition");
        CommandEffect Fail(string? reason)=>new("LocalTagItem",new LocalTagItemOutcome(effect.Kind,reason));
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        try
        {
            if(effect.Kind==LocalTagItemKind.OculusTime)return await OculusTime(use,effect,account,context,token);
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再使用，道具已保留。");
            var now=_time.GetUtcNow();
            var assets=await store.ReadAssetsAsync(account,token);
            var source=LocalUseItemRules.Source(assets,use.Slot,use.Item,now.ToUnixTimeMilliseconds());
            if(character.Level<source.Template.MinimumLevel)return Fail($"需要达到 {source.Template.MinimumLevel} 级才能使用。");
            string? images=effect.Kind==LocalTagItemKind.RosterImage?await store.ReadDocumentAsync(account,true,LocalRosterImages.Domain,token):null;
            var plan=LocalTagItemRules.Plan(effect,account,assets,source,images,pass(),cargo(),templates,now);
            var write=await store.PrepareTagItemAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                return new("LocalTagItem",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalTagItem",new LocalTagItemOutcome(effect.Kind,Account:write.ProposedAccount,Assets:write.ProposedAssets)),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }

    private async ValueTask<CommandEffect> Seal(LocalPetSealCommand request,LocalAccountSnapshot? account,CommandContext context,CancellationToken token)
    {
        static CommandEffect Fail(string? reason)=>new("LocalPetSeal",new LocalTagItemOutcome(LocalTagItemKind.PetSeal,reason));
        if(account?.Selected is null||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        try
        {
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再使用，道具已保留。");
            var now=_time.GetUtcNow();
            var assets=await store.ReadAssetsAsync(account,token);
            var source=LocalUseItemRules.Source(assets,request.Slot,LocalTagItemRules.SealCapsule,now.ToUnixTimeMilliseconds());
            var plan=LocalTagItemRules.Seal(account,assets,source,request.Pet,catalog,templates,now);
            var write=await store.PrepareTagItemAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                return new("LocalPetSeal",Prepared:new LocalDungeonPreparedEffect(write,new("LocalPetSeal",
                    new LocalTagItemOutcome(LocalTagItemKind.PetSeal,Account:write.ProposedAccount,Assets:write.ProposedAssets)),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }

    // 神秘的结晶粉末：洞察之眼战斗中使用，每个角色每天一次。
    private async ValueTask<CommandEffect> OculusTime(LocalTagItemCommand use,LocalTagItem effect,LocalAccountSnapshot account,
        CommandContext context,CancellationToken token)
    {
        var party=context.Snapshot.Get<LocalOculusState>();
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(party is not {Phase:LocalOculusPhase.Running}||run?.Current(account)!=true||run.RunId!=party.PartyId||run.DungeonCleared
            ||!effect.Dungeons.Split(' ').Contains(run.Definition?.Id.ToString()))
            throw LocalUseItemRules.Refuse("只能在洞察之眼：复活圣殿战斗中使用，道具已保留。");
        var now=_time.GetUtcNow();
        var assets=await store.ReadAssetsAsync(account,token);
        var source=LocalUseItemRules.Source(assets,use.Slot,use.Item,now.ToUnixTimeMilliseconds());
        string key=$"{LocalOculusRitualRules.ItemPrefix}{LocalOculusEntryRules.Periods(now).Day}:{use.Item}";
        if(assets.Receipts.ContainsKey(key))throw LocalUseItemRules.Refuse("该道具今天已经使用过了，道具已保留。");
        var next=LocalOculusRitualRules.UseItem(party,use.Item,key,effect.A,_time.GetTimestamp());
        var character=account.Selected! with {Revision=checked(account.Selected!.Revision+1)};
        var planned=LocalAssetMutations.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),
            new LocalRewardReceipt(key,LocalOculusRitualRules.ItemInput(run.RunId,use.Item,effect.A),"used"));
        var write=await store.PrepareTagItemAsync(account,assets,new(character,planned,[]),token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,character,planned);
            return new("LocalTagItem",Prepared:new LocalDungeonPreparedEffect(write,
                new("LocalTagItem",new LocalTagItemOutcome(effect.Kind,Account:write.ProposedAccount,Assets:write.ProposedAssets){Oculus=next}),
                new("LocalTagItem",new LocalTagItemOutcome(effect.Kind))));
        }
        catch{write.Dispose();throw;}
    }

    private async ValueTask<CommandEffect> Images(LocalRosterImageCommand request,LocalAccountSnapshot? account,Guid session,CancellationToken token)
    {
        static CommandEffect Reply(LocalRosterImages? images,string? reason=null)
            =>new("LocalRosterImage",new LocalTagItemOutcome(LocalTagItemKind.RosterImage,reason,Images:images));
        if(account is null||!LocalEntryRules.Owns(account,session))return Reply(null,"Lease");
        try
        {
            string? saved=await store.ReadDocumentAsync(account,true,LocalRosterImages.Domain,token);
            var images=LocalRosterImages.Parse(saved);
            if(request.Group is {} group&&account.Selected is null&&images.Selectable(group,request.Number)
                &&(images.Group,images.Number)!=(group,request.Number))
            {
                images=images with {Group=group,Number=request.Number};
                await store.SaveDocumentAsync(account,new(true,LocalRosterImages.Domain,saved,JsonSerializer.Serialize(images)),token);
            }
            return Reply(images);
        }
        catch(LocalEntryLeaseException){return Reply(null,"Lease");}
        catch(LocalEntryPersistenceException ex){return Reply(null,ex.Phase);}
        catch(InvalidDataException ex){return Reply(null,ex.Message);}
    }
}
