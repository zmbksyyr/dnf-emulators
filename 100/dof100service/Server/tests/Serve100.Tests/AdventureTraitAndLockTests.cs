using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> TraitCases()
    {
        yield return("Adventure trait C1795 native samples, points, reset and cold login",Traits);
        yield return("Item protect and position locks C267 C705 persist and project S0 251",ItemLocks);
    }

    private static async Task Traits()
    {
        // 成品服样本：适用体力 +1、初始化，以及 S0/1878 的两种状态。
        byte[] apply=Convert.FromHexString("00000000010000000000000000000000"),reset=Convert.FromHexString("04000000000000000000000000000000");
        Check.Equal(LocalAdventureTraits.Encode(0,1),LocalMercenaryPackets.Read(1795,apply));
        Check.Equal(LocalAdventureTraits.Encode(0,1),LocalMercenaryPackets.Read(1795,apply.AsSpan(0,5)));
        Check.Equal(LocalAdventureTraits.Encode(4,0),LocalMercenaryPackets.Read(1795,reset.AsSpan(0,1)));
        foreach(var bad in new[]{"0500000001","0000000000","0000000029","000000000100000000000000000000000001","04000000010000"})
            Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1795,Convert.FromHexString(bad)));
        Check.Equal("030000000100000000000000",Convert.ToHexString(LocalMercenaryPackets.Traits(3,[1,0,0,0])));
        Check.Equal("040000000000000000000000",Convert.ToHexString(LocalMercenaryPackets.Traits(4,[0,0,0,0])));
        Check.Equal("0100",Convert.ToHexString(LocalMercenaryPackets.Reply(1795,true,LocalAdventureTraits.Encode(0,1))));
        Check.Equal("0104",Convert.ToHexString(LocalMercenaryPackets.Reply(1795,true,LocalAdventureTraits.Encode(4,0))));

        var s=await Create("traits");
        int level=LocalAdventureTraits.Level((await s.Send(1395,s.Fixture.Account.Selected!.Id)).Profile!.Experience);
        Check.True(level>=1);
        for(int i=0;i<level;i++)await s.Send(1795,LocalAdventureTraits.Encode(i%4,1));
        await s.Send(1795,LocalAdventureTraits.Encode(0,1),accepted:false);
        s=await s.Reopen();
        var saved=(await s.Read()).Traits;
        Check.Equal(level,saved.Sum());Check.Equal(0,LocalAdventureTraits.Remaining(level,saved));
        await s.Send(1795,LocalAdventureTraits.Encode(4,0));
        s=await s.Reopen();
        Check.True((await s.Read()).Traits.SequenceEqual([0,0,0,0]));
    }

    private static async Task ItemLocks()
    {
        Check.Equal((byte)0,LocalItemLockPackets.Read(Convert.FromHexString("0013000000000000")).List);
        Check.Equal((ushort)19,LocalItemLockPackets.Read(Convert.FromHexString("0013")).Slot);
        Check.Throws<ProtocolException>(()=>LocalItemLockPackets.Read(Convert.FromHexString("0013000100000000")));
        Check.Equal("0100130000000000",Convert.ToHexString(LocalItemLockPackets.Reply(true,0,19)));
        Check.Equal("0100001300010000",Convert.ToHexString(LocalItemLockPackets.Protections([(0,19)])));

        var source=await LocalGmGameTests.New("adventure-locks");
        Check.Equal(LocalGmStatus.Granted,(await source.Gm(new("//item 110",Guid.NewGuid().ToString("N")))).Result);
        string path=Path.Combine(Program.Work,"adventure-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await Serve100.Infrastructure.Storage.SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var s=await Connect(path);
        var f=s.Fixture;
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==110);
        var executor=new LocalAssetsExecutor(f.Store,new FoundationExecutor());
        async Task<LocalAssetsOutcome> Lock(byte list,ushort slot,bool position)
            =>(LocalAssetsOutcome)f.Apply(await executor.ExecuteAsync(new LocalItemLockCommand(list,slot,position,1),f.Context,default)).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected,(await Lock(0,999,false)).Result);
        var locked=await Lock(0,target.Slot,false);
        Check.True(locked.Result==LocalAssetsStatus.Projected,locked.Reason??"");
        Check.True(LocalItemLockRules.Protected(locked.Assets!).Contains(((byte)0,target.Slot)));
        Check.Equal(LocalAssetsStatus.Projected,(await Lock(0,target.Slot,true)).Result);
        s=await s.Reopen();
        var row=LocalItemRules.All(await s.Fixture.Store.ReadAssetsAsync(s.Fixture.Account,default))
            .Single(r=>r.Location==0&&r.Slot==target.Slot);
        Check.True(row.Attributes.Locked&&row.Attributes.SortLocked&&row.Attributes.PinnedForSort);
    }
}
