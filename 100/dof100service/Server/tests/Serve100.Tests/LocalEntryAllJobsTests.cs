using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("All sixteen jobs actual PVF create TCP initialize save and reconnect",AllJobsCreate);}

    private static async Task AllJobsCreate()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var basis=new LocalCharacterTemplates(resources);Check.Equal(16,basis.Prepare());
        byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();
        var skills=new LocalSkillCatalog(resources);skills.Prepare(jobs);
        var progression=new LocalProgressionCatalog(resources);progression.Prepare(jobs);
        var templates=new LocalGameplayCharacterTemplates(basis,skills,progression,()=>DateTimeOffset.FromUnixTimeSeconds(1800000000));
        foreach(byte job in jobs)
        {
            var expected=templates.Get(job)!;Check.True(expected.Gameplay.Initialized,$"job{job} initialization");
            await using var f=await Fixture.Create(templates:templates);
            string name=$"JOB{job:D2}";
            using(var socket=await Open(f))
            {
                await List(socket);
                // Synthetic identities exercise the shared standard-create policy,
                // not independently captured native requests for all sixteen jobs.
                await Send(socket,5,CreateBody(name,job),2);
                Check.Equal((byte)1,(await ReadExpected(socket,1,5,2)).Body[0]);
                AssertRoster(await ReadExpected(socket,0,2,2),1,name);
                Check.Equal((long)job,Scalar(f.Database,"SELECT job FROM local_entry_characters"));
            }
            using var reconnect=await Open(f);AssertRoster(await List(reconnect),1,name);
            await Send(reconnect,4,[0,0],2);Check.Equal((byte)1,(await ReadExpected(reconnect,1,4,2)).Body[0]);
            await ReadExpected(reconnect,0,1378,2);
            var selected=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(job,selected.Job);Check.Equal(expected.SourceHash,selected.StoredResourceHash);
            foreach(var stat in expected.Stats.Values)Check.Equal(stat.Value,selected.Stats.Values[stat.Key]);
            Check.Equal(JsonSerializer.Serialize(expected.Gameplay),JsonSerializer.Serialize(selected.Gameplay));
            await Send(reconnect,120,[],3);Check.Bytes([0,0],(await ReadExpected(reconnect,1,120,3)).Body);
            await ReadExpected(reconnect,0,376,3);
            var actor=WalkActor((await ReadExpected(reconnect,0,2,3)).Body,0);
            Check.Equal(job,actor.Job);Check.Equal(name,actor.Name);Check.Equal((byte)1,actor.Level);
            var stats=WalkActor((await ReadExpected(reconnect,0,2,3)).Body,1);
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(stats.Stats)>0);
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(stats.Stats.AsSpan(4))>0);
            foreach(ushort opcode in new ushort[]{124,9,120,22,23,53,24})await ReadExpected(reconnect,0,opcode,3);
            await Send(reconnect,120,[],4);Check.Bytes([0,0],(await ReadExpected(reconnect,1,120,4)).Body);
            WalkActor((await ReadExpected(reconnect,0,2,4)).Body,3);
            Check.Equal(LocalEntryPhase.TownReady,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        }
    }
}
