using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

/// <summary>Native Destiny2 adaptation using the existing routes, serial owner and bounded transport.</summary>
public static class LocalFateModule
{
    // The observed first deadline survives returning to character selection.
    // This is only a connection-local display cache. No rewards or permanent
    // progress can be obtained from a client-supplied timestamp.
    private sealed class Timer4170
    {
        public long Epoch;
        public byte[]? Rows;
        public byte[]? LastSnapshot;
    }
    private static readonly ConditionalWeakTable<GameSession,Timer4170> Timers4170=new();
    public static byte[] ProjectEvent4170(GameSession session,byte[] body)
    {
        if(body.Length!=952||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:not null} owner
            ||!LocalEntryRules.Owns(owner,session.Id))return body;
        var clock=Timers4170.GetOrCreateValue(session);
        lock(clock)
        {
            if(clock.Epoch!=owner.Epoch)
            {
                clock.Epoch=owner.Epoch;
                clock.Rows=null;
            }
            clock.LastSnapshot=body.ToArray();
            // Do not replace a completed timer or an independently populated
            // set of rows with a value inferred from an earlier login.
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(23))!=0
                ||BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(25))==0
                ||body.AsSpan(29,54).ContainsAnyExcept((byte)0))
            {
                clock.Rows=null;
                return body;
            }
            if(clock.Rows is null)
            {
                clock.Rows=body[23..83];
                return body;
            }
            var projected=body.ToArray();
            clock.Rows.CopyTo(projected,23);
            return projected;
        }
    }
    // 020449: reopening the mine refreshes the timestamp, not the balance,
    // warehouse or completed timer rows. Never change the login frame in place.
    private static byte[] OpenMine(GameSession session,long epoch,uint now)
    {
        if(Timers4170.TryGetValue(session,out var clock))
        {
            lock(clock)
            {
                if(clock.Epoch==epoch&&clock.LastSnapshot is {} saved)
                {
                    var body=saved.ToArray();
                    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),now);
                    clock.Rows?.CopyTo(body,23);
                    return body;
                }
            }
        }
        var template=NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode==1981).Body;
        return ProjectEvent4170(session,NativeEventClock.Project(1981,template,now));
    }
    private static byte[]? FirstTimerUpdate(GameSession session,uint reported)
    {
        if(!Timers4170.TryGetValue(session,out var clock)
            ||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:not null,Phase:LocalEntryPhase.TownReady} owner
            ||!LocalEntryRules.Owns(owner,session.Id)
            ||session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return null;
        lock(clock)
        {
            // 20261217-151024: N1981:150 -> C681:342 -> N1984:343 -> N1981:526.
            // This single observed transition does not define the later rows.
            if(clock.Epoch!=owner.Epoch||clock.Rows is not {} rows||BinaryPrimitives.ReadUInt16LittleEndian(rows)!=0)return null;
            uint due=BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(2));
            uint now=(uint)Math.Clamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds(),1,int.MaxValue);
            if(due==0||due>int.MaxValue-1080||reported!=due||now<due||now>=due+1080)return null;
            BinaryPrimitives.WriteUInt16LittleEndian(rows,0x0100);
            BinaryPrimitives.WriteUInt32LittleEndian(rows.AsSpan(2),due+1080);
            return LocalFatePackets.Event4170Timer(now,rows);
        }
    }
    private static readonly ushort[] EventOpcodes=[1918,1919,1894,681,1895,1896,18];
    // 原生包体按块补零，TcpServer 先裁掉尾零再逐字节加长，由探针挑真实长度。
    // 没有探针时取第一个候选：成品服 C681 阵营 4B100000 09000000 00000000 会被裁成 5 字节
    // （左阵营值 0 被当成补零），解析失败直接断线——这就是"进选卡就出问题"。
    // C1919 FEFF..FF+16 个零同理会被裁成 8 字节。
    private static readonly ushort[] ProbedOpcodes=[681,1919,1896,1894,1895];
    private sealed class FateBodyProbe : IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            try
            {
                if(packet.Opcode==681 && packet.Body.Length>=4
                    && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packet.Body)==4170)
                    {LocalFatePackets.ReadEvent4170(packet.Body);return true;}
                if(packet.Opcode==18&&packet.Body.Length>16)
                    {LocalInventoryDiscardPackets.Read(packet.Body);return true;}
                _=Parse(packet);return true;
            }
            catch(ProtocolException){return false;}
        }
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalFateCatalog catalog,LocalBattlePassSchedule? battlePass=null,bool mining=false)
    {
        var fateProbe=new FateBodyProbe();
        foreach(ushort opcode in ProbedOpcodes)BodyProbes.Register(opcode,fateProbe);
        // Native PacketReader can read a missing Related as zero without restoring the
        // bytes used for replay. Pick the complete X/Y/Related candidate, not just X/Y.
        BodyProbes.Register(40,new ParseBodyProbe(body=>
        {
            if(body.Length!=6)throw new ProtocolException("Death report requires three U16 fields");
            LocalRevivalPackets.ReadDeath(body);
        }));
        BodyProbes.Register(41,new ParseBodyProbe(body=>LocalRevivalPackets.ReadRevive(body)));
        BodyProbes.Register(39,new ParseBodyProbe(body=>LocalDungeonPackets.ReadDeathReport(body)));
        BodyProbes.Register(43,new ParseBodyProbe(body=>
        {
            try{if(body.Length==20)LocalFatePackets.ReadPickup20(body);else LocalFatePackets.ReadPickup24(body);}
            catch(ProtocolException){LocalDungeonDropPackets.ReadPickup(body);}
        }));
        var keys=new HashSet<RouteKey>();
        foreach(var route in inner)
        {
            keys.Add(route.Key);
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,catalog,battlePass,mining)):route;
        }
        // Commerce registers its discard-only parser while enumerating inner.
        // The outer route also accepts the two activity receipts, 9 and 16 bytes.
        BodyProbes.Register(18,fateProbe);
        foreach(ushort opcode in EventOpcodes.Concat(LocalFateRules.AuxiliaryReportOpcodes))
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(keys.Add(key))yield return new(key,new Handler(null,catalog,battlePass,mining));
        }
    }
    public static void ProjectMining(LocalMiningState state,byte[] body)
    {
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),state.TotalOre);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12),state.FurnaceCount);
        LocalMiningUpgrades.Project(state,body);
        for(int i=0;i<state.Progress.Length;i++)
        {
            int row=736+i*7;
            body[row+2]=state.Claimed[i]?(byte)1:(byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(row+3),state.Progress[i]);
        }
    }

    private static async ValueTask<RouteResult> Mining(WirePacket packet,RouteContext context,uint kind,CancellationToken token)
    {
        int area=packet.Body.Length>=16?BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(12)):0;
        int value=packet.Body.Length>=20?BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(16)):0;
        var result=await context.Session.SubmitAsync(new LocalMiningCommand(kind,area,value),token);
        var outcome=(LocalMiningOutcome)result.Outcome!;
        uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var full=NativeEventClock.Project(1981,NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode==1981).Body,now);
        var state=outcome.State;
        RouteResult Rejected()=>new("LocalMiningRejected",$"kind={kind};area={area};{outcome.Reason}");
        if(!outcome.Accepted)
        {
            await Send(context,packet.Sequence,1,681,LocalFatePackets.Event4170Reply(0),token);
            // A rejection has no authoritative state. Refresh just the affected
            // panel from committed data, never from a proposed reward.
            if(kind is 0 or 1)return Rejected();
            var refresh=await context.Session.SubmitAsync(new LocalMiningCommand(0),token);
            if(refresh.Outcome is not LocalMiningOutcome {Accepted:true} current)return Rejected();
            state=current.State;
        }
        ProjectMining(state,full);
        if(kind is 0 or 1)
        {
            await Send(context,packet.Sequence,1,681,LocalFatePackets.Event4170Success(kind),token);
            await Send(context,packet.Sequence,0,1981,full,token);
            return new("LocalEvent4170MiningStarted",$"kind={kind}");
        }
        async ValueTask Push(ushort op,byte[] body)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body,kind);
            await Send(context,packet.Sequence,0,op,body,token);
        }
        // 成品服：10 一键收取、11 熔炉合成都推带动作号的完整 N1981（非 0 时客户端只刷新、不重开页面）。
        if(outcome.Accepted&&kind==11)await Push(1981,full);
        if(outcome.Accepted&&kind is 2 or 3 or 4 or 5 or 6 or 9)
        {
            var district=LocalFatePackets.Event4170MiningState(now);
            full.AsSpan(16+72*area,72).CopyTo(district.AsSpan(8));
            await Push(1982,district);
        }
        if(kind is 2 or 3 or 4 or 5 or 6 or 10 or 11)
        {
            var balance=LocalFatePackets.Event4170MiningTimer(now);
            full.AsSpan(8,8).CopyTo(balance.AsSpan(8));
            await Push(1985,balance);
        }
        if(kind is 8 or 9)
            await Push(1984,LocalFatePackets.Event4170Timer(now,state.TimerRows()));
        if(outcome.Accepted&&kind==10)await Push(1981,full);
        if(kind==7||outcome.Accepted&&kind is not(8 or 10 or 11))
        {
            var board=LocalFatePackets.Event4170MiningBoard(now);
            full.AsSpan(736,216).CopyTo(board.AsSpan(8));
            await Push(1983,board);
        }
        if(!outcome.Accepted)return Rejected();
        if(outcome.Reward!=0)
            await Send(context,packet.Sequence,0,13,LocalAssetsModule.BagPacket(outcome.Assets!),token);
        await Send(context,packet.Sequence,1,681,kind==11
            ?LocalFatePackets.Event4170Success(kind,outcome.Reward,outcome.Quantity):LocalFatePackets.Event4170Success(kind),token);
        // N1981 initializes the mining screen. Claims already have their
        // incremental updates and must leave the current panel open.
        if(kind==5)
            await Send(context,packet.Sequence,0,1981,full,token);
        return new("LocalMiningUpdated",$"kind={kind};area={area};ore={outcome.State.TotalOre};reward={outcome.Reward}x{outcome.Quantity}");
    }

    private sealed class Handler(IFrameHandler? inner,ILocalFateCatalog catalog,LocalBattlePassSchedule? battlePass,bool mining) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // C18 also owns ordinary discard. Native entries with all four
            // scalar fields require at least19 bytes; the existing9/native
            // and16/reference empty activity forms retain their own owner.
            if(packet.Opcode==18 && packet.Body.Length>16 && inner is not null)
                return await inner.HandleAsync(packet,context,token);
            // 4170 与命运活动 4171 共用包号。选角过渡的类型 0 和普通频道初始化的应答不同。
            if(packet.Opcode==681 && Serve100.Protocol.Native.NativeGameCodec.Enabled && packet.Body.Length>=4
                && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packet.Body)==4170)
            {
                uint kind;
                try{kind=LocalFatePackets.ReadEvent4170(packet.Body);}
                catch(ProtocolException){return new("LocalEvent4170Ignored","Malformed event report");}
                // After reselecting a character the start page sends action 0.
                // Query the saved state without debiting, granting or saving.
                bool channelInitial=kind==0&&context.ChannelId>0
                    &&context.ChannelId is not (LocalChannelCatalog.FreeDuelId or LocalChannelCatalog.RankedDuelId)
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null,Phase:not LocalEntryPhase.CharacterList};
                if(mining&&(channelInitial||kind is >=1 and <=11)
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null,Phase:LocalEntryPhase.TownReady})
                    return await Mining(packet,context,kind,token);
                if(kind is not (0 or 1 or 2 or 8))
                    return new("LocalEvent4170Ignored",$"Unverified event action {kind}");
                if(kind==2)
                {
                    // 020449: action 2 collects a full pile. Only its captured
                    // display sequence is known here, no durable reward is granted.
                    uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    await Send(context,packet.Sequence,0,1982,LocalFatePackets.Event4170MiningState(now),token);
                    await Send(context,packet.Sequence,0,1985,LocalFatePackets.Event4170MiningTimer(now),token);
                    await Send(context,packet.Sequence,0,1983,LocalFatePackets.Event4170MiningBoard(now),token);
                    await Send(context,packet.Sequence,1,681,LocalFatePackets.Event4170Reply(kind),token);
                    return new("LocalEvent4170CollectionPreview","kind=2; no durable grant");
                }
                if(kind==8)
                {
                    var snapshot=context.Session.Snapshot;
                    if(snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready} dungeon
                        &&snapshot.Get<LocalAccountSnapshot>() is {} owner
                        &&snapshot.Get<LocalFateState>()?.Current(owner,dungeon)==true)
                        return new("LocalEvent4170Ignored","Fate run active");
                    // No supported live timer: only the short ACK path is known.
                    if(FirstTimerUpdate(context.Session,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body[8..])) is {} timer)
                        await Send(context,packet.Sequence,0,1984,timer,token);
                }
                // A newly opened ordinary channel connection reports action 0;
                // the observed reply is the same success echo as action 1.
                // The two duel lobby endpoints keep their distinct native reply.
                // An unbound context (channel 0) is not a channel connection.
                await Send(context,packet.Sequence,1,681,channelInitial
                    ?LocalFatePackets.Event4170Success(0):LocalFatePackets.Event4170Reply(kind),token);
                if(kind==1
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} startOwner
                    &&LocalEntryRules.Owns(startOwner,context.Session.Id))
                {
                    // 20261219-020449: the real client's action 1（开始采矿）is
                    // answered by ACK681 and then a full N1981矿态快照. Without
                    // that refresh the mining UI closes/never opens.
                    uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    await Send(context,packet.Sequence,0,1981,OpenMine(context.Session,startOwner.Epoch,now),token);
                    return new("LocalEvent4170MiningStarted","kind=1");
                }
                return new(channelInitial||kind is 1 or 8?"LocalEvent4170Acknowledged":"LocalEvent4170Rejected",$"kind={kind}");
            }
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            var definition=catalog.Definition;
            bool active=definition is not null && account is not null && run?.Current(account)==true
                && run.Definition?.Id==definition.DungeonId;
            bool grant=account is not null && context.Session.Snapshot.Get<LocalFateState>()?.Current(account)==true;
            bool resultExit=packet.Opcode==72 && account is not null && run?.Phase==LocalDungeonPhase.Idle
                && context.Session.Snapshot.Get<LocalFateState>()?.HasResultExit(account)==true;
            bool nativeTravel=packet.Opcode==36 && definition is not null && LocalFatePackets.IsNpcActivityTownRequest(packet.Body,
                definition.Town.Camp.Town,definition.Town.CampNpc);
            bool auxiliary=active && LocalFateRules.AuxiliaryReportOpcodes.Contains(packet.Opcode);
            bool intercept=EventOpcodes.Contains(packet.Opcode) || nativeTravel || auxiliary || resultExit
                || (active || grant) && packet.Opcode is 15 or 16 or 37 or 45 or 40 or 41 or 42 or 72 or 132 or 43 or 39;
            if(!intercept)
            {
                if(inner is null)
                {
                    if(LocalFateRules.AuxiliaryReportOpcodes.Contains(packet.Opcode))
                        return new("PENDING","Activity report has no current run; no reply sent");
                    throw new ProtocolException("Unsupported activity route");
                }
                // 原生首登在 C8 和 C4 后已下发完整 N108。C120 不再用三项旧列表覆盖活动 NPC 的开放条件。
                if(packet.Opcode==120 && account?.Selected is not null
                    && account.Phase==LocalEntryPhase.Selected
                    && !(Serve100.Protocol.Native.NativeGameCodec.Enabled && NativeFinishedModule.FirstLoginMode))
                {
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);
                    var template=Serve100.Protocol.Native.NativeFinishedTemplates.AfterSelect.Single(row=>row.Opcode==108);
                    var calendar=NativeFinishedModule.PushBody(template,account,battlePass);
                    await Send(context,packet.Sequence,0,108,LocalFestivalModule.Calendar(calendar),token);
                }
                var result=await inner.HandleAsync(packet,context,token);
                if(result.Outcome=="LocalEntryTownLoading" && definition is not null)
                {
                    var current=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    if(current?.Selected is {} && assets?.Current(current)==true)
                    {
                        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                        try{await ProjectAsync(context,packet.Sequence,current,assets,definition,token);}
                        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                    }
                }
                return result;
            }
            if(nativeTravel)
            {
                // Native NPC21 fields differ from the legacy ordinary21 opaque tail.
                // The existing entry owner rechecks the exact source/target route and lease before COMMIT.
                var request=packet.Body.Length==21?LocalFatePackets.ReadNpcTown21(packet.Body):LocalFatePackets.ReadNpcTown24(packet.Body);
                // Obes sends -1/-1 and zero coordinates for the return button.
                // Resolve only that exact marker; Game still checks the actual and
                // declared camp, level, phase, owner and the frozen NPC0 route.
                if(!LocalFestivalCalendar.Active(4171)&&request.DestinationNpc==definition!.Town.CampNpc)
                {
                    await Send(context,packet.Sequence,1,36,LocalEntryPackets.TownChangeRejected(request.Town,request.Area),token);
                    return new("LocalFateTownRejected","Event closed");
                }
                var returnPoint=definition!.Town.Seria;
                var target=LocalFatePackets.IsNpcReturnSentinel(request)?request with
                    {Town=returnPoint.Town,Area=checked((byte)returnPoint.Area),X=returnPoint.X,
                        Y=returnPoint.Y,Direction=returnPoint.Direction}:request;
                await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                try
                {
                var effect=await context.Session.SubmitAsync(new LocalTownChangeCommand(target.Town,target.Area,target.X,target.Y,
                    target.Direction,request.PreviousTown,request.PreviousArea){TargetNpcId=request.DestinationNpc,NativeNpc=true},token);
                if(effect.Outcome is not LocalEntryOutcome outcome)
                    throw new ProtocolException("NPC activity town transition returned an unexpected result");
                if(outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
                {
                    await Send(context,packet.Sequence,1,36,LocalEntryPackets.TownChangeRejected(target.Town,target.Area),token);
                    return new("LocalFateTownRejected",outcome.Status.ToString());
                }
                if(outcome.Status is not (LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay))
                    throw new ProtocolException("NPC activity town transition failed: "+outcome.Status);
                var actor=LocalEntryModule.View(outcome.State.Selected!);
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled && outcome.Status==LocalEntryStatus.TownAreaChanged
                    && request.DestinationNpc==definition.Town.CampNpc && request.Town==definition.Town.Camp.Town
                    && request.Area==definition.Town.Camp.Area)
                {
                    // The committed town transition advances the character revision. Read its inventory
                    // before sending any part of the native camp entry (no separate ACK36).
                    var read=await context.Session.SubmitAsync(new LocalAssetsReadCommand(),token);
                    if(read.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} inventory}
                        || !inventory.Current(outcome.State))
                        throw new ProtocolException("Fate camp entry omitted current inventory");
                    var notifications=new (ushort Opcode,byte[] Body)[]
                    {
                        (23,LocalEntryPackets.Area(actor)),(24,LocalEntryPackets.Town(actor)),
                        (2055,StatePacket(outcome.State.Selected!.Gameplay.Fate,definition,DateTimeOffset.UtcNow)),
                        (13,CollectionPacket(inventory)),(13,LocalAssetsModule.CommonInventoryPacket(inventory))
                    };
                    foreach(var notice in notifications)await Send(context,packet.Sequence,0,notice.Opcode,notice.Body,token);
                    return new("LocalFateTownChanged");
                }
                var frames=new[]{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,36,packet.Sequence,LocalEntryPackets.Ack()),
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,packet.Sequence,LocalEntryPackets.Town(actor))};
                foreach(var frame in frames)await context.SendAsync(frame,token);
                return new("LocalFateTownChanged");
                }
                finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
            }
            SessionCommand command=auxiliary?new LocalFateAuxiliaryReportCommand(packet.Opcode,packet.Body.ToImmutableArray()):Parse(packet);
            await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
            try
            {
                var effect=await context.Session.SubmitAsync(command,token);
                if(effect.Outcome is not LocalFateOutcome outcome)throw new ProtocolException("Activity owner returned an unexpected result");
                return await SendAsync(packet,outcome,context,token);
            }
            finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
        }
    }
    private static SessionCommand Parse(WirePacket packet)
    {
        string immediate=$"{packet.Opcode}:{packet.Sequence}:{Convert.ToHexString(packet.Body)}";
        switch(packet.Opcode)
        {
            case 1918:LocalFatePackets.ReadAuthorize(packet.Body);return new LocalFateAuthorizeCommand([]);
            case 18:return new LocalFateEmptyConsumptionCommand((packet.Body.Length==9?
                LocalFatePackets.ReadEmptyConsumption9(packet.Body):LocalFatePackets.ReadEmptyConsumption16(packet.Body)).CompleteBody);
            case 1919:
                var node=packet.Body.Length==19?LocalFatePackets.ReadNode19(packet.Body):LocalFatePackets.ReadNode24(packet.Body);
                return new LocalFateNodeCommand(node.Phase,node.Node,node.ReportedShopPoints,node.CompleteBody);
            case 1894:
                var result=packet.Body.Length==8?LocalFatePackets.ReadResult8(packet.Body):LocalFatePackets.ReadResult16(packet.Body);
                return new LocalFateResultCommand(result.CompleteBody);
            case 1896:
                var ability=LocalFatePackets.ReadAbilityReport12(packet.Body);
                return new LocalFateAbilityReportCommand(ability.Kind,ability.ReportedId,ability.CompleteBody);
            case 681:
                if(packet.Body.Length==8 && LocalFatePackets.IsStoryClose(packet.Body))
                    return new LocalFateStoryCloseCommand(LocalFatePackets.ReadStoryClose8(packet.Body).CompleteBody);
                if(LocalFatePackets.IsFaction(packet.Body))
                {var faction=LocalFatePackets.ReadFaction12(packet.Body);return new LocalFateFactionCommand(faction.Faction,faction.CompleteBody);}
                if(LocalFatePackets.IsShop(packet.Body))
                {
                    var shop=packet.Body.Length==24?LocalFatePackets.ReadShop24(packet.Body):LocalFatePackets.ReadShop32(packet.Body);
                    return new LocalFateShopCommand(shop.Kind,shop.ProductId,shop.ReportedPrice,shop.ReportedRemaining,shop.CompleteBody);
                }
                var rank=packet.Body.Length switch
                {8=>LocalFatePackets.ReadReset8(packet.Body),12=>LocalFatePackets.ReadRank12(packet.Body),_=>LocalFatePackets.ReadRank16(packet.Body)};
                return new LocalFateRankCommand(rank.Action,rank.Id,immediate,rank.CompleteBody);
            case 1895:var equipment=LocalFatePackets.ReadEquipment8(packet.Body);return new LocalFateEquipCommand(equipment.EquipmentId,equipment.Slot,immediate,equipment.CompleteBody);
            case 15:return new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));
            case 16:var entry=RequestParser.Enter(packet.Body);return new LocalDungeonEnterCommand(entry.Dungeon,LocalDungeonPackets.NormalOptions(entry),entry.QuestHint);
            case 37:LocalDungeonPackets.ReadLoaded(packet.Body);return new LocalDungeonLoadedCommand();
            case 45:var move=LocalDungeonPackets.ReadMove(packet.Body);return new LocalDungeonMoveCommand(move.X,move.Y);
            case 40:var death=LocalRevivalPackets.ReadDeath(packet.Body);return new LocalFateDeathCommand(death.X,death.Y,death.Related,packet.Body.ToImmutableArray());
            case 41:return new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            case 42:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonReturnCommand();
            case 72:
                var exit=LocalFatePackets.ReadResultExit3(packet.Body);
                return new LocalFateResultExitCommand(exit.Action,exit.Option,exit.CompleteBody);
            case 132:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonSelectionReturnCommand();
            case 43:
                var pickup=packet.Body.Length==20?LocalFatePackets.ReadPickup20(packet.Body):LocalFatePackets.ReadPickup24(packet.Body);
                return new LocalFatePickupCommand(pickup.Scene,pickup.CompleteBody);
            case 39:
                var report=LocalDungeonPackets.ReadDeathReport(packet.Body);
                return new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody);
            default:throw new ProtocolException("Unknown activity command");
        }
    }
    public static async ValueTask<RouteResult> SendAsync(WirePacket packet,LocalFateOutcome outcome,RouteContext context,CancellationToken token)
    {
        await context.RecordResultAsync("LocalFate"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,Character=outcome.Account.Selected?.Id,Run=outcome.Dungeon.RunId,Phase=outcome.Dungeon.Phase,
            Resource=outcome.Definition?.ResourceHash,Policy="LocalClientDelegatedDestiny2/v1",ClientUI="NOT_OBSERVED"}));
        if(outcome.Result==LocalFateStatus.LeaseLost)throw new ProtocolException("Activity account owner is retired");
        // C1896 reports an effect already applied by the native event. No matching
        // ACK is proved; N1896 is a separate U8-counted list and must not be forged.
        // Out-of-scope reports are diagnosed without granting a success envelope.
        if(packet.Opcode==1896)return new("LocalFate"+outcome.Result,outcome.Reason);
        if(outcome.Result is LocalFateStatus.Rejected or LocalFateStatus.PersistenceFailure)
        {
            byte[] failure=packet.Opcode switch
            {
                1918=>LocalFatePackets.AuthorizeRejected(),
                1919=>LocalFatePackets.NodeRejected(),
                1894=>LocalFatePackets.ResultRejected(),
                43=>LocalDungeonDropPackets.PickupRejected(),
                37 or 40 or 42=>LocalFatePackets.SceneReportRejected(),
                18=>LocalFatePackets.EmptyConsumptionRejected11(),
                72=>LocalFatePackets.ResultExitRejected(((LocalFateResultExitCommand)Parse(packet)).Option),
                681=>LocalFatePackets.IsFaction(packet.Body)?LocalFatePackets.FactionAck(false):
                    LocalFatePackets.IsShop(packet.Body)?LocalFatePackets.ShopAck(false):LocalFatePackets.RankAck(false),
                1895=>LocalFatePackets.EquipmentAck(false),
                16=>LocalDungeonPackets.EntryRejected(),15=>LocalEntryPackets.Failure(4),
                41=>LocalRevivalPackets.Rejected(),45=>[0,4,0],
                _=>throw new ProtocolException("Activity rejected without a proved failure envelope: "+outcome.Reason)
            };
            await Send(context,packet.Sequence,1,packet.Opcode,failure,token);return new("LocalFate"+outcome.Result,outcome.Reason);
        }
        var definition=outcome.Definition??throw new ProtocolException("Activity result omitted prepared resource facts");
        var character=outcome.Account.Selected??throw new ProtocolException("Activity result omitted its current character");
        var actor=LocalEntryModule.View(character);
        var bodies=new List<(byte Class,ushort Op,byte[] Body)>();
        void Ack(ushort opcode,byte[] body)=>bodies.Add((1,opcode,body));
        void Notice(ushort opcode,byte[] body)=>bodies.Add((0,opcode,body));
        void State()=>Notice(2055,StatePacket(character.Gameplay.Fate,definition,DateTimeOffset.UtcNow));
        void Collection()=>Notice(13,CollectionPacket(outcome.Assets??throw new ProtocolException("Activity omitted shared collection assets")));
        void ChangedMail()
        {
            // A repeated positive N99 plays the native new-letter prompt.
            // Notify only committed delivery, not activity/scene refreshes.
            if(outcome.MailChanged)
                foreach(var mail in LocalCommerceModule.MailboxProjection(outcome.Account))Notice(mail.Opcode,mail.Body);
        }
        switch(outcome.Result)
        {
            case LocalFateStatus.Authorized:case LocalFateStatus.AuthorizationReplay:
                Collection();State();Notice(5,LocalDungeonPackets.Permissions([definition.DungeonId]));
                Ack(1918,LocalFatePackets.Authorize15(outcome.Fate.Presets));
                ChangedMail();
                break;
            case LocalFateStatus.Selector:case LocalFateStatus.SelectorReplay:
                Ack(15,LocalEntryPackets.Ack());break;
            case LocalFateStatus.Entered:
                var room=outcome.Dungeon.Room??definition.LoadingDungeon.Start;
                var wire=new LocalDungeonWireRun(definition.DungeonId,definition.LoadingDungeon.MazeIndex,definition.LoadingDungeon.BossX,
                    // 成品服四份命运抓包（r1-r3、fin4）的 N29 种子恒为 1；客户端用它驱动本地随机（属性卡效果等）。
                    definition.LoadingDungeon.BossY,room.X,room.Y,room.MapId,
                    Serve100.Protocol.Native.NativeGameCodec.Enabled?1u:outcome.Dungeon.Seed,
                    room.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)).ToArray(),outcome.Dungeon.ActorFirst);
                // Activity C16 can arrive without the ordinary C15/N27 flow.
                // Prepare scene2 before N28 selects Destiny2 and N29 checks
                // the native loading scene. Only the accepted first entry
                // prepares it; EntryReplay must not reset the active scene.
                Notice(27,LocalDungeonPackets.SelectorPreparation47());
                Ack(16,LocalFatePackets.EntryAccepted());
                Notice(3,LocalDungeonPackets.State(actor.Id));
                Notice(28,LocalFatePackets.Info36(wire));
                Notice(1774,LocalFatePackets.Grade());
                if(definition.InstanceBuff>0 && actor.Level>=definition.BuffMinimumLevel && actor.Level<=definition.BuffMaximumLevel)
                {Notice(473,LocalFatePackets.BuffAdd17(definition.InstanceBuff));Notice(475,LocalFatePackets.BuffActivate6(definition.InstanceBuff));}
                Notice(29,LocalFatePackets.StartLayered(wire,Array.Empty<LocalFateWireObject>()));
                break;
            case LocalFateStatus.EntryReplay:Ack(16,LocalFatePackets.EntryAccepted());break;
            case LocalFateStatus.Loaded:
                Ack(37,LocalEntryPackets.Ack());Notice(37,LocalActorProjection.Experience(context,character));
                Notice(30,new byte[5]);Notice(3,LocalDungeonPackets.State(actor.Id));break;
            case LocalFateStatus.LoadReplay:Ack(37,LocalEntryPackets.Ack());break;
            case LocalFateStatus.Node:case LocalFateStatus.NodeReplay:
                // The matched handler publishes its frozen ground object
                // before the node ACK and the following state projection.
                if(outcome.Ground is {Claimed:false} ground)
                    Notice(40,LocalFatePackets.Ground40(actor.Id,ground.X,ground.Y,ground.SceneSlot,LocalFatePackets.GroundCore153(ground.Template.TemplateId)));
                Ack(1919,LocalFatePackets.NodeAck());State();
                if(!outcome.ActiveQuests.IsEmpty)
                    Notice(561,LocalQuestsPackets.Active(outcome.ActiveQuests.Select(q=>new LocalActiveQuestWire(q.Id,q.Remaining)).ToArray()));
                break;
            case LocalFateStatus.Result:case LocalFateStatus.ResultReplay:
                var saved=character.Gameplay.Fate.Run??throw new ProtocolException("Activity result omitted its frozen run");
                Ack(1894,LocalFatePackets.Result57(saved.CompletedPhases.Count,saved.EarnedPoints,
                    saved.DeliveredRewards.Select(r=>new LocalFateWireReward(checked((int)r.Template.TemplateId),checked((int)r.Count))).ToArray()));
                State();ChangedMail();break;
            case LocalFateStatus.ResultQuery:Ack(1894,LocalFatePackets.Result57(0,0,[]));break;
            case LocalFateStatus.Rank:case LocalFateStatus.RankReplay:State();Ack(681,LocalFatePackets.RankAck(true));break;
            case LocalFateStatus.Equipped:case LocalFateStatus.EquipReplay:State();Ack(1895,LocalFatePackets.EquipmentAck(true));break;
            case LocalFateStatus.Shop:Ack(681,LocalFatePackets.ShopAck(true));break;
            case LocalFateStatus.Faction:Ack(681,LocalFatePackets.FactionAck(true));break;
            case LocalFateStatus.Consumed:Ack(18,LocalFatePackets.EmptyConsumptionAccepted9());break;
            case LocalFateStatus.PickedUp:
                if(outcome.Ground is not {} claimed || outcome.CollectionSlot is not {} slot)throw new ProtocolException("Activity pickup omitted its committed object identity");
                Ack(43,LocalEntryPackets.Ack());Notice(39,LocalFatePackets.CollectionPickup39(claimed.SceneSlot,actor.Id,slot));Collection();State();break;
            case LocalFateStatus.PickupReplay:
                // The reliable original notification consumed the ground
                // object. Replay only final facts, never an incremental move.
                Ack(43,LocalEntryPackets.Ack());Collection();State();break;
            case LocalFateStatus.Dead:case LocalFateStatus.DeathReplay:Notice(32,LocalRevivalPackets.State(actor.Id,false));break;
            case LocalFateStatus.ResultExitPreview:
                Ack(72,LocalFatePackets.ResultExitAccepted(2,2));break;
            case LocalFateStatus.Returned:case LocalFateStatus.ReturnReplay:
                // C42 clears its native request field in337C370. Confirm the
                // committed abandonment before notifying the camp scene.
                if(packet.Opcode==42)Ack(42,LocalEntryPackets.Ack());
                if(packet.Opcode==72)
                {
                    Ack(72,LocalFatePackets.ResultExitAccepted(1,2));
                    if(outcome.Result==LocalFateStatus.ReturnReplay)break;
                }
                if(outcome.RemoveInstanceBuff && definition.InstanceBuff>0)Notice(474,LocalFatePackets.BuffRemove5(definition.InstanceBuff));
                Notice(23,LocalEntryPackets.Area(actor));Notice(24,LocalEntryPackets.Town(actor));ChangedMail();break;
            case LocalFateStatus.Ignored:break;
            default:throw new ProtocolException("Unsupported activity projection state");
        }
        // Construct the entire projection before sending. A failed send never repeats a committed reward.
        var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,body.Class,body.Op,packet.Sequence,body.Body)).ToArray();
        foreach(byte[] frame in frames)await context.SendAsync(frame,token);
        return new("LocalFate"+outcome.Result,outcome.Reason);
    }
    public static byte[] CollectionPacket(LocalAssetsSnapshot assets)=>LocalAdventureModule.Materials(assets,0);
    public static byte[] StatePacket(LocalFateProfile profile,LocalFateDefinition definition,DateTimeOffset now)
        =>LocalFatePackets.State178(new(profile.ArchangelPoints,profile.Blessings,profile.Sins,
            profile.Sins.Select((rank,index)=>checked(rank*definition.Sins[index].Cost)).Sum(),profile.EquippedEffects,
            profile.StoryCount>=definition.StoryCapacity || profile.StoryWeek==LocalFateRules.WeekKey(now),profile.StoryCount,profile.FullClears));
    private static async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalFateDefinition definition,CancellationToken token)
    {
        var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,CollectionPacket(assets))};
        // Actual common rows were already sent by the complete asset bootstrap;
        // an empty event inventory still clears any old client display here.
        if(!assets.Items.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))
            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,LocalAssetsModule.CommonInventoryPacket(assets)));
        frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2055,sequence,StatePacket(account.Selected!.Gameplay.Fate,definition,DateTimeOffset.UtcNow)));
        foreach(var frame in frames)await context.SendAsync(frame,token);
    }
    private static ValueTask Send(RouteContext context,ushort sequence,byte packetClass,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,packetClass,opcode,sequence,body),token);
}
