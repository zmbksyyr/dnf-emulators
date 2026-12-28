using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPetChangeDefinition(LocalItemTemplate Stone,LocalSpecialTemplate From,LocalSpecialTemplate To,
    string FromName,string ToName);
public interface ILocalPetChangeCatalog { LocalPetChangeDefinition? Get(uint stone,uint pet); }
public sealed record LocalPetChangeCommand(ushort Sequence,byte List,ushort Slot,uint PetId,ushort SourceSlot):SessionCommand;
public sealed record LocalPetChangePlan(LocalPetChangeCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalPetChangeCatalog Catalog);
public enum LocalPetChangeStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPetChangeReplay(Guid Owner,long Epoch,int CharacterId,LocalPetChangeCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalPetChangeOutcome(LocalPetChangeStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalPetChangeReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalPetChangeStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

public static class LocalPetChangeRules
{
    public static LocalPetChangePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetChangeCommand request,
        ILocalPetChangeCatalog catalog,long now)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Pet change requires a selected character");
        if(account.Phase!=LocalEntryPhase.TownReady||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||now<=0||request.List!=7||request.Slot>159)
            throw new InvalidDataException("Pet change requires a living town character and a pet bag slot");

        var state=character.Gameplay.SpecialAssets;
        LocalSpecialAssetsRules.Validate(state);
        var pet=state.Items.SingleOrDefault(x=>x.Location==request.List&&x.Slot==request.Slot)
            ??throw new InvalidDataException("Pet change slot is empty");
        if(pet.Pet is not {} detail||pet.Template.TemplateId!=request.PetId||pet.Attributes.Locked||pet.Attributes.Binding!=0
            ||pet.Attributes.ExpiresAt is {} petEnd&&petEnd<=now)
            throw new InvalidDataException("Pet change target is unavailable or has moved");
        var stone=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Pet change stone slot is empty");
        var rule=catalog.Get(stone.Template.TemplateId,request.PetId)
            ??throw new InvalidDataException("Stone cannot transform this pet");
        if(stone.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.SameBoxSourceTemplate(stone.Template,rule.Stone)
            ||stone.Count==0||!LocalItemRules.Position(stone,before)||!LocalItemRules.OrdinaryNew(stone)
            ||stone.Attributes.ExpiresAt is {} end&&end<=now||character.Level<stone.Template.MinimumLevel
            ||character.Job>15||(stone.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Pet change stone identity, lifetime or qualification changed");
        if(pet.Template!=rule.From||rule.To.Kind!=LocalSpecialItemKind.Pet||rule.To.TemplateId==request.PetId)
            throw new InvalidDataException("Pet change mapping does not match the saved pet");

        // The stone resets level and experience and copies the bead. Preserve the same
        // instance, serial, satiety, enchantment and any player-assigned nickname.
        var core=pet.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),rule.To.TemplateId);
        var changed=pet with {Template=rule.To,Core153=core.ToImmutableArray(),
            Pet=detail with {Name=detail.Name==rule.FromName?rule.ToName:detail.Name,Level=1,Exp=0}};
        var updated=state with {Items=state.Items.Replace(pet,changed)};
        LocalSpecialAssetsRules.Validate(updated);
        var nextCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=updated}};
        var next=LocalAssetsRules.PlanChange(account,before,[new(stone.InstanceId,1,stone)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog);
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetChangePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet change plan differs from the stone debit or pet transformation");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalPetHatchRules.RestoreDetails(plan.Character,account.Selected!),plan.Assets);
    }
}

public sealed class LocalPetChangeExecutor(ILocalAssetsStore store,ILocalPetChangeCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPetChangeCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPetChangeStatus status,string? reason=null)=>new("LocalPetChange",new LocalPetChangeOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPetChangeStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalPetChangeStatus.Rejected,"Pet change requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalPetChangeReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPetChangeStatus.Replay,"Pet change already committed");
            var plan=LocalPetChangeRules.Plan(account,assets,use,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var write=await store.PreparePetChangeAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var saved=write.ProposedAssets;
                var success=new CommandEffect("LocalPetChange",new LocalPetChangeOutcome(LocalPetChangeStatus.Used,next,saved,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,saved.Revision,saved.AccountRevision)));
                return new("LocalPetChange",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalPetChangeStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPetChangeStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPetChangeStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPetChangeStatus.Rejected,ex.Message);}
    }
}
