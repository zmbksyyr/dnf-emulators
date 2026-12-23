using System.IO.Pipes;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> ShortcutCases()
    {
        yield return("Shortcut gear sells and disassembles only selected untouched equipment without an NPC",ShortcutGear);
    }
    private static async Task ShortcutGear()
    {
        string path=Path.Combine(Program.Work,"shortcut-gear.db");await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=new SqliteStateStore(path);var catalog=CommerceTests.FixtureCatalog(equipment:true);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),new Items())));await Enter(owner);
        var plugin=new GmPluginSettings(true,[]);
        var sent=new List<ushort>();var address=IPAddress.Loopback;int? grade=1;
        RouteContext Route(GameSession session)=>new(session,(raw,_)=>{sent.Add(BitConverter.ToUInt16(raw,1));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
            {RemoteEndPoint=new(address,5000)};
        // 用独立管道名，不能连到本机正在运行的服务端。
        string pipeName="Serve100.Shortcut.Test."+Guid.NewGuid().ToString("N");
        using var service=new LocalShortcutService(()=>[owner],Route,_=>null,catalog,_=>grade,NullLogger<LocalShortcutService>.Instance,()=>plugin,ticket=>ticket=="friend"?"friend1":null,pipeName);
        Check.Equal("on",(await service.RunAsync("access none",default)).Text);
        plugin=new(true,["local"]);Check.Equal("full",(await service.RunAsync("access none",default)).Text);
        Check.Equal("on",(await service.RunAsync("access friend",default)).Text);
        plugin=new(true,["friend1"]);Check.Equal("full",(await service.RunAsync("access friend",default)).Text);
        Check.Equal("on",(await service.RunAsync("access none",default)).Text);
        plugin=new(false,["local"]);Check.Equal("off",(await service.RunAsync("access none",default)).Text);
        Check.True((await service.RunAsync("sell 2",default)) is {Ok:false} closed&&closed.Text.Contains("GM 工具",StringComparison.Ordinal));
        var saved=new GmOperationsStore(path);saved.SavePluginSettings(new(true,["friend1"]));
        Check.True(new GmOperationsStore(path).PluginSettings() is {Enabled:true,Accounts:["friend1"]});
        plugin=new(true,[]);
        async Task Buy(ushort seq)
        {
            var bought=await Run(owner,new LocalNpcBuyCommand(seq,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,bought.Result);
            Check.True(LocalShortcutService.Untouched(LocalItemRules.All(bought.Assets!).Single(r=>r.Slot==9)));
        }
        int Gear()=>LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count(r=>r.Slot==9);
        await Buy(60);
        // 直接发普通命令仍要核对 NPC，内部标记不影响原来的限制。
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalSellCommand(61,0,0,[new(0,9,1)]))).Result);
        Check.True(!(await service.RunAsync("sell 0",default)).Ok);
        Check.True(!(await service.RunAsync("sell 253",default)).Ok); // 没选品质 1
        grade=null;Check.True(!(await service.RunAsync("sell 255",default)).Ok);grade=1;
        address=IPAddress.Parse("192.168.1.9");Check.True(!(await service.RunAsync("sell 2",default)).Ok);address=IPAddress.Loopback;
        Check.True(!(await service.RunAsync("pickup",default)).Ok);Check.True(!(await service.RunAsync("left",default)).Ok);
        Check.Equal(1,Gear());Check.Equal(0,sent.Count);
        long gold=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold;
        var sold=await service.RunAsync("sell 2",default);Check.True(sold.Ok,sold.Text);Check.Equal(0,Gear());
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold>gold);Check.True(sent.SequenceEqual(new ushort[]{13,14}));
        // 同一格子再放一件：不能被当成上一批的重放。
        await Buy(62);sold=await service.RunAsync("sell 2",default);Check.True(sold.Ok,sold.Text);Check.Equal(0,Gear());
        await Buy(63);var parts=await service.RunAsync("disjoint 2",default);Check.True(parts.Ok,parts.Text);Check.Equal(0,Gear());
        Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await store.ReadAssetsAsync(Account(owner),default)));
        if(!OperatingSystem.IsWindows())return;
        await service.StartAsync(default);
        try
        {
            for(int i=0;i<2;i++)
            {
                using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000);await pipe.WriteAsync(Encoding.ASCII.GetBytes("sell 2\n"));
                using var reader=new StreamReader(pipe,Encoding.UTF8);
                Check.True((await reader.ReadLineAsync())!.StartsWith("warn\t",StringComparison.Ordinal));
            }
        }
        finally{await service.StopAsync(default);}
    }
}
