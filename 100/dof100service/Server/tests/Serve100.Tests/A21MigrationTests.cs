using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>外网服务器 A21 迁移账号依赖的三处兼容：旧 MD5 密码、称号簿、无耐久的首饰。</summary>
internal static class A21MigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("A21 MD5 account logs in once and is rehashed",Password);
        yield return("A21 title book reads only occupied records",TitleBook);
        yield return("A21 mood selection and restore use the same character, slots and titles as N345",TitleMood);
        yield return("A21 accessories without durability stay valid",Durability);
    }
    private static Task Password()
    {
        string file=Path.Combine(Program.Work,"a21-accounts.db");
        var accounts=new RemoteAccounts(file,TimeSpan.FromHours(1));
        void Run(string sql,params (string,object)[] values)
        {
            using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;
            foreach(var (name,value) in values)c.Parameters.AddWithValue(name,value);c.ExecuteNonQuery();
        }
        Run("INSERT INTO remote_accounts(account,salt,hash,iterations,created) VALUES('a21user',x'',$h,0,0)",("$h",MD5.HashData(Encoding.UTF8.GetBytes("secret1"))));
        Check.Equal(RemoteAccounts.Result.WrongPassword,accounts.Login("a21user","secret2",null,true).Result);
        Check.Equal(RemoteAccounts.Result.Ok,accounts.Login("a21user","secret1",null,true).Result);
        using(var db=new SqliteConnection("Data Source="+file))
        {
            db.Open();using var c=db.CreateCommand();c.CommandText="SELECT iterations>0 AND length(hash)=32 FROM remote_accounts WHERE account='a21user'";
            Check.Equal(1L,(long)c.ExecuteScalar()!);
        }
        Check.Equal(RemoteAccounts.Result.Ok,accounts.Login("a21user","secret1",null,true).Result);
        Check.Equal(RemoteAccounts.Result.WrongPassword,accounts.Login("a21user","secret2",null,true).Result);
        return Task.CompletedTask;
    }
    private static Task TitleBook()
    {
        byte[] blob=new byte[85*3];
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(85),1);BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(87),26001);blob[95]=7;blob[107]=9;
        var body=LocalTitleBookPackets.Category(1,blob);
        Check.Bytes(Convert.FromHexString("000000"+"01000000"+"01000000"+"0100"+"91650000"+"00000000"+"07"+"0000"+"00"+"00000000"+"00"+"00"+"0000"),body);
        Check.Bytes(Convert.FromHexString("0000000400000000000000"),LocalTitleBookPackets.Category(4,[]));
        string file=Path.Combine(Program.Work,"a21-titlebook.db");
        using(var db=new SqliteConnection("Data Source="+file+";Pooling=False"))
        {
            db.Open();using var c=db.CreateCommand();LocalTitleBookPackets.DatabasePath=file;
            try
            {
                Check.Equal(0,LocalTitleBookPackets.Build(7).Count);
                c.CommandText="CREATE TABLE character_titlebook(character_id INTEGER PRIMARY KEY,general BLOB,specific BLOB,pvp BLOB,despair BLOB,event BLOB);INSERT INTO character_titlebook(character_id,specific) VALUES(7,$b)";
                c.Parameters.AddWithValue("$b",blob);c.ExecuteNonQuery();
                var sent=LocalTitleBookPackets.Build(7);Check.Equal(5,sent.Count);Check.Bytes(body,sent[1]);
                Check.Equal(0,LocalTitleBookPackets.Build(8).Count);
            }
            finally{LocalTitleBookPackets.DatabasePath=null;}
        }
        return Task.CompletedTask;
    }
    private static async Task TitleMood()
    {
        ImmutableArray<LocalTitleRule> rules=[new(6592,1,100,26701,5,35,"custom quest",[],false),
            new(6593,1,101,26702,30,35,"custom quest",[],false),new(6594,1,102,26703,30,35,"custom quest",[],false)];
        await using var f=await ActivityFixture.New("a21-mood",(store,inner,clock)=>new LocalMoodExecutor(store,()=>rules,inner));
        var hero=f.Account.Selected!;
        using var db=new SqliteConnection("Data Source="+f.Path+";Pooling=False");db.Open();
        using var command=db.CreateCommand();
        command.CommandText="CREATE TABLE character_titlebook(character_id INTEGER PRIMARY KEY,general BLOB,specific BLOB,pvp BLOB,despair BLOB,event BLOB)";
        command.ExecuteNonQuery();
        var blob=new byte[103*85];
        foreach(var rule in rules)LocalTitleQuestPackets.Entry(rule.Slot,rule.Item).CopyTo(blob,rule.Slot*85);
        command.CommandText="INSERT OR REPLACE INTO character_titlebook(character_id,specific) VALUES($id,$page)";
        command.Parameters.AddWithValue("$id",hero.Id);command.Parameters.AddWithValue("$page",blob);
        command.ExecuteNonQuery();
        var path=LocalTitleBookPackets.DatabasePath;
        try
        {
            LocalTitleBookPackets.DatabasePath=f.Path;
            var titles=new LocalTitleQuestModule(()=>rules);
            var handler=LocalMoodModule.Routes([],titles:titles).Single().Value;
            async Task Choose()
            {
                f.Frames.Clear();
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,254,1,false,[33,0],[]),f.Context,default);
            }
            var imported=titles.ImportedQuests(f.Session,hero);
            Check.True(imported.SetEquals(rules.Select(r=>r.Quest)));
            Check.Bytes(LocalTitleQuestPackets.Progress(id=>imported.Contains(id)?(ushort)0:null),titles.Project(f.Session,hero));
            await Choose();Check.Bytes([1,33,0],f.Frames[0].Body);
            var restored=await f.Session.SubmitAsync(new LocalMoodCommand(null,hero.Id,imported));
            Check.True(restored.Outcome is LocalMoodOutcome {State.Id:33});
            ushort other=(ushort)(hero.Id^1);
            Check.True(titles.ImportedQuests(f.Session,hero with {Id=other}).IsEmpty);
            var stale=await f.Session.SubmitAsync(new LocalMoodCommand(33,other,imported));
            Check.True(stale.Outcome is LocalMoodOutcome {Status:"Rejected"});
            LocalTitleQuestPackets.Entry(102,26702).CopyTo(blob,102*85);
            command.ExecuteNonQuery();
            await Choose();Check.Bytes([0,1],f.Frames.Single().Body[..2]);
            var partial=titles.ImportedQuests(f.Session,hero);
            Check.True(partial.SetEquals([6592u,6593u]));
            await f.Session.SubmitAsync(new LocalMoodCommand(null,hero.Id,partial));
            Check.Equal((ushort)0,f.Session.Snapshot.Get<LocalMoodState>()!.Id);
            Check.Equal(hero.Gameplay.TitleQuestRemaining,f.Account.Selected!.Gameplay.TitleQuestRemaining);
        }
        finally{LocalTitleBookPackets.DatabasePath=path;}
    }
    private static Task Durability()
    {
        LocalItemTemplate Template(ushort worn,ushort durability)=>new(100300001,LocalItemKind.Equipment,9,64,worn,1,durability,1,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true};
        foreach(ushort worn in new ushort[]{13,19,20,21,22,23,25,30,31,32})Check.True(LocalItemRules.ValidTemplate(Template(worn,0)),"slot "+worn);
        foreach(ushort worn in new ushort[]{14,15,16,17,18})Check.True(LocalItemRules.ValidTemplate(Template(worn,45)));
        return Task.CompletedTask;
    }
}
