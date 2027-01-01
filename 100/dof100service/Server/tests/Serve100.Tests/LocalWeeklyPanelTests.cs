using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalWeeklyPanelTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("C781-783 weekly panel roster, native counts, saved columns, rejected requests and cross-week reset",Panel);
    }
    private static async Task Panel()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var defaults=LocalWeeklyPanelCatalog.Defaults(provider);
        Check.Bytes([27,26,19,22,24],defaults.ToArray());
        await using var f=await ActivityFixture.New("weekly-panel",(store,inner,clock)=>new LocalWeeklyPanelExecutor(store,new(()=>defaults),inner));
        var actor=f.Account.Selected! with {Level=100};
        using(var move=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,f.Assets,default))
        {move.Commit();await f.Reseed(move.ProposedAccount);}
        var routes=LocalWeeklyPanelModule.Routes([]).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        async Task Call(ushort op,byte[] body)
        {
            f.Frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,f.Context,default);
        }
        async Task<byte[]> Columns()=>((LocalWeeklyPanelResult)(await f.Session.SubmitAsync(new LocalWeeklyPanelCommand(4,[],[]))).Outcome!).Selection.ToArray();
        Check.Bytes(defaults.ToArray(),await Columns());
        Check.True(f.Document("s9a1_adventure_weekly_columns")==null);
        await Call(781,[1]);Check.Equal((ushort)705,f.Frames.Single().Opcode);
        var roster=f.Frames.Single().Body;
        Check.Equal((byte)1,roster[1]);Check.Equal((byte)1,roster[^7]);Check.Equal((byte)100,roster[^6]);
        foreach(byte job in new byte[]{9,10})
            Check.Bytes([job,1,3,0],LocalWeeklyPanelPackets.Roster(1,[("A",true,100,job,0xB0)])[^4..]);
        Check.Bytes([0,4,2,0],LocalWeeklyPanelPackets.Roster(1,[("B",false,100,0,0x24)])[^4..]);
        var name=roster[2..^7];
        await Call(782,[1,28,1,..name]);Check.Equal(2,f.Frames.Count);
        Check.Bytes([1],f.Frames[0].Body);Check.Equal((ushort)706,f.Frames[1].Opcode);
        Check.Equal(254+name.Length,f.Frames[1].Body.Length);
        var record=f.Frames[1].Body[^252..];
        Check.Equal((byte)1,record[224+4]);Check.Equal((byte)0,record[224+2]);Check.Equal((byte)1,record[224+27]);
        var selected=f.Account;
        using(var list=await f.Store.PrepareSaveAsync(selected,selected with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();await f.Seat(list.Proposed);}
        var unselected=f.Account;
        await Call(781,[1]);Check.Equal((ushort)705,f.Frames.Single().Opcode);
        var expected=roster.ToArray();expected[^7]=0;
        Check.Bytes(expected,f.Frames.Single().Body);
        await Call(782,[1,28,1,..name]);Check.Equal(2,f.Frames.Count);
        Check.Bytes([1],f.Frames[0].Body);Check.Equal((ushort)706,f.Frames[1].Opcode);
        Check.Bytes(record,f.Frames[1].Body[^252..]);
        await Call(782,[1,28,1,1,0,0,0,65]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(783,[4,7,9,255,255]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        Check.True(f.Document("s9a1_adventure_weekly_columns")==null);
        using(var enter=await f.Store.PrepareSaveAsync(unselected,unselected with {Phase=selected.Phase,Selected=unselected.Characters.Single()},false,default))
        {enter.Commit();await f.Reseed(enter.Proposed);}
        await Call(782,[1,28,2,..name,..name]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(782,[1,28,1,1,0,0,0,65]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(782,[1,28,1,..name,0]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(783,[4,7,9,255,255]);Check.Equal((ushort)708,f.Frames.Single().Opcode);
        await Call(783,[4,4,9,255,255]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(783,[3,4,9,255,255]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        Check.Bytes([4,7,9,255,255],await Columns());
        var now=f.Time.Now;
        var p=LocalOculusEntryRules.Periods(now);
        string[] keys=[$"hope-entry:v1:{p.Week}:{p.Day}:a",$"exile-entry:{p.Week}:{p.Day}:b",$"exile-entry-ticket:{p.Week}:{p.Day}:1",
            $"siroco-attempt:{p.Week}:{p.Day}",$"dungeon-special:100000522:{p.Day}:1",LocalOzmaRun.WeeklyKey(now,1),LocalOzmaRun.DailyKey(now)];
        var rows=keys.ToImmutableDictionary(k=>k,k=>new LocalRewardReceipt(k,"","",1));
        LocalWeeklyColumn Read(int column,int days)=>LocalWeeklyPanel.Counts(actor,rows,2,now.AddDays(days)).Single(c=>c.Column==column);
        Check.Equal(1,Read(20,0).Day);Check.Equal(0,Read(20,1).Day);Check.Equal(1,Read(20,1).Week);Check.Equal(0,Read(20,2).Week);
        Check.Equal(0,Read(17,0).Week);Check.Equal(1,Read(22,0).Day);Check.Equal(0,Read(22,1).Day);
        Check.Equal(1,Read(27,2).Week);Check.Equal(0,Read(27,4).Week);
        Check.True(LocalWeeklyPanel.Counts(actor with {Level=94},rows,2,now).IsEmpty);

        // 新会话抢占账号后，旧会话仍保留选角快照，读写都要被 SQLite 租约拦下。
        var saved=f.Document("s9a1_adventure_weekly_columns");
        Check.True(saved!=null);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))login.Commit();
        Check.True((await f.Session.SubmitAsync(new LocalWeeklyPanelCommand(4,[],[]))).Outcome is LocalWeeklyPanelResult {Status:"Rejected"});
        await Call(781,[1]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(782,[1,28,1,..name]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(783,[27,26,19,22,24]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await f.Seat(unselected);
        await Call(781,[1]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        await Call(782,[1,28,1,..name]);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        Check.True(f.Document("s9a1_adventure_weekly_columns")==saved);
    }
}
