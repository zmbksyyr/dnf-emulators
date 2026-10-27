using Serve100.Game;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task AirshipRoomRoundTrip()
    {
        await using var fixture = await Fixture.Create(townRoutes: TownRouteCatalogTests.AirshipRoomRoutes()); ushort id;
        using (var initial = await Open(fixture)) { id = await CreateReady(initial, "AIRRETURN"); }
        await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
        foreach (var origin in new[] { new LocalTownPoint(76, 0, 592, 396, 7), new LocalTownPoint(76, 0, 2258, 295, 1) })
        {
            SeedTownCharacter(fixture, id, 100, origin, 12121); long revision;
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                AssertReturnPoint(fixture,new(76,0,433,311,5));
                await LocalEntryTests.Send(client,1418,[],718);
                await ReadRoomReturn(client,718,id,433,311,town:76,area:0);
                await LocalEntryTests.Send(client,35,LocalEntryTests.Position(origin.X,origin.Y,origin.Direction,100),719);await Heartbeat(client,733);
                revision = fixture.State.Selected!.Revision;
                // Actual button request observed on2026-10-16; account and framing are synthetic.
                byte[] body = Convert.FromHexString("2600000001C201D200054C00000000000000000000");
                var wrongSource = (byte[])body.Clone(); wrongSource[10] = 77;
                await RefusedTownChange(fixture, client, wrongSource, 720);
                var wrongKind = (byte[])body.Clone(); wrongKind[20] = 5;
                await RefusedTownChange(fixture, client, wrongKind, 722);
                await LocalEntryTests.Send(client, 36, body, 724);
                await ReadAreaAndTown(client, 724, id, 38, 1, 450, 210, 5);
                AssertCharacter(fixture, 38, 1, 450, 210, 5, ++revision); AssertReturnPoint(fixture,origin with {Direction=5});
                int commits = fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(client, 36, body, 726);
                await ReadAreaAndTown(client, 726, id, 38, 1, 450, 210, 5);
                Check.Equal(commits, fixture.Boundary.SuccessfulSaveCommits); AssertReturnPoint(fixture,origin with {Direction=5});
                await Heartbeat(client, 728);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, 38, 1, 450, 210, state: 0);
                AssertReturnPoint(fixture,new(76,0,433,311,5));
                revision++; // Login normalizes the stored manual return, preserving room coordinates.
                await LocalEntryTests.Send(client, 1418, [], 730);
                await ReadRoomReturn(client, 730, id, 433,311, town: 76, area: 0);
                AssertCharacter(fixture, 76, 0, 433,311,5, ++revision);
                await Heartbeat(client, 732);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
        }
    }
}
