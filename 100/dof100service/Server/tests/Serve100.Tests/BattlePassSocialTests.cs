using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BattlePassSocialTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass social exact mode auxiliary and opaque prefix boundaries",Wire);
        yield return("Battle Pass empty social restores native state before rejection and checks owner town season",Route);
    }
    private static byte[] Body(byte mode,byte auxiliary=0)
    {
        var body=Enumerable.Repeat((byte)0xA5,15).ToArray();body[13]=mode;body[14]=auxiliary;return body;
    }
    private static Task Wire()
    {
        foreach(var (mode,aux) in new (byte,byte)[]{(0,0),(1,0),(1,1),(1,2),(2,0)})
            Check.Equal((mode,aux),LocalBattlePassPackets.ReadSocial(Body(mode,aux)));
        foreach(var bad in new[]{Body(0,1),Body(1,3),Body(2,1),Body(3),Body(2)[..14],Body(2).Append((byte)0).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadSocial(bad));
        Check.Bytes(new byte[8],LocalBattlePassPackets.EmptySocial());
        Check.Bytes([1,20,0,0,0,1,0,1],LocalBattlePassPackets.Social(true,20,5));
        var social=new LocalBattlePassSocial("test",1);
        Check.Equal(50,social.Action(0,0).Experience);
        social=social.Action(0,0).Next;
        Check.Equal(0,social.Action(0,0).Experience);
        for(byte tier=0;tier<=2;tier++)
        {
            social=social with {Received=(5<<tier)-1};
            Check.Equal(0,social.Action(1,tier).Experience);
            social=social with {Received=5<<tier};
            Check.Equal(100+50*tier,social.Action(1,tier).Experience);
            social=social.Action(1,tier).Next;
            Check.Equal(0,social.Action(1,tier).Experience);
        }
        Check.Equal(new LocalBattlePassSocial("test",2),social.Current("test",2));
        return Task.CompletedTask;
    }
    private sealed class Items:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record FixtureOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"fixture";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public LocalBattlePassDefinition Definition {get;set;}=null!;
        public int SocialReads {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Set set)return ValueTask.FromResult(new CommandEffect("fixture",new FixtureOutcome(set.Account,set.Assets)));
            if(command is LocalBattlePassSocialReadCommand)SocialReads++;
            return new LocalBattlePassExecutor(Fixture.Store,Definition,new Items(),new FoundationExecutor()).ExecuteAsync(command,context,token);
        }
    }
    private static WirePacket Packet(byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1772,7,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task Route()
    {
        var bootstrap=new Bootstrap();await using var session=new GameSession(8,bootstrap);
        var f=await QuestCinematicTests.Fixture.Create("battlepass-social",session.Id);bootstrap.Fixture=f;
        var definition=new LocalBattlePassDefinition(new string('A',64),1,2,3,
            ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,Enumerable.Repeat(1000,100).ToImmutableArray())
            {Schedule=new(1,int.MaxValue)};
        bootstrap.Definition=definition;
        var handler=LocalBattlePassModule.Routes([],()=>bootstrap.Definition).Single(r=>r.Key.Opcode==1772).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);

        // A session without its published account must not receive social state.
        await LeaseRejected(Body(2));
        await session.SubmitAsync(new Set(f.Account,f.Assets));
        string facts=f.Facts();var premium=f.Account.Premium;long revision=f.Assets.Revision;
        await handler.HandleAsync(Packet(Body(2)),context,default);
        Check.Equal(2,frames.Count);State(frames[0]);Ack(frames[1],true);frames.Clear();
        foreach(var (mode,aux) in new (byte,byte)[]{(0,0),(1,0),(1,1),(1,2),(0,0)})
        {
            var result=await handler.HandleAsync(Packet(Body(mode,aux)),context,default);
            Check.Equal("LocalBattlePassSocialRejected",result.Outcome);Check.Equal(3,frames.Count);
            State(frames[0]);Ack(frames[1],false);Check.Equal((ushort)488,frames[2].Opcode);
            Check.Bytes(LocalServerNoticePackets.SystemLine(mode==0?"探险记 · 当前没有可助力的冒险团好友。"
                :$"探险记 · 今日助力 0/{new[]{5,10,20}[aux]}，还需通关 {new[]{5,10,20}[aux]} 次推荐地下城，单人也能完成。"),frames[2].Body);
            frames.Clear();
        }
        int reads=bootstrap.SocialReads;
        foreach(var invalid in new[]{Body(0,1),Body(1,3),Body(2)[..14]})
        {
            await handler.HandleAsync(Packet(invalid),context,default);
            Check.Equal(1,frames.Count);Ack(frames[0],false);frames.Clear();
        }
        Check.Equal(reads,bootstrap.SocialReads);

        foreach(var phase in new[]{LocalEntryPhase.Authenticated,LocalEntryPhase.CharacterList,LocalEntryPhase.Selected,LocalEntryPhase.TownLoading})
        {
            await session.SubmitAsync(new Set(f.Account with {Phase=phase},f.Assets));
            await Rejected(Body(2));await Rejected(Body(0));
        }
        await session.SubmitAsync(new Set(f.Account,f.Assets));
        foreach(var schedule in new[]{LocalBattlePassSchedule.Disabled,new LocalBattlePassSchedule(1,2),
            new LocalBattlePassSchedule(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds(),DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds())})
        {
            bootstrap.Definition=definition with {Schedule=schedule};
            await Rejected(Body(2));await Rejected(Body(1));
        }
        bootstrap.Definition=definition;
        Check.Equal(facts,f.Facts());var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(revision,saved.Revision);Check.Equal(premium,saved.Premium);

        // The original session still holds its old snapshot after persistent takeover.
        await f.Reconnect(Guid.NewGuid());
        await LeaseRejected(Body(2));await LeaseRejected(Body(0));

        async Task Rejected(byte[] body)
        {
            await handler.HandleAsync(Packet(body),context,default);
            Check.Equal(1,frames.Count);Ack(frames[0],false);frames.Clear();
        }
        async Task LeaseRejected(byte[] body)
        {
            bool rejected=false;
            try{await handler.HandleAsync(Packet(body),context,default);}catch(ProtocolException){rejected=true;}
            Check.True(rejected);Check.Equal(0,frames.Count);
        }
        static void State(WirePacket frame)
        {Check.Equal((ushort)1863,frame.Opcode);Check.Equal((byte)0,frame.Class);Check.Bytes(new byte[8],frame.Body);}
        static void Ack(WirePacket frame,bool success)
        {Check.Equal((ushort)1772,frame.Opcode);Check.Equal((byte)1,frame.Class);Check.Bytes(success?new byte[]{1}:new byte[]{0,0,0},frame.Body);}
    }
}
