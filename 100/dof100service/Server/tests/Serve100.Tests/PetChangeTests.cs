using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetChangeTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Pet change C874 actual PVF pairs, TCP in-place evolution, SQLite debit and replay",Actual);
    }

    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"PetChangeBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetChangeBoot"}
                ?ValueTask.FromResult(new CommandEffect("PetChangeBoot",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }

    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPetChangeCatalog(provider);
        const uint stone=490708637;
        var sun=catalog.Get(stone,400990573)!;
        var moon=catalog.Get(stone,400990574)!;
        Check.Equal(400990575u,sun.To.TemplateId);
        Check.Equal(400990576u,moon.To.TemplateId);
        Check.Equal("月光守卫者雅娜",moon.FromName);
        Check.Equal("九霄守卫者雅娜",moon.ToName);
        Check.True(catalog.Get(stone,400990576) is null);
        Check.True(catalog.Get(490708783,400990574) is null);

        var f=await QuestCinematicTests.Fixture.Create("pet-change");
        var now=DateTimeOffset.UtcNow;
        var character=f.Account.Selected!;
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[LocalGiftSpecialRewards.Pet(moon.From,now,moon.FromName)]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(moon.Stone,2,now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}

        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetChangeExecutor(f.Store,catalog,
            new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()))));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("PetChangeBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalPetChangeModule.Routes([])),
            new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        var pet=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var item=f.Assets.Items.OrderBy(x=>x.Slot).First();
        var bytes=pet.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14),123456);
        var trained=pet with {Pet=pet.Pet! with {Level=15,Exp=80,Name="昵称"},Core153=bytes.ToImmutableArray(),
            Attributes=pet.Attributes with {Enchantment=123456}};
        var actor=f.Account.Selected!;
        var account=f.Account with {Selected=actor with {Gameplay=actor.Gameplay with {SpecialAssets=new([trained])}}};
        var plan=LocalPetChangeRules.Plan(account,f.Assets,new(498,7,pet.Slot,moon.From.TemplateId,item.Slot),catalog,now.ToUnixTimeSeconds());
        var evolved=plan.Character.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(trained.Pet! with {Level=1,Exp=0},evolved.Pet);
        Check.Equal(123456u,evolved.Attributes.Enchantment);
        Check.Equal(123456u,BinaryPrimitives.ReadUInt32LittleEndian(evolved.Core153.AsSpan(14,4)));
        // Captured C874 with the fixture's slots substituted for pet 13 and consumable 112.
        byte[] body=Convert.FromHexString("070D006EA1E6177000");
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),pet.Slot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),item.Slot);
        var stale=body.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(stale.AsSpan(3),sun.From.TemplateId);
        await LocalEntryTests.Send(socket,874,stale,499);
        Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,499)).Body);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await LocalEntryTests.Send(socket,874,body,500);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,500)).Body[0]);
        Check.Equal((byte)7,(await LocalEntryTests.ReadExpected(socket,0,13,500)).Body[0]);
        await LocalEntryTests.ReadExpected(socket,0,105,500);
        Check.Bytes(new PacketWriter().U8(1).U8(0).U8(7).U16(pet.Slot).Bytes(),
            (await LocalEntryTests.ReadExpected(socket,1,874,500)).Body);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,committed.Items.Single().Count);
        await LocalEntryTests.Send(socket,874,body,500);
        Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,500)).Body);
        Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(1u,f.Assets.Items.Single().Count);
        var core=pet.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),moon.To.TemplateId);
        var expected=pet with {Template=moon.To,Core153=core.ToImmutableArray(),Pet=pet.Pet! with {Name=moon.ToName,Level=1,Exp=0}};
        Check.True(LocalSpecialAssetsRules.Same(expected,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
    }
}
