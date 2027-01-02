using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangCompass(ushort Slot,uint Template,string Identity,ImmutableArray<byte> Core)
{
    public const uint FirstFloor=490015175;
    /// <summary>抽取结果全是司南的礼盒；司南存放在专用栏，不能按普通背包道具发。</summary>
    public static bool IsGiftBox(LocalGiftBoxDefinition gift)=>gift.RandomUse&&!gift.RandomPools.IsDefaultOrEmpty
        &&gift.RandomPools.All(pool=>!pool.Entries.IsDefaultOrEmpty&&pool.Entries.All(e=>e.Weight==0
            ||e.Reward is {Template:null,SpecialProduct:null,Wallet:null}&&LocalWeiyangTicket.Find(e.Reward.TemplateId) is not null));
    public static bool IsBoundFirstFloor(uint id)=>id is 490015177 or 490015182 or 490015187 or 490015192;
    public LocalWeiyangTicket Info=>LocalWeiyangTicket.Find(Template)??throw new InvalidDataException("Unknown compass");
    public byte Floor=>Info.Floor;
    public (byte Common,byte Follower,ushort Power) Population=>LocalWeiyangCompassCore.Population(Info,Core.AsSpan());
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
        if(template!=FirstFloor&&!IsBoundFirstFloor(template)||identity==Guid.Empty)
            throw new InvalidDataException("Invalid first-floor compass");
        // All solo floor-one variants use two options. Keep the local pool stable per identity.
        ulong options=(identity.ToByteArray()[0]%3) switch {0=>0x6B11,1=>0xA979,_=>0x7D77};
        return Create(template,slot,identity,options);
    }
    public static LocalWeiyangCompass Create(uint template,ushort slot,Guid identity,ulong options)
    {
        if(slot>=100||LocalWeiyangTicket.Find(template) is null||identity==Guid.Empty)throw new InvalidDataException("Invalid compass");
        var core=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template);
        core[6]=1;
        BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(128),options);
        return new(slot,template,identity.ToString("N"),core.ToImmutableArray());
    }
    public bool Matches(LocalWeiyangCompass other)=>Slot==other.Slot&&Template==other.Template&&Identity==other.Identity
        &&Core.AsSpan().SequenceEqual(other.Core.AsSpan());
    public bool Usable
    {
        get
        {
            if(Slot>=100||LocalWeiyangTicket.Find(Template) is not {} info||string.IsNullOrWhiteSpace(Identity)||Core.Length!=153)return false;
            var core=Core.AsSpan();
            int lines=core.Slice(128,8).IndexOf((byte)0);
            if(lines<0)lines=8;
            return BinaryPrimitives.ReadUInt16LittleEndian(core)==Slot
                &&BinaryPrimitives.ReadUInt32LittleEndian(core[2..])==Template
                &&BinaryPrimitives.ReadUInt32LittleEndian(core[6..])==1
                &&(core[10]==0||info.Tradable&&core[10]==32)
                // 损坏司南会少掉已经击败的恶兽词条。
                &&(lines==info.OptionCount||info.Broken&&lines<info.OptionCount)
                &&core[(128+lines)..136].IndexOfAnyExcept((byte)0)<0&&core[140..144].IndexOfAnyExcept((byte)0)<0;
        }
    }
}

public interface ILocalWeiyangStore
{
    Task<(ImmutableArray<LocalWeiyangCompass> Tickets,LocalAssetsSnapshot? Assets,ImmutableArray<ushort> FreeSlots)> ReadWeiyangAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareCompassImportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareCompassGiftAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetDebit box,ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangCompass ticket,CancellationToken token);
}

public sealed class LocalWeiyangRules(LocalWeiyangData data,Func<LocalWeiyangTicket,LocalWeiyangRoute> load)
{
    public const uint Entrance=400000187;
    public const int Gate=245;
    private readonly ConcurrentDictionary<uint,LocalWeiyangRoute> _routes=new();
    public LocalWeiyangData Data=>data;
    public static bool IsEntrance(uint? dungeon)=>LocalWeiyangTicket.IsDungeon(dungeon);
    public LocalWeiyangRoute Route(uint ticket)
    {
        var info=LocalWeiyangTicket.Find(ticket)??throw new InvalidDataException("Unknown compass");
        return _routes.GetOrAdd(info.Dungeon,_=>load(info));
    }
    // instancebuff.etc 146..149 依次加入四只恶兽。
    public static uint Villain(byte option)=>option switch {146=>407000676,147=>407000677,148=>407000678,149=>407000683,_=>0};
    public static bool IsVillain(uint code)=>code is 407000676 or 407000677 or 407000678 or 407000683;
    public static int CoinLimit(ulong options)=>LocalWeiyangCompassCore.Lines(options).Select(id=>id switch {143=>2,144=>4,_=>100}).DefaultIfEmpty(100).Min();
    public static bool ConsumablesDisabled(LocalDungeonState? run)=>run is {Gate:Gate,Phase:not LocalDungeonPhase.Idle,Definition:{} dungeon}
        &&IsEntrance(dungeon.Id)&&LocalWeiyangCompassCore.Lines(dungeon.WeiyangOptions).Contains((byte)145);

    // Use the same shuffled round-robin allocation as PvfAdventureBuilder.
    public LocalDungeonDefinition Freeze(uint seed,LocalWeiyangCompass ticket)
    {
        var route=Route(ticket.Template);
        var info=ticket.Info;
        var random=new Random(unchecked((int)seed));
        int roll=random.Next(route.Weights.Sum()),maze=0;
        while(roll>=route.Weights[maze])roll-=route.Weights[maze++];
        var dungeon=route.Mazes[maze];
        var rooms=dungeon.Rooms.ToBuilder();
        ulong options=LocalWeiyangCompassCore.Options(ticket.Core.AsSpan());
        if(!info.Special)
        {
            bool Boss(LocalDungeonRoom room)=>(room.X,room.Y)==(dungeon.BossX,dungeon.BossY);
            var altars=Enumerable.Range(0,rooms.Count).Where(i=>route.Altars.Contains((rooms[i].X,rooms[i].Y))).ToArray();
            var cells=Enumerable.Range(0,rooms.Count).Where(i=>rooms[i]!=dungeon.Start&&!Boss(rooms[i])&&!altars.Contains(i)).ToArray();
            if(cells.Length==0)throw new InvalidDataException("Unexpected Weiyang population cells");
            random.Shuffle(cells);
            random.Shuffle(altars);
            var (common,follower,_)=ticket.Population;
            void Add(int at,uint code,byte type,int index)=>rooms[at]=rooms[at] with {Monsters=rooms[at].Monsters.Add(
                new LocalDungeonMonster(code,100,type){NativeSpawnIndex=(uint)(10000+index)})};
            for(int i=0;i<common;i++)Add(cells[i%cells.Length],route.Common[random.Next(route.Common.Length)],0,i/cells.Length);
            // 每个祭坛房一只：先放词条带来的恶兽，剩下的祭坛给随从。
            var beasts=LocalWeiyangCompassCore.Lines(options).Select(Villain).Where(code=>code!=0).Distinct().Take(altars.Length).ToArray();
            for(int i=0;i<altars.Length;i++)
            {
                if(i<beasts.Length)Add(altars[i],beasts[i],2,0);
                else if(i<beasts.Length+follower)Add(altars[i],route.Follower[random.Next(route.Follower.Length)],2,0);
            }
        }
        return dungeon with {Rooms=rooms.ToImmutable(),WeiyangOptions=options,PartyLimit=info.Party?(byte)4:(byte)1};
    }
}

/// <summary>入场后挂在会话上的提示：离开副本时据此处理退票或碎片，真正的依据是入场收据。</summary>
public sealed record LocalWeiyangAdmission(Guid RunId):IModuleState;
public sealed record LocalWeiyangSettled(Guid RunId):IModuleState;
public sealed record LocalWeiyangCommand(byte Mode,ushort Slot):SessionCommand
{
    // 仅由世界服根据实际小队设置，C1782 包体不能提供人数或凭据。
    public byte PartySize {get;init;}=1;
}
public sealed record LocalWeiyangFollowCommand(LocalWeiyangCompass Ticket,LocalPartyEntry? Party):SessionCommand;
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
    /// <summary>C1782 应答里的结果码：7 等级不足，8 疲劳不足，22 魔化值不足。</summary>
    public byte Error {get;init;}
    public LocalWeiyangWorn? Worn {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Worn is not null?Imported is null?[Worn]:[Account,Imported,Worn]:
        Selection is null?[]:Entry is null?[Selection]:Entry.StateChanges.Add(Selection).Add(new LocalWeiyangAdmission(Entry.Run.RunId));
}

public sealed class LocalWeiyangExecutor(ILocalWeiyangStore store,LocalWeiyangRules? rules,ICommandExecutor inner,
    ILocalTownRoutes? towns=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalWeiyangCommand or LocalWeiyangInventoryCommand or LocalWeiyangLobbyCommand or LocalWeiyangFollowCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,byte error=0)=>new("LocalWeiyang",new LocalWeiyangOutcome(account,reason){Error=error});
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
                                {Imported=transfer.ProposedAssets,Odd=odd,Worn=LocalWeiyangWorn.From(transfer.ProposedAccount,odd)};
                            return new("LocalWeiyang",Prepared:new Prepared(transfer,outcome,Reject("Commit")));
                        }
                        catch{transfer.Dispose();throw;}
                    }
                }
                return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Inventory",Inventory:tickets)
                    {Odd=odd,Worn=LocalWeiyangWorn.From(account,odd)});
            }
            if(rules is null
                ||character is not {Level:100,Gameplay.Initialized:true}||character.Gameplay.Progression.Hp==0
                ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8721)==0
                ||channel is not null&&channel.Kind!=LocalChannelKind.Town
                ||command is not (LocalWeiyangCommand {PartySize:>=2 and <=4} or LocalWeiyangFollowCommand)
                    &&context.Snapshot.Get<LocalOrdinaryPartyState>()?.Current(account,channel)==true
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
            var follower=command as LocalWeiyangFollowCommand;
            var request=follower==null?(LocalWeiyangCommand)command:new LocalWeiyangCommand(2,follower.Ticket.Slot);
            if(request is {Mode:>2} or {Slot:>=100}||character is not {Town:126,Area:2})
                return Reject("Scene");
            var empty=new LocalWeiyangSelection(account.OwnerGuid,account.Epoch,character.Id,
                channel?.SelectionGeneration??0,character.Town,character.Area,null);
            var selected=context.Snapshot.Get<LocalWeiyangSelection>();
            if(request.Mode!=0&&follower==null)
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
            if(request.PartySize is <1 or >4)return Reject("Party");
            var (owned,before,_)=await store.ReadWeiyangAsync(account,request.Mode==2,token);
            if((follower?.Ticket??owned.SingleOrDefault(t=>t.Slot==request.Slot)) is not {Usable:true} ticket)return Reject("Ticket");
            if((follower!=null||request.PartySize>1)&&!ticket.Info.Party)return Reject("PartyTicket");
            if(request.Mode==0)return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Selected",
                empty with {Ticket=ticket,PreselectedRun=inDungeon?active.RunId:null},ticket));
            if(before is null||follower==null&&!ticket.Matches(selected!.Ticket!))return Reject("Replaced");
            if(ticket.Info.RequiredPower>0)
            {
                // compassdata.etc [odd power require]：身上玉荣的魔化值合计要够。
                if(store is not ILocalWeiyangCraftStore inventory)return Reject("OddPower",22);
                var equipped=(await inventory.ReadWeiyangRowsAsync(account,false,token)).Rows;
                if(LocalWeiyangOdd.WornPower(equipped)<ticket.Info.RequiredPower)return Reject("OddPower",22);
            }
            var now=DateTimeOffset.UtcNow;
            var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
            if(progress.Fatigue==0&&LocalPlayPolicy.Current.Fatigue!=0)return Reject("Fatigue",8);
            if(follower is {Party:null})return new("LocalWeiyang",new LocalWeiyangOutcome(account,"Ready"));
            var party=follower?.Party;
            if(party!=null&&(party.Count is <2 or >4||party.Actors.Count!=party.Count||!party.Actors.Contains(character.Id)
                ||party.Leader is not {Phase:LocalDungeonPhase.Loading,Gate:LocalWeiyangRules.Gate,Definition:{} lead}
                ||party.Leader.RunId==Guid.Empty||party.Leader.CharacterId==character.Id||!party.Actors.Contains(party.Leader.CharacterId)
                ||lead.Id!=ticket.Info.Dungeon||lead.WeiyangOptions!=LocalWeiyangCompassCore.Options(ticket.Core.AsSpan())))
                return Reject("Party");
            uint seed=party?.Leader.Seed??BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var definition=party?.Leader.Definition??rules.Freeze(seed,ticket);
            var actors=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
            var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,
                LocalWeiyangRules.Gate,[],definition,seed)
            {
                RunId=party?.Leader.RunId??Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
            };
            if(party!=null)run=party.Share(run);
            progress=LocalProgressionRules.ChargeFatigue(progress,now,true,cost:definition.EntryFatigueCost);
            var after=character with {Gameplay=character.Gameplay with {Progression=progress}};
            string input=JsonSerializer.Serialize(new {Source=LocalWeiyangReturn.Source,Character=character.Id,run.RunId,definition.ResourceHash,
                definition.MazeIndex,seed,ticket.Slot,ticket.Template,ticket.Identity,Core=Convert.ToHexString(ticket.Core.AsSpan()),Follower=party!=null});
            if(before.Receipts.ContainsKey($"weiyang-entry:{run.RunId:N}"))return Reject("Replay");
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(),new($"weiyang-entry:{run.RunId:N}",input,"admitted"),after);
            // 组队仅队长消费司南。队员仍需独立校验玉荣、扣疲劳并持有本局收据。
            var write=party==null?await store.PrepareWeiyangEntryAsync(account,before,after,next,ticket,token):
                await ((ILocalAssetsStore)store).PrepareGameplayChangeAsync(account,before,after,next,token);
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
