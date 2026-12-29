using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalDisguiseForm(byte Kind,uint Template,int Seconds);
public sealed record LocalDisguiseDefinition(LocalItemTemplate Source,ImmutableArray<LocalDisguiseForm> Forms);
public interface ILocalDisguiseCatalog
{
    LocalDisguiseDefinition? Definition {get;}
    LocalDisguiseDefinition? Find(uint item)=>item==LocalDisguiseRules.Book?Definition:null;
}
public sealed record LocalDisguiseUseCommand(LocalPotionUseCommand Request):SessionCommand;
public sealed record LocalDisguiseApplyCommand(ushort Sequence,byte Kind,uint Form,uint Source):SessionCommand;
public sealed record LocalDisguiseCancelCommand(ushort Sequence):SessionCommand;
public enum LocalDisguiseStatus {Used,Applied,Cancelled,Replay,Rejected,LeaseLost,PersistenceFailure}
// Native timers, movement appendages and random selection remain client-owned.
// This bounded per-session receipt authorizes only the follow-up to one committed source debit.
public sealed record LocalDisguiseState(Guid Owner,long Epoch,int Character,LocalPotionUseCommand Use,
    long Revision,long AccountRevision,long UsedAt,uint Town,ushort Area,byte Kind=0,uint Form=0,long EndsAt=0):IModuleState
{
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&account.Selected?.Id==Character;
}
public sealed record LocalDisguiseOutcome(LocalDisguiseStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalDisguiseState? Receipt=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalDisguiseStatus.Used&&Assets is not null&&Receipt is not null?[Account,Assets,Receipt]
        :Result is LocalDisguiseStatus.Applied or LocalDisguiseStatus.Cancelled&&Receipt is not null?[Receipt]:[];
}
public static class LocalDisguiseRules
{
    public const uint Book=490708126;
    public const uint Lancelot=490009189;
    /// <summary>永恒大陆四种随机变身药水：城镇和副本都能用，效果跨区域保留到时限结束。</summary>
    public static bool Expedition(uint item)=>item is >=490019631 and <=490019634;
    public static bool Supported(uint item)=>item is Book or Lancelot||Expedition(item);
    public static bool Visible(LocalDisguiseState state,uint town,ushort area)
        =>state.Town==town&&(state.Area==area||Expedition(state.Use.TemplateId));
    // Local follow-up authorization window, not a recovered game duration or PVF field.
    public const int PendingSeconds=30;
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPotionUseCommand use,
        LocalDisguiseDefinition definition,long now)
    {
        LocalAssetsRules.Validate(before,account);
        var c=account.Selected??throw new InvalidDataException("Disguise requires a selected character");
        if(account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||now<=0
            ||use.List!=0||use.Reserved!=0||use.NativeReference==0&&use.TemplateId==Book||use.TemplateId!=definition.Source.TemplateId)
            throw new InvalidDataException("Disguise source requires native44 and a living ready town character");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==use.Slot)
            ??throw new InvalidDataException("Disguise source is absent");
        if(source.Template.TemplateId!=definition.Source.TemplateId||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)
            ||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0||source.Attributes.Locked
            ||!LocalItemQuickSlots.OpenInventory(source,before)||c.Level<source.Template.MinimumLevel||c.Job>15
            ||(source.Template.UsableJobs&(1<<c.Job))==0||source.Attributes.ExpiresAt is {} end&&end<=now
            ||source.Template.ResourceExpiration is {} expiry&&expiry<=now||definition.Forms.IsDefaultOrEmpty)
            throw new InvalidDataException("Disguise source identity, qualification or expiration changed");
        return LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
    }
    public static LocalDisguiseState Apply(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDisguiseState state,LocalDisguiseApplyCommand request,
        LocalDisguiseDefinition definition,long now)
    {
        if(!state.Current(account)||account.Selected is not {} c||!Visible(state,c.Town,c.Area)
            ||request.Source!=state.Use.TemplateId||request.Source!=definition.Source.TemplateId||now<state.UsedAt
            ||!definition.Forms.Any(x=>x.Kind==request.Kind&&x.Template==request.Form))
            throw new InvalidDataException("Disguise follow-up does not match a committed source and PVF form");
        if(state.Kind!=0)
        {
            if(state.Kind!=request.Kind||state.Form!=request.Form||state.EndsAt<=now)throw new InvalidDataException("Disguise receipt selected another form or has expired");
            return state;
        }
        if(now-state.UsedAt>PendingSeconds)throw new InvalidDataException("Disguise follow-up authorization expired");
        LocalAssetsRules.Validate(assets,account);
        if(!Expedition(request.Source)&&(state.Revision!=assets.Revision||state.AccountRevision!=assets.AccountRevision))
            throw new InvalidDataException("Disguise pending source authorization was superseded by an asset change");
        var form=definition.Forms.First(x=>x.Kind==request.Kind&&x.Template==request.Form);
        return state with {Kind=request.Kind,Form=request.Form,EndsAt=checked(now+form.Seconds)};
    }
}
public sealed class LocalDisguiseExecutor(ILocalAssetsStore store,ILocalDisguiseCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDisguiseUseCommand or LocalDisguiseApplyCommand or LocalDisguiseCancelCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var items=context.Snapshot.Get<LocalAssetsSnapshot>();var receipt=context.Snapshot.Get<LocalDisguiseState>();
        CommandEffect Reject(LocalDisguiseStatus status,string? reason=null)=>new("LocalDisguise",new LocalDisguiseOutcome(status,account,items,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalDisguiseStatus.LeaseLost);
        try
        {
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            if(command is LocalDisguiseCancelCommand)
            {
                if(receipt is null||!receipt.Current(account))return Reject(LocalDisguiseStatus.Rejected,"No disguise receipt belongs to this character");
                return new("LocalDisguise",new LocalDisguiseOutcome(LocalDisguiseStatus.Cancelled,account,Receipt:receipt with {Kind=0,Form=0,UsedAt=0,EndsAt=0}));
            }
            uint item=command is LocalDisguiseApplyCommand chosen?chosen.Source:((LocalDisguiseUseCommand)command).Request.TemplateId;
            if(item==LocalDisguiseRules.Lancelot&&command is LocalDisguiseUseCommand&&(!LocalFestivalCalendar.Active(2365,now)
                ||receipt!=null&&receipt.Current(account)&&receipt.Use.TemplateId==item&&now-receipt.UsedAt<10))
                return Reject(LocalDisguiseStatus.Rejected,"兰斯洛特装扮仅在活动期间可用，冷却 10 秒。");
            if(!LocalDisguiseRules.Expedition(item))LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            else if(account.Selected is not {Town:LocalAeternaEncounter.Town})throw new InvalidDataException("请在永恒大陆使用变身药水。");
            else if(command is LocalDisguiseUseCommand&&receipt is {Kind:0}&&receipt.Current(account)&&LocalDisguiseRules.Expedition(receipt.Use.TemplateId)
                &&now-receipt.UsedAt is >=0 and <10)throw new InvalidDataException("上一瓶变身药水还在生效中，道具已保留。");
            var definition=catalog.Find(item)??throw new InvalidDataException("Disguise resource is unavailable");
            if(command is LocalDisguiseApplyCommand apply)
            {
                if(receipt is null)throw new InvalidDataException("Disguise requires a committed native44 source use");
                items=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
                var next=LocalDisguiseRules.Apply(account,items,receipt,apply,definition,now);
                return new("LocalDisguise",new LocalDisguiseOutcome(next==receipt?LocalDisguiseStatus.Replay:LocalDisguiseStatus.Applied,account,Receipt:next));
            }
            var use=((LocalDisguiseUseCommand)command).Request;
            items=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(receipt is not null&&receipt.Current(account)&&receipt.Use==use&&receipt.Revision==items.Revision&&receipt.AccountRevision==items.AccountRevision)
                return Reject(LocalDisguiseStatus.Replay,"Disguise source was already consumed; suppress native callback");
            var nextItems=LocalDisguiseRules.Consume(account,items,use,definition,now);
            var write=await store.PrepareGameplayChangeAsync(account,items,account.Selected!,nextItems,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,items,account.Selected!,nextItems);
                var nextAccount=write.ProposedAccount;var saved=write.ProposedAssets;var character=nextAccount.Selected!;
                var state=new LocalDisguiseState(nextAccount.OwnerGuid,nextAccount.Epoch,character.Id,use,saved.Revision,saved.AccountRevision,now,character.Town,character.Area);
                var success=new CommandEffect("LocalDisguise",new LocalDisguiseOutcome(LocalDisguiseStatus.Used,nextAccount,saved,state));
                return new("LocalDisguise",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalDisguiseStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalDisguiseStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalDisguiseStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalDisguiseStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalDisguiseStatus.Rejected,"Disguise values exceed supported bounds");}
    }
}
