using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class FissureWatcherTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("FissureWatcher EV143 daily login request state bytes receipt and replay",Run);
    }

    private const string RequestHex="01000000000000000000000000000000";
    private const string ReplyHex="012F2A351D0500000000000000000000";
    private const string UnclaimedHex=
        "070101000000010000000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";
    private const string ClaimedHex=
        "070101000000000100000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";

    // Fields match the real PVF stackable 490023471 (裂缝注视者通行证): a
    // stackable material in ordinary bag slots 121..176 with a clamped deadline.
    private static readonly LocalItemTemplate Reward=
        new(LocalFissureWatcherRules.DailyLoginTemplate,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64))
        {PvfGiftItem=true,ResourceExpiration=int.MaxValue};
    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==LocalFissureWatcherRules.DailyLoginTemplate?Reward:null;
    }
    private sealed class CharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }

    private static async Task Run()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var request=Convert.FromHexString(RequestHex);
            var wrongPrefix=(byte[])request.Clone();wrongPrefix[0]=2;
            var wrongTail=(byte[])request.Clone();wrongTail[15]=1;
            var badInputs=new List<byte[]>{new byte[0],new byte[15],new byte[16],new byte[17],new byte[32],wrongPrefix,wrongTail};
            LocalFissureWatcherPackets.ReadDailyLoginClaim(request);
            foreach(var bad in badInputs)
                Check.Throws<ProtocolException>(()=>LocalFissureWatcherPackets.ReadDailyLoginClaim(bad));
            Check.Bytes(Convert.FromHexString(ReplyHex),
                LocalFissureWatcherPackets.DailyLoginClaimed(LocalFissureWatcherRules.DailyLoginTemplate,LocalFissureWatcherRules.DailyLoginCount));
            Check.Bytes(Convert.FromHexString(UnclaimedHex),LocalFissureWatcherModule.DailyLoginState(false));
            Check.Bytes(Convert.FromHexString(ClaimedHex),LocalFissureWatcherModule.DailyLoginState(true));

            string path=Path.Combine(Program.Work,"fissure-watcher-"+Guid.NewGuid().ToString("N")+".sqlite");
            var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
            await using var session=new GameSession(8,new LocalFissureWatcherExecutor(store,new Templates(),
                new LocalEntryExecutor(store,new CharacterTemplates())));
            foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"裂缝验收"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);

            var accountBefore=session.Snapshot.Get<LocalAccountSnapshot>() ?? throw new InvalidDataException("Missing account snapshot");
            var baseline=await store.ReadAssetsAsync(accountBefore,default);
            Check.True(!LocalFissureWatcherRules.DailyLoginClaimed(baseline));
            // Invalid lengths and wrong action bytes never grant or create a receipt.
            foreach(var bad in badInputs)
            {
                var rejected=await session.SubmitAsync(new LocalFissureWatcherCommand(bad));
                Check.Equal("Invalid",rejected.Status);
                var untouched=await store.ReadAssetsAsync(accountBefore,default);
                Check.True(!LocalFissureWatcherRules.DailyLoginClaimed(untouched));
                Check.True(LocalItemRules.All(untouched).All(row=>row.Template.TemplateId!=LocalFissureWatcherRules.DailyLoginTemplate));
            }

            var routes=LocalFissureWatcherModule.Routes([]).ToArray();
            var route=routes.Single(row=>row.Key.Opcode==LocalFissureWatcherPackets.ClaimOpcode).Value;
            var probe=BodyProbes.For(LocalFissureWatcherPackets.ClaimOpcode);
            Check.True(probe is not null);
            Check.True(probe!.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,614,312,false,request,[])));
            Check.True(!probe.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,614,312,false,request[..15],[])));

            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,LocalFissureWatcherPackets.ClaimOpcode,312,false,request,[]);
            var accepted=await route.HandleAsync(packet,context,default);
            Check.Equal("LocalFissureWatcherChanged",accepted.Outcome);
            Check.Equal(3,frames.Count);
            Check.Equal(((byte)1,(ushort)614,(ushort)312),(frames[0].Class,frames[0].Opcode,frames[0].Sequence));
            Check.Bytes(Convert.FromHexString(ReplyHex),frames[0].Body);
            Check.Equal(((byte)0,(ushort)14,(ushort)312),(frames[1].Class,frames[1].Opcode,frames[1].Sequence));
            Check.Equal(((byte)0,(ushort)538,(ushort)312),(frames[2].Class,frames[2].Opcode,frames[2].Sequence));
            Check.Bytes(Convert.FromHexString(ClaimedHex),frames[2].Body);

            var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(assets.Receipts.ContainsKey(LocalFissureWatcherRules.DailyLoginKey));
            var receipt=assets.Receipts[LocalFissureWatcherRules.DailyLoginKey];
            Check.Equal(LocalFissureWatcherRules.DailyLoginInput,receipt.Input);
            Check.Equal(LocalFissureWatcherRules.DailyLoginResult,receipt.Result);
            var granted=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==LocalFissureWatcherRules.DailyLoginTemplate);
            Check.Equal(5u,granted.Count);Check.Equal((byte)0,granted.Location);
            Check.Equal((long)int.MaxValue,granted.Attributes.ExpiresAt);
            Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(granted.Raw119.AsSpan(56,4)));

            // Native N14 notification: list0/count1 with the granted row only.
            var notice=frames[1].Body;
            Check.Equal(156,notice.Length);
            Check.Equal((byte)0,notice[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(1)));
            Check.Equal(granted.Slot,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(3)));
            Check.Equal(LocalFissureWatcherRules.DailyLoginTemplate,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(5)));
            Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(9)));
            Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(3+56)));
            Check.Bytes(frames[1].Body,LocalFissureWatcherModule.RewardNotice(baseline,assets));

            // Login bootstrap reflects the receipt: claimable before, claimed after.
            var push=NativeFinishedTemplates.AfterBootstrap.Single(row=>row.Opcode==LocalFissureWatcherPackets.DailyLoginStateOpcode);
            Check.Bytes(Convert.FromHexString(UnclaimedHex),NativeFinishedModule.PushBody(push,account,null,baseline));
            Check.Bytes(Convert.FromHexString(ClaimedHex),NativeFinishedModule.PushBody(push,account,null,assets));
            Check.Bytes(push.Body,NativeFinishedModule.PushBody(push,null));

            // Replay returns the persisted state only; the reward ACK and N14 are not resent.
            frames.Clear();
            var replay=await route.HandleAsync(packet,context,default);
            Check.Equal("LocalFissureWatcherReplay",replay.Outcome);
            Check.Equal(1,frames.Count);
            Check.Equal(((byte)0,(ushort)538,(ushort)312),(frames[0].Class,frames[0].Opcode,frames[0].Sequence));
            Check.Bytes(Convert.FromHexString(ClaimedHex),frames[0].Body);
            var afterReplay=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(assets.Receipts.Count,afterReplay.Receipts.Count);
            Check.Equal(5u,LocalItemRules.All(afterReplay).Single(row=>row.Template.TemplateId==LocalFissureWatcherRules.DailyLoginTemplate).Count);

            var persisted=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.True(persisted.Receipts.ContainsKey(LocalFissureWatcherRules.DailyLoginKey));
            Check.Equal(5u,LocalItemRules.All(persisted).Single(row=>row.Template.TemplateId==LocalFissureWatcherRules.DailyLoginTemplate).Count);
            Check.Equal(LocalFissureWatcherRules.DailyLoginResult,persisted.Receipts[LocalFissureWatcherRules.DailyLoginKey].Result);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
