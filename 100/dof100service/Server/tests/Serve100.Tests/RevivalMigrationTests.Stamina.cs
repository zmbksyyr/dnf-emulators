using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RevivalMigrationTests
{
    private static async Task TownStamina()
    {
        string path=Path.Combine(Program.Work,"stamina-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);
        await store.InitializeLocalEntryAsync(default);
        var clock=new CoinClock();
        var replies=new List<WirePacket>();
        var route=LocalCharacterServiceModule.Routes(LocalRevivalModule.Routes([])).Single(r=>r.Key.Opcode==9).Value;
        RouteContext Context(GameSession session)=>new(session,(raw,_)=>
        {
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task<byte[]> Send(GameSession session,byte[] body)
        {
            replies.Clear();
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,9,8,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await route.HandleAsync(request,Context(session),default);
            Check.True(replies[0] is {Class:1,Opcode:9,Sequence:8});
            return replies[0].Body;
        }
        void Advance(int seconds)=>clock.Ticks+=seconds*clock.TimestampFrequency;
        static LocalCharacter Actor(GameSession s)=>s.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        GameSession Client()=>new(8,new FixtureExecutor(store,()=>clock.Ticks,timeProvider:clock));
        static async Task Login(GameSession s,bool create=false)
        {
            await s.SubmitAsync(new LocalLoginCommand());await s.SubmitAsync(new LocalListCommand());
            if(create)await s.SubmitAsync(new LocalCreateCommand(0,"恢复回放"));
            await s.SubmitAsync(new LocalSelectCommand(0));
            await s.SubmitAsync(new LocalTownSyncCommand());await s.SubmitAsync(new LocalTownSyncCommand());
        }
        await using(var s=Client())
        {
            await Login(s,true);
            await s.SubmitAsync(new Seed());
            Check.Equal("Dead",(await s.SubmitAsync(new LocalPlayerDeathCommand(699,284,0))).Status);
            Check.Bytes([0,18,0],await Send(s,[1,0]));
            Check.Equal("Returned",(await s.SubmitAsync(new LocalDungeonReturnCommand())).Status);
            Check.Equal((byte)10,Actor(s).Gameplay.Weakness!.Condition);
            Check.Bytes([0,18,0],await Send(s,[1,0]));
            Advance(700);
            await LocalTownStaminaModule.PulseAsync(Context(s),default);
            Check.Equal(600,Actor(s).Gameplay.Weakness!.Seconds);
            await s.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
            Check.Bytes([0,126,0],await Send(s,[1,0]));
            await LocalTownStaminaModule.PulseAsync(Context(s),default);
            Advance(100);
            replies.Clear();
            await LocalTownStaminaModule.PulseAsync(Context(s),default);
            Check.Equal(500,Actor(s).Gameplay.Weakness!.Seconds);
            Check.True(replies.Single() is {Class:0,Opcode:4});
            Check.Bytes([25],replies.Single().Body);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
        Advance(1000);
        CoinSql(path,"INSERT INTO local_account_character_services(account,slot,expires_at) VALUES('local',5,4102444800)");
        await using(var s=Client())
        {
            await Login(s);
            replies.Clear();
            await LocalTownStaminaModule.LoginAsync(Context(s),12,default);
            Check.True(replies.Single() is {Class:0,Opcode:4,Sequence:12});
            Check.Bytes([25],replies.Single().Body);
            long gold=(await store.ReadAssetsAsync(s.Snapshot.Get<LocalAccountSnapshot>()!,default)).Gold;
            Check.Bytes([0,18,0],await Send(s,[0,0]));
            Check.Bytes([0,18,0],await Send(s,[1,0,1]));
            Check.Equal((byte)0,Actor(s).Gameplay.CharacterServices.Slot5);
            CoinSql(path,"CREATE TRIGGER deny_stamina BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'recovery write'); END");
            Check.Equal((byte)0,(await Send(s,[1,0]))[0]);
            Check.Equal(500,Actor(s).Gameplay.Weakness!.Seconds);
            Check.Equal((byte)0,Actor(s).Gameplay.CharacterServices.Slot5);
            CoinSql(path,"DROP TRIGGER deny_stamina");
            Check.Bytes([1,..BitConverter.GetBytes((uint)gold)],await Send(s,[1,0,..new byte[14]]));
            Check.True(replies.Select(f=>f.Opcode).SequenceEqual(new ushort[]{9,4,897}));
            Check.Bytes([100],replies[1].Body);
            Check.True(Actor(s).Gameplay.Weakness==null);
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            Check.Bytes([0,19,0],await Send(s,[1,0]));
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            Check.Equal(gold,s.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
        await using(var s=Client())
        {
            await Login(s);
            Check.True(Actor(s).Gameplay.Weakness==null);
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
        // 自然到期与契约点击同一时刻，只清除状态。
        CoinSql(path,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Weakness',json('{\"Id\":\"11111111-2222-3333-4444-555555555555\",\"Seconds\":10}'))");
        await using var end=Client();
        await Login(end);
        await LocalTownStaminaModule.PulseAsync(Context(end),default);
        Advance(10);
        Check.Bytes([0,19,0],await Send(end,[1,0]));
        Check.True(Actor(end).Gameplay.Weakness==null);
        Check.Equal((byte)1,Actor(end).Gameplay.CharacterServices.Slot5);
        await store.ReleaseOwnerAsync(end.Id,default);

        Check.Equal(0,LocalTownStamina.Price(6,10));
        Check.Equal(0,LocalTownStamina.Price(19,10));
        Check.Equal(5000,LocalTownStamina.Price(20,10));
        Check.Equal(57,LocalTownStamina.Price(21,99));
        Check.Equal(61780,LocalTownStamina.Price(99,10));
        Check.Equal(61780,LocalTownStamina.Price(100,10));
        Check.Equal(30890,LocalTownStamina.Price(100,55));
        CoinSql(path,"UPDATE local_entry_characters SET level=100,gold=30889,gameplay_json=json_set(gameplay_json,'$.Weakness',json('{\"Id\":\"11111111-2222-3333-4444-555555555555\",\"Seconds\":300}'))");
        await using(var s=Client())
        {
            await Login(s);
            Check.Bytes([0,22,0],await Send(s,[0,0]));
            Check.Equal(300,Actor(s).Gameplay.Weakness!.Seconds);
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            Check.Equal(30889L,(await store.ReadAssetsAsync(s.Snapshot.Get<LocalAccountSnapshot>()!,default)).Gold);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
        CoinSql(path,"UPDATE local_entry_characters SET gold=40000");
        await using(var s=Client())
        {
            await Login(s);
            Check.Bytes([1,..BitConverter.GetBytes(9110u)],await Send(s,[0,0]));
            Check.True(Actor(s).Gameplay.Weakness==null);
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            Check.Bytes([0,19,0],await Send(s,[0,0]));
            Check.Equal(9110L,s.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
        await using(var s=Client())
        {
            await Login(s);
            Check.True(Actor(s).Gameplay.Weakness==null);
            Check.Equal((byte)1,Actor(s).Gameplay.CharacterServices.Slot5);
            Check.Equal(9110L,(await store.ReadAssetsAsync(s.Snapshot.Get<LocalAccountSnapshot>()!,default)).Gold);
            await store.ReleaseOwnerAsync(s.Id,default);
        }
    }
}
