using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Wire adaptation only. All account/character state is published by the existing session owner.</summary>
public sealed class LocalEntryModule(ILocalEntryStore store, byte[] channelScript, Func<int> gamePort,
    LocalChannelCatalog? channels=null,Func<int,int>? channelPort=null,RemoteAccounts? remoteAccounts=null,
    LocalPartyWorld? world=null,ServerOptions? serverOptions=null,LocalPartyOptions? partyOptions=null,
    LocalDuelLobby? duelLobby=null,LocalGuildService? guilds=null,ILocalQuestCatalog? questCatalog=null,LocalChannelSettings? channelSettings=null) : IConnectionLifecycle, IDisposable
{
    // 登录、顶号、旧连接清理只串行化同一账号。字典锁仅用于取得和归还引用，
    // 等待旧会话落盘、数据库或网络时，其他账号可独立准入。
    private sealed class Admission
    {
        public readonly SemaphoreSlim Gate=new(1,1);
        public GameSession? Owner;
        public int Users;
    }
    private readonly Dictionary<string,Admission> _admissions=new(StringComparer.Ordinal);
    private async ValueTask<Admission> EnterAdmissionAsync(string account,CancellationToken token)
    {
        Admission entry;
        lock(_admissions)
        {
            if(!_admissions.TryGetValue(account,out entry!))_admissions.Add(account,entry=new());
            entry.Users++;
        }
        try {await entry.Gate.WaitAsync(token);return entry;}
        catch {ReturnAdmission(account,entry,acquired:false);throw;}
    }
    private void ReturnAdmission(string account,Admission entry,bool acquired=true)
    {
        if(acquired)entry.Gate.Release();
        lock(_admissions)
        {
            // 等待中的连接也持有引用，避免同一账号被拆到两把锁上。
            if(--entry.Users!=0||entry.Owner!=null)return;
            _admissions.Remove(account);
            entry.Gate.Dispose();
        }
    }
    private readonly LocalGuildService? _guilds=guilds;
    private readonly ILocalQuestCatalog? _questCatalog=questCatalog;
    internal LocalGuildService? Guilds=>_guilds;
    private ValueTask<byte[]?> SavedSquadsAsync(RouteContext context,CancellationToken token)=>LocalNativeGapModule.SavedSquads(store,context,token);
    private ValueTask EnterRaidAsync(RouteContext context)=>LocalRaidModule.EnterDirectoryAsync(store,context);
    private ValueTask LeaveRaidAsync(GameSession session,bool disconnect)=>LocalRaidModule.ExitDirectoryAsync(store,session,disconnect);
    private readonly byte[] _channelScript=channelScript;
    private readonly Func<int> _gamePort=gamePort;
    private readonly LocalChannelCatalog? _channels=channels;
    private readonly LocalChannelSettings? _channelSettings=channelSettings;
    internal static byte[]? SeriaSign(LocalCharacter? character,byte channelType)
        =>channelType==22&&character is {Town:38,Area:1}
            ?LocalEntryPackets.SeriaSign(character.RoomReturnPoint?.Town??38):null;
    private readonly Func<int,int> _channelPort=channelPort ?? (id=>id==19?gamePort():throw new InvalidOperationException("Channel endpoint is unavailable"));
    // 外网多账号：连接时还不知道账号，等 1/1 带上登录令牌再准入。
    private readonly RemoteAccounts? _remoteAccounts=remoteAccounts;
    private readonly LocalPartyWorld? _world=world;
    private readonly LocalDuelLobby? _duelLobby=duelLobby;
    private readonly ServerOptions? _serverOptions=serverOptions;
    private readonly LocalPartyOptions? _partyOptions=partyOptions;
    private readonly Dictionary<GameSession,uint> _routingKeys=new();
    private readonly Dictionary<GameSession,(LocalChannelKind Kind,byte Type)> _pendingAdmission=new();
    private sealed record JobEffectRestore(long Started);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,JobEffectRestore> _jobEffects=new();
    internal TimeProvider OptionClock {get;init;}=TimeProvider.System;
    public void Dispose()
    {
        lock(_admissions)
        {
            foreach(var entry in _admissions.Values)entry.Gate.Dispose();
            _admissions.Clear();
        }
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{8,679,692,5,6,4,120,143,63,1715,35,7,3,13,LocalEntryPackets.QuestAcceptOpcode,
            LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.MotionOpcode,15,16,37,45,191,
            LocalDungeonPackets.OperationHopeSelectOpcode,
            LocalDuelEntryPackets.ChannelInfoOpcode,LocalGameOptionPackets.SaveOpcode,LocalHotkeyPackets.SaveOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
        // 原生 codec（未打补丁的客户端）：1554 密钥确认 + 1/1 登录请求，见 Serve100.Protocol.Native.NativeGameCodec。
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
            foreach(ushort op in new ushort[]{NativeHandshakeOpcode,1,NativeNameOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
        // 原生包体按块补齐，各 op 的真实长度由这里的解析探针来选（见 TcpServer 的 LengthCandidates 循环）。
        var probe=new Handler(this);
        foreach(ushort op in new ushort[]{8,679,692,NativeNameOpcode,5,6,4,143,120,63,7,LocalDuelEntryPackets.ChannelInfoOpcode,1715,35,3,
            LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.MotionOpcode,LocalEntryPackets.QuestAcceptOpcode,
            LocalHotkeyPackets.SaveOpcode,LocalGameOptionPackets.SaveOpcode,13,15,16,37,191,45,LocalDungeonPackets.OperationHopeSelectOpcode})
            BodyProbes.Register(op,probe);
        foreach(ushort op in new ushort[]{11,9,17})
            yield return new(new(TransportKind.Channel,PacketDirection.ClientToServer,0,op),new Handler(this));
    }
    // SERVE100_NATIVE_CODEC_PROBE=1：原生 codec 探针开关，默认关闭，原有行为不变。
    private static readonly bool NativeCodecProbe=Environment.GetEnvironmentVariable("SERVE100_NATIVE_CODEC_PROBE")=="1";
    // 组队副本只支持普通副本；带专属准入/资产事务的特殊副本仍需单人进入。
    private static bool PartyUnsupported(uint dungeon)=>LocalWisdomRules.Supported(dungeon)||dungeon==100000005||LocalRubyCurse.Supported(dungeon)
        ||LocalDarkDimension.Supported(dungeon)||LocalEmpireArenaRules.Supported(dungeon)
        ||LocalSirocoChallenge.Supported(dungeon)
        ||LocalStormLaneRules.Supported(dungeon)||LocalAbaddonRules.Supported(dungeon)||LocalGriefRules.Supported(dungeon)
        ||LocalGraveRules.Supported(dungeon)||LocalValleyTowerRules.Known(dungeon);
    private const ushort NativeHandshakeOpcode=1554;
    // 未打补丁的客户端用 684 查重名（包体与 692 相同：u32 长度 + GBK 名字），可用时回 1/684 = 01。
    private const ushort NativeNameOpcode=684;
    // 原生客户端先发 1554 和 1/1，登录结果要等它的 1/1 到了再发。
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
        var row=_channels?.Entries.FirstOrDefault(entry=>entry.Id==context.ChannelId);
        var (kind,type)=context.ChannelId switch
        {
            19=>(LocalChannelKind.Town,(byte)1),
            LocalChannelCatalog.WulingId=>row is {Type:56}?(LocalChannelKind.Town,(byte)56)
                :throw new InvalidOperationException("Unexpected Wuling channel type"),
            // 频道目录中的魔界大战是 62 号、类型 54。仅接入频道，副本仍按原有资格和目录判断。
            LocalChannelCatalog.EvildomWarId when row is {Type:54}
                =>(LocalChannelKind.Town,(byte)54),
            LocalChannelCatalog.WeiyangId when row is {Type:69}
                =>(LocalChannelKind.Town,(byte)69),
            // 流放者山脉是 71 号频道、类型 72（72 号频道是启示之夜）。
            LocalChannelCatalog.ExileId when row is {Type:72}
                =>(LocalChannelKind.Town,(byte)72),
            // 启示之夜 NPC 100000606 的 [select channel] 指向类型 74，剧情入口沿用夏特利 92/1。
            72 when row is {Type:74}
                =>(LocalChannelKind.Town,(byte)74),
            LocalChannelCatalog.BlackCrowId when row is {Type:73}
                =>(LocalChannelKind.Town,(byte)73),
            LocalChannelCatalog.EmpireArenaId when row is {Type:39}=>(LocalChannelKind.Town,(byte)39),
            LocalChannelCatalog.NormalFiendwarId when row is {Type:51}=>(LocalChannelKind.Town,(byte)51),
            LocalChannelCatalog.DarkDimensionId when row is {Type:71}=>(LocalChannelKind.Town,(byte)71),
            LocalChannelCatalog.AeternaId when row is {Type:75}=>(LocalChannelKind.Town,(byte)75),
            LocalRoad.NormalChannel when row is {Type:55}=>(LocalChannelKind.Town,(byte)55),
            LocalRoad.TrialChannel when row is {Type:77}=>(LocalChannelKind.Town,(byte)77),
            LocalChannelCatalog.FreeDuelId when row is {Type:13}=>(LocalChannelKind.FreeDuel,(byte)13),
            LocalChannelCatalog.RankedDuelId when row is {Type:8}=>(LocalChannelKind.RankedDuel,(byte)8),
            LocalChannelCatalog.FiendwarId when row is {Type:45}=>(LocalChannelKind.Fiendwar,(byte)45),
            LocalChannelCatalog.PreyId when row is {Type:50}=>(LocalChannelKind.Prey,(byte)50),
            LocalChannelCatalog.SirocoGuideId when row is {Type:68}=>(LocalChannelKind.Siroco,(byte)68),
            LocalChannelCatalog.OzmaGroupId when row is {Type:76}=>(LocalChannelKind.Ozma,(byte)76),
            LocalChannelCatalog.SirocoId when row is {Type:67}=>(LocalChannelKind.Siroco,(byte)67),
            LocalChannelCatalog.OzmaId when row is {Type:78}=>(LocalChannelKind.Ozma,(byte)78),
            _ when row is {Type:63}=>(LocalChannelKind.Oculus,(byte)63),
            _ when row is {Type:22}
                =>(LocalChannelKind.Town,(byte)22),
            _=>throw new InvalidOperationException("Unsupported game channel")
        };
        // A socket or a channel handshake alone must not retire a player on the roster.
        // Native local clients send C1 after N1. Plain clients still need an unsolicited S1.
        if(_remoteAccounts!=null||context.NativeChannelInformation&&Serve100.Protocol.Native.NativeGameCodec.Enabled)
        {
            lock(_pendingAdmission)_pendingAdmission[context.Session]=(kind,type);
            if(context.NativeChannelInformation)await SendChannelInformation(context,token);
            return;
        }
        await AdmitAsync(context,kind,type,sendChannelInformation:true,token);
    }
    private async ValueTask SendChannelInformation(RouteContext context,CancellationToken token)
    {
        // One initial notification per game connection, before ACK1.
        // The same checked identity is used by every later actor projection.
        byte channel=LocalActorProjection.Channel(context);
        byte[] material=System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength);
        LocalChannelInformationPackets.UdpHello? udp=null;
        if(_world is {UdpEnabled:true}&&(_world.PartyChannel(channel)||channel==LocalChannelCatalog.FreeDuelId))
            udp=new(_world.ProbeAddress,checked((ushort)_world.ProbeFirstPort),checked((ushort)_world.ProbeSecondPort));
        // 原生 codec 探针：记录本连接发出的 334 字节 material，用于从客户端内存反推 14 个算法密钥的布局。
        if(NativeCodecProbe)await context.RecordResultAsync("NativeCodecMaterial",Convert.ToHexString(material));
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalChannelInformationPackets.Opcode,0,
            LocalChannelInformationPackets.Create(channel,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),material,udp)),token);
    }
    /// <summary>首次登录请求才接管账号。外网仍须先校验登录令牌。</summary>
    private async ValueTask AdmitPendingAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        (LocalChannelKind Kind,byte Type) pending;
        lock(_pendingAdmission){if(!_pendingAdmission.Remove(context.Session,out pending))return;} // 同一连接重复的 1/1 不再准入
        if(_remoteAccounts!=null)
        {
            string? ticket=RemoteAccounts.ReadTicket(packet.Body);
            string? account=_remoteAccounts.Resolve(ticket);
            if(account==null)
            {
                await context.RecordResultAsync("RemoteLoginRejected","login ticket missing, unknown or expired");
                throw new ProtocolException("Remote login ticket is missing, unknown or expired; log in through the launcher again");
            }
            context.Session.Account=account;
        }
        await AdmitAsync(context,pending.Kind,pending.Type,sendChannelInformation:false,token);
    }
    private async ValueTask AdmitAsync(RouteContext context,LocalChannelKind kind,byte type,bool sendChannelInformation,CancellationToken token)
    {
        string accountKey=context.Session.Account;
        var admission=await EnterAdmissionAsync(accountKey,token);
        try
        {
            // Join the old owner, never the old socket cleanup (which also uses this gate).
            var old=admission.Owner;
            if(old!=null && old!=context.Session)
            {
                old.Cancel();await old.Completion.WaitAsync(token);
                await LeaveRaidAsync(old,true);
                if(_world!=null)await _world.DisconnectAsync(old,token);
            }
            admission.Owner=context.Session;
            var result=await context.Session.SubmitAsync(new LocalLoginCommand(kind),token);
            var outcome=(LocalEntryOutcome)result.Outcome!;
            await context.RecordResultAsync("LocalAccount"+outcome.Status,$"session={context.Session.Id}; account={outcome.State.Account}; epoch={outcome.State.Epoch}");
            if(outcome.Status!=LocalEntryStatus.LoggedIn)throw new IOException("Local account could not be durably admitted: "+outcome.Status);
            if(sendChannelInformation && context.NativeChannelInformation)await SendChannelInformation(context,token);
            uint routingKey=LocalEntryPackets.DefaultRoutingKey;
            if(_world!=null&&(kind is LocalChannelKind.Town or LocalChannelKind.FreeDuel or LocalChannelKind.Oculus||LocalPartyWorld.RaidChannel(context.ChannelId))&&_serverOptions?.NativeGameCodec==true&&(_partyOptions?.DynamicRoutingKey??true))
            {
                routingKey=_world.AllocateRoutingKey();
                lock(_routingKeys)_routingKeys[context.Session]=routingKey;
            }
            if(_world!=null&&kind is LocalChannelKind.Town or LocalChannelKind.Oculus or LocalChannelKind.Ozma or LocalChannelKind.Siroco or LocalChannelKind.Fiendwar or LocalChannelKind.Prey or LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
                await _world.RegisterAsync(context.Session,context.SendAsync,context.RemoteEndPoint,context.ChannelId,accountKey,routingKey,token,context);
            // 原生客户端先发 1554 密钥交换和 1/1 登录请求，服务端不能抢先推登录结果。
            if(!NativeCodecProbe)
            await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,
                LocalEntryPackets.Login(checked((uint)_channelPort(context.ChannelId)),type,routingKey,LocalRoad.Channel(context.ChannelId))),token);
            // 首登模式登录后不发 0/173，它在 1/8 之后夹在 0/1767 和 0/108 之间（NativeFinishedModule.AfterList）。
            // 两处都发 = 首登/再登混用，客户端会报 "Different from server's notipacket count"。
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled ? !NativeFinishedModule.FirstLoginMode : !outcome.State.GameOptions.IsDefaultOrEmpty)
                await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalGameOptionPackets.NotificationOpcode,0,
                    LocalGameOptionPackets.Restore(outcome.State.GameOptions.AsSpan())),token);
            if(!outcome.State.Hotkeys.IsDefaultOrEmpty)
                await SendOrDefer(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalHotkeyPackets.NotificationOpcode,0,
                    LocalHotkeyPackets.Restore(outcome.State.Hotkeys.AsSpan())),token);
        }
        finally {ReturnAdmission(accountKey,admission);}
    }
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        if(transport!=TransportKind.Game)return;
        // No login was attempted, so this connection never acquired a lease or world registration.
        lock(_pendingAdmission)if(_pendingAdmission.Remove(session))return;
        await LeaveRaidAsync(session,true);
        if(_world!=null)
        {
            try{await _world.DisconnectAsync(session,CancellationToken.None);}catch(Exception){}
        }
        uint releasedKey=0;bool hasKey=false;
        lock(_routingKeys)hasKey=_routingKeys.Remove(session,out releasedKey);
        if(hasKey)_world?.ReleaseRoutingKey(releasedKey);
        try
        {
            using var scope=LocalAccountContext.Use(session.Account);
            await store.ReleaseOwnerAsync(session.Id,CancellationToken.None);
        }
        finally
        {
            TakeDeferred(session);
            var admission=await EnterAdmissionAsync(session.Account,CancellationToken.None);
            try {if(admission.Owner==session)admission.Owner=null;}
            finally {ReturnAdmission(session.Account,admission);}
        }
    }
    private async ValueTask<bool> HasActiveLocalGameAsync(CancellationToken token)
    {
        var admission=await EnterAdmissionAsync(LocalAccountSnapshot.LocalAccount,token);
        try
        {
            if(admission.Owner is not {} game)return false;
            var state=game.Snapshot;
            return state.Active&&state.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,game.Id,LocalAccountSnapshot.LocalAccount);
        }
        finally{ReturnAdmission(LocalAccountSnapshot.LocalAccount,admission);}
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
        Experience:c.ExperienceBalance.Character,
        FatigueUsed:c.Gameplay.Initialized?checked((ushort)(c.Gameplay.Progression.FatigueLimit-c.Gameplay.Progression.Fatigue)): (ushort)0,
        FatigueLimit:c.Gameplay.Progression.FatigueLimit,
        Weapon:c.Weapon is {} weapon ? new(weapon.TemplateId,weapon.QualitySeed,weapon.Durability) : null)
        {BuffSkill=c.Gameplay.BuffRegistration is {Skill:>0} buff&&c.Gameplay.Skills.Any(s=>s.Id==buff.Skill&&s.Level>0)?buff.Skill:(ushort)0,
            WeaponSkin=c.Gameplay.WeaponSkins?.Selected??0,
            OzmaPatterns=(c.Gameplay.OzmaPatterns??new()).Stages,
            CloneTitle=c.Gameplay.CloneTitle?.Visible(c.Gameplay.StoredTitles,DateTimeOffset.UtcNow.ToUnixTimeSeconds())??0,
            ExpertJob=c.Gameplay.ExpertJob?.Job??0,ExpertJobExperience=(uint)(c.Gameplay.ExpertJob?.Experience??0),
            Worn=c.Worn.Select(LocalAssetsModule.EquipmentView).ToArray(),EquipmentSlotMask=(byte)(LocalEquipmentSlotRules.UnlockMask(c)|(c.Gameplay.AuraSkinUnlocked?8:0)|(c.Gameplay.PetSkinUnlocked?32:0)),
            RenamePending=LocalCharacterRenameRules.State(c).Pending,PurchasedRename=LocalCharacterRenameRules.State(c).PendingSource==LocalCharacterRenameRules.PurchaseSource});
    // 战斗使用本版 EQU 模板、融合材料和已激活的遴选 ID。客户端按资源结算，不能再给击杀上报乘倍率。
    public static LocalCharacterView CombatView(LocalCharacter character)
    {
        var actor=View(character);
        var worn=actor.Worn.Select(item=>item.ChangeAbility!=0&&LocalLightOptions.Supports(item.Slot,item.TemplateId)
            ?item with {ChangeAbility=LocalLightOptions.Active(item.ChangeAbility,item.Reinforcement)}:item).ToArray();
        return actor with {Worn=worn};
    }

    public static byte[] RosterBody(LocalAccountSnapshot account,byte channel=0)
    {
        var display=LocalGameOptionPackets.DisplayFlags(account.GameOptions.AsSpan());
        return LocalEntryPackets.Roster(account.Characters.Select(RosterView).ToArray(),LocalCharacterSlots.Capacity(account.Premium),channel);

        LocalCharacterView RosterView(LocalCharacter character)
        {
            var view=View(character);
            if(!Serve100.Protocol.Native.NativeGameCodec.Enabled)return view;
            var quests=LocalRaid.EntryFlags(character);
            return view with
            {
                DisplayFlags=display,
                AuraVisible=character.Gameplay.CommandLocks is not {} options||LocalSkillsPackets.AuraVisible(options.AsSpan()),
                FavoriteSlot=character.FavoriteSlot,
                FiendwarEntry=LocalRaid.Eligible(LocalChannelKind.Fiendwar,character),
                PreyEntry=LocalRaid.Eligible(LocalChannelKind.Prey,character),
                SirocoEntry=LocalRaid.Eligible(LocalChannelKind.Siroco,character)&&quests.GetValueOrDefault((ushort)12312)!=0,
                OzmaEntry=LocalRaid.Eligible(LocalChannelKind.Ozma,character)&&quests.GetValueOrDefault((ushort)12422)!=0
            };
        }
    }
    internal static byte[] Stats(LocalCharacterStats s)
    {
        return LocalEntryPackets.Stats(new LocalStatsView(checked((uint)s.Get("hp_max")),checked((uint)s.Get("mp_max")),
            checked((ushort)s.Get("strength")),checked((ushort)s.Get("vitality")),checked((ushort)s.Get("intelligence")),checked((ushort)s.Get("spirit")),
            checked((short)s.Get("fire_resistance")),checked((short)s.Get("water_resistance")),checked((short)s.Get("dark_resistance")),checked((short)s.Get("light_resistance")),
            checked((uint)s.Get("inventory_limit")),checked((ushort)s.Get("hp_regen_speed")),checked((ushort)s.Get("mp_regen_speed")),checked((uint)s.Get("move_speed")),
            checked((ushort)s.Get("attack_speed")),checked((ushort)s.Get("cast_speed")),checked((ushort)s.Get("hit_recovery")),checked((ushort)s.Get("jump_power")),checked((uint)s.Get("weight"))));
    }
    internal async ValueTask<bool> InLessonPartyAsync(GameSession session,CancellationToken token)
        =>_world!=null&&await _world.InPartyAsync(session,token);

    // 课堂由爱莎旁的普通聊天发起。课程只从服务端表取得，原生 C16 没有指定课程的字段。
    internal ValueTask<RouteResult> EnterLessonAsync(LocalSoloLesson lesson,ushort sequence,RouteContext context,CancellationToken token)
        =>new Handler(this,lesson).HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,16,sequence,false,[],[]),context,token);

    private sealed class Handler(LocalEntryModule module,LocalSoloLesson? lesson=null) : IFrameHandler, IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            if(packet.Transport!=TransportKind.Game)return true;
            var body=packet.Body;
            try
            {
                switch(packet.Opcode)
                {
                    case 8: if(!LocalEntryPackets.IsListRequest(body))LocalEntryPackets.ReadUserInfoRequest(body);break;
                    case 679: LocalEntryPackets.ReadEmptyRosterProbeRequest(body);break;
                    case 692 or NativeNameOpcode: LocalEntryPackets.ReadNameRequest(body);break;
                    case 5:
                        var create=LocalEntryPackets.ReadCreateRequest(body);
                        return LocalEntryPackets.IsSupportedCreateOptions(create.Job,create.Options);
                    case 6: LocalEntryPackets.ReadDeleteRequest(body);break;
                    case 4: LocalEntryPackets.ReadSelectRequest(body);break;
                    case 143: LocalEntryPackets.ReadBootstrapRequest(body);break;
                    case 120 or 63 or 7 or LocalDuelEntryPackets.ChannelInfoOpcode or LocalDungeonPackets.OperationHopeSelectOpcode:
                        LocalEntryPackets.ReadEmptyRequest(body);break;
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
                // 原生 S>C 1/1554 = 01 + 15 个 0。
                var ack=new byte[16];ack[0]=1;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,NativeHandshakeOpcode,packet.Sequence,ack),token);
                return new("NativeHandshake");
            }
            if(packet.Opcode==1)
            {
                await module.AdmitPendingAsync(packet,context,token);
                var deferred=module.TakeDeferred(context.Session);
                foreach(var raw in deferred)await context.SendAsync(raw,token);
                return new("NativeLogin",$"released={deferred.Count}");
            }
            if(packet.Opcode==8&&!LocalEntryPackets.IsListRequest(packet.Body)&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} viewer)
            {
                var (actor,mode)=LocalEntryPackets.ReadUserInfoRequest(packet.Body);
                // 其他模式的回包还没有依据，只记录，不断线也不乱发。
                if(mode!=3){await context.RecordResultAsync("CharacterInformationPending",$"actor={actor} mode={mode}");return new("CharacterInformationPending");}
                var target=actor==viewer.Id?context.Session:module._world is null?null:await module._world.ViewableAsync(context.Session,actor,token);
                if(target?.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} shown||shown.Id!=actor)
                {
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("对方已离开当前频道，无法查看信息。"));
                    return new("CharacterInformationUnavailable",$"actor={actor}");
                }
                await Notice(2,LocalActorProjection.Mode3(context with {Session=target},View(shown)));
                return new("CharacterInformation",$"actor={actor}");
            }
            if(module._world!=null&&context.ChannelId==LocalChannelCatalog.FreeDuelId
                &&packet.Opcode is 35 or 36 or 623 or 120 or 143 or 1715&&await module._world.InDuelRoomAsync(context.Session,token))
            {
                if(packet.Opcode==1715)
                {
                    var lease=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
                    if(lease.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})throw new ProtocolException("Duel heartbeat from retired owner");
                    var tick=LocalEntryPackets.ReadPingRequest(packet.Body);
                    await Reply(1715,LocalEntryPackets.PingAccepted(tick.Tick));
                }
                else if(packet.Opcode is 120 or 143)await Sync();
                return new("LocalFreeDuelInRoom");
            }
            int partySize=1;
            LocalRaidSquadEntry? raidSquad=null;
            LocalPartyView? worldParty=null;
            if(packet.Opcode==13&&module._world!=null&&!LocalPartyWorld.RaidChannel(context.ChannelId))
                worldParty=await module._world.PartyOfAsync(context.Session,token);
            if(packet.Opcode is 15 or 16 or LocalDungeonPackets.OperationHopeSelectOpcode&&module._world!=null&&!LocalPartyWorld.Forwarding)
            {
                // 多人队伍：只有队长选图/进图，队员由组队副本跟随进入；特殊副本暂不支持组队。
                var (role,count,squad)=await module._world.DungeonEntryPartyAsync(context.Session,token);
                partySize=count;
                raidSquad=squad;
                string? refusal=role==PartyDungeonRole.Member?"组队中只有队长可以选择副本，请等待队长进入。"
                    :role==PartyDungeonRole.Leader&&packet.Opcode==16&&(lesson!=null||PartyUnsupported(RequestParser.Enter(packet.Body).Dungeon))
                    ?"该副本暂不支持组队进入；请先退出队伍后单人进入。":null;
                if(refusal is null&&LocalChannelCatalog.IsOculus(context.ChannelId)
                    &&!await LocalOculusModule.TeamCurrentAsync(module._world,context,token))
                    refusal="洞察之眼的队伍已变化，请重新组队。";
                if(refusal is not null)
                {
                    await Reply(packet.Opcode,packet.Opcode switch
                    {
                        15=>LocalEntryPackets.Failure(4),
                        LocalDungeonPackets.OperationHopeSelectOpcode=>LocalDungeonPackets.OperationHopeSelection(false),
                        _=>LocalDungeonPackets.EntryRejected()
                    });
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(refusal));
                    await context.RecordResultAsync("LocalPartyDungeonGuard",$"role={role}");
                    return new("LocalPartyDungeonGuard",$"role={role}");
                }
            }
            SessionCommand command;
            switch(packet.Opcode)
            {
                case 13:
                    uint leaveValue=LocalPartyPackets.ReadLeave(packet.Body);
                    if(module._world is {} companionWorld&&worldParty==null&&
                        await companionWorld.TryLeaveCompanionsAsync(context.Session,leaveValue,packet.Sequence,token))
                        return new("LocalCompanionPartyLeave");
                    command=new LocalPartyLeaveCommand(leaveValue);break;
                case 15: command=new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));break;
                case LocalDungeonPackets.OperationHopeSelectOpcode:
                    if(packet.Body.Length!=0)
                    {
                        await Reply(packet.Opcode,LocalDungeonPackets.OperationHopeSelection(false));
                        return new("LocalDungeonRejected","Operation Hope selection requires an empty request");
                    }
                    command=new LocalOperationHopeSelectCommand();break;
                case 16:
                    if(lesson!=null)
                    {
                        command=new LocalDungeonEnterCommand(lesson.Dungeon,true,0){Difficulty=2,SoloLesson=lesson};
                        break;
                    }
                    var dungeon=RequestParser.Enter(packet.Body);
                    command=new LocalDungeonEnterCommand(dungeon.Dungeon,LocalDungeonPackets.SupportedOptions(dungeon),dungeon.QuestHint,
                        LocalDungeonPackets.SupportedTrainingOptions(dungeon))
                        {Difficulty=dungeon.Difficulty,ChallengeStage=dungeon.Field5,PartySize=partySize,RaidSquad=raidSquad};break;
                case 37:
                    LocalDungeonPackets.ReadLoaded(packet.Body);
                    command=new LocalDungeonLoadedCommand
                    {
                        TraceTeam=LocalBlackCrowEliteModule.TraceTeam(context),
                        CompanionRoom=LocalDungeonFlow.PendingCompanions(context.Session)
                    };
                    break;
                case 191: var control=LocalDungeonPackets.ReadSceneControl(packet.Body);command=new LocalDungeonSceneControlCommand(control.State,control.Kind);break;
                case 45:
                    var destination=LocalDungeonPackets.ReadMove(packet.Body);
                    command=new LocalDungeonMoveCommand(destination.X,destination.Y)
                        {Layer=destination.Layer,Sequence=packet.Sequence,PartyForwarded=LocalPartyWorld.Forwarding};
                    break;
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
                case 6: var delete=LocalEntryPackets.ReadDeleteRequest(packet.Body);command=new LocalDeleteCommand(delete.Index,delete.Name);break;
                case 4: command=new LocalSelectCommand(LocalEntryPackets.ReadSelectRequest(packet.Body).Index)
                    {WulingChannel=context.ChannelId==LocalChannelCatalog.WulingId};break;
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
                    await Reply(1715,LocalEntryPackets.PingAccepted(ping.Tick));
                    if(module._duelLobby!=null)await module._duelLobby.MoveAsync(context,packet.Sequence,token);
                    return new("LocalPing");
                case 35:
                    var position=LocalEntryPackets.ReadPositionRequest(packet.Body);
                    command=new LocalPositionCommand(position.X,position.Y,position.GridDirection,position.Speed);break;
                case LocalEntryPackets.TownChangeOpcode:
                    var townChange=LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                    bool zeroTail=townChange.OpaqueTail.AsSpan().IndexOfAnyExcept((byte)0)<0;
                    if(context.Session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus&&!zeroTail)
                        throw new ProtocolException("Oculus lobby transfer requires the native zero extended fields");
                    if(module._world is {} oculusWorld&&LocalChannelCatalog.IsOculus(context.ChannelId)&&townChange is {Town:81,Area:2})
                        await LocalOculusModule.JoinWaitingAsync(oculusWorld,context,token);
                    command=new LocalTownChangeCommand(townChange.Town,townChange.Area,townChange.X,townChange.Y,
                        townChange.Direction,townChange.PreviousTown,townChange.PreviousArea)
                        {TransitionKind=townChange.CanonicalSeriaWarpKind,TargetNpcId=townChange.CanonicalTargetNpcId,
                            NativeZeroTail=Serve100.Protocol.Native.NativeGameCodec.Enabled&&zeroTail};break;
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
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool duelActorBound=context.Session.Snapshot.Get<LocalChannelState>()?.DuelActorBound==true;
            // 实抓重选后建城完成约 0.49 秒，客户端自动上传只有第 1 个配置字归零的 C197。
            // 仅识别这次初始化的首包，超过一秒或有其他设置变化时照常保存，包括主动关闭。
            if(command is LocalSaveGameOptionsCommand save&&module._jobEffects.TryGetValue(context.Session,out var restore))
            {
                module._jobEffects.Remove(context.Session);
                if(before is {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
                    &&module.OptionClock.GetElapsedTime(restore.Started)<TimeSpan.FromSeconds(1)
                    &&LocalGameOptionPackets.IsJobEffectReset(before.GameOptions.AsSpan(),save.Options.AsSpan()))
                {
                    await Notice(LocalGameOptionPackets.DisplayOpcode,LocalGameOptionPackets.Display(actor.Id,
                        LocalGameOptionPackets.DisplayFlags(before.GameOptions.AsSpan())));
                    return new("LocalEntryJobEffectRestored");
                }
            }
            var result=await context.Session.SubmitAsync(command,token);
            if(result.Outcome is LocalPartyLeaveOutcome leave)
            {
                byte leaveGroup=LocalChannelInformationPackets.ServerGroup;
                byte leaveChannel=context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0;
                if(!leave.Accepted)
                {
                    await Reply(13,LocalPartyPackets.LeaveReply(false));
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        "当前无法退出队伍，请先结束挑战、返回城镇并等待加载完成。"));
                    await context.RecordResultAsync("LocalPartyLeave"+leave.Status,leave.Reason);
                    return new("LocalPartyLeave"+leave.Status,leave.Reason);
                }
                bool worldManaged=module._world!=null&&worldParty is not null
                    &&(worldParty.Members.Count>1||worldParty.Implicit||worldParty.Id!=(leave.PartyIndex??0));
                if(worldManaged)
                {
                    // 多人/隐式队伍：由共享 owner 发 ACK13、删除 N9 并发布剩余成员；
                    // 旧单人 N9 仅用于 C12 单人队的既有字节兼容。
                    bool handled=await module._world!.LeaveAsync(context.Session,worldParty!.Id,leaveGroup,leaveChannel,packet.Sequence,token);
                    if(!handled)
                    {
                        await Reply(13,LocalPartyPackets.LeaveReply(true));
                        if(leave.PartyIndex is {} fallback)
                            await Notice(9,LocalPartyPackets.Remove(fallback,leaveGroup,leaveChannel));
                    }
                }
                else
                {
                    await Reply(13,LocalPartyPackets.LeaveReply(true));
                    if(leave.PartyIndex is {} index)
                        await Notice(9,LocalPartyPackets.Remove(index,leaveGroup,leaveChannel));
                    if(module._world!=null&&worldParty is not null)
                        await module._world.ForgetSoloPartyAsync(context.Session,token);
                }
                if(leave.Accepted&&leave.Channel?.Position is {} point)
                {
                    var actor=View(leave.Account.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                        X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
                    await Notice(23,LocalEntryPackets.Area(actor));await Notice(24,LocalEntryPackets.Town(actor));
                    if(module._world!=null&&LocalChannelCatalog.IsOculus(context.ChannelId))
                        await module._world.UpdateTownAsync(context.Session,actor,token);
                }
                await context.RecordResultAsync("LocalPartyLeave"+leave.Status,leave.Reason);
                return new("LocalPartyLeave"+leave.Status,leave.Reason);
            }
            if(result.Outcome is LocalTutorialOutcome tutorial)
            {
                if(!tutorial.Completed)throw new ProtocolException("Tutorial completion rejected: "+tutorial.Reason);
                await context.RecordResultAsync("LocalTutorialCompleted","Opening completion saved; UI=NOT_OBSERVED");
                // Direct skip can be either of the two initial town syncs. Count this C143
                // once, using the committed character and the same scene pipeline as C120.
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled
                    &&tutorial.Account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading)
                    result=await context.Session.SubmitAsync(new LocalTownSyncCommand(BootstrapOnly:true),token);
                else
                {
                    await Reply(143,LocalEntryPackets.BootstrapAccepted());
                    await LocalTutorialModule.ProjectCompletionAsync(tutorial,context,packet.Sequence,token);
                    return new("LocalTutorialCompleted");
                }
            }
            if(result.Outcome is LocalDungeonOutcome dungeonOutcome)
            {
                if(lesson!=null&&dungeonOutcome.Result==LocalDungeonStatus.EntryStarted)
                {
                    // 典藏 1.2 GameServer.SoloDuel：ACK15、N27 后才发入场包，拒绝时不切换场景。
                    await Reply(15,[1,1,0]);
                    dungeonOutcome=dungeonOutcome with {PrepareSelector=true};
                }
                if(packet.Opcode==15&&dungeonOutcome is {Result:LocalDungeonStatus.SelectorOpened,Run.Phase:LocalDungeonPhase.Selecting}
                    &&module._world is {} town&&!LocalPartyWorld.Forwarding)
                {
                    await town.CompleteReservedLeavesAsync(context.Session,token);
                    if(partySize>1||before?.Selected?.Gameplay.Companions is {Enabled:true})
                        await town.OpenPartySelectorAsync(context.Session,dungeonOutcome.Run,token);
                }
                if(module._world!=null&&module._world.CompanionChannel(context.ChannelId)&&packet.Opcode==16
                    &&dungeonOutcome.Result is LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryReplay)
                    await module._world.SetInDungeonAsync(context.Session,true,token);
                if(packet.Opcode==45&&dungeonOutcome.Result==LocalDungeonStatus.RoomStarted
                    &&context.ForwardPartyTransitionAsync is {} forwardRoom)
                    await forwardRoom();
                Func<ValueTask>? startParty=null;
                if(module._world is {} world&&world.PartyChannel(context.ChannelId)&&packet.Opcode==16&&!LocalPartyWorld.Forwarding
                    &&dungeonOutcome.Result==LocalDungeonStatus.EntryStarted&&partySize>1)
                    startParty=()=>world.StartPartyDungeonAsync(context.Session,dungeonOutcome.Run,token,
                        dungeonOutcome.Oculus is {Mode:0}?LocalOculusModule.TeamFollower():null);
                return await LocalDungeonFlow.SendAsync(packet,dungeonOutcome,context,token,startParty);
            }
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
            if(packet.Opcode==4&&Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.Status==LocalEntryStatus.InvalidPhase
                &&outcome.State is {Selected:null} roster&&LocalEntryRules.CanManageRoster(roster)
                &&LocalEntryRules.Owns(roster,context.Session.Id)&&command is LocalSelectCommand select
                &&select.DisplayIndex>=roster.Characters.Length)
            {
                // Reject the missing display row without dropping the connection or starting town pushes.
                await Reply(4,LocalEntryPackets.Failure(2));
                return new("LocalEntrySelectionRejected");
            }
            if(packet.Opcode==4&&outcome.Status is LocalEntryStatus.OculusSelectionUnavailable or LocalEntryStatus.RaidSelectionUnavailable)
            {
                await Reply(4,LocalEntryPackets.Failure(0));
                return new("LocalEntry"+outcome.Status);
            }
            if(packet.Opcode==LocalEntryPackets.TownChangeOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
            {
                var rejected=(LocalTownChangeCommand)command;
                await Reply(LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.TownChangeRejected(rejected.Town,rejected.Area));
                if(rejected is {Town:57,Area:1,PreviousTown:57,PreviousArea:2}
                    &&context.Session.Snapshot.Get<LocalChannelState>()?.Position is {Town:57,Area:2}
                    &&context.Session.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Classic:{Prey:false,Single:false},Timer.Running:true,Finished:false})
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        "左门通往团外。请从基地右上、正右或右下出口前进，遇敌后自动进入战斗。"));
                return new("LocalEntryRejected",outcome.Status.ToString());
            }
            // 原生客户端在 1/120 之后、1/143 之前就会发 1/35 报位置，
            // 原生服务端不回包、不断线。此时仍在 TownLoading，静默忽略这一次位置上报。
            if(packet.Opcode==35&&outcome.Status==LocalEntryStatus.InvalidPhase&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownLoading})
                return new("LocalEntryPositionDuringTownLoadingIgnored");
            // 位置和移动上报没有失败回包。落点不在可走区域时只丢弃这一次、保留原坐标；
            // 断开连接会让客户端带旧密钥重连，1928 连续校验失败，十几秒内进不来。
            if(outcome.Status==LocalEntryStatus.Invalid&&(command is LocalPositionCommand||command is LocalMotionCommand move&&LocalTownRules.ValidMotion(move)))
                return new("LocalEntryPositionIgnored",outcome.Status.ToString());
            if(outcome.Status is LocalEntryStatus.LeaseLost or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
                throw new ProtocolException("Local entry session/phase rejected: "+outcome.Status);
            if(outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.NameTaken or LocalEntryStatus.CapacityReached
                or LocalEntryStatus.JobUnavailable or LocalEntryStatus.PersistenceFailure or LocalEntryStatus.DailyCreateLimitReached)
            {
                if(packet.Opcode is not (5 or 692 or NativeNameOpcode))throw new ProtocolException("No confirmed wire failure envelope for this local entry rejection: "+outcome.Status);
                byte code=outcome.Status==LocalEntryStatus.PersistenceFailure ? (byte)2
                    : packet.Opcode is 692 or NativeNameOpcode ? (byte)(outcome.Status==LocalEntryStatus.NameTaken?20:23)
                    // 0x5F 是客户端“创建角色”专用失败码：弹出原生公告“每天最多可创建2个新角色”。
                    : outcome.Status==LocalEntryStatus.DailyCreateLimitReached ? (byte)0x5F
                    : (byte)(outcome.Status==LocalEntryStatus.CapacityReached?4:18);
                await Reply(packet.Opcode,LocalEntryPackets.Failure(code));return new("LocalEntry"+outcome.Status,outcome.FailurePhase);
            }
            var state=outcome.State;
            switch(outcome.Status)
            {
                case LocalEntryStatus.List: await Roster();break;
                case LocalEntryStatus.OptionsSaved:
                    if(packet.Opcode!=LocalGameOptionPackets.SaveOpcode||!Serve100.Protocol.Native.NativeGameCodec.Enabled||state.Selected is not {} dressed)break;
                    // N173 会重设分辨率和 UI 大小的比较基准并再次触发 C197。保存只刷新外观。
                    byte display=LocalGameOptionPackets.DisplayFlags(state.GameOptions.AsSpan());
                    if(before is null||display==LocalGameOptionPackets.DisplayFlags(before.GameOptions.AsSpan()))break;
                    var displayNotice=LocalGameOptionPackets.Display(dressed.Id,display);
                    await Notice(LocalGameOptionPackets.DisplayOpcode,displayNotice);
                    if(module._world!=null)
                        await module._world.DisplayChangedAsync(context.Session,dressed.Id,LocalActorProjection.Mode0(context,View(dressed)),displayNotice,token);
                    break;
                case LocalEntryStatus.EmptyRosterProbeRejected: await Reply(679,LocalEntryPackets.Failure(0));break;
                case LocalEntryStatus.NameAvailable: await Reply(packet.Opcode,LocalEntryPackets.Ack());break;
                case LocalEntryStatus.Created:
                    var created=state.Characters.Single(c=>string.Equals(c.Name,((LocalCreateCommand)command).Name,StringComparison.Ordinal));
                    await Reply(5,LocalEntryPackets.CreateAccepted(View(created)));await Roster();
                    // 自动入会开启时，新建角色直接进入目标公会；关闭时不影响角色创建。
                    if(module.Guilds is {} guildsOnCreate)
                        await guildsOnCreate.CharacterCreatedAsync(new(created.Id,created.Name,state.Account,created.Job,
                            created.Gameplay.Progression.GrowType,created.Level),token);
                    break;
                case LocalEntryStatus.Deleted:
                    var removed=before!.Characters[((LocalDeleteCommand)command).DisplayIndex];
                    await Reply(6,LocalEntryPackets.DeleteAccepted(removed.Id));await Roster();
                    // 删除角色始终按正常流程退出公会，不受禁止退会开关影响。
                    if(module.Guilds is {} guildsOnDelete)await guildsOnDelete.CharacterDeletedAsync(removed.Id,token);
                    break;
                case LocalEntryStatus.DeleteRejected:
                    await Reply(6,LocalEntryPackets.Failure(20));await Roster();break;
                case LocalEntryStatus.Selected:
                    module._jobEffects.Remove(context.Session);
                    var selected=View(state.Selected!);
                    var selectedAt=DateTimeOffset.UtcNow;
                    // C4 早于 C120/143 的玩法初始化，先按相同日界和账号黑钻期限投影疲劳。
                    if(state.Selected!.Gameplay.Initialized)
                    {
                        var progress=LocalProgressionRules.RefreshFatigue(state.Selected.Gameplay.Progression,selectedAt);
                        progress=LocalPremiumRules.DiamondFatigue(progress,state.Premium,selectedAt);
                        selected=selected with {FatigueLimit=progress.FatigueLimit,FatigueUsed=checked((ushort)(progress.FatigueLimit-progress.Fatigue))};
                    }
                    var selectedChannel=context.Session.Snapshot.Get<LocalChannelState>();
                    uint initialTown=selectedChannel?.Kind switch
                    {LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel=>10U,LocalChannelKind.Oculus=>81U,
                        LocalChannelKind.Town=>LocalSemiRaidLobbyModule.Recruiting(context.ChannelId)?.Town??0U,
                        {} kind when LocalRaid.IsLobby(kind)=>LocalRaid.Town(kind),_=>0U};
                    await Reply(4,LocalEntryPackets.Select(selected,initialTown,
                        initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,selectedAt),
                        initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.SkillMaster,selectedAt),
                        LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.Crystal,selectedAt),
                        // 未打补丁的 37.9.13 客户端没有 TownByte 桩，读的是 234 字节旧布局
                        // （offset222 = town 38）。发 nativeOpening 布局会让 1/4 处理器越界崩溃（BugTrace 0x4F2B0DE）。
                        nativeOpening:!Serve100.Protocol.Native.NativeGameCodec.Enabled&&state.Selected!.Gameplay.Tutorial is not null,
                        // 原生 1/4 任务槽和 N561 一样，GM 标记可交时显示零剩余。
                        activeQuests:state.Selected!.Gameplay.Quests.Active.OrderBy(q=>q.Key)
                            .Select(q=>(q.Key,q.Value.GmReady||q.Value.Remaining.IsDefaultOrEmpty?0u:q.Value.Remaining[0])).ToArray(),
                        wulingChannel:context.ChannelId==LocalChannelCatalog.WulingId,
                        blackDiamondRemaining:initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.BlackDiamond,selectedAt),
                        growthRemaining:initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.Growth,selectedAt)));
                    // 首登模式选角后不发 0/1378；再登模式发 0/1378=等级U32。
                    if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||!NativeFinishedModule.FirstLoginMode)await Notice(1378,LocalEntryPackets.Level(selected));
                    await ClearWorld();break;
                case LocalEntryStatus.DuelLoading:
                    await Sync();await LocalAdventureModule.PrepareLevelAsync(context.Session,token);var duel=DuelView();
                    await Notice(LocalEntryPackets.SceneIndexInitializeOp,LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,duel));
                    await Notice(2,LocalActorProjection.Mode1(context,duel,duelLoading:Serve100.Protocol.Native.NativeGameCodec.Enabled));
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,LocalDuelEntryPackets.SceneComplete());
                    await Notice(LocalEntryPackets.ActorDisplayOpcode,LocalActorProjection.ActorDisplayRemove(context,duel,context.NativePartyNotices));
                    await Notice(22,LocalEntryPackets.Position(duel));await Notice(23,LocalEntryPackets.Area(duel));
                    await Wallet();await Notice(24,LocalEntryPackets.Town(duel));
                    if(module._world==null)await Notice(41,LocalDuelEntryPackets.EmptyRooms());
                    else await module._world.EnterTownAsync(context.Session,duel,LocalActorProjection.Mode0(context,duel),token,LocalActorProjection.Mode1(context,duel),packet.Sequence);
                    await context.RecordResultAsync("DuelProjectionSent",$"channel={context.ChannelId}; UI=NOT_OBSERVED");break;
                // Native actor mode3 is an inspect response and opens personal info.
                // Use the ordinary full actor update for ready-time synchronization.
                case LocalEntryStatus.DuelReady:
                    await Sync();
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
                    {
                        if(duelActorBound)break;
                        await LocalSkillsModule.ProjectAsync(context,packet.Sequence,state.Selected!,token,rebuild:true);
                    }
                    await Notice(2,LocalActorProjection.Mode1(context,DuelView(),full:true));
                    if(module._duelLobby!=null)await module._duelLobby.RefreshAsync(context,packet.Sequence,token);
                    break;
                case LocalEntryStatus.OculusLoading:
                case LocalEntryStatus.TownLoading:
                    await Sync();await LocalAdventureModule.PrepareLevelAsync(context.Session,token);var loading=TownView();
                    await Notice(LocalEntryPackets.SceneIndexInitializeOp,LocalEntryPackets.SceneIndexInitialize());
                    var selfProfile=LocalActorProjection.Mode0(context,loading);
                    var selfBinding=LocalActorProjection.Mode1(context,loading);
                    await Notice(2,selfProfile);await Notice(2,selfBinding);
                    bool openingTown=NativeFinishedModule.OpeningTown(packet,context);
                    if(!openingTown)await Late(LocalEntryPackets.SceneCompleteOpcode,LocalEntryPackets.SceneComplete());
                    // Native town initialization already registers the local
                    // solo actor. N9 is an actual party membership operation.
                    if(!context.NativePartyNotices)await Notice(LocalEntryPackets.ActorDisplayOpcode,
                        LocalActorProjection.ActorDisplayRemove(context,loading,false));
                    // 原生客户端：未做教程的新角色也照常发完整进城包（0/120、22、23、24），
                    // 再由客户端自己发 1/15、1/16 进教程。
                    if(outcome.Status==LocalEntryStatus.TownLoading&&LocalTutorialRules.Pending(state.Selected!)
                        &&!Serve100.Protocol.Native.NativeGameCodec.Enabled)
                    {await Wallet();break;} // Outer tutorial route starts after all initial projections.
                    await Late(120,LocalEntryPackets.TownScene());
                    await Late(22,LocalEntryPackets.Position(loading,login:true));await Late(23,LocalEntryPackets.Area(loading,login:true));
                    await Late(53,LocalEntryPackets.AccountWallet(state.Cera,state.EventCera));
                    await Late(24,LocalEntryPackets.Town(loading,login:true));
                    if(openingTown)await Late(LocalEntryPackets.SceneCompleteOpcode,LocalEntryPackets.SceneComplete());
                    if(RoomSign() is {} loginSign)await Late(LocalEntryPackets.SeriaSignOpcode,loginSign);
                    await context.RecordResultAsync(outcome.Status==LocalEntryStatus.OculusLoading?"OculusProjectionSent":"TownProjectionSent",
                        "Awaiting subsequent client synchronization; UI=NOT_OBSERVED");
                    if(outcome.Status==LocalEntryStatus.TownLoading&&module._world!=null&&module._world.PartyChannel(context.ChannelId))
                    {
                        // 首登模式的自身 0/24 被延迟到 NativeFinished 的 FlushDeferred；
                        // 队友 0/2+0/23 必须排在它之后，否则会被客户端重建场景清掉。
                        var enterWorld=module._world;var enterView=loading;var enterProfile=selfProfile;var enterBinding=selfBinding;var enterSession=context.Session;
                        if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&NativeFinishedModule.FirstLoginMode)
                            NativeFinishedModule.DeferAction(enterSession,ct=>enterWorld.EnterTownAsync(enterSession,enterView,enterProfile,ct,enterBinding).AsTask());
                        else await enterWorld.EnterTownAsync(enterSession,enterView,enterProfile,token,enterBinding);
                    }
                    break;
                case LocalEntryStatus.OculusReady:
                case LocalEntryStatus.TownReady:
                    await Sync();await Notice(2,LocalActorProjection.Mode1(context,TownView(),full:true));
                    if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} lockAssets)
                        await LocalItemProtectionModule.ReplayLocksAsync(context,packet.Sequence,lockAssets,token);
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
                        foreach(var row in LocalRaidPackets.ReadyNotices(context.ChannelId,
                            await module.SavedSquadsAsync(context,token)))
                            await Notice(row.Opcode,row.Body);
                    // 团本频道的站位在频道状态里，等频道就绪后才加入在线世界；归队时先有它才能重建小队。
                    if(module._world!=null&&(LocalChannelCatalog.IsOculus(context.ChannelId)||LocalPartyWorld.RaidChannel(context.ChannelId)||!module._world.PartyChannel(context.ChannelId)))
                        await module._world.EnterTownAsync(context.Session,TownView(),LocalActorProjection.Mode0(context,TownView()),token,
                            LocalActorProjection.Mode1(context,TownView()));
                    else if(module._world!=null)
                        await module._world.ConfirmPresenceAsync(context.Session,token);
                    await module.EnterRaidAsync(context);
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&LocalGameOptionPackets.JobEffectEnabled(state.GameOptions.AsSpan()))
                    {
                        // 场景重建后只恢复外观，避免重发 N173 干扰界面设置。
                        await Notice(LocalGameOptionPackets.DisplayOpcode,LocalGameOptionPackets.Display(state.Selected!.Id,
                            LocalGameOptionPackets.DisplayFlags(state.GameOptions.AsSpan())));
                        module._jobEffects.AddOrUpdate(context.Session,new(module.OptionClock.GetTimestamp()));
                    }
                    await context.RecordResultAsync("TownSynchronizationConfirmed","Native visual loading barrier PENDING; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.AlreadyTownReady:
                    await Sync();
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled
                        &&context.Session.Snapshot.Get<LocalTownRecovery>() is {TutorialReturn:true} recovery
                        &&(packet.Opcode==120||packet.Opcode==143&&LocalEntryPackets.ReadBootstrapRequest(packet.Body).CompletesOpening))
                    {
                        var signal=packet.Opcode==143?LocalTownRecoverySignal.OpeningStage31:LocalTownRecoverySignal.OpeningTownSync;
                        var confirmed=await context.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand(signal,recovery.RunId),token);
                        if(confirmed.Outcome is LocalTownRecoveryOutcome {Restored:true,Account.Selected:{} openingActor})
                        {
                            if(module._world!=null&&module._world.CompanionChannel(context.ChannelId))
                                await module._world.ReturnToTownAsync(context.Session,View(openingActor),token);
                            await context.RecordResultAsync("TownStateRestored","Tutorial stage 31 followed by C120; UI=NOT_OBSERVED");
                        }
                    }
                    break;
                case LocalEntryStatus.TownSyncIgnored:await Sync();break;
                case LocalEntryStatus.AccountInfo:
                    // 两种会话模式：首登模式回 0/53 + 0/63 空包；再登模式（登录后立即发 0/173）
                    // 回 1/63=01 再发 0/53。两种不能混，见 NativeFinishedModule.FirstLoginMode。
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&NativeFinishedModule.FirstLoginMode){await Wallet();await Notice(63,[]);break;}
                    await Reply(63,LocalEntryPackets.Ack());
                    await Wallet();break;
                case LocalEntryStatus.DuelChannelInfo:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.ChannelInfo());break;
                case LocalEntryStatus.DuelChannelInfoUnavailable:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.Unavailable());break;
                case LocalEntryStatus.Returned:
                    // 原生 1/7 回 16 字节 01+0，不主动推列表；客户端随后自己发 1/8 再取列表。
                    // 若回 1 字节并立即推 0/2，原生客户端会停在城里，选角界面无响应。
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled){await Reply(7,Convert.FromHexString("01000000000000000000000000000000"));await ClearWorld();break;}
                    await Reply(7,LocalEntryPackets.Ack());await Roster();await ClearWorld();break;
                case LocalEntryStatus.Exited:await Reply(3,LocalEntryPackets.ExitAccepted());await ClearWorld();break;
                case LocalEntryStatus.PendingQuestRejected:
                    // Fixed fae rejection and captured op31 failure are 00 00
                    // on wire; the existing launcher expands error U8 to U16.
                    await Reply(LocalEntryPackets.QuestAcceptOpcode,LocalEntryPackets.Failure(0));
                    await context.RecordResultAsync("PENDING_QuestRejected",$"quest={((LocalRejectQuestCommand)command).QuestId}; not accepted; no state/database change");break;
                case LocalEntryStatus.PositionSaved: // Native C2S35 has no class1 ACK.
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId)&&packet.Body.Length>=7)
                    {
                        if(!await module._world.MoveAsync(context.Session,packet.Body[..7],packet.Sequence,token)
                            &&outcome.State.Selected is {} townReturn)
                            await module._world.ReturnToTownAsync(context.Session,View(townReturn),token);
                    }
                    break;
                case LocalEntryStatus.DuelMovementObserved:
                    if(module._world!=null&&packet.Body.Length>=7)await module._world.MoveAsync(context.Session,packet.Body[..7],packet.Sequence,token);
                    if(module._duelLobby!=null)await module._duelLobby.MoveAsync(context,packet.Sequence,token);
                    break;
                case LocalEntryStatus.RaidMovementObserved: // Channel position only; no native movement ACK.
                case LocalEntryStatus.OculusMovementObserved:
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId)&&packet.Body.Length>=7
                        &&!await module._world.MoveAsync(context.Session,packet.Body[..7],packet.Sequence,token,
                            companionsOnly:outcome.Status==LocalEntryStatus.OculusMovementObserved))
                        await module._world.ReturnToTownAsync(context.Session,TownView(),token);
                    break;
                case LocalEntryStatus.RaidAreaChanged:
                case LocalEntryStatus.OculusAreaChanged:
                case LocalEntryStatus.OculusRoomReturned:
                    if(outcome.Status==LocalEntryStatus.OculusRoomReturned)
                        await Reply(LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.RoomReturnAccepted());
                    if(outcome.LeftFiendRaid is {} departed)
                    {
                        await Notice(LocalRaidPackets.FiendStateOpcode,LocalRaidPackets.FiendState(0));
                        if(departed.Classic!.Single)await Notice(LocalRaidPackets.RosterOpcode,LocalRaidPackets.Removed(departed.Key));
                        else await LocalRaidModule.SyncDirectoryAsync(context,LocalRaidState.Empty);
                    }
                    var lobbyArea=TownView();
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(lobbyArea));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(lobbyArea));
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId))
                        await module._world.UpdateTownAsync(context.Session,lobbyArea,token);
                    if(outcome.LeftFiendRaid!=null)await Notice(LocalRaidPackets.CountersOpcode,LocalRaidPackets.Counters());
                    if(context.Session.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Timer.Running:true})
                    {
                        await LocalRaidModule.BoardAsync(context,packet.Sequence,token,changed:true,
                            previousArea:((LocalTownChangeCommand)command).PreviousArea);
                        await LocalRaidModule.ClassicMotionAsync(context,token,areaChanged:true);
                    }
                    break;
                case LocalEntryStatus.DuelArcadeEntrance:
                case LocalEntryStatus.DuelAreaChanged:
                    var arcadeEntrance=DuelView();
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(arcadeEntrance));
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(arcadeEntrance));
                    if(module._world!=null)await module._world.UpdateTownAsync(context.Session,arcadeEntrance,token);
                    if(module._duelLobby!=null)await module._duelLobby.RefreshAsync(context,packet.Sequence,token);
                    break;
                case LocalEntryStatus.DungeonMotionObserved:break; // Dungeon motion must not overwrite the durable town return point.
                case LocalEntryStatus.MotionSaved: // Fixed fae623 has no gameplay reply.
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId)&&packet.Body.Length>=7)
                    {
                        if(!await module._world.MoveAsync(context.Session,packet.Body[..7],packet.Sequence,token)
                            &&outcome.State.Selected is {} motionReturn)
                            await module._world.ReturnToTownAsync(context.Session,View(motionReturn),token);
                    }
                    break;
                case LocalEntryStatus.TutorialReturnEcho:
                    // Local replay rep-fin-t1_conn-00003 @312–313. C42 already sent N23/N24.
                    // Close the native pending transition without rebuilding town or consuming C35.
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&command is LocalTownChangeCommand echo)
                        await Reply(LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.TownChangeRejected(echo.Town,echo.Area));
                    break;
                case LocalEntryStatus.TownAreaChanged:
                case LocalEntryStatus.TownAreaReplay:
                    var town=View(state.Selected!);
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(town));
                    await RefreshConversation();
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(town));
                    if(RoomSign() is {} movedSign)await Notice(LocalEntryPackets.SeriaSignOpcode,movedSign);
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId))
                        await module._world.UpdateTownAsync(context.Session,town,token);
                    break;
                case LocalEntryStatus.RoomReturned:
                case LocalEntryStatus.RoomReturnReplay:
                    var returned=View(state.Selected!);
                    await Reply(LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.RoomReturnAccepted());
                    await Notice(LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(returned));
                    await RefreshConversation();
                    await Notice(LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(returned));
                    if(module._world!=null&&module._world.CompanionChannel(context.ChannelId))
                        await module._world.UpdateTownAsync(context.Session,returned,token);
                    break;
            }
            return new("LocalEntry"+outcome.Status);
            async ValueTask RefreshConversation()
            {
                var snapshot=context.Session.Snapshot;
                foreach(var p in LocalQuestsModule.ScenePackets(before?.Selected,state.Selected!,snapshot.Get<LocalAssetsSnapshot>(),
                    snapshot.Get<LocalChannelState>(),module._questCatalog))await Notice(p.Opcode,p.Body);
            }
            byte[]? RoomSign()=>Serve100.Protocol.Native.NativeGameCodec.Enabled
                ?SeriaSign(state.Selected,context.ChannelId==LocalChannelCatalog.TownId?(byte)22:
                    module._channels?.Entries.FirstOrDefault(row=>row.Id==context.ChannelId)?.Type??0):null;
            ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
            // 首登进城：0/124、0/120、0/22、0/23、0/53、0/24 排在技能 0/19、0/376 和装备 0/14 之后。
            // 外层模块的包发完后，由 NativeFinishedModule 统一补发。
            ValueTask Late(ushort op,byte[] body)
            {
                if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||!NativeFinishedModule.FirstLoginMode)return Notice(op,body);
                NativeFinishedModule.Defer(context.Session,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body));
                return ValueTask.CompletedTask;
            }
            async ValueTask Roster()
            {
                await LocalAdventureModule.RosterAsync(context,packet.Sequence,true,token);
                await Notice(2,RosterBody(state,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0));
                await LocalAdventureModule.RosterAsync(context,packet.Sequence,false,token);
            }
            ValueTask Wallet()=>Notice(53,LocalEntryPackets.AccountWallet(state.Cera,state.EventCera));
            ValueTask ClearWorld()
            {
                if(context.ChannelId is 45 or 50 or 67 or 76 or 78)return LeaveRaidWorld();
                if(module._world==null)return ValueTask.CompletedTask;
                return module._world.ClearCharacterAsync(context.Session,token);
            }
            async ValueTask LeaveRaidWorld()
            {
                await module.LeaveRaidAsync(context.Session,false);
                if(module._world!=null)await module._world.ClearCharacterAsync(context.Session,token);
            }
            // 原生客户端 1/120 回 01；S9A1 补丁客户端是 00 00。
            ValueTask Sync()=>Reply(packet.Opcode,packet.Opcode==143||packet.Opcode==120&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                ?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted());
            LocalCharacterView DuelView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>() ?? throw new ProtocolException("Duel channel identity is absent");
                var spawn=channel.Position ?? LocalDuelEntryRules.Spawn(channel.Kind);
                return View(LocalSkillBuilds.Display(state.Selected!,LocalSkillBuilds.IsDuel(channel))) with {Town=checked((byte)spawn.Town),Area=checked((byte)spawn.Area),
                    X=spawn.X,Y=spawn.Y,Direction=spawn.Direction,AreaState=0};
            }
            LocalCharacterView TownView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>();
                if(channel is null||channel.Kind==LocalChannelKind.Town)
                    return LocalSemiRaidLobbyModule.FirstScene(context.ChannelId,state.Selected!) is {} scene
                        ?View(state.Selected! with {Town=scene.Town,Area=scene.Area,X=scene.X,Y=scene.Y,Direction=scene.Direction,State=0})
                        :View(state.Selected!);
                if(channel.Position is not {} point)throw new ProtocolException("Lobby position is absent");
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
                // A directory-only connection expects 18 immediately after 12.
                // Only the explicit script request (9) accepts a reply of type 10.
                opcode=18;
                // C11/C17 is shared by cached reconnects and the in-game selector.
                // Only an admitted local game owner can be switching channels.
                bool local=module._remoteAccounts is null&&Serve100.Protocol.Native.NativeGameCodec.Enabled;
                bool startup=local&&outcome.State.Stage==3;
                byte[] directory;
                Func<ushort,bool>? allow=module._channelSettings is {} limits?(id=>limits.IsEnabled(id)):null;
                if(module._channels is not {} catalog)
                    directory=ChannelDirectoryPackets.Directory([new(19,checked((uint)module._gamePort()))]);
                else if(local&&!startup&&!await module.HasActiveLocalGameAsync(token))
                    directory=catalog.ReconnectDirectory(id=>module._channelPort(id),allow);
                else directory=catalog.Directory(id=>module._channelPort(id),localStartup:startup,allow:allow);
                body=ChannelProtection.Protect(directory,outcome.State.Key);
            }
            await context.SendAsync(PacketCodec.EncodeChannel(PacketDirection.ServerToClient,opcode,body),token);
            return new("ChannelHandshake","Confirmed AES→zlib outgoing order; directory uses actual bound Next game port");
        }
    }
}
