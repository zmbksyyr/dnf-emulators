using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 其他模块都没接的原生请求。规则：
/// 1. 能按本地存档完成的（角色收藏簿登记/解除）走真逻辑；
/// 2. 原生服务端本身固定回失败的（C1723）照原样回；
/// 3. 能复用本服已有流程的（黑鸦之境开局复用普通进图）走已有流程；
/// 4. 本服还没有对应玩法状态的，回失败包让客户端界面解锁，不伪造成功；
/// 5. 心跳和客户端上报，原生服务端不回包，这里只记录结果。
/// 只在没有其他路由接管同一个 opcode 时生效。
/// </summary>
public static class LocalNativeGapModule
{
    public const ushort TitleQuestOpcode=409,RaidMovieOpcode=651,BookRegisterOpcode=1469,BookRemoveOpcode=1470,
        FameRefreshOpcode=1723;
    // 无直接回包的上报：两种心跳、客户端运行日志，以及成品服抓包里同样不回包的 465/468/498/687/781/1256/1314/1426/1532/1563/1927。
    private static readonly ushort[] Silent=[1928,1270,585,465,468,498,687,781,1256,1314,1426,1532,1563,1927];
    // 本服暂无玩法状态的请求及失败码：碧血玉/玉荣合成封装 4（与罗盘操作失败同码），回归签到 7。
    private static readonly (ushort Op,ushort Code)[] Unavailable=
    [
        (1783,4),(1784,4),(1822,4),(1823,4),
        (1759,7)
    ];
    public const ushort BlackCrowStartOpcode=1851,BlackCrowResetSkillsOpcode=1853;

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        SqliteStateStore? store)
    {
        var taken=new HashSet<RouteKey>();
        RouteKey enterKey=new(TransportKind.Game,PacketDirection.ClientToServer,1,16);
        IFrameHandler? enter=null;
        foreach(var route in routes)
        {
            taken.Add(route.Key);
            if(route.Key==enterKey)enter=route.Value;
            yield return route;
        }
        var crow=new BlackCrow(enter);
        var extra=new List<(ushort Op,IFrameHandler Handler)>
        {
            (BlackCrowStartOpcode,crow),
            (BlackCrowResetSkillsOpcode,crow),
            (TitleQuestOpcode,new TitleQuest()),
            (RaidMovieOpcode,new RaidMovie()),
            (FameRefreshOpcode,new FameRefresh()),
            (BookRegisterOpcode,new Book(store)),
            (BookRemoveOpcode,new Book(store))
        };
        extra.AddRange(Silent.Select(op=>(op,(IFrameHandler)new Quiet())));
        extra.AddRange(Unavailable.Select(row=>(row.Op,(IFrameHandler)new Refuse(row.Code))));
        foreach(var (op,handler) in extra)
        {
            RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            if(taken.Add(key))yield return new(key,handler);
        }
    }

    private static ValueTask Send(RouteContext context,WirePacket packet,byte type,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,type,opcode,packet.Sequence,body),token);

    public static byte[] Failure(ushort code)
    {
        var body=new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),code);
        return body;
    }

    private sealed class Quiet:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("NativeNoReply",$"op={packet.Opcode}"));
    }

    private sealed class Refuse(ushort code):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await Send(context,packet,1,packet.Opcode,Failure(code),token);
            return new("NativeUnavailable",$"op={packet.Opcode};code={code}");
        }
    }

    // C1723 u32 3005：原生服务端每次都回 00 01，照原样回。
    private sealed class FameRefresh:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await Send(context,packet,1,FameRefreshOpcode,[0,1],token);
            return new("NativeFameRefresh",Convert.ToHexString(packet.Body));
        }
    }

    // C409 是称号类任务（6501 起）的进度上报：u32 任务号 + u32 次数。本服不下发 N345 称号任务表，
    // 按原生服务端“任务不可推进”的失败形状回 00 + u16 7 + u32 任务号。
    private sealed class TitleQuest:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length<8)return new("NativeTitleQuestMalformed");
            uint quest=BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            var body=new byte[7];
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),7);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),quest);
            await Send(context,packet,1,TitleQuestOpcode,body,token);
            return new("NativeTitleQuestUnavailable",$"quest={quest}");
        }
    }

    // C651 首字节是攻坚结算动画阶段。跳过动画只影响客户端演出：回 01；阶段 0 另推空的 N586。
    private sealed class RaidMovie:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length<1||packet.Body[0]>1)return new("NativeRaidMovieMalformed");
            await Send(context,packet,1,RaidMovieOpcode,[1],token);
            if(packet.Body[0]==0)await Send(context,packet,0,586,[],token);
            return new("NativeRaidMovieSkipped",$"stage={packet.Body[0]}");
        }
    }

    // 黑鸦之境。C1851（空体）开始：按普通进图走本服 C16 流程进入地下城 100002663（难度 2），
    // 吞掉 C16 自己的 S1/16 回包，成功时先回 S1851 01 和 N2002 开局状态，再放出进图推送。
    // C1853（空体）是战斗中的技能初始化：回 01 + u32 本局已用次数。开新局时次数清零。
    private sealed class BlackCrow(IFrameHandler? enter):IFrameHandler
    {
        public const uint Dungeon=100002663;
        private sealed class Counter{public int Used;}
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,Counter> Resets=new();

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==BlackCrowResetSkillsOpcode)
            {
                var counter=Resets.GetOrCreateValue(context.Session);
                int used=Interlocked.Increment(ref counter.Used);
                var reply=new byte[5];reply[0]=1;
                BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(1),used);
                await Send(context,packet,1,BlackCrowResetSkillsOpcode,reply,token);
                return new("LocalBlackCrowSkillsReset",$"used={used}");
            }
            if(enter is null)
            {
                await Send(context,packet,1,BlackCrowStartOpcode,Failure(20),token);
                return new("LocalBlackCrowRejected","NoDungeonRoute");
            }
            // 与普通 C16 相同的 21 字节布局：u32 地下城、u8 难度、u16、u8、u8 FF、u16 FF、u32、u8、u32、u8。
            var body=new byte[21];
            BinaryPrimitives.WriteUInt32LittleEndian(body,Dungeon);
            body[4]=2;body[8]=0xFF;body[9]=0xFF;
            var buffered=new List<byte[]>();
            bool started=false;
            var inner=context with
            {
                SendAsync=(frame,_)=>
                {
                    if(frame.Length>=3&&frame[0]==1&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==16)
                        return ValueTask.CompletedTask;
                    if(frame.Length>=3&&frame[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==29)started=true;
                    buffered.Add(frame);
                    return ValueTask.CompletedTask;
                }
            };
            var synthetic=new WirePacket(packet.Transport,packet.Direction,1,16,packet.Sequence,false,body,packet.Raw);
            var result=await enter.HandleAsync(synthetic,inner,token);
            if(started)
            {
                Resets.AddOrUpdate(context.Session,new Counter());
                await Send(context,packet,1,BlackCrowStartOpcode,[1],token);
                var state=new byte[22];state[0]=1;state[21]=5;
                await Send(context,packet,0,2002,state,token);
            }
            else await Send(context,packet,1,BlackCrowStartOpcode,Failure(20),token);
            foreach(var frame in buffered)await context.SendAsync(frame,token);
            return new(started?"LocalBlackCrowStarted":"LocalBlackCrowRejected",$"enter={result.Outcome};{result.Detail}");
        }
    }

    // 角色收藏簿。C1469：u8 1 + u32 角色号 + u8 职业 + u8 成长字节；C1470：u8 职业 + u8 成长字节。
    // 成长字节低 4 位是转职，高 4 位是觉醒；登记按 (职业,转职) 记一名角色。
    // 登记成功回 01 + 固定 11 字节头 + 该角色的 52 字节名册行；解除回 01；两者之后都刷新 N1331。
    private sealed class Book(SqliteStateStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool register=packet.Opcode==BookRegisterOpcode;
            var body=packet.Body;
            if(register?body.Length<7||body[0]!=1:body.Length<2)return await Reject("Malformed");
            uint? character=register?BinaryPrimitives.ReadUInt32LittleEndian(body[1..]):null;
            byte job=register?body[5]:body[0],grow=register?body[6]:body[1];
            byte branch=(byte)(grow&15);
            if(branch==0||job>127)return await Reject("Malformed");
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(store is null||account is not {Selected:not null,Phase:LocalEntryPhase.TownReady})return await Reject("Scene");
            bool saved;
            try{saved=await store.WriteAdventureBookSelectionAsync(account,job,branch,character,token);}
            catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException)
            {return await Reject(ex.GetType().Name);}
            if(!saved)return await Reject("Character");
            var (profile,_)=await LocalAdventureModule.Bootstrap(context.Session,token);
            if(register)
            {
                var row=profile.Length>0?LocalAdventurePackets.MemberRow(profile,job,branch):null;
                if(row is null)return await Reject("Roster");
                await Send(context,packet,1,BookRegisterOpcode,[1,3,0,0,0,0,1,0,52,0,0,0,..row],token);
            }
            else await Send(context,packet,1,BookRemoveOpcode,[1],token);
            if(profile.Length>0)await Send(context,packet,0,LocalAdventurePackets.ProfileOpcode,profile,token);
            return new("LocalAdventureBook",$"op={packet.Opcode};job={job};branch={branch};character={character}");

            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(context,packet,1,packet.Opcode,Failure(7),token);
                return new("LocalAdventureBookRejected",reason);
            }
        }
    }
}
