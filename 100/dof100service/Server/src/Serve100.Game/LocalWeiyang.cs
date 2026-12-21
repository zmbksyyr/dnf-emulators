using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangCompass(ushort Slot,uint Template,string Identity,ImmutableArray<byte> Core)
{
    public const uint FirstFloor=490015175;
    public static bool IsGiftBox(uint id)=>id is 490015913 or 490015917 or 490015922 or 490016662;
    public static bool IsBoundFirstFloor(uint id)=>id is 490015177 or 490015182 or 490015187 or 490015192;
    public static bool IsSecondFloor(uint id)=>id is 490015200 or 490015207;
    public byte Floor=>IsSecondFloor(Template)?(byte)2:(byte)1;
    public byte Population=>Floor==2?(byte)25:LocalWeiyangRules.Count;
    // Older ordinary grants have no native option block. Only a plain, single
    // instance of the verified solo ticket can be moved to the compass list.
    public static bool IsBagTicket(LocalItemAsset row)=>row is {Location:0,Count:1,Template:
        {TemplateId:FirstFloor,Kind:LocalItemKind.Stackable,StackLimit:1},Attributes:{Binding:0,ExpiresAt:null,NativeSortLocked:false}}
        &&row.InstanceId!=Guid.Empty&&LocalItemRules.OrdinaryNew(row);
    public static LocalWeiyangCompass FromBag(LocalItemAsset row,ushort slot)
    {
        if(slot>=100||!IsBagTicket(row))throw new InvalidDataException("Invalid ordinary compass source");
        return Create(FirstFloor,slot,row.InstanceId);
    }
    internal static LocalWeiyangCompass Create(uint template,ushort slot,Guid identity)
    {
        if(slot>=100||template!=FirstFloor&&!IsBoundFirstFloor(template)||identity==Guid.Empty)
            throw new InvalidDataException("Invalid first-floor compass");
        var core=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template);
        core[6]=1;
        // All solo floor-one variants use two options. Keep the local pool stable per identity.
        string options=(identity.ToByteArray()[0]%3) switch {0=>"116B",1=>"79A9",_=>"777D"};
        Convert.FromHexString(options).CopyTo(core,128);
        return new(slot,template,identity.ToString("N"),core.ToImmutableArray());
    }
    public bool Matches(LocalWeiyangCompass other)=>Slot==other.Slot&&Template==other.Template&&Identity==other.Identity
        &&Core.AsSpan().SequenceEqual(other.Core.AsSpan());
    public bool Usable=>Slot<100&&(Template==FirstFloor||IsBoundFirstFloor(Template)||IsSecondFloor(Template))&&!string.IsNullOrWhiteSpace(Identity)&&Core.Length==153
        &&BinaryPrimitives.ReadUInt16LittleEndian(Core.AsSpan())==Slot
        &&BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan()[2..])==Template
        &&BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan()[6..])==1
        &&(Core[10]==0||Template is FirstFloor or 490015200&&Core[10]==32)&&Core[128]!=0&&Core[129]!=0&&Core.AsSpan(130,14).IndexOfAnyExcept((byte)0)<0;
}

public interface ILocalWeiyangStore
{
    Task<(ImmutableArray<LocalWeiyangCompass> Tickets,LocalAssetsSnapshot? Assets,ImmutableArray<ushort> FreeSlots)> ReadWeiyangAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareCompassImportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareCompassGiftAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalItemAsset box,ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangCompass ticket,CancellationToken token);
}

public sealed record LocalWeiyangRules(ImmutableArray<LocalDungeonDefinition> Mazes)
{
    public const uint Entrance=400000187;
    public const int Gate=245;
    public const byte Count=21;
    public ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> BoundMazes {get;init;}
        =ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty;
    public static bool IsEntrance(uint? dungeon)=>dungeon is Entrance or 400000189 or 400000194 or 400000199 or 400000204 or 400000212 or 400000219;
    public static ImmutableArray<uint> CommonMonsters(uint dungeon)=>dungeon switch
    {
        Entrance or 400000189=>[407001205,407001206,407001208],
        400000194 or 400000212=>[407001206,407001207,407001209],
        400000199 or 400000219=>[407001207,407001208,407001210],
        400000204=>[407001206,407001208,407001210],
        _=>throw new InvalidDataException("Unknown Weiyang floor-one dungeon")
    };
    // 100CN PVF: 89/5/3/2/1, four to six ordinary cells, no followers or altars.
    // Use the same shuffled round-robin allocation as PvfAdventureBuilder.
    internal LocalDungeonDefinition Freeze(uint seed,uint ticket)
    {
        var random=new Random(unchecked((int)seed));
        int maze=random.Next(100) switch {<89=>0,<94=>1,<97=>2,<99=>3,_=>4};
        var variants=ticket==LocalWeiyangCompass.FirstFloor?Mazes:BoundMazes.GetValueOrDefault(ticket);
        if(variants.IsDefault||variants.Length!=5)throw new InvalidDataException("Missing Weiyang compass route");
        var dungeon=variants[maze];
        var rooms=dungeon.Rooms.ToBuilder();
        var cells=Enumerable.Range(0,rooms.Count).Where(i=>rooms[i]!=dungeon.Start
            &&(rooms[i].X,rooms[i].Y)!=(dungeon.BossX,dungeon.BossY)).ToArray();
        if(cells.Length is <4 or >6)throw new InvalidDataException("Unexpected Weiyang population cells");
        random.Shuffle(cells);
        var common=CommonMonsters(dungeon.Id);
        int population=LocalWeiyangCompass.IsSecondFloor(ticket)?25:Count;
        for(int i=0;i<population;i++)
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
    LocalWeiyangCompass? Ticket):IModuleState
{
    public Guid? PreselectedRun {get;init;}
}
public sealed record LocalWeiyangOutcome(LocalAccountSnapshot Account,string Status,LocalWeiyangSelection? Selection=null,
    LocalWeiyangCompass? Ticket=null,LocalDungeonOutcome? Entry=null,ImmutableArray<LocalWeiyangCompass> Inventory=default):IModuleOutcome
{
    public LocalAssetsSnapshot? Imported {get;init;}
    public ImmutableArray<LocalWeiyangRow> Odd {get;init;}=[];
    public ImmutableArray<IModuleState> StateChanges=>Imported is not null?[Account,Imported]:
        Selection is null?[]:Entry is null?[Selection]:Entry.StateChanges.Add(Selection);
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
                bool import=context.Snapshot.Get<LocalAssetsSnapshot>()?.Items.Any(LocalWeiyangCompass.IsBagTicket)==true;
                var (tickets,bag,free)=await store.ReadWeiyangAsync(account,import,token);
                ImmutableArray<LocalWeiyangRow> odd=[];
                if(store is ILocalWeiyangCraftStore native)
                    odd=(await native.ReadWeiyangRowsAsync(account,false,token)).Rows
                        .Where(x=>x.List==47&&x.Valid&&(x.Expires==0||x.Expires>DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ToImmutableArray();
                if(bag is not null&&!free.IsEmpty)
                {
                    var rows=bag.Items.Where(LocalWeiyangCompass.IsBagTicket).OrderBy(x=>x.Slot).Take(free.Length).ToArray();
                    if(rows.Length!=0)
                    {
                        var incoming=rows.Select((row,i)=>LocalWeiyangCompass.FromBag(row,free[i])).ToImmutableArray();
                        var planned=LocalAssetsRules.Consume(account,bag,rows.Select(x=>new LocalAssetDebit(x.InstanceId,1,x)).ToArray());
                        var transfer=await store.PrepareCompassImportAsync(account,bag,incoming,token);
                        try
                        {
                            LocalPreparedGameplayProof.Validate(transfer,account,bag,character,planned);
                            var updated=tickets.AddRange(incoming).OrderBy(x=>x.Slot).ToImmutableArray();
                            var outcome=new LocalWeiyangOutcome(transfer.ProposedAccount,"Inventory",Inventory:updated)
                                {Imported=transfer.ProposedAssets,Odd=odd};
                            return new("LocalWeiyang",Prepared:new Prepared(transfer,outcome,Reject("Commit")));
                        }
                        catch{transfer.Dispose();throw;}
                    }
                }
                return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Inventory",Inventory:tickets){Odd=odd});
            }
            if(rules is not {Mazes.Length:5}
                ||character is not {Level:100,Gameplay.Initialized:true}||character.Gameplay.Progression.Hp==0
                ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8721)==0
                ||channel is not null&&channel.Kind!=LocalChannelKind.Town
                ||context.Snapshot.Get<LocalOrdinaryPartyState>()?.Current(account,channel)==true
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
                return Reject("Scene");
            var active=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
            var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
            // 233256 #1993..2017: preview the next compass before C72, never enter or
            // consume it until the same completed run has actually returned to town.
            bool inDungeon=active.Phase!=LocalDungeonPhase.Idle;
            if(inDungeon&&(command is not LocalWeiyangCommand {Mode:0 or 1}
                ||active is not {Phase:LocalDungeonPhase.Ready,Gate:LocalWeiyangRules.Gate,DungeonCleared:true,Death:null}
                ||active.RunId==Guid.Empty||!LocalWeiyangRules.IsEntrance(active.Definition?.Id)
                ||settlement is not {ResultSent:true,ExitOption:null}||!settlement.Current(account,active)))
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
            if(request.Mode!=0)
            {
                if(selected?.Ticket is not {} prior||prior.Slot!=request.Slot
                    ||(selected with {Ticket=null,PreselectedRun=null})!=empty)
                    return Reject("StaleSelection");
                if(inDungeon&&selected.PreselectedRun!=active.RunId)return Reject("StaleSelection");
                if(!inDungeon&&selected.PreselectedRun is {} previous
                    &&(settlement is null||settlement.RunId!=previous||!settlement.WeiyangTownReturn()
                        ||!settlement.Exited(account,active)))
                    return Reject("StaleSelection");
            }
            if(request.Mode==1)return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Removed",empty));
            var (owned,before,_)=await store.ReadWeiyangAsync(account,request.Mode==2,token);
            if(owned.SingleOrDefault(t=>t.Slot==request.Slot) is not {Usable:true} ticket)return Reject("Ticket");
            if(request.Mode==0)return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Selected",
                empty with {Ticket=ticket,PreselectedRun=inDungeon?active.RunId:null},ticket));
            if(before is null||!ticket.Matches(selected!.Ticket!))return Reject("Replaced");
            if(ticket.Floor==2)
            {
                // compassdata.etc floor 2: [odd power require] 1. A live, equipped
                // virtual odd with a valid positive affix contributes at least one.
                if(store is not ILocalWeiyangCraftStore inventory)return Reject("OddPower");
                var equipped=(await inventory.ReadWeiyangRowsAsync(account,false,token)).Rows;
                if(!equipped.Any(LocalWeiyangOdd.Powered))return Reject("OddPower");
            }
            var now=DateTimeOffset.UtcNow;
            var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
            if(progress.Fatigue==0)return Reject("Fatigue");
            uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var definition=rules.Freeze(seed,ticket.Template);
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
