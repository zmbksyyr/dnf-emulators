using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DplQuestTicketTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("DPL actual PVF channel and upper awakening coupons project native targets and preserve follow-up eligibility",ActualResources);}

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare([6225,6226,6227,6228,6229,8725,8726,6410,6411,6412,6413,12167,12313,6420]);
        var skills=new LocalSkillCatalog(resources);skills.Prepare([0]);
        var index=resources.ReadIndex("stackable",1024*1024);
        LocalQuestTicketDefinition Ticket(uint id)
        {
            string path=index.Entries[id];return LocalQuestTicketResources.Parse(id,resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        }
        var channel=Ticket(490016733);var upper=Ticket(490016791);
        Check.True(channel.Arguments.SequenceEqual(new uint[]{6225,6226,6227,6228,6229,8725,8726}));
        Check.True(upper.Arguments.SequenceEqual(new uint[]{6410,6411,6412,6413}));
        foreach(ushort missing in new ushort[]{8725,8726,6410,6411,6412})Check.True(quests.TicketQuests.All(q=>q.Id!=missing));
        var c=new LocalCharacter(1,0,"DPL",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=0x21}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        byte[] Manual(LocalCharacter actor)=>LocalQuestsModule.ProjectionPackets(actor,assets,quests).Single(p=>p.Opcode==21).Body;
        Check.Bytes(LocalQuestsPackets.Available(100,[6225,6226,6227,6228,6229,6413]),Manual(c));
        Check.Throws<InvalidDataException>(()=>LocalQuestTicketRules.Complete(c with {Level=99},channel,quests.TicketQuests,skills));
        var entered=LocalQuestTicketRules.Complete(c,channel,quests.TicketQuests,skills);
        Check.True(entered.Completed.SequenceEqual(new ushort[]{6225,6226,6227,6228,6229}));
        Check.True(entered.FunctionalItems.IsEmpty&&entered.Titles.IsEmpty);Check.Equal(0L,entered.Gold);
        Check.True(!entered.Character.Gameplay.Quests.Cleared.ContainsKey(12167));
        Check.Throws<InvalidDataException>(()=>LocalQuestTicketRules.Complete(entered.Character,channel,quests.TicketQuests,skills));
        var partial=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6225,1).Add(6226,1)}}};
        Check.True(LocalQuestTicketRules.Complete(partial,channel,quests.TicketQuests,skills).Completed.SequenceEqual(new ushort[]{6227,6228,6229}));
        Check.Bytes(LocalQuestsPackets.Available(100,[6413]),Manual(entered.Character));
        var completed=LocalQuestTicketRules.Complete(entered.Character,upper,quests.TicketQuests,skills);
        Check.True(completed.Completed.SequenceEqual(new ushort[]{6413}));
        Check.Equal(new LocalQuestItemRequirement(10313702,1),completed.FunctionalItems.Single());
        Check.Equal((byte)0x21,completed.Character.Gameplay.Progression.GrowType);
        Check.Equal(c.Gameplay.Progression.Experience,completed.Character.Gameplay.Progression.Experience);
        Check.True(!completed.Character.Gameplay.Quests.Cleared.ContainsKey(12313));
        Check.True(LocalQuestsRules.AcceptanceIssue(completed.Character,quests.Get(6420)!,quests) is null);
        Check.True(LocalQuestsRules.AcceptanceIssue(completed.Character,quests.Get(12313)!,quests) is not null);
        Check.True(!LocalQuestTicketRules.DplCandidates(completed.Character,quests).Any());
        Check.Throws<InvalidDataException>(()=>LocalQuestTicketRules.Complete(completed.Character,upper,quests.TicketQuests,skills));
        var questIndex=resources.ReadIndex("quest",1024*1024);
        string legacy=resources.ReadText(questIndex.Entries[6413],1024*1024);
        Check.True(LocalQuestCatalog.ParseTicket(6413,legacy).LegacyUpperAwakening);
        Check.True(!LocalQuestCatalog.ParseTicket(6413,legacy+"\n").LegacyUpperAwakening);
        Check.True(!LocalQuestCatalog.ParseTicket(6414,legacy).LegacyUpperAwakening);
        var items=new LocalPvfItemTemplates(resources);items.Prepare([10313702]);
        Check.True(items.Get(10313702) is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232});
        return Task.CompletedTask;
    }
}
