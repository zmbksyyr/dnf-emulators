using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalAssetMove ClearedEquipMove(ushort slot=12)=>new(1,0,9,408030089,1,3,slot,0,0,uint.MaxValue,0,0);

    private static async Task ClearedEquipmentGates()
    {
        var f=await Seed("equipment-gates");var move=ClearedEquipMove();
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move));
        await Kill(f,402);await Kill(f,403);
        Check.True(f.Run.DungeonCleared);
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move));
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {SourceList=3,DestinationList=0}));
        Check.True(!LocalAssetsRules.CanMove(f.Account,f.Run)); // Other town-only callers stay closed.
        foreach(var invalid in new[]{f.Run with {DungeonCleared=false},f.Run with {Phase=LocalDungeonPhase.Loading},
            f.Run with {RunId=Guid.Empty},f.Run with {InCinematicLayer=true},f.Run with {InitializedRooms=[]},
            f.Run with {ClearedRooms=[]},f.Run with {DeadActors=[]},f.Run with {Room=null},f.Run with {Definition=null}})
            Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,invalid,move));
        var dead=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}};
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account with {Selected=dead,Characters=[dead]},f.Run,move));
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Run,move));
        var recovery=new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,f.Run.RunId);
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move,recovery));
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move,recovery with {SelectorOnly=true}));
        foreach(byte list in new byte[]{0,2,12,44,45})
        {
            Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {DestinationList=list}));
            if(list!=0)Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {SourceList=list}));
        }
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,LocalDungeonState.Empty,move));
    }

    private static async Task ClearedEquipmentTcp()
    {
        foreach(ushort slot in new ushort[]{12,21})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
            var f=await Seed("equipment-tcp-"+slot,owner:owner.Id,token:deadline.Token);
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss());await Execute(f,Play());
            var template=new LocalItemTemplate(408030089,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,
                9,64,slot,1,45,1,1,new string('A',64))
                {WornSlotIsNative=slot!=12,WeaponQualification=LocalWeaponQualification.None};
            await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,new(123,45))));
            var original=LocalItemRules.All(f.Assets).Single();string receipts=JsonSerializer.Serialize(f.Assets.Receipts);
            var executor=new LocalAssetsExecutor(f.Store,new FoundationExecutor());bootstrap.Fixture=f;bootstrap.Inner=executor;
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},
                RouteRegistry.Foundation(LocalAssetsModule.Routes([]),false),new MemorySink(),NullLogger.Instance,()=>owner);
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var registration=deadline.Token.Register(client.Dispose);
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var equip=ClearedEquipMove(slot);
            // Wrong slot and warehouse moves remain rejected after the real clear commits.
            foreach(var invalid in new[]{equip with {DestinationSlot=15},equip with {DestinationList=2,DestinationSlot=0}})
            {
                await LocalEntryTests.Send(client,19,MoveBody(invalid),1);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(client,1,19,1)).Body[0]);
                Check.Equal(f.Account.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            }
            await LocalEntryTests.Send(client,19,MoveBody(equip),2);await Accepted(2);
            var worn=owner.Snapshot.Get<LocalAssetsSnapshot>()!;long revision=worn.Revision;
            Check.True(LocalItemRules.Same(original with {Location=3,Slot=slot},LocalItemRules.All(worn).Single()));
            await LocalEntryTests.Send(client,19,MoveBody(equip),2);await Accepted(2);
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            var unequip=equip with {SourceList=3,SourceSlot=slot,DestinationList=0,DestinationSlot=9};
            string table=slot==12?"local_weapon_assets":"local_item_assets";
            Sql(f.Path,$"CREATE TRIGGER fail_equipment BEFORE UPDATE ON {table} BEGIN SELECT RAISE(ABORT,'equipment failure'); END;");
            await LocalEntryTests.Send(client,19,MoveBody(unequip),3);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(client,1,19,3)).Body[0]);
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            Check.True(LocalItemRules.SameAssets(worn,await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token)));
            Sql(f.Path,"DROP TRIGGER fail_equipment;");
            await LocalEntryTests.Send(client,19,MoveBody(unequip),4);await Accepted(4);
            Check.True(LocalItemRules.Same(original,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single()));
            await LocalEntryTests.Send(client,19,MoveBody(equip),5);await Accepted(5);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(receipts,JsonSerializer.Serialize(assets.Receipts));
            var proof=LocalDungeonSettlementRules.ReadEntry(account,assets,f.Run);
            _=LocalDungeonSettlementRules.ReadResult(assets,f.Run,proof);
            Check.Equal(f.Assets.Gold,assets.Gold);Check.Equal(f.Assets.Coin,assets.Coin);Check.Equal(f.Assets.Cera,assets.Cera);
            Check.Equal(f.Run,owner.Snapshot.Get<LocalDungeonState>());Check.Equal(f.Settlement!,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
            var cold=new SqliteStateStore(f.Path);var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,deadline.Token);
            Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(saved,deadline.Token)));
            using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),deadline.Token))
            {login.Commit();Check.Equal(original.InstanceId,login.Proposed.Characters.Single().Worn.Single().InstanceId);}
            var stale=await owner.SubmitAsync(new LocalAssetsMoveCommand(unequip),deadline.Token);
            Check.Equal(LocalAssetsStatus.LeaseLost,((LocalAssetsOutcome)stale.Outcome!).Result);
            async Task Accepted(ushort sequence)
            {
                Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(client,1,19,sequence)).Body[0]);
                await LocalEntryTests.ReadExpected(client,0,13,sequence);await LocalEntryTests.ReadExpected(client,0,14,sequence);
                LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,1);
                if(slot==12)LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,0);
            }
        }
        static byte[] MoveBody(LocalAssetMove move)=>new PacketWriter(28).U8(move.SourceList).U16(move.SourceSlot)
            .U32(move.SourceTemplate).U32(move.Count).U8(move.DestinationList).U16(move.DestinationSlot)
            .U32(move.DestinationTemplate).U32(move.DestinationStack).U32(move.ActorIndex).U8(move.State0).U8(move.State1).Bytes();
    }
}
