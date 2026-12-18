using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading.Channels;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

// 原生存档交接。内部选角及恢复城镇的帧不向玩家重放。
internal sealed class NativeAssetHandoff
{
    private sealed record Frame(byte Kind,ushort Opcode,byte[] Body);
    private readonly MirrorPeer peer;
    private readonly ushort actor,x,y,slot;
    private readonly ulong selectionGeneration;
    private readonly uint town;
    private readonly byte area,direction;
    private readonly Func<CancellationToken,Task> released;
    private readonly Func<byte[],byte[],Task> install;
    private readonly Action<object> log;
    private readonly RaidCampRoute100? raidCamp;
    private readonly RaidCampReturn? nativeCamp;
    private readonly NativeGuildHallRoute.Step[]? guildRoute;
    private readonly bool verifyRaidReselectBeforeCommit;
    private readonly bool inRaidCombat;
    private readonly Channel<Frame> incoming=Channel.CreateBounded<Frame>(new BoundedChannelOptions(256){SingleReader=true,AllowSynchronousContinuations=false});
    private readonly CancellationTokenSource lifetime;
    private readonly object routing=new();
    private bool quarantine,failed,finished,holdPublication;
    private readonly TaskCompletionSource publicationReleased=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long queuedBytes;
    private int start;
    internal Task Completion {get;private set;}=Task.CompletedTask;
    internal string Stage {get;private set;}="created";
    internal int HiddenFrames {get;private set;}
    internal int FrozenCommands=>Volatile.Read(ref frozenCommands);
    internal byte[]? ReloadedInventory {get;private set;}
    internal NativeTradeInventorySnapshot? RaidPreflightInventory {get;private set;}
    internal byte[]? ReloadedRaidMaterials {get;private set;}
    internal bool Finished {get{lock(routing)return finished;}}
    internal bool BlocksClient {get{lock(routing)return !finished||holdPublication;}}
    internal Task PublicationReleased=>publicationReleased.Task;

    internal NativeAssetHandoff(MirrorPeer peer,Func<CancellationToken,Task> released,Func<byte[],byte[],Task> install,Action<object> log,
        bool holdPublication=false,RaidCampRoute100? raidCamp=null,Guid? expectedCampBattle=null,
        NativeGuildHallRoute.Step[]? guildRoute=null,bool verifyRaidReselectBeforeCommit=false,bool inRaidCombat=false,bool raidTownTrade=false)
    {
        this.inRaidCombat=inRaidCombat;
        if(raidTownTrade&&(raidCamp?.Channel is not (67 or 76)||!peer.AuthenticatedTrade||peer.InRaidDungeon||
            peer.RaidCamp is not null||expectedCampBattle is not null))throw new ArgumentException("Raid town trade requires a selected town owner");
        if(inRaidCombat&&(raidCamp?.Channel is not (67 or 76)||expectedCampBattle is null))throw new ArgumentException("Raid combat owner required");
        if(expectedCampBattle is not null&&raidCamp is {Channel:67 or 76,To:1}&&peer.Area==2&&peer.InRaidDungeon==inRaidCombat&&
           peer.RaidCamp is {Area:1} anchor&&anchor.Battle==expectedCampBattle&&expectedCampBattle!=Guid.Empty)
            nativeCamp=anchor;
        bool authorized=raidCamp is null?
            (peer.NativeRoutingKey is >=1906110601 and <=1906110604||peer.AuthenticatedTrade)&&
            (SupportsAuctionScene(peer.Town,peer.Area)||guildRoute is {Length:>0}&&peer.AuthenticatedTrade&&peer.Town==8&&
             guildRoute[^1].Town==peer.Town&&guildRoute[^1].Area==peer.Area):
            raidCamp is ({Channel:50,Town:59,From:1,To:2} or {Channel:67,Town:83,From:0,To:1} or {Channel:76,Town:98,From:0,To:1})&&
            peer.RaidRecruitmentLogin is {Established:true} login&&login.Mid==peer.NativeRoutingKey&&peer.RaidSelectionConfirmed&&
            peer.RaidChannel is {Group:1} channel&&channel.Channel==raidCamp.Channel&&
            peer.NativeChannelType==raidCamp.Channel&&peer.Town==raidCamp.Town&&
            (nativeCamp is not null||peer.Area==raidCamp.To||raidTownTrade&&peer.Area==raidCamp.From);
        if(!authorized||expectedCampBattle is not null&&nativeCamp is null||
           peer.NativeCommand is null||peer.SelectionSlot is not {} selectedSlot||
           peer.Actor==0||!peer.Ready||!peer.Located||peer.Closed)
            throw new InvalidOperationException("Native asset handoff requires a reserved, selected, verified public scene");
        this.peer=peer;this.released=released;this.install=install;this.log=log;this.raidCamp=raidCamp;this.guildRoute=guildRoute;
        this.verifyRaidReselectBeforeCommit=verifyRaidReselectBeforeCommit;
        lifetime=new(TimeSpan.FromSeconds(verifyRaidReselectBeforeCommit?145:raidCamp?.Channel is 67 or 76?30:15));
        this.holdPublication=holdPublication;if(!holdPublication)publicationReleased.SetResult();
        actor=peer.Actor;town=peer.Town;area=peer.Area;x=peer.X;y=peer.Y;direction=peer.Direction;
        slot=selectedSlot;selectionGeneration=peer.SelectionGeneration;
    }

    internal void Start()
    {
        if(Interlocked.Exchange(ref start,1)!=0)throw new InvalidOperationException("Native handoff already started");
        Completion=Run();
    }

    // 首个列表边界前的在途响应仍按原顺序投递；之后全部隔离。
    internal bool Native(byte kind,ushort opcode,byte[] body)
    {
        lock(routing)
        {
            if(finished){if(holdPublication)HiddenFrames++;return holdPublication;}
            if(!quarantine&&!IsRoster(kind,opcode,body))return false;
            quarantine=true;HiddenFrames++;
            if(failed)return true;
            if(Interlocked.Add(ref queuedBytes,body.Length)>2*1024*1024 || !incoming.Writer.TryWrite(new(kind,opcode,body.ToArray())))
                Abort("native handoff bounded queue exceeded");
            return true;
        }
    }

    internal void Freeze(ushort opcode)
    {
        Interlocked.Increment(ref frozenCommands);
    }
    private int frozenCommands;

    internal void Abort(string reason)
    {
        lock(routing){if(failed||finished&&!holdPublication)return;failed=true;quarantine=true;}
        log(new{kind="native-handoff-aborted",id=peer.Id,actor,stage=Stage,reason});
        lifetime.Cancel();incoming.Writer.TryComplete();peer.Disconnect?.Invoke();
        publicationReleased.TrySetCanceled();
    }

    internal void ReleasePublication()
    {
        lock(routing)
        {
            if(failed||!finished)throw new InvalidOperationException("Native handoff is not ready for publication");
            holdPublication=false;publicationReleased.TrySetResult();
        }
    }

    private async Task Run()
    {
        byte[]? binding=null,inventory=null;
        ushort spawnX=0,spawnY=0;
        long started=Stopwatch.GetTimestamp();
        long preflight=started,releasedAt=started,committedAt=started;
        try
        {
            await peer.NativeDrain.WaitAsync(lifetime.Token);
            Stage="draining";await Command(8,[255,255,2,0,0,0,0,0]);await Until(f=>IsRoster(f.Kind,f.Opcode,f.Body));
            if(IsBlackMarket(town,area)||guildRoute is not null||verifyRaidReselectBeforeCommit)
            {
                // Check the character's native dock and destination permissions
                // before any trade, deposit or item write can occur.
                await ReleaseSelection();await ReloadSelection();await RestoreTown();
                if(verifyRaidReselectBeforeCommit)
                {
                    var snapshot=new NativeTradeInventorySnapshot();
                    snapshot.Observe(13,inventory!);
                    if(!snapshot.Ready)throw new InvalidDataException("Raid preflight inventory was incomplete");
                    RaidPreflightInventory=snapshot;
                    log(new{kind="native-handoff-raid-preflight",id=peer.Id,actor,town,area,
                        elapsedMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds,utc=DateTimeOffset.UtcNow});
                }
            }
            preflight=Stopwatch.GetTimestamp();
            await ReleaseSelection();
            releasedAt=Stopwatch.GetTimestamp();
            Stage="released";await released(lifetime.Token).WaitAsync(lifetime.Token);
            committedAt=Stopwatch.GetTimestamp();
            CheckIdentity();
            await ReloadSelection();await RestoreTown();
            CheckIdentity();Stage="installing";await install(binding!,inventory!).WaitAsync(lifetime.Token);ReloadedInventory=inventory;
            lock(routing){Stage="complete";finished=true;}
            log(new{kind="native-handoff-complete",id=peer.Id,actor,town,area,HiddenFrames,FrozenCommands,
                preflightMs=Stopwatch.GetElapsedTime(started,preflight).TotalMilliseconds,
                releaseMs=Stopwatch.GetElapsedTime(preflight,releasedAt).TotalMilliseconds,
                transactionMs=Stopwatch.GetElapsedTime(releasedAt,committedAt).TotalMilliseconds,
                restoreMs=Stopwatch.GetElapsedTime(committedAt).TotalMilliseconds,utc=DateTimeOffset.UtcNow});
        }
        catch(Exception error)
        {
            Abort(error is InvalidDataException?error.Message:error.GetType().Name);throw;
        }
        finally{incoming.Writer.TryComplete();lifetime.CancelAfter(Timeout.InfiniteTimeSpan);}

        async Task ReleaseSelection()
        {
            Stage="releasing";await Command(7,[]);await Until(f=>Ack(f,7));
        }

        async Task ReloadSelection()
        {
            // A preflight and the post-commit reselect each have their own bag and
            // raid-material snapshot. A currency award changes the latter by design.
            binding=null;inventory=null;ReloadedRaidMaterials=null;
            var selection=new byte[raidCamp?.Channel is 67 or 76?16:2];
            BinaryPrimitives.WriteUInt16LittleEndian(selection,slot);
            if(raidCamp?.Channel is 67 or 76&&nativeCamp is not null)
            {
                await RefreshRoster();
                var answer=await SelectRewardCharacter();
                if(answer.Body is [0,8,..])
                {
                    await RefreshRoster();
                    answer=await SelectRewardCharacter();
                }
                if(!Ack(answer,4))throw new InvalidDataException($"Raid camp reselect refused, code {(answer.Body.Length>1?answer.Body[1]:0)}");
            }
            else
            {
                Stage="reselecting";await Command(4,selection);
            }
            var spawn=await Until(f=>f.Kind==0&&f.Opcode==24,Collect);
            ValidatePlace(spawn,raidCamp is null?38u:town,raidCamp?.From??1);
            spawnX=U16(spawn.Body,9);spawnY=U16(spawn.Body,11);
            Stage="selection-draining";await Command(8,[255,255,2,0,0,0,0,0]);await Until(f=>IsRoster(f.Kind,f.Opcode,f.Body),Collect);
            if(binding is null||inventory is null)throw new InvalidDataException("Native handoff reload omitted binding or main inventory");

            async Task RefreshRoster()
            {
                Stage="reward-roster";await Command(8,[255,255,2,0,0,0,0,0]);await Until(f=>IsRoster(f.Kind,f.Opcode,f.Body));
            }

            async Task<Frame> SelectRewardCharacter()
            {
                Stage="reselecting";await Command(4,selection);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                if(verifyRaidReselectBeforeCommit)deadline.CancelAfter(TimeSpan.FromSeconds(65));
                return await Until(f=>f.Kind==1&&f.Opcode==4,Collect,allowSelectRefusal:true,deadline.Token);
            }
        }

        async Task RestoreTown()
        {
            Stage="restoring";
            if(guildRoute is not null)
            {
                foreach(var step in guildRoute)
                {
                    await Move(step.SourceX,step.SourceY);
                    await Command(step.Opcode,step.Body);
                    ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),step.Town,step.Area,step.X,step.Y,step.Direction);
                }
                await RestorePosition(guildRoute[^1].X,guildRoute[^1].Y);
            }
            else if(raidCamp is not null&&area==raidCamp.From)await RestorePosition(spawnX,spawnY);
            else if(raidCamp is {Channel:67 or 76})
            {
                byte nativeArea=nativeCamp?.Area??area;
                ushort nativeX=nativeCamp?.X??x,nativeY=nativeCamp?.Y??y;
                await Command(36,TownTravel(town,raidCamp.From,town,nativeArea,raidCamp.X,raidCamp.Y,5,0));
                ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),town,nativeArea,raidCamp.X,raidCamp.Y,5);
                if(nativeX!=raidCamp.X||nativeY!=raidCamp.Y)await Move(nativeX,nativeY);
            }
            else if(raidCamp is not null)
            {
                await Command(36,TownTravel(town,raidCamp.From,town,area,x,y,direction,0));
                ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),town,area,x,y,direction);
            }
            else if(IsSeriaRoom(town,area))await RestorePosition(spawnX,spawnY);
            else if(IsBlackMarket(town,area))
            {
                await Command(36,TownTravel(38,1,40,4,606,308,5,5));
                ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),40,4,606,308,5);
                await Arrive(40,4,54,1,201,570,0);
            }
            else if(IsElvenguardGate(town,area))
            {
                await Command(36,TownTravel(38,1,38,0,670,212,5,6));
                ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),38,0,670,212,5);
                await Arrive(38,0,38,2,1085,249,0);
            }
            else
            {
                var entry=Travel(town,area)!.Value;
                await Arrive(38,1,town,area,entry.X,entry.Y,entry.Mode);
            }
            Stage="restoration-draining";await Command(8,[255,255,2,0,0,0,0,0]);await Until(f=>IsRoster(f.Kind,f.Opcode,f.Body));
        }

        async Task Arrive(uint sourceTown,byte sourceArea,uint destination,byte room,ushort arrivalX,ushort arrivalY,byte mode)
        {
            // Town travel validates portal coordinates before the character
            // can resume walking at its previously saved position.
            await Command(36,TownTravel(sourceTown,sourceArea,destination,room,arrivalX,arrivalY,5,mode));
            ValidatePlace(await Until(f=>f.Kind==0&&f.Opcode==24),destination,room,arrivalX,arrivalY,5);
            await RestorePosition(arrivalX,arrivalY);
        }

        async Task RestorePosition(ushort arrivalX,ushort arrivalY)
        {
            if(x==arrivalX&&y==arrivalY)return;
            await Move(x,y);
        }

        async Task Move(ushort destinationX,ushort destinationY)
        {
            Stage="restoring-position";
            byte[] move=new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(move,destinationX);
            BinaryPrimitives.WriteUInt16LittleEndian(move.AsSpan(2),destinationY);
            move[4]=5;
            await Command(35,move);
        }

        void Collect(Frame frame)
        {
            if(frame.Kind!=0)return;
            if(frame.Opcode==2&&frame.Body.Length>=173&&frame.Body[0]==1&&U16(frame.Body,1)==1&&
               frame.Body[3]==(peer.OrdinaryChannel?.Group??1)&&frame.Body[4]==(raidCamp?.Channel??peer.OrdinaryChannel?.Channel??11))
            {
                if(U16(frame.Body,26)!=actor||BinaryPrimitives.ReadUInt32LittleEndian(frame.Body.AsSpan(36))!=89)throw new InvalidDataException("Native handoff binding identity differs");
                binding=frame.Body;
            }
            if(frame.Opcode==13&&frame.Body.Length>=5&&frame.Body[0]==0)
            {
                if(!new NativeMainEquipment().Observe(13,frame.Body))throw new InvalidDataException("Native handoff main inventory shape differs");
                if(inventory is not null)throw new InvalidDataException("Native handoff duplicate main snapshot");
                inventory=frame.Body;
            }
            if(raidCamp?.Channel is 67 or 76&&nativeCamp is not null&&frame.Opcode==13&&
               frame.Body.Length>0&&frame.Body[0]==RaidMaterialInventory100Wire.ListType)
            {
                _=RaidMaterialInventory100Wire.Read(frame.Body);
                if(ReloadedRaidMaterials is {} previous&&!previous.AsSpan().SequenceEqual(frame.Body))
                    throw new InvalidDataException("Native handoff conflicting raid material snapshots");
                ReloadedRaidMaterials=frame.Body;
            }
        }
    }

    private void CheckIdentity()
    {
        lifetime.Token.ThrowIfCancellationRequested();
        if(peer.Closed||peer.Actor!=actor||peer.SelectionSlot!=slot||peer.SelectionGeneration!=selectionGeneration||
            peer.Town!=town||peer.Area!=area||peer.X!=x||peer.Y!=y||!peer.Ready||
            nativeCamp is not null&&(peer.RaidCamp!=nativeCamp||peer.InRaidDungeon!=inRaidCombat))
            throw new InvalidOperationException("Native handoff public identity changed");
    }
    private async Task Command(ushort opcode,byte[] body){CheckIdentity();await peer.NativeCommand!(opcode,body).WaitAsync(lifetime.Token);}
    private async Task<Frame> Until(Func<Frame,bool> match,Action<Frame>? observe=null,bool allowSelectRefusal=false,
        CancellationToken deadline=default)
    {
        while(true)
        {
            var frame=await incoming.Reader.ReadAsync(deadline.CanBeCanceled?deadline:lifetime.Token);
            Interlocked.Add(ref queuedBytes,-frame.Body.Length);
            if(frame.Kind==1&&frame.Opcode is 4 or 7 or 8 or 35 or 36 && frame.Body.Length>0&&frame.Body[0]==0&&
               (!allowSelectRefusal||frame.Opcode!=4))
                throw new InvalidDataException($"Native handoff command {frame.Opcode} refused, code {(frame.Body.Length>1?frame.Body[1]:0)}");
            observe?.Invoke(frame);if(match(frame))return frame;
        }
    }
    private void ValidatePlace(Frame frame,uint expectedTown,byte expectedArea,ushort? expectedX=null,ushort? expectedY=null,byte? expectedDirection=null)
    {
        var b=frame.Body;
        if(b.Length<16||U16(b,5)!=1||U16(b,7)!=actor||BinaryPrimitives.ReadUInt32LittleEndian(b)!=expectedTown||b[4]!=expectedArea||
           (expectedX.HasValue&&U16(b,9)!=expectedX)||(expectedY.HasValue&&U16(b,11)!=expectedY)||
           (expectedDirection.HasValue&&b[13]!=expectedDirection))throw new InvalidDataException("Native handoff scene restoration differs");
    }
    private static bool Ack(Frame frame,ushort opcode)=>frame.Kind==1&&frame.Opcode==opcode&&frame.Body.Length>0&&frame.Body[0]==1;
    private static bool IsRoster(byte kind,ushort opcode,byte[] b)=>kind==0&&opcode==2&&b.Length>=15&&b[0]==2;
    private static ushort U16(byte[] body,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at));
    // 来自已实测的 100 PVF 无任务条件传送入口；其余城镇不猜测旅行类型。
    internal static bool SupportsScene(uint town,byte area)=>Travel(town,area) is not null||IsBlackMarket(town,area)||IsElvenguardGate(town,area);
    internal static bool SupportsAuctionScene(uint town,byte area)=>SupportsScene(town,area)||IsSeriaRoom(town,area);
    internal static bool IsSeriaRoom(uint town,byte area)=>town==38&&area==1;
    private static bool IsBlackMarket(uint town,byte area)=>town==54&&area==1;
    private static bool IsElvenguardGate(uint town,byte area)=>town==38&&area==2;
    private static (ushort X,ushort Y,byte Mode)? Travel(uint town,byte area)=>(town,area) switch
    {
        (38,0)=>(670,212,6),
        (39,2)=>(455,244,5),
        (40,4)=>(606,308,5),
        (38,5)=>(630,277,5),
        _=>null
    };

    internal static byte[] TownTravel(uint sourceTown,byte sourceArea,uint town,byte area,ushort x,ushort y,byte direction,byte mode)
    {
        byte[] travel=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(travel,town);travel[4]=area;
        BinaryPrimitives.WriteUInt16LittleEndian(travel.AsSpan(5),x);BinaryPrimitives.WriteUInt16LittleEndian(travel.AsSpan(7),y);travel[9]=direction;
        BinaryPrimitives.WriteUInt32LittleEndian(travel.AsSpan(10),sourceTown);travel[14]=sourceArea;travel[20]=mode;
        return travel;
    }
}
