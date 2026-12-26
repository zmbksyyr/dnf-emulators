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
        Check.True(!f.Run.DungeonCleared && f.Run.ClearedRooms.IsEmpty && f.Run.DeadActors.IsEmpty);
        var unseal=new LocalMagicSealCommand(1,9,ushort.MaxValue);
        Check.True(LocalMagicSealRules.CanUnsealInDungeon(unseal,f.Account,f.Run,null));
        Check.True(!LocalMagicSealRules.CanUnsealInDungeon(unseal with {ScrollSlot=10},f.Account,f.Run,null));
        Check.True(!LocalMagicSealRules.CanUnsealInDungeon(new LocalMagicSealModifyCommand(1,9,0),f.Account,f.Run,null));
        // 神殿外围 C19：客户端将空格 44 放在前面，数量 0 表示两格整体交换。
        var drag=new LocalAssetMove(2,0,44,0,0,0,42,116030220,0,uint.MaxValue,0,0);
        // 实抓 N13 扩展 24 格；仅在独立夹具中还原容量，新角色的装备栏只到第 40 格。
        Sql(f.Path,"UPDATE local_entry_characters SET bag_expansion=24");
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,drag));
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run with {Phase=LocalDungeonPhase.Loading},drag));
        var gear=new LocalItemTemplate(116030220,LocalItemKind.Equipment,9,64,21,1,45,1,1,new string('A',64))
            {WornSlotIsNative=true,WeaponQualification=LocalWeaponQualification.None};
        await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(gear,1,new(123,45)),new LocalAssetGrant(gear,1,new(456,44))));
        var first=LocalItemRules.All(f.Assets).Single(x=>x.Slot==9);
        var second=LocalItemRules.All(f.Assets).Single(x=>x.Slot==10);
        await SaveAssets(f,LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,drag with {Sequence=1,SourceSlot=42,DestinationSlot=9}).Next);
        await SaveAssets(f,LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,drag).Next);
        Check.True(LocalItemRules.Same(first with {Slot=44},LocalItemRules.All(f.Assets).Single(x=>x.Slot==44)));
        var swap=drag with {Sequence=3,SourceTemplate=gear.TemplateId,DestinationSlot=10};
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,swap));
        var bag=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,swap).Next;
        Check.True(LocalItemRules.Same(first with {Slot=10},LocalItemRules.All(bag).Single(x=>x.Slot==10)));
        Check.True(LocalItemRules.Same(second with {Slot=44},LocalItemRules.All(bag).Single(x=>x.Slot==44)));
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move));
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {SourceList=3,DestinationList=0}));
        await Kill(f,402);await Kill(f,403);
        Check.True(f.Run.DungeonCleared);
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move));
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {SourceList=3,DestinationList=0}));
        Check.True(!LocalAssetsRules.CanMove(f.Account,f.Run)); // Other town-only callers stay closed.
        foreach(var active in new[]{f.Run with {DungeonCleared=false},f.Run with {ClearedRooms=[]},f.Run with {DeadActors=[]}})
            Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,active,move));
        foreach(var invalid in new[]{f.Run with {Phase=LocalDungeonPhase.Loading},
            f.Run with {RunId=Guid.Empty},f.Run with {InCinematicLayer=true},f.Run with {InitializedRooms=[]},
            f.Run with {Death=new(0,0,0,1,"test")},f.Run with {Room=f.Run.Room! with {MapId=999}},
            f.Run with {Room=null},f.Run with {Definition=null}})
        {
            Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,invalid,move));
            Check.True(!LocalMagicSealRules.CanUnsealInDungeon(unseal,f.Account,invalid,null));
        }
        var dead=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}};
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account with {Selected=dead,Characters=[dead]},f.Run,move));
        var uninitialized=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {Initialized=false}};
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account with {Selected=uninitialized,Characters=[uninitialized]},f.Run,move));
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Run,move));
        var recovery=new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,f.Run.RunId);
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move,recovery));
        Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move,recovery with {SelectorOnly=true}));
        foreach(byte list in new byte[]{2,12,44,45})
        {
            Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {DestinationList=list}));
            Check.True(!LocalAssetsRules.CanMoveEquipment(f.Account,f.Run,move with {SourceList=list}));
        }
        Check.True(LocalAssetsRules.CanMoveEquipment(f.Account,LocalDungeonState.Empty,move));
        // New-character starter auto-equip arrives before the client reports the town ready.
        var loading=f.Account with {Phase=LocalEntryPhase.TownLoading};
        Check.True(LocalAssetsRules.CanMoveEquipment(loading,LocalDungeonState.Empty,move));
        Check.True(LocalAssetsRules.CanMoveEquipment(loading,null,move with {SourceList=3,DestinationList=0}));
        Check.True(!LocalAssetsRules.CanMoveEquipment(loading,LocalDungeonState.Empty,move with {DestinationList=2}));
        Check.True(!LocalAssetsRules.CanMoveEquipment(loading,LocalDungeonState.Empty,move,recovery));
        Check.True(LocalAssetsRules.CanMoveEquipment(loading,LocalDungeonState.Empty,move,recovery with {Epoch=recovery.Epoch+1}));
        Check.True(!LocalAssetsRules.CanMove(loading,null));
    }

    private static async Task ClearedEquipmentTcp()
    {
        foreach(bool cleared in new[]{false,true})
        foreach(ushort slot in new ushort[]{12,21})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
            var f=await Seed("equipment-tcp-"+slot+"-"+cleared,owner:owner.Id,token:deadline.Token);
            if(cleared){await Kill(f,402);await Kill(f,403);await Execute(f,Boss());await Execute(f,Play());}
            else Check.True(!f.Run.DungeonCleared && !LocalDungeonCombatRules.RoomCleared(f.Run,f.Run.Room!));
            var template=new LocalItemTemplate(408030089,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,
                9,64,slot,1,45,1,1,new string('A',64))
                {WornSlotIsNative=slot!=12,WeaponQualification=LocalWeaponQualification.None};
            await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,new(123,45)),new LocalAssetGrant(template,1,new(456,44))));
            var original=LocalItemRules.All(f.Assets).Single(row=>row.Slot==9);
            var replacement=LocalItemRules.All(f.Assets).Single(row=>row.Slot==10);string receipts=JsonSerializer.Serialize(f.Assets.Receipts);
            var executor=new LocalAssetsExecutor(f.Store,new FoundationExecutor());bootstrap.Fixture=f;bootstrap.Inner=executor;
            await owner.SubmitAsync(cleared?(SessionCommand)new SyntheticRetryBootstrapCommand():new SyntheticBootstrapCommand(),deadline.Token);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},
                RouteRegistry.Foundation(LocalAssetsModule.Routes([]),false),new MemorySink(),NullLogger.Instance,()=>owner);
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var registration=deadline.Token.Register(client.Dispose);
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var equip=ClearedEquipMove(slot);
            // Wrong worn slots and warehouse moves stay rejected in both scenes.
            foreach(var invalid in new[]{equip with {DestinationSlot=15},equip with {DestinationList=2,DestinationSlot=0}})
            {
                await LocalEntryTests.Send(client,19,MoveBody(invalid),1);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(client,1,19,1)).Body[0]);
                Check.Equal(f.Account.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            }
            await LocalEntryTests.Send(client,19,MoveBody(equip),2);await Accepted(2);
            var worn=owner.Snapshot.Get<LocalAssetsSnapshot>()!;long revision=worn.Revision;
            Check.True(LocalItemRules.Same(original with {Location=3,Slot=slot},LocalItemRules.All(worn).Single(row=>row.InstanceId==original.InstanceId)));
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
            Check.True(LocalItemRules.Same(original,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(row=>row.InstanceId==original.InstanceId)));
            await LocalEntryTests.Send(client,19,MoveBody(equip),5);await Accepted(5);
            // A second UID of the same template replaces an occupied worn slot.
            var swap=equip with {SourceSlot=10,DestinationTemplate=template.TemplateId};
            await LocalEntryTests.Send(client,19,MoveBody(swap),6);await Accepted(6);
            var swapped=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(LocalItemRules.Same(replacement with {Location=3,Slot=slot},LocalItemRules.All(swapped).Single(row=>row.InstanceId==replacement.InstanceId)));
            Check.True(LocalItemRules.Same(original with {Slot=10},LocalItemRules.All(swapped).Single(row=>row.InstanceId==original.InstanceId)));
            await LocalEntryTests.Send(client,19,MoveBody(swap),6);await Accepted(6);
            Check.Equal(swapped.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(receipts,JsonSerializer.Serialize(assets.Receipts));
            if(cleared)
            {
                var proof=LocalDungeonSettlementRules.ReadEntry(account,assets,f.Run);
                _=LocalDungeonSettlementRules.ReadResult(assets,f.Run,proof);
            }
            Check.Equal(f.Assets.Gold,assets.Gold);Check.Equal(f.Assets.Coin,assets.Coin);Check.Equal(f.Assets.Cera,assets.Cera);
            Check.Equal(f.Run,owner.Snapshot.Get<LocalDungeonState>());Check.True(Equals(f.Settlement,owner.Snapshot.Get<LocalDungeonSettlementState>()));
            var cold=new SqliteStateStore(f.Path);var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,deadline.Token);
            Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(saved,deadline.Token)));
            using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),deadline.Token))
            {login.Commit();Check.Equal(replacement.InstanceId,login.Proposed.Characters.Single().Worn.Single().InstanceId);}
            var stale=await owner.SubmitAsync(new LocalAssetsMoveCommand(unequip),deadline.Token);
            Check.Equal(LocalAssetsStatus.LeaseLost,((LocalAssetsOutcome)stale.Outcome!).Result);
            async Task Accepted(ushort sequence)
            {
                Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(client,1,19,sequence)).Body[0]);
                await LocalEntryTests.ReadExpected(client,0,13,sequence);await LocalEntryTests.ReadExpected(client,0,14,sequence);
                Check.Equal(f.Run,owner.Snapshot.Get<LocalDungeonState>()!);
            }
        }
        static byte[] MoveBody(LocalAssetMove move)=>new PacketWriter(28).U8(move.SourceList).U16(move.SourceSlot)
            .U32(move.SourceTemplate).U32(move.Count).U8(move.DestinationList).U16(move.DestinationSlot)
            .U32(move.DestinationTemplate).U32(move.DestinationStack).U32(move.ActorIndex).U8(move.State0).U8(move.State1).Bytes();
    }
}
