using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

/// <summary>
/// 原生客户端（Server:NativeGameCodec=true）需要的回包和推送，字节来自 NativeFinishedTemplates（由抓包生成）。
/// 1c：客户端会发、原本没有路由的请求，回固定包。
/// 1d：原生服务端在选角、1/63、进城、1/143 之后主动推送的包，挂在原处理器之后补发。
/// 关闭 NativeGameCodec 时路由原样返回，不影响 S9A1 原有行为。
/// </summary>
public static class NativeFinishedModule
{
    private sealed class Flags
    {
        public bool Bootstrap,RosterSent,MiningSent,TitlesSent,FissureSent;
        public int Selections;
        public readonly List<byte[]> Deferred=new();
        public readonly List<Func<CancellationToken,Task>> Actions=new();
    }
    public static void Defer(GameSession session,byte[] frame)
    {var flags=Sessions.GetOrCreateValue(session);lock(flags)flags.Deferred.Add(frame);}
    /// <summary>在延迟帧（如首登 N24）写完后再执行的连接级动作；用于把队友投影排到自身名册之后。</summary>
    public static void DeferAction(GameSession session,Func<CancellationToken,Task> action)
    {var flags=Sessions.GetOrCreateValue(session);lock(flags)flags.Actions.Add(action);}
    private static async ValueTask FlushDeferred(RouteContext context,CancellationToken token)
    {
        var flags=Sessions.GetOrCreateValue(context.Session);byte[][] frames;Func<CancellationToken,Task>[] actions;
        lock(flags){frames=[..flags.Deferred];flags.Deferred.Clear();actions=[..flags.Actions];flags.Actions.Clear();}
        foreach(var frame in frames)await context.SendAsync(frame,token);
        foreach(var action in actions)await action(token);
    }
    private static readonly ConditionalWeakTable<GameSession,Flags> Sessions=new();
    private const int ExpeditionMapMilliseconds=600;

    /// <summary>
    /// 原生服务端有两种会话包序。首登模式（新角色能进教程）：
    /// 1/8 后发 0/2+0/1767+0/173+0/108，回 1/433、1/637、1/2，选角后推 0/13 + 17 个账号包，1/63 后推 0/53…0/1547，
    /// 1/1499、1/1873 有固定回包（1/1873 之后客户端才发 1/37 加载完成）。
    /// 再登模式选角后只发 0/1378+0/1734，走不到 1/37，不能当参照。
    /// 默认首登模式；SERVE100_NATIVE_FIRST_LOGIN_MODE=0 关闭。
    /// </summary>
    public static bool FirstLoginMode {get;} = Environment.GetEnvironmentVariable("SERVE100_NATIVE_FIRST_LOGIN_MODE")!="0";

    // fin-create #578..586: only the pending opening puts N124 after N24
    // and the live N1141 immediately before fatigue and guide status.
    internal static bool OpeningTown(WirePacket packet,RouteContext context)=>
        packet.Opcode==120&&FirstLoginMode&&NativeGameCodec.Enabled
        &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownLoading,Selected:{Gameplay.Tutorial.Completed:false}}
        &&context.Session.Snapshot.Get<LocalChannelState>() is not {Kind:not LocalChannelKind.Town};

    // 1/8 的角色列表 0/2 之后紧跟 0/1767（16 字节 0）和 0/108（活动列表，与选角后那份相同）。
    // 首登顺序：0/2、0/1767、0/173（恢复设置或初始化默认值）、0/108。0/173 登录时不发（LocalEntryModule），只在这里发一次。
    private static async ValueTask<NativeFinishedTemplates.Push[]> AfterList(RouteContext context,ILocalDocumentStore? documents,CancellationToken token)
    {
        var list=new List<NativeFinishedTemplates.Push>{new(1767,"00000000000000000000000000000000")};
        // 成品服 020727、022819 两次同连接回选都只有 N2、N1767。新连接仍需恢复设置和活动列表。
        var flags=Sessions.GetOrCreateValue(context.Session);
        lock(flags)
        {
            if(flags.RosterSent)return [..list];
            flags.RosterSent=true;
        }
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var options=account?.GameOptions??default;
        var phrases=account is null||documents is null?null:LocalQuickPhrases.Read(await documents.ReadDocumentAsync(account,true,LocalQuickPhrases.Domain,token));
        list.Add(new(LocalGameOptionPackets.NotificationOpcode,Convert.ToHexString(phrases is null?LocalGameOptionPackets.Restore(options.AsSpan())
            :LocalGameOptionPackets.Restore(options.AsSpan(),phrases.First,phrases.Second,phrases.Flags))));
        list.Add(NativeFinishedTemplates.AfterSelect.First(p=>p.Opcode==108));
        return [..list];
    }
    // 1/4 回包之后第一个推送是 0/13 = 02 18 …。
    private static readonly NativeFinishedTemplates.Push[] AfterSelect=
        [new(13,"0218000000000000"),..NativeFinishedTemplates.AfterSelect];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        Func<LocalBattlePassDefinition?>? battlePass=null,LocalBattlePassSchedule? schedule=null,ILocalMiningStore? mining=null,LocalTitleQuestModule? titles=null,ILocalSupportStore? supportStore=null,ILocalQuestCatalog? quests=null,ILocalDocumentStore? documents=null)
    {
        if(!NativeGameCodec.Enabled){foreach(var route in routes)yield return route;yield break;}
        var registered=new HashSet<RouteKey>();
        foreach(var route in routes)
        {
            registered.Add(route.Key);
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})
            {yield return route;continue;}
            IFrameHandler handler=route.Key.Opcode is 4 or 8 or 36 or 63 or 120 or 143
                ?new PushAfter(route.Value,battlePass,schedule,mining,titles,supportStore,quests,documents):route.Value;
            if(RosterReplies.ContainsKey(route.Key.Opcode))handler=new BeforeSelection(handler);
            yield return new(route.Key,handler);
        }
        foreach(var (op,hex) in FirstLoginMode ? NativeFinishedTemplates.FixedReplies : new Dictionary<ushort,string>())
        {
            RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            if(registered.Contains(key))continue;
            // C1873 的 32 字节请求末尾有零。若选首个候选，活动动作会被裁为 25 字节，误入普通进城分支。
            if(op==1873)BodyProbes.Register(op,new ParseProbe(payload=>
            {
                if(payload.Length is not (0 or LocalWiseDnfLifeModule.RequestLength))
                    throw new ProtocolException("Invalid native exploration request length");
            }));
            yield return new(key,new LoginQuery(op,Convert.FromHexString(hex)));
        }
        RouteKey burningFatigue=new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalBurningFatigueModule.RequestOpcode);
        // 请求是 01 加七个零，不指定长度会被裁成 1 字节，永远得不到回应。
        BodyProbes.Register(LocalBurningFatigueModule.RequestOpcode,new ParseBodyProbe(body=>
        {
            if(!LocalBurningFatigueRules.IsToggleRequest(body))throw new ProtocolException("Unsupported burning-fatigue payload");
        }));
        if(!registered.Contains(burningFatigue))
            yield return new(burningFatigue,new LocalBurningFatigueModule.ToggleHandler());
        RouteKey story=new(TransportKind.Game,PacketDirection.ClientToServer,1,1438),guide=new(TransportKind.Game,PacketDirection.ClientToServer,1,495);
        if(!registered.Contains(story))yield return new(story,new NativeClientViewFlags.StoryDigestAccepted());
        if(!registered.Contains(guide))yield return new(guide,new NativeClientViewFlags.UiGuideCompleted());
        RouteKey support=new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSupportGuidePackets.Request);
        if(!registered.Contains(support))
        {
            BodyProbes.Register(support.Opcode,new ParseBodyProbe(body=>LocalSupportGuidePackets.Read(body)));
            yield return new(support,new NativeClientViewFlags.SupportGuideCompleted());
        }
        // 1/19 移动物品：末尾两个 U8 常为 0，会被当成块补齐裁掉，需要按解析结果选真实长度。
        BodyProbes.Register(19,new ParseProbe(body=>RequestParser.Move(body)));
        // 1/44 用药：保留字段全 0，同样会被裁短。
        BodyProbes.Register(44,new ParseProbe(body=>LocalPotionPackets.Read(body)));
        // 1/30 技能书：原生16字节道具使用信封，末尾十四个零会被裁短，须保留槽位供原处理器读取。
        BodyProbes.Register(30,new ParseProbe(body=>LocalExperienceBookPackets.Read(body)));
        // 1/117 首领/对象确认：40 字节，末尾两个字节为 0，不注册会被裁成 38 字节并判协议错误断线。
        BodyProbes.Register(117,new ParseProbe(body=>LocalDungeonSettlementPackets.ReadBossConfirmation(body)));
    }

    private sealed class ParseProbe(ParseProbe.Parse parse) : IBodyProbe
    {
        public delegate void Parse(ReadOnlySpan<byte> body);
        public bool Accepts(WirePacket packet)
        {
            try {parse(packet.Body);return true;}
            catch(ProtocolException) {return false;}
        }
    }

    // 教程副本里 1/1873 回 01 之后紧跟 0/2035（376 字节），客户端随后才发 1/37 加载完成。
    private const string After1873Hex="0100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000008C361E6B0000000000000000000000000000000000000000B0040000000000000000000000000000010000000000000000000000000000000000000000000000201C000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000A3230000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000";

    // fin-enter / scan2-fin: after an unsuccessful selection these requests have a failure
    // envelope even before town bootstrap. Empty probes only prove the zero-length branch.
    private static readonly IReadOnlyDictionary<ushort,(byte Error,int Size,bool EmptyOnly)> RosterReplies=
        new Dictionary<ushort,(byte,int,bool)>
        {
            [2]=(0,16,true),[16]=(4,16,false),[17]=(1,16,false),[120]=(2,8,false),[143]=(2,16,false),
            [140]=(1,16,false),[352]=(1,16,false),[737]=(1,16,false),[1445]=(1,16,false),
            [41]=(22,8,true),[44]=(2,16,true),[45]=(4,16,true),[201]=(4,8,true),[206]=(17,4,true),
            [256]=(2,16,true),[897]=(1,8,true),[907]=(4,8,true),[908]=(4,16,true),
            [1122]=(2,16,true),[1772]=(1,8,true),[1830]=(2,4,true)
        };
    private static bool InRoster(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:null} account
        && LocalEntryRules.CanManageRoster(account)&&LocalEntryRules.Owns(account,session.Id);
    private sealed class BeforeSelection(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var (error,size,emptyOnly)=RosterReplies[packet.Opcode];
            bool zeroBlock=packet.Opcode is 2 or 41 or 44 or 45&&packet.Body.Length==16&&packet.Body.AsSpan().IndexOfAnyExcept((byte)0)<0;
            if(emptyOnly&&packet.Body.Length!=0&&!zeroBlock||!InRoster(context.Session))
                return await inner.HandleAsync(packet,context,token);
            var response=new byte[size];
            if(packet.Opcode==2)response[0]=1;
            else response[1]=error;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,response),token);
            return new(packet.Opcode==2?"NativeEmptyPathReport":"NativeSelectionRequired",$"op={packet.Opcode}");
        }
    }

    private sealed class LoginQuery(ushort opcode,byte[] body) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // ACTIVE-SCAN 364-371,397-401 distinguishes an empty query from an all-zero block.
            bool selected=context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.CanTownSync(account)&&LocalEntryRules.Owns(account,context.Session.Id);
            byte error=opcode switch
            {
                433 when packet.Body.Length==0||packet.Body[0]==0=>7,
                637 when packet.Body.Length!=0=>2,
                1499 when packet.Body.Length==0||!selected=>2,
                1873 when packet.Body.Length==0||!selected=>1,
                _=>0
            };
            if(error!=0)
            {
                byte[] rejected=[0,error,0,0,0,0,0,0];
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,rejected),token);
                return new("NativeLoginQueryRejected",$"op={opcode}; error={error}");
            }
            byte[] reply=opcode==433
                ?LocalAdventureModule.ExpeditionInfo(context.Session.Snapshot.Get<LocalAccountSnapshot>(),DateTimeOffset.UtcNow)
                :body;
            if(opcode==1873)return await LocalWiseDnfLifeModule.HandleAsync(packet,context,reply,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,reply),token);
            return new("NativeLoginQueryAccepted",$"op={opcode}");
        }
    }

    // Captured 0/36 templates carry the capture character's fatigue (used 0, limit
    // 156). The native client applies the pushed value locally, so login must send
    // the current character's used/limit; a static full bar makes fatigue items
    // fail the client's local check and no 1/507 request is ever sent.
    public static byte[] PushBody(NativeFinishedTemplates.Push push,LocalAccountSnapshot? account,LocalBattlePassSchedule? schedule=null,
        LocalAssetsSnapshot? assets=null,LocalChannelState? channel=null,bool returnEvent=false,ILocalQuestCatalog? quests=null)
        =>push.Opcode switch
        {
            36 when account?.Selected is {} selected=>LocalEntryPackets.Fatigue(LocalEntryModule.View(selected)),
            1545 when push.Hex.StartsWith("04",StringComparison.Ordinal)&&account?.Selected?.Gameplay.WeaponSkins is {Owned.IsDefaultOrEmpty:false} skins
                =>LocalWeaponSkinPackets.Owned(skins.Owned),
            1546 when push.Hex.StartsWith("04",StringComparison.Ordinal)&&account?.Selected?.Gameplay.WeaponSkins is {Selected:>0} skin
                =>LocalWeaponSkinPackets.Selected(skin.Selected),
            LocalTitleQuestPackets.List when account?.Selected?.Gameplay.TitleQuestRemaining is {} remaining
                =>LocalTitleQuestPackets.Progress(id=>remaining.TryGetValue(id,out var value)?value:null),
            LocalEpicWishPackets.ListOpcode=>LocalEpicWishModule.List(account?.Selected),
            1330 when account?.Selected is {Gameplay.Tutorial:{Completed:false}} opening=>LocalRaidPackets.GuideStatus(opening.Id),
            // 角色列表和选角共用此模板。尚无回归资格判定，不把样本中的回归活动推给所有账号。
            // 公会窗口的红包页签（0xE17950）只在活动 2378 开启时保留，成品服样本里没有这一行。
            108=>NativeEventListTemplate.WithEvent(NativeEventListTemplate.WithoutEvent(push.Body,returnEvent?(ushort)0:(ushort)2531,schedule?.Active(DateTimeOffset.UtcNow)==true
                ?(checked((uint)schedule.StartsAt),checked((uint)schedule.EndsAt)):(0u,0u)),2378),
            // 模板 0/342 是成品服样本角色的空已完成表，会把刚发的真实表覆盖掉。
            342 when account?.Selected is {} cleared=>LocalQuestsModule.NativeCleared(cleared,channel,quests),
            1370=>NativeClientViewFlags.StoryDigest(push.Body,account),
            // 保留兼容值。未下发欢迎信时也观察到 0102，不能据此判断回归资格或弹窗状态。
            2078=>Convert.FromHexString("0104000000000000"),
            426=>NativeClientViewFlags.UiGuides(push.Body,account),
            LocalSupportGuidePackets.Notice=>NativeClientViewFlags.SupportGuides(push.Body,account),
            _=>push.Body
        };
    // 与 108 中隐藏的活动 2531 保持一致，避免套用样本账号的回归奖励可领状态和欢迎信。
    // N1141 已由 LocalClassChangeModule 在加载角色时发送。补发零表会抹掉次数和资格。
    internal static async ValueTask<bool> ActiveReturnEvent(ILocalSupportStore store,LocalAccountSnapshot owner,CancellationToken token)
    {
        var now=DateTimeOffset.UtcNow;
        try{return (await store.ReadSupportAsync(owner,now,token))?.ReturnEvent(now.ToUnixTimeSeconds())==true;}
        catch(Exception ex) when(ex is LocalEntryPersistenceException or InvalidDataException){return false;}
    }
    public static bool Sent(NativeFinishedTemplates.Push push)=>push.Opcode is not (1141 or 1811 or 1935);
    // Opening exit has its own short town sequence. The full first-login list is
    // for regular town entry and must not start another guide during this transition.
    private static readonly NativeFinishedTemplates.Push[] AfterOpening=[
        ..NativeFinishedTemplates.AfterBootstrap.Where(p=>p.Opcode is 183 or 1896),
        NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==108)];
    private static readonly NativeFinishedTemplates.Push[] TitleSnapshot=
        NativeFinishedTemplates.AfterBootstrap.Where(p=>p.Opcode is LocalTitleQuestPackets.Category or LocalTitleQuestPackets.List).ToArray();
    private static readonly NativeFinishedTemplates.Push[] MiningSnapshot=
        [NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==1981)];
    private sealed class PushAfter(IFrameHandler inner,Func<LocalBattlePassDefinition?>? battlePass,LocalBattlePassSchedule? schedule,ILocalMiningStore? mining,LocalTitleQuestModule? titles,ILocalSupportStore? supportStore,ILocalQuestCatalog? quests,ILocalDocumentStore? documents) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 每次选角后的首个城镇 1/143：先发完城镇推送，最后回 1/143。
            // 先回 1/143 再推的话客户端不会发 1/1873，所以先推再交给原处理器回 1/143。
            if(packet.Opcode==143&&InTown(context.Session)&&FirstBootstrap(context.Session))
            {
                var recovery=context.Session.Snapshot.Get<LocalTownRecovery>();
                bool opening=context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} player&&recovery?.AtTutorialReturn(player)==true;
                await SendPushes(opening?AfterOpening:NativeFinishedTemplates.AfterBootstrap,"before",packet,context,token);
                if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.OzmaCompound!=null)
                    await LocalOzmaCompoundModule.RestoreAsync(context,packet.Sequence,token);
                var early=await inner.HandleAsync(packet,context,token);
                await FlushDeferred(context,token);
                return early;
            }
            var result=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode==36&&result.Outcome!="LocalEntryTutorialReturnEcho")return result;
            // 返回选角不换连接。只有新的选角成功才开始下一轮城镇初始化。
            bool selected=packet.Opcode==4&&result.Outcome=="LocalEntrySelected";
            if(selected)
            {
                var flags=Sessions.GetOrCreateValue(context.Session);
                lock(flags){flags.Bootstrap=false;flags.MiningSent=false;flags.TitlesSent=false;flags.FissureSent=false;flags.Selections++;}
                if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} hero)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2086,packet.Sequence,
                        LocalFissureWatcherPackets.Balance(hero.Gameplay.Progression.WatcherGauge)),token);
            }
            if(result.Outcome=="LocalEntryTownLoading"&&OpeningTown(packet,context))
            {
                await SendPushes(NativeFinishedTemplates.AfterTownLoading,"opening",packet,context,token,openingTown:true);
                await FlushDeferred(context,token);
                return result;
            }
            // 客户端进入永恒大陆时排队一个小地图初始化事件，自身角色（N2）建好后的下一帧才执行；
            // N124、N23、N24 会清空这个队列，和 N2 同一帧到达时小地图就一直空白。
            if(result.Outcome=="LocalEntryTownLoading"&&context.ChannelId==LocalChannelCatalog.AeternaId)
                await Task.Delay(ExpeditionMapMilliseconds,token);
            await FlushDeferred(context,token);
            // A same-connection reselect can go from C120 TownReady straight to
            // C35/C1873, skipping the C143 that normally carries N1981, N538 and the title book.
            // If C143 has already arrived, it owns these projections before ACK143.
            // Never wait for it: short logins and channel changes can omit it entirely.
            if(packet.Opcode==120&&result.Outcome=="LocalEntryTownReady"&&context.TownBootstrapQueued?.Invoke()!=true
                &&InTown(context.Session)&&context.ChannelId>0
                &&context.ChannelId is not (LocalChannelCatalog.FreeDuelId or LocalChannelCatalog.RankedDuelId)
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null,Phase:LocalEntryPhase.TownReady} owner
                &&LocalEntryRules.Owns(owner,context.Session.Id))
            {
                var flags=Sessions.GetOrCreateValue(context.Session);
                bool sendTitles,sendMining,sendFissure;
                lock(flags)
                {
                    bool reselected=flags.Selections>1&&!flags.Bootstrap;
                    sendTitles=reselected&&titles!=null&&!flags.TitlesSent;
                    sendMining=reselected&&mining!=null&&!flags.MiningSent;
                    // 首选和切频道新连接也会只走 C120；此时 Selections 还只有 1。
                    sendFissure=!flags.Bootstrap&&!flags.FissureSent;
                }
                if(sendTitles)await SendPushes(TitleSnapshot,"reselect",packet,context,token);
                if(sendMining)await SendPushes(MiningSnapshot,"reselect",packet,context,token);
                if(sendFissure)
                {
                    await SendFissure(context,packet.Sequence,token);
                    await SendActivityStatus(context,packet.Sequence,token);
                }
            }
            NativeFinishedTemplates.Push[]? pushes=packet.Opcode switch
            {
                36 when result.Outcome=="LocalEntryTutorialReturnEcho"&&FirstBootstrap(context.Session)=>AfterOpening,
                8 when FirstLoginMode&&result.Outcome.Contains("List",StringComparison.Ordinal)=>await AfterList(context,documents,token),
                4 when FirstLoginMode&&selected=>AfterSelect,
                63 when FirstLoginMode&&result.Outcome.Contains("AccountInfo",StringComparison.Ordinal)=>NativeFinishedTemplates.AfterAccountInfo,
                // 再登模式进城没有 0/342、0/1367、0/1330，且 0/1141 已由原处理器发出，补发会重复。
                120 when FirstLoginMode&&result.Outcome.Contains("TownLoading",StringComparison.Ordinal)=>NativeFinishedTemplates.AfterTownLoading,
                _=>null
            };
            if(pushes is null)return result;
            await SendPushes(pushes,"after",packet,context,token);
            return result;
        }
        // 短进城和新手回城都可能没有完整的 C143。只补当日账号真实状态，不发静态全零模板。
        // 重新选角和换线可直接进入 C120，不会再收到触发 AfterBootstrap 的 C143。
        private static async ValueTask SendActivityStatus(RouteContext context,ushort sequence,CancellationToken token)
        {
            ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
            if(LocalFestivalModule.ShouldSend(1616)&&await LocalProperDungeonModule.BootstrapAsync(context.Session,token) is {Length:>0} weekly)
                await Send(1616,weekly);
            if(LocalFestivalModule.ShouldSend(1761)&&await LocalPeriodConnectionModule.TryBootstrap(context.Session,token) is {} period)
                await Send(1761,period);
            if(LocalFestivalModule.ShouldSend(2047)&&await LocalDailyAttendanceModule.StatusAsync(context.Session,token) is {} daily)
                await Send(2047,daily);
            await LocalWeeklyMissionModule.PushAsync(context,sequence,false,token);
        }
        private static async ValueTask SendFissure(RouteContext context,ushort sequence,CancellationToken token)
        {
            var flags=Sessions.GetOrCreateValue(context.Session);
            if(!LocalFestivalCalendar.Active(143))return;
            lock(flags)if(flags.FissureSent)return;
            var body=await LocalFissureWatcherModule.Bootstrap(context.Session,[],token);
            if(body.Length==0)return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalFissureWatcherPackets.StateOpcode,sequence,body),token);
            lock(flags)flags.FissureSent=true;
        }
        private async ValueTask SendPushes(NativeFinishedTemplates.Push[] pushes,string when,WirePacket packet,
            RouteContext context,CancellationToken token,bool openingTown=false)
        {
            int sent=0;
            uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var season=pushes.Any(p=>p.Opcode is 1850 or 1851 or 1852)?battlePass?.Invoke():null;
            (byte[] Profile,byte[] Counters,byte[]? Challenges)? adventure=null;
            bool bootstrap=ReferenceEquals(pushes,NativeFinishedTemplates.AfterBootstrap);
            bool attendance=bootstrap&&LocalFestivalCalendar.Active(2586);
            // A fresh login has not necessarily materialized its character assets
            // yet. Read the committed snapshot before projecting attendance state.
            if(bootstrap
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} owner
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Current(owner)!=true)
            {
                try
                {
                    var read=await context.Session.SubmitAsync(new LocalAssetsReadCommand(),token);
                    if(read.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected})
                        throw new InvalidDataException("Daily attendance requires the committed character assets");
                }
                catch(NotSupportedException) { attendance=false; }
            }
            // C143 先发称号簿再确认入城。先按已提交的持有物登记，避免首屏仍显示未完成。
            if(bootstrap&&titles!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is
                {Phase:LocalEntryPhase.Selected or LocalEntryPhase.TownLoading,Selected:{Gameplay.Initialized:true} selected})
                await LocalTitleQuestModule.ReviewAsync(context,selected,true,false,token);
            if(bootstrap)
                pushes=LocalPeriodConnectionModule.WithBootstrapStatus(pushes,context.Session.Snapshot.Get<LocalAccountSnapshot>());
            if(attendance)
                pushes=await LocalDailyAttendanceModule.WithBootstrapStatusAsync(pushes,context.Session,token);
            var titleFlags=titles!=null?Sessions.GetOrCreateValue(context.Session):null;
            foreach(var push in pushes)
            {
                if(titleFlags is not null&&push.Opcode is LocalTitleQuestPackets.Category or LocalTitleQuestPackets.List)
                    lock(titleFlags){if(titleFlags.TitlesSent)continue;}
                // N1811 回归签到只发给活动期内的账号（没有回归资格的账号成品服也不发）。
                if(push.Opcode==1811&&LocalFestivalCalendar.Active(2531))
                {
                    if(await LocalSupportGiftModule.AttendanceBootstrap(context.Session,token) is {} attendanceBody)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1811,packet.Sequence,attendanceBody),token);
                        sent++;
                    }
                    continue;
                }
                if(!Sent(push))continue;
                if(!LocalFestivalModule.ShouldSend(push.Opcode))
                {
                    if(push.Opcode==538&&await LocalWeeklyMissionModule.PushAsync(context,packet.Sequence,true,token))sent++;
                    continue;
                }
                // N24 and the room's own N1367 are projected together by LocalEntryModule.
                // The captured FFFFFFFF would erase the selected character's destination.
                if(push.Opcode==LocalEntryPackets.SeriaSignOpcode
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {Town:38,Area:1}
                    &&context.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town,WulingChannel:false}
                    &&LocalSemiRaidLobbyModule.Recruiting(context.ChannelId) is null
                    &&context.ChannelId!=LocalChannelCatalog.WeiyangId)continue;
                if(push.Opcode is LocalAdventurePackets.ProfileOpcode or 1763 or 1883)
                    adventure??=await LocalAdventureModule.BootstrapAll(context,token);
                // Older tests and hosts without the period-connection executor
                // have no persisted online-session projection. Keep their
                // bootstrap sequence unchanged instead of retiring the owner.
                byte[]? periodState=null;
                if(push.Opcode==1761)
                {
                    periodState=await LocalPeriodConnectionModule.TryBootstrap(context.Session,token);
                    if(periodState is null)continue;
                }
                var body=push.Opcode switch
                {
                    LocalTitleQuestPackets.Category when titles!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} hero
                        =>titles.Project(context.Session,hero,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(push.Body.AsSpan(3))),
                    LocalTitleQuestPackets.List when titles!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} ownerTitle
                        =>titles.Project(context.Session,ownerTitle),
                    1863=>await LocalBattlePassModule.SocialBootstrap(context.Session,season,token),
                    1850 or 1851 or 1852=>LocalBattlePassModule.NativeBody(push,context.Session.Snapshot.Get<LocalAccountSnapshot>(),season),
                    LocalSupportGuidePackets.WelcomeNotice=>await LocalSupportGiftModule.Bootstrap(context.Session,push.Body,token),
                    LocalAdventurePackets.ProfileOpcode=>adventure!.Value.Profile,
                    1763=>adventure!.Value.Challenges??push.Body,
                    1883=>adventure!.Value.Counters,
                    1981 when mining!=null=>NativeEventClock.Project(push.Opcode,push.Body,now),
                    1981=>LocalFateModule.ProjectEvent4170(context.Session,NativeEventClock.Project(push.Opcode,push.Body,now)),
                    108 when supportStore!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} returnOwner
                        &&await ActiveReturnEvent(supportStore,returnOwner,token)
                        =>NativeFinishedModule.PushBody(push,returnOwner,schedule,returnEvent:true),
                    2035=>await LocalWiseDnfLifeModule.Bootstrap(context.Session,push.Body,now,token),
                    2091=>await LocalMileageLedger.ObjectivesAsync(context,push.Body,token),
                    538=>await LocalFissureWatcherModule.Bootstrap(context.Session,push.Body,token),
                    1761=>periodState!,
                    1616=>await LocalProperDungeonModule.BootstrapAsync(context.Session,token),
                    _=>PushBody(context,push)
                };
                if(push.Opcode==1616&&body.Length==0)continue;
                if(push.Opcode==108)body=LocalFestivalModule.Calendar(body);
                if(push.Opcode==413&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} mileageWallet
                    &&body.Length>=5&&BitConverter.ToUInt32(body,1)==mileageWallet.Mileage)
                {
                    var (earned,daily)=await LocalMileageLedger.ReadAsync(context,mileageWallet.Mileage,token);
                    body=LocalMileagePackets.Login(mileageWallet.Mileage,earned,daily);
                }
                if(push.Opcode==1981&&mining!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} mineOwner)
                {
                    var flags=Sessions.GetOrCreateValue(context.Session);
                    lock(flags)if(flags.MiningSent)continue;
                    var state=await mining.ReadMiningAsync(mineOwner,token);
                    state.Settle(DateTimeOffset.UtcNow);
                    LocalFateModule.ProjectMining(state,body);
                    lock(flags)flags.MiningSent=true;
                }
                var frame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,push.Opcode,packet.Sequence,body);
                if(openingTown&&push.Opcode is 36 or 1330)Defer(context.Session,frame);
                else await context.SendAsync(frame,token);
                if(titleFlags is not null&&push.Opcode==LocalTitleQuestPackets.List)
                {
                    // N2 可能早于本人对象和簿页初始化。五页到齐后再恢复已选择的动画。
                    if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {Gameplay.CloneTitle:{} clone} actor
                        &&clone.Visible(actor.Gameplay.StoredTitles,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is >0 and var item)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalTitleQuestPackets.Clone,
                            packet.Sequence,LocalTitleQuestPackets.CloneResult(item)),token);
                        sent++;
                    }
                    lock(titleFlags)titleFlags.TitlesSent=true;
                }
                sent++;
                // Official native sequence sends N476 right after N1863. The
                // state comes from the character receipt, never the template.
                if(push.Opcode==1863)
                {
                    var state=LocalFestivalCalendar.Active(115)?await LocalBurningFatigueModule.ProjectAsync(context.Session,token):LocalBurningFatigueModule.State(false);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                        LocalBurningFatigueModule.StateOpcode,packet.Sequence,state),token);
                    sent++;
                }
                // 推送模板里没有 N2110，跟在另一个活动状态之后补发。
                if(push.Opcode==538&&await LocalWeeklyMissionModule.PushAsync(context,packet.Sequence,true,token))sent++;
            }
            if(bootstrap)sent+=await LocalRaidTrophyModule.RefreshAsync(context,packet.Sequence,token);
            if(ReferenceEquals(pushes,AfterOpening))
            {
                await SendFissure(context,packet.Sequence,token);
                await SendActivityStatus(context,packet.Sequence,token);
            }
            await context.RecordResultAsync("NativeFinishedPushes",$"{when}=1/{packet.Opcode}; count={sent}");
        }
        // 0/413 商城积分：模板是 0，换成账号钱包里的真实积分。
        private byte[] PushBody(RouteContext context,NativeFinishedTemplates.Push push)
        {
            var snapshot=context.Session.Snapshot;
            var account=snapshot.Get<LocalAccountSnapshot>();
            if(push.Opcode is 413 or 851&&account?.Selected is {} character
                &&snapshot.Get<LocalAssetsSnapshot>() is {} wallet&&wallet.Current(account)&&wallet.AccountRevision==account.AssetRevision)
            {
                if(push.Opcode==413)return LocalMileagePackets.Login(wallet.Mileage);
                // C63 can also arrive after the asset projection. Never replace the live limits with zero rows.
                if(wallet.CashPurchases.Keys.Any(id=>!LocalNpcPurchaseRules.IsCounter(id))
                    ||context.CharacterCashPurchaseLimits?.Count>0||context.CashPurchasePolicies?.Count>0)
                    return LocalCommerceModule.CashLimitsPacket(wallet,context.CashPurchaseLimits,character:character,
                        characterLimits:context.CharacterCashPurchaseLimits,policies:context.CashPurchasePolicies,
                        characterPolicies:context.CharacterCashPurchasePolicies);
            }
            return NativeFinishedModule.PushBody(push,account,schedule,snapshot.Get<LocalAssetsSnapshot>(),snapshot.Get<LocalChannelState>(),quests:quests);
        }
        private static bool InTown(GameSession session)=>
            session.Snapshot.Get<LocalDungeonState>()?.Phase is null or LocalDungeonPhase.Idle;
        private static bool FirstBootstrap(GameSession session)
        {
            var flags=Sessions.GetOrCreateValue(session);
            lock(flags){if(flags.Bootstrap)return false;flags.Bootstrap=true;return true;}
        }
    }
}
