using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task RevelationChannelTcp()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);
        var from=new LocalTownPoint(92,0,41,239,5);
        var to=new LocalTownPoint(92,1,1024,268,5);
        Check.True(towns.DungeonGate(92,1)==191);
        Check.True(!towns.AllowsTransition(TownRouteCatalogTests.Character(100,12375),from,to));
        Check.True(towns.AllowsTransition(TownRouteCatalogTests.Character(100,12375,12353),from,to));
        Check.True(towns.AllowsTransition(TownRouteCatalogTests.Character(100,12375,12363),from,to));
        await using var f=await Fixture.Create(classicChannels:true);
        using var client=await Client(f.Server.GameChannelPort(72));
        var login=await ReadExpected(client,1,1,0);
        Check.Equal((byte)74,login.Body[3]);
        AssertRoster(await List(client),0);
        ushort id=await Create(client,"NIGHT",2);
        await EnterTown(client,3,id);
        var session=f.GameSessions.Last();
        Check.True(session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town});
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady});
    }
}
