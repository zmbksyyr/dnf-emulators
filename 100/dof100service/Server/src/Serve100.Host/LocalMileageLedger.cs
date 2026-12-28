using Serve100.Game;
using Serve100.Infrastructure.Storage;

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
            try{state=await store.ReadMileageStateAsync(account,token);}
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
        for(int i=0;i<10;i++){Int(12+12*i,state.Progress[i]);Int(16+12*i,state.Claimed>>i&1);}
        return body;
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
