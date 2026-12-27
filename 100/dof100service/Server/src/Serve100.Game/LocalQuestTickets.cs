using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalQuestTicketCommand(ushort Slot,byte List,uint Reserved,uint Action,uint Argument0,uint Argument1,ushort Sequence) : SessionCommand;
public sealed record LocalQuestTicketPreviewCommand(uint TemplateId) : SessionCommand;
public enum LocalQuestTicketStatus { Used,Replay,Preview,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalQuestTicketReplay(string Scene,LocalQuestTicketCommand? Request,long Revision,long AccountRevision) : IModuleState
{
    public static LocalQuestTicketReplay Empty {get;}=new("",null,-1,-1);
    public bool EquipmentUnlock {get;init;}
}
public sealed record LocalQuestTicketOutcome(LocalQuestTicketStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,bool Apply=false,LocalQuestTicketReplay? Replay=null,LocalQuestAcceptReplay? QuestReplay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:
        [Account,Assets,Replay??LocalQuestTicketReplay.Empty,QuestReplay??LocalQuestAcceptReplay.For(Account,null)];
}
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,long> QuestTicketCooldowns {get;init;}=ImmutableDictionary<uint,long>.Empty;
}

// The session owns one replay entry; a different request, revision, scene or
// character invalidates it. Durable facts are source-specific ticket receipts.
public sealed class LocalQuestTicketExecutor(ILocalAssetsStore store,Func<uint,LocalQuestTicketDefinition?> tickets,
    ILocalQuestTicketCatalog quests,ILocalSkillCatalog skills,ILocalProgressionCatalog progression,
    ILocalItemTemplates items,ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    private LocalQuestTicketDefinition GetTicket(uint template)=>tickets(template)
        ??(items as ILocalGrantedQuestTickets)?.GetGrantedQuestTicket(template)
        ??throw new InvalidDataException("Quest ticket resource is unavailable");

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalQuestTicketCommand or LocalQuestTicketPreviewCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalQuestTicketStatus status,string? why=null)=>new("LocalQuestTicket",new LocalQuestTicketOutcome(status,account,before,why));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalQuestTicketStatus.LeaseLost);
        try
        {
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                throw new InvalidDataException("Quest tickets require a ready town");
            before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var c=account.Selected!;
            string scene=$"{account.OwnerGuid:N}:{account.Epoch}:{c.Id}:{c.Town}:{c.Area}";
            if(command is LocalQuestTicketCommand repeated&&context.Snapshot.Get<LocalQuestTicketReplay>() is {} replay
                &&replay.Scene==scene&&replay.Request==repeated&&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalQuestTicket",new LocalQuestTicketOutcome(LocalQuestTicketStatus.Replay,account,before,Replay:replay));
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            LocalItemAsset source;LocalQuestTicketDefinition ticket;
            if(command is LocalQuestTicketPreviewCommand preview)
            {
                ticket=GetTicket(preview.TemplateId);
                if(ticket.NativeAction is not (77 or 101))throw new InvalidDataException("This ticket has no native preview");
                source=LocalItemRules.All(before).Where(i=>i.Location==0&&i.Template.TemplateId==preview.TemplateId)
                    .OrderBy(i=>i.Slot).FirstOrDefault(i=>!i.Attributes.Locked&&!(i.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000))
                    ??throw new InvalidDataException("Preview requires a possessed usable ticket");
            }
            else
            {
                var request=(LocalQuestTicketCommand)command;
                if(request.List!=0||request.Reserved!=0||request.Argument0!=0||request.Argument1!=0)
                    throw new InvalidDataException("Unsupported quest ticket arguments");
                source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==request.List&&i.Slot==request.Slot)
                    ??throw new InvalidDataException("Quest ticket source slot is empty");
                ticket=GetTicket(source.Template.TemplateId);
                if(ticket.NativeAction!=request.Action)throw new InvalidDataException("Quest ticket action does not match the source");
            }
            Qualify(c,source,ticket,now,towns);
            var plan=LocalQuestTicketRules.Complete(c,ticket,quests.TicketQuests,skills,token,
                !LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>())
                &&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,DateTimeOffset.FromUnixTimeMilliseconds(now))>0);
            if(plan.Completed.IsEmpty)throw new InvalidDataException("No eligible unfinished quest for this ticket");
            if(command is LocalQuestTicketPreviewCommand)
                return new("LocalQuestTicket",new LocalQuestTicketOutcome(LocalQuestTicketStatus.Preview,account,before));
            var nextCharacter=plan.Character;
            if(nextCharacter.Gameplay.Progression.GrowType!=c.Gameplay.Progression.GrowType)
                nextCharacter=nextCharacter with {Stats=progression.Growth(c.Job,c.Level,nextCharacter.Gameplay.Progression.GrowType,c.Stats)};
            if(ticket.CooldownMilliseconds>0)
            {
                var cooldowns=nextCharacter.Gameplay.QuestTicketCooldowns;
                if(!cooldowns.ContainsKey(ticket.TemplateId)&&cooldowns.Count>=32768)throw new InvalidDataException("Quest ticket cooldown capacity exceeded");
                nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with
                    {QuestTicketCooldowns=cooldowns.SetItem(ticket.TemplateId,checked(now+ticket.CooldownMilliseconds))}};
            }
            var grants=plan.Titles.Concat(plan.FunctionalItems).Select(reward=>
            {
                var t=items.Get(reward.Template)??throw new InvalidDataException("Quest ticket reward template is unavailable");
                uint quality=t.Kind==LocalItemKind.Stackable?0u:(uint)RandomNumberGenerator.GetInt32(1,999999999);
                return new LocalAssetGrant(t,reward.Count,new(quality,t.MaximumDurability));
            }).ToImmutableArray();
            var receipt=new LocalRewardReceipt($"quest-ticket:{source.InstanceId:N}:{checked(before.Revision+1)}",
                JsonSerializer.Serialize(new{Request=(LocalQuestTicketCommand)command,Source=source.InstanceId,Ticket=ticket.TemplateId,Hash=ticket.ResourceHash}),
                JsonSerializer.Serialize(new{Version=2,Quests=plan.Completed,Gold=plan.Gold,Titles=plan.Titles,Items=plan.FunctionalItems,Grow=nextCharacter.Gameplay.Progression.GrowType}));
            var planned=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],grants,new(Gold:plan.Gold),receipt,nextCharacter);
            var acceptReplay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in plan.Completed)acceptReplay=acceptReplay.Forget(id);
            var write=await store.PrepareGameplayChangeAsync(account,before,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,nextCharacter,planned);
                var next=write.ProposedAccount;var assets=write.ProposedAssets;
                var savedReplay=new LocalQuestTicketReplay(scene,(LocalQuestTicketCommand)command,assets.Revision,assets.AccountRevision)
                {
                    EquipmentUnlock=ticket is {Kind:LocalQuestTicketKind.AnyQuest,NativeAction:130}
                        &&ticket.Arguments is [674,649] or [675,650] or [2635,2636]
                        &&plan.Completed.Any(id=>LocalEquipmentSlotRules.IsTerminal(id))
                };
                var success=new CommandEffect("LocalQuestTicket",new LocalQuestTicketOutcome(LocalQuestTicketStatus.Used,next,assets,
                    Apply:true,Replay:savedReplay,QuestReplay:acceptReplay));
                return new("LocalQuestTicket",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalQuestTicketStatus.PersistenceFailure,"Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalQuestTicketStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalQuestTicketStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalQuestTicketStatus.Rejected,ex.Message);}
        catch(LocalSkillRuleException ex){return Reject(LocalQuestTicketStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalQuestTicketStatus.Rejected,"Quest ticket values exceed native bounds");}
    }

    internal static void Qualify(LocalCharacter c,LocalItemAsset source,LocalQuestTicketDefinition ticket,long now,ILocalTownRoutes towns)
    {
        if(!c.Gameplay.Initialized||now<=0||source.InstanceId==Guid.Empty||source.Count==0||source.Location!=0
            ||source.Template.Kind!=LocalItemKind.Stackable||source.Template.TemplateId!=ticket.TemplateId)
            throw new InvalidDataException("Quest ticket source is not qualified");
        if(source.Attributes.Locked)throw LocalUseItemRules.Refuse("道具已锁定，请先解锁。");
        if(source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000)throw LocalUseItemRules.Refuse("道具已过期。");
        LocalUseItemRules.RequireCharacter(c,ticket.MinimumLevel,ticket.MaximumLevel==0?255u:ticket.MaximumLevel,ticket.UsableJobs,ticket.ImpossibleJobs);
        if(ticket.UnableUseGrowTypes.Any(g=>g.Job==c.Job&&g.Grow==(c.Gameplay.Progression.GrowType&15)))
            throw LocalUseItemRules.Refuse("当前职业不能使用该道具。");
        if(c.Gameplay.QuestTicketCooldowns.GetValueOrDefault(ticket.TemplateId)>now)throw LocalUseItemRules.Refuse("道具冷却中，请稍后再用。");
        LocalUseItemRules.RequirePlace(ticket.UsablePlaces,inDungeon:false);
    }
}
