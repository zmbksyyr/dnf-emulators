using System.Collections.Immutable;
namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public bool AuraSkinUnlocked {get;init;}
    public bool PetSkinUnlocked {get;init;}
}
public interface ILocalAuraSkinCatalog
{
    LocalItemTemplate? Source {get;}
    LocalAuraSkinCoupon? AuraSource(uint id)=>null;
    LocalItemTemplate? PetSource(uint id)=>null;
}
public sealed record LocalAuraSkinCoupon(LocalItemTemplate Template,bool AllowRoom);
public sealed record LocalAuraSkinCommand(ushort Sequence,ushort Source,ushort Target,uint Action=0):SessionCommand;
public sealed record LocalAuraSkinPlan(LocalAuraSkinCommand Request,long UsedAt,LocalCharacter Character,LocalAssetsSnapshot Assets,
    ILocalAuraSkinCatalog Catalog,ILocalTownRoutes? Towns);
public enum LocalAuraSkinStatus {Used,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalAuraSkinOutcome(LocalAuraSkinStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAuraSkinStatus.Used&&Assets is not null?[Account,Assets]:[];
}
public static class LocalAuraSkinRules
{
    public const uint Ticket=490700411;
    public const uint AuraAction=127,PetAction=230;
    public const string MissingTicketReason="Skin unlock ticket is absent";
    public static bool IsPetTicket(uint id)=>id is 490020769 or 490022060 or 490703887;
    public static LocalAuraSkinPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraSkinCommand request,
        ILocalAuraSkinCatalog catalog,long now,ILocalTownRoutes? towns=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected!;
        if(account.Phase!=LocalEntryPhase.TownReady||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0
            ||request.Target is not (11 or 33)||(request.Target==11?character.Gameplay.AuraSkinUnlocked:character.Gameplay.PetSkinUnlocked))
            throw new InvalidDataException("Skin unlock requires a living ready town character and a closed target slot");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Source)
            ??throw new InvalidDataException(MissingTicketReason);
        // C857 的光环按钮只找材料。C507 的右键动作只能扣对应的消耗券。
        var id=source.Template.TemplateId;
        var template=(request.Target,request.Action) switch
        {
            (11,0) when id==Ticket&&catalog.Source is {FirstBagSlot:121,LastBagSlot:176} material=>material,
            (11,AuraAction) when catalog.AuraSource(id) is {} coupon&&towns is not null
                &&towns.AllowsPosition(character,LocalTownRules.Point(character))
                &&(coupon.AllowRoom||!towns.IsRoom(character.Town,character.Area))=>coupon.Template,
            (33,0 or PetAction) when IsPetTicket(id)=>catalog.PetSource(id),
            _=>null
        }??throw new InvalidDataException("Skin unlock source, action or location is unavailable");
        if(template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||!LocalItemQuickSlots.OpenInventory(source,before)
            ||source.InstanceId==Guid.Empty||source.Count<1||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
            ||source.Attributes.ExpiresAt is {} end&&end<=now||template.ResourceExpiration is {} deadline&&deadline<=now
            ||character.Level<template.MinimumLevel||character.Job>15||(template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Aura skin ticket identity, resource or qualification changed");
        var changed=character with {Gameplay=request.Target==11?character.Gameplay with {AuraSkinUnlocked=true}:character.Gameplay with {PetSkinUnlocked=true}};
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:changed);
        return new(request,now,changed,next,catalog,towns);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraSkinPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.Towns);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalItemRules.SameProfile(expected.Character.Gameplay,plan.Character.Gameplay)
            ||!LocalAssetsRules.SameAccountFacts(account,account with {Selected=plan.Character with {Gameplay=account.Selected!.Gameplay},Characters=account.Characters.Select(c=>c.Id==plan.Character.Id?plan.Character with {Gameplay=account.Selected!.Gameplay}:c).ToImmutableArray()}))
            throw new InvalidDataException("Aura skin unlock must debit exactly one qualified ticket and retain every unrelated fact");
    }
}
public sealed class LocalAuraSkinExecutor(ILocalAssetsStore store,ILocalAuraSkinCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null,ILocalTownRoutes? towns=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAuraSkinCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAuraSkinStatus status,string? reason=null)=>new("LocalAuraSkin",new LocalAuraSkinOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAuraSkinStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalAuraSkinStatus.Rejected,"Aura skin unlock requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var plan=LocalAuraSkinRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),towns);
            var write=await store.PrepareAuraSkinAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var success=new CommandEffect("LocalAuraSkin",new LocalAuraSkinOutcome(LocalAuraSkinStatus.Used,write.ProposedAccount,write.ProposedAssets));
                return new("LocalAuraSkin",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAuraSkinStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAuraSkinStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAuraSkinStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAuraSkinStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAuraSkinStatus.Rejected,"Aura skin values exceed supported bounds");}
    }
}
