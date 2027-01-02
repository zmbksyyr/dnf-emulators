using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    // Reuse the connection lifecycle clock. A prior tick cannot publish to a new character or raid.
    internal static async ValueTask PulseAsync(RouteContext context,LocalRaidState expected,CancellationToken token)
    {
        if(expected is {ValidOzma:true,Guide:{Normal:true,Phase:1,Finished:false}})
            await PositionsAsync(context);
        var effect=await context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Pulse,
            LocalChannelInformationPackets.ServerGroup,LocalActorProjection.Channel(context),expected.Key),token);
        if(effect.Outcome is not LocalRaidOutcome {Next:{} raid,Leader:{} leader,Channel:{Position:{} point}} result)return;
        bool Current()=>ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid);
        if(!Current())return;
        async ValueTask Notice(ushort op,byte[] body)
        {
            if(Current())await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
        }
        if(result.Status=="ReturnExpired")
        {
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is not {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Selecting}
                &&run is not {Phase:LocalDungeonPhase.Loading,FiendWave:not null})return;
            SessionCommand command=run.Phase==LocalDungeonPhase.Selecting?new LocalDungeonSelectionReturnCommand():new LocalDungeonReturnCommand(true){FiendRun=run.FiendWave?.Visit};
            var returned=await context.Session.SubmitAsync(command,token);
            if(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
                await LocalRevivalModule.SendAsync(town,context,0,42,token);
            return;
        }
        if(result.Status=="GuideFailed")
        {
            await LocalRaidCardsModule.GuideFailureAsync(context,raid,Member(leader),token);
            if(result is {Account:{} account,Assets:{} refunded}&&Current())
            {
                await Notice(13,LocalAssetsModule.BagPacket(refunded));
                if(Current())await LocalCommerceModule.ProjectMailAlarmAsync(context,0,account,token);
            }
            return;
        }
        if(result.Status=="Expired")
        {
            await SyncDirectoryAsync(context,raid);
            var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notice(RosterOpcode,Removed(result.Key));
            if(expected.Channel==45)await Notice(FiendStateOpcode,FiendState(0));else await Notice(StateOpcode,ClearedState());
            await Notice(23,LocalEntryPackets.Area(actor));
            await Notice(24,LocalEntryPackets.Town(actor));
            await Notice(CountersOpcode,Counters());
            if(result.Account is {} refundedAccount&&Current())await LocalCommerceModule.ProjectMailAlarmAsync(context,0,refundedAccount,token);
            return;
        }
        if(result.Status=="Opened")
        {
            await SyncDirectoryAsync(context,raid);
            var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notice(23,LocalEntryPackets.Area(actor));
            await Notice(24,LocalEntryPackets.Town(actor));
            await Notice(2,LocalActorProjection.Mode1(context,actor));
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await Notice(13,LocalAssetsModule.BagPacket(assets));
            await Notice(RosterOpcode,RosterBytes(context,raid,true));
        }
        if(Current()&&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,DungeonCleared:true} cleared
            &&(raid.LastRun==cleared.RunId||cleared.Gate==LocalOzmaGuide.Gate
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Receipts.ContainsKey(LocalRaid.ClearKey(cleared))==true)
            // 成品服希洛克：Boss 倒下后客户端还要发 C117/C46 结算，服务端在 C46 结算之后才回营。
            // 提前回营会让结算 owner 失效，随后的 C117 被判协议错误并断线。
            &&(cleared.Gate==LocalOzmaGuide.Gate||context.Session.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} settled&&settled.RunId==cleared.RunId))
        {
            var returned=await context.Session.SubmitAsync(new LocalDungeonReturnCommand {OzmaRun=cleared.RunId},token);
            if(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
            {
                await LocalRevivalModule.SendAsync(town,context,0,42,token);
                if(cleared.Gate==LocalOzmaGuide.Gate)await PositionsAsync(context);
                if(Current())await BoardAsync(context,0,token,changed:true);
            }
            return;
        }
        if(Current())await BoardAsync(context,0,token,opening:result.Status=="Opened");
        if(Current()&&raid.ValidClassic)await ClassicMotionAsync(context,token,previous:expected.Classic);
    }

    // 希洛克与奥兹玛第一阶段翻牌结束后推 N584(1,300) 与 N574(5) 进入准备，客户端再发一次 C658 才开第二阶段。
    // 准备期间不推第二阶段地图，否则客户端拿不到开团按钮。
    private sealed record PhaseState(Guid Instance,bool Started);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,PhaseState> PhaseStates=new();
    internal static bool CanStartPhaseTwo(LocalRaidState? raid,GameSession session)
    {
        if(raid is not {Finished:false,Timer.Running:true,BoardPhase:1})return false;
        if(PhaseStates.TryGetValue(session,out var phase)&&phase.Instance==raid.Instance)return !phase.Started;
        // 重连后没有本地标记时，只有未打过二阶段地图才能重新确认。
        if(raid.ValidSiroco)return !raid.Siroco!.Cleared.Any(LocalSirocoRun.SecondPhase);
        return raid.ValidOzma&&!raid.Guide.Cleared.Any(id=>id is >=100000608 and <=100000612 or LocalOzmaRun.Throne);
    }
    internal static async ValueTask BeginPhaseWaitAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalRaidState>() is not {} raid||!CanStartPhaseTwo(raid,context.Session))return;
        PhaseStates.AddOrUpdate(context.Session,new(raid.Instance,false));
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,584,sequence,new PacketWriter(5).U8(1).I32(300).Bytes()),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StateOpcode,sequence,[5,0,..new byte[14]]),token);
    }
    internal static async ValueTask<bool> TryStartPhaseAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalRaidState>() is not {} raid||!CanStartPhaseTwo(raid,context.Session))return false;
        PhaseStates.AddOrUpdate(context.Session,new(raid.Instance,true));
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,StartOpcode,sequence,StartAccepted()),token);
        // 成品服第二阶段 C658 的回包序列：S658、N578（阶段位为 1）、战况板三件套、N23、N24。
        if(account?.Selected is {} leader)
        {
            var roster=Roster(raid.Key,Request(raid),Member(leader),started:true,startedPhase:1);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,RosterOpcode,0,roster),token);
        }
        await BoardAsync(context,0,token,changed:true);
        if(account?.Selected is {} self&&context.Session.Snapshot.Get<LocalChannelState>()?.Position is {} point)
        {
            var actor=LocalEntryModule.View(self) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,0,LocalEntryPackets.Area(actor)),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,0,LocalEntryPackets.Town(actor)),token);
        }
        return true;
    }

    // 希洛克每扇门 C46 结算后立即回到攻坚地图，不等 5 秒的计时脉冲。
    internal static async ValueTask ReturnClearedSirocoAsync(RouteContext context,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalDungeonState>() is not {Gate:LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,DungeonCleared:true} cleared
            ||context.Session.Snapshot.Get<LocalRaidState>()?.LastRun!=cleared.RunId)return;
        var returned=await context.Session.SubmitAsync(new LocalDungeonReturnCommand {OzmaRun=cleared.RunId},token);
        if(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
        {
            await LocalRevivalModule.SendAsync(town,context,0,42,token);
            await BoardAsync(context,0,token,changed:true);
        }
    }

    private static LocalRaidMember Member(LocalCharacter c)=>new(c.Id,c.Name,c.Job,c.Gameplay.Progression.GrowType,c.Level);
    internal static async ValueTask BoardAsync(RouteContext context,ushort sequence,CancellationToken token,
        bool opening=false,bool entered=false,bool status=false,bool changed=false,bool resuming=false,byte? previousArea=null)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {Timer:{Running:true} timer,GuideFailed:false} raid
            ||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} leader)return;
        if(PhaseStates.TryGetValue(context.Session,out var wait)&&wait.Instance==raid.Instance&&!wait.Started)return;
        if(await LocalRaidCardsModule.ShowAsync(context,sequence,token))return;
        // 最后一界 C46 回营。等真正的城镇 C35 再显示结果，避免重开战况图。
        if(raid is {ValidClassic:true,Classic.Prey:false,Finished:true})return;
        var run=snapshot.Get<LocalDungeonState>();
        bool inside=run is {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,Definition:not null,DungeonCleared:false,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        if(entered&&!inside)return;
        // 普通单人也进公共目录。目录替代 N571 前先记住本次进门，随 N570 投影下一顺位。
        bool enteringGate=entered&&raid.Siroco?.SoloGate(run!.Definition!.Id)==true;
        if(enteringGate)changed=true;
        bool intercept=inside&&raid.Classic?.Towers?.Visit==run!.RunId;
        if(entered&&intercept)await SyncDirectoryAsync(context,raid,run);
        if(entered&&Shared(context)!=null)
        {
            await PositionsAsync(context);
            if(raid is {ValidOzma:true,Guide:{Normal:true,Phase:1}}
                &&context.Session.Snapshot.Get<LocalRaidState>() is {} updated&&updated.Instance==raid.Instance)
                raid=updated;
            entered=false;
        }
        var progress=OzmaProgress(raid);
        var clock=new LocalRaidClock(timer.StartedAt,Math.Max(timer.Reported,progress.AuxiliaryReset),inside&&!opening?run!.Definition!.Id:0u);
        var open=raid.Available(clock.ElapsedSeconds).ToHashSet();
        if(intercept&&clock.CurrentDungeon!=0)open.Add(clock.CurrentDungeon);
        // Another squad may advance the floor while this member finishes the old map.
        if(Shared(context)!=null&&!open.Contains(clock.CurrentDungeon))clock=clock with {CurrentDungeon=0};
        var field=raid.Classic is {Prey:false,Single:false} normal?normal:null;
        uint[]? previousCleared=null;
        (int Area,int End,int Serial,int Kind)[]? previousEnemies=null;
        var enemies=field?.Enemies;
        if(field!=null&&FiendViews.TryGetValue(context.Session,out var view)&&view.Instance==raid.Instance)
        {
            previousCleared=view.Cleared;
            previousEnemies=view.Enemies;
            // 兵营可在角色没有换区时恢复，随该次计时更新推送。
            if(!previousCleared.AsSpan().SequenceEqual(field.Cleared)||!previousEnemies.AsSpan().SequenceEqual(enemies))changed=true;
        }
        int area=snapshot.Get<LocalChannelState>()?.Position?.Area??0;
        var notices=raid.Classic is {} c
            ?ClassicNotices(clock,Member(leader),new LocalClassicProgress(c.Prey,c.Single,c.Phase,c.Finished,c.Limit,
                c.Cleared,c.Health(clock.ElapsedSeconds),c.Flight(clock.ElapsedSeconds),c.PhaseStarted,c.ShieldUntil,
                c.Prey?c.StopMap:LocalClassicRaidRun.FiendMap,area,c.Branch,enemies,c.Restores,
                field?.Forces.Where(w=>w.Visit!=Guid.Empty).Select(w=>(w.Area,w.End,w.BattleSeconds)).ToArray(),previousEnemies),
                open,opening,entered,status,changed,resuming,previousArea,previousCleared)
            :raid.Siroco is {} siroco
            ?SirocoNotices(clock,Member(leader),siroco.Phase,siroco.Cleared,open,
                siroco.Single,siroco.Finished,opening,entered,status,changed,siroco.Hard,siroco.RanksFor(clock.CurrentDungeon))
            :raid.Guide.Normal
            ?NormalOzmaNotices(clock,Member(leader),progress,open,opening,entered,status,changed)
            :OzmaNotices(clock,Member(leader),progress,opening,entered,status,changed,resuming:resuming);
        foreach(var row in notices)
        {
            if(!ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid))return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,sequence,row.Body),token);
            if(field!=null&&row.Opcode==FiendSymbolsOpcode)
                FiendViews.AddOrUpdate(context.Session,new(raid.Instance,field.Cleared,enemies!));
        }
        if(enteringGate&&ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid))
        {
            var time=TimeProvider.System;
            uint left=(uint)Math.Max(0,LocalSirocoRun.GateSeconds-(int)time.GetElapsedTime(run!.StartedAtTimestamp).TotalSeconds);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,583,sequence,
                SirocoGateTimer((uint)time.GetUtcNow().ToUnixTimeSeconds(),left)),token);
        }
        if(field!=null&&!inside&&field.LastRun==Guid.Empty&&FiendDirections(area,previousArea,opening) is {} hint
            &&field.FiendEncounter(area,clock.ElapsedSeconds).Dungeon==0)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                sequence,LocalServerNoticePackets.SystemLine(hint)),token);
        if(status&&raid.Classic is {Prey:false,Single:false})await SendFiendPlanetAsync(context,sequence,token);
    }

    internal static LocalOzmaProgress OzmaProgress(LocalRaidState raid)
    {
        var g=raid.Guide;
        var b=g.Battle;
        return new(g.Phase,g.Cleared,g.AuxiliaryReset,raid.Sanity,g.Alternate,raid.SanityLimit)
        {
            ThroneDamage=g.ThroneDamage,InitialHp=(int)b.InitialHp,Started=b.Started,Rooms=b.Rooms,
            Parties=System.Numerics.BitOperations.PopCount((uint)b.Squads),Timer=b.Timer,Due=b.Due,
            Pattern=b.Pattern,Result=b.Result,Remaining=b.Remaining,Emblems=b.Emblems,EmblemSquad=b.EmblemSquad,
            GardenOpens=g.GardenAt<0?0:g.GardenAt+LocalOzmaRun.GardenCooldown,
            GardenUntil=g.GardenBuff?g.GardenAt+LocalOzmaRun.GardenDuration:0
        };
    }
}
