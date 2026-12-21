using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 黑鸦之境（73 号频道，半团本 type8，地下城 100002663 难度 2）。对照成品服 20261222-002751 conn3 已解密帧序：
/// <list type="bullet">
/// <item>建队 C12(type8) → S12 01 + N9（类型 8、模式原样）。</item>
/// <item>开始 C1851（空体）→ S1851 01 + N2002 state1，随后普通进图推送（N27/N5/N2/N28），
///   N29 之前插 N2003/N2004/N2005，N29 之后 N2002 state2。</item>
/// <item>战斗中每次 S39（怪物结算）和 C45（换房）后补发 N2003/N2004/N2005/N2002，N2002 带已用秒数。</item>
/// <item>C1853 技能初始化 → 01 + 本局已用次数。</item>
/// <item>死亡后客户端 C72 回等候区，N2002 重试标记变 1；再 C15/C16 进同一地下城继续挑战。</item>
/// <item>Boss 倒下 C117 → 原样 N279/N280/N115/N31，之后 N2002 state3 带本局用时（毫秒）；
///   C191/C1645 动画与 C46 翻牌照普通副本，翻牌后 N2002 state4；两次 C72 回城后复位。</item>
/// </list>
/// 首版不做：成品服 N2004/N2005 里的地图对象与商人货架（本服无资源，下发空表）、N2002 三个进度计数
/// （随特定房间事件增长，含义未确认，固定 0）、死亡后从原房间继续（本服重进从入口房间开始）、次数限制、多人。
/// 进度只在会话内存里，不跨断线。
/// </summary>
public static class LocalBlackCrowModule
{
    public const ushort ChannelId=73;
    public const uint Dungeon=100002663;
    public const byte Difficulty=2,SemiRaidType=8;
    private const int Limit=5;
    private static readonly ushort[] Wrapped=[12,15,16,39,45,46,72,117];

    private enum Phase{Idle,Running,Cleared,Settled}
    private sealed class Run
    {
        public Phase Phase;
        public DateTimeOffset Started;
        public int SkillResets,ClearMilliseconds;
        public byte Retried;
        public int RetriedAt;
    }
    private static readonly ConditionalWeakTable<GameSession,Run> Runs=new();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        RouteKey enterKey=new(TransportKind.Game,PacketDirection.ClientToServer,1,16);
        IFrameHandler? enter=null;
        var taken=new HashSet<RouteKey>();
        foreach(var route in inner)
        {
            taken.Add(route.Key);
            if(route.Key==enterKey)enter=route.Value;
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1} key
                &&Array.IndexOf(Wrapped,key.Opcode)>=0
                ?new(route.Key,new Handler(route.Value)):route;
        }
        foreach(ushort op in new[]{LocalBlackCrowPackets.StartOpcode,LocalBlackCrowPackets.ResetSkillsOpcode})
        {
            RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            if(taken.Add(key))yield return new(key,new Control(enter));
        }
    }

    private static Run? Active(RouteContext context)
        =>Runs.TryGetValue(context.Session,out var run)&&run.Phase!=Phase.Idle?run:null;
    private static bool InDungeon(RouteContext context)
        =>context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle,Definition.Id:Dungeon};

    private static LocalBlackCrowProgress View(Run run,byte state)
        =>new(state,state>LocalBlackCrowPackets.StateRunning?(byte)1:(byte)0,0,
            state==LocalBlackCrowPackets.StateReady?0:state>LocalBlackCrowPackets.StateRunning?run.ClearMilliseconds/1000
                :(int)Math.Min(int.MaxValue,(DateTimeOffset.UtcNow-run.Started).TotalSeconds),
            0,0,0,Limit,0,state>LocalBlackCrowPackets.StateRunning?run.ClearMilliseconds:0,run.Retried,run.RetriedAt);

    private static ValueTask Send(RouteContext context,WirePacket packet,byte type,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,type,opcode,packet.Sequence,body),token);
    private static ValueTask Progress(RouteContext context,WirePacket packet,Run run,byte state,CancellationToken token)
        =>Send(context,packet,0,LocalBlackCrowPackets.ProgressOpcode,LocalBlackCrowPackets.Progress(View(run,state)),token);
    private static async ValueTask Board(RouteContext context,WirePacket packet,CancellationToken token)
    {
        await Send(context,packet,0,LocalBlackCrowPackets.FlagsOpcode,LocalBlackCrowPackets.Flags(),token);
        await Send(context,packet,0,LocalBlackCrowPackets.PairsOpcode,LocalBlackCrowPackets.Pairs(),token);
        await Send(context,packet,0,LocalBlackCrowPackets.ShopOpcode,LocalBlackCrowPackets.Shop(),token);
    }
    private static bool Is(byte[] frame,byte cls,ushort opcode)
        =>frame.Length>=3&&frame[0]==cls&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==opcode;

    // C1851 开始与 C1853 技能初始化。
    private sealed class Control(IFrameHandler? enter):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==LocalBlackCrowPackets.ResetSkillsOpcode)
            {
                if(Active(context) is not {} current||!InDungeon(context))
                {
                    await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.Rejected(7),token);
                    return new("LocalBlackCrowSkillsRejected","NotRunning");
                }
                int used=Interlocked.Increment(ref current.SkillResets);
                await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.SkillsReset(used),token);
                return new("LocalBlackCrowSkillsReset",$"used={used}");
            }
            if(Active(context) is {Phase:Phase.Running or Phase.Cleared})
            {
                await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.Rejected(20),token);
                return new("LocalBlackCrowRejected","ChallengeActive");
            }
            if(enter is null)
            {
                await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.Rejected(20),token);
                return new("LocalBlackCrowRejected","NoDungeonRoute");
            }
            // 与普通 C16 相同的 21 字节布局：u32 地下城、u8 难度、u16、u8、u8 FF、u16 FF、u32、u8、u32、u8。
            var body=new byte[21];
            BinaryPrimitives.WriteUInt32LittleEndian(body,Dungeon);
            body[4]=Difficulty;body[8]=0xFF;body[9]=0xFF;
            var buffered=new List<byte[]>();
            var inner=context with{SendAsync=(frame,_)=>{buffered.Add(frame);return ValueTask.CompletedTask;}};
            var synthetic=new WirePacket(packet.Transport,packet.Direction,1,16,packet.Sequence,false,body,packet.Raw);
            var result=await enter.HandleAsync(synthetic,inner,token);
            bool started=buffered.Any(f=>Is(f,0,29));
            if(!started)
            {
                await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.Rejected(20),token);
                foreach(var frame in buffered.Where(f=>!Is(f,1,16)))await context.SendAsync(frame,token);
                return new("LocalBlackCrowRejected",$"enter={result.Outcome};{result.Detail}");
            }
            var run=new Run{Phase=Phase.Running,Started=DateTimeOffset.UtcNow};
            Runs.AddOrUpdate(context.Session,run);
            await Send(context,packet,1,packet.Opcode,LocalBlackCrowPackets.Accepted(),token);
            await Progress(context,packet,run,LocalBlackCrowPackets.StateReady,token);
            foreach(var frame in buffered)
            {
                if(Is(frame,1,16))continue; // 吞掉 C16 自己的 S16。
                if(Is(frame,0,29))await Board(context,packet,token);
                await context.SendAsync(frame,token);
                if(Is(frame,0,29))await Progress(context,packet,run,LocalBlackCrowPackets.StateRunning,token);
            }
            return new("LocalBlackCrowStarted",$"enter={result.Outcome};{result.Detail}");
        }
    }

    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==12)return await CreateAsync(packet,context,token);
            var run=Active(context);
            if(run is null)return await inner.HandleAsync(packet,context,token);
            switch(packet.Opcode)
            {
                case 16:
                {
                    uint target;
                    try{target=RequestParser.Enter(packet.Body).Dungeon;}catch(ProtocolException){break;}
                    if(target!=Dungeon||run.Phase!=Phase.Running)break;
                    // 死亡后重进：普通进图，进图后补发进度板。
                    var frames=new List<byte[]>();
                    var result=await inner.HandleAsync(packet,context with{SendAsync=(f,_)=>{frames.Add(f);return ValueTask.CompletedTask;}},token);
                    foreach(var frame in frames)
                    {
                        if(Is(frame,0,29))await Board(context,packet,token);
                        await context.SendAsync(frame,token);
                        if(Is(frame,0,29))await Progress(context,packet,run,LocalBlackCrowPackets.StateRunning,token);
                    }
                    return result with{Detail=$"{result.Detail}; blackcrow=Reentered"};
                }
                case 39 when run.Phase==Phase.Running&&InDungeon(context):
                {
                    var result=await inner.HandleAsync(packet,context,token);
                    await Board(context,packet,token);
                    await Progress(context,packet,run,LocalBlackCrowPackets.StateRunning,token);
                    return result;
                }
                case 45 when run.Phase==Phase.Running&&InDungeon(context):
                {
                    var result=await inner.HandleAsync(packet,context,token);
                    await Progress(context,packet,run,LocalBlackCrowPackets.StateRunning,token);
                    return result;
                }
                case 117 when run.Phase==Phase.Running&&InDungeon(context):
                {
                    var frames=new List<byte[]>();
                    var result=await inner.HandleAsync(packet,context with{SendAsync=(f,_)=>{frames.Add(f);return ValueTask.CompletedTask;}},token);
                    foreach(var frame in frames)await context.SendAsync(frame,token);
                    if(!frames.Any(f=>Is(f,0,31)))return result;
                    run.ClearMilliseconds=(int)Math.Min(int.MaxValue,(DateTimeOffset.UtcNow-run.Started).TotalMilliseconds);
                    run.Phase=Phase.Cleared;
                    await Progress(context,packet,run,LocalBlackCrowPackets.StateCleared,token);
                    return result with{Detail=$"{result.Detail}; blackcrow=Cleared;ms={run.ClearMilliseconds}"};
                }
                case 46 when run.Phase==Phase.Cleared&&InDungeon(context):
                {
                    var result=await inner.HandleAsync(packet,context,token);
                    run.Phase=Phase.Settled;
                    await Board(context,packet,token);
                    await Progress(context,packet,run,LocalBlackCrowPackets.StateSettled,token);
                    return result;
                }
                case 72:
                {
                    var result=await inner.HandleAsync(packet,context,token);
                    if(InDungeon(context))return result; // 预览（action2）还在副本里。
                    if(run.Phase==Phase.Running)
                    {
                        // 没打完就离开 = 死亡或主动退出，记重试，保留击杀与计时。
                        run.Retried=1;
                        run.RetriedAt=(int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        await Progress(context,packet,run,LocalBlackCrowPackets.StateRunning,token);
                        return result with{Detail=$"{result.Detail}; blackcrow=Retry"};
                    }
                    Runs.Remove(context.Session);
                    return result with{Detail=$"{result.Detail}; blackcrow=Closed"};
                }
            }
            return await inner.HandleAsync(packet,context,token);
        }

        private async ValueTask<RouteResult> CreateAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalPartyCreateRequest create;
            try{create=LocalPartyCreatePackets.Read(packet.Body);}
            catch(ProtocolException){return await inner.HandleAsync(packet,context,token);}
            if(create.SemiRaidType!=SemiRaidType)return await inner.HandleAsync(packet,context,token);
            if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character,Phase:LocalEntryPhase.TownReady})
            {
                await Send(context,packet,1,12,LocalOculusPackets.CommandRejected(),token);
                return new("LocalBlackCrowCreateRejected","Scene");
            }
            if(Active(context) is {Phase:Phase.Running or Phase.Cleared})
            {
                await Send(context,packet,1,12,LocalOculusPackets.CommandRejected(),token);
                await Send(context,packet,0,LocalServerNoticePackets.Opcode,
                    LocalServerNoticePackets.Announcement("黑鸦之境挑战进行中，结束后才能重新建队。"),token);
                return new("LocalBlackCrowCreateRejected","ChallengeActive");
            }
            Runs.Remove(context.Session);
            // 成品服 N9：难度 5、类型 8、模式原样（单人 6），人数取建队请求。
            await Send(context,packet,1,12,LocalOculusPackets.CommandAccepted(),token);
            var view=new LocalOculusPartySelfView(9999,character.Id,0,
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,character.Id,0,5,0,SemiRaidType,
                create.SemiRaidMode,new(0,0,0),new(0,0,create.Capacity,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),
                new(0,0,0,0,0,0,0,0,0));
            await Send(context,packet,0,9,LocalPartyPackets.Self(view),token);
            return new("LocalBlackCrowCreated",$"mode={create.SemiRaidMode};capacity={create.Capacity}");
        }
    }
}
