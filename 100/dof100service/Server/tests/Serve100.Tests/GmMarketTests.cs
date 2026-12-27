using System.Collections.Specialized;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Host;

namespace Serve100.Tests;

internal static class GmMarketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM market separates account ownership, current character and active listings across pages",ReadMarket);
    }

    private static Task ReadMarket()
    {
        using var db=new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var setup=db.CreateCommand();
        setup.CommandText="""
            CREATE TABLE native_market_listing(id INTEGER PRIMARY KEY,venue,account_id,character_id,
                template,quantity,unit_price,expires);
            WITH RECURSIVE ids(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM ids WHERE n<51)
            INSERT INTO native_market_listing SELECT n,1,10,2,100,1,500,4102444800 FROM ids;
            INSERT INTO native_market_listing VALUES
                (52,1,20,4,101,0,35,4102444800),
                (53,1,20,4,101,1,35,1),
                (54,1,20,5,102,3,40,4102444800),
                (55,0,20,4,102,5,50,4102444800),
                (9007199254740993,1,20,4,101,2,4294967295,4102444800);
            PRAGMA query_only=ON;
            """;
        setup.ExecuteNonQuery();
        using var tx=db.BeginTransaction(deferred:true);
        JsonElement Page(NameValueCollection query)=>JsonSerializer.SerializeToElement(GmWebService.ReadMarket(db,tx,4,20,query));
        var page=Page(new());
        Check.True(page.GetProperty("readOnly").GetBoolean()&&!page.GetProperty("canWrite").GetBoolean());
        var rows=page.GetProperty("offers");
        Check.Equal(51,rows.GetArrayLength());
        Check.Equal("9007199254740993",rows[0].GetProperty("id").GetString());
        Check.Equal(uint.MaxValue,rows[0].GetProperty("unitPrice").GetUInt32());
        Check.True(rows[1].GetProperty("mine").GetBoolean()&&!rows[2].GetProperty("mine").GetBoolean());
        Check.Equal("4",rows[49].GetProperty("id").GetString());
        var next=Page(new(){{"offset","50"}}).GetProperty("offers");
        Check.Equal(3,next.GetArrayLength());
        Check.Equal(rows[50].GetProperty("id").GetString(),next[0].GetProperty("id").GetString());
        Check.Equal("1",next[2].GetProperty("id").GetString());
        Check.Equal(1,Page(new(){{"item","101"}}).GetProperty("offers").GetArrayLength());
        var mine=Page(new(){{"mine","true"}}).GetProperty("offers");
        Check.Equal(2,mine.GetArrayLength());
        Check.Equal("53",mine[1].GetProperty("id").GetString());
        var stall=Page(new(){{"venue","stall"},{"item","102"}}).GetProperty("offers");
        Check.Equal("55",stall.EnumerateArray().Single().GetProperty("id").GetString());
        var writable=JsonSerializer.SerializeToElement(GmWebService.ReadMarket(db,tx,4,20,new(),true));
        Check.True(writable.GetProperty("canWrite").GetBoolean());
        Check.True(writable.GetProperty("offers").EnumerateArray().All(offer=>!offer.GetProperty("editable").GetBoolean()));
        Check.True(JsonSerializer.SerializeToElement(GmWebService.ReadMarket(db,tx,4,20,new(){{"venue","stall"}},true))
            .GetProperty("readOnly").GetBoolean());
        foreach(string venue in new[]{"stall","auction"})
            Check.Throws<InvalidDataException>(()=>GmWebService.ParseMarket("local",4,JsonSerializer.SerializeToElement(new
                {venue,requestId=Guid.NewGuid(),revision="1",action="withdraw",listingId="55"})));
        foreach(var (field,value) in new[]{("mine","1"),("venue","other"),("offset","-1"),("item","4294967296"),("item","1,2")})
            Check.Throws<InvalidDataException>(()=>Page(new(){{field,value}}));
        return Task.CompletedTask;
    }
}
