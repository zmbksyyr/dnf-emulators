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
        // A completed final quest revokes entry but must not trap the saved
        // character: the resource-declared return NPC still leads outside.
        SeedTownCharacter(f,id,100,new(82,0,383,240,5),3779,6420,6423);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,82,0,383,240,5,state:0);
            await LocalEntryTests.Send(client,36,Convert.FromHexString(TownEpisodeTests.ReturnBody),707);
            await ReadAreaAndTown(client,707,id,22,4,657,242,5);AssertCharacter(f,22,4,657,242,5,2);
            await RefusedTownChange(f,client,Convert.FromHexString(TownEpisodeTests.EnterBody),708);
            await Heartbeat(client,710);
        }
    }
}
