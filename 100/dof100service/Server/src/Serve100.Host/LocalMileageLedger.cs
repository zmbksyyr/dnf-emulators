using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using System.Runtime.CompilerServices;

namespace Serve100.Host;

/// <summary>
/// N413/N524 后两个字段：成品服 20261222-012611 #1554/#1592/#1602/#1625 是“累计获得（MileageByCashshop）”和
/// “当日获得（DailyMileage）”，花积分时两者不变（376/376），点券消费返积分时一起增加。
/// 存在账号文档 mileage_mission（与成品服同格式）；游戏日按东八区 06:00 换日（成品服 01:41 记为前一天 20261221）。
/// 只影响展示，读写失败时退回按余额投影，不影响购买本身。
/// </summary>
public static class LocalMileageLedger
{
    public static SqliteStateStore? Store {get;set;}
    public static async ValueTask<byte[]> ObjectivesAsync(RouteContext context,byte[] template,CancellationToken token)
    {
        var state=new LocalMileageMissionState([..new int[10]],0,0);
        if(Store is {} store&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} account)
        {
            try{state=await store.ReadMileageStateAsync(account,token);Remember(context.Session,account,state);}
            catch(Exception error) when(error is LocalEntryPersistenceException or InvalidDataException or LocalEntryLeaseException){}
        }
        return Objectives(template,state);
    }
    public static byte[] Objectives(byte[] template,LocalMileageMissionState state)
    {
        // N2091：U32 累计点数、4 个里程碑已领标记，之后 10 行是编号、已完成次数、已领标记。模板数值属于样本账号，全部覆盖。
        var body=template.ToArray();
        void Int(int at,int value)=>System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at),value);
        Int(0,state.Points);
        for(int i=0;i<4;i++)body[4+i]=(byte)(state.Stages>>i&1);
        for(int i=0;i<10;i++){Int(8+12*i,i+1);Int(12+12*i,state.Progress[i]);Int(16+12*i,state.Claimed>>i&1);}
        // 001FC190 固定读 0x224。末 35 行每行是编号、进度、已领档数。
        body.AsSpan(128,35*12).Clear();
        for(int i=0;i<state.Achievements.Length;i++)
        {
            var row=state.Achievements[i];
            Int(128+12*i,row.Id);Int(132+12*i,row.Progress);Int(136+12*i,row.Claimed);
        }
        return body;
    }

    // 001FC330 分两次读行数，每行 12 字节。任务已领为首字节，成就已领为整个整数。
    public static byte[] Delta(LocalMileageMissionState old,LocalMileageMissionState state)
    {
        var tasks=Enumerable.Range(0,10).Where(i=>old.Progress[i]!=state.Progress[i]||((old.Claimed^state.Claimed)>>i&1)!=0).ToArray();
        var rows=state.Achievements.Where(r=>!old.Achievements.Contains(r)).ToArray();
        if(tasks.Length==0&&rows.Length==0)return [];
        var writer=new PacketWriter(8+12*(tasks.Length+rows.Length)).U32((uint)tasks.Length);
        foreach(int i in tasks)writer.U32((uint)(i+1)).U32((uint)state.Progress[i]).U32((uint)(state.Claimed>>i&1));
        writer.U32((uint)rows.Length);
        foreach(var row in rows)writer.U32((uint)row.Id).U32((uint)row.Progress).U32((uint)row.Claimed);
        return writer.Bytes();
    }
    private sealed class View
    {
        public long Epoch,Next;
        public ushort Actor;
        public LocalMileageMissionState? Last;
    }
    private static readonly ConditionalWeakTable<GameSession,View> Views=new();
    internal static void Remember(GameSession session,LocalAccountSnapshot account,LocalMileageMissionState state)
    {
        var view=Views.GetOrCreateValue(session);
        view.Epoch=account.Epoch;
        view.Actor=account.Selected!.Id;
        view.Last=state;
        view.Next=Environment.TickCount64+30000;
    }
    internal sealed class Refresh(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(Store is not {} store||!LocalFestivalCalendar.Active(2602)||
                !Views.TryGetValue(context.Session,out var view)||view.Last is not {} old||
                packet.Opcode==1715&&Environment.TickCount64<view.Next||
                context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account||
                actor.Id!=view.Actor||account.Epoch!=view.Epoch)return result;
            LocalMileageMissionState state;
            try{state=await store.ReadMileageStateAsync(account,token);}
            catch(Exception ex) when(ex is LocalEntryPersistenceException or InvalidDataException or LocalEntryLeaseException){return result;}
            var body=Delta(old,state);
            if(body.Length!=0)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2092,packet.Sequence,body),token);
            Remember(context.Session,account,state);
            return result;
        }
    }

    public static int Day(DateTimeOffset now)
    {
        var day=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return day.Year*10000+day.Month*100+day.Day;
    }

    public static async ValueTask<(long Earned,long Daily)> ReadAsync(RouteContext context,long balance,CancellationToken token)
    {
        if(Store is not {} store||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account)return (balance,0);
        try{return await store.ReadMileageMissionAsync(account,token) is {} m?(m.ByCashshop,m.DailyOn(Day(DateTimeOffset.UtcNow))):(balance,0);}
        catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException){return (balance,0);}
    }

    public static async ValueTask<(long Earned,long Daily)> EarnAsync(RouteContext context,long earned,long balance,CancellationToken token)
    {
        if(Store is not {} store||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account)return (balance,0);
        try{return await store.AddMileageEarnedAsync(account,earned,Day(DateTimeOffset.UtcNow),token) is {} m?(m.ByCashshop,m.Daily):(balance,0);}
        catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException){return (balance,0);}
    }
}
