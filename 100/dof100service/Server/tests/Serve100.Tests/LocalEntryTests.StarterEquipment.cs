using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private sealed class StarterTemplates(LocalCharacterTemplate template):ILocalCharacterTemplates,ILocalItemTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==template.Job?template:null;
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            101 or 102 or 103 or 104 or 105=>new(id,LocalItemKind.Weapon,9,64,12,1,45,1,1,template.SourceHash),
            201 or 202 or 203 or 204 or 205=>new(id,LocalItemKind.Equipment,9,64,14,1,30,1,1,template.SourceHash){WornSlotIsNative=true},
            _=>null
        };
    }

    private static async Task BranchStarterEquipment()
    {
        const string text="""
            [initial value]
            [HP MAX] 100
            [MP MAX] 80
            [physical attack] 1
            [physical defense] 1
            [magical attack] 1
            [magical defense] 1
            [create equipment list]
            `[weapon]` 0 101 102 103 104 105
            `[coat]` 201 0 202 203 204 205
            [/create equipment list]
            """;
        var basis=LocalCharacterTemplates.Parse(0,text);
        Check.True(basis.CreateEquipmentIds.Order().SequenceEqual(new uint[]{101,102,103,104,105,201,202,203,204,205}));
        Check.True(basis.CreateEquipmentByBranch[5].SequenceEqual(new uint[]{105,205}));
        var raw=new StarterTemplates(basis);
        var templates=new LocalGameplayCharacterTemplates(raw,new LocalGameplayRulesTests.ClassChangeSkills(),
            new LocalGameplayRulesTests.ProgressionCatalog(),items:raw);
        Check.Equal(201u,templates.Get(0)!.StarterEquipment.Single().Template.TemplateId);
        Check.Equal(101u,templates.Get(0,1)!.StarterEquipment.Single().Template.TemplateId);
        Check.True(templates.Get(0,3) is null);
        await using var f=await Fixture.Create(templates:templates);
        using(var client=await Open(f))
        {
            await List(client);
            await Send(client,5,CreateBody("STARTER",0,[0,0,0,0,0,0,255,0,2,0,0,0]),2);
            Check.Equal((byte)1,(await ReadExpected(client,1,5,2)).Body[0]);
            await ReadExpected(client,0,2,2);
        }
        using var reconnect=await Open(f);
        await List(reconnect);
        var saved=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters.Single();
        Check.Equal((byte)2,saved.Gameplay.Progression.GrowType);
        Check.Equal(102u,saved.Weapon!.TemplateId);
        Check.Equal(202u,saved.Worn.Single(row=>row.Slot==14).Template.TemplateId);
    }
}
