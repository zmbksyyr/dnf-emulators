using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Wire adaptation only. All account/character state is published by the existing session owner.</summary>
public sealed class LocalEntryModule(ILocalEntryStore store, byte[] channelScript, Func<int> gamePort,
    LocalChannelCatalog? channels=null,Func<int,int>? channelPort=null) : IConnectionLifecycle, IDisposable
{
    private readonly SemaphoreSlim _admission=new(1,1);
    private readonly byte[] _channelScript=channelScript;
    private readonly Func<int> _gamePort=gamePort;
    private readonly LocalChannelCatalog? _channels=channels;
    private readonly Func<int,int> _channelPort=channelPort ?? (id=>id==19?gamePort():throw new InvalidOperationException("Channel endpoint is unavailable"));
    private GameSession? _active;
    public void Dispose()=>_admission.Dispose();
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{8,679,692,5,4,120,143,63,1715,35,7,3,13,LocalEntryPackets.QuestAcceptOpcode,
            LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.MotionOpcode,15,16,37,45,191,
            LocalDuelEntryPackets.ChannelInfoOpcode,LocalGameOptionPackets.SaveOpcode,LocalHotkeyPackets.SaveOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
        // 原生 codec（未打补丁的客户端）：1554 密钥确认 + 1/1 登录请求，见 Serve100.Protocol.Native.NativeGameCodec。
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
            foreach(ushort op in new ushort[]{NativeHandshakeOpcode,1,NativeNameOpcode}.Concat(NativeFixedReplies.Keys))
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
        // 原生包体按块补齐，各 op 的真实长度由这里的解析探针来选（见 TcpServer 的 LengthCandidates 循环）。
        var probe=new Handler(this);
        foreach(ushort op in new ushort[]{8,679,692,NativeNameOpcode,5,4,143,120,63,7,LocalDuelEntryPackets.ChannelInfoOpcode,1715,35,3,
            LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.MotionOpcode,LocalEntryPackets.QuestAcceptOpcode,
            LocalHotkeyPackets.SaveOpcode,LocalGameOptionPackets.SaveOpcode,13,15,16,37,191,45})
            BodyProbes.Register(op,probe);
        foreach(ushort op in new ushort[]{11,9,17})
            yield return new(new(TransportKind.Channel,PacketDirection.ClientToServer,0,op),new Handler(this));
    }
    // SERVE100_NATIVE_CODEC_PROBE=1：原生 codec 探针开关，默认关闭，原有行为不变。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,object> _townReadySessions=new();
    private static readonly bool NativeCodecProbe=Environment.GetEnvironmentVariable("SERVE100_NATIVE_CODEC_PROBE")=="1";
    private const ushort NativeHandshakeOpcode=1554;
    // 未打补丁的客户端用 684 查重名（包体与 S9A1 的 692 相同：u32 长度 + GBK 名字），成品服回 1/684 = 01。
    private const ushort NativeNameOpcode=684;
    // 对照原版（成品服抓包 fin-create-20261213-223755）：这些请求成品服都回固定的同号包，我们以前不回，客户端会一直等。
    // 1/2   点「创建角色」→ 回 01（不回就进不了创角界面）
    // 1/637 选角界面初始化 → 回 01
    // 1/1499 进城后 → 回 01 01；1/1873 进城后 → 回 01
    private static readonly Dictionary<ushort,byte[]> NativeFixedReplies=new()
    {
        [2]=Fixed(16,0x01),[637]=Fixed(8,0x01),[1499]=Fixed(8,0x01,0x01),[1873]=Fixed(8,0x01),
        // 1/433 进城时客户端必发，成品服回 112 字节（7 组状态行）；不回则客户端一直挂着这个请求。
        [433]=Convert.FromHexString("0107000000000000000000000000000100000000000000000001FF000002000000000000000000020F1500000300000000000000000003041317000004000000000000000000040B121611000005000000000000000000040C1317140000060000000000000000000405111412000000"),
    };
    private static byte[] Fixed(int length,params byte[] head){var body=new byte[length];head.CopyTo(body,0);return body;}
    // 对照原版：成品服回角色列表 0/2 之后紧跟 0/1767（16 字节 0）。
    private const ushort NativeRosterTrailerOpcode=1767;
    // 原生客户端先发 1554 和 1/1，登录结果要等它的 1/1 到了再发（成品服与 115CN 的顺序）。
    private readonly Dictionary<GameSession,List<byte[]>> _deferredLogin=new();
    private async ValueTask SendOrDefer(RouteContext context,byte[] raw,CancellationToken token)
    {
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
        {lock(_deferredLogin){if(!_deferredLogin.TryGetValue(context.Session,out var list))_deferredLogin[context.Session]=list=[];list.Add(raw);}return;}
        await context.SendAsync(raw,token);
    }
    private List<byte[]> TakeDeferred(GameSession session)
    {lock(_deferredLogin){if(_deferredLogin.Remove(session,out var list))return list;return [];}}
    public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
    {
        if(transport!=TransportKind.Game)return;
        var (kind,type)=context.ChannelId switch
        {
            19=>(LocalChannelKind.Town,(byte)1),
            LocalChannelCatalog.FreeDuelId when _channels!=null=>(LocalChannelKind.FreeDuel,(byte)13),
            252 when _channels!=null=>(LocalChannelKind.RankedDuel,(byte)8),
            63 when _channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.OculusId&&row.Type==63)==true
                =>(LocalChannelKind.Oculus,(byte)63),
            _=>throw new InvalidOperationException("Unsupported game channel")
        };
        await _admission.WaitAsync(token);
        try
        {
            // Join the old owner, never the old socket cleanup (which also uses this gate).
            var old=_active;
            if(old!=null && old!=context.Session){old.Cancel();await old.Completion.WaitAsync(token);}
            _active=context.Session;
            var result=await context.Session.SubmitAsync(new LocalLoginCommand(kind),token);
            var outcome=(LocalEntryOutcome)result.Outcome!;
            await context.RecordResultAsync("LocalAccount"+outcome.Status,$"session={context.Session.Id}; account={outcome.State.Account}; epoch={outcome.State.Epoch}");
            if(outcome.Status!=LocalEntryStatus.LoggedIn)throw new IOException("Local account could not be durably admitted: "+outcome.Status);
            if(context.NativeChannelInformation)
            {
                // One initial notification per admitted connection, before ACK1.
                // The same checked identity is used by every later actor projection.
                byte channel=LocalActorProjection.Channel(context);
                byte[] material=System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength);
                // 原生 codec 探针（对照成品服）：记录本连接发出的 334 字节 material，用于从客户端内存反推 14 个算法密钥的布局。
                if(NativeCodecProbe)await context.RecordResultAsync("NativeCodecMaterial",Convert.ToHexString(material));
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalChannelInformationPackets.Opcode,0,
                    LocalChannelInformationPackets.Create(channel,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),material)),token);
            }
            // 原生客户端（成品服流程）先发 1554 密钥交换和 1/1 登录请求，服务端不能抢先推登录结果。
            if(!NativeCodecProbe)
            await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,
                LocalEntryPackets.Login(checked((uint)_channelPort(context.ChannelId)),type)),token);
            if(!outcome.State.GameOptions.IsDefaultOrEmpty)
                await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalGameOptionPackets.NotificationOpcode,0,
                    LocalGameOptionPackets.Restore(outcome.State.GameOptions.AsSpan())),token);
            if(!outcome.State.Hotkeys.IsDefaultOrEmpty)
                await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalHotkeyPackets.NotificationOpcode,0,
                    LocalHotkeyPackets.Restore(outcome.State.Hotkeys.AsSpan())),token);
        }
        finally {_admission.Release();}
    }
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        if(transport!=TransportKind.Game)return;
        try {await store.ReleaseOwnerAsync(session.Id,CancellationToken.None);}
        finally
        {
            TakeDeferred(session);
            await _admission.WaitAsync();
            try {if(_active==session)_active=null;}
            finally {_admission.Release();}
        }
    }
    public static byte[] ReadChannelScript(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        string text=File.ReadAllText(path,new UTF8Encoding(false,true));
        int start=text.IndexOf("[server]",StringComparison.OrdinalIgnoreCase);
        if(start<0)throw new InvalidDataException("Channel script has no server section");
        var row=Regex.Match(text[start..],@"(?m)^\s*19\s+`[^`]*`\s+\d+\s+`[^`]*`[^\r\n]*");
        if(!row.Success)throw new InvalidDataException("Channel 19 is absent from the matching external script");
        string online=Regex.Replace(row.Value.Trim(),@"^(19\s+`[^`]*`\s+)\d+",m=>m.Groups[1].Value+"22");
        return Encoding.UTF8.GetBytes(text[..start]+"[server]\n0\n"+online+"\n[/server]\n");
    }
    public static LocalCharacterView View(LocalCharacter c) => LocalSpecialAssetsModule.Decorate(c,new(c.Id,c.Name,c.Job,c.Level,c.Gameplay.Progression.GrowType,c.Created,Stats(c.Stats),!LocalTutorialRules.Pending(c),
        checked((byte)c.Town),checked((byte)c.Area),c.X,c.Y,c.Direction,c.State,
        Experience:c.Gameplay.Progression.Experience,
        FatigueUsed:c.Gameplay.Initialized?checked((ushort)(c.Gameplay.Progression.FatigueLimit-c.Gameplay.Progression.Fatigue)): (ushort)0,
        FatigueLimit:c.Gameplay.Progression.FatigueLimit,
        Weapon:c.Weapon is {} weapon ? new(weapon.TemplateId,weapon.QualitySeed,weapon.Durability) : null)
        {BuffSkill=c.Gameplay.BuffRegistration is {Skill:>0} buff&&c.Gameplay.Skills.Any(s=>s.Id==buff.Skill&&s.Level>0)?buff.Skill:(ushort)0,
            Worn=c.Worn.Select(LocalAssetsModule.EquipmentView).ToArray(),EquipmentSlotMask=(byte)(LocalEquipmentSlotRules.UnlockMask(c.Gameplay.Quests)|(c.Gameplay.AuraSkinUnlocked?8:0)|(c.Gameplay.PetSkinUnlocked?32:0)),
            RenamePending=LocalCharacterRenameRules.State(c).Pending,PurchasedRename=LocalCharacterRenameRules.State(c).PendingSource==LocalCharacterRenameRules.PurchaseSource});
    private static byte[] Stats(LocalCharacterStats s)
    {
        return LocalEntryPackets.Stats(new LocalStatsView(checked((uint)s.Get("hp_max")),checked((uint)s.Get("mp_max")),
            checked((ushort)s.Get("strength")),checked((ushort)s.Get("vitality")),checked((ushort)s.Get("intelligence")),checked((ushort)s.Get("spirit")),
            checked((short)s.Get("fire_resistance")),checked((short)s.Get("water_resistance")),checked((short)s.Get("dark_resistance")),checked((short)s.Get("light_resistance")),
            checked((uint)s.Get("inventory_limit")),checked((ushort)s.Get("hp_regen_speed")),checked((ushort)s.Get("mp_regen_speed")),checked((uint)s.Get("move_speed")),
            checked((ushort)s.Get("attack_speed")),checked((ushort)s.Get("cast_speed")),checked((ushort)s.Get("hit_recovery")),checked((ushort)s.Get("jump_power")),checked((uint)s.Get("weight"))));
    }
    private sealed class Handler(LocalEntryModule module) : IFrameHandler, IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            if(packet.Transport!=TransportKind.Game)return true;
            var body=packet.Body;
            try
            {
                switch(packet.Opcode)
                {
                    case 8: LocalEntryPackets.ReadListRequest(body);break;
                    case 679: LocalEntryPackets.ReadEmptyRosterProbeRequest(body);break;
                    case 692 or NativeNameOpcode: LocalEntryPackets.ReadNameRequest(body);break;
                    case 5:
                        var create=LocalEntryPackets.ReadCreateRequest(body);
                        return LocalEntryPackets.IsSupportedCreateOptions(create.Job,create.Options);
                    case 4: LocalEntryPackets.ReadSelectRequest(body);break;
                    case 143: LocalEntryPackets.ReadBootstrapRequest(body);break;
                    case 120 or 63 or 7 or LocalDuelEntryPackets.ChannelInfoOpcode: LocalEntryPackets.ReadEmptyRequest(body);break;
                    case 1715: LocalEntryPackets.ReadPingRequest(body);break;
                    case 35: LocalEntryPackets.ReadPositionRequest(body);break;
                    case 3: LocalEntryPackets.ReadExitRequest(body);break;
                    case LocalEntryPackets.TownChangeOpcode: LocalEntryPackets.ReadTownChangeRequest(body);break;
                    case LocalEntryPackets.RoomReturnOpcode: LocalEntryPackets.ReadRoomReturnRequest(body);break;
                    case LocalEntryPackets.MotionOpcode: LocalEntryPackets.ReadMotionRequest(body);break;
                    case LocalEntryPackets.QuestAcceptOpcode: LocalEntryPackets.ReadQuestAcceptRequest(body);break;
                    case LocalHotkeyPackets.SaveOpcode: LocalHotkeyPackets.ReadSave(body);break;
                    case LocalGameOptionPackets.SaveOpcode: LocalGameOptionPackets.ReadSave(body);break;
                    case 13: LocalPartyPackets.ReadLeave(body);break;
                    case 15: LocalDungeonPackets.ReadSelector(body);break;
                    case 16: RequestParser.Enter(body);break;
                    case 37: LocalDungeonPackets.ReadLoaded(body);break;
                    case 191: LocalDungeonPackets.ReadSceneControl(body);break;
                    case 45: LocalDungeonPackets.ReadMove(body);break;
                }
                return true;
            }
            catch(ProtocolException) {return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Transport==TransportKind.Channel)return await Channel(packet,context,token);
            if(packet.Opcode==NativeHandshakeOpcode)
            {
                // 成品服抓包：S>C 1/1554 = 01 + 15 个 0。
                var ack=new byte[16];ack[0]=1;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,NativeHandshakeOpcode,packet.Sequence,ack),token);
                return new("NativeHandshake");
            }
            if(packet.Opcode==1)
            {
                var deferred=module.TakeDeferred(context.Session);
                foreach(var raw in deferred)await context.SendAsync(raw,token);
                return new("NativeLogin",$"released={deferred.Count}");
            }
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&NativeFixedReplies.TryGetValue(packet.Opcode,out var fixedReply))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,fixedReply),token);
                return new("NativeFixedReply",$"1/{packet.Opcode}");
            }
            SessionCommand command;
            switch(packet.Opcode)
            {
                case 13: command=new LocalPartyLeaveCommand(LocalPartyPackets.ReadLeave(packet.Body));break;
                case 15: command=new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));break;
                case 16:
                    var dungeon=RequestParser.Enter(packet.Body);
                    command=new LocalDungeonEnterCommand(dungeon.Dungeon,LocalDungeonPackets.SupportedOptions(dungeon),dungeon.QuestHint)
                        {Difficulty=dungeon.Difficulty,ChallengeStage=dungeon.Field5};break;
                case 37: LocalDungeonPackets.ReadLoaded(packet.Body);command=new LocalDungeonLoadedCommand();break;
                case 191: var control=LocalDungeonPackets.ReadSceneControl(packet.Body);command=new LocalDungeonSceneControlCommand(control.State,control.Kind);break;
                case 45: var destination=LocalDungeonPackets.ReadMove(packet.Body);command=new LocalDungeonMoveCommand(destination.X,destination.Y){Layer=destination.Layer,Sequence=packet.Sequence};break;
                case 8: LocalEntryPackets.ReadListRequest(packet.Body);command=new LocalListCommand();break;
                case 679: LocalEntryPackets.ReadEmptyRosterProbeRequest(packet.Body);command=new LocalEmptyRosterProbeCommand();break;
                case 692 or NativeNameOpcode: command=new LocalNameCheckCommand(LocalEntryPackets.ReadNameRequest(packet.Body));break;
                case 5:
                    var create=LocalEntryPackets.ReadCreateRequest(packet.Body);
                    if(!LocalEntryPackets.IsSupportedCreateOptions(create.Job,create.Options))
                    {
                        await context.RecordResultAsync("PENDING_CreateOptions",Convert.ToHexString(create.Options));
                        await Reply(5,LocalEntryPackets.Failure(18));return new("PENDING","Unconfirmed create options rejected; no state/database change");
                    }
                    command=new LocalCreateCommand(create.Job,create.Name,LocalEntryPackets.ReadCreateGrowType(create.Job,create.Options));break;
                case 4: command=new LocalSelectCommand(LocalEntryPackets.ReadSelectRequest(packet.Body).Index);break;
                case 143:
                    var bootstrap=LocalEntryPackets.ReadBootstrapRequest(packet.Body);
                    command=bootstrap.CompletesOpening
                        &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} opening&&LocalTutorialRules.Pending(opening)
                        ?new LocalTutorialCompleteCommand():new LocalTownSyncCommand(BootstrapOnly:true);break;
                case 120: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalTownSyncCommand();break;
                case 63: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalAccountInfoCommand();break;
                case LocalHotkeyPackets.SaveOpcode:command=new LocalSaveHotkeysCommand(LocalHotkeyPackets.ReadSave(packet.Body));break;
                case LocalGameOptionPackets.SaveOpcode:command=new LocalSaveGameOptionsCommand(LocalGameOptionPackets.ReadSave(packet.Body));break;
                case LocalDuelEntryPackets.ChannelInfoOpcode:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalDuelChannelInfoCommand();break;
                case 1715:
                    var ping=LocalEntryPackets.ReadPingRequest(packet.Body);
                    var heartbeat=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
                    if(heartbeat.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})throw new ProtocolException("Heartbeat from retired local account");
                    await Reply(1715,LocalEntryPackets.PingAccepted(ping.Tick));return new("LocalPing");
                case 35:
                    var position=LocalEntryPackets.ReadPositionRequest(packet.Body);
                    command=new LocalPositionCommand(position.X,position.Y,position.GridDirection,position.Speed);break;
                case LocalEntryPackets.TownChangeOpcode:
                    var townChange=LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                    if(context.Session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
                        &&townChange.OpaqueTail.AsSpan().IndexOfAnyExcept((byte)0)>=0)
                        throw new ProtocolException("Oculus lobby transfer requires the native zero extended fields");
                    command=new LocalTownChangeCommand(townChange.Town,townChange.Area,townChange.X,townChange.Y,
                        townChange.Direction,townChange.PreviousTown,townChange.PreviousArea)
                        {TransitionKind=townChange.CanonicalSeriaWarpKind,TargetNpcId=townChange.CanonicalTargetNpcId};break;
                case LocalEntryPackets.RoomReturnOpcode:
                    LocalEntryPackets.ReadRoomReturnRequest(packet.Body);command=new LocalRoomReturnCommand();break;
                case LocalEntryPackets.MotionOpcode:
                    var motion=LocalEntryPackets.ReadMotionRequest(packet.Body);
                    command=new LocalMotionCommand(motion.X,motion.Y,motion.GridDirection,motion.Speed,
                        motion.VisualState,motion.StateParameter);break;
                case 7: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalReturnCommand();break;
                case 3: command=new LocalExitCommand(LocalEntryPackets.ReadExitRequest(packet.Body).Reason);break;
                case LocalEntryPackets.QuestAcceptOpcode:
                    command=new LocalRejectQuestCommand(LocalEntryPackets.ReadQuestAcceptRequest(packet.Body).QuestId);break;
                default:throw new ProtocolException("Unregistered local entry opcode");
            }
            var result=await context.Session.SubmitAsync(command,token);
            if(result.Outcome is LocalPartyLeaveOutcome leave)
            {
                await Reply(13,LocalPartyPackets.LeaveReply(leave.Accepted));
                if(!leave.Accepted)await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    "当前无法退出队伍，请先结束挑战、返回城镇并等待加载完成。"));
                if(leave.Accepted&&leave.PartyIndex is {} index)
                    await Notice(9,LocalPartyPackets.Remove(index,0,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0));
                if(leave.Accepted&&leave.Channel?.Position is {} point)
                {
                    var actor=View(leave.Account.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                        X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
                    await Notice(23,LocalEntryPackets.Area(actor));await Notice(24,LocalEntryPackets.Town(actor));
                }
                await context.RecordResultAsync("LocalPartyLeave"+leave.Status,leave.Reason);
                return new("LocalPartyLeave"+leave.Status,leave.Reason);
            }
            if(result.Outcome is LocalTutorialOutcome tutorial)
            {
                if(!tutorial.Completed)throw new ProtocolException("Tutorial completion rejected: "+tutorial.Reason);
                await Reply(143,LocalEntryPackets.BootstrapAccepted());
                await LocalTutorialModule.ProjectCompletionAsync(tutorial,context,packet.Sequence,token);
                await context.RecordResultAsync("LocalTutorialCompleted","Opening completion saved; UI=NOT_OBSERVED");
                return new("LocalTutorialCompleted");
            }
            if(result.Outcome is LocalDungeonOutcome dungeonOutcome)
                return await LocalDungeonFlow.SendAsync(packet,dungeonOutcome,context,token);
            var outcome=(LocalEntryOutcome)result.Outcome!;
            await context.RecordResultAsync("LocalEntry"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Status,outcome.FailurePhase,outcome.State.Account,outcome.State.Epoch,outcome.State.Phase,Character=outcome.State.Selected?.Id,
                CharacterRevision=outcome.State.Selected?.Revision,X=outcome.State.Selected?.X,Y=outcome.State.Selected?.Y,
                Town=outcome.State.Selected?.Town,Area=outcome.State.Selected?.Area,Direction=outcome.State.Selected?.Direction}));
            if(packet.Opcode==LocalEntryPackets.RoomReturnOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
            {
                // Fixed fae explicitly rejects1418 with legacy00/00. Only a
                // confirmed business rejection uses it; lease/storage/unknown
                // commit failures keep the existing retirement/fault path.
                await Reply(LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.Failure(0));
                return new("LocalEntryRejected",outcome.Status.ToString());
            }
            if(packet.Opcode==4&&outcome.Status==LocalEntryStatus.OculusSelectionUnavailable)
            {
                await Reply(4,LocalEntryPackets.Failure(0));
                return new("LocalEntryOculusSelectionUnavailable");
            }
            if(packet.Opcode==LocalEntryPackets.TownChangeOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
            {
                var rejected=(LocalTownChangeCommand)command;
                await Reply(LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.TownChangeRejected(rejected.Town,rejected.Area));
                return new("LocalEntryRejected",outcome.Status.ToString());
            }
            if(outcome.Status is LocalEntryStatus.LeaseLost or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
                throw new ProtocolException("Local entry session/phase rejected: "+outcome.Status);
            if(outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.NameTaken or LocalEntryStatus.CapacityReached
                or LocalEntryStatus.JobUnavailable or LocalEntryStatus.PersistenceFailure)
            {
                if(packet.Opcode is not (5 or 692 or NativeNameOpcode))throw new ProtocolException("No confirmed wire failure envelope for this local entry rejection: "+outcome.Status);
                byte code=outcome.Status==LocalEntryStatus.PersistenceFailure ? (byte)2
                    : packet.Opcode is 692 or NativeNameOpcode ? (byte)(outcome.Status==LocalEntryStatus.NameTaken?20:23)
                    : (byte)(outcome.Status==LocalEntryStatus.CapacityReached?4:18);
                await Reply(packet.Opcode,LocalEntryPackets.Failure(code));return new("LocalEntry"+outcome.Status,outcome.FailurePhase);
            }
            var state=outcome.State;
            switch(outcome.Status)
            {
                case LocalEntryStatus.List: await Roster();
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)await Notice(NativeRosterTrailerOpcode,new byte[16]);break;
                case LocalEntryStatus.EmptyRosterProbeRejected: await Reply(679,LocalEntryPackets.Failure(0));break;
                case LocalEntryStatus.NameAvailable: await Reply(packet.Opcode,LocalEntryPackets.Ack());break;
                case LocalEntryStatus.Created:
                    var created=state.Characters.Single(c=>string.Equals(c.Name,((LocalCreateCommand)command).Name,StringComparison.Ordinal));
                    await Reply(5,LocalEntryPackets.CreateAccepted(View(created)));await Roster();break;
                case LocalEntryStatus.Selected:
                    GoldenGate.MarkSelected(context.Session);
                    var selected=View(state.Selected!);
                    var selectedChannel=context.Session.Snapshot.Get<LocalChannelState>();
                    uint initialTown=selectedChannel?.Kind switch
                    {LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel=>10U,LocalChannelKind.Oculus=>81U,_=>0U};
                    // 1/4 的 30 格是进行中任务。成品服样本第一格是教程任务 3145/progress=1；
                    // 教程已完成的角色补这一格，让客户端按“已接引导任务”进入城镇而不是重开教程。
                    var activeQuests=state.Selected!.Gameplay.Quests.Active.Keys.OrderBy(id=>id)
                        .Select(id=>(Id:id,Progress:1u)).ToList();
                    if(selected.TutorialDone&&!activeQuests.Any(row=>row.Id==3145))activeQuests.Insert(0,(3145,1u));
                    await Reply(4,LocalEntryPackets.Select(selected,initialTown,
                        initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,DateTimeOffset.UtcNow),
                        initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.SkillMaster,DateTimeOffset.UtcNow),
                        LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.Crystal,DateTimeOffset.UtcNow),
                        // 对照原版 1/4：未打补丁的 37.9.13 客户端没有 TownByte 桩，读的是 234 字节旧布局
                        // （offset222 = town 38）。发 nativeOpening 布局会让 1/4 处理器越界崩溃（BugTrace 0x4F2B0DE）。
                        nativeOpening:!Serve100.Protocol.Native.NativeGameCodec.Enabled&&state.Selected!.Gameplay.Tutorial is not null,
                        activeQuests:activeQuests.Select(row=>((ushort)row.Id,row.Progress)).ToArray()));await Notice(1378,LocalEntryPackets.Level(selected));
                    await GoldenInject("select.txt");break;
                case LocalEntryStatus.DuelLoading:
                    await Sync();var duel=DuelView();
                    await Notice(LocalEntryPackets.SceneIndexInitializeOp,LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,duel));await Notice(2,LocalActorProjection.Mode1(context,duel));
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,LocalDuelEntryPackets.SceneComplete());
                    await Notice(LocalEntryPackets.ActorDisplayOpcode,LocalActorProjection.ActorDisplayRemove(context,duel,context.NativePartyNotices));
                    await Notice(22,LocalEntryPackets.Position(duel));await Notice(23,LocalEntryPackets.Area(duel));
                    await Wallet();await Notice(24,LocalEntryPackets.Town(duel));
                    await Notice(41,LocalDuelEntryPackets.EmptyRooms());
                    await context.RecordResultAsync("DuelProjectionSent",$"channel={context.ChannelId}; UI=NOT_OBSERVED");break;
                // Native actor mode3 is an inspect response and opens personal info.
                // Use the ordinary full actor update for ready-time synchronization.
                case LocalEntryStatus.DuelReady:
                    await Sync();await Notice(2,LocalActorProjection.Mode1(context,DuelView(),full:true));break;
                case LocalEntryStatus.OculusLoading:
                case LocalEntryStatus.TownLoading:
                    await Sync();var loading=outcome.Status==LocalEntryStatus.OculusLoading?OculusView():View(state.Selected!);
                    await Notice(LocalEntryPackets.SceneIndexInitializeOp,LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,loading));await Notice(2,LocalActorProjection.Mode1(context,loading));
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,LocalEntryPackets.SceneComplete());
                    // Native town initialization already registers the local
                    // solo actor. N9 is an actual party membership operation.
                    if(!context.NativePartyNotices)await Notice(LocalEntryPackets.ActorDisplayOpcode,
                        LocalActorProjection.ActorDisplayRemove(context,loading,false));
                    // 原生客户端：成品服教程角色进城也发完整城镇包，再由客户端自己请求副本。
                    if(outcome.Status==LocalEntryStatus.TownLoading&&LocalTutorialRules.Pending(state.Selected!)&&!Serve100.Protocol.Native.NativeGameCodec.Enabled)
                    {await Wallet();break;} // Outer tutorial route starts after all initial projections.
                    await Notice(120,LocalEntryPackets.TownScene());
                    await Notice(22,LocalEntryPackets.Position(loading));await Notice(23,LocalEntryPackets.Area(loading));
                    await Wallet();
                    await Notice(24,LocalEntryPackets.Town(loading));
                    await GoldenInject("loading.txt");
                    await context.RecordResultAsync(outcome.Status==LocalEntryStatus.OculusLoading?"OculusProjectionSent":"TownProjectionSent",
                        "Awaiting subsequent client synchronization; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.OculusReady:
                case LocalEntryStatus.TownReady:
                    await Sync();await Notice(2,LocalActorProjection.Mode1(context,outcome.Status==LocalEntryStatus.OculusReady?OculusView():View(state.Selected!),full:true));
                    await GoldenInject();GoldenGate.Release(context.Session);
                    _townReadySessions.TryAdd(context.Session,new object());
                    await context.RecordResultAsync("TownSynchronizationConfirmed","Native visual loading barrier PENDING; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.AlreadyTownReady:
                    // 成品服：同一连接里客户端第二次发 C120 只回 1/120 + 完整 Mode1，不重建场景。
                    // 重投影（0/362 场景初始化 + Mode0）会把刚加载好的城镇重置，传送门不再切图。
                    if(_townReadySessions.TryGetValue(context.Session,out _))
                    {
                        await Sync(); // 成品服第二次 1/120 只回 01 00，不附带实体包；客户端随后发 1/1873。
                        await context.RecordResultAsync("TownSynchronizationRepeated","Same-connection C120; light reply");break;
                    }
                    // 新进程登录后客户端会直接重发C120。只回2字节ACK时它拿不到任何场景，
                    // 会落回默认房间（赛利亚房间）并断开；这里按城镇加载再投影一次完整场景。
                    _townReadySessions.TryAdd(context.Session,new object());
                    await Sync();var replay=View(state.Selected!);
                    await Notice(LocalEntryPackets.SceneIndexInitializeOp,LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,replay));await Notice(2,LocalActorProjection.Mode1(context,replay));
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,LocalEntryPackets.SceneComplete());
                    if(!context.NativePartyNotices)await Notice(LocalEntryPackets.ActorDisplayOpcode,
                        LocalActorProjection.ActorDisplayRemove(context,replay,false));
                    await Notice(120,LocalEntryPackets.TownScene());
                    await Notice(22,LocalEntryPackets.Position(replay));await Notice(23,LocalEntryPackets.Area(replay));
                    await Wallet();
                    await Notice(24,LocalEntryPackets.Town(replay));
                    await context.RecordResultAsync("TownProjectionReplayed","Already-ready reconnect re-projection; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.TownSyncIgnored:await Sync();break;
                case LocalEntryStatus.AccountInfo:
                    await Reply(63,LocalEntryPackets.Ack());
                    await Wallet();break;
                case LocalEntryStatus.DuelChannelInfo:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.ChannelInfo());break;
                case LocalEntryStatus.DuelChannelInfoUnavailable:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.Unavailable());break;
                case LocalEntryStatus.Returned:await Reply(7,LocalEntryPackets.Ack());await Roster();break;
                case LocalEntryStatus.Exited:await Reply(3,LocalEntryPackets.ExitAccepted());break;
                case LocalEntryStatus.PendingQuestRejected:
                    // Fixed fae rejection and captured op31 failure are 00 00
                    // on wire; the existing launcher expands error U8 to U16.
                    await Reply(LocalEntryPackets.QuestAcceptOpcode,LocalEntryPackets.Failure(0));
                    await context.RecordResultAsync("PENDING_QuestRejected",$"quest={((LocalRejectQuestCommand)command).QuestId}; not accepted; no state/database change");break;
                case LocalEntryStatus.PositionSaved:break; // Native C2S35 has no class1 ACK.
                case LocalEntryStatus.DuelMovementObserved:break; // Same silent35/623 contract; session projection only.
                case LocalEntryStatus.OculusMovementObserved:break; // Channel position only; no native movement ACK.
                case LocalEntryStatus.OculusAreaChanged:
                    var oculusArea=OculusView();
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(oculusArea));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(oculusArea));break;
                case LocalEntryStatus.DuelArcadeEntrance:
                case LocalEntryStatus.DuelAreaChanged:
                    var arcadeEntrance=DuelView();
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(arcadeEntrance));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(arcadeEntrance));break;
                case LocalEntryStatus.DungeonMotionObserved:break; // Dungeon motion must not overwrite the durable town return point.
                case LocalEntryStatus.MotionSaved:break; // Fixed fae623 has no gameplay reply.
                case LocalEntryStatus.TownAreaChanged:
                case LocalEntryStatus.TownAreaReplay:
                    var town=View(state.Selected!);
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(town));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(town));break;
                case LocalEntryStatus.RoomReturned:
                case LocalEntryStatus.RoomReturnReplay:
                    var returned=View(state.Selected!);
                    await Reply(LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.RoomReturnAccepted());
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(returned));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(returned));break;
            }
            return new("LocalEntry"+outcome.Status);
            ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
            ValueTask GoldenInject(string name="ready.txt")=>GoldenGate.InjectAsync(name,
                (cls,op,body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token));
            ValueTask Roster()=>Notice(2,LocalEntryPackets.Roster(state.Characters.Select(View).ToArray(),LocalCharacterSlots.Capacity(state.Premium)));
            ValueTask Wallet()=>Notice(53,LocalEntryPackets.AccountWallet(state.Cera));
            ValueTask Sync()=>Reply(packet.Opcode,packet.Opcode==143?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted());
            LocalCharacterView DuelView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>() ?? throw new ProtocolException("Duel channel identity is absent");
                var spawn=channel.Position ?? LocalDuelEntryRules.Spawn(channel.Kind);
                return View(LocalSkillBuilds.Display(state.Selected!,LocalSkillBuilds.IsDuel(channel))) with {Town=checked((byte)spawn.Town),Area=checked((byte)spawn.Area),
                    X=spawn.X,Y=spawn.Y,Direction=spawn.Direction,AreaState=0};
            }
            LocalCharacterView OculusView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>();
                if(channel is not {Kind:LocalChannelKind.Oculus,Position:{} point})
                    throw new ProtocolException("Oculus channel position is absent");
                return View(state.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
            }
        }
        private async ValueTask<RouteResult> Channel(WirePacket p,RouteContext context,CancellationToken token)
        {
            int length=p.Opcode switch {11=>32,9=>0,17=>24,_=>-1};
            if(p.Body.Length!=length)throw new ProtocolException("Channel request boundary mismatch");
            string key=DateTime.UtcNow.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"000006";
            var result=await context.Session.SubmitAsync(new ChannelHandshakeCommand(checked((byte)p.Opcode),key),token);
            var outcome=(ChannelHandshakeOutcome)result.Outcome!;
            if(!outcome.Accepted)throw new ProtocolException("Channel opcode/stage mismatch");
            byte opcode;byte[] body;
            if(p.Opcode==11)
            {opcode=12;var raw=new byte[36];Encoding.ASCII.GetBytes(outcome.State.Key).CopyTo(raw,4);body=raw;}
            else if(p.Opcode==9){opcode=10;body=ChannelProtection.Protect(module._channelScript,outcome.State.Key);}
            else
            {
                opcode=18;
                byte[] directory=module._channels?.Directory(id=>module._channelPort(id))
                    ??ChannelDirectoryPackets.Directory([new(19,checked((uint)module._gamePort()))]);
                body=ChannelProtection.Protect(directory,outcome.State.Key);
            }
            await context.SendAsync(PacketCodec.EncodeChannel(PacketDirection.ServerToClient,opcode,body),token);
            return new("ChannelHandshake","Confirmed AES→zlib outgoing order; directory uses actual bound Next game port");
        }
    }
}
