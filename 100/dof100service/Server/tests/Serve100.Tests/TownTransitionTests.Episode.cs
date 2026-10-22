namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task EpisodeNpcRoundTrip()
    {
        await using var f=await Fixture.Create(townRoutes:TownEpisodeTests.Catalog());ushort id;
        using(var first=await Open(f)){id=await CreateReady(first,"EPISODENPC");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        SeedTownCharacter(f,id,100,new(22,4,640,230,5),3779,6420);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,22,4,640,230,5,state:0);
            byte[] body=Convert.FromHexString(TownEpisodeTests.EnterBody);
            byte[] ordinary=(byte[])body.Clone();Array.Clear(ordinary,16,4);
            await RefusedTownChange(f,client,ordinary,700);
            byte[] unknown=(byte[])body.Clone();unknown[16]++;
            await RefusedTownChange(f,client,unknown,702);
            await LocalEntryTests.Send(client,36,body,704);await ReadAreaAndTown(client,704,id,82,0,383,240,5);
            AssertCharacter(f,82,0,383,240,5,1);int commits=f.Boundary.SuccessfulSaveCommits;
            string rows=CharacterRows(f.Database);
            await LocalEntryTests.Send(client,36,body,705);await ReadAreaAndTown(client,705,id,82,0,383,240,5);
            Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);Check.Equal(rows,CharacterRows(f.Database));
            await Heartbeat(client,706);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // A completed final quest revokes entry but must retain both movement
        // commands and the return NPC in the saved scene.
        SeedTownCharacter(f,id,100,new(82,0,383,240,5),3779,6420,6423);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,82,0,383,240,5,state:0);
            // Exact position body observed immediately after successful 6423.
            await LocalEntryTests.Send(client,35,Convert.FromHexString("3B003C01056800"),711);await Heartbeat(client,712);
            AssertCharacter(f,82,0,59,316,5,2);AssertSpeed(f,104);
            await LocalEntryTests.Send(client,623,MotionBody(380,245,8,123),713);await Heartbeat(client,714);
            AssertCharacter(f,82,0,380,245,5,3);AssertSpeed(f,123);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,82,0,380,245,5,state:0);
            AssertCharacter(f,82,0,380,245,5,3);
            byte[] returnBody=Convert.FromHexString(TownEpisodeTests.ObservedReturnBody);
            byte[] forged=(byte[])returnBody.Clone();forged[7]--;
            await RefusedTownChange(f,client,forged,715);
            await LocalEntryTests.Send(client,36,returnBody,707);
            await ReadAreaAndTown(client,707,id,22,4,657,254,5);AssertCharacter(f,22,4,657,254,5,4);
            int commits=f.Boundary.SuccessfulSaveCommits;string rows=CharacterRows(f.Database);
            await LocalEntryTests.Send(client,36,returnBody,717);
            await ReadAreaAndTown(client,717,id,22,4,657,254,5);
            Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);Check.Equal(rows,CharacterRows(f.Database));
            await RefusedTownChange(f,client,Convert.FromHexString(TownEpisodeTests.EnterBody),708);
            await Heartbeat(client,710);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,22,4,657,254,5,state:0);
            AssertCharacter(f,22,4,657,254,5,4);await Heartbeat(client,719);
        }
    }
}
