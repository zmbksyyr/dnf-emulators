using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalUniqueAvatarActionPart(uint Id,string Hash,byte Kind,int Set,byte Slot);
public interface ILocalUniqueAvatarActionCatalog {LocalUniqueAvatarActionPart? Part(uint id);}
public sealed record LocalUniqueAvatarActionCommand(byte Action):SessionCommand;
public sealed record LocalUniqueAvatarActionState(Guid Owner,long Epoch,int Character,uint Town,ushort Area,byte Action,byte Kind,
    ImmutableArray<LocalSpecialAsset> Parts):IModuleState
{
    public bool Current(LocalAccountSnapshot account,long now)=>account.OwnerGuid==Owner&&account.Epoch==Epoch
        &&account.Phase==LocalEntryPhase.TownReady&&account.Selected is {} c&&c.Id==Character&&c.Town==Town&&c.Area==Area
        &&c.Gameplay.Progression.Hp>0&&Parts.Length==8&&Parts.All(p=>(p.Attributes.ExpiresAt is not {} end||end>now)
            &&(p.Template.ResourceExpiration is not {} expiry||expiry>now)&&c.Level>=p.Template.MinimumLevel
            &&(p.Template.UsableJobs&(1<<c.Job))!=0)
        &&Parts.All(p=>c.Gameplay.SpecialAssets.Items.Any(x=>LocalSpecialAssetsRules.Same(p,x)));
}
public sealed record LocalUniqueAvatarActionOutcome(LocalUniqueAvatarActionState? State,string? Reason=null,bool LeaseLost=false):IModuleOutcome
{
    public string Status=>State is null?"Rejected":"Applied";
    public ImmutableArray<IModuleState> StateChanges=>State is {} state?[state]:[];
}
public static class LocalUniqueAvatarActionRules
{
    public static LocalUniqueAvatarActionState Plan(LocalAccountSnapshot account,byte action,ILocalUniqueAvatarActionCatalog catalog,long now)
    {
        var c=account.Selected??throw new InvalidDataException("Unique avatar action requires a character");
        if(action is <1 or >4||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Unique avatar action requires a living ready town character");
        if(action is 1 or 4)return new(account.OwnerGuid,account.Epoch,c.Id,c.Town,c.Area,1,0,[]);
        var parts=ImmutableArray.CreateBuilder<LocalSpecialAsset>();LocalUniqueAvatarActionPart? set=null;
        for(byte slot=0;slot<8;slot++)
        {
            var row=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==slot)
                ??throw new InvalidDataException("Unique avatar action requires all eight worn parts");
            var part=catalog.Part(row.Template.TemplateId)??throw new InvalidDataException("Worn avatar has no supported effect resource");
            if(row.Template.Kind!=LocalSpecialItemKind.Avatar||row.InstanceId==Guid.Empty||row.Template.ResourceHash!=part.Hash||part.Slot!=slot
                ||part.Kind>31||row.Attributes.ExpiresAt is {} end&&end<=now||row.Template.ResourceExpiration is {} expiry&&expiry<=now
                ||c.Level<row.Template.MinimumLevel||(row.Template.UsableJobs&(1<<c.Job))==0
                ||set is not null&&(part.Kind!=set.Kind||part.Set!=set.Set))
                throw new InvalidDataException("Unique avatar effect parts, qualification or expiration differ");
            set=part;parts.Add(row);
        }
        return new(account.OwnerGuid,account.Epoch,c.Id,c.Town,c.Area,action==4?(byte)1:action,set!.Kind,parts.ToImmutable());
    }
}
public sealed class LocalUniqueAvatarActionExecutor(ILocalAssetsStore store,ILocalUniqueAvatarActionCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalUniqueAvatarActionCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,bool lost=false)=>new("LocalUniqueAvatarAction",new LocalUniqueAvatarActionOutcome(null,reason,lost));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Unique avatar owner is retired",true);
        try
        {
            LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            // Pure read verifies the durable owner/revisions; cosmetic actions never save or debit assets.
            var assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            var state=LocalUniqueAvatarActionRules.Plan(account,request.Action,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))());
            return new("LocalUniqueAvatarAction",new LocalUniqueAvatarActionOutcome(state));
        }
        catch(LocalEntryLeaseException){return Reject("Unique avatar owner is retired",true);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
    }
}
