using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWatcherBoxDefinition(int Amount,int Cap,uint CooldownMilliseconds);
public sealed record LocalWatcherBoxCommand(ushort Sequence,ushort Slot,byte List,uint Reserved,uint Argument0,uint Argument1):SessionCommand;
public enum LocalWatcherBoxStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalWatcherBoxReplay(Guid Owner,long Epoch,int Character,long Selection,ImmutableArray<LocalWatcherBoxCommand> Recent):IModuleState;
public sealed record LocalWatcherBoxOutcome(LocalWatcherBoxStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalWatcherBoxReplay? History=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalWatcherBoxStatus.Used&&Assets is not null&&History is not null
        ?[Account,Assets,History]:[];
}

public sealed class LocalWatcherBoxExecutor(ILocalAssetsStore store,Func<uint,LocalWatcherBoxDefinition?> lookup,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public const uint Action=294;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWatcherBoxCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalWatcherBoxStatus status,string? reason=null)=>new("LocalWatcherBox",new LocalWatcherBoxOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalWatcherBoxStatus.LeaseLost);
        if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalWatcherBoxStatus.Rejected,"请在城镇使用凝视之光礼盒。");
        if(use.List!=0||use.Reserved!=0||use.Argument0!=0||use.Argument1!=0)return Reject(LocalWatcherBoxStatus.Rejected);
        try
        {
            var c=account.Selected!;
            if(!LocalWisdomRules.WatcherUnlocked(c))
                return Reject(LocalWatcherBoxStatus.Rejected,"请先完成裂缝注视者前置任务。");
            assets=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            long selection=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
            var history=context.Snapshot.Get<LocalWatcherBoxReplay>();
            ImmutableArray<LocalWatcherBoxCommand> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch
                &&history.Character==c.Id&&history.Selection==selection?history.Recent:[];
            if(recent.Contains(use))return Reject(LocalWatcherBoxStatus.Replay);
            long now=clock?.Invoke()??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var item=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
                ??throw LocalUseItemRules.Refuse("背包里没有这个道具。");
            var t=item.Template;
            var source=LocalUseItemRules.Source(assets,use.Slot,t.TemplateId,now);
            var rule=lookup(t.TemplateId)??throw LocalUseItemRules.Refuse("这个道具不能增加凝视之光。");
            LocalUseItemRules.RequireCharacter(c,t.MinimumLevel,LocalProgressionRules.MaximumLevel,t.UsableJobs);
            var progress=c.Gameplay.Progression;
            if(progress.WatcherGauge<0||rule.Amount<=0||progress.WatcherGauge>rule.Cap-rule.Amount)
                throw LocalUseItemRules.Refuse($"使用后会超过凝视之光上限 {rule.Cap}，请先消耗一些凝视之光。");
            string key=$"item:{t.TemplateId}";
            var cooldowns=c.Gameplay.PotionCooldowns;
            if(cooldowns.GetValueOrDefault(key)>now)throw LocalUseItemRules.Refuse("道具冷却中，请稍后再用。");
            cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
            if(rule.CooldownMilliseconds>0)
            {
                if(cooldowns.Count>=4096)throw new InvalidDataException("Consumable cooldown capacity is full");
                cooldowns=cooldowns.SetItem(key,checked(now+rule.CooldownMilliseconds));
            }
            var next=c with {Gameplay=c.Gameplay with {PotionCooldowns=cooldowns,
                Progression=progress with {WatcherGauge=progress.WatcherGauge+rule.Amount}}};
            var plan=LocalAssetsRules.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,plan);
                if(recent.Length>=16)recent=recent.RemoveAt(0);
                var saved=new LocalWatcherBoxReplay(account.OwnerGuid,account.Epoch,c.Id,selection,recent.Add(use));
                var ok=new CommandEffect("LocalWatcherBox",new LocalWatcherBoxOutcome(LocalWatcherBoxStatus.Used,
                    write.ProposedAccount,write.ProposedAssets,History:saved));
                return new("LocalWatcherBox",Prepared:new LocalDungeonPreparedEffect(write,ok,Reject(LocalWatcherBoxStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalWatcherBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalWatcherBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalWatcherBoxStatus.Rejected,ex.Message);}
    }
}
