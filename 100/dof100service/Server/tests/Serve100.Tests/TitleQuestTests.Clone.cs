using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static partial class TitleQuestTests
{
    private static async Task CloneTitle()
    {
        Check.Equal(0u,LocalTitleQuestPackets.ReadClone([0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalTitleQuestPackets.ReadClone([1,2,3]));
        Check.Throws<ProtocolException>(()=>LocalTitleQuestPackets.ReadClone([1,0,0,0,0]));
        var executor=new Executor();
        await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("clone-title",session.Id);
        ImmutableArray<LocalTitleRule> rules=[
            new(6533,1,1,26649,1,1,"level up",[20],false),
            new(6534,1,2,26650,1,1,"level up",[50],false),
            new(6535,1,3,26651,1,1,"level up",[20],false)];
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>rules);
        var blob=new byte[85];
        LocalTitleQuestPackets.Entry(3,26652).CopyTo(blob,0);
        f.Sql("CREATE TABLE character_titlebook(character_id INTEGER PRIMARY KEY,general BLOB,specific BLOB,pvp BLOB,despair BLOB,event BLOB);"
            +$"INSERT INTO character_titlebook(character_id,specific) VALUES({f.Account.Selected!.Id},X'{Convert.ToHexString(blob)}')");
        var path=LocalTitleBookPackets.DatabasePath;
        var native=NativeGameCodec.Enabled;
        try
        {
            LocalTitleBookPackets.DatabasePath=f.File;
            var handler=LocalNativeGapModule.Routes([],f.Store,new LocalTitleQuestModule(()=>rules))
                .Single(r=>r.Key.Opcode==560).Value;
            foreach(uint requested in new uint[]{26655,26658,0})
            {
                byte[] body=new PacketWriter().U32(requested).Bytes();
                Check.Equal(requested,LocalTitleQuestPackets.ReadClone(NativePaddedRequestTests.Selected(560,[..body,0,0,0,0],body).Body));
                byte[] wire=[..body,..new byte[12]];
                Check.Equal(requested,LocalTitleQuestPackets.ReadClone(NativePaddedRequestTests.Selected(560,wire,wire).Body));
                wire[^1]=1;
                Check.Throws<ProtocolException>(()=>LocalTitleQuestPackets.ReadClone(wire));
            }
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Call(uint item,bool success,bool changed=false)
            {
                frames.Clear();
                var body=new PacketWriter().U32(item).Bytes();
                if(NativeGameCodec.Enabled)body=[..body,..new byte[12]];
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,560,19,false,body,[]),context,default);
                var reply=frames[^1];
                Check.True(reply is {Class:1,Opcode:560});
                Check.Bytes(success?new PacketWriter().U8(1).U32(item).Bytes():[0,2,0],reply.Body);
                f.Sync(session);
                Check.Equal(changed&&NativeGameCodec.Enabled?2:1,frames.Count);
                if(frames.Count==2)
                {
                    Check.True(frames[0] is {Class:0,Opcode:2,Sequence:19});
                    var view=LocalEntryModule.View(f.Account.Selected!);
                    Check.Equal(item,view.CloneTitle);
                    Check.Bytes(LocalActorProjection.Mode1(context,view),frames[0].Body);
                }
            }
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,Battle(f.Account)));
            await Call(26649,false);
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
            var before=f.Facts();
            await Call(26650,false);await Call(26651,false);await Call(uint.MaxValue,false);await Call(9999,false);
            Check.Equal(before,f.Facts());
            f.Sql("CREATE TRIGGER abort_clone BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
            await Call(26649,false);Check.Equal(before,f.Facts());
            f.Sql("DROP TRIGGER abort_clone");
            await Call(26652,true,true);Check.Equal(26652u,LocalEntryModule.View(f.Account.Selected!).CloneTitle);
            NativeGameCodec.Enabled=true;
            await Call(26649,true,true);
            var selected=f.Facts();
            await Call(26649,true);Check.Equal(selected,f.Facts());
            var initial=f.Assets;
            await f.Reconnect(session.Id);
            var original=LocalItemRules.All(initial);
            var restored=LocalItemRules.All(f.Assets);
            Check.True(original.Length==restored.Length&&original.All(x=>restored.Any(y=>LocalItemRules.Same(x,y))));
            var hero=f.Account.Selected!;
            Check.Equal(26649u,LocalEntryModule.View(hero).CloneTitle);
            Check.True(hero.Gameplay.StoredTitles.IsEmpty&&hero.Gameplay.TitleQuestRemaining==null);
            var view=LocalEntryModule.View(hero) with {SocketedRunes=[123456u]};
            foreach(bool full in new[]{true,false})
            {
                byte[] Project(LocalCharacterView c)=>full?LocalEntryPackets.Mode1(c,true):LocalEntryPackets.Mode3(c);
                var packet=Project(view);
                var expected=Project(view with {CloneTitle=0});
                int offset=Enumerable.Range(0,packet.Length).First(i=>packet[i]!=expected[i]);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(offset),26649);
                Check.Bytes(expected,packet);
                Check.Equal((byte)1,packet[offset+4]);
                Check.Equal(123456u,BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(offset+5)));
            }
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
            await Call(0,true,true);
            await Call(0,true);
            await f.Reconnect(Guid.NewGuid());
            Check.True(f.Account.Selected!.Gameplay.CloneTitle==null);
        }
        finally
        {
            NativeGameCodec.Enabled=native;
            LocalTitleBookPackets.DatabasePath=path;
        }
    }
}
