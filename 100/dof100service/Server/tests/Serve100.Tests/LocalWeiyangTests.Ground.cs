using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalWeiyangTests
{
    private static async Task Ground(GameSession session,SqliteStateStore store,RouteContext context,List<WirePacket> frames,Func<string,object?> sql)
    {
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var run=session.Snapshot.Get<LocalDungeonState>()!;
        var definition=run.Definition!;
        var table=definition.WeiyangDrops??throw new InvalidDataException("Missing Weiyang floor-one table");
        Check.True(!definition.AllowsOrdinaryMonsterDrops&&table.Ticket.Item==490015175&&table.Data.Floors.Length==18);
        var room=definition.Rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY);
        var cell=(room.X,room.Y);
        run=run with {Phase=LocalDungeonPhase.Ready,Room=room,Visited=run.Visited.Add(cell),InitializedRooms=run.InitializedRooms.Add(cell)};
        // Exercise both destinations in one admitted run without forcing the live roll.
        run=Enumerable.Range(402,4096).Select(first=>run with {ActorFirst=(ushort)first})
            .First(candidate=>table.Roll(candidate,room,LocalDungeonNavigation.ActorBase(candidate),room.Monsters.Single(),assets) is {Length:2} pair&&pair[0].Weiyang!.List==47&&pair[1].Weiyang!.List==48);
        var retried=(table with {Ticket=table.Ticket with {Kind=LocalWeiyangTicketKind.Broken}})
            .Roll(run,room,LocalDungeonNavigation.ActorBase(run),room.Monsters.Single(),assets);
        Check.True(retried is [{Weiyang.List:47}],"A returned compass must not drop another compass");
        await session.SubmitAsync(new Seed(account,assets,run));
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var death=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),account.Selected!.Id);
        var command=new LocalDungeonDeathCommand(actor,account.Selected.Id,death.ToImmutableArray());
        var killed=(LocalDungeonCombatOutcome)(await session.SubmitAsync(command)).Outcome!;
        Check.True(killed is {Result:LocalDungeonCombatStatus.Accepted,Run.DungeonCleared:true,Drops.Length:2},killed.Reason??"No ground drops");
        var again=(LocalDungeonCombatOutcome)(await session.SubmitAsync(command)).Outcome!;
        Check.True(again.Result==LocalDungeonCombatStatus.Replay&&again.Drops.SequenceEqual(killed.Drops));
        LocalDungeonDropPackets.DeathNotice(actor,killed.Drops.Select(LocalDungeonDropsModule.Wire).ToArray(),account.Selected.Id);
        var handler=LocalDungeonDropsModule.Routes([]).Single().Value;
        foreach(var drop in killed.Drops)
        {
            var item=drop.Reward.Weiyang!;
            var pickup=Convert.FromHexString("00000400000294037C016B427D037101005BE900");
            BinaryPrimitives.WriteUInt32LittleEndian(pickup,drop.ObjectKey);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,20,pickup),
                TransportKind.Game,PacketDirection.ClientToServer);
            sql("CREATE TRIGGER no_weiyang_ground BEFORE INSERT ON native_weiyang_instance BEGIN SELECT RAISE(ABORT,'rollback'); END");
            await handler.HandleAsync(request,context,default);
            sql("DROP TRIGGER no_weiyang_ground");
            Check.True(session.Snapshot.Get<LocalDungeonState>()!.GroundDrops.ContainsKey(drop.ObjectKey));
            frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{43,39,13,14}));
            var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var saved=await store.ReadWeiyangRowsAsync(current,true,default);
            var row=saved.Rows.Single(r=>r.List==item.List);
            Check.True(row.Valid&&row.Template==item.Template&&BinaryPrimitives.ReadUInt64LittleEndian(row.Core.AsSpan()[128..])==(item.Options|item.Values<<32));
            Check.Equal(row.Slot,BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(16)));
            Check.Bytes(LocalWeiyangCraftPackets.Delta(item.List,[row.Core.ToArray()]),frames[3].Body);
            frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{43,13}));
            Check.Equal(saved.Assets!.Revision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
    }
}
