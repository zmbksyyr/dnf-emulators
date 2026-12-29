using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public abstract record LocalTeleportEffect;
public sealed record LocalTeleportDefinition(LocalItemTemplate Item,uint CooldownMilliseconds,
    ImmutableArray<LocalTownPoint> Destinations,string DestinationHash):LocalTeleportEffect;
public sealed record LocalPrivilegeTeleportDefinition:LocalTeleportEffect
{public const byte List=255;}
/// <summary>公会窗口的传送：每次扣 5 个公会硬币（资源 [guild teleport cost]），没有冷却。</summary>
public sealed record LocalGuildTeleportDefinition:LocalTeleportEffect
{public const byte List=254;public const uint Coins=5;}
/// <summary>内辅的地图瞬移：去处与瞬间移动药剂相同，不耗道具，没有冷却。</summary>
public sealed record LocalAssistTeleportDefinition:LocalTeleportEffect
{public const byte List=253;}
public sealed record LocalAuraTeleportDefinition(uint Id,string ResourceHash,uint CooldownSeconds):LocalTeleportEffect;
public interface ILocalTeleportCatalog
{
    LocalTeleportDefinition? Get(uint id);
    LocalAuraTeleportDefinition? Aura(uint id)=>null;
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long TeleportPotionUsedAt {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long AuraTeleportReadyAt {get;init;}
}
public sealed record LocalTeleportCommand(ushort Sequence,ushort Slot,uint TemplateId,byte List,uint Town,byte Area,ushort X,ushort Y,byte? NativeMode=null) : SessionCommand;
public sealed record LocalTeleportPlan(LocalTeleportCommand Request,LocalTeleportEffect Definition,long UsedAt,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalTownRoutes Routes);
public sealed record LocalTeleportReplay(Guid Owner,long Epoch,ushort Character,LocalTeleportCommand Request,long Revision,Guid Recovery,LocalTownPoint Destination) : IModuleState;
public enum LocalTeleportStatus {Used,Replay,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalTeleportOutcome(LocalTeleportStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalTownRecovery? Recovery=null,LocalTeleportReplay? Replay=null,bool Apply=false) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Recovery is not null&&Replay is not null
        ?[Account,Assets,LocalDungeonState.Empty,LocalDungeonSettlementState.Empty,Recovery,Replay]:[];
}
public static class LocalTeleportRules
{
    public static LocalTeleportPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalTeleportEffect effect,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected??throw new InvalidDataException("Teleport has no selected character");
        if(effect is LocalPrivilegeTeleportDefinition privilege)return PlanPrivilege(account,before,use,privilege,now,towns,c);
        if(effect is LocalGuildTeleportDefinition guild)return PlanGuild(account,before,use,guild,now,towns,c);
        if(effect is LocalAssistTeleportDefinition assist)return PlanAssist(account,before,use,assist,now,towns,c);
        if(effect is LocalAuraTeleportDefinition aura)return PlanAura(account,before,use,aura,now,towns,c);
        if(effect is not LocalTeleportDefinition definition)throw new InvalidDataException("Unknown teleport effect");
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||now<=0||use.NativeMode is not (null or 1)||definition.Item.TemplateId!=use.TemplateId||!LocalItemRules.ValidTemplate(definition.Item)
            ||definition.Item.Kind!=LocalItemKind.Stackable||definition.Item.FirstBagSlot!=65||use.List!=0||use.Town>255
            ||use.X>short.MaxValue||use.Y>short.MaxValue||definition.Destinations.IsDefaultOrEmpty||definition.Destinations.Length>256
            ||definition.DestinationHash is not {Length:64}||!definition.DestinationHash.All(Uri.IsHexDigit)
            ||definition.CooldownMilliseconds>int.MaxValue||c.Level<definition.Item.MinimumLevel||c.Job>=16
            ||(definition.Item.UsableJobs&(1<<c.Job))==0||!towns.AllowsPosition(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Teleport source, level, job or scene is not ready");
        LocalTownPoint destination;
        if(use.X==short.MaxValue&&use.Y==short.MaxValue)
            destination=definition.Destinations.SingleOrDefault(p=>p.Town==use.Town&&p.Area==use.Area)
                ??throw new InvalidDataException("Teleport destination has no resource default arrival");
        else if(use.X==short.MaxValue||use.Y==short.MaxValue)throw new InvalidDataException("Teleport default coordinates must be paired");
        else destination=new((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination))throw new InvalidDataException("Teleport destination level or quest conditions are not met");
        long last=c.Gameplay.TeleportPotionUsedAt;
        if(last<0||last!=0&&(now<last||now-last<definition.CooldownMilliseconds))throw new InvalidDataException("Teleport potion is cooling down");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==use.List&&i.Slot==use.Slot);
        if(source is null||source.Template.TemplateId!=use.TemplateId||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Item)
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Template.Kind!=LocalItemKind.Stackable
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked
            ||source.Attributes.ExpiresAt is {} end&&end<=now/1000)
            throw new InvalidDataException("Teleport source is missing, locked, expired or changed");
        var gameplay=c.Gameplay with {TeleportPotionUsedAt=now};
        // Native selections supply an explicit town point; 0x7fff/0x7fff uses
        // the PVF's default arrival. Both paths keep the town catalog's eligibility.
        var returnPoint=ReturnPoint(c,destination,towns);
        var character=c with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction,
            State=0,Gameplay=gameplay,RoomReturnPoint=returnPoint};
        var assets=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:c with {State=0,Gameplay=gameplay});
        return new(use,definition,now,character,assets,towns);
    }
    private static LocalTownPoint? ReturnPoint(LocalCharacter c,LocalTownPoint to,ILocalTownRoutes towns)
        =>towns.IsRoom(to.Town,to.Area)&&!towns.IsRoom(c.Town,c.Area)&&towns.RecordsRoomReturnFrom(c.Town,c.Area)
            ?LocalTownRules.RoomOrigin(c,towns):c.RoomReturnPoint;
    private static LocalTeleportPlan PlanAssist(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalAssistTeleportDefinition effect,long now,ILocalTownRoutes towns,LocalCharacter c)
    {
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||use is not {List:LocalAssistTeleportDefinition.List,NativeMode:null}||use.Town>255||!towns.AllowsPosition(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Assist teleport requires a ready town");
        var destination=new LocalTownPoint((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination))throw new InvalidDataException("Assist teleport destination is not available");
        var origin=c with {State=0};
        var next=origin with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction,
            RoomReturnPoint=ReturnPoint(c,destination,towns)};
        return new(use,effect,now,next,LocalAssetMutations.PlanChange(account,before,[],[],new(),nextCharacter:origin),towns);
    }
    // 优享礼遇个人传送（C1633），PVF [teleport cooltime] 5 秒，与光环传送共用冷却时间。
    private static LocalTeleportPlan PlanPrivilege(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalPrivilegeTeleportDefinition effect,long now,ILocalTownRoutes towns,LocalCharacter c)
    {
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||now<=0||use is not {List:LocalPrivilegeTeleportDefinition.List,NativeMode:null}||use.Town>255||use.X>=short.MaxValue||use.Y>=short.MaxValue
            ||!account.Premium.Privilege.Active(DateTimeOffset.FromUnixTimeMilliseconds(now))||!towns.AllowsPosition(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Privilege teleport requires an active service and a ready town");
        if(c.Gameplay.AuraTeleportReadyAt<0||now<c.Gameplay.AuraTeleportReadyAt)throw new InvalidDataException("Privilege teleport is cooling down");
        var destination=new LocalTownPoint((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination)||towns.IsRoom(destination.Town,destination.Area))
            throw new InvalidDataException("Privilege teleport destination is not an available town");
        var origin=c with {State=0,Gameplay=c.Gameplay with {AuraTeleportReadyAt=checked(now+1000L*LocalPrivilegeRules.TeleportCooldownSeconds)}};
        var next=origin with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction};
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(),nextCharacter:origin);
        return new(use,effect,now,next,assets,towns);
    }
    private static LocalTeleportPlan PlanGuild(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalGuildTeleportDefinition effect,long now,ILocalTownRoutes towns,LocalCharacter c)
    {
        var destination=new LocalTownPoint((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!towns.AllowsPosition(c,LocalTownRules.Point(c))
            ||!towns.AllowsPosition(c,destination)||towns.IsRoom(destination.Town,destination.Area))
            throw new InvalidDataException("Guild teleport destination is not an available town");
        var debits=LocalGuildFeeCommand.CoinDebits(before,LocalGuildTeleportDefinition.Coins)
            ??throw new InvalidDataException("Guild teleport requires more guild coins");
        var origin=c with {State=0};
        var next=origin with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction};
        return new(use,effect,now,next,LocalAssetMutations.PlanChange(account,before,debits,[],new(),nextCharacter:origin),towns);
    }
    private static LocalTeleportPlan PlanAura(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalAuraTeleportDefinition aura,long now,ILocalTownRoutes towns,LocalCharacter c)
    {
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||now<=0||use is not {List:3,Slot:9,NativeMode:null}||use.Town>255||use.X>=short.MaxValue||use.Y>=short.MaxValue
            ||aura.Id!=use.TemplateId||aura.CooldownSeconds is 0 or >86400||c.Gameplay.AuraTeleportReadyAt<0
            ||now<c.Gameplay.AuraTeleportReadyAt||!towns.AllowsPosition(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Personal teleport source is not ready or is cooling down");
        var worn=c.Gameplay.SpecialAssets.Items.SingleOrDefault(i=>i.Location==3&&i.Slot==9);
        if(worn is not {Avatar:not null,Template:{Kind:LocalSpecialItemKind.Avatar,WornSlot:9}}||worn.InstanceId==Guid.Empty
            ||!LocalSpecialAssetsRules.ValidTemplate(worn.Template)||worn.Template.TemplateId!=aura.Id||worn.Template.ResourceHash!=aura.ResourceHash
            ||c.Job>=16||(worn.Template.UsableJobs&(1<<c.Job))==0||c.Level<worn.Template.MinimumLevel
            ||worn.Attributes.ExpiresAt is {} end&&end<=now/1000||worn.Template.ResourceExpiration is {} expiry&&expiry<=now/1000)
            throw new InvalidDataException("Personal teleport requires a current equipped aura with the verified ability");
        var destination=new LocalTownPoint((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination)||towns.IsRoom(destination.Town,destination.Area))
            throw new InvalidDataException("Personal teleport destination is not an available town");
        var origin=c with {State=0,Gameplay=c.Gameplay with {AuraTeleportReadyAt=checked(now+1000L*aura.CooldownSeconds)}};
        var next=origin with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction};
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(),nextCharacter:origin);
        return new(use,aura,now,next,assets,towns);
    }
    public static LocalCharacter RestoreOrigin(LocalCharacter c,LocalCharacter before)=>c with
        {Town=before.Town,Area=before.Area,X=before.X,Y=before.Y,Direction=before.Direction,RoomReturnPoint=before.RoomReturnPoint};
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Definition,plan.UsedAt,plan.Routes);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Teleport plan changed unrelated facts");
    }
}
public sealed class LocalTeleportExecutor(ILocalAssetsStore store,ILocalTeleportCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalTeleportCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalTeleportStatus status,string? reason=null)=>new("LocalTeleport",new LocalTeleportOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalTeleportStatus.LeaseLost);
        if(context.Snapshot.Get<LocalChannelState>() is {} channel&&LocalRaid.IsLobby(channel.Kind))
            return Result(LocalTeleportStatus.Rejected,"RaidLobby");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var replay=context.Snapshot.Get<LocalTeleportReplay>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(replay is not null&&account.Phase==LocalEntryPhase.TownReady&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.Character==account.Selected?.Id
                &&replay.Revision==assets.Revision&&replay.Request==use&&LocalTownRules.Point(account.Selected!)==replay.Destination
                &&(recovery?.Current(account)!=true||recovery.RunId==replay.Recovery))
                return new("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Replay,account,assets));
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),recovery))
                throw new InvalidDataException("Teleport requires a ready ordinary town");
            if(use.List is 3 or LocalPrivilegeTeleportDefinition.List or LocalGuildTeleportDefinition.List)LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            LocalTeleportEffect? definition=use.List==LocalAssistTeleportDefinition.List?new LocalAssistTeleportDefinition():use.List==LocalPrivilegeTeleportDefinition.List?new LocalPrivilegeTeleportDefinition():
                use.List==LocalGuildTeleportDefinition.List?new LocalGuildTeleportDefinition():use.List==3?catalog.Aura(use.TemplateId):catalog.Get(use.TemplateId);
            if(definition is null)throw new InvalidDataException("Teleport effect is not prepared");
            var plan=LocalTeleportRules.Plan(account,assets,use,definition,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),towns);
            var write=await store.PrepareTeleportAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount with {LastSceneTransition=null};
                var pending=new LocalTownRecovery(next.OwnerGuid,next.Epoch,next.Selected!.Id,Guid.NewGuid());
                var nextReplay=new LocalTeleportReplay(next.OwnerGuid,next.Epoch,next.Selected.Id,use,write.ProposedAssets.Revision,pending.RunId,LocalTownRules.Point(next.Selected));
                var success=new CommandEffect("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Used,next,write.ProposedAssets,
                    Recovery:pending,Replay:nextReplay,Apply:true));
                return new("LocalTeleport",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalTeleportStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalTeleportStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Result(LocalTeleportStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e){return Result(LocalTeleportStatus.Rejected,e.Message);}
        catch(OverflowException){return Result(LocalTeleportStatus.Rejected,"Teleport value exceeds native bounds");}
    }
}
