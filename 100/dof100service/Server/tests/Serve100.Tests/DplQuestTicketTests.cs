using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DplQuestTicketTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Episode saved objectives actual PVF6061 and12408 TCP restore progress and reconnect",GameplayFullFlowTests.EpisodeActualLogin);
        yield return("DPL actual PVF channel and upper awakening coupons project native targets and preserve follow-up eligibility",ActualResources);}

    private static async Task ActualResources()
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
        Check.Equal(new LocalLearnedSkill(245,4,102),completed.Character.Gameplay.Skills.Single());
        var berserker=c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=0x23,Sp=17},
            SkillStyles=new(0,new([new(238,2,7)],31,9)),DuelSkills=new([],19,4)}};
        var coupon=LocalQuestTicketRules.Complete(berserker,upper,quests.TicketQuests,skills,skillMaster:true).Character;
        Check.Equal(new LocalLearnedSkill(238,5,102),coupon.Gameplay.Skills.Single());
        Check.Equal((ushort)17,coupon.Gameplay.Progression.Sp);
        Check.Equal(new LocalLearnedSkill(238,5,7),coupon.Gameplay.SkillStyles!.Other.Skills.Single());
        Check.Equal((ushort)331,coupon.Gameplay.SkillStyles.Other.Sp);
        Check.Equal((byte)4,coupon.Gameplay.DuelSkills!.Skills.Single().Level);
        Check.Bytes(LocalSkillsPackets.Skills(17,0,[new(102,238,5)],331,9,[new(7,238,5)]),LocalSkillsModule.SkillsBody(coupon));
        var final=LocalSkillsRules.Advance(0,100,coupon.Gameplay,0x33,skills);
        Check.Equal(new LocalLearnedSkill(238,5,102),final.Skills.Single(s=>s.Id==238));
        Check.True(final.Skills.All(s=>s.Id is not (242 or 243 or 245 or 303)));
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
        await OrdinaryAcceptance(quests,c,assets,legacy);
        var all=new LocalQuestCatalog(resources);all.Prepare();
        var third=LocalQuestTicketRules.Complete(berserker,Ticket(10314891),all.TicketQuests,skills,skillMaster:true);
        Check.Equal((byte)0x33,third.Character.Gameplay.Progression.GrowType);
        Check.True(third.Completed.Contains((ushort)6413)&&third.Completed.Contains((ushort)12313));
        Check.Equal((byte)5,third.Character.Gameplay.Skills.Single(s=>s.Id==238).Level);
        Check.Equal(new LocalLearnedSkill(238,5,7),third.Character.Gameplay.SkillStyles!.Other.Skills.Single(s=>s.Id==238));
        Check.Equal((ushort)331,third.Character.Gameplay.SkillStyles.Other.Sp);
        var dungeons=new LocalDungeonCatalog(resources,all);
        foreach(var (id,dungeon) in new (ushort,uint)[]{(6226,100000163),(6227,100000164),(6228,100000165),(6413,100000175)})
        {
            var q=all.Get(id)!;
            var actor=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Cleared=q.Required.SelectMany(group=>group).Where(required=>all.Get(required) is not null)
                    .ToImmutableDictionary(required=>required,_=>(byte)1)}}};
            Check.True(dungeons.GetForCharacter(185,dungeon,actor,id,[id]) is null,"Unaccepted quest must not grant admission");
            actor=LocalQuestsRules.Accept(actor,assets,q,all);
            var definition=dungeons.GetForCharacter(185,dungeon,actor,id,[id]);
            Check.True(definition is not null,$"Quest{id} has no selectable target dungeon");
            Check.True(definition!.QuestConnections.Contains(id)&&!definition.UsesOrdinaryRewards);
            if(id==6413)
            {
                Check.Equal((byte)1,definition.MazeIndex);
                Check.True(definition.Start.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{107009972,109011017}));
                Check.True(definition.Start.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{0,1}));
                Check.True(definition.Start.CinematicDestroys.All(r=>r.Movie==13803&&r.TriggerIndex is null));
                var bindings=new LocalDungeonCinematicBindings(resources);
                foreach(var wrong in new[]{definition with {Id=100000174},definition with {MazeIndex=0},
                    definition with {QuestConnections=ImmutableHashSet.Create((ushort)6412)}})
                    Check.True(bindings.Bind(wrong).Start.CinematicDestroys.All(r=>r.Index!=0));
            }
            Check.True(definition.Rooms.Any(room=>room.MapId==q.Data[0]||room.MapAliases.Contains((uint)q.Data[0])));
            Check.Throws<InvalidDataException>(()=>dungeons.GetForCharacter(185,dungeon,actor,id,[]));
        }
    }

    private static async Task OrdinaryAcceptance(LocalQuestCatalog quests,LocalCharacter c,LocalAssetsSnapshot assets,string legacy)
    {
        foreach(ushort id in new ushort[]{6225,6226,6227,6228,6229,6413})
            Check.True(quests.Get(id) is {UnsupportedReason:null},$"Quest{id}: {quests.Get(id)?.UnsupportedReason}");
        var upper=quests.Get(6413)!;
        Check.True(upper.LegacyUpperAwakening&&upper.Kind==LocalQuestKind.ClearMap&&!upper.CanAbandon);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6413,legacy+"\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6414,legacy));
        Check.True(LocalQuestsRules.AcceptanceIssue(c,upper,quests) is null);
        Check.True(LocalQuestsRules.AcceptanceIssue(c with {Level=99},upper,quests) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(c with {Gameplay=c.Gameplay with
            {Progression=c.Gameplay.Progression with {GrowType=0x11}}},upper,quests) is not null);
        var restored=new LocalGameplayRulesTests.QuestCatalog(upper,quests.Get(6225)! with {Id=6412});
        Check.True(LocalQuestsRules.AcceptanceIssue(c,upper,restored) is not null,"A restored predecessor must not be skipped");
        var collision=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12313,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(collision,upper,quests) is not null);

        Check.True(LocalQuestsRules.AcceptanceIssue(c,quests.Get(6225)!,quests) is not null,"Ordinary acceptance retains12167");
        var next=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12167,1)}}};
        foreach(ushort id in new ushort[]{6225,6226,6227,6228,6229})
        {
            var q=quests.Get(id)!;
            Check.True(q.Grade=="episode");
            Check.True(LocalQuestsRules.AcceptanceIssue(next,q,quests) is null);
            var accepted=LocalQuestsRules.Accept(next,assets,q,quests);
            Check.True(accepted.Gameplay.Quests.Active[id].Remaining.SequenceEqual(new uint[]{1}));
            Check.True(ReferenceEquals(accepted,LocalQuestsRules.Accept(accepted,assets,q,quests)));
            if(id<6229)Check.True(LocalQuestsRules.AcceptanceIssue(accepted,quests.Get((ushort)(id+1))!,quests) is not null,
                "Accepting a predecessor must not complete it");
            next=next with {Gameplay=next.Gameplay with {Quests=next.Gameplay.Quests with {Cleared=next.Gameplay.Quests.Cleared.Add(id,1)}}};
        }

        var f=await QuestCinematicTests.Fixture.Create("dpl-ordinary-acceptance",catalog:quests);
        var actor=f.Account.Selected!;
        await f.Save(actor with {Level=100,Gameplay=actor.Gameplay with
            {Progression=actor.Gameplay.Progression with {GrowType=0x21},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12167,1)}}});
        await f.Reject(new LocalQuestAcceptCommand(6228));
        string before=f.Facts();
        var disposed=await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(6413),f.Context(),default);
        Check.True(disposed.Prepared is not null);disposed.Prepared!.Dispose();Check.Equal(before,f.Facts());
        f.Sql("CREATE TRIGGER fail_dpl_accept BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic accept failure'); END;");
        await f.Reject(new LocalQuestAcceptCommand(6413),LocalGameplayStatus.PersistenceFailure);
        f.Sql("DROP TRIGGER fail_dpl_accept;");
        foreach(ushort id in new ushort[]{6225,6413})
        {
            await f.Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
            string committed=f.Facts();
            await f.Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
            Check.Equal(committed,f.Facts());
            await f.Reject(new LocalQuestCompleteCommand(id));
        }
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.Keys.Order().SequenceEqual(new ushort[]{6225,6413}));
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(6412));
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(6413));
        Check.True(LocalItemRules.All(f.Assets).All(item=>item.Template.TemplateId!=10313702));
        await f.Reject(new LocalQuestAbandonCommand(6413));
        await f.Apply(new LocalQuestAbandonCommand(6225),LocalGameplayStatus.Abandoned);
        await f.Apply(new LocalQuestAcceptCommand(6225),LocalGameplayStatus.Accepted);
    }
}
