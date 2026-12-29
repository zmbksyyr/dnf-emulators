using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private const uint ProtectionTemplate=101040375;
    private static readonly string ProtectionHash=new('B',64);
    private static LocalItemTemplate ProtectionItemTemplate()=>new(ProtectionTemplate,LocalItemKind.Equipment,9,64,19,1,45,1,1,ProtectionHash)
        {WornSlotIsNative=true};

    private static LocalItemAsset ProtectionItem(ushort slot,uint quality,Guid? instance=null,LocalItemKind kind=LocalItemKind.Equipment)
    {
        var template=kind==LocalItemKind.Stackable
            ?new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,ProtectionHash)
            :ProtectionItemTemplate();
        var raw=new byte[119];
        var attributes=kind==LocalItemKind.Stackable
            ?new LocalItemAttributes(quality,0,Locked:false)
            :new LocalItemAttributes(quality,45,Locked:false);
        return new(instance??Guid.NewGuid(),template,1,0,slot,attributes,ImmutableArray.Create(raw),[]);
    }

    private sealed class ProtectionFixture : IAsyncDisposable
    {
        public required string Path;public required SqliteStateStore Store;public required GameSession Session;
        public required Guid Primary;public required Guid Secondary;public required Guid Tertiary;
        public List<WirePacket> Sent {get;}=[];public List<string> Records {get;}=[];
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        public RouteContext Context=>new(Session,Send,Record){ChannelId=19};
        public async ValueTask Send(byte[] frame,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));
            await Task.CompletedTask;
        }
        public ValueTask Record(string name,string? detail)
        {
            Records.Add(name);return ValueTask.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
        }
    }

    private sealed record ProtectionRunCommand(LocalDungeonState Run):SessionCommand;
    private sealed record ProtectionRunOutcome(LocalDungeonState Run):IModuleOutcome
    {
        public string Status=>"ProtectionRun";
        public ImmutableArray<IModuleState> StateChanges=>[Run];
    }
    private sealed class ProtectionRunExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ProtectionRunCommand enter
                ?ValueTask.FromResult(new CommandEffect("ProtectionRun",new ProtectionRunOutcome(enter.Run)))
                :inner.ExecuteAsync(command,context,token);
    }

    private static async Task<ProtectionFixture> NewProtectionFixture(string name,bool identical=false)
    {
        var source=await LocalGmGameTests.New("b17-"+name);
        var primary=ProtectionItem(19,0x1234,Guid.Empty);
        var secondary=ProtectionItem(21,identical?0x1234u:0x2345u,Guid.Empty);
        var tertiary=ProtectionItem(25,0x3456,Guid.Empty);
        var stack=ProtectionItem(66,1,Guid.Empty,LocalItemKind.Stackable) with {Count=3};
        var loose=ProtectionItem(68,1,Guid.Empty,LocalItemKind.Stackable);
        await source.Save(source.Account.Selected!,source.Assets with {Items=[..source.Assets.Items,primary,secondary,tertiary,stack,loose]});
        primary=source.Assets.Items.Single(row=>row.Slot==19);
        secondary=source.Assets.Items.Single(row=>row.Slot==21);
        tertiary=source.Assets.Items.Single(row=>row.Slot==25);
        string path=System.IO.Path.Combine(Program.Work,"b17-protection-"+name+"-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var session=new GameSession(8,new LocalAssetsExecutor(store,
            new ProtectionRunExecutor(new LocalEntryExecutor(store,new CommerceIntegrationTests.Characters()))));
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new LocalTownSyncCommand());
        return new(){Path=path,Store=store,Session=session,Primary=primary.InstanceId,Secondary=secondary.InstanceId,Tertiary=tertiary.InstanceId};
    }

    private static IFrameHandler ProtectionRoute(HttpCommand command)
    {
        return LocalAssetsModule.Routes([]).Single(route=>route.Key==new RouteKey(TransportKind.Game,
            PacketDirection.ClientToServer,1,(ushort)command)).Value;
    }
    private static WirePacket ProtectionPacket(ushort opcode,byte[] body,ushort sequence=1)
        =>new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,sequence,false,body,[]);
    private static async Task SendProtection(ProtectionFixture fixture,HttpCommand command,byte[] body,ushort sequence)
    {
        fixture.Sent.Clear();
        _=await ProtectionRoute(command).HandleAsync(ProtectionPacket((ushort)command,body,sequence),fixture.Context,default);
    }
    private enum HttpCommand:ushort { Sort=20,EquipmentLock=267,EquipmentUnlock=268,PositionLock=705, PositionUnlock=706 }

    private static object? ProtectionSql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=path,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();using var command=db.CreateCommand();command.CommandText=text;return command.ExecuteScalar();
    }

    private static Task ItemProtectionWire()
    {
        // Hand-authored captured body: C1/267@274 and C1/705@290 share this shape.
        byte[] request=Convert.FromHexString("0013000000000000");
        var parsed=LocalItemProtectionPackets.Read(request);
        Check.Equal((byte)0,parsed.List);Check.Equal((ushort)19,parsed.Slot);
        Check.True(LocalItemProtectionPackets.TryRead(request,out _));
        byte[] unlock=Convert.FromHexString("00110000000000000000000000000000");
        Check.Equal(new LocalItemProtectionRequest(0,17),LocalItemProtectionPackets.ReadUnlock(unlock));
        Check.True(!LocalItemProtectionPackets.TryRead(unlock,out _));
        foreach(var bad in new[]{request,unlock[..15],[..unlock,0],Convert.FromHexString("00110000000000000000000000000001")})
            Check.True(!LocalItemProtectionPackets.TryRead(bad,out _,unlockOnly:true));
        foreach(var bad in new[]{request[..7],[..request,0],Convert.FromHexString("0013000100000000"),
            Convert.FromHexString("0013000000000001")})
            Check.Throws<ProtocolException>(()=>LocalItemProtectionPackets.Read(bad));
        Check.Bytes(Convert.FromHexString("0100130000000000"),LocalItemProtectionPackets.Accepted(0,19));
        Check.Bytes(Convert.FromHexString("0100001300010000"),LocalItemProtectionPackets.EquipmentLocked(0,19));
        Check.Bytes(Convert.FromHexString("0100130000000000"),LocalItemProtectionPackets.Unlocked(0,19,0));
        Check.Bytes(Convert.FromHexString("0100001300000000"),LocalItemProtectionPackets.States([new(0,19,0)]));
        return Task.CompletedTask;
    }

    private static async Task ItemProtectionHandlersAndStorage()
    {
        var fixture=await NewProtectionFixture("handlers");
        await using(fixture)
        {
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(0L,(long)ProtectionSql(fixture.Path,
                "SELECT count(*) FROM native_item_protection")!);
            byte[] target=Convert.FromHexString("0013000000000000");
            // Empty slot, non-equipment target, non-list0 and malformed payload never acknowledge or write.
            foreach(var (command,body) in new (HttpCommand,byte[])[]
            {
                (HttpCommand.EquipmentLock,Convert.FromHexString("0014000000000000")),
                (HttpCommand.EquipmentLock,Convert.FromHexString("0042000000000000")),
                (HttpCommand.EquipmentLock,Convert.FromHexString("0113000000000000")),
                (HttpCommand.PositionLock,Convert.FromHexString("0014000000000000")),
                (HttpCommand.PositionLock,Convert.FromHexString("0013000000000000")[..7])
            })
            {
                await SendProtection(fixture,command,body,10);
                Check.Equal(0,fixture.Sent.Count);Check.Equal(before.Revision,fixture.Account.Selected!.Revision);
                Check.Equal(0L,(long)ProtectionSql(fixture.Path,"SELECT count(*) FROM native_item_protection")!);
            }
            // Yellow equipment lock: exact ACK267 and S0/251 captured bodies, no extra frame.
            await SendProtection(fixture,HttpCommand.EquipmentLock,target,274);
            Check.Equal(2,fixture.Sent.Count);
            Check.Equal((byte)1,fixture.Sent[0].Class);Check.Equal((ushort)267,fixture.Sent[0].Opcode);
            Check.Equal((ushort)274,fixture.Sent[0].Sequence);Check.Bytes(Convert.FromHexString("0100130000000000"),fixture.Sent[0].Body);
            Check.Equal((byte)0,fixture.Sent[1].Class);Check.Equal((ushort)251,fixture.Sent[1].Opcode);
            Check.Equal((ushort)274,fixture.Sent[1].Sequence);Check.Bytes(Convert.FromHexString("0100001300010000"),fixture.Sent[1].Body);
            Check.Equal(before.Revision+1,fixture.Assets.Revision);
            Check.True(fixture.Assets.Items.Single(row=>row.InstanceId==fixture.Primary).Attributes is
                {Locked:true,NativeLockOverlay:true,NativeSortLocked:false});
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT state FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT sort_lock FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT unlock_at FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal(ProtectionTemplate,checked((uint)(long)ProtectionSql(fixture.Path,
                "SELECT template FROM native_item_protection WHERE list=0 AND slot=19")!));
            Check.Equal(fixture.Primary.ToString("N"),(string)ProtectionSql(fixture.Path,
                "SELECT instance FROM native_item_protection WHERE list=0 AND slot=19")!);
            Check.Equal((long)ProtectionSql(fixture.Path,
                "SELECT native_id FROM s9a1_roster WHERE local_id=(SELECT id FROM s9a1_local_entry_characters LIMIT 1)")!,
                (long)ProtectionSql(fixture.Path,
                "SELECT character_id FROM native_item_protection WHERE list=0 AND slot=19")!);
            // Blue position lock on the same row: ACK705 only, state preserved and sort_lock set.
            await SendProtection(fixture,HttpCommand.PositionLock,target,290);
            Check.Equal(1,fixture.Sent.Count);
            Check.Equal((byte)1,fixture.Sent[0].Class);Check.Equal((ushort)705,fixture.Sent[0].Opcode);
            Check.Equal((ushort)290,fixture.Sent[0].Sequence);Check.Bytes(Convert.FromHexString("0100130000000000"),fixture.Sent[0].Body);
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT state FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT sort_lock FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT unlock_at FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.True(fixture.Assets.Items.Single(row=>row.InstanceId==fixture.Primary).Attributes is
                {Locked:true,NativeLockOverlay:true,NativeSortLocked:true});
            // A blue-only set creates a state0/sort_lock1 row, preserving the item's local attributes.
            await SendProtection(fixture,HttpCommand.PositionLock,Convert.FromHexString("0015000000000000"),291);
            Check.Equal(1,fixture.Sent.Count);Check.Bytes(Convert.FromHexString("0100150000000000"),fixture.Sent[0].Body);
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT state FROM native_item_protection WHERE list=0 AND slot=21"));
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT sort_lock FROM native_item_protection WHERE list=0 AND slot=21"));
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT count(*) FROM s9a1_local_item_assets WHERE json_extract(attributes_json,'$.Locked')<>0"));
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT count(*) FROM native_item_growth WHERE cargo_locked<>0"));
            var afterLocks=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal((long)afterLocks.Revision,(long)fixture.Assets.Revision);
            Check.True(afterLocks.Items.Single(row=>row.InstanceId==fixture.Primary).Attributes is
                {Locked:true,NativeLockOverlay:true,NativeSortLocked:true});
            Check.True(afterLocks.Items.Single(row=>row.InstanceId==fixture.Secondary).Attributes is
                {Locked:false,NativeSortLocked:true});
            // The client repeats C267 on a locked item to unlock it. This local
            // server answers with S1/268 zero seconds and N251 state 0 immediately.
            await SendProtection(fixture,HttpCommand.EquipmentLock,target,300);
            Check.Equal(2,fixture.Sent.Count);
            Check.Equal((byte)1,fixture.Sent[0].Class);Check.Equal((ushort)268,fixture.Sent[0].Opcode);
            Check.Bytes(Convert.FromHexString("0100130000000000"),fixture.Sent[0].Body);
            Check.Equal((ushort)251,fixture.Sent[1].Opcode);
            Check.Bytes(Convert.FromHexString("0100001300000000"),fixture.Sent[1].Body);
            Check.Equal((long)0,ProtectionSql(fixture.Path,
                "SELECT state FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT sort_lock FROM native_item_protection WHERE list=0 AND slot=19"));
            Check.True(fixture.Assets.Items.Single(row=>row.InstanceId==fixture.Primary).Attributes is
                {Locked:false,NativeLockOverlay:false,NativeSortLocked:true});
            // A subsequent C267 locks it again; repeated C705 remains a rejected set.
            await SendProtection(fixture,HttpCommand.EquipmentLock,target,301);
            Check.Equal(2,fixture.Sent.Count);Check.Equal((ushort)267,fixture.Sent[0].Opcode);
            Check.Equal((long)1,ProtectionSql(fixture.Path,
                "SELECT state FROM native_item_protection WHERE list=0 AND slot=19"));
            long lockedRevision=fixture.Assets.Revision;
            await SendProtection(fixture,HttpCommand.PositionLock,target,302);
            Check.Equal(0,fixture.Sent.Count);Check.Equal(lockedRevision,fixture.Assets.Revision);
            // The full bag rebuild must restore both blue pins, including the blue-only item.
            await SendProtection(fixture,HttpCommand.Sort,Convert.FromHexString("06000000100018012000"),303);
            Check.True(fixture.Sent.Select(p=>(p.Class,p.Opcode)).SequenceEqual(
                new (byte,ushort)[]{(0,13),(0,251),(1,705),(1,705),(1,20)}));
            Check.Bytes(Convert.FromHexString("0100001300010000"),fixture.Sent[1].Body);
            Check.Bytes(Convert.FromHexString("0100130000000000"),fixture.Sent[2].Body);
            Check.Bytes(Convert.FromHexString("0100150000000000"),fixture.Sent[3].Body);
            Check.True(fixture.Sent.All(p=>p.Sequence==303));
            var afterSort=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal((ushort)19,afterSort.Items.Single(row=>row.InstanceId==fixture.Primary).Slot);
            Check.Equal((ushort)21,afterSort.Items.Single(row=>row.InstanceId==fixture.Secondary).Slot);
            Check.Equal((ushort)9,afterSort.Items.Single(row=>row.InstanceId==fixture.Tertiary).Slot);
            Check.True(afterSort.Items.Single(row=>row.InstanceId==fixture.Primary).Attributes is
                {Locked:true,NativeSortLocked:true});
            Check.True(afterSort.Items.Single(row=>row.InstanceId==fixture.Secondary).Attributes is
                {Locked:false,NativeSortLocked:true});
            // Native locks no longer freeze inventory repositioning. The protection
            // row follows the item UID to its new slot in the same transaction.
            var move=new LocalAssetMove(302,0,19,ProtectionTemplate,1,0,30,0,0,uint.MaxValue,0,0);
            var moved=await fixture.Session.SubmitAsync(new LocalAssetsMoveCommand(move));
            Check.Equal(LocalAssetsStatus.Moved,(moved.Outcome as LocalAssetsOutcome)?.Result);
            var afterMove=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.True(afterMove.Items.Single(row=>row.InstanceId==fixture.Primary) is
                {Slot:30,Attributes:{Locked:true,NativeLockOverlay:true,NativeSortLocked:true}});
            Check.Equal(30L,ProtectionSql(fixture.Path,
                "SELECT slot FROM native_item_protection WHERE list=0 AND instance='"+fixture.Primary.ToString("N")+"'"));
            Check.Equal(0L,ProtectionSql(fixture.Path,
                "SELECT count(*) FROM native_item_protection WHERE list=0 AND slot=19 AND instance='"+fixture.Primary.ToString("N")+"'"));
            // Full cold restore still carries both overlays and the pinned sort behavior.
            var restoredStore=SqliteStateStore.OpenPlayers(fixture.Path,System.IO.Path.GetDirectoryName(fixture.Path)!);
            await restoredStore.InitializeLocalEntryAsync(default);
            var restored=await restoredStore.ReadAssetsAsync(fixture.Account,default);
            Check.True(restored.Items.Single(row=>row.InstanceId==fixture.Primary) is
                {Slot:30,Attributes:{Locked:true,NativeLockOverlay:true,NativeSortLocked:true}});
            Check.True(restored.Items.Single(row=>row.InstanceId==fixture.Secondary).Attributes is
                {Locked:false,NativeSortLocked:true});
        }
    }

    private static async Task StackPositionLock()
    {
        await using var f=await NewProtectionFixture("stack-position");
        var before=await f.Store.ReadAssetsAsync(f.Account,default);
        var pinned=before.Items.Single(row=>row.Slot==66);
        var loose=before.Items.Single(row=>row.Slot==68);
        await SendProtection(f,HttpCommand.PositionLock,Convert.FromHexString("0042000000000000"),340);
        Check.Bytes(Convert.FromHexString("0100420000000000"),f.Sent.Single().Body);
        await SendProtection(f,HttpCommand.Sort,Convert.FromHexString("06000000100018022000"),341);
        Check.True(f.Sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{13,705,20}));
        Check.Bytes(Convert.FromHexString("0100420000000000"),f.Sent[1].Body);
        var after=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(after.Items.Single(row=>row.InstanceId==pinned.InstanceId) is
            {Slot:66,Count:3,Attributes:{NativeSortLocked:true,Locked:false}});
        Check.Equal((ushort)65,after.Items.Single(row=>row.InstanceId==loose.InstanceId).Slot);
        var locked=after.Items.Single(row=>row.InstanceId==pinned.InstanceId);
        Check.True(LocalItemRules.Stack(locked,pinned)&&LocalItemRules.Stack(pinned,locked));
        Check.True(!LocalItemRules.Stack(locked,pinned with {Attributes=pinned.Attributes with {Locked=true}}));
        Check.True(!LocalItemRules.Stack(locked,pinned with {Attributes=pinned.Attributes with {ExpiresAt=int.MaxValue}}));
        var grant=new LocalAssetGrant(pinned.Template,3,pinned.Attributes);
        var next=LocalAssetMutations.PlanGrant(f.Account,after,grant);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,after,f.Account.Selected!,next,default))
        {
            write.Commit();
            var saved=await f.Store.ReadAssetsAsync(write.ProposedAccount,default);
            Check.Equal(after.Items.Length,saved.Items.Length);
            Check.True(saved.Items.Single(row=>row.InstanceId==pinned.InstanceId) is
                {Slot:66,Count:5,Attributes:{NativeSortLocked:true,Locked:false}});
            Check.True(saved.Items.Single(row=>row.InstanceId==loose.InstanceId) is
                {Slot:65,Count:2,Attributes:{NativeSortLocked:false}});
        }
    }

    // C1/706 body observed from the 100 client: list U8, slot U16, zero tail.
    private static async Task ItemProtectionPositionUnlock()
    {
        await using var f=await NewProtectionFixture("position-unlock");
        async Task<LocalItemAttributes> At(int slot)=>LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default))
            .Single(row=>row.Location==0&&row.Slot==slot).Attributes;
        byte[] stack=Convert.FromHexString("0042000000000000"),gear=Convert.FromHexString("0013000000000000");
        await SendProtection(f,HttpCommand.PositionUnlock,stack,350);
        Check.Equal(0,f.Sent.Count);
        await SendProtection(f,HttpCommand.PositionLock,stack,351);
        await SendProtection(f,HttpCommand.PositionUnlock,stack,352);
        var ack=f.Sent.Single();
        Check.True(ack is {Class:1,Opcode:706});
        Check.Bytes(Convert.FromHexString("0100420000000000"),ack.Body);
        Check.True(await At(66) is {NativeSortLocked:false,Locked:false});
        await SendProtection(f,HttpCommand.PositionUnlock,stack,353);
        Check.Equal(0,f.Sent.Count);
        await SendProtection(f,HttpCommand.PositionLock,stack,354);
        Check.True(await At(66) is {NativeSortLocked:true});

        // Clearing the blue pin never clears the yellow equipment lock.
        await SendProtection(f,HttpCommand.EquipmentLock,gear,355);
        await SendProtection(f,HttpCommand.PositionLock,gear,356);
        await SendProtection(f,HttpCommand.PositionUnlock,gear,357);
        Check.Equal((ushort)706,f.Sent.Single().Opcode);
        Check.True(await At(19) is {NativeSortLocked:false,NativeLockOverlay:true,Locked:true});
    }

    private static async Task ItemProtectionExplicitUnlock()
    {
        await using var f=await NewProtectionFixture("explicit-unlock");
        byte[] target=Convert.FromHexString("0013000000000000");
        byte[] unlock=Convert.FromHexString("00130000000000000000000000000000");
        await SendProtection(f,HttpCommand.EquipmentLock,target,330);
        await SendProtection(f,HttpCommand.PositionLock,target,331);
        long revision=f.Assets.Revision;
        await SendProtection(f,HttpCommand.EquipmentUnlock,target,332);
        Check.Equal(0,f.Sent.Count);Check.Equal(revision,f.Assets.Revision);
        await SendProtection(f,HttpCommand.EquipmentUnlock,unlock,333);
        Check.Equal(2,f.Sent.Count);
        Check.True(f.Sent[0] is {Class:1,Opcode:268,Sequence:333});
        Check.Bytes(Convert.FromHexString("0100130000000000"),f.Sent[0].Body);
        Check.True(f.Sent[1] is {Class:0,Opcode:251,Sequence:333});
        Check.Bytes(Convert.FromHexString("0100001300000000"),f.Sent[1].Body);
        Check.Equal(revision+1,f.Assets.Revision);
        await SendProtection(f,HttpCommand.EquipmentUnlock,unlock,334);
        Check.Equal(0,f.Sent.Count);Check.Equal(revision+1,f.Assets.Revision);
        Check.Equal(1L,ProtectionSql(f.Path,
            "SELECT count(*) FROM native_item_protection WHERE list=0 AND slot=19 AND state=0 AND unlock_at=0 AND sort_lock=1"));
        var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(restored.Items.Single(row=>row.InstanceId==f.Primary).Attributes is
            {Locked:false,NativeLockOverlay:false,NativeSortLocked:true});
    }

    private static async Task ItemProtectionWear()
    {
        await using var f=await NewProtectionFixture("wear");
        byte[] bag=Convert.FromHexString("0013000000000000");
        await SendProtection(f,HttpCommand.EquipmentLock,bag,340);
        await SendProtection(f,HttpCommand.PositionLock,bag,341);
        var wear=new LocalAssetMove(342,0,19,ProtectionTemplate,1,3,19,0,0,uint.MaxValue,0,0);
        var equipped=await f.Session.SubmitAsync(new LocalAssetsMoveCommand(wear));
        Check.Equal(LocalAssetsStatus.Moved,(equipped.Outcome as LocalAssetsOutcome)?.Result);
        var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        var worn=restored.Worn.Single(row=>row.InstanceId==f.Primary);
        Check.True(worn is {Location:3,Slot:19,Attributes:{Locked:true,NativeLockOverlay:true,NativeSortLocked:true}});
        Check.True(LocalItemRules.Same(worn,f.Account.Selected!.Worn.Single(row=>row.InstanceId==f.Primary)));
        Check.Bytes(Convert.FromHexString("0100031300010000"),LocalItemProtectionModule.LockStates(restored)!);
        f.Sent.Clear();
        await f.Context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,342,
            LocalAssetsPackets.OrdinaryWornUpdate(19,LocalAssetsModule.ItemView(worn))),default);
        Check.True(f.Sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,251}));
        Check.Bytes(Convert.FromHexString("0100031300010000"),f.Sent[1].Body);
        await SendProtection(f,HttpCommand.EquipmentUnlock,Convert.FromHexString("03130000000000000000000000000000"),343);
        Check.Equal(2,f.Sent.Count);
        Check.True(f.Account.Selected!.Worn.Single(row=>row.InstanceId==f.Primary).Attributes is
            {Locked:false,NativeLockOverlay:false,NativeSortLocked:true});
        await SendProtection(f,HttpCommand.EquipmentLock,Convert.FromHexString("0313000000000000"),344);
        Check.Equal(2,f.Sent.Count);
        var remove=new LocalAssetMove(345,0,30,0,1,3,19,ProtectionTemplate,0,uint.MaxValue,0,0);
        var removed=await f.Session.SubmitAsync(new LocalAssetsMoveCommand(remove));
        Check.Equal(LocalAssetsStatus.Moved,(removed.Outcome as LocalAssetsOutcome)?.Result);
        var after=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(!f.Account.Selected!.Worn.Any(row=>row.InstanceId==f.Primary));
        Check.True(after.Items.Single(row=>row.InstanceId==f.Primary) is
            {Location:0,Slot:30,Attributes:{Locked:true,NativeLockOverlay:true,NativeSortLocked:true}});
        Check.Equal(1L,ProtectionSql(f.Path,
            "SELECT count(*) FROM native_item_protection WHERE list=0 AND slot=30 AND state=1 AND sort_lock=1 AND instance='"+f.Primary.ToString("N")+"'"));
    }

    private static async Task ItemProtectionSwap()
    {
        await using var f=await NewProtectionFixture("same-template");
        await SendProtection(f,HttpCommand.EquipmentLock,Convert.FromHexString("0013000000000000"),310);
        await SendProtection(f,HttpCommand.PositionLock,Convert.FromHexString("0015000000000000"),311);
        // Same template in both positions. The yellow lock belongs to the first UID
        // and the blue pin to the second UID, even after the native delta flush.
        var swap=new LocalAssetMove(312,0,19,ProtectionTemplate,1,0,21,ProtectionTemplate,0,uint.MaxValue,0,0);
        var moved=await f.Session.SubmitAsync(new LocalAssetsMoveCommand(swap));
        Check.Equal(LocalAssetsStatus.Moved,(moved.Outcome as LocalAssetsOutcome)?.Result);
        long LockSlot(Guid id)=>(long)ProtectionSql(f.Path,
            "SELECT slot FROM native_item_protection WHERE list=0 AND instance='"+id.ToString("N")+"'")!;
        Check.Equal(21L,LockSlot(f.Primary));Check.Equal(19L,LockSlot(f.Secondary));
        var after=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(after.Items.Single(i=>i.InstanceId==f.Primary) is {Slot:21,Attributes:{Locked:true,NativeSortLocked:false}});
        Check.True(after.Items.Single(i=>i.InstanceId==f.Secondary) is {Slot:19,Attributes:{Locked:false,NativeSortLocked:true}});
        await SendProtection(f,HttpCommand.EquipmentLock,Convert.FromHexString("0015000000000000"),313);
        Check.Equal(2,f.Sent.Count);
        Check.Equal((ushort)268,f.Sent[0].Opcode);
        Check.Bytes(Convert.FromHexString("0100001500000000"),f.Sent[1].Body);
        var sorted=await f.Session.SubmitAsync(new LocalInventorySortCommand(1,0){List=0});
        Check.Equal(LocalAssetsStatus.Sorted,(sorted.Outcome as LocalAssetsOutcome)?.Result);
        var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(restored.Items.Single(i=>i.InstanceId==f.Primary) is {Slot:not 21,Attributes:{Locked:false,NativeSortLocked:false}});
        Check.True(restored.Items.Single(i=>i.InstanceId==f.Secondary) is {Slot:19,Attributes:{Locked:false,NativeSortLocked:true}});
    }
    private static async Task ItemProtectionIdentical()
    {
        await using var f=await NewProtectionFixture("identical",identical:true);
        await SendProtection(f,HttpCommand.EquipmentLock,Convert.FromHexString("0013000000000000"),320);
        var swap=new LocalAssetMove(321,0,19,ProtectionTemplate,1,0,21,ProtectionTemplate,0,uint.MaxValue,0,0);
        var moved=await f.Session.SubmitAsync(new LocalAssetsMoveCommand(swap));
        Check.Equal(LocalAssetsStatus.Moved,(moved.Outcome as LocalAssetsOutcome)?.Result);
        var after=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(after.Items.Single(i=>i.InstanceId==f.Primary) is {Slot:21,Attributes:{Locked:true}});
        Check.True(after.Items.Single(i=>i.InstanceId==f.Secondary) is {Slot:19,Attributes:{Locked:false}});
        Check.Bytes(Convert.FromHexString("0100001500010000"),LocalItemProtectionModule.LockStates(after)!);
    }
    private static async Task ItemProtectionDungeon()
    {
        await using var f=await NewProtectionFixture("dungeon");
        var room=new LocalDungeonRoom(0,0,1,[]);
        var ready=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
            1,[],new(1,1,0,0,0,room){ResourceHash=ProtectionHash})
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        byte[] gear=Convert.FromHexString("0013000000000000"),stack=Convert.FromHexString("0042000000000000");
        await f.Session.SubmitAsync(new ProtectionRunCommand(ready with {Phase=LocalDungeonPhase.Loading}));
        await SendProtection(f,HttpCommand.PositionLock,gear,400);
        Check.Equal(0,f.Sent.Count);

        await f.Session.SubmitAsync(new ProtectionRunCommand(ready));
        await SendProtection(f,HttpCommand.PositionLock,stack,401);
        Check.True(f.Sent.Single() is {Class:1,Opcode:705});
        await SendProtection(f,HttpCommand.PositionLock,gear,402);
        Check.True(f.Sent.Single() is {Class:1,Opcode:705});
        await SendProtection(f,HttpCommand.EquipmentLock,gear,403);
        Check.True(f.Sent.Select(p=>((int)p.Class,(int)p.Opcode)).SequenceEqual([(1,267),(0,251)]));

        // Sorting inside the room keeps both locks in place and replays both icons.
        await SendProtection(f,HttpCommand.Sort,Convert.FromHexString("06000000100018012000"),404);
        Check.True(f.Sent.Any(p=>p is {Class:0,Opcode:251}));
        Check.Equal(2,f.Sent.Count(p=>p is {Class:1,Opcode:705}));
        var sorted=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(sorted.Items.Single(i=>i.InstanceId==f.Primary) is
            {Slot:19,Attributes:{NativeLockOverlay:true,NativeSortLocked:true}});
        Check.True(sorted.Items.Single(i=>i.InstanceId==f.Tertiary).Slot!=25);

        await SendProtection(f,HttpCommand.EquipmentUnlock,Convert.FromHexString("00130000000000000000000000000000"),405);
        await SendProtection(f,HttpCommand.PositionUnlock,gear,406);
        Check.True(f.Sent.Single() is {Class:1,Opcode:706});
        var unlocked=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(unlocked.Items.Single(i=>i.InstanceId==f.Primary).Attributes is {Locked:false,NativeSortLocked:false});
    }
    private static async Task ItemProtectionProjection()
    {
        await using var f=await NewProtectionFixture("projection");
        var context=f.Context;
        byte[] gear=Convert.FromHexString("0013000000000000");
        await SendProtection(f,HttpCommand.EquipmentLock,gear,1);
        await SendProtection(f,HttpCommand.PositionLock,gear,2);
        await SendProtection(f,HttpCommand.PositionLock,Convert.FromHexString("0042000000000000"),3);
        var gearView=LocalAssetsModule.ItemView(f.Assets.Items.Single(r=>r.InstanceId==f.Primary));
        var stack=LocalAssetsModule.ItemView(f.Assets.Items.Single(r=>r.Slot==66));
        async Task Project(ushort op,byte[] body,params ushort[] expected)
        {
            f.Sent.Clear();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),default);
            Check.True(f.Sent.Select(p=>p.Opcode).SequenceEqual(expected));
            Check.True(f.Sent.All(p=>p.Sequence==0));
            Check.Bytes(body,f.Sent[0].Body);
        }
        await Project(13,LocalAssetsModule.BagPacket(f.Assets),13,251,705,705);
        await Project(14,LocalAssetsPackets.OrdinaryBagUpdate(1,[stack]),14,705);
        Check.Bytes(LocalItemProtectionPackets.Accepted(0,66),f.Sent[1].Body);
        await Project(14,LocalAssetsPackets.OrdinaryBagUpdate(null,[gearView]),14,251,705);
        Check.Bytes(LocalItemProtectionPackets.EquipmentLocked(0,19),f.Sent[1].Body);
        Check.Bytes(LocalItemProtectionPackets.Accepted(0,19),f.Sent[2].Body);
        await Project(14,LocalAssetsPackets.OrdinaryBagUpdate(10,[],1),14);
        await Project(14,LocalAssetsPackets.OrdinaryBagDelta(null,[],[19]),14);
        await Project(14,LocalAssetsPackets.OrdinaryBagUpdate(null,[gearView with {TemplateId=ProtectionTemplate+1}]),14);
        await Project(13,LocalAssetsModule.CargoPacket(f.Assets,2),13);
        await SendProtection(f,HttpCommand.PositionUnlock,gear,4);
        await Project(14,LocalAssetsPackets.OrdinaryBagUpdate(null,[gearView]),14,251);
    }
    private static IEnumerable<(string,Func<Task>)> ItemProtectionCases()
    {
        yield return("Item protection full bag and delta replay only matching live slots",ItemProtectionProjection);
        yield return("Item protection C35 town recovery restores both lock icons once without sorting",ItemProtectionTownRecovery);
        yield return("Item protection locks sorts and unlocks inside a loaded dungeon room",ItemProtectionDungeon);
        yield return("Item protection captured 267/268/705 request ACK and 251 push bytes",ItemProtectionWire);
        yield return("Item protection Ctrl pins an ordinary stack through consumable sorting and readback",StackPositionLock);
        yield return("Item protection C706 clears only the position lock and allows locking again",ItemProtectionPositionUnlock);
        yield return("Item protection explicit C268 unlocks immediately, preserves sort pin and never relocks on repeat",ItemProtectionExplicitUnlock);
        yield return("Item protection locked wear, worn unlock, relock and unequip keep the actor and UID in sync",ItemProtectionWear);
        yield return("Item protection native storage ACK push sort protection invalid and repeated requests",ItemProtectionHandlersAndStorage);
        yield return("Item protection same-template swap keeps each UID locked or pinned and unlocks at new slot",ItemProtectionSwap);
        yield return("Item protection never leaks a UID lock to an identical replacement at its old slot",ItemProtectionIdentical);
    }
}
