using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangCompass(ushort Slot,uint Template,string Identity,ImmutableArray<byte> Core)
{
    public bool Matches(LocalWeiyangCompass other)=>Slot==other.Slot&&Template==other.Template&&Identity==other.Identity
        &&Core.AsSpan().SequenceEqual(other.Core.AsSpan());
    public bool Usable=>Slot<100&&Template==490015175&&!string.IsNullOrWhiteSpace(Identity)&&Core.Length==153
        &&BinaryPrimitives.ReadUInt16LittleEndian(Core.AsSpan())==Slot
        &&BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan()[2..])==Template
        &&BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan()[6..])==1
        &&Core[10] is 0 or 32&&Core[128]!=0&&Core[129]!=0&&Core.AsSpan(130,14).IndexOfAnyExcept((byte)0)<0;
}

public interface ILocalWeiyangStore
{
    Task<(ImmutableArray<LocalWeiyangCompass> Tickets,LocalAssetsSnapshot? Assets)> ReadWeiyangAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangCompass ticket,CancellationToken token);
}

public sealed record LocalWeiyangRules(ImmutableArray<LocalDungeonDefinition> Mazes)
{
    public const uint Entrance=400000187;
    public const int Gate=245;
    public const byte Count=21;
    // 100CN PVF: 89/5/3/2/1, four ordinary cells, no followers or altars.
    // Use the same shuffled round-robin allocation as PvfAdventureBuilder.
    internal LocalDungeonDefinition Freeze(uint seed)
    {
        var random=new Random(unchecked((int)seed));
        int maze=random.Next(100) switch {<89=>0,<94=>1,<97=>2,<99=>3,_=>4};
        var dungeon=Mazes[maze];
        var rooms=dungeon.Rooms.ToBuilder();
        var cells=Enumerable.Range(0,rooms.Count).Where(i=>rooms[i]!=dungeon.Start
            &&(rooms[i].X,rooms[i].Y)!=(dungeon.BossX,dungeon.BossY)).ToArray();
        if(cells.Length!=4)throw new InvalidDataException("Unexpected Weiyang population cells");
        random.Shuffle(cells);
        uint[] common=[407001205,407001206,407001208];
        for(int i=0;i<Count;i++)
        {
            int at=cells[i%cells.Length];
            var monster=new LocalDungeonMonster(common[random.Next(common.Length)],100,0)
                {NativeSpawnIndex=(uint)(10000+i/cells.Length)};
            rooms[at]=rooms[at] with {Monsters=rooms[at].Monsters.Add(monster)};
        }
        return dungeon with {Rooms=rooms.ToImmutable()};
    }
}

public sealed record LocalWeiyangCommand(byte Mode,ushort Slot):SessionCommand;
public sealed record LocalWeiyangInventoryCommand:SessionCommand;
public sealed record LocalWeiyangLobbyCommand(LocalGmSelection Target):SessionCommand;
public sealed record LocalWeiyangSelection(Guid Owner,long Epoch,ushort Character,long Generation,ushort Town,ushort Area,
    LocalWeiyangCompass? Ticket):IModuleState;
public sealed record LocalWeiyangOutcome(LocalAccountSnapshot Account,string Status,LocalWeiyangSelection? Selection=null,
    LocalWeiyangCompass? Ticket=null,LocalDungeonOutcome? Entry=null,ImmutableArray<LocalWeiyangCompass> Inventory=default):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Selection is null?[]:Entry is null?[Selection]:Entry.StateChanges.Add(Selection);
}

public sealed class LocalWeiyangExecutor(ILocalWeiyangStore store,LocalWeiyangRules? rules,ICommandExecutor inner,
    ILocalTownRoutes? towns=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalWeiyangCommand or LocalWeiyangInventoryCommand or LocalWeiyangLobbyCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalWeiyang",new LocalWeiyangOutcome(account,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character
            ||account.Phase!=LocalEntryPhase.TownReady)return Reject("Selection");
        var channel=context.Snapshot.Get<LocalChannelState>();
        try
        {
            if(command is LocalWeiyangInventoryCommand)
            {
                var (tickets,_)=await store.ReadWeiyangAsync(account,false,token);
                return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Inventory",Inventory:tickets));
            }
            if(rules is not {Mazes.Length:5}
                ||character is not {Level:100,Gameplay.Initialized:true}||character.Gameplay.Progression.Hp==0
                ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8721)==0
                ||channel is not null&&channel.Kind!=LocalChannelKind.Town
                ||context.Snapshot.Get<LocalOrdinaryPartyState>()?.Current(account,channel)==true
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
                return Reject("Scene");
            if(command is LocalWeiyangLobbyCommand warp)
            {
                // The host issues this on CH.69 only. Never make it a client-selectable C36 destination.
                var point=new LocalTownPoint(126,2,356,335,5);
                if(!warp.Target.Matches(context.SessionId,context.Snapshot)
                    ||store is not ILocalEntryStore entries||towns is null||!towns.AllowsPosition(character,point))
                    return Reject("Lobby");
                if(LocalTownRules.Point(character)==point)
                    return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.TownAreaReplay,account));
                var arrived=character with {Town=point.Town,Area=point.Area,X=point.X,Y=point.Y,Direction=point.Direction,
                    State=0,Revision=checked(character.Revision+1)};
                var destination=account with {Selected=arrived,LastSceneTransition=null,
                    Characters=account.Characters.Select(c=>c.Id==arrived.Id?arrived:c).ToImmutableArray()};
                var move=await entries.PrepareSaveAsync(account,destination,false,token);
                return new("LocalEntry",Prepared:new LobbyMove(move,Reject("Commit")));
            }
            var request=(LocalWeiyangCommand)command;
            if(request is {Mode:>2} or {Slot:>=100}||character is not {Town:126,Area:2})
                return Reject("Scene");
            var empty=new LocalWeiyangSelection(account.OwnerGuid,account.Epoch,character.Id,
                channel?.SelectionGeneration??0,character.Town,character.Area,null);
            var selected=context.Snapshot.Get<LocalWeiyangSelection>();
            if(request.Mode!=0&&(selected?.Ticket is not {} prior||(selected with {Ticket=null})!=empty||prior.Slot!=request.Slot))
                return Reject("StaleSelection");
            if(request.Mode==1)return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Removed",empty));
            var (owned,before)=await store.ReadWeiyangAsync(account,request.Mode==2,token);
            if(owned.SingleOrDefault(t=>t.Slot==request.Slot) is not {Usable:true} ticket)return Reject("Ticket");
            if(request.Mode==0)return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Selected",empty with {Ticket=ticket},ticket));
            if(before is null||!ticket.Matches(selected!.Ticket!))return Reject("Replaced");
            var now=DateTimeOffset.UtcNow;
            var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
            if(progress.Fatigue==0)return Reject("Fatigue");
            uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var definition=rules.Freeze(seed);
            var actors=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
            var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,
                LocalWeiyangRules.Gate,[],definition,seed)
            {
                RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
            };
            progress=LocalProgressionRules.ChargeFatigue(progress,now,true,cost:definition.EntryFatigueCost);
            var after=character with {Gameplay=character.Gameplay with {Progression=progress}};
            string input=JsonSerializer.Serialize(new {Source="Weiyang/v1",character.Id,run.RunId,definition.ResourceHash,
                definition.MazeIndex,seed,ticket.Slot,ticket.Template,ticket.Identity,Core=Convert.ToHexString(ticket.Core.AsSpan())});
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(),new($"weiyang-entry:{run.RunId:N}",input,"admitted"),after);
            var write=await store.PrepareWeiyangEntryAsync(account,before,after,next,ticket,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,after,next);
                var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,write.ProposedAccount,run,true)
                    {Assets=write.ProposedAssets,ActorSpace=actors.Next};
                var success=new LocalWeiyangOutcome(write.ProposedAccount,"Entered",empty,ticket,entry);
                return new("LocalWeiyang",Prepared:new Prepared(write,success,Reject("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Reject("Persistence");}
        catch(LocalEntryLeaseException){return Reject("Lease");}
        catch(InvalidDataException){return Reject("ResourceOrTicket");}
    }
    private sealed class LobbyMove(IPreparedLocalEntryWrite write,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.TownAreaChanged,
            write.Proposed with {LastSceneTransition=null},ApplyState:true));
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWeiyangOutcome success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalWeiyang",success);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
