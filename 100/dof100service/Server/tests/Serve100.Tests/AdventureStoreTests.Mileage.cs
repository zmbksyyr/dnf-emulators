namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> MileageCases()
    {
        yield return("Mileage mission document accumulates earned mileage, resets the daily value and keeps other fields",MileageLedger);
    }

    private static async Task MileageLedger()
    {
        using var scope=Serve100.Game.LocalAccountContext.Use("mileage01");
        var s=await Create("mileage");
        var store=s.Fixture.Store;
        var account=s.Fixture.Account;
        Sql(s,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'mileage_mission','{"Mileage":0,"Missions":[1,2]}','x' FROM s9a1_accounts
            """);
        var empty=await store.ReadMileageMissionAsync(account,default)??throw new InvalidDataException("players store");
        Check.Equal(0L,empty.ByCashshop);
        var first=await store.AddMileageEarnedAsync(account,49,20261221,default)??throw new InvalidDataException("write");
        Check.Equal((49L,49L,20261221),(first.ByCashshop,first.Daily,first.Day));
        var second=await store.AddMileageEarnedAsync(account,327,20261221,default)??throw new InvalidDataException("write");
        Check.Equal((376L,376L),(second.ByCashshop,second.Daily));
        var nextDay=await store.AddMileageEarnedAsync(account,10,20261222,default)??throw new InvalidDataException("write");
        Check.Equal((386L,10L,20261222),(nextDay.ByCashshop,nextDay.Daily,nextDay.Day));
        Check.Equal(0L,nextDay.DailyOn(20261223));
        Check.Equal(nextDay,await store.ReadMileageMissionAsync(account,default)??throw new InvalidDataException("read"));
        string doc=(string)Sql(s,"SELECT group_concat(payload,' | ') FROM native_account_doc WHERE domain='mileage_mission'")!;
        Check.True(doc.Contains("\"Missions\":[1,2]")&&doc.Contains("\"MileageByCashshop\":386"),doc);
    }
}
