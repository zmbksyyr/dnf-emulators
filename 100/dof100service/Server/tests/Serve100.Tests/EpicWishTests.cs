using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class EpicWishTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Epic wish packets match the native writer and clear-all reader",Packets);
        yield return("Epic wishes survive reconnect and are projected into the login list",Persistence);
    }
    private sealed class Templates:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance",
                "light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            return new(job,new(keys.ToImmutableDictionary(k=>k,_=>100L)),new string('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=new(0,7,0,0,144,156,20261013,100,80)}};
        }
    }
    /// <summary>建 count 个角色并以最后一个进城，返回真实 SQLite 存储和会话。</summary>
    internal static async Task<(SqliteStateStore Store,GameSession Session)> Ready(string path,int count)
    {
        bool create=!File.Exists(path);
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var session=new GameSession(8,new LocalEpicWishExecutor(store,new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Templates()))));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        for(int i=0;create&&i<count;i++)Check.Equal("Created",(await session.SubmitAsync(new LocalCreateCommand(0,"祈愿"+i))).Status);
        Check.Equal("Selected",(await session.SubmitAsync(new LocalSelectCommand(checked((byte)(count-1))))).Status);
        await session.SubmitAsync(new LocalTownSyncCommand());await session.SubmitAsync(new LocalTownSyncCommand());
        Check.Equal("Projected",(await session.SubmitAsync(new LocalAssetsReadCommand())).Status);
        return(store,session);
    }
    private static Task Packets()
    {
        // 抓包 #165 的空清单（尾部补零不算）。
        Check.Bytes(Convert.FromHexString("0200000100"),LocalEpicWishPackets.List([],[]));
        Check.Bytes(Convert.FromHexString("0200010700000001020800000009000000"),LocalEpicWishPackets.List([7],[8,9]));
        var (list,items)=LocalEpicWishPackets.ReadUpdate(Convert.FromHexString("01020800000000000000"));
        Check.Equal((byte)1,list);Check.True(items.SequenceEqual(new uint[]{8,0}));
        Check.Equal(0,LocalEpicWishPackets.ReadUpdate([0,0]).Items.Length);
        foreach(string bad in new[]{"","00","0200","0001","000107000000FF","0006"})
            Check.Throws<ProtocolException>(()=>LocalEpicWishPackets.ReadUpdate(Convert.FromHexString(bad)));
        return Task.CompletedTask;
    }
    private static async Task Persistence()
    {
        string path=Path.Combine(Program.Work,"wish-"+Guid.NewGuid().ToString("N")+".sqlite");
        var push=NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==LocalEpicWishPackets.ListOpcode);
        byte[] Login(GameSession session)=>NativeFinishedModule.PushBody(push,session.Snapshot.Get<LocalAccountSnapshot>());
        var (_,first)=await Ready(path,1);
        await using(first)
        {
            Check.Bytes(LocalEpicWishPackets.List([],[]),Login(first));
            Check.Equal(LocalGameplayStatus.Accepted,await Save(first,0,1,2,3));
            Check.Equal(LocalGameplayStatus.Accepted,await Save(first,1,9));
            Check.Equal(LocalGameplayStatus.Unchanged,await Save(first,1,9));
            Check.Equal(LocalGameplayStatus.Accepted,await Save(first,0,3));
        }
        var (_,again)=await Ready(path,1);
        await using(again)
        {
            Check.Bytes(LocalEpicWishPackets.List([3],[9]),Login(again));
            Check.Equal(LocalGameplayStatus.Accepted,await Save(again,0));
            Check.Bytes(LocalEpicWishPackets.List([],[9]),Login(again));
        }
        static async Task<LocalGameplayStatus> Save(GameSession session,byte list,params uint[] items)
            =>((LocalGameplayOutcome)(await session.SubmitAsync(new LocalEpicWishCommand(list,[..items]))).Outcome!).Result;
    }
}
