using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    internal static IEnumerable<(string, Func<Task>)> CatalogCases()
    {
        yield return ("Town catalog real TCP Sky Castle high-town roads and nonzero room source survive repeat and reconnect", CatalogRoadsAndRoom);
        yield return ("Town catalog real TCP missing quest and ordinary gate refusals preserve connection and durable position", CatalogRefusals);
        yield return ("Town catalog real TCP Wuling menu return and reconnect preserve the prior high-town complete origin", CatalogWulingReturn);
        yield return ("Town catalog Moonlight warp real TCP rejection success repeat and reconnect preserve durable position", CatalogMoonlightWarp);
        yield return ("Town catalog airship captain room return real TCP replay reconnect and1418 preserve the complete origin", AirshipRoomRoundTrip);
        yield return ("Town transport real TCP dock and board reject forged points persist replay and reconnect", TransportMenuRoundTrip);
        yield return ("Town regional login real TCP normal exit cold reconnect and1418 use four regional exit anchors instead of logout coordinates",RegionalLoginRoundTrip);
        yield return ("Town login normalizes legacy room return without moving within room and repeats without saving",LegacyRoomLogin);
        yield return ("Town login clears obsolete coordinates when regional and default exits are locked and1418 refuses",LockedLoginExit);
        yield return ("Town regional login SQL prepare and COMMIT rollback preserve original area and complete return tuple",RegionalLoginRollback);
    }
    private static async Task RegionalLoginRoundTrip()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
        using(var initial=await Open(f)){id=await CreateReady(initial,"REGIONLOGIN");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(var (origin,exit) in new (LocalTownPoint,LocalTownPoint)[]{
            (new(11,2,734,251,7),new(11,0,433,311,5)),(new(39,5,615,322,1),new(39,0,434,312,5)),
            (new(40,4,811,283,6),new(40,0,435,313,5)),(new(115,0,599,244,2),new(115,1,436,314,5))})
        {
            SeedTownCharacter(f,id,100,origin);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);AssertReturnPoint(f,exit);
                await LocalEntryTests.Send(client,1418,[],800);await ReadRoomReturn(client,800,id,exit.X,exit.Y,town:exit.Town,area:exit.Area,direction:exit.Direction);
                await LocalEntryTests.Send(client,3,[0],801);Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,3,801)).Body);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            long revision;
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);AssertReturnPoint(f,exit);
                var cold=await new SqliteStateStore(f.Database).ReadLocalEntryAsync(f.State.OwnerGuid,f.State.Epoch,default);
                Check.Equal((ushort)38,cold.Selected!.Town);Check.Equal((ushort)1,cold.Selected.Area);Check.Equal(exit,cold.Selected.RoomReturnPoint);
                revision=f.State.Selected!.Revision;await Heartbeat(client,802);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                Check.Equal(revision,f.State.Selected!.Revision);AssertReturnPoint(f,exit);
                await LocalEntryTests.Send(client,1418,[],803);await ReadRoomReturn(client,803,id,exit.X,exit.Y,town:exit.Town,area:exit.Area,direction:exit.Direction);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
    }
    private static async Task LegacyRoomLogin()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
        using(var initial=await Open(f)){id=await CreateReady(initial,"LEGACYROOM");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        SeedTownCharacter(f,id,100,new(38,1,501,280,6));
        Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
        long revision;
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,x:501,y:280,direction:6,state:0);
            AssertReturnPoint(f,new(11,0,433,311,5));revision=f.State.Selected!.Revision;
            Check.Equal(1L,revision);
            var cold=await new SqliteStateStore(f.Database).ReadLocalEntryAsync(f.State.OwnerGuid,f.State.Epoch,default);
            Check.Equal(new LocalTownPoint(11,0,433,311,5),cold.Selected!.RoomReturnPoint);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,x:501,y:280,direction:6,state:0);
            Check.Equal(revision,f.State.Selected!.Revision);
            await LocalEntryTests.Send(client,1418,[],804);await ReadRoomReturn(client,804,id,433,311,town:11,area:0);
        }
    }

    private static async Task LockedLoginExit()
    {
        foreach(bool inRoom in new[]{false,true})
        {
            await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes(lockedExit:true));ushort id;
            using(var initial=await Open(f)){id=await CreateReady(initial,"LOCKEDEXIT");}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            SeedTownCharacter(f,id,100,inRoom?new(38,1,450,234,5):new(11,2,734,251,7));
            Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
            using var client=await Open(f);await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            Check.Equal<LocalTownPoint?>(null,f.State.Selected!.RoomReturnPoint);
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters WHERE return_town IS NULL AND return_area IS NULL AND return_x IS NULL AND return_y IS NULL AND return_direction IS NULL"));
            string rows=CharacterRows(f.Database);
            await LocalEntryTests.Send(client,1418,[],805);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,1418,805)).Body);
            await Heartbeat(client,806);Check.Equal(rows,CharacterRows(f.Database));
        }
    }

    private static async Task RegionalLoginRollback()
    {
        foreach(bool legacyRoom in new[]{false,true})
        foreach(string failure in new[]{"Prepare","Commit"})
        {
            await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
            using(var initial=await Open(f)){id=await CreateReady(initial,"REGIONFAIL");}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            var origin=new LocalTownPoint(11,2,734,251,7);SeedTownCharacter(f,id,100,legacyRoom?new(38,1,450,234,5):origin);
            if(legacyRoom)Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
            string rows=CharacterRows(f.Database);
            Sql(f.Database,failure=="Prepare"?"CREATE TRIGGER fail_login BEFORE UPDATE ON local_entry_characters WHEN NEW.town=38 AND NEW.area=1 BEGIN SELECT RAISE(ABORT,'login prepare rollback'); END;":"""
                CREATE TABLE login_parent(id INTEGER PRIMARY KEY);
                CREATE TABLE login_child(id INTEGER REFERENCES login_parent(id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER fail_login AFTER UPDATE ON local_entry_characters WHEN NEW.town=38 AND NEW.area=1 BEGIN INSERT INTO login_child VALUES(999); END;
                """);
            using(var client=await Open(f)){await LocalEntryTests.List(client);await LocalEntryTests.Send(client,4,[0,0],2);await Eof(client);}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.Equal(rows,CharacterRows(f.Database));
            Sql(f.Database,"DROP TRIGGER fail_login;");
            using(var client=await Open(f)){await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);AssertReturnPoint(f,new(11,0,433,311,5));}
        }
    }

    private static async Task CatalogMoonlightWarp()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogWarpRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "MOONLIGHT"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        SeedTownCharacter(f, id, 40, new(38, 0, 650, 210, 7), 3156);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await RefusedTownChange(f, client, WarpBody(39, 2, 555, 209, 5), 370);
            await RefusedTownChange(f, client, WarpBody(39, 2, 499, 209, 6), 372);
            await RefusedTownChange(f, client, WarpBody(39, 2, 499, 209, 0), 374);
            // Observed 2026-10-16 request body; only framing/account are synthetic.
            byte[] body = Convert.FromHexString("2700000002F301D100052600000001000000000005");
            await LocalEntryTests.Send(client, 36, body, 376);
            await ReadAreaAndTown(client, 376, id, 39, 2, 499, 209, 5);
            AssertCharacter(f, 39, 2, 499, 209, 5, 2);
            int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 36, body, 377);
            await ReadAreaAndTown(client, 377, id, 39, 2, 499, 209, 5);
            Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            AssertReturnPoint(f, new(38, 0, 433, 311, 5));
            await Heartbeat(client, 378);
            Check.Equal(0, f.Sink.Traces.Count(t => t.Outcome == "Sent" && t.Class == 1 && t.Opcode == 36
                && Sequence(t.Raw) is 376 or 377));
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using var reconnected = await Open(f);
        await LocalEntryTests.List(reconnected);
        await EnterTown(reconnected, 2, id, state: 0);
        AssertCharacter(f, 38, 1, 450, 234, 5, 3);AssertReturnPoint(f,new(38,0,433,311,5));
        await Heartbeat(reconnected, 379);
    }

    private static async Task CatalogRoadsAndRoom()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGROAD"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        SeedTownCharacter(f, id, 17, new(40, 3, 501, 211, 2), 3159, 3161);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            AssertReturnPoint(f,new(40,3,501,211,5));
            await LocalEntryTests.Send(client,1418,[],298);await ReadRoomReturn(client,298,id,501,211,town:40,area:3);
            AssertCharacter(f, 40, 3, 501, 211, 5, 2);
            byte[] toSky = TownBody(town: 40, area: 7, x: 780, y: 250, direction: 6, previousTown: 40, previousArea: 3);
            await LocalEntryTests.Send(client, 36, toSky, 300); await ReadAreaAndTown(client, 300, id, 40, 7, 780, 250, 6);
            AssertCharacter(f, 40, 7, 780, 250, 6, 3);
            var selected = f.State.Selected; string rows = CharacterRows(f.Database); int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 36, toSky, 301); await ReadAreaAndTown(client, 301, id, 40, 7, 780, 250, 6);
            Check.True(ReferenceEquals(selected, f.State.Selected)); Check.Equal(rows, CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            await LocalEntryTests.Send(client, 36, TownBody(town: 40, area: 3, x: 620, y: 230, direction: 1, previousTown: 40, previousArea: 7), 302);
            await ReadAreaAndTown(client, 302, id, 40, 3, 620, 230, 1); AssertCharacter(f, 40, 3, 620, 230, 1, 4);
            await LocalEntryTests.Send(client, 36, toSky, 303); await ReadAreaAndTown(client, 303, id, 40, 7, 780, 250, 6);
            await LocalEntryTests.Send(client, 36, TownBody(town: 115, area: 54, x: 812, y: 347, direction: 7, previousTown: 40, previousArea: 7), 304);
            await ReadAreaAndTown(client, 304, id, 115, 54, 812, 347, 7); AssertCharacter(f, 115, 54, 812, 347, 7, 6);
            await LocalEntryTests.Send(client, 36, TownBody(x: 873, y: 253, previousTown: 115, previousArea: 54), 305);
            await ReadAreaAndTown(client, 305, id, 38, 1, 873, 253, 5); AssertCharacter(f, 38, 1, 873, 253, 5, 7);
            AssertReturnPoint(f, new(115, 54, 812, 347, 7));
            await LocalEntryTests.Send(client, 1418, [], 306); await ReadRoomReturn(client, 306, id, 812, 347, town: 115, area: 54, direction: 7);
            AssertCharacter(f, 115, 54, 812, 347, 7, 8);
            rows = CharacterRows(f.Database); commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 1418, [], 307); await ReadRoomReturn(client, 307, id, 812, 347, town: 115, area: 54, direction: 7);
            Check.Equal(rows, CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits); await Heartbeat(client, 308);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using (var client = await Open(f))
        {
            // Selection evaluates this saved nonzero area and its completed
            // quest. The room's default tuple is not the saved return point.
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            AssertCharacter(f, 38, 1, 450, 234, 5, 9); AssertReturnPoint(f, new(115, 54, 812, 347, 5));
            Check.Equal((byte)1, f.State.Selected!.Gameplay.Quests.Cleared[3161]);
            await LocalEntryTests.Send(client, 1418, [], 309); await ReadRoomReturn(client, 309, id, 812, 347, town: 115, area: 54);
            AssertCharacter(f, 115, 54, 812, 347, 5, 10); await Heartbeat(client, 310);
        }
    }

    private static async Task CatalogRefusals()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGDENY"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        SeedTownCharacter(f, id, 17, new(40, 3, 501, 211, 2), 3159);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await LocalEntryTests.Send(client,1418,[],318);await ReadRoomReturn(client,318,id,501,211,town:40,area:3);
            await RefusedTownChange(f, client, TownBody(town: 40, area: 7, previousTown: 40, previousArea: 3), 320);
            await RefusedTownChange(f, client, TownBody(town: 255, area: 0, previousTown: 40, previousArea: 3), 322);
            AssertCharacter(f, 40, 3, 501, 211, 5, 2);
            await LocalEntryTests.Send(client, 36, TownBody(area: 0, x: 440, y: 320, direction: 6, previousTown: 40, previousArea: 3), 324);
            await ReadAreaAndTown(client, 324, id, 38, 0, 440, 320, 6); AssertCharacter(f, 38, 0, 440, 320, 6, 3);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        SeedTownCharacter(f, id, 17, new(115, 0, 600, 400, 2), 3159);
        using (var client = await Open(f))
        {
            // Login uses the shared room even without an ordinary room road.
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            AssertCharacter(f,38,1,450,234,5,4);AssertReturnPoint(f,new(115,0,600,400,5));
            await LocalEntryTests.Send(client, 1418, [], 326);
            await ReadRoomReturn(client,326,id,600,400,town:115,area:0);
            AssertCharacter(f,115,0,600,400,5,5);
            var selected = f.State.Selected; string rows = CharacterRows(f.Database); int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],327);await ReadRoomReturn(client,327,id,600,400,town:115,area:0);
            Check.True(ReferenceEquals(selected, f.State.Selected)); Check.Equal(rows, CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            await RefusedTownChange(f, client, TownBody(previousTown: 115, previousArea: 0), 328);
            await LocalEntryTests.Send(client, 36, TownBody(town: 40, area: 3, x: 550, y: 210, direction: 1, previousTown: 115), 330);
            await ReadAreaAndTown(client, 330, id, 40, 3, 550, 210, 1); AssertCharacter(f, 40, 3, 550, 210, 1, 6);
            await Heartbeat(client, 331);
        }
    }

    private static async Task CatalogWulingReturn()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogWarpRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGWARP"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        var origin = new LocalTownPoint(115, 54, 812, 347, 5);
        SeedTownCharacter(f, id, 17, origin, 3161, 8927);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            AssertCharacter(f, 38, 1, 450, 234, 5, 1); AssertReturnPoint(f, origin);
            await RefusedTownChange(f, client, WarpBody(38, 0, 598, 241, 5), 350);
            await RefusedTownChange(f, client, TownBody(town: 117, area: 1, x: 898, y: 255, previousArea: 1), 352);
            await LocalEntryTests.Send(client, 36, WarpBody(117, 1, 898, 255, 5), 354);
            await ReadAreaAndTown(client, 354, id, 117, 1, 898, 255, 5); AssertCharacter(f, 117, 1, 898, 255, 5, 2);
            AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 36, TownBody(previousTown: 117, previousArea: 1), 355);
            await ReadAreaAndTown(client, 355, id, 38, 1, 450, 234, 5); AssertCharacter(f, 38, 1, 450, 234, 5, 3);
            AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 1418, [], 356); await ReadRoomReturn(client, 356, id, origin.X, origin.Y, town: origin.Town, area: origin.Area, direction: origin.Direction);
            AssertCharacter(f, 115, 54, 812, 347, 5, 4); AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 36, TownBody(previousTown: 115, previousArea: 54), 357);
            await ReadAreaAndTown(client, 357, id, 38, 1, 450, 234, 5);
            await LocalEntryTests.Send(client, 36, WarpBody(117, 1, 800, 250, 5), 358);
            await ReadAreaAndTown(client, 358, id, 117, 1, 800, 250, 5); AssertCharacter(f, 117, 1, 800, 250, 5, 6);
            AssertReturnPoint(f, origin); await Heartbeat(client, 359);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            AssertCharacter(f, 38, 1, 450, 234, 5, 7); AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 1418, [], 360); await ReadRoomReturn(client, 360, id, origin.X, origin.Y, town: origin.Town, area: origin.Area, direction: origin.Direction);
            AssertCharacter(f, 115, 54, 812, 347, 5, 8); AssertReturnPoint(f, origin); await Heartbeat(client, 361);
        }
    }
}
