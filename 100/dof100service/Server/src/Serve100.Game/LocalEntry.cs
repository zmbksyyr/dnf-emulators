using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public enum LocalEntryPhase { Authenticated, CharacterList, Selected, TownLoading, TownReady, Exited }
public enum LocalEntryStatus
{
    LoggedIn, List, AccountInfo, Heartbeat, NameAvailable, NameTaken, Created, Selected, TownLoading, TownReady, AlreadyTownReady, TownSyncIgnored,
    PositionSaved, Returned, Exited, EmptyRosterProbeRejected, Invalid, InvalidPhase, JobUnavailable, CapacityReached, LeaseLost, PersistenceFailure,
    PendingQuestRejected, MotionSaved, TownAreaChanged, RoomReturned, TownAreaReplay, RoomReturnReplay, TownRouteUnavailable, DungeonMotionObserved,
    DuelChannelInfo, DuelChannelInfoUnavailable, DuelLoading, DuelReady, OptionsSaved, DuelMovementObserved, DuelArcadeEntrance, DuelAreaChanged,
    OculusSelectionUnavailable, OculusLoading, OculusReady, OculusMovementObserved, OculusAreaChanged, OculusRoomReturned, TutorialReturnEcho, RaidSelectionUnavailable, RaidMovementObserved, RaidAreaChanged,
    Deleted, DeleteRejected, DailyCreateLimitReached
}
public enum LocalChannelKind { Town, FreeDuel, RankedDuel, Oculus, Siroco, Ozma, Fiendwar, Prey }
public sealed record LocalChannelState(LocalChannelKind Kind,bool Ready=false,LocalTownPoint? Position=null,
    LocalSceneTransition? LastTransition=null) : IModuleState
{
    // Session-only selection identity. A successful character re-selection must
    // not inherit a party created for the previous selection of the same UID.
    public long SelectionGeneration { get; init; }
    public bool DuelActorBound {get;init;}
    public bool WulingChannel { get; init; }
}
public static class LocalDuelEntryRules
{
    public const byte MinimumLevel=50;
    // Native lobby Arcade button sends C36 to this point in the ranked lobby.
    public static LocalTownPoint ArcadeEntrance { get; }=new(10,4,550,300,5);
    // Matching Fair_PVP.twn gate. Area4 is the native Sizki Arcade window;
    // area0 is this server's initial main-lobby location for both channels.
    // This is a session projection, never the character's saved town position.
    public static LocalTownPoint Spawn(LocalChannelKind kind)=>kind switch
    {
        LocalChannelKind.FreeDuel=>new(10,0,474,234,5),
        LocalChannelKind.RankedDuel=>new(10,0,474,234,5),
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
public sealed record LocalCharacterStats(ImmutableDictionary<string,long> Values)
{
    public long Get(string name)=>Values.TryGetValue(name,out long value)?value:throw new InvalidOperationException("Missing local character stat: "+name);
}
public sealed record LocalCharacterTemplate(byte Job, LocalCharacterStats Stats, string SourceHash)
{
    public LocalGameplayProfile Gameplay { get; init; } = LocalGameplayProfile.Empty;
    // 建角按 GrowType 取单列，预热需要各分支非零模板的并集。
    public ImmutableArray<ImmutableArray<uint>> CreateEquipmentByBranch { get; init; } = [];
    public ImmutableArray<uint> CreateEquipmentIds=>[..CreateEquipmentByBranch.SelectMany(ids=>ids).Distinct()];
    // InstanceId 为空，由存储在建角事务里分配。
    public ImmutableArray<LocalItemAsset> StarterEquipment { get; init; } = [];
}
public interface ILocalCharacterTemplates
{
    LocalCharacterTemplate? Get(byte job);
    LocalCharacterTemplate? Get(byte job,byte growType)=>growType==0?Get(job):null;
}
public sealed record LocalCharacter(ushort Id, byte StorageSlot, string Name, byte Job, byte Level, uint Created,
    long Revision, LocalCharacterStats Stats, ushort Town, ushort Area, ushort X, ushort Y, byte Direction, byte State,
    string StoredResourceHash, ushort WireTail=100, LocalTownPoint? RoomReturnPoint=null, LocalEquippedWeapon? Weapon=null)
{
    public LocalGameplayProfile Gameplay { get; init; } = LocalGameplayProfile.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalExperienceBalance ExperienceBalance=>LocalExperienceBalance.From(Level,Gameplay.Progression.Experience);
    public ImmutableArray<LocalItemAsset> Worn { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public byte NativeEquipmentSlotMask {get;init;}
    /// <summary>选角界面偏好角色栏 1–5，0 表示在普通列表。</summary>
    [System.Text.Json.Serialization.JsonIgnore] public byte FavoriteSlot {get;init;}
}
public sealed record LocalAccountSnapshot(string Account, Guid OwnerGuid, long Epoch, LocalEntryPhase Phase,
    ImmutableArray<LocalCharacter> Characters, LocalCharacter? Selected, long Cera=0, bool EmptyRosterProbe=false,
    LocalSceneTransition? LastSceneTransition=null, long AssetRevision=0) : IModuleState
{
    public const string LocalAccount="local";
    // 仅本次选角会话使用。新建刃影后，客户端在 C681 中原样回送 S5 的角色 ID。
    [System.Text.Json.Serialization.JsonIgnore] public ushort NewBladeCandidateId { get; init; }
    public ImmutableDictionary<ushort,bool> AccountStoryBooks { get; init; }=ImmutableDictionary<ushort,bool>.Empty;
    public long AccountCargoGold { get; init; }
    public long EventCera { get; init; }
    public LocalAccountPremium Premium { get; init; } = LocalAccountPremium.Empty;
    public LocalFateExchangeState Exchange { get; init; } = LocalFateExchangeState.Empty;
    public ImmutableArray<byte> GameOptions { get; init; } = [];
    public ImmutableArray<byte> Hotkeys { get; init; } = [];
    public static LocalAccountSnapshot Empty(Guid owner)=>new(LocalAccount,owner,0,LocalEntryPhase.Exited,[],null);
}
public sealed record LocalEntryOutcome(LocalEntryStatus Status, LocalAccountSnapshot State, bool ApplyState=false,
    string? FailurePhase=null) : IModuleOutcome
{
    public LocalChannelState? Channel { get; init; }
    public LocalRaidState? LeftFiendRaid { get; init; }
    string IModuleOutcome.Status=>Status.ToString();
    private ImmutableArray<IModuleState> AccountChanges=>!ApplyState ? []
        : Status is LocalEntryStatus.LoggedIn or LocalEntryStatus.List or LocalEntryStatus.Created or LocalEntryStatus.Deleted or LocalEntryStatus.Selected
            or LocalEntryStatus.Returned or LocalEntryStatus.Exited or LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
            ? Status is LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
                ?[State,LocalDungeonState.Empty,LocalFateState.Empty,LocalArcadeState.Empty,LocalDuelTrainingSkills.Empty,LocalDuelAutoAllocation.Empty,LocalQuestTicketReplay.Empty,LocalLevel100CapsuleReplay.Empty]:[State,LocalDungeonState.Empty,LocalFateState.Empty,LocalArcadeState.Empty,LocalDuelTrainingSkills.Empty,LocalDuelAutoAllocation.Empty,LocalTownRecovery.Empty,LocalQuestAcceptReplay.Empty,LocalQuestTicketReplay.Empty,LocalLevel100CapsuleReplay.Empty] : [State];
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            var changes=Channel is {} channel?AccountChanges.Add(channel):AccountChanges;
            if(LeftFiendRaid!=null)return changes.Add(LocalRaidState.Empty);
            return ApplyState&&Status is LocalEntryStatus.LoggedIn or LocalEntryStatus.List or LocalEntryStatus.Selected
                or LocalEntryStatus.Returned or LocalEntryStatus.Exited?changes.Add(LocalDungeonLuckClock.Empty).Add(LocalRaidState.Empty)
                    .Add(LocalLostLandEffects.Empty):changes;
        }
    }
}
public sealed record LocalLoginCommand(LocalChannelKind Channel=LocalChannelKind.Town) : SessionCommand;
public sealed record LocalListCommand : SessionCommand;
public sealed record LocalEmptyRosterProbeCommand : SessionCommand;
public sealed record LocalAccountInfoCommand : SessionCommand;
public sealed record LocalHeartbeatCommand : SessionCommand;
public sealed record LocalSaveHotkeysCommand(ImmutableArray<byte> Keys) : SessionCommand;
public sealed record LocalSaveGameOptionsCommand(ImmutableArray<byte> Options) : SessionCommand;
public sealed record LocalDuelChannelInfoCommand : SessionCommand;
public sealed record LocalNameCheckCommand(string Name) : SessionCommand;
public sealed record LocalCreateCommand(byte Job,string Name,byte GrowType=0) : SessionCommand;
// 选角界面删除：列表序号与完整名字必须指向同一个角色。
public sealed record LocalDeleteCommand(ushort DisplayIndex,string Name) : SessionCommand;
public sealed record LocalSelectCommand(ushort DisplayIndex) : SessionCommand
{
    public bool WulingChannel {get;init;}
}
public sealed record LocalTownSyncCommand(bool BootstrapOnly=false) : SessionCommand;
public sealed record LocalPositionCommand(ushort X,ushort Y,byte GridDirection,ushort WireTail=100) : SessionCommand;
public sealed record LocalReturnCommand : SessionCommand;
public sealed record LocalExitCommand(byte Option) : SessionCommand;
// A confirmed failure boundary for a client request; no quest state or acceptance is implemented.
public sealed record LocalRejectQuestCommand(ushort QuestId) : SessionCommand;

public interface IPreparedLocalEntryWrite : IDisposable
{
    LocalAccountSnapshot Proposed { get; }
    void Commit();
}
public interface ILocalEntryStore
{
    Task InitializeLocalEntryAsync(CancellationToken token);
    Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token);
    async Task<(LocalEntryPhase Phase,ushort Character,long Revision)> ReadSelectedLeaseAsync(Guid owner,long epoch,CancellationToken token)
    {
        var account=await ReadLocalEntryAsync(owner,epoch,token);
        if(account.Selected is not {} selected)throw new LocalEntryLeaseException();
        return (account.Phase,selected.Id,selected.Revision);
    }
    Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
        =>Task.FromResult(!expected.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name)));
    ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
        LocalCharacterTemplate template,uint created,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareDeleteAsync(LocalAccountSnapshot expected,ushort character,CancellationToken token) =>
        throw new NotSupportedException("This store cannot delete characters");
    ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        bool releaseOwner,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        ImmutableArray<LocalQuestDefinition> definitions,CancellationToken token) =>
        throw new NotSupportedException("This store cannot atomically save town position and range arrival");
    Task ReleaseOwnerAsync(Guid owner,CancellationToken token);
}
public sealed class LocalEntryLeaseException : Exception;
public sealed class LocalEntryNameTakenException : Exception;
public sealed class LocalEntryCapacityException : Exception;
public sealed class LocalEntryDailyLimitException : Exception;
public sealed class LocalEntryPersistenceException(string phase,Exception inner) : Exception("Local entry storage failed during "+phase,inner)
{ public string Phase { get; }=phase; }

public static class LocalEntryRules
{
    // 025615 conn143 N23/N24: CH55 has its own spawn, not the Seria menu's 117/1.
    public static LocalTownPoint WulingSpawn {get;}=new(117,0,474,234,0);
    // 五陵街道的已确认传送落点，区别于频道选角所在的旅馆。
    public static LocalTownPoint WulingStreet {get;}=new(117,1,898,255,5);
    public const int MaximumCharacters=LocalCharacterSlots.MaximumCapacity;
    public const long InitialRevivalCoins=10;
    public static bool ValidName(string? name)
    {
        if(string.IsNullOrEmpty(name))return false;
        int count=0;
        foreach(var rune in name.EnumerateRunes())
        {if(Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) || rune.Value==0xFFFD || ++count>30)return false;}
        return count is >=2 and <=30;
    }
    // The local policy folds ASCII only, matching SQLite's NOCASE behavior;
    // non-ASCII spelling is preserved rather than inventing a locale-specific rule.
    public static string NameKey(string name)=>string.Create(name.Length,name,static (target,source)=>
    {for(int i=0;i<source.Length;i++)target[i]=source[i] is >= 'A' and <= 'Z'?(char)(source[i]+('a'-'A')):source[i];});
    public static bool Owns(LocalAccountSnapshot state,Guid owner)=>Owns(state,owner,LocalAccountContext.Current);
    // Operators run outside the target session's execution context, so they must name the account they target.
    public static bool Owns(LocalAccountSnapshot state,Guid owner,string account)=>state.Account==account
        && state.OwnerGuid==owner && state.Epoch>0 && state.Phase!=LocalEntryPhase.Exited;
    public static bool CanManageRoster(LocalAccountSnapshot state)=>state.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList;
    public static bool CanSelect(LocalAccountSnapshot state,ushort index)=>state.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList
        && index<state.Characters.Length;
    public static bool CanRejectEmptyRosterProbe(LocalAccountSnapshot state)=>state.Phase==LocalEntryPhase.CharacterList
        && state.Characters.IsEmpty && state.EmptyRosterProbe;
    public static bool CanTownSync(LocalAccountSnapshot state)=>state.Selected!=null
        && state.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;
    public static bool CanPosition(LocalAccountSnapshot state,LocalPositionCommand command)=>state.Selected!=null
        && state.Phase==LocalEntryPhase.TownReady && ValidPosition(command);
    public static bool ValidPosition(LocalPositionCommand command)=>command.GridDirection is >=1 and <=9;
    public static bool CanRejectPendingQuest(LocalAccountSnapshot state)=>CanTownSync(state);
}

/// <summary>One local account and the character/town entry loop only. No inventory, skill, quest or shop migration.</summary>
public sealed class LocalEntryExecutor(ILocalEntryStore store,ILocalCharacterTemplates templates,ILocalTownRoutes? towns=null,
    ILocalQuestCatalog? quests=null,ILocalOculusCatalog? oculus=null,LocalOzmaGuide? guide=null,
    Func<ushort,bool>? guildMember=null) : ICommandExecutor
{
    private readonly FoundationExecutor _foundation=new();
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalRaidBind or LocalRaidPark or LocalRaidCredit)
            return await LocalRaidTeam.ExecuteAsync(command,context,store,guide,token);
        if(command is LocalRaidCommand raid)return await LocalRaid.ExecuteAsync(store,raid,context,token,guide);
        if(command is LocalRaidAuctionCommand auction)return await auction.ExecuteAsync(store,context,guide,token);
        if(command is LocalOrdinaryPartyCreateCommand createParty)return await LocalOrdinaryParty.CreateAsync(store,createParty,context,token);
        if(command is LocalPartyLeaveCommand leave)return await LocalPartyLeave.ExecuteAsync(store,oculus,leave,context,token);
        if(command is ObserveFrameCommand)return await _foundation.ExecuteAsync(command,context,token);
        var existing=context.Snapshot.Get<LocalAccountSnapshot>();
        var before=existing ?? LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalEntryStatus status,string? phase=null)=>new("LocalEntry",new LocalEntryOutcome(status,before,FailurePhase:phase));
        if(command is LocalLoginCommand login)
        {
            if(existing!=null)return Result(LocalEntryStatus.InvalidPhase);
            if(!Enum.IsDefined(login.Channel))return Result(LocalEntryStatus.Invalid);
            try{return Prepared(await store.PrepareLoginAsync(context.SessionId,token),before,LocalEntryStatus.LoggedIn,channel:new(login.Channel));}
            catch(LocalEntryPersistenceException ex){return Result(LocalEntryStatus.PersistenceFailure,ex.Phase);}
        }
        if(existing==null)return Result(LocalEntryStatus.InvalidPhase);
        if(!LocalEntryRules.Owns(before,context.SessionId))return Result(LocalEntryStatus.LeaseLost);
        try
        {
            var channel=context.Snapshot.Get<LocalChannelState>() ?? new(LocalChannelKind.Town);
            LocalAccountSnapshot current;
            if(channel.Kind==LocalChannelKind.Town && command is (LocalPositionCommand or LocalMotionCommand)
                &&before is {Phase:LocalEntryPhase.TownReady,Selected:{} moving})
            {
                // Ordinary motion uses the published character. A changed destination is fenced again at commit.
                var lease=await store.ReadSelectedLeaseAsync(context.SessionId,before.Epoch,token);
                token.ThrowIfCancellationRequested();
                if(lease!=(before.Phase,moving.Id,moving.Revision))return Result(LocalEntryStatus.LeaseLost);
                current=before;
            }
            else
            {
                current=await store.ReadLocalEntryAsync(context.SessionId,before.Epoch,token);
                token.ThrowIfCancellationRequested();
            }
            bool duel=channel.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
            bool raidChannel=LocalRaid.IsLobby(channel.Kind);
            bool oculusChannel=channel.Kind==LocalChannelKind.Oculus;
            bool arcade=context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcadeRun && arcadeRun.BelongsTo(before);
            switch(command)
            {
                case LocalEmptyRosterProbeCommand:
                    if(!LocalEntryRules.CanRejectEmptyRosterProbe(before))return Result(LocalEntryStatus.InvalidPhase);
                    return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.EmptyRosterProbeRejected,before with {EmptyRosterProbe=false},ApplyState:true));
                case LocalAccountInfoCommand:
                    if(before.Cera!=current.Cera || before.AssetRevision!=current.AssetRevision || before.Premium!=current.Premium
                        || !LocalFateExchangeRules.Same(before.Exchange,current.Exchange))return Result(LocalEntryStatus.LeaseLost);
                    return Result(LocalEntryStatus.AccountInfo);
                case LocalHeartbeatCommand:return Result(LocalEntryStatus.Heartbeat);
                case LocalSaveHotkeysCommand hotkeys:
                    if(hotkeys.Keys.IsDefaultOrEmpty || hotkeys.Keys.Length>=1400)return Result(LocalEntryStatus.Invalid);
                    if(current.Hotkeys.AsSpan().SequenceEqual(hotkeys.Keys.AsSpan()))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {Hotkeys=hotkeys.Keys},false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalSaveGameOptionsCommand options:
                    if(options.Options.IsDefault || options.Options.Length!=372)return Result(LocalEntryStatus.Invalid);
                    if(current.GameOptions.AsSpan().SequenceEqual(options.Options.AsSpan()))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {GameOptions=options.Options},false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalDuelChannelInfoCommand:
                    // The selector is a read of the current owner, not a channel
                    // transfer or a PvP admission. Do not save/reset the character.
                    return Result((before.Phase==LocalEntryPhase.TownReady || duel && channel.Ready) && before.Selected!=null
                        && (context.Snapshot.Get<LocalDungeonState>()?.Phase is null or LocalDungeonPhase.Idle)
                        ? LocalEntryStatus.DuelChannelInfo : LocalEntryStatus.DuelChannelInfoUnavailable);
                case LocalRejectQuestCommand quest:
                    if(!LocalEntryRules.CanRejectPendingQuest(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(quest.QuestId is 0 or >=30000)return Result(LocalEntryStatus.Invalid);
                    // Observe the durable owner lease above, but do not prepare
                    // a transaction, publish state or pretend to accept a quest.
                    return Result(LocalEntryStatus.PendingQuestRejected);
                case LocalNameCheckCommand check:
                    if(!LocalEntryRules.CanManageRoster(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(!LocalEntryRules.ValidName(check.Name))return Result(LocalEntryStatus.Invalid);
                    return Result(await store.IsLocalNameAvailableAsync(current,check.Name,token)?LocalEntryStatus.NameAvailable:LocalEntryStatus.NameTaken);
                case LocalListCommand:
                    if(!LocalEntryRules.CanManageRoster(before))return Result(LocalEntryStatus.InvalidPhase);
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token),before,LocalEntryStatus.List,channel:channel with {Ready=false,Position=null});
                case LocalCreateCommand create:
                    if(before.Phase!=LocalEntryPhase.CharacterList)return Result(LocalEntryStatus.InvalidPhase);
                    if(!LocalEntryRules.ValidName(create.Name) || create.Job>15 || create.GrowType>5)return Result(LocalEntryStatus.Invalid);
                    if(current.Characters.Length>=LocalCharacterSlots.Capacity(current.Premium))return Result(LocalEntryStatus.CapacityReached);
                    if(current.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(create.Name)))return Result(LocalEntryStatus.NameTaken);
                    var template=templates.Get(create.Job,create.GrowType);
                    if(template==null || template.Job!=create.Job || template.Gameplay.Progression.GrowType!=create.GrowType)
                        return Result(LocalEntryStatus.JobUnavailable);
                    uint created=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    return Prepared(await store.PrepareCreateAsync(before,create.Name,template,created,token),before,LocalEntryStatus.Created,
                        createdName:create.Name);
                case LocalDeleteCommand delete:
                    if(before.Phase!=LocalEntryPhase.CharacterList)return Result(LocalEntryStatus.InvalidPhase);
                    if(delete.DisplayIndex>=before.Characters.Length)return Result(LocalEntryStatus.DeleteRejected,"Index");
                    var doomed=before.Characters[delete.DisplayIndex];
                    if(!string.Equals(doomed.Name,delete.Name,StringComparison.Ordinal)
                        ||current.Characters.All(c=>c.Id!=doomed.Id))return Result(LocalEntryStatus.DeleteRejected,"Name");
                    try{return Prepared(await store.PrepareDeleteAsync(before,doomed.Id,token),before,LocalEntryStatus.Deleted);}
                    catch(LocalEntryPersistenceException ex){return Result(LocalEntryStatus.DeleteRejected,ex.Phase);}
                case LocalSelectCommand select:
                    if(!LocalEntryRules.CanSelect(before,select.DisplayIndex))return Result(LocalEntryStatus.InvalidPhase);
                    var displayed=before.Characters[select.DisplayIndex];
                    var selected=current.Characters.FirstOrDefault(c=>c.Id==displayed.Id);
                    if(selected==null || selected.Revision!=displayed.Revision)return Result(LocalEntryStatus.LeaseLost);
                    if(LocalCharacterRenameRules.State(selected).Pending)return Result(LocalEntryStatus.InvalidPhase);
                    if(raidChannel&&!LocalRaid.Eligible(channel.Kind,selected))return Result(LocalEntryStatus.RaidSelectionUnavailable);
                    if(duel && selected.Level<LocalDuelEntryRules.MinimumLevel
                        &&!(channel.Kind==LocalChannelKind.RankedDuel&&LocalDuelStory.HasLesson(selected,quests)))return Result(LocalEntryStatus.Invalid);
                    if(oculusChannel&&(!LocalOculusLobbyRules.Eligible(selected)||LocalOculusLobbyRules.RecruitPoint(oculus) is null))
                        return Result(LocalEntryStatus.OculusSelectionUnavailable);
                    bool wuling=select.WulingChannel && channel.Kind==LocalChannelKind.Town && !LocalTutorialRules.Pending(selected)
                        && towns?.AllowsPosition(selected,LocalEntryRules.WulingSpawn)==true;
                    if(wuling)
                    {
                        var spawn=LocalEntryRules.WulingSpawn;
                        if(LocalTownRules.Point(selected)!=spawn || selected.State!=0)
                        {
                            selected=selected with {Town=spawn.Town,Area=spawn.Area,X=spawn.X,Y=spawn.Y,
                                Direction=spawn.Direction,State=0,Revision=checked(selected.Revision+1)};
                            current=current with {Characters=current.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
                        }
                    }
                    // Character selection otherwise starts in the resource-backed home room.
                    // Keep the region, but leave via its resource-defined room
                    // exit rather than teleporting back to the logout coordinates.
                    else if(channel.Kind==LocalChannelKind.Town && !LocalTutorialRules.Pending(selected) && towns?.RoomEntry(selected) is {} home)
                    {
                        bool inRoom=towns.IsRoom(selected.Town,selected.Area);
                        var outdoor=LocalTownRules.Point(selected);
                        var roomReturn=towns.LoginRoomReturnPoint(selected);
                        if(!towns.IsRoom(home.Town,home.Area) || home.Direction>7
                            || !towns.AllowsPosition(selected,home)
                            || !towns.AllowsPosition(selected,outdoor)
                            ||roomReturn!=selected.RoomReturnPoint && roomReturn is {} loginExit&&(loginExit.Direction>7||towns.IsRoom(loginExit.Town,loginExit.Area)||!towns.AllowsPosition(selected,loginExit)))
                            return Result(LocalEntryStatus.Invalid);
                        if(!inRoom||roomReturn!=selected.RoomReturnPoint)
                        {
                            selected=selected with {Town=inRoom?selected.Town:home.Town,Area=inRoom?selected.Area:home.Area,
                                X=inRoom?selected.X:home.X,Y=inRoom?selected.Y:home.Y,Direction=inRoom?selected.Direction:home.Direction,
                                State=inRoom?selected.State:(byte)0,RoomReturnPoint=roomReturn,
                                Revision=checked(selected.Revision+1)};
                            current=current with {Characters=current.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
                        }
                    }
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.Selected,Selected=selected},false,token),before,LocalEntryStatus.Selected,
                        channel:channel with {Ready=false,DuelActorBound=false,Position=null,LastTransition=null,WulingChannel=wuling,
                            SelectionGeneration=checked(channel.SelectionGeneration+1)});
                case LocalTownSyncCommand sync:
                    if(!LocalEntryRules.CanTownSync(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(duel && arcade)return Result(LocalEntryStatus.TownSyncIgnored);
                    // Duel lobby admission never promotes the durable town phase:
                    // durable town writes, shops and dungeon entry remain unavailable.
                    if(duel)return new("LocalEntry",new LocalEntryOutcome(channel.Ready?LocalEntryStatus.DuelReady:LocalEntryStatus.DuelLoading,before)
                        {Channel=channel with {Ready=true,DuelActorBound=channel.Ready,
                            Position=channel.Ready?channel.Position:LocalDuelEntryRules.Spawn(channel.Kind)}});
                    if(sync.BootstrapOnly && before.Selected is { } pending && LocalTutorialRules.Pending(pending)
                                                && (before.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))return Result(LocalEntryStatus.TownSyncIgnored);
                    if(before.Phase==LocalEntryPhase.TownReady)return Result(LocalEntryStatus.AlreadyTownReady);
                    var phase=before.Phase==LocalEntryPhase.Selected?LocalEntryPhase.TownLoading:LocalEntryPhase.TownReady;
                    if(raidChannel)
                        return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                            phase==LocalEntryPhase.TownLoading?LocalEntryStatus.TownLoading:LocalEntryStatus.TownReady,
                            channel:channel with {Ready=phase==LocalEntryPhase.TownReady,Position=channel.Position??LocalRaid.Spawn(channel.Kind)});
                    if(oculusChannel)
                    {
                        var recruit=LocalOculusLobbyRules.RecruitPoint(oculus);
                        if(recruit is null||!LocalOculusLobbyRules.Eligible(before.Selected!))return Result(LocalEntryStatus.InvalidPhase);
                        return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                            phase==LocalEntryPhase.TownLoading?LocalEntryStatus.OculusLoading:LocalEntryStatus.OculusReady,
                            channel:channel with {Ready=phase==LocalEntryPhase.TownReady,Position=channel.Position??recruit});
                    }
                    return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                        phase==LocalEntryPhase.TownLoading?LocalEntryStatus.TownLoading:LocalEntryStatus.TownReady);
                case LocalPositionCommand position:
                    if(!LocalEntryRules.ValidPosition(position))return Result(LocalEntryStatus.Invalid);
                    if(duel)return MoveDuel(position.X,position.Y);
                    if(raidChannel)return LocalRaid.Move(before,channel,position.X,position.Y);
                    if(oculusChannel)return MoveOculus(position.X,position.Y);
                    if(!LocalEntryRules.CanPosition(before,position))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns!=null && !towns.AllowsMovement(before.Selected!,LocalTownRules.Point(before.Selected!) with {X=position.X,Y=position.Y}))
                        return Result(LocalEntryStatus.Invalid);
                    // Native35 and623 use the same grid-axis producer. Scene
                    // projection direction is updated by a confirmed transition,
                    // never by treating this movement axis as facing.
                    var moved=before.Selected! with {X=position.X,Y=position.Y,WireTail=position.WireTail,Revision=checked(before.Selected!.Revision+1)};
                    return await SaveTown(moved,LocalEntryStatus.PositionSaved);
                case LocalMotionCommand motion:
                    if(!LocalTownRules.ValidMotion(motion))return Result(LocalEntryStatus.Invalid);
                    if(duel)return MoveDuel(motion.X,motion.Y);
                    if(raidChannel)return LocalRaid.Move(before,channel,motion.X,motion.Y);
                    if(oculusChannel)return MoveOculus(motion.X,motion.Y);
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    if(!towns.AllowsMovement(before.Selected!,LocalTownRules.Point(before.Selected!) with {X=motion.X,Y=motion.Y}))return Result(LocalEntryStatus.Invalid);
                    // Native35 and623 share the 1..9 grid axis; never store it in scene direction.
                    return await SaveTown(before.Selected! with {X=motion.X,Y=motion.Y,WireTail=motion.Speed,
                        Revision=checked(before.Selected!.Revision+1)},LocalEntryStatus.MotionSaved);
                case LocalTownChangeCommand change:
                    if(!LocalTownRules.ValidChangeFields(change))return Result(LocalEntryStatus.Invalid);
                    if(raidChannel)
                    {
                        var activeRaid=context.Snapshot.Get<LocalRaidState>();
                        if(activeRaid is {ValidClassic:true}&&(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(before)==true))return Result(LocalEntryStatus.InvalidPhase);
                        return LocalRaid.ChangeArea(before,channel,change,activeRaid);
                    }
                    // Oculus lobby transitions must use the channel projection
                    // and the current party; never fall through to SaveTown.
                    if(oculusChannel)
                    {
                        if(!channel.Ready||channel.Position is not {} oculusOrigin
                            ||before.Phase!=LocalEntryPhase.TownReady||before.Selected is not {} oculusCharacter
                            ||context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle))
                            return Result(LocalEntryStatus.InvalidPhase);
                        if(change.NativeNpc||change.TransitionKind!=0||change.TargetNpcId!=0
                            ||oculusOrigin.Town!=81||change.Town!=81||!LocalOculusLobbyRules.Eligible(oculusCharacter))
                            return Result(LocalEntryStatus.Invalid);
                        var oculusTarget=new LocalTownPoint(81,change.Area,change.X,change.Y,change.Direction);
                        bool sameOrigin=change.PreviousTown==oculusOrigin.Town&&change.PreviousArea==oculusOrigin.Area;
                        bool replay=channel.LastTransition is {} previous&&previous.CharacterId==oculusCharacter.Id
                            &&previous.To==oculusTarget&&oculusOrigin==oculusTarget
                            &&previous.From.Town==change.PreviousTown&&previous.From.Area==change.PreviousArea;
                        var routeOrigin=replay?channel.LastTransition!.From:oculusOrigin;
                        // 城镇步行只接受已核实的固定落点；重复请求沿用上次来源与落点，不重新授权新目标。
                        if(LocalOculusLobbyRules.AllowsTownWalk(oculusOrigin.Town,routeOrigin.Area,oculusTarget))
                        {
                            if(towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                            if(!sameOrigin&&!replay
                                ||!towns.AllowsPosition(oculusCharacter,routeOrigin)
                                ||!towns.AllowsPosition(oculusCharacter,oculusTarget))
                                return Result(LocalEntryStatus.Invalid);
                            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusAreaChanged,before)
                                {Channel=channel with {Position=oculusTarget,LastTransition=replay?channel.LastTransition:
                                    new(oculusCharacter.Id,oculusOrigin,oculusTarget,false)}});
                        }
                        if(oculusOrigin.Area is not (1 or 2)||change.Area is not (1 or 2))return Result(LocalEntryStatus.Invalid);
                        var party=context.Snapshot.Get<LocalOculusState>();
                        bool currentParty=party?.Current(before,channel)==true;
                        var completed=context.Snapshot.Get<LocalDungeonSettlementState>();
                        bool endedExit=currentParty&&change.Area==1&&(party!.Phase==LocalOculusPhase.Failed
                            ||party.Phase==LocalOculusPhase.Cleared&&completed is {ResultSent:true}
                                &&completed.RunId==party.PartyId&&completed.Exited(before,
                                    context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty));
                        if(!endedExit&&(currentParty&&party!.Phase!=LocalOculusPhase.Recruiting
                            ||(oculusOrigin.Area==2||change.Area==2)&&(!currentParty||party!.Phase!=LocalOculusPhase.Recruiting)))
                            return Result(LocalEntryStatus.InvalidPhase);
                        var expectedPoint=change.Area==1?LocalOculusLobbyRules.RecruitPoint(oculus)
                            :LocalOculusLobbyRules.WaitingPoint(oculus,party!.Mode);
                        if(expectedPoint is null||towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                        // The resource supplies town/area/X/Y, not facing. The
                        // command's already validated native facing is retained;
                        // direction5 is only the initial local spawn projection.
                        if(oculusTarget.Town!=expectedPoint.Town||oculusTarget.Area!=expectedPoint.Area
                            ||oculusTarget.X!=expectedPoint.X||oculusTarget.Y!=expectedPoint.Y)
                            return Result(LocalEntryStatus.Invalid);
                        if(!sameOrigin&&!replay||sameOrigin&&oculusOrigin.Area==oculusTarget.Area
                            &&(oculusOrigin.X!=oculusTarget.X||oculusOrigin.Y!=oculusTarget.Y))
                            return Result(LocalEntryStatus.Invalid);
                        if(!towns.AllowsPosition(oculusCharacter,routeOrigin)||!towns.AllowsPosition(oculusCharacter,oculusTarget))
                            return Result(LocalEntryStatus.Invalid);
                        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusAreaChanged,before)
                            {Channel=channel with {Position=oculusTarget,LastTransition=replay?channel.LastTransition:
                                new(oculusCharacter.Id,oculusOrigin,oculusTarget,false)}});
                    }
                    if(duel)
                    {
                        if(arcade)return Result(LocalEntryStatus.InvalidPhase);
                        if(channel.Kind!=LocalChannelKind.RankedDuel || !channel.Ready || channel.Position is not {} duelOrigin
                            || before.Phase!=LocalEntryPhase.Selected || before.Selected is null)
                            return Result(LocalEntryStatus.InvalidPhase);
                        if(change.NativeNpc || change.TransitionKind!=0 || change.TargetNpcId!=0
                            || duelOrigin.Town!=10 || change.Town!=10)
                            return Result(LocalEntryStatus.Invalid);
                        var duelTarget=new LocalTownPoint(10,change.Area,change.X,change.Y,change.Direction);
                        bool sameOrigin=change.PreviousTown==duelOrigin.Town && change.PreviousArea==duelOrigin.Area;
                        bool replay=channel.LastTransition is {} previous && previous.CharacterId==before.Selected.Id
                            && previous.To==duelTarget && duelOrigin==duelTarget
                            && previous.From.Town==change.PreviousTown && previous.From.Area==change.PreviousArea;
                        if(!sameOrigin && !replay)return Result(LocalEntryStatus.Invalid);
                        if(towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                        var routeOrigin=replay?channel.LastTransition!.From:duelOrigin;
                        bool arcadeButton=duelTarget==LocalDuelEntryRules.ArcadeEntrance;
                        // The explicit Arcade button is a shortcut. Ordinary exits
                        // must instead follow the directed PVF roads, including 4->1.
                        bool routeAllowed=arcadeButton
                            ?LocalDuelStory.AllowsPosition(towns,before.Selected,channel.Kind,routeOrigin,quests)
                                &&LocalDuelStory.AllowsPosition(towns,before.Selected,channel.Kind,duelTarget,quests)
                            :towns.AllowsTransition(before.Selected,routeOrigin,duelTarget);
                        if(!routeAllowed)return Result(LocalEntryStatus.Invalid);
                        return new("LocalEntry",new LocalEntryOutcome(arcadeButton?LocalEntryStatus.DuelArcadeEntrance:LocalEntryStatus.DuelAreaChanged,before)
                            {Channel=channel with {Position=duelTarget,LastTransition=replay?channel.LastTransition:new(before.Selected.Id,duelOrigin,duelTarget,false)}});
                    }
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    var origin=LocalTownRules.Point(before.Selected!);
                    bool guildHall=LocalTownRules.GuildHallEntry(change);
                    // CH55 的 chn_Gate_xian.map 共用旅馆门，PVF 原始出口 1/1 是旧城镇。
                    bool wulingExit=channel.WulingChannel && change is {PreviousTown:117,PreviousArea:0,Town:1,Area:1,
                        TransitionKind:0,TargetNpcId:0,NativeNpc:false};
                    var target=wulingExit?LocalEntryRules.WulingStreet:guildHall?LocalTownRules.GuildHall:
                        new LocalTownPoint((ushort)change.Town,change.Area,change.X,change.Y,change.Direction);
                    var declared=new LocalTownPoint((ushort)change.PreviousTown,change.PreviousArea,0,0,0);
                    // 原生教程退出时，C42 与原地 C36 可连续到达。已提交的落点无需再切区；
                    // 原地回显不授予道路许可，回城确认仍需 C35 或教程阶段 31 后的 C120。
                    if(change is {NativeZeroTail:true,NativeNpc:false,TransitionKind:0,TargetNpcId:0}
                        && origin==target && LocalTownRules.SameArea(origin,declared)
                        && before.Selected!.Gameplay.Tutorial is {Completed:true} completedOpening && completedOpening.ReturnPoint==target
                        && context.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle}
                        && context.Snapshot.Get<LocalTownRecovery>() is {TutorialReturn:true,SelectorOnly:false} recovery
                        && recovery.Current(before) && towns.AllowsPosition(before.Selected,target))
                        return Result(LocalEntryStatus.TutorialReturnEcho);
                    if(LocalTownRules.Replay(before,target,declared,false,change.TransitionKind,change.TargetNpcId,change.NativeNpc))
                        return !change.NativeNpc || towns.AllowsNpcTransition(before.LastSceneTransition!.From,target,before.Selected!,change.TargetNpcId)
                            ?Result(LocalEntryStatus.TownAreaReplay):Result(LocalEntryStatus.Invalid);
                    bool allowed=wulingExit?towns.AllowsPosition(before.Selected!,origin)&&towns.AllowsPosition(before.Selected!,target)
                        :guildHall?guildMember?.Invoke(before.Selected!.Id)==true&&towns.AllowsPosition(before.Selected!,target)
                        :change.NativeNpc?towns.AllowsNpcTransition(origin,target,before.Selected!,change.TargetNpcId)
                        // 道路、NPC 菜单和司南落点由客户端按 PVF 决定，这里只核对目标区域的等级和任务条件。
                        // 公会大厅只能走上面的会员分支进入。
                        :(target.Town!=LocalTownRules.GuildHall.Town||origin.Town==target.Town)
                            &&target.Direction<=7&&towns.AllowsPosition(before.Selected!,target);
                    if(!LocalTownRules.SameArea(origin,declared) || !allowed)return Result(LocalEntryStatus.Invalid);
                    if(target.Town==133 && !(origin.Town==133
                        ? towns.AllowsTransition(before.Selected!,origin,target)
                        : towns.AllowsSeriaWarp(before.Selected!,origin,target,change.TransitionKind)))
                        return Result(LocalEntryStatus.Invalid);
                    var returnPoint=towns.IsRoom(target.Town,target.Area) && towns.RecordsRoomReturnFrom(origin.Town,origin.Area)
                        ?LocalTownRules.RoomOrigin(before.Selected!,towns):before.Selected!.RoomReturnPoint;
                    return await SaveTown(before.Selected! with {Town=target.Town,Area=target.Area,X=target.X,Y=target.Y,
                        Direction=target.Direction,State=0,RoomReturnPoint=returnPoint,Revision=checked(before.Selected!.Revision+1)},LocalEntryStatus.TownAreaChanged);
                case LocalRoomReturnCommand:
                    if(raidChannel)return Result(LocalEntryStatus.InvalidPhase);
                    if(oculusChannel)
                    {
                        // 洞察频道没有定居城镇：赛丽亚房间(81/1)的出门只更新频道位置，按固定步行落点回旅馆或入口。
                        if(!channel.Ready||channel.Position is not {} oculusRoom||oculusRoom.Town!=81
                            ||before.Phase!=LocalEntryPhase.TownReady||before.Selected is not {} oculusReturner
                            ||context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle)
                            ||!LocalOculusLobbyRules.Eligible(oculusReturner))
                            return Result(LocalEntryStatus.InvalidPhase);
                        LocalTownPoint? oculusExit=null;
                        foreach(var candidate in new[]{new LocalTownPoint(81,0,445,377,5),new LocalTownPoint(81,3,822,193,5)})
                            if(LocalOculusLobbyRules.AllowsTownWalk(oculusRoom.Town,oculusRoom.Area,candidate)){oculusExit=candidate;break;}
                        if(oculusExit is null||towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                        if(!towns.AllowsPosition(oculusReturner,oculusRoom)||!towns.AllowsPosition(oculusReturner,oculusExit))
                            return Result(LocalEntryStatus.Invalid);
                        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusRoomReturned,before)
                            {Channel=channel with {Position=oculusExit,LastTransition=new(oculusReturner.Id,oculusRoom,oculusExit,false)}});
                    }
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    var resident=before.Selected!;
                    var room=LocalTownRules.Point(resident);
                    if(!towns.IsRoom(room.Town,room.Area))
                    {
                        if(before.LastSceneTransition is {RoomReturn:true} prior && prior.CharacterId==resident.Id
                            && LocalTownRules.SameArea(room,prior.To))return Result(LocalEntryStatus.RoomReturnReplay);
                        return Result(LocalEntryStatus.InvalidPhase);
                    }
                    var exit=channel.WulingChannel && room is {Town:38,Area:1}
                        ?LocalEntryRules.WulingStreet:resident.RoomReturnPoint;
                    if(exit!=null && (towns.IsRoom(exit.Town,exit.Area) || exit.Direction>7
                        || !towns.AllowsPosition(resident,exit)))
                        return Result(LocalEntryStatus.Invalid);
                    exit ??=towns.RoomExit(room.Town,room.Area,resident.Level);
                    if(exit==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    return await SaveTown(resident with {Town=exit.Town,Area=exit.Area,X=exit.X,Y=exit.Y,
                        Direction=exit.Direction,State=0,Revision=checked(resident.Revision+1)},LocalEntryStatus.RoomReturned);
                case LocalReturnCommand:
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token),before,LocalEntryStatus.Returned,channel:channel with {Ready=false,Position=null});
                case LocalExitCommand:
                    // Opcode 3's one-byte reason is opaque; the original client sends 00.
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.Exited,OwnerGuid=Guid.Empty,Selected=null},true,token),before,LocalEntryStatus.Exited);
                default:return await _foundation.ExecuteAsync(command,context,token);
            }
            CommandEffect MoveDuel(ushort x,ushort y)
            {
                if(!channel.Ready || channel.Position is not {} origin || before.Phase!=LocalEntryPhase.Selected || before.Selected==null)
                    return Result(LocalEntryStatus.InvalidPhase);
                // Native local Arcade owns battlefield coordinates. Preserve the
                // remembered lobby point until its confirmed room-leave event.
                if(arcade)return Result(LocalEntryStatus.DuelMovementObserved);
                if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                var point=origin with {X=x,Y=y};
                if(!LocalDuelStory.AllowsPosition(towns,before.Selected,channel.Kind,point,quests))return Result(LocalEntryStatus.Invalid);
                // Only the channel owner projection moves. The persisted town,
                // return point, character revision and account phase stay intact.
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.DuelMovementObserved,before)
                    {Channel=channel with {Position=point}});
            }
            CommandEffect MoveOculus(ushort x,ushort y)
            {
                if(!channel.Ready||channel.Position is not {} origin||before.Phase!=LocalEntryPhase.TownReady
                    ||before.Selected is not {} character)return Result(LocalEntryStatus.InvalidPhase);
                if(origin.Area==2&&context.Snapshot.Get<LocalOculusState>()?.Current(before,channel)!=true)
                    return Result(LocalEntryStatus.InvalidPhase);
                if(towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                var point=origin with {X=x,Y=y};
                if(!LocalOculusLobbyRules.Eligible(character)||origin.Town!=81||origin.Area is not (1 or 2)
                    ||!towns.AllowsPosition(character,point))return Result(LocalEntryStatus.Invalid);
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusMovementObserved,before)
                    {Channel=channel with {Position=point}});
            }
            async ValueTask<CommandEffect> SaveTown(LocalCharacter character,LocalEntryStatus status)
            {
                // 首次从传送阵进入和赛丽亚房间返回都要核对账号报名。镇内移动不额外查库。
                if(character.Town==133&&before.Selected!.Town!=133
                    &&(store is not ILocalBladeFestivalStore festival||
                        !(await festival.ReadBladeBookAsync(before,token)).Book.Member(before.Selected)))
                    return Result(LocalEntryStatus.Invalid);
                var definitions=quests is null?ImmutableArray<LocalQuestDefinition>.Empty:LocalQuestTownRange.Eligible(before.Selected!,quests);
                var arrived=LocalQuestTownRange.Advance(before.Selected!,character,definitions,towns);
                bool rangeChanged=!ReferenceEquals(arrived,character);
                // Repeated C35 / C623 idle samples still acknowledge arrival and
                // resurrection. Only skip the write after route and quest checks.
                if(!rangeChanged&&status is LocalEntryStatus.PositionSaved or LocalEntryStatus.MotionSaved
                    &&before.Selected is {} old&&current.Selected is {} saved
                    &&saved.Id==old.Id&&saved.Revision==old.Revision&&current.Phase==before.Phase
                    &&character.X==old.X&&character.Y==old.Y&&character.WireTail==old.WireTail)
                    return Result(status);
                character=arrived;
                var next=before with {Selected=character,Characters=before.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
                var write=rangeChanged?await store.PrepareTownArrivalAsync(before,next,definitions,token)
                    :await store.PrepareSaveAsync(before,next,false,token);
                return Prepared(write,before,status,
                    command is LocalTownChangeCommand transition?transition.TransitionKind:(byte)0,
                    command is LocalTownChangeCommand npcTransition?npcTransition.TargetNpcId:0,
                    nativeNpc:command is LocalTownChangeCommand {NativeNpc:true});
            }
        }
        catch(LocalEntryLeaseException){return Result(LocalEntryStatus.LeaseLost);}
        catch(LocalEntryNameTakenException){return Result(LocalEntryStatus.NameTaken);}
        catch(LocalEntryCapacityException){return Result(LocalEntryStatus.CapacityReached);}
        catch(LocalEntryDailyLimitException){return Result(LocalEntryStatus.DailyCreateLimitReached);}
        catch(LocalEntryPersistenceException ex){return Result(LocalEntryStatus.PersistenceFailure,ex.Phase);}
    }
    private static CommandEffect Prepared(IPreparedLocalEntryWrite write,LocalAccountSnapshot before,LocalEntryStatus status,
        byte transitionKind=0,uint targetNpcId=0,LocalChannelState? channel=null,bool nativeNpc=false,string? createdName=null)
    {
        try{return new("LocalEntry",Prepared:new LocalPrepared(write,before,status,transitionKind,targetNpcId,channel,nativeNpc,createdName));}
        catch{write.Dispose();throw;}
    }
    private sealed class LocalPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalEntryWrite _write;
        private readonly LocalAccountSnapshot _before;
        private int _disposed;
        public CommandEffect Success { get; }
        public LocalPrepared(IPreparedLocalEntryWrite write,LocalAccountSnapshot before,LocalEntryStatus status,byte transitionKind,uint targetNpcId,LocalChannelState? channel,bool nativeNpc,string? createdName)
        {
            _write=write;_before=before;
            var next=write.Proposed;
            ushort candidate=0;
            if(createdName!=null)
            {
                var created=next.Characters.Single(c=>c.Name==createdName);
                if(LocalBladeStory.IsBlade(created)&&LocalFestivalCalendar.Active(368))candidate=created.Id;
            }
            else if(next.Phase==LocalEntryPhase.CharacterList&&before.NewBladeCandidateId!=0
                &&next.Characters.Any(c=>c.Id==before.NewBladeCandidateId))
                candidate=before.NewBladeCandidateId;
            // A source-confirmed once-per-empty-roster probe is connection state, not character data.
            bool probe=status is LocalEntryStatus.List or LocalEntryStatus.Created or LocalEntryStatus.Returned
                ? next.Characters.IsEmpty : next.Phase==LocalEntryPhase.CharacterList && before.EmptyRosterProbe;
            var trace=status is LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
                ? new LocalSceneTransition(next.Selected!.Id,LocalTownRules.Point(before.Selected!),LocalTownRules.Point(next.Selected),status==LocalEntryStatus.RoomReturned)
                    {TransitionKind=transitionKind,TargetNpcId=targetNpcId,NativeNpc=nativeNpc}
                : status is LocalEntryStatus.PositionSaved or LocalEntryStatus.MotionSaved or LocalEntryStatus.TownLoading or LocalEntryStatus.TownReady
                    or LocalEntryStatus.OculusLoading or LocalEntryStatus.OculusReady or LocalEntryStatus.OptionsSaved
                    ? before.LastSceneTransition : null;
            Success=new("LocalEntry",new LocalEntryOutcome(status,next with
                {EmptyRosterProbe=probe,LastSceneTransition=trace,NewBladeCandidateId=candidate},ApplyState:true){Channel=channel});
        }
        public CommandEffect? Commit()
        {
            try{_write.Commit();return null;}
            catch(LocalEntryPersistenceException ex){Dispose();return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.PersistenceFailure,_before,FailurePhase:ex.Phase));}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
