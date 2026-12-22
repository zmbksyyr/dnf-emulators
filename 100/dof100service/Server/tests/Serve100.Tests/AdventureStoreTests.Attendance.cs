using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> AttendanceCases()
    {
        yield return("Return attendance counts the new game day, claims days in order and matches native N1811",ReturnAttendance);
    }

    private sealed class AttendanceItems:ILocalItemTemplates
    {
        public static readonly ImmutableArray<uint> Ids=[..Enumerable.Range(490023280,14).Select(i=>(uint)i)];
        public LocalItemTemplate? Get(uint id)=>Ids.Contains(id)
            ?new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64)):null;
    }

    private static int[] Ints(byte[] body)=>[..Enumerable.Range(0,body.Length/4).Select(i=>BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(i*4)))];

    // 成品服 20261222-012611：登录时第 5、6 天可领（#115），两次 C1759 依次得到 490023284、490023285（#176/#182），N1811 见 #178/#184。
    private static async Task ReturnAttendance()
    {
        var s=await Create("attendance");
        var f=s.Fixture;
        Sql(s,"""
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'return_system','{"UserType":1,"PeriodIndex":1,"StartedAtUtc":1797154718,"ExpiresAtUtc":1799573918,"Extra":{"CoreWelcomeClaimed":false,"EventWelcomeClaimed":true,"EventAttendanceDayKey":20261220,"EventAttendanceDays":5,"EventAttendanceClaimedMask":15,"EventDungeonPlayClears":4,"EventDungeonPlayClaimedCount":0,"EventDailyCoinsDayKey":20261221,"EventDailyCoinsEarned":8,"GrowthProgress":{"129":1}}}','2026-12-21'
            FROM s9a1_accounts
            """);
        var now=new DateTimeOffset(2026,12,22,1,41,23,TimeSpan.FromHours(8));
        var executor=new LocalSupportExecutor(f.Store,f.Store,new AttendanceItems(),new FoundationExecutor(),()=>now,attendance:AttendanceItems.Ids);
        var projected=(LocalSupportOutcome)(await executor.ExecuteAsync(new LocalSupportCommand(false,true),f.Context,default)).Outcome!;
        int[] login=[1,2,2,2,2,2,1,1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,2,8,4,0];
        Check.True(Ints(LocalSupportGiftModule.AttendancePacket(projected.State,now.ToUnixTimeSeconds())).SequenceEqual(login),
            string.Join(",",Ints(LocalSupportGiftModule.AttendancePacket(projected.State,now.ToUnixTimeSeconds()))));
        // 同一游戏日再次登录不重复计天。
        var again=(LocalSupportOutcome)(await executor.ExecuteAsync(new LocalSupportCommand(false,true),f.Context,default)).Outcome!;
        Check.Equal(6,again.State!.Attendance!.Days);

        async Task<LocalSupportOutcome> Claim()=>(LocalSupportOutcome)f.Apply(await executor.ExecuteAsync(new LocalSupportCommand(true,true),f.Context,default)).Outcome!;
        var first=await Claim();
        Check.Equal("Claimed",first.Status);
        Check.Equal(490023284u,first.Rewards.Single().Template.TemplateId);
        Check.True(Ints(LocalSupportGiftModule.AttendancePacket(first.State,now.ToUnixTimeSeconds()))
            .SequenceEqual([1,2,2,2,2,2,2,1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,8,4,0]));
        var second=await Claim();
        Check.Equal(490023285u,second.Rewards.Single().Template.TemplateId);
        Check.True(Ints(LocalSupportGiftModule.AttendancePacket(second.State,now.ToUnixTimeSeconds()))
            .SequenceEqual([1,2,2,2,2,2,2,2,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,8,4,0]));
        var none=await executor.ExecuteAsync(new LocalSupportCommand(true,true),f.Context,default);
        Check.True(none.Prepared is null&&none.Outcome is LocalSupportOutcome {Status:"Unavailable"});
        Check.Equal(63L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.EventAttendanceClaimedMask') FROM native_account_doc WHERE domain='return_system'")!);
        Check.Equal(6L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.EventAttendanceDays') FROM native_account_doc WHERE domain='return_system'")!);
        Check.Equal(1L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.GrowthProgress.129') FROM native_account_doc WHERE domain='return_system'")!);
        Check.Equal(0L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.CoreWelcomeClaimed') FROM native_account_doc WHERE domain='return_system'")!);
        // 下一个游戏日（06:00 后）多一天可领；活动结束后不再显示。
        now=new DateTimeOffset(2026,12,22,6,0,1,TimeSpan.FromHours(8));
        var tomorrow=(LocalSupportOutcome)(await executor.ExecuteAsync(new LocalSupportCommand(false,true),f.Context,default)).Outcome!;
        Check.Equal((7,7),(tomorrow.State!.Attendance!.Days,tomorrow.State.Attendance.NextClaim));
        Check.True(LocalSupportGiftModule.AttendancePacket(tomorrow.State,tomorrow.State.Expires).All(b=>b==0));
    }
}
